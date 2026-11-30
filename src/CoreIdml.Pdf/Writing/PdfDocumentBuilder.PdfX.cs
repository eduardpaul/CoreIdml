using System.Globalization;
using System.Security;
using System.Text;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Writing;

/// <summary>
/// What a PDF/X export needs: the standard, the output intent's ICC profile and condition, the caller's RGB profile for
/// RGB content (PDF/X-4; null for the built-in sRGB), the title and the time of the export.
/// </summary>
internal sealed record PdfXSetup(
    PdfXStandard Standard, byte[] OutputProfile, string OutputCondition, string OutputConditionIdentifier, byte[]? RgbProfile, string Title, DateTimeOffset Created)
{
    /// <summary>The <c>GTS_PDFXVersion</c> InDesign writes: "PDF/X-4", "PDF/X-1:2001".</summary>
    public string Version => Standard == PdfXStandard.PdfX4 ? "PDF/X-4" : "PDF/X-1:2001";

    /// <summary>The PDF version of the file: 1.6 for PDF/X-4, 1.3 for PDF/X-1a:2001 (the references' headers).</summary>
    public string PdfVersion => Standard == PdfXStandard.PdfX4 ? "1.6" : "1.3";

    public string Name => Standard == PdfXStandard.PdfX4 ? "PDF/X-4" : "PDF/X-1a:2001";
}

/// <summary>
/// PDF/X, as InDesign 20 writes its [PDF/X-4:2008] and [PDF/X-1a:2001] presets (12-pdf-output reference-pdfx4.pdf and
/// reference-pdfx1a.pdf):
/// <list type="bullet">
/// <item>the catalog's <c>/OutputIntents [&lt;&lt;/Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (CGATS TR 001)
/// /RegistryName (http://www.color.org) /Info (U.S. Web Coated (SWOP) v2) /DestOutputProfile &lt;ICC stream /N 4&gt;&gt;&gt;]</c>
/// and an XMP <c>/Metadata</c> stream;</item>
/// <item>the Info dictionary's <c>/GTS_PDFXVersion</c> (PDF/X-4, PDF/X-1:2001), <c>/GTS_PDFXConformance</c> (PDF/X-1a:2001,
/// X-1a only), <c>/Title</c>, <c>/CreationDate</c>, <c>/ModDate</c>, <c>/Trapped /False</c>, and the same in XMP
/// (<c>pdfxid:GTS_PDFXVersion</c>, <c>pdfx:GTS_PDFXVersion</c>, <c>pdfx:GTS_PDFXConformance</c>, <c>pdf:Trapped</c>,
/// <c>xmp:CreateDate</c>, <c>dc:title</c>, ...);</item>
/// <item>a trailer <c>/ID</c>; header %PDF-1.6 (X-4) or %PDF-1.3 (X-1a);</item>
/// <item>RGB images tagged with an ICCBased RGB profile (X-4: the sRGB profile InDesign's document uses).</item>
/// </list>
/// The output profile comes from the caller: none is bundled (the Adobe profile InDesign embeds is not ours to ship).
/// RGB content is tagged with the caller's RGB profile, else with an sRGB profile CoreIdml builds from the published
/// standard (<see cref="SrgbProfile"/>), not with a copied file. PDF/X-1a:2001 allows neither transparency nor RGB or Lab colour, which InDesign flattens
/// and converts: CoreIdml does neither, so such documents are refused with the reason.
/// </summary>
internal sealed partial class PdfDocumentBuilder
{
    private int? rgbProfileObject;
    private bool annotationsDropped;

    /// <summary>The PDF/X setup, or null for an ordinary PDF.</summary>
    public PdfXSetup? PdfX { get; init; }

    /// <summary>What the export should tell the caller about PDF/X (content copied unchecked, links left out).</summary>
    public List<string> PdfXWarnings { get; } = [];

    /// <summary>Refuses <paramref name="what"/> in PDF/X-1a:2001, which cannot hold transparency.</summary>
    public void RequireNoTransparency(string what)
    {
        if (PdfX?.Standard == PdfXStandard.PdfX1a2001)
        {
            throw new InvalidOperationException($"PDF/X-1a:2001 does not allow transparency, and this document has {what}; InDesign flattens it, CoreIdml does not. Export as PDF/X-4, or remove the transparency.");
        }
    }

