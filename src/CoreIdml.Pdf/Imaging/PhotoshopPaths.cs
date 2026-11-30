using System.Buffers.Binary;
using System.Text;

namespace CoreIdml.Pdf.Imaging;

/// <summary>One knot of a Photoshop path: the anchor and its two Bézier handles, as fractions of the image's size.</summary>
internal readonly record struct PhotoshopKnot(double X, double Y, double InX, double InY, double OutX, double OutY);

/// <summary>One sub-path of a Photoshop path.</summary>
internal sealed record PhotoshopSubpath(bool Closed, IReadOnlyList<PhotoshopKnot> Knots);

/// <summary>A path saved in an image file (<c>8BIM</c> image resource 2000 to 2997), by its name in the Paths panel.</summary>
internal sealed record PhotoshopPath(int Id, string Name, IReadOnlyList<PhotoshopSubpath> Subpaths);

/// <summary>
/// The paths Photoshop saves with an image (from memory of Adobe's Photoshop File Formats specification; no sample
/// places an image with one): the image resources of a PSD (section 3 of the file), of a TIFF (tag 34377) and of a
/// JPEG (<c>APP13</c> segments starting <c>Photoshop 3.0</c>). Each path is resource 2000 to 2997, named by the
/// resource's Pascal string, and is a list of 26-byte records: a length record (selector 0 closed, 3 open) giving the
/// knots of the sub-path that follows, then its knots (1 and 2 closed, 4 and 5 open), each three points (the handle
/// before the anchor, the anchor, the handle after it) as vertical then horizontal 8.24 fixed-point fractions of the
/// image's height and width. Resource 2999 names the path saved as the file's clipping path.
/// </summary>
/// <remarks>
/// The data is untrusted: every count is bounded by the bytes that hold it, and a malformed file gives fewer (or no)
/// paths, never an exception or an allocation larger than the file.
/// </remarks>
internal static class PhotoshopPaths
{
    private const int RecordSize = 26;
    private const int ClippingPathNameId = 2999;
    private const int TiffPhotoshopTag = 34377;

    /// <summary>The paths saved in the file (PSD, TIFF or JPEG), and the name of the one saved as its clipping path.</summary>
    public static IReadOnlyList<PhotoshopPath> Read(ReadOnlySpan<byte> file, out string? clippingPathName)
    {
        clippingPathName = null;
        var paths = new List<PhotoshopPath>();
        try
        {
            if (PsdDecoder.IsPsd(file))
            {
                ReadBlocks(PsdResources(file), paths, ref clippingPathName);
            }
            else if (TiffDecoder.IsTiff(file))
            {
                ReadBlocks(TiffResources(file), paths, ref clippingPathName);
            }
            else if (file.Length >= 4 && file[0] == 0xFF && file[1] == 0xD8)
            {
                ReadBlocks(JpegResources(file), paths, ref clippingPathName);
            }
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            // Defensive: the readers check every length first.
        }
        return paths;
    }

    /// <summary>The path named <paramref name="name"/> (as InDesign's <c>AppliedPathName</c>), else the one at <paramref name="index"/> in file order.</summary>
    public static PhotoshopPath? Find(IReadOnlyList<PhotoshopPath> paths, string? name, int index)
    {
        if (!string.IsNullOrEmpty(name) && paths.FirstOrDefault(path => path.Name == name) is { } named)
        {
            return named;
        }
        return string.IsNullOrEmpty(name) && index >= 0 && index < paths.Count ? paths[index] : null;
    }

    // ---- where the image resources are ---------------------------------------------------------------------------

    private static ReadOnlySpan<byte> PsdResources(ReadOnlySpan<byte> file)
    {
        // Header (26 bytes), colour mode data (length + data), then the image resources (length + blocks).
        if (file.Length < 30)
        {
            return default;
        }
        var colorMode = BinaryPrimitives.ReadUInt32BigEndian(file[26..]);
        var at = 30L + colorMode;
        if (at + 4 > file.Length)
        {
            return default;
        }
        var length = BinaryPrimitives.ReadUInt32BigEndian(file[(int)at..]);
        at += 4;
        return file[(int)at..(int)Math.Min(file.Length, at + length)];
    }

