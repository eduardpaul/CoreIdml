using System.Buffers.Binary;

namespace CoreIdml.Dom;

/// <summary>Image file type as InDesign names it in links.</summary>
public sealed record ImageFormat(string TypeName)
{
    public static readonly ImageFormat Jpeg = new("$ID/JPEG");
    public static readonly ImageFormat Png = new("$ID/Portable Network Graphics (PNG)");
    public static readonly ImageFormat Tiff = new("$ID/TIFF");
    public static readonly ImageFormat Photoshop = new("$ID/Photoshop");
}

/// <summary>
/// An image to place: where InDesign will find it (the link) and its pixel size and resolution, which set its
/// size on the page. IDML links images, it does not embed them, so the file must be reachable from the machine
/// that opens the document.
/// </summary>
public sealed record ImageSource(string LinkUri, int PixelWidth, int PixelHeight, double DpiX, double DpiY, ImageFormat Format)
{
    /// <summary>File size in bytes (informational, written to the link).</summary>
    public long FileSize { get; init; }

    /// <summary>
    /// The image's colour as InDesign records it in the placed image's <c>Space</c>: <c>$ID/#Links_RGB</c> (also for
    /// JPEG and PNG, whatever their colour), <c>$ID/#Links_CMYK</c>, <c>$ID/#Links_Grayscale</c> or
    /// <c>$ID/#Links_Black and White</c> for TIFF and PSD (as 05-image-formats records them).
    /// </summary>
    public string Space { get; init; } = RgbSpace;

    internal const string RgbSpace = "$ID/#Links_RGB";

    /// <summary>
    /// EXIF orientation of a JPEG (1 = upright; 6 = camera held upright, pixels stored sideways; 3, 8 and the mirrored
    /// 2, 4, 5, 7). Placing applies it in the image transform, as InDesign does when it places such a photo.
    /// </summary>
    public int Orientation { get; init; } = 1;

    /// <summary>True when the orientation swaps width and height (5–8).</summary>
    public bool IsSideways => Orientation is >= 5 and <= 8;

    /// <summary>Width on the page at 100% once the orientation is applied.</summary>
    public double UprightWidthPoints => IsSideways ? HeightPoints : WidthPoints;

    /// <summary>Height on the page at 100% once the orientation is applied.</summary>
    public double UprightHeightPoints => IsSideways ? WidthPoints : HeightPoints;

    /// <summary>Maps the stored image (0..<see cref="WidthPoints"/>, 0..<see cref="HeightPoints"/>) onto the upright image.</summary>
    public Matrix OrientationTransform
    {
        get
        {
            double w = WidthPoints, h = HeightPoints;
            return Orientation switch
            {
                2 => new Matrix(-1, 0, 0, 1, w, 0),
                3 => new Matrix(-1, 0, 0, -1, w, h),
                4 => new Matrix(1, 0, 0, -1, 0, h),
                5 => new Matrix(0, 1, 1, 0, 0, 0),
                6 => new Matrix(0, 1, -1, 0, h, 0),
                7 => new Matrix(0, -1, -1, 0, h, w),
                8 => new Matrix(0, -1, 1, 0, 0, w),
                _ => Matrix.Identity,
            };
        }
    }

    public double WidthPoints => PixelWidth * Units.PointsPerInch / DpiX;

    public double HeightPoints => PixelHeight * Units.PointsPerInch / DpiY;