    /// <summary>
    /// The colour space for RGB content: <c>/DeviceRGB</c>, or in PDF/X-4 an ICCBased RGB profile (as InDesign tags RGB
    /// images, 12-pdf-output reference-pdfx4.pdf): the one the caller gave, else the built-in sRGB profile
    /// (<see cref="SrgbProfile"/>). PDF/X-1a:2001 refuses RGB.
    /// </summary>
    public string RgbSpace(string what)
    {
        if (PdfX is not { } setup)
        {
            return "/DeviceRGB";
        }
        if (setup.Standard == PdfXStandard.PdfX1a2001)
        {
            throw new InvalidOperationException($"PDF/X-1a:2001 allows only CMYK and spot colours, and this document has {what} in RGB; InDesign converts it to CMYK, CoreIdml does not. Export as PDF/X-4 (which tags RGB with sRGB, or with your RGB profile), or use CMYK.");
        }
        // The caller's RGB profile, else the sRGB profile CoreIdml builds (SrgbProfile).
        var profile = setup.RgbProfile ?? SrgbProfile.Bytes;
        if (rgbProfileObject is not { } number)
        {
            number = writer.Reserve();
            writer.WriteStream(number, "/N 3", profile, compress: true);
            rgbProfileObject = number;
        }
        return $"[/ICCBased {Ref(number)}]";
    }

    /// <summary>An image's colour space with RGB tagged for PDF/X (see <see cref="RgbSpace"/>).</summary>
    private string ImageSpace(string space) =>
        PdfX is not null && space.Contains("/DeviceRGB", StringComparison.Ordinal) ? space.Replace("/DeviceRGB", RgbSpace("an image"), StringComparison.Ordinal) : space;

    /// <summary>Refuses a Lab colour (or a spot defined in Lab) in PDF/X-1a:2001.</summary>
    private void RequireNoLab(string what)
    {
        if (PdfX?.Standard == PdfXStandard.PdfX1a2001)
        {
            throw new InvalidOperationException($"PDF/X-1a:2001 allows only CMYK and spot colours with CMYK alternates, and this document has {what} defined in Lab; InDesign converts it to CMYK, CoreIdml does not. Export as PDF/X-4, or define it in CMYK.");
        }
    }

    /// <summary>
    /// A placed PDF page is copied as it is: PDF/X-1a refuses it (its colours, transparency and fonts cannot be checked),
    /// PDF/X-4 copies it with a warning.
    /// </summary>
    private void CheckPlacedPdf(string path)
    {
        if (PdfX is not { } setup)
        {
            return;
        }
        if (setup.Standard == PdfXStandard.PdfX1a2001)
        {
            throw new InvalidOperationException($"PDF/X-1a:2001: the placed PDF {Path.GetFileName(path)} is copied as it is, and CoreIdml cannot check its colours, transparency and fonts. Export as PDF/X-4.");
        }
        PdfXWarnings.Add($"PDF/X-4: the placed PDF {Path.GetFileName(path)} is copied as it is; its colours, transparency and fonts are not checked.");
    }

    /// <summary>Whether link annotations are left out (PDF/X), saying so once.</summary>
    private bool DropAnnotations()
    {
        if (PdfX is null)
        {
            return false;
        }
        if (!annotationsDropped)
        {
            annotationsDropped = true;
            PdfXWarnings.Add($"{PdfX.Name}: hyperlinks are left out (no link annotations on PDF/X pages, as InDesign's PDF/X presets export them).");
        }
        return true;
    }

    /// <summary>Refuses fonts PDF/X cannot hold: every font must be embedded; PDF/X-1a (PDF 1.3) cannot embed OpenType CFF as CoreIdml does.</summary>
    private void CheckFont(FontResource font)
    {
        if (PdfX is not { } setup)
        {
            return;
        }
        if (font.Face.IsStandard)
        {
            throw new InvalidOperationException($"{setup.Name} requires every font to be embedded, and no font file was found for {font.Face.DisplayName} (a standard PDF font, not embedded). Add the document's fonts or a fallback (fontDirectories).");
        }
        if (setup.Standard == PdfXStandard.PdfX1a2001 && font.Face.OpenType is { IsCff: true })
        {
            throw new InvalidOperationException($"PDF/X-1a:2001 (PDF 1.3) cannot hold {font.Face.DisplayName} as CoreIdml embeds OpenType CFF fonts (PDF 1.6). Export as PDF/X-4.");
        }
    }

