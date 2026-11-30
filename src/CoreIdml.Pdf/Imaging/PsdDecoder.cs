using System.Buffers.Binary;
using System.IO.Compression;

namespace CoreIdml.Pdf.Imaging;

/// <summary>
/// A layer visibility InDesign overrides (Object Layer Options): the layer's path of names from the top level (each
/// with its occurrence among same-named siblings, 0 for the first) and the visibility to use instead of the file's.
/// </summary>
internal sealed record PsdLayerOverride(IReadOnlyList<(string Name, int Occurrence)> Path, bool Visible);

/// <summary>
/// Decodes a Photoshop file (PSD, or PSB) into a <see cref="DecodedImage"/>: the composite (merged) image Photoshop
/// saves with "Maximize compatibility", raw or RLE, in bitmap, greyscale, duotone (as grey), indexed, RGB or CMYK, 8 or
/// 16 bits per channel, with the merged transparency when the file has one. With layer visibility overrides it
/// composites the layers itself instead, when every visible layer is one it can draw exactly (normal blend mode,
/// opacity and fill opacity, no masks, effects, clipping or adjustment layers); otherwise it says why and the caller
/// draws the composite. Every damaged or unsupported file fails with <see cref="InvalidDataException"/>.
/// </summary>
/// <remarks>
/// 05-image-formats p4 (InDesign 20): the flattened PSD is written as 8-bit DeviceRGB, each layered PSD with a
/// transparent background as its colours (an /Indexed space, InDesign's choice for few colours) with the merged
/// transparency as soft mask, equal sample for sample to the file's merged image; the PSD with the layer "Ring" hidden
/// through Object Layer Options (<c>GraphicLayer CurrentVisibility="false"</c>) is drawn without that layer.
/// </remarks>
internal sealed class PsdDecoder
{
    private readonly byte[] data;
    private readonly int length;
    private bool big; // PSB: some lengths are 8 bytes, RLE row counts 4

    private int width;
    private int height;
    private int depth;
    private int mode;
    private int channels;
    private byte[] colorModeData = [];
    private int transparentIndex = -1;
    private bool realMergedData = true;

    private PsdDecoder(byte[] data, int length)
    {
        this.data = data;
        this.length = length;
    }

    public static bool IsPsd(ReadOnlySpan<byte> data) =>
        data.Length >= 26 && data[..4].SequenceEqual("8BPS"u8) && data[4] == 0 && data[5] is 1 or 2;

    public static DecodedImage Decode(ReadOnlySpan<byte> psd) => Decode(psd.ToArray(), psd.Length, null, out _);