    /// <summary>Reads size and resolution from a local JPEG, PNG, TIFF or PSD; the link points at its absolute path.</summary>
    public static ImageSource FromFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        using var stream = File.OpenRead(fullPath);
        return FromStream(stream, ToLinkUri(fullPath)) with { FileSize = stream.Length };
    }

    /// <summary>Reads size and resolution from image bytes, linking to <paramref name="linkUri"/>.</summary>
    public static ImageSource FromBytes(ReadOnlySpan<byte> data, string linkUri)
    {
        var info = ImageHeader.Read(data) ?? throw Unreadable();
        return FromHeader(info, linkUri) with { FileSize = data.Length };
    }

    public static ImageSource FromStream(Stream stream, string linkUri)
    {
        ArgumentNullException.ThrowIfNull(stream);
        // Headers sit at the start of the file; JPEG metadata (EXIF) can push SOF past 64 KB, so read up to 1 MB.
        var start = stream.CanSeek ? stream.Position : 0;
        var buffer = new byte[Math.Min(stream.CanSeek ? stream.Length - stream.Position : 1 << 20, 1 << 20)];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (stream.CanSeek && (ImageHeader.IsTiff(buffer.AsSpan(0, read)) || ImageHeader.IsPsd(buffer.AsSpan(0, read))))
        {
            // A TIFF's directory may sit anywhere, often after the image data (at the end of the file); a PSD's
            // resolution may come after a large colour table or thumbnail.
            byte[]? ReadAt(long offset, int count)
            {
                if (offset < 0 || count < 0 || start + offset + count > stream.Length)
                {
                    return null;
                }
                stream.Position = start + offset;
                var bytes = new byte[count];
                return stream.ReadAtLeast(bytes, count, throwOnEndOfStream: false) == count ? bytes : null;
            }
            var info = (ImageHeader.IsTiff(buffer.AsSpan(0, read)) ? ImageHeader.ReadTiff(ReadAt) : ImageHeader.ReadPsd(ReadAt)) ?? throw Unreadable();
            return FromHeader(info, linkUri) with { FileSize = stream.Length - start };
        }
        return FromBytes(buffer.AsSpan(0, read), linkUri);
    }

    private static ImageSource FromHeader(ImageHeader info, string linkUri) =>
        new(linkUri, info.Width, info.Height, info.DpiX, info.DpiY, info.Format) { Orientation = info.Orientation, Space = info.Space ?? RgbSpace };

    private static IdmlException Unreadable() =>
        new(IdmlErrorKind.Unsupported, "Unsupported image: only JPEG, PNG, TIFF and PSD headers can be read.");

    /// <summary>
    /// The link URI InDesign uses for a local path: <c>file:C:/dir/a.jpg</c> on Windows (as InDesign for Windows writes
    /// it), <c>file:/home/me/a.jpg</c> elsewhere; spaces and other reserved characters percent-encoded.
    /// </summary>
    public static string ToLinkUri(string path)
    {
        var uri = new Uri(Path.GetFullPath(path));
        return "file:" + uri.AbsolutePath;
    }

    private static readonly System.Buffers.SearchValues<char> SchemeCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+.-");

    /// <summary>Keeps a value that is already a URI (<c>file:…</c>, <c>http://…</c>); converts a local path.</summary>
    public static string ToLinkUriOrKeep(string uriOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uriOrPath);
        // A scheme of 2+ letters followed by ":" (so "C:\x" is a path, "file:/x" and "https://x" are URIs).
        var colon = uriOrPath.IndexOf(':', StringComparison.Ordinal);
        var isUri = colon >= 2 && uriOrPath.AsSpan(0, colon).IndexOfAnyExcept(SchemeCharacters) < 0;
        return isUri ? uriOrPath : ToLinkUri(uriOrPath);
    }
}