    /// <summary>The catalog's output intent and metadata entries.</summary>
    private string PdfXCatalogEntries()
    {
        if (PdfX is not { } setup)
        {
            return string.Empty;
        }
        var profile = writer.Reserve();
        writer.WriteStream(profile, "/N 4", setup.OutputProfile, compress: true);
        var metadata = writer.Reserve();
        writer.WriteStream(metadata, "/Type /Metadata /Subtype /XML", Encoding.UTF8.GetBytes(Xmp(setup)), compress: false);
        return $" /OutputIntents [<</Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier {TextString(setup.OutputConditionIdentifier)} /RegistryName (http://www.color.org) /Info {TextString(setup.OutputCondition)} /DestOutputProfile {Ref(profile)}>>] /Metadata {Ref(metadata)}";
    }

    /// <summary>The Info dictionary's PDF/X entries (after /Producer).</summary>
    private string PdfXInfoEntries()
    {
        if (PdfX is not { } setup)
        {
            return string.Empty;
        }
        var date = TextString(PdfDate(setup.Created));
        var conformance = setup.Standard == PdfXStandard.PdfX1a2001 ? " /GTS_PDFXConformance (PDF/X-1a:2001)" : string.Empty;
        return $" /Creator (CoreIdml) /CreationDate {date} /ModDate {date} /Trapped /False /GTS_PDFXVersion {TextString(setup.Version)}{conformance}";
    }

    /// <summary>The trailer's file identifier (required by PDF/X), from the export's time and title.</summary>
    private string? PdfXFileId()
    {
        if (PdfX is not { } setup)
        {
            return null;
        }
        var hash = Fnv(Encoding.UTF8.GetBytes(setup.Title + "|" + setup.Created.ToString("O", CultureInfo.InvariantCulture) + "|" + pageObjects.Count.ToString(CultureInfo.InvariantCulture)));
        var id = hash.ToString("X16", CultureInfo.InvariantCulture) + (hash * 1099511628211).ToString("X16", CultureInfo.InvariantCulture);
        return $"[<{id}> <{id}>]";
    }

    /// <summary>D:YYYYMMDDHHmmSS+HH'mm', as InDesign writes dates (D:20261120110246+01'00').</summary>
    private static string PdfDate(DateTimeOffset time)
    {
        var offset = time.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        offset = offset.Duration();
        return time.ToString("'D:'yyyyMMddHHmmss", CultureInfo.InvariantCulture) + string.Create(CultureInfo.InvariantCulture, $"{sign}{offset.Hours:D2}'{offset.Minutes:D2}'");
    }

    /// <summary>The XMP packet, with the properties InDesign's PDF/X exports carry.</summary>
    private static string Xmp(PdfXSetup setup)
    {
        var date = setup.Created.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        var hash = Fnv(Encoding.UTF8.GetBytes(setup.Title + "|" + date));
        var id = new Guid([.. BitConverter.GetBytes(hash), .. BitConverter.GetBytes(hash * 1099511628211)]);
        var title = SecurityElement.Escape(setup.Title);
        var conformance = setup.Standard == PdfXStandard.PdfX1a2001 ? "\n         <pdfx:GTS_PDFXConformance>PDF/X-1a:2001</pdfx:GTS_PDFXConformance>" : string.Empty;
        return $"""
            <?xpacket begin="{'﻿'}" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
               <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                  <rdf:Description rdf:about=""
                        xmlns:xmp="http://ns.adobe.com/xap/1.0/"
                        xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/"
                        xmlns:dc="http://purl.org/dc/elements/1.1/"
                        xmlns:pdf="http://ns.adobe.com/pdf/1.3/"
                        xmlns:pdfxid="http://www.npes.org/pdfx/ns/id/"
                        xmlns:pdfx="http://ns.adobe.com/pdfx/1.3/">
                     <xmp:CreateDate>{date}</xmp:CreateDate>
                     <xmp:MetadataDate>{date}</xmp:MetadataDate>
                     <xmp:ModifyDate>{date}</xmp:ModifyDate>
                     <xmp:CreatorTool>CoreIdml</xmp:CreatorTool>
                     <xmpMM:DocumentID>uuid:{id}</xmpMM:DocumentID>
                     <xmpMM:InstanceID>uuid:{id}</xmpMM:InstanceID>
                     <xmpMM:RenditionClass>proof:pdf</xmpMM:RenditionClass>
                     <xmpMM:VersionID>1</xmpMM:VersionID>
                     <dc:format>application/pdf</dc:format>
                     <dc:title>
                        <rdf:Alt>
                           <rdf:li xml:lang="x-default">{title}</rdf:li>
                        </rdf:Alt>
                     </dc:title>
                     <pdf:Producer>CoreIdml {IdmlDocument.LibraryVersion}</pdf:Producer>
                     <pdf:Trapped>False</pdf:Trapped>
                     <pdfxid:GTS_PDFXVersion>{setup.Version}</pdfxid:GTS_PDFXVersion>
                     <pdfx:GTS_PDFXVersion>{setup.Version}</pdfx:GTS_PDFXVersion>{conformance}
                  </rdf:Description>
               </rdf:RDF>
            </x:xmpmeta>
            <?xpacket end="r"?>
            """;
    }
}

