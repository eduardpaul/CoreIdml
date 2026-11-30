using System.Buffers.Binary;
using System.IO.Compression;

namespace CoreIdml.Pdf.Imaging;

/// <summary>
/// Decodes the first image of a baseline TIFF (Intel or Motorola byte order, strips or tiles, chunky or planar) into a
/// <see cref="DecodedImage"/>: uncompressed, CCITT (modified Huffman, Group 3, Group 4), LZW, Deflate (Adobe and old
/// zlib codes), PackBits and JPEG (with or without shared tables); 1, 2, 4, 8 and 16 bits per sample (16 reduced to 8);
/// bilevel, greyscale, palette (expanded to RGB), RGB, CMYK, and YCbCr inside JPEG. An associated or unassociated
/// alpha sample becomes the alpha plane; other extra samples (Photoshop's alpha channels, which InDesign offers for
/// clipping, not as transparency) are ignored. Every damaged or unsupported file fails with
/// <see cref="InvalidDataException"/>, which the export reports.
/// </summary>
/// <remarks>
/// 05-image-formats p3 (InDesign 20 export): uncompressed, LZW, ZIP and JPEG-compressed RGB TIFFs are all written as
/// 8-bit <c>/DeviceRGB</c> Flate images (the JPEG one too: InDesign decodes it and recompresses it losslessly), the
/// CMYK TIFF as <c>/DeviceCMYK</c>, the greyscale one as <c>/DeviceGray</c>, and the 1-bit one (Group 4) as an
/// <c>/ImageMask</c> painted in the swatch applied to it.
/// </remarks>
internal sealed class TiffDecoder
{
    private readonly byte[] data;
    private readonly int length;
    private readonly bool little;
    private readonly Dictionary<int, (int Type, long Count, long Offset)> tags = [];

    private TiffDecoder(byte[] data, int length)
    {
        this.data = data;
        this.length = length;
        little = data[0] == (byte)'I';
    }

    /// <summary>Whether the bytes start with a classic TIFF header ("II*\0" or "MM\0*").</summary>
    public static bool IsTiff(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && ((data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42));

    public static DecodedImage Decode(ReadOnlySpan<byte> tiff) => Decode(tiff.ToArray(), tiff.Length);

    /// <summary>Decodes the TIFF in the first <paramref name="length"/> bytes of <paramref name="buffer"/>.</summary>
    public static DecodedImage Decode(byte[] buffer, int length)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        if (!IsTiff(buffer.AsSpan(0, length)))
        {
            throw new InvalidDataException(length >= 4 && (buffer[2] == 43 || buffer[3] == 43) ? "BigTIFF files are not supported." : "Not a TIFF file.");
        }
        try
        {
            return new TiffDecoder(buffer, length).Run();
        }
        catch (Exception exception) when (exception is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Corrupt TIFF data.", exception);
        }
    }

    // ---- tags ----------------------------------------------------------------------------------------------------

    private const int ImageWidth = 256, ImageLength = 257, BitsPerSample = 258, Compression = 259, Photometric = 262;
    private const int FillOrder = 266, StripOffsets = 273, SamplesPerPixel = 277, RowsPerStrip = 278, StripByteCounts = 279;
    private const int PlanarConfiguration = 284, T4Options = 292, T6Options = 293, Predictor = 317, ColorMap = 320;
    private const int TileWidth = 322, TileLength = 323, TileOffsets = 324, TileByteCounts = 325, InkSet = 332;
    private const int ExtraSamples = 338, SampleFormat = 339, JpegTables = 347;