internal readonly record struct ImageHeader(int Width, int Height, double DpiX, double DpiY, ImageFormat Format, int Orientation = 1, string? Space = null)
{
    public static bool IsTiff(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && ((data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42));

    public static bool IsPsd(ReadOnlySpan<byte> data) =>
        data.Length >= 26 && data[..4].SequenceEqual("8BPS"u8) && data[4] == 0 && data[5] is 1 or 2;

    public static ImageHeader? Read(ReadOnlySpan<byte> data)
    {
        if (IsTiff(data) || IsPsd(data))
        {
            var copy = data.ToArray();
            byte[]? ReadAt(long offset, int count) => offset >= 0 && count >= 0 && offset + count <= copy.Length ? copy.AsSpan((int)offset, count).ToArray() : null;
            return IsTiff(data) ? ReadTiff(ReadAt) : ReadPsd(ReadAt);
        }
        if (data.Length >= 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return ReadPng(data);
        }
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            return ReadJpeg(data);
        }
        return null;
    }

    private static ImageHeader? ReadPng(ReadOnlySpan<byte> data)
    {
        var width = BinaryPrimitives.ReadInt32BigEndian(data[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(data[20..]);
        double dpiX = 72, dpiY = 72;
        // Chunks: length(4) type(4) data crc(4). pHYs: ppu x, ppu y, unit (1 = metre).
        var offset = 8;
        while (offset + 8 <= data.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
            var type = data.Slice(offset + 4, 4);
            if (length < 0 || offset + 12 + length > data.Length)
            {
                break;
            }
            if (type.SequenceEqual("pHYs"u8) && length >= 9 && data[offset + 8 + 8] == 1)
            {
                // Pixels per metre lose precision (144 dpi is stored as 5669 ppm); round like InDesign displays it.
                dpiX = Math.Round(BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 8)..]) * 0.0254, 1);
                dpiY = Math.Round(BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 12)..]) * 0.0254, 1);
            }
            if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
            {
                break;
            }
            offset += 12 + length;
        }
        return new ImageHeader(width, height, Sane(dpiX), Sane(dpiY), ImageFormat.Png);
    }

    private static ImageHeader? ReadJpeg(ReadOnlySpan<byte> data)
    {
        double dpiX = 72, dpiY = 72;
        var orientation = 1;
        var offset = 2;
        while (offset + 4 <= data.Length)
        {
            if (data[offset] != 0xFF)
            {
                offset++;
                continue;
            }
            var marker = data[offset + 1];
            if (marker is 0xFF)
            {
                offset++;
                continue;
            }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                offset += 2;
                continue;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            var segment = data.Slice(offset + 4, Math.Min(length - 2, data.Length - offset - 4));
            if (marker == 0xE0 && segment.Length >= 12 && segment[..5].SequenceEqual("JFIF\0"u8))
            {
                var unit = segment[7];
                var x = BinaryPrimitives.ReadUInt16BigEndian(segment[8..]);
                var y = BinaryPrimitives.ReadUInt16BigEndian(segment[10..]);
                if (unit == 1)
                {
                    (dpiX, dpiY) = (x, y);
                }
                else if (unit == 2)
                {
                    (dpiX, dpiY) = (x * 2.54, y * 2.54);
                }
            }
            if (marker == 0xE1 && segment.Length >= 14 && segment[..6].SequenceEqual("Exif\0\0"u8))
            {
                orientation = ExifOrientation(segment[6..]);
            }
            // SOF0..SOF15 except DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC && segment.Length >= 5)
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
                return new ImageHeader(width, height, Sane(dpiX), Sane(dpiY), ImageFormat.Jpeg, orientation);
            }
            if (marker == 0xDA)
            {
                break;
            }
            offset += 2 + length;
        }
        return null;
    }

    /// <summary>The Orientation tag (0x0112) of IFD0 in an EXIF TIFF block; 1 when absent or unreadable.</summary>
    private static int ExifOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return 1;
        }
        var little = tiff[0] == (byte)'I';
        int U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        var ifd = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (ifd + 2 > (uint)tiff.Length)
        {
            return 1;
        }
        var count = U16(tiff[(int)ifd..]);
        for (var i = 0; i < count; i++)
        {
            var entry = (int)ifd + 2 + (i * 12);
            if (entry + 12 > tiff.Length)
            {
                break;
            }
            if (U16(tiff[entry..]) == 0x0112)
            {
                var value = U16(tiff[(entry + 8)..]);
                return value is >= 1 and <= 8 ? value : 1;
            }
        }
        return 1;
    }

    /// <summary>
    /// Size, resolution and colour of a TIFF's first image, from its directory (read through <paramref name="readAt"/>:
    /// offset, length to bytes, or null past the end). Resolution in inches or centimetres; none (unit 1) is 72 ppi.
    /// </summary>
    internal static ImageHeader? ReadTiff(Func<long, int, byte[]?> readAt)
    {
        if (readAt(0, 8) is not { } header)
        {
            return null;
        }
        var little = header[0] == (byte)'I';
        uint U32(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        int U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        var directory = U32(header.AsSpan(4));
        if (readAt(directory, 2) is not { } countBytes)
        {
            return null;
        }
        var count = U16(countBytes);
        if (readAt(directory + 2, count * 12) is not { } entries)
        {
            return null;
        }
        long width = 0, height = 0, photometric = -1, samples = 1, bits = 1, unit = 2;
        double? resolutionX = null, resolutionY = null;
        for (var i = 0; i < count; i++)
        {
            var entry = entries.AsSpan(i * 12, 12);
            var tag = U16(entry);
            var type = U16(entry[2..]);
            var valueCount = U32(entry[4..]);
            // The first value of a SHORT or LONG entry: in the entry when it fits, else at the offset it holds.
            var value = type == 3 ? U16(entry[8..]) : (long)U32(entry[8..]);
            if (type == 3 && valueCount > 2)
            {
                value = readAt(U32(entry[8..]), 2) is { } first ? U16(first) : 0;
            }
            switch (tag)
            {
                case 256:
                    width = value;
                    break;
                case 257:
                    height = value;
                    break;
                case 258:
                    bits = value;
                    break;
                case 262:
                    photometric = value;
                    break;
                case 277:
                    samples = value;
                    break;
                case 282 or 283 when type == 5 && readAt(U32(entry[8..]), 8) is { } rational && U32(rational.AsSpan(4)) != 0:
                    var resolution = U32(rational) / (double)U32(rational.AsSpan(4));
                    if (tag == 282)
                    {
                        resolutionX = resolution;
                    }
                    else
                    {
                        resolutionY = resolution;
                    }
                    break;
                case 296:
                    unit = value;
                    break;
            }
        }
        if (width is <= 0 or > int.MaxValue || height is <= 0 or > int.MaxValue)
        {
            return null;
        }
        var factor = unit switch { 3 => 2.54, 2 => 1.0, _ => 0.0 };
        var dpiX = factor > 0 && resolutionX is { } x ? x * factor : 72;
        var dpiY = factor > 0 && resolutionY is { } y ? y * factor : dpiX;
        var space = photometric switch
        {
            5 => "$ID/#Links_CMYK",
            0 or 1 when bits == 1 && samples == 1 => "$ID/#Links_Black and White",
            0 or 1 => "$ID/#Links_Grayscale",
            _ => "$ID/#Links_RGB",
        };
        return new ImageHeader((int)width, (int)height, Sane(Math.Round(dpiX, 3)), Sane(Math.Round(dpiY, 3)), ImageFormat.Tiff, Space: space);
    }

    /// <summary>
    /// Size, resolution and colour of a Photoshop file (PSD or PSB): the header, and the ResolutionInfo resource
    /// (0x03ED, always pixels per inch as 16.16 fixed point, whatever unit it is displayed in); none is 72 ppi, as
    /// InDesign shows the layered PSDs of 05-image-formats (<c>ActualPpi="72 72"</c>).
    /// </summary>
    internal static ImageHeader? ReadPsd(Func<long, int, byte[]?> readAt)
    {
        if (readAt(0, 30) is not { } header)
        {
            return null;
        }
        var height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(14));
        var width = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(18));
        var mode = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(24));
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
        {
            return null;
        }
        double dpiX = 72, dpiY = 72;
        long offset = 26 + 4 + BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(26));
        if (readAt(offset, 4) is { } lengthBytes)
        {
            var end = offset + 4 + BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
            offset += 4;
            // Resource blocks: "8BIM", id, padded Pascal name, size, data padded to even.
            for (var blocks = 0; blocks < 10_000 && offset + 12 <= end && readAt(offset, 7) is { } block && block.AsSpan(0, 4).SequenceEqual("8BIM"u8); blocks++)
            {
                var id = BinaryPrimitives.ReadUInt16BigEndian(block.AsSpan(4));
                var nameLength = block[6];
                var sizeAt = offset + 6 + nameLength + 1 + ((nameLength + 1) % 2);
                if (readAt(sizeAt, 4) is not { } sizeBytes)
                {
                    break;
                }
                var size = BinaryPrimitives.ReadUInt32BigEndian(sizeBytes);
                if (id == 0x03ED && size >= 16 && readAt(sizeAt + 4, 16) is { } resolution)
                {
                    dpiX = BinaryPrimitives.ReadUInt32BigEndian(resolution) / 65536.0;
                    dpiY = BinaryPrimitives.ReadUInt32BigEndian(resolution.AsSpan(8)) / 65536.0;
                    break;
                }
                offset = sizeAt + 4 + size + (size % 2);
            }
        }
        var space = mode switch
        {
            0 => "$ID/#Links_Black and White",
            1 or 8 => "$ID/#Links_Grayscale",
            4 => "$ID/#Links_CMYK",
            _ => "$ID/#Links_RGB",
        };
        return new ImageHeader((int)width, (int)height, Sane(Math.Round(dpiX, 3)), Sane(Math.Round(dpiY, 3)), ImageFormat.Photoshop, Space: space);
    }

    private static double Sane(double dpi) => dpi is >= 1 and <= 100_000 ? dpi : 72;
}
