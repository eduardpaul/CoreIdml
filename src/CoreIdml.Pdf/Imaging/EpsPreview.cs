using System.Buffers.Binary;

namespace CoreIdml.Pdf.Imaging;

/// <summary>
/// The TIFF preview of an EPS saved with the DOS EPS binary header (<c>C5 D0 D3 C6</c>, then the offsets and lengths
/// of the PostScript, a WMF and a TIFF preview), as Photoshop and Illustrator save "TIFF preview" EPS files. CoreIdml
/// does not interpret PostScript: such an EPS is drawn from its preview, usually at screen resolution, with a warning;
/// any other EPS is not drawn. (InDesign renders the PostScript itself: 05-image-formats p5's EPS, which has no
/// preview, is a 900x600 image in InDesign's PDF and is not drawn by CoreIdml.)
/// </summary>
internal static class EpsPreview
{
    public static bool IsDosEps(ReadOnlySpan<byte> data) =>
        data.Length >= 30 && data[0] == 0xC5 && data[1] == 0xD0 && data[2] == 0xD3 && data[3] == 0xC6;

    /// <summary>Offset and length of the TIFF preview named by a DOS EPS header, or null when there is none.</summary>
    public static (long Offset, long Length)? TiffRange(ReadOnlySpan<byte> header)
    {
        if (!IsDosEps(header))
        {
            return null;
        }
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
        return offset >= 30 && length >= 8 ? (offset, length) : null;
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data)
    {
        if (TiffRange(data) is not var (offset, length) || offset + length > data.Length)
        {
            throw new InvalidDataException("EPS without a TIFF preview: its PostScript is not rendered.");
        }
        var preview = TiffDecoder.Decode(data.Slice((int)offset, (int)length));
        return preview with { Warning = "drawn from the low-resolution TIFF preview saved in it; its PostScript is not rendered" };
    }
}