    /// <summary>
    /// Decodes the PSD in the first <paramref name="length"/> bytes of <paramref name="buffer"/>. With
    /// <paramref name="overrides"/>, the layers are composited with those visibilities; when that cannot be done
    /// exactly, <paramref name="unsupported"/> says why and the merged image is returned.
    /// </summary>
    public static DecodedImage Decode(byte[] buffer, int length, IReadOnlyList<PsdLayerOverride>? overrides, out string? unsupported)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        unsupported = null;
        if (!IsPsd(buffer.AsSpan(0, length)))
        {
            throw new InvalidDataException("Not a Photoshop file.");
        }
        try
        {
            return new PsdDecoder(buffer, length).Run(overrides, out unsupported);
        }
        catch (Exception exception) when (exception is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Corrupt Photoshop data.", exception);
        }
    }

    // ---- reading ---------------------------------------------------------------------------------------------------

    private sealed class Reader(byte[] data, long start, long end)
    {
        public long Position = start;

        public long End => end;

        public void Need(long count)
        {
            if (count < 0 || Position + count > end)
            {
                throw new InvalidDataException("Photoshop data is truncated.");
            }
        }

        public ReadOnlySpan<byte> Bytes(long count)
        {
            Need(count);
            var span = data.AsSpan((int)Position, (int)count);
            Position += count;
            return span;
        }

        public int U8() => Bytes(1)[0];

        public int U16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));

        public int I16() => BinaryPrimitives.ReadInt16BigEndian(Bytes(2));

        public long U32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

        public int I32() => BinaryPrimitives.ReadInt32BigEndian(Bytes(4));

        public long U64()
        {
            var value = BinaryPrimitives.ReadUInt64BigEndian(Bytes(8));
            return value > long.MaxValue ? throw new InvalidDataException("Photoshop length out of range.") : (long)value;
        }

        public void Skip(long count)
        {
            Need(count);
            Position += count;
        }
    }

    private DecodedImage Run(IReadOnlyList<PsdLayerOverride>? overrides, out string? unsupported)
    {
        unsupported = null;
        var reader = new Reader(data, 0, length);
        reader.Skip(4);
        big = reader.U16() == 2;
        reader.Skip(6);
        channels = reader.U16();
        height = (int)Math.Min(reader.U32(), int.MaxValue);
        width = (int)Math.Min(reader.U32(), int.MaxValue);
        depth = reader.U16();
        mode = reader.U16();
        DecodedImage.CheckSize(width, height, "Photoshop image");
        if (channels is < 1 or > 56)
        {
            throw new InvalidDataException($"Photoshop file with {channels} channels is not supported.");
        }
        if (!(depth is 8 or 16 || (depth == 1 && mode == 0)))
        {
            throw new InvalidDataException($"{depth}-bit Photoshop files are not supported.");
        }
        if (mode is not (0 or 1 or 2 or 3 or 4 or 8))
        {
            throw new InvalidDataException(mode == 9 ? "Lab Photoshop files are not supported." : $"Photoshop colour mode {mode} is not supported.");
        }
        var colorModeLength = reader.U32();
        colorModeData = reader.Bytes(colorModeLength).ToArray();
        var resourcesLength = reader.U32();
        var resourcesEnd = reader.Position + resourcesLength;
        reader.Need(resourcesLength);
        ReadResources(new Reader(data, reader.Position, resourcesEnd));
        reader.Position = resourcesEnd;
        var layerSectionLength = big ? reader.U64() : reader.U32();
        var layerSectionStart = reader.Position;
        reader.Skip(layerSectionLength);
        var layers = ReadLayerSection(new Reader(data, layerSectionStart, layerSectionStart + layerSectionLength), out var mergedTransparency);
        var imageData = new Reader(data, reader.Position, length);
        // Every file holds its composite, even a blank one (saved without Maximize Compatibility): checking it bounds
        // the canvas by the file's size before layers are composited on it.
        CheckComposite(new Reader(data, imageData.Position, length), mergedTransparency);

        if (overrides is { Count: > 0 })
        {
            if (layers is null || layers.Count == 0)
            {
                unsupported = "it has no layers to show or hide";
            }
            else if (Composite(layers, overrides, out unsupported) is { } composited)
            {
                return composited;
            }
        }
        else if (!realMergedData && layers is { Count: > 0 })
        {
            // No real composite: draw the layers as they are, when that can be done exactly.
            if (Composite(layers, [], out var reason) is { } composited)
            {
                return composited;
            }
            return Merged(imageData, mergedTransparency) with
            {
                Warning = $"it was saved without Maximize Compatibility and its layers cannot be composited exactly ({reason}): its blank composite is drawn",
            };
        }
        return Merged(imageData, mergedTransparency);
    }

    private void ReadResources(Reader reader)
    {
        while (reader.Position + 12 <= reader.End)
        {
            var signature = reader.Bytes(4);
            if (!signature.SequenceEqual("8BIM"u8))
            {
                return;
            }
            var id = reader.U16();
            var nameLength = reader.U8();
            reader.Skip(nameLength + ((nameLength + 1) % 2));
            var size = reader.U32();
            var block = reader.Bytes(size);
            if ((size & 1) != 0 && reader.Position < reader.End)
            {
                reader.Skip(1);
            }
            if (id == 0x0417 && block.Length >= 2)
            {
                transparentIndex = BinaryPrimitives.ReadUInt16BigEndian(block);
            }
            if (id == 0x0421 && block.Length >= 5)
            {
                // VersionInfo: hasRealMergedData is false when saved without Maximize Compatibility (a blank composite).
                realMergedData = block[4] != 0;
            }
        }
    }

    // ---- the merged image ------------------------------------------------------------------------------------------

    private int ColorChannels => mode switch
    {
        3 => 3,
        4 => 4,
        _ => 1,
    };

    /// <summary>
    /// Refuses a composite the file cannot hold (raw planes missing, RLE row counts missing, or rows unable to fill
    /// the image even at PackBits' largest expansion), before anything is allocated for it.
    /// </summary>
    private void CheckComposite(Reader reader, bool mergedTransparency)
    {
        var compression = reader.U16();
        var colorChannels = ColorChannels;
        var planes = colorChannels + (mergedTransparency && channels > colorChannels ? 1 : 0);
        var rowBytes = depth == 1 ? (width + 7) / 8 : width * (depth / 8);
        var needed = (long)planes * rowBytes * height;
        switch (compression)
        {
            case 0:
                reader.Need(needed);
                break;
            case 1:
                reader.Need((long)channels * height * (big ? 4 : 2));
                if (needed > (reader.End - reader.Position) * MaxPackBitsRatio)
                {
                    throw new InvalidDataException("Photoshop composite is far shorter than its size needs.");
                }
                break;
            default:
                throw new InvalidDataException($"Photoshop composite compression {compression} is not supported.");
        }
    }

    private DecodedImage Merged(Reader reader, bool mergedTransparency)
    {
        var compression = reader.U16();
        var colorChannels = ColorChannels;
        if (channels < colorChannels)
        {
            throw new InvalidDataException($"Photoshop file has {channels} channels, fewer than its colour mode needs.");
        }
        // The first channel after the colours is the merged transparency only when the layer count says so.
        var hasAlpha = mergedTransparency && channels > colorChannels;
        var planes = colorChannels + (hasAlpha ? 1 : 0);
        var rowBytes = depth == 1 ? (width + 7) / 8 : width * (depth / 8);
        var needed = (long)planes * rowBytes * height;
        long[]? rowLengths = null;
        if (compression == 0)
        {
            // Raw planes must all be there: a header cannot make us allocate for data the file does not hold.
            reader.Need(needed);
        }
        if (compression == 1)
        {
            // The row byte counts of every channel come first; then at most 64 bytes out per byte in (PackBits).
            reader.Need((long)channels * height * (big ? 4 : 2));
            if (needed > (reader.End - reader.Position) * MaxPackBitsRatio)
            {
                throw new InvalidDataException("Photoshop composite is far shorter than its size needs.");
            }
            rowLengths = new long[(long)channels * height];
            for (var i = 0; i < rowLengths.Length; i++)
            {
                rowLengths[i] = big ? reader.U32() : reader.U16();
            }
        }
        else if (compression != 0)
        {
            throw new InvalidDataException($"Photoshop composite compression {compression} is not supported.");
        }
        var plane = new byte[rowBytes * height];
        if (depth == 1)
        {
            ReadPlane(reader, compression, rowLengths, 0, rowBytes, plane);
            // Photoshop bitmaps store 1 for black; the bitmap keeps 0 for black, padding unpainted.
            for (var i = 0; i < plane.Length; i++)
            {
                plane[i] = (byte)~plane[i];
            }
            if (width % 8 != 0)
            {
                for (var y = 0; y < height; y++)
                {
                    plane[(y * rowBytes) + rowBytes - 1] |= (byte)(0xFF >> (width % 8));
                }
            }
            return new DecodedImage(width, height, ImageColor.Bitmap, plane);
        }
        var count = width * height;
        var pixels = new byte[count * colorChannels];
        byte[]? alpha = hasAlpha ? new byte[count] : null;
        for (var c = 0; c < planes; c++)
        {
            ReadPlane(reader, compression, rowLengths, c, rowBytes, plane);
            var target = c < colorChannels ? pixels : alpha!;
            var stride = c < colorChannels ? colorChannels : 1;
            var offset = c < colorChannels ? c : 0;
            for (var i = 0; i < count; i++)
            {
                target[(i * stride) + offset] = depth == 16 ? Reduce(plane[2 * i], plane[(2 * i) + 1]) : plane[i];
            }
        }
        return Finish(pixels, alpha, matted: true);
    }

    /// <summary>PackBits writes at most 128 bytes for 2: no row expands more than 64 times.</summary>
    private const long MaxPackBitsRatio = 64;

    /// <summary>Deflate expands at most about 1032 times (zlib's own bound); with its header, 1100.</summary>
    private const long MaxDeflateRatio = 1100;

    /// <summary>
    /// Largest canvas whose layers are composited (64M pixels, a 300 ppi A2 page): compositing keeps a coverage value
    /// per pixel besides the image, so bigger files draw their composite instead (with the reason).
    /// </summary>
    private const long MaxCompositePixels = 1L << 26;

    private static byte Reduce(byte high, byte low) => (byte)(((((high << 8) | low) * 255) + 32767) / 65535);

    /// <summary>Reads channel <paramref name="channel"/> of the composite (raw planes follow each other; RLE rows are counted per channel).</summary>
    private void ReadPlane(Reader reader, int compression, long[]? rowLengths, int channel, int rowBytes, byte[] plane)
    {
        if (compression == 0)
        {
            // Raw: planes in channel order. The reader is positioned at the next plane.
            reader.Bytes(plane.Length).CopyTo(plane);
            return;
        }
        for (var y = 0; y < height; y++)
        {
            var rowLength = rowLengths![((long)channel * height) + y];
            var row = TiffDecoder.PackBits(reader.Bytes(rowLength), rowBytes);
            row.CopyTo(plane.AsSpan(y * rowBytes));
        }
    }

    /// <summary>Turns samples in the document's colour mode into the image InDesign writes.</summary>
    private DecodedImage Finish(byte[] samples, byte[]? alpha, bool matted)
    {
        var count = width * height;
        if (alpha is not null && mode != 2)
        {
            // Photoshop writes the merged image of a transparent document matted with white (from memory); its
            // colours come back by undoing that. Fully transparent pixels become white, as InDesign writes them
            // (05-image-formats p4: the colour under the transparent background is white in the reference, black in
            // the file). White is 255 in every mode here, CMYK being still inverted (255 = no ink).
            const int White = 255;
            var colorChannels = samples.Length / count;
            for (var i = 0; i < count; i++)
            {
                var a = alpha[i];
                if (a == 255)
                {
                    continue;
                }
                for (var c = 0; c < colorChannels; c++)
                {
                    ref var sample = ref samples[(i * colorChannels) + c];
                    sample = a == 0 ? (byte)White
                        : matted ? (byte)Math.Clamp((((sample - White) * 255) + (a * White) + (a / 2)) / a, 0, 255)
                        : sample;
                }
            }
        }
        if (alpha is not null && alpha.AsSpan().IndexOfAnyExcept((byte)255) < 0)
        {
            alpha = null;
        }
        switch (mode)
        {
            case 2:
                // Indexed: 256 RGB entries stored as all reds, all greens, all blues.
                if (colorModeData.Length < 768)
                {
                    throw new InvalidDataException("Photoshop palette is missing.");
                }
                var rgb = new byte[count * 3];
                for (var i = 0; i < count; i++)
                {
                    var index = samples[i];
                    rgb[i * 3] = colorModeData[index];
                    rgb[(i * 3) + 1] = colorModeData[256 + index];
                    rgb[(i * 3) + 2] = colorModeData[512 + index];
                    if (index == transparentIndex)
                    {
                        alpha ??= Enumerable.Repeat((byte)255, count).ToArray();
                        alpha[i] = 0;
                    }
                }
                return new DecodedImage(width, height, ImageColor.Rgb, rgb, alpha);
            case 3:
                return new DecodedImage(width, height, ImageColor.Rgb, samples, alpha);
            case 4:
                // Photoshop stores CMYK inverted (255 = no ink); PDF's DeviceCMYK is 0 = no ink.
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = (byte)(255 - samples[i]);
                }
                return new DecodedImage(width, height, ImageColor.Cmyk, samples, alpha);
            default:
                return new DecodedImage(width, height, ImageColor.Gray, samples, alpha);
        }
    }

    // ---- layers ----------------------------------------------------------------------------------------------------

    private sealed class Layer
    {
        public string Name = string.Empty;
        public int Top, Left, Bottom, Right;
        public List<(int Id, long Length)> Channels = [];
        public long DataOffset; // first channel's data
        public string Blend = "norm";
        public int Opacity = 255;
        public int Fill = 255;
        public bool Clipping;
        public bool Hidden;
        public int Section; // lsct: 0 layer, 1/2 open/closed group, 3 group end (bottom bound)
        public string? Unsupported; // why this layer cannot be composited exactly
        public Layer? Parent;
        public List<Layer> Children = []; // top first, for groups
    }

    private static readonly HashSet<string> AdjustmentKeys =
    [
        "SoCo", "GdFl", "PtFl", "brit", "levl", "curv", "expA", "vibA", "hue ", "hue2", "blnc", "blwh", "phfl", "mixr",
        "clrL", "nvrt", "post", "thrs", "grdm", "selc",
    ];

    private static readonly HashSet<string> LongKeysInPsb =
    [
        "LMsk", "Lr16", "Lr32", "Layr", "Mt16", "Mt32", "Mtrn", "Alph", "FMsk", "lnk2", "FEid", "FXid", "PxSD",
    ];

    /// <summary>The layer records (bottom first) and whether the merged image carries transparency; null without layers.</summary>
    private List<Layer>? ReadLayerSection(Reader section, out bool mergedTransparency)
    {
        mergedTransparency = false;
        if (section.End - section.Position < 4)
        {
            return null;
        }
        var infoLength = big ? section.U64() : section.U32();
        var infoStart = section.Position;
        section.Skip(infoLength);
        if (infoLength > 0)
        {
            return ReadLayerInfo(new Reader(data, infoStart, infoStart + infoLength), out mergedTransparency);
        }
        // 16- and 32-bit documents keep their layers in a tagged block after the global mask info.
        if (section.Position + 4 > section.End)
        {
            return null;
        }
        var maskLength = section.U32();
        section.Skip(Math.Min(maskLength, section.End - section.Position));
        while (section.Position + 12 <= section.End)
        {
            var signature = section.Bytes(4);
            var key = System.Text.Encoding.ASCII.GetString(section.Bytes(4));
            if (!signature.SequenceEqual("8BIM"u8) && !signature.SequenceEqual("8B64"u8))
            {
                return null;
            }
            var blockLength = big && LongKeysInPsb.Contains(key) ? section.U64() : section.U32();
            var start = section.Position;
            section.Skip(blockLength);
            if (key is "Lr16" or "Lr32" or "Layr")
            {
                return ReadLayerInfo(new Reader(data, start, start + blockLength), out mergedTransparency);
            }
            // Blocks are padded to a multiple of 4.
            section.Position = Math.Min(section.End, start + ((blockLength + 3) & ~3L));
        }
        return null;
    }

    private List<Layer> ReadLayerInfo(Reader info, out bool mergedTransparency)
    {
        var count = info.I16();
        mergedTransparency = count < 0;
        count = Math.Abs(count);
        var layers = new List<Layer>(count);
        for (var i = 0; i < count; i++)
        {
            var layer = new Layer
            {
                Top = info.I32(),
                Left = info.I32(),
                Bottom = info.I32(),
                Right = info.I32(),
            };
            var channelCount = info.U16();
            if (channelCount > 56)
            {
                throw new InvalidDataException("Photoshop layer with too many channels.");
            }
            for (var c = 0; c < channelCount; c++)
            {
                layer.Channels.Add((info.I16(), big ? info.U64() : info.U32()));
            }
            if (!info.Bytes(4).SequenceEqual("8BIM"u8))
            {
                throw new InvalidDataException("Photoshop layer record is corrupt.");
            }
            layer.Blend = System.Text.Encoding.ASCII.GetString(info.Bytes(4));
            layer.Opacity = info.U8();
            layer.Clipping = info.U8() != 0;
            layer.Hidden = (info.U8() & 2) != 0;
            info.Skip(1);
            var extraLength = info.U32();
            var extraEnd = info.Position + extraLength;
            info.Need(extraLength);
            var extra = new Reader(data, info.Position, extraEnd);
            var maskLength = extra.U32();
            extra.Skip(maskLength);
            var rangesLength = extra.U32();
            extra.Skip(rangesLength);
            var nameLength = extra.U8();
            layer.Name = System.Text.Encoding.Latin1.GetString(extra.Bytes(nameLength));
            extra.Skip(((nameLength + 1 + 3) & ~3) - (nameLength + 1));
            while (extra.Position + 12 <= extra.End)
            {
                var signature = extra.Bytes(4);
                if (!signature.SequenceEqual("8BIM"u8) && !signature.SequenceEqual("8B64"u8))
                {
                    break;
                }
                var key = System.Text.Encoding.ASCII.GetString(extra.Bytes(4));
                var blockLength = big && LongKeysInPsb.Contains(key) ? extra.U64() : extra.U32();
                var block = extra.Bytes(Math.Min(blockLength, extra.End - extra.Position));
                ReadLayerBlock(layer, key, block);
                // Blocks are padded to an even length.
                extra.Position = Math.Min(extra.End, extra.Position + (blockLength - block.Length) + (blockLength & 1));
            }
            info.Position = extraEnd;
            if (maskLength > 0 && layer.Channels.Exists(channel => channel.Id is -2 or -3))
            {
                layer.Unsupported ??= "a layer mask";
            }
            layers.Add(layer);
        }
        // Channel image data follows the records, layer by layer, channel by channel.
        foreach (var layer in layers)
        {
            layer.DataOffset = info.Position;
            foreach (var (_, channelLength) in layer.Channels)
            {
                info.Skip(channelLength);
            }
        }
        return layers;
    }

    private static void ReadLayerBlock(Layer layer, string key, ReadOnlySpan<byte> block)
    {
        switch (key)
        {
            case "luni" when block.Length >= 4:
                var characters = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(block), (uint)(block.Length - 4) / 2);
                layer.Name = System.Text.Encoding.BigEndianUnicode.GetString(block.Slice(4, characters * 2)).TrimEnd('\0');
                break;
            case "lsct" or "lsdk" when block.Length >= 4:
                layer.Section = (int)BinaryPrimitives.ReadUInt32BigEndian(block);
                if (block.Length >= 12 && block.Slice(4, 4).SequenceEqual("8BIM"u8))
                {
                    layer.Blend = System.Text.Encoding.ASCII.GetString(block.Slice(8, 4));
                }
                break;
            case "iOpa" when block.Length >= 1:
                layer.Fill = block[0];
                break;
            case "lfx2" or "lrFX" or "lmfx":
                layer.Unsupported ??= "layer effects";
                break;
            case "vmsk" or "vsms":
                layer.Unsupported ??= "a vector mask";
                break;
            default:
                if (AdjustmentKeys.Contains(key))
                {
                    layer.Unsupported ??= "an adjustment or fill layer";
                }
                break;
        }
    }

    /// <summary>
    /// Composites the layers bottom to top with the overridden visibilities (normal blending: colour over colour by
    /// opacity times fill opacity times the layer's transparency). Null, with the reason, when a visible layer needs more.
    /// </summary>
    private DecodedImage? Composite(List<Layer> records, IReadOnlyList<PsdLayerOverride> overrides, out string? unsupported)
    {
        unsupported = null;
        // The tree, top first: a group's bounding divider (section 3) comes below its layers, its folder record above.
        var root = new Layer { Name = string.Empty };
        var current = root;
        var order = new List<Layer>();
        foreach (var record in records)
        {
            if (record.Section == 3)
            {
                var group = new Layer { Parent = current };
                current.Children.Insert(0, group);
                current = group;
                continue;
            }
            if (record.Section is 1 or 2 && current.Parent is not null)
            {
                // The folder record carries the group's name, visibility, blend mode and opacity.
                (current.Name, current.Hidden, current.Blend, current.Opacity, current.Unsupported, current.Section) =
                    (record.Name, record.Hidden, record.Blend, record.Opacity, record.Unsupported, record.Section);
                current = current.Parent;
                continue;
            }
            record.Parent = current;
            current.Children.Insert(0, record);
            order.Add(record);
        }
        foreach (var change in overrides)
        {
            var node = root;
            foreach (var (name, occurrence) in change.Path)
            {
                node = node.Children.Where(child => child.Name == name).ElementAtOrDefault(occurrence);
                if (node is null)
                {
                    break;
                }
            }
            if (node is null || node == root)
            {
                unsupported = $"layer '{string.Join('/', change.Path.Select(step => step.Name))}' is not in the file";
                return null;
            }
            node.Hidden = !change.Visible;
        }
        if ((long)width * height > MaxCompositePixels)
        {
            unsupported = $"the image is too large to composite its layers ({width}x{height} pixels)";
            return null;
        }
        var colorChannels = ColorChannels;
        var count = width * height;
        var samples = new byte[count * colorChannels];
        var coverage = new float[count];
        foreach (var layer in order)
        {
            if (!Visible(layer))
            {
                continue;
            }
            for (var group = layer.Parent; group is not null && group != root; group = group.Parent)
            {
                if (group.Unsupported is { } reason || (group.Blend is not ("pass" or "norm")) || group.Opacity != 255)
                {
                    unsupported = $"group '{group.Name}' uses {group.Unsupported ?? (group.Blend is not ("pass" or "norm") ? $"blend mode '{group.Blend.Trim()}'" : "group opacity")}";
                    return null;
                }
            }
            if (layer.Unsupported is { } why || layer.Blend != "norm" || layer.Clipping)
            {
                unsupported = $"layer '{layer.Name}' uses {layer.Unsupported ?? (layer.Clipping ? "a clipping mask" : $"blend mode '{layer.Blend.Trim()}'")}";
                return null;
            }
            if (mode is 0 or 2)
            {
                unsupported = "bitmap and indexed layers are not composited";
                return null;
            }
            DrawLayer(layer, colorChannels, samples, coverage);
        }
        var alpha = new byte[count];
        for (var i = 0; i < count; i++)
        {
            alpha[i] = (byte)Math.Round(coverage[i] * 255);
        }
        return Finish(samples, alpha, matted: false);

        static bool Visible(Layer layer)
        {
            for (var node = layer; node is not null; node = node.Parent)
            {
                if (node.Hidden)
                {
                    return false;
                }
            }
            return true;
        }
    }

    private void DrawLayer(Layer layer, int colorChannels, byte[] color, float[] coverage)
    {
        var layerWidth = (long)layer.Right - layer.Left;
        var layerHeight = (long)layer.Bottom - layer.Top;
        if (layerWidth <= 0 || layerHeight <= 0)
        {
            return;
        }
        if (layerWidth * layerHeight > DecodedImage.MaxPixels)
        {
            throw new InvalidDataException("Photoshop layer is too large.");
        }
        var (w, h) = ((int)layerWidth, (int)layerHeight);
        var planes = new byte[colorChannels][];
        byte[]? transparency = null;
        var offset = layer.DataOffset;
        foreach (var (id, channelLength) in layer.Channels)
        {
            if (id >= 0 && id < colorChannels)
            {
                planes[id] = ReadLayerChannel(offset, channelLength, w, h);
            }
            else if (id == -1)
            {
                transparency = ReadLayerChannel(offset, channelLength, w, h);
            }
            offset += channelLength;
        }
        if (planes.Any(plane => plane is null))
        {
            throw new InvalidDataException($"Photoshop layer '{layer.Name}' lacks a colour channel.");
        }
        var strength = layer.Opacity / 255f * (layer.Fill / 255f);
        var white = 255f; // RGB and grey: white; CMYK (inverted here): no ink
        for (var y = Math.Max(0, layer.Top); y < Math.Min(height, layer.Bottom); y++)
        {
            for (var x = Math.Max(0, layer.Left); x < Math.Min(width, layer.Right); x++)
            {
                var source = ((y - layer.Top) * w) + (x - layer.Left);
                var a = strength * (transparency is null ? 1f : transparency[source] / 255f);
                if (a <= 0)
                {
                    continue;
                }
                var target = (y * width) + x;
                var below = coverage[target];
                var result = a + (below * (1 - a));
                for (var c = 0; c < colorChannels; c++)
                {
                    ref var value = ref color[(target * colorChannels) + c];
                    var under = below > 0 ? value : white;
                    value = (byte)Math.Clamp(MathF.Round(((planes[c][source] * a) + (under * below * (1 - a))) / result), 0, 255);
                }
                coverage[target] = result;
            }
        }
    }

    /// <summary>One channel of a layer at 8 bits: raw, RLE, or ZIP with or without prediction.</summary>
    private byte[] ReadLayerChannel(long offset, long channelLength, int w, int h)
    {
        var reader = new Reader(data, offset, offset + channelLength);
        reader.Need(channelLength);
        var compression = reader.U16();
        var bytesPerSample = depth / 8;
        var rowBytes = w * bytesPerSample;
        var needed = (long)rowBytes * h;
        var held = reader.End - reader.Position;
        var possible = compression switch
        {
            0 => held,
            1 => (held - ((long)h * (big ? 4 : 2))) * MaxPackBitsRatio,
            2 or 3 => held * MaxDeflateRatio,
            _ => throw new InvalidDataException($"Photoshop layer compression {compression} is not supported."),
        };
        if (possible < needed)
        {
            throw new InvalidDataException("Photoshop layer channel is shorter than its size needs.");
        }
        var plane = new byte[needed];
        switch (compression)
        {
            case 0:
                reader.Bytes(plane.Length).CopyTo(plane);
                break;
            case 1:
                var lengths = new long[h];
                for (var y = 0; y < h; y++)
                {
                    lengths[y] = big ? reader.U32() : reader.U16();
                }
                for (var y = 0; y < h; y++)
                {
                    TiffDecoder.PackBits(reader.Bytes(lengths[y]), rowBytes).CopyTo(plane.AsSpan(y * rowBytes));
                }
                break;
            case 2 or 3:
                using (var zlib = new ZLibStream(new MemoryStream(data, (int)reader.Position, (int)(reader.End - reader.Position), writable: false), CompressionMode.Decompress))
                {
                    zlib.ReadAtLeast(plane, plane.Length, throwOnEndOfStream: false);
                }
                if (compression == 3)
                {
                    // Prediction: each sample stored as the difference from the one to its left (16-bit for 16-bit data).
                    for (var y = 0; y < h; y++)
                    {
                        var row = plane.AsSpan(y * rowBytes, rowBytes);
                        if (bytesPerSample == 1)
                        {
                            for (var i = 1; i < row.Length; i++)
                            {
                                row[i] += row[i - 1];
                            }
                        }
                        else
                        {
                            for (var i = 2; i + 1 < row.Length; i += 2)
                            {
                                BinaryPrimitives.WriteUInt16BigEndian(row[i..], (ushort)(BinaryPrimitives.ReadUInt16BigEndian(row[i..]) + BinaryPrimitives.ReadUInt16BigEndian(row[(i - 2)..])));
                            }
                        }
                    }
                }
                break;
            default:
                throw new InvalidDataException($"Photoshop layer compression {compression} is not supported.");
        }
        if (bytesPerSample == 1)
        {
            return plane;
        }
        var reduced = new byte[w * h];
        for (var i = 0; i < reduced.Length; i++)
        {
            reduced[i] = Reduce(plane[2 * i], plane[(2 * i) + 1]);
        }
        return reduced;
    }
}