/// <summary>
/// The sRGB ICC profile CoreIdml tags RGB content with in PDF/X-4 when the caller gives none: a version 2.1 display
/// (<c>mntr</c>) RGB-to-XYZ matrix/TRC profile built here from published numbers, not copied from any file.
/// <list type="bullet">
/// <item>Colorants (<c>rXYZ</c>, <c>gXYZ</c>, <c>bXYZ</c>): the sRGB primaries of IEC 61966-2-1 (x, y: red 0.64, 0.33;
/// green 0.30, 0.60; blue 0.15, 0.06; white D65 0.3127, 0.3290) chromatically adapted to D50 with the Bradford
/// transform, the standard values (B. Lindbloom's sRGB D50 matrix): 0.4360747 0.3850649 0.1430804 / 0.2225045
/// 0.7168786 0.0606169 / 0.0139322 0.0971045 0.7141733.</item>
/// <item>White point (<c>wtpt</c>) and header illuminant: the ICC PCS D50, 0.9642 1.0 0.8249.</item>
/// <item>Tone curves (<c>rTRC</c>, <c>gTRC</c>, <c>bTRC</c>, one shared <c>curv</c>): the sRGB curve of IEC 61966-2-1,
/// c / 12.92 up to 0.04045, ((c + 0.055) / 1.055)^2.4 above, sampled at 1024 points (version 2 has no parametric
/// curves).</item>
/// <item><c>desc</c> and <c>cprt</c> with CoreIdml's own text; profile ID zero (reserved in version 2), a fixed date,
/// so the bytes are the same on every run.</item>
/// </list>
/// </summary>
internal static class SrgbProfile
{
    /// <summary>The sRGB colorants adapted to D50 (columns: red, green, blue; rows: X, Y, Z).</summary>
    internal static readonly double[,] Colorants =
    {
        { 0.4360747, 0.3850649, 0.1430804 },
        { 0.2225045, 0.7168786, 0.0606169 },
        { 0.0139322, 0.0971045, 0.7141733 },
    };

    /// <summary>The ICC profile connection space illuminant, D50.</summary>
    internal static readonly double[] D50 = [0.9642, 1.0, 0.8249];

    /// <summary>Samples of the tone curve.</summary>
    internal const int CurvePoints = 1024;

    internal const string Description = "sRGB IEC 61966-2-1 (built by CoreIdml)";

    internal const string Copyright = "No copyright: generated by CoreIdml from the published sRGB parameters.";