    private static ReadOnlySpan<byte> TiffResources(ReadOnlySpan<byte> file)
    {
        var little = file[0] == 'I';
        uint U32(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        ushort U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        long directory = U32(file[4..]);
        if (directory < 8 || directory + 2 > file.Length)
        {
            return default;
        }
        int count = U16(file[(int)directory..]);
        for (var i = 0; i < count; i++)
        {
            var entry = directory + 2 + (i * 12L);
            if (entry + 12 > file.Length)
            {
                return default;
            }
            var span = file[(int)entry..];
            if (U16(span) != TiffPhotoshopTag)
            {
                continue;
            }
            // BYTE or UNDEFINED (LONG in some writers): the count is in units of the type.
            var unit = U16(span[2..]) switch
            {
                1 or 7 => 1L,
                4 => 4L,
                _ => 0L,
            };
            var size = unit * U32(span[4..]);
            if (size <= 4)
            {
                return size <= 0 ? default : span.Slice(8, (int)size);
            }
            long offset = U32(span[8..]);
            return offset + size > file.Length ? default : file.Slice((int)offset, (int)size);
        }
        return default;
    }

    private static ReadOnlySpan<byte> JpegResources(ReadOnlySpan<byte> file)
    {
        // The resources may be split over several APP13 segments (64 KB each): joined in file order.
        var prefix = "Photoshop 3.0\0"u8;
        byte[]? joined = null;
        var used = 0;
        var at = 2;
        while (at + 4 <= file.Length && file[at] == 0xFF)
        {
            var marker = file[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            if (marker is 0xD9 or 0xDA)
            {
                break;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(file[(at + 2)..]);
            if (length < 2 || at + 2 + length > file.Length)
            {
                break;
            }
            var segment = file.Slice(at + 4, length - 2);
            if (marker == 0xED && segment.StartsWith(prefix))
            {
                var data = segment[prefix.Length..];
                joined ??= new byte[Math.Min(file.Length, 1 << 24)];
                var take = Math.Min(data.Length, joined.Length - used);
                data[..take].CopyTo(joined.AsSpan(used));
                used += take;
            }
            at += 2 + length;
        }
        return joined is null ? default : joined.AsSpan(0, used);
    }

    // ---- the resource blocks and the path records ------------------------------------------------------------------

    private static void ReadBlocks(ReadOnlySpan<byte> blocks, List<PhotoshopPath> paths, ref string? clippingPathName)
    {
        var at = 0;
        while (at + 12 <= blocks.Length && blocks.Slice(at, 4).SequenceEqual("8BIM"u8))
        {
            var id = BinaryPrimitives.ReadUInt16BigEndian(blocks[(at + 4)..]);
            var nameLength = blocks[at + 6];
            var nameStart = at + 7;
            // The Pascal string (length byte included) is padded to an even size.
            var afterName = at + 6 + 1 + nameLength + ((nameLength + 1) % 2);
            if (afterName + 4 > blocks.Length)
            {
                return;
            }
            var size = BinaryPrimitives.ReadUInt32BigEndian(blocks[afterName..]);
            var dataStart = afterName + 4;
            if (size > (uint)(blocks.Length - dataStart))
            {
                return;
            }
            var data = blocks.Slice(dataStart, (int)size);
            if (id is >= 2000 and <= 2997)
            {
                var name = Decode(blocks.Slice(nameStart, nameLength));
                paths.Add(new PhotoshopPath(id, name, Subpaths(data)));
            }
            else if (id == ClippingPathNameId && data.Length >= 1 && data[0] + 1 <= data.Length)
            {
                clippingPathName = Decode(data.Slice(1, data[0]));
            }
            at = dataStart + (int)size + (int)(size & 1);
        }
    }

    private static string Decode(ReadOnlySpan<byte> name) => Encoding.Latin1.GetString(name);

    /// <summary>The sub-paths of one path resource; a knot without its length record, or past its count, is dropped.</summary>
    private static List<PhotoshopSubpath> Subpaths(ReadOnlySpan<byte> data)
    {
        var subpaths = new List<PhotoshopSubpath>();
        List<PhotoshopKnot>? knots = null;
        var closed = false;
        var remaining = 0;
        for (var at = 0; at + RecordSize <= data.Length; at += RecordSize)
        {
            var record = data.Slice(at, RecordSize);
            var selector = BinaryPrimitives.ReadUInt16BigEndian(record);
            switch (selector)
            {
                case 0 or 3:
                    Flush();
                    closed = selector == 0;
                    // Bounded by the records left, whatever the count says.
                    remaining = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(record[2..]), (data.Length - at) / RecordSize);
                    knots = new List<PhotoshopKnot>(remaining);
                    break;
                case 1 or 2 or 4 or 5 when knots is not null && remaining > 0:
                    // Each point is (vertical, horizontal): the handle before the anchor at 2, the anchor at 10, the
                    // handle after it at 18.
                    knots.Add(new PhotoshopKnot(
                        X: Fixed(record[14..]), Y: Fixed(record[10..]),
                        InX: Fixed(record[6..]), InY: Fixed(record[2..]),
                        OutX: Fixed(record[22..]), OutY: Fixed(record[18..])));
                    remaining--;
                    break;
            }
        }
        Flush();
        return subpaths;

        void Flush()
        {
            if (knots is { Count: > 0 })
            {
                subpaths.Add(new PhotoshopSubpath(closed, knots));
            }
            knots = null;
        }
    }

    /// <summary>A signed 8.24 fixed-point number.</summary>
    private static double Fixed(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadInt32BigEndian(value) / 16777216.0;
}