    private uint U32(long offset) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)offset, 4));

    private ushort U16(long offset) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)offset, 2)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)offset, 2));

    private static int TypeSize(int type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    private void ReadDirectory()
    {
        var offset = U32(4);
        if (offset < 8 || offset + 2L > length)
        {
            throw new InvalidDataException("TIFF directory offset is outside the file.");
        }
        var count = U16(offset);
        if (offset + 2L + (count * 12L) > length)
        {
            throw new InvalidDataException("TIFF directory is truncated.");
        }
        for (var i = 0; i < count; i++)
        {
            var entry = offset + 2 + (i * 12L);
            var tag = U16(entry);
            var type = U16(entry + 2);
            var valueCount = U32(entry + 4);
            var size = TypeSize(type) * (long)valueCount;
            var valueOffset = size <= 4 ? entry + 8 : U32(entry + 8);
            tags.TryAdd(tag, (type, valueCount, valueOffset));
        }
    }

    /// <summary>A tag's integer values (BYTE, SHORT or LONG), or null when absent; refused when they lie outside the file.</summary>
    private long[]? Values(int tag)
    {
        if (!tags.TryGetValue(tag, out var entry))
        {
            return null;
        }
        var size = entry.Type switch
        {
            1 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 13 => 4,
            _ => throw new InvalidDataException($"TIFF tag {tag} has type {entry.Type}, not an integer."),
        };
        // Bounded by the file: a header cannot make us allocate more than it holds.
        if (entry.Offset < 0 || entry.Offset + (entry.Count * size) > length)
        {
            throw new InvalidDataException($"TIFF tag {tag} points outside the file.");
        }
        var values = new long[entry.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var at = entry.Offset + (i * (long)size);
            values[i] = size switch
            {
                1 => data[at],
                2 => U16(at),
                _ => U32(at),
            };
        }
        return values;
    }

    private long Value(int tag, long fallback) => Values(tag) is [var first, ..] ? first : fallback;

    private ReadOnlySpan<byte> Bytes(int tag) =>
        tags.TryGetValue(tag, out var entry) && TypeSize(entry.Type) == 1 && entry.Offset >= 0 && entry.Offset + entry.Count <= length
            ? data.AsSpan((int)entry.Offset, (int)entry.Count)
            : default;

    // ---- decoding --------------------------------------------------------------------------------------------------

    private DecodedImage Run()
    {
        ReadDirectory();
        var width = Value(ImageWidth, 0);
        var height = Value(ImageLength, 0);
        DecodedImage.CheckSize(width, height, "TIFF");
        var samplesPerPixel = (int)Value(SamplesPerPixel, 1);
        if (samplesPerPixel is < 1 or > 16)
        {
            throw new InvalidDataException($"TIFF with {samplesPerPixel} samples per pixel is not supported.");
        }
        var bitsList = Values(BitsPerSample) ?? [1];
        var bits = (int)bitsList[0];
        if (bitsList.Any(value => value != bits) || bits is not (1 or 2 or 4 or 8 or 16))
        {
            throw new InvalidDataException($"TIFF with {string.Join('/', bitsList)} bits per sample is not supported.");
        }
        var sampleFormat = Value(SampleFormat, 1);
        if (sampleFormat is not (1 or 4))
        {
            throw new InvalidDataException(sampleFormat == 3 ? "Floating-point TIFF samples are not supported." : "Signed TIFF samples are not supported.");
        }
        var compression = (int)Value(Compression, 1);
        var photometric = (int)Value(Photometric, samplesPerPixel >= 3 ? 2 : 1);
        var planar = Value(PlanarConfiguration, 1) == 2 && samplesPerPixel > 1;
        var predictor = (int)Value(Predictor, 1);
        if (predictor is not (1 or 2) || (predictor == 2 && bits is not (8 or 16)))
        {
            throw new InvalidDataException($"TIFF predictor {predictor} with {bits}-bit samples is not supported.");
        }

        var (color, colorSamples) = photometric switch
        {
            0 or 1 => (bits == 1 && samplesPerPixel == 1 ? ImageColor.Bitmap : ImageColor.Gray, 1),
            2 => (ImageColor.Rgb, 3),
            3 => (ImageColor.Rgb, 1),
            5 when Value(InkSet, 1) == 1 => (ImageColor.Cmyk, 4),
            5 => throw new InvalidDataException("TIFF with custom inks (InkSet 2) is not supported."),
            6 when compression == 7 => (ImageColor.Rgb, 3),
            6 => throw new InvalidDataException("Uncompressed YCbCr TIFF is not supported."),
            8 or 9 or 10 => throw new InvalidDataException("CIE Lab TIFF is not supported."),
            _ => throw new InvalidDataException($"TIFF photometric interpretation {photometric} is not supported."),
        };
        if (samplesPerPixel < colorSamples)
        {
            throw new InvalidDataException($"TIFF has {samplesPerPixel} samples per pixel, fewer than its colour needs.");
        }
        if (photometric == 3 && bits > 8)
        {
            throw new InvalidDataException("16-bit palette TIFF is not supported.");
        }
        if (compression is 2 or 3 or 4 && color != ImageColor.Bitmap)
        {
            throw new InvalidDataException("CCITT compression needs a 1-bit TIFF.");
        }
        if (compression == 7 && (bits != 8 || planar))
        {
            throw new InvalidDataException("JPEG-compressed TIFF must be 8-bit and chunky.");
        }
        // The first extra sample is transparency when marked as associated (1, premultiplied) or unassociated (2) alpha.
        var extras = Values(ExtraSamples) ?? [];
        var alphaIndex = samplesPerPixel > colorSamples && extras.Length > 0 && extras[0] is 1 or 2 ? colorSamples : -1;
        var premultiplied = alphaIndex >= 0 && extras[0] == 1;

        var layout = Layout((int)width, (int)height, planar ? samplesPerPixel : 1);
        CheckDataSuffices(layout, compression, color == ImageColor.Bitmap ? 1 : planar ? 1 : samplesPerPixel, bits);
        var w = (int)width;
        var h = (int)height;
        if (color == ImageColor.Bitmap)
        {
            var bitmap = new byte[((w + 7) / 8) * h];
            DecodeChunks(layout, compression, photometric, 1, 1, predictor, (chunk, x0, y0, cw, ch, _, _) =>
            {
                var rowBytes = (cw + 7) / 8;
                var targetRow = (w + 7) / 8;
                for (var y = 0; y < ch && y0 + y < h; y++)
                {
                    // Tile widths are multiples of 16, so a chunk starts on a byte of the row.
                    var count = Math.Min(rowBytes, targetRow - (x0 / 8));
                    chunk.Slice(y * rowBytes, count).CopyTo(bitmap.AsSpan(((y0 + y) * targetRow) + (x0 / 8)));
                }
            });
            if (photometric == 0)
            {
                // WhiteIsZero: 1 is black; the bitmap keeps 0 for black (the ink).
                for (var i = 0; i < bitmap.Length; i++)
                {
                    bitmap[i] = (byte)~bitmap[i];
                }
            }
            // Padding bits past the row end are unpainted (1), as InDesign writes them (05-image-formats p3).
            if (w % 8 != 0)
            {
                var rowBytes = (w + 7) / 8;
                var padding = (byte)(0xFF >> (w % 8));
                for (var y = 0; y < h; y++)
                {
                    bitmap[(y * rowBytes) + rowBytes - 1] |= padding;
                }
            }
            return new DecodedImage(w, h, ImageColor.Bitmap, bitmap);
        }

        // Every sample at 8 bits (palette indices unscaled), interleaved.
        var samples = new byte[checked(w * h * samplesPerPixel)];
        var maximum = (1 << bits) - 1;
        var scale = photometric != 3;
        DecodeChunks(layout, compression, photometric, planar ? 1 : samplesPerPixel, bits, predictor, (chunk, x0, y0, cw, ch, plane, chunkSamples) =>
        {
            var rowBytes = ((cw * chunkSamples * bits) + 7) / 8;
            var columns = Math.Min(cw, w - x0);
            for (var y = 0; y < ch && y0 + y < h; y++)
            {
                var row = chunk.Slice(y * rowBytes, rowBytes);
                var target = ((y0 + y) * w) + x0;
                for (var x = 0; x < columns; x++)
                {
                    for (var s = 0; s < chunkSamples; s++)
                    {
                        var index = (x * chunkSamples) + s;
                        int value;
                        switch (bits)
                        {
                            case 8:
                                value = row[index];
                                break;
                            case 16:
                                var raw = little ? BinaryPrimitives.ReadUInt16LittleEndian(row[(index * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(row[(index * 2)..]);
                                value = scale ? ((raw * 255) + 32767) / 65535 : raw & 0xFF;
                                break;
                            default:
                                var bit = index * bits;
                                value = (row[bit >> 3] >> (8 - bits - (bit & 7))) & maximum;
                                if (scale)
                                {
                                    value = value * 255 / maximum;
                                }
                                break;
                        }
                        samples[((target + x) * samplesPerPixel) + plane + s] = (byte)value;
                    }
                }
            }
        });
        return Assemble(samples, w, h, samplesPerPixel, color, colorSamples, photometric, bits, alphaIndex, premultiplied);
    }

    private DecodedImage Assemble(byte[] samples, int w, int h, int samplesPerPixel, ImageColor color, int colorSamples, int photometric, int bits, int alphaIndex, bool premultiplied)
    {
        var count = w * h;
        byte[]? alpha = null;
        if (alphaIndex >= 0)
        {
            alpha = new byte[count];
            for (var i = 0; i < count; i++)
            {
                alpha[i] = samples[(i * samplesPerPixel) + alphaIndex];
            }
        }
        byte[] pixels;
        if (photometric == 3)
        {
            var map = Values(ColorMap);
            var entries = 1 << bits;
            if (map is null || map.Length < 3 * entries)
            {
                throw new InvalidDataException("TIFF palette (ColorMap) is missing or short.");
            }
            pixels = new byte[count * 3];
            for (var i = 0; i < count; i++)
            {
                var index = samples[i * samplesPerPixel];
                for (var c = 0; c < 3; c++)
                {
                    pixels[(i * 3) + c] = (byte)(map[(c * entries) + index] >> 8);
                }
            }
        }
        else if (samplesPerPixel == colorSamples && photometric != 0)
        {
            pixels = samples;
        }
        else
        {
            var channels = colorSamples;
            pixels = new byte[count * channels];
            for (var i = 0; i < count; i++)
            {
                samples.AsSpan(i * samplesPerPixel, channels).CopyTo(pixels.AsSpan(i * channels));
            }
            if (photometric == 0)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = (byte)(255 - pixels[i]);
                }
            }
        }
        if (alpha is not null)
        {
            var channels = color == ImageColor.Cmyk ? 4 : color == ImageColor.Rgb ? 3 : 1;
            for (var i = 0; i < count; i++)
            {
                var a = alpha[i];
                if (premultiplied && a is > 0 and < 255)
                {
                    for (var c = 0; c < channels; c++)
                    {
                        ref var sample = ref pixels[(i * channels) + c];
                        sample = (byte)Math.Min(255, ((sample * 255) + (a / 2)) / a);
                    }
                }
            }
            if (alpha.All(value => value == 255))
            {
                alpha = null;
            }
        }
        return new DecodedImage(w, h, color, pixels, alpha);
    }

    /// <summary>Where the compressed chunks (strips or tiles, per plane) are and how big each one is.</summary>
    private sealed record ChunkLayout(bool Tiled, int ChunkWidth, int ChunkHeight, int Across, int Down, int Planes, long[] Offsets, long[]? Counts, int ImageHeight);

    private ChunkLayout Layout(int width, int height, int planes)
    {
        int chunkWidth, chunkHeight, across, down;
        long[]? offsets, counts;
        if (tags.ContainsKey(TileWidth))
        {
            var tileWidth = Value(TileWidth, 0);
            var tileHeight = Value(TileLength, 0);
            if (tileWidth <= 0 || tileHeight <= 0 || tileWidth * tileHeight > MaxTilePixels)
            {
                throw new InvalidDataException($"TIFF tile size {tileWidth}x{tileHeight} is not supported.");
            }
            (chunkWidth, chunkHeight) = ((int)tileWidth, (int)tileHeight);
            across = (int)((width + tileWidth - 1) / tileWidth);
            down = (int)((height + tileHeight - 1) / tileHeight);
            offsets = Values(TileOffsets);
            counts = Values(TileByteCounts);
        }
        else
        {
            var rows = Value(RowsPerStrip, height);
            chunkHeight = (int)Math.Clamp(rows, 1, height);
            chunkWidth = width;
            across = 1;
            down = (height + chunkHeight - 1) / chunkHeight;
            offsets = Values(StripOffsets);
            counts = Values(StripByteCounts);
        }
        var chunks = (long)across * down * planes;
        if (offsets is null || offsets.Length < chunks || (counts is not null && counts.Length < chunks))
        {
            throw new InvalidDataException("TIFF strip or tile offsets are missing.");
        }
        return new ChunkLayout(tags.ContainsKey(TileWidth), chunkWidth, chunkHeight, across, down, planes, offsets, counts, height);
    }

    /// <summary>
    /// Largest tile accepted (16M pixels): real files use tiles of 256 to 1024 pixels a side, and a tile is allocated
    /// whole, so a tiny file cannot ask for gigabytes per tile.
    /// </summary>
    private const long MaxTilePixels = 1L << 24;

    /// <summary>
    /// Refuses a file whose strips or tiles cannot hold the image its header describes, before anything is allocated
    /// for it: each compression expands its data at most so many times (uncompressed data may be missing up to three
    /// quarters, padded as a truncated file is; CCITT codes a row in at least one bit). Without this, a few hundred bytes
    /// claiming 2^28 pixels made the decoder allocate gigabytes of blank image.
    /// </summary>
    private void CheckDataSuffices(ChunkLayout layout, int compression, int chunkSamples, int bits)
    {
        var rowBytes = (((long)layout.ChunkWidth * chunkSamples * bits) + 7) / 8;
        double expansion = compression switch
        {
            1 => 4, // tolerance for truncated files, not a ratio
            32773 => 64, // PackBits: 2 bytes give at most 128
            5 => 3641, // LZW: 9-bit codes give at most 4096 bytes each
            8 or 32946 => 1100, // Deflate: about 1032, with the zlib header
            7 => 1024, // JPEG: at least about 2 bits per 8x8 block and component
            _ => 0, // CCITT: per row, below
        };
        double required = 0, possible = 0;
        var chunks = (long)layout.Across * layout.Down * layout.Planes;
        for (var index = 0L; index < chunks; index++)
        {
            var down = index / layout.Across % layout.Down;
            var rows = layout.Tiled ? layout.ChunkHeight : Math.Min(layout.ChunkHeight, layout.ImageHeight - (down * layout.ChunkHeight));
            required += rowBytes * rows;
            var offset = layout.Offsets[index];
            var held = offset < 0 || offset >= length ? 0 : Math.Min(layout.Counts?[index] ?? (length - offset), length - offset);
            possible += compression is 2 or 3 or 4 ? held * 8.0 * rowBytes : held * expansion;
        }
        if (possible < required)
        {
            throw new InvalidDataException("TIFF holds far less image data than its size needs (truncated or damaged).");
        }
    }

    private delegate void ChunkHandler(ReadOnlySpan<byte> chunk, int x0, int y0, int chunkWidth, int chunkHeight, int plane, int chunkSamples);

    /// <summary>Decompresses every chunk and hands its rows (unpredicted, whole bytes per row) to <paramref name="handle"/>.</summary>
    private void DecodeChunks(ChunkLayout layout, int compression, int photometric, int chunkSamples, int bits, int predictor, ChunkHandler handle)
    {
        var jpegTables = compression == 7 ? Bytes(JpegTables) : default;
        var fillOrder = Value(FillOrder, 1);
        var faxOptions = compression switch
        {
            3 => Value(T4Options, 0),
            4 => Value(T6Options, 0),
            _ => 0,
        };
        var index = 0;
        for (var plane = 0; plane < layout.Planes; plane++)
        {
            for (var down = 0; down < layout.Down; down++)
            {
                for (var across = 0; across < layout.Across; across++, index++)
                {
                    var x0 = across * layout.ChunkWidth;
                    var y0 = down * layout.ChunkHeight;
                    // A strip holds only the rows left in the image; a tile is always whole.
                    var rows = layout.Tiled ? layout.ChunkHeight : Math.Min(layout.ChunkHeight, layout.ImageHeight - y0);
                    var rowBytes = (((long)layout.ChunkWidth * chunkSamples * bits) + 7) / 8;
                    var expected = checked((int)(rowBytes * rows));
                    var offset = layout.Offsets[index];
                    var count = layout.Counts?[index] ?? (compression == 1 ? expected : length - offset);
                    if (offset < 0 || offset > length)
                    {
                        throw new InvalidDataException("TIFF strip or tile lies outside the file.");
                    }
                    // A count running past the end of the file is cut to it (truncated files decode what they hold).
                    var source = data.AsSpan((int)offset, (int)Math.Min(count, length - offset));
                    var chunk = compression switch
                    {
                        1 => Pad(source, expected),
                        2 or 3 or 4 => CcittDecoder.Decode(source, layout.ChunkWidth, rows, compression, faxOptions, fillOrder == 2),
                        5 => Lzw(source, expected),
                        8 or 32946 => Inflate(source, expected),
                        32773 => PackBits(source, expected),
                        7 => Jpeg(jpegTables, source, layout.ChunkWidth, rows, chunkSamples, photometric),
                        6 => throw new InvalidDataException("Old-style JPEG TIFF (compression 6) is not supported."),
                        _ => throw new InvalidDataException($"TIFF compression {compression} is not supported."),
                    };
                    if (predictor == 2)
                    {
                        UndoPredictor(chunk, (int)rowBytes, rows, chunkSamples, bits);
                    }
                    handle(chunk, x0, y0, layout.ChunkWidth, rows, plane, chunkSamples);
                }
            }
        }
    }

    /// <summary>Horizontal differencing (Predictor 2): each sample stored as the difference from the one to its left.</summary>
    private void UndoPredictor(byte[] chunk, int rowBytes, int rows, int samples, int bits)
    {
        for (var y = 0; y < rows; y++)
        {
            var row = chunk.AsSpan(y * rowBytes, rowBytes);
            if (bits == 8)
            {
                for (var i = samples; i < row.Length; i++)
                {
                    row[i] += row[i - samples];
                }
                continue;
            }
            for (var i = samples * 2; i + 1 < row.Length; i += 2)
            {
                var previous = little ? BinaryPrimitives.ReadUInt16LittleEndian(row[(i - (samples * 2))..]) : BinaryPrimitives.ReadUInt16BigEndian(row[(i - (samples * 2))..]);
                var current = little ? BinaryPrimitives.ReadUInt16LittleEndian(row[i..]) : BinaryPrimitives.ReadUInt16BigEndian(row[i..]);
                var sum = (ushort)(previous + current);
                if (little)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(row[i..], sum);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16BigEndian(row[i..], sum);
                }
            }
        }
    }

    private static byte[] Pad(ReadOnlySpan<byte> source, int expected)
    {
        var result = new byte[expected];
        source[..Math.Min(source.Length, expected)].CopyTo(result);
        return result;
    }

    private static byte[] Inflate(ReadOnlySpan<byte> source, int expected)
    {
        var result = new byte[expected];
        using var stream = new ZLibStream(new MemoryStream(source.ToArray(), writable: false), CompressionMode.Decompress);
        try
        {
            stream.ReadAtLeast(result, expected, throwOnEndOfStream: false);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("Corrupt Deflate data in TIFF.", exception);
        }
        return result;
    }

    /// <summary>PackBits run-length decoding, stopping at <paramref name="expected"/> bytes.</summary>
    internal static byte[] PackBits(ReadOnlySpan<byte> source, int expected)
    {
        var result = new byte[expected];
        var at = 0;
        var i = 0;
        while (at < expected && i < source.Length)
        {
            var n = (sbyte)source[i++];
            if (n >= 0)
            {
                var count = Math.Min(n + 1, Math.Min(expected - at, source.Length - i));
                source.Slice(i, count).CopyTo(result.AsSpan(at));
                at += count;
                i += n + 1;
            }
            else if (n != -128 && i < source.Length)
            {
                var count = Math.Min(1 - n, expected - at);
                result.AsSpan(at, count).Fill(source[i++]);
                at += count;
            }
        }
        return result;
    }

    /// <summary>
    /// TIFF LZW (MSB-first codes, 9 to 12 bits, the code width growing one code early as libtiff writes it), stopping
    /// at <paramref name="expected"/> bytes. The pre-6.0 LSB-first variant is refused.
    /// </summary>
    internal static byte[] Lzw(ReadOnlySpan<byte> source, int expected)
    {
        if (source.Length >= 2 && source[0] == 0 && (source[1] & 1) != 0)
        {
            throw new InvalidDataException("Old-style (LSB-first) TIFF LZW is not supported.");
        }
        const int Clear = 256, End = 257;
        var result = new byte[expected];
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var lengths = new short[4096];
        for (var i = 0; i < 256; i++)
        {
            suffix[i] = first[i] = (byte)i;
            lengths[i] = 1;
        }
        var scratch = new byte[4096];
        var at = 0;
        var next = 258;
        var width = 9;
        var previous = -1;
        long bitPosition = 0;
        var totalBits = source.Length * 8L;
        while (at < expected && bitPosition + width <= totalBits)
        {
            // Read `width` bits MSB-first.
            var code = 0;
            for (var b = 0; b < width; b++, bitPosition++)
            {
                code = (code << 1) | ((source[(int)(bitPosition >> 3)] >> (7 - (int)(bitPosition & 7))) & 1);
            }
            if (code == End)
            {
                break;
            }
            if (code == Clear)
            {
                next = 258;
                width = 9;
                previous = -1;
                continue;
            }
            if (previous < 0)
            {
                if (code > 255)
                {
                    throw new InvalidDataException("Corrupt LZW data in TIFF.");
                }
                result[at++] = (byte)code;
                previous = code;
                continue;
            }
            if (code > next || (code == next && next >= 4096))
            {
                throw new InvalidDataException("Corrupt LZW data in TIFF.");
            }
            if (next < 4096)
            {
                // The new entry: the previous string plus the first byte of this one (of itself when code == next).
                prefix[next] = (short)previous;
                suffix[next] = code == next ? first[previous] : first[code];
                first[next] = first[previous];
                lengths[next] = (short)Math.Min(lengths[previous] + 1, 4096);
                next++;
                if (next >= (1 << width) - 1 && width < 12)
                {
                    width++;
                }
            }
            // Write the string of `code` backwards into scratch, then copy what fits.
            var stringLength = lengths[code];
            var c = code;
            for (var k = stringLength - 1; k >= 0; k--)
            {
                scratch[k] = suffix[c];
                c = prefix[c];
            }
            var take = Math.Min(stringLength, expected - at);
            scratch.AsSpan(0, take).CopyTo(result.AsSpan(at));
            at += take;
            previous = code;
        }
        return result;
    }

    /// <summary>
    /// A JPEG-compressed chunk: the shared tables (JPEGTables, without its end marker) followed by the chunk's own
    /// stream (without its start marker), decoded by <see cref="JpegDecoder"/>. RGB data is YCbCr only when the
    /// Photometric tag says so (libtiff writes Photometric RGB for JPEG data it did not convert).
    /// </summary>
    private static byte[] Jpeg(ReadOnlySpan<byte> tables, ReadOnlySpan<byte> source, int chunkWidth, int rows, int samples, int photometric)
    {
        byte[] stream;
        if (tables.Length > 4 && source.Length > 2 && source[0] == 0xFF && source[1] == 0xD8)
        {
            var tableLength = tables[^2] == 0xFF && tables[^1] == 0xD9 ? tables.Length - 2 : tables.Length;
            stream = new byte[tableLength + source.Length - 2];
            tables[..tableLength].CopyTo(stream);
            source[2..].CopyTo(stream.AsSpan(tableLength));
        }
        else
        {
            stream = source.ToArray();
        }
        // The JPEG's own frame size decides what JpegDecoder allocates: it must be the strip's or tile's.
        if (Writing.JpegInfo.Read(stream) is not { } frame || (long)frame.Width * frame.Height > ((long)chunkWidth + 16) * (rows + 16))
        {
            throw new InvalidDataException("JPEG strip has no frame header or one larger than its strip.");
        }
        var raster = JpegDecoder.Decode(stream, stream.Length, 8, colorTransform: samples == 3 ? photometric == 6 : null);
        if (raster.Channels != samples)
        {
            throw new InvalidDataException($"JPEG strip has {raster.Channels} components, the TIFF {samples} samples.");
        }
        var rowBytes = chunkWidth * samples;
        var result = new byte[rowBytes * rows];
        var copyWidth = Math.Min(raster.Width, chunkWidth) * samples;
        for (var y = 0; y < Math.Min(rows, raster.Height); y++)
        {
            raster.Pixels.AsSpan(y * raster.Width * samples, copyWidth).CopyTo(result.AsSpan(y * rowBytes));
        }
        return result;
    }
}