    /// <summary>The sRGB decoding function (IEC 61966-2-1): encoded value 0..1 to linear light 0..1.</summary>
    internal static double Linear(double encoded) =>
        encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);

    /// <summary>The profile's bytes, built once.</summary>
    public static byte[] Bytes { get; } = Build();

    private static byte[] Build()
    {
        var tags = new List<(string Signature, byte[] Data)>
        {
            ("desc", TextDescription(Description)),
            ("cprt", Text(Copyright)),
            ("wtpt", Xyz(D50[0], D50[1], D50[2])),
            ("rXYZ", Xyz(Colorants[0, 0], Colorants[1, 0], Colorants[2, 0])),
            ("gXYZ", Xyz(Colorants[0, 1], Colorants[1, 1], Colorants[2, 1])),
            ("bXYZ", Xyz(Colorants[0, 2], Colorants[1, 2], Colorants[2, 2])),
            ("rTRC", Curve()),
        };
        // gTRC and bTRC share rTRC's data (tags may point at the same element).
        var count = tags.Count + 2;
        var offset = 128 + 4 + (12 * count);
        var table = new List<(string Signature, int Offset, int Size)>();
        var body = new MemoryStream();
        foreach (var (signature, data) in tags)
        {
            table.Add((signature, offset + (int)body.Length, data.Length));
            body.Write(data);
            while (body.Length % 4 != 0)
            {
                body.WriteByte(0);
            }
        }
        var curve = table[^1];
        table.Add(("gTRC", curve.Offset, curve.Size));
        table.Add(("bTRC", curve.Offset, curve.Size));

        var size = offset + (int)body.Length;
        var profile = new byte[size];
        Int(profile, 0, size);
        Int(profile, 8, 0x02100000); // version 2.1.0
        Ascii(profile, 12, "mntr");
        Ascii(profile, 16, "RGB ");
        Ascii(profile, 20, "XYZ ");
        // Date and time created: 2026-11-30 00:00:00, fixed.
        UShort(profile, 24, 2026);
        UShort(profile, 26, 11);
        UShort(profile, 28, 30);
        Ascii(profile, 36, "acsp");
        // Rendering intent 0 (perceptual) at 64; PCS illuminant D50 at 68.
        Fixed(profile, 68, D50[0]);
        Fixed(profile, 72, D50[1]);
        Fixed(profile, 76, D50[2]);
        Int(profile, 128, count);
        for (var i = 0; i < table.Count; i++)
        {
            var entry = 132 + (12 * i);
            Ascii(profile, entry, table[i].Signature);
            Int(profile, entry + 4, table[i].Offset);
            Int(profile, entry + 8, table[i].Size);
        }
        body.ToArray().CopyTo(profile, offset);
        return profile;
    }

    private static byte[] Xyz(double x, double y, double z)
    {
        var data = new byte[20];
        Ascii(data, 0, "XYZ ");
        Fixed(data, 8, x);
        Fixed(data, 12, y);
        Fixed(data, 16, z);
        return data;
    }

    private static byte[] Curve()
    {
        var data = new byte[12 + (2 * CurvePoints)];
        Ascii(data, 0, "curv");
        Int(data, 8, CurvePoints);
        for (var i = 0; i < CurvePoints; i++)
        {
            UShort(data, 12 + (2 * i), (int)Math.Round(Linear(i / (double)(CurvePoints - 1)) * 65535));
        }
        return data;
    }

    /// <summary>A version 2 textDescriptionType: ASCII, then empty Unicode and ScriptCode parts.</summary>
    private static byte[] TextDescription(string text)
    {
        var ascii = Encoding.ASCII.GetBytes(text + "\0");
        var data = new byte[12 + ascii.Length + 4 + 4 + 2 + 1 + 67];
        Ascii(data, 0, "desc");
        Int(data, 8, ascii.Length);
        ascii.CopyTo(data, 12);
        return data;
    }

    /// <summary>A textType: ASCII, null-terminated.</summary>
    private static byte[] Text(string text)
    {
        var ascii = Encoding.ASCII.GetBytes(text + "\0");
        var data = new byte[8 + ascii.Length];
        Ascii(data, 0, "text");
        ascii.CopyTo(data, 8);
        return data;
    }

    private static void Ascii(byte[] data, int at, string text) => Encoding.ASCII.GetBytes(text).CopyTo(data, at);

    private static void Int(byte[] data, int at, int value)
    {
        data[at] = (byte)(value >> 24);
        data[at + 1] = (byte)(value >> 16);
        data[at + 2] = (byte)(value >> 8);
        data[at + 3] = (byte)value;
    }

    private static void UShort(byte[] data, int at, int value)
    {
        data[at] = (byte)(value >> 8);
        data[at + 1] = (byte)value;
    }

    /// <summary>An s15Fixed16Number.</summary>
    private static void Fixed(byte[] data, int at, double value) => Int(data, at, (int)Math.Round(value * 65536));
}
