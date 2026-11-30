using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Json;
using UglyToad.PdfPig;
using PdfRendering = CoreIdml.Pdf.Rendering.IdmlRenderer;
using UglyToad.PdfPig.Tokens;
using static CoreIdml.Pdf.Tests.PdfStructure;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// PDF/X-4 and PDF/X-1a:2001, as InDesign 20 writes its presets (12-pdf-output reference-pdfx4.pdf and
/// reference-pdfx1a.pdf): the output intent, the PDF/X keys of the Info dictionary and the XMP metadata, the file
/// identifier, the PDF version, page boxes, ICC-tagged RGB in PDF/X-4, and the documents PDF/X-1a refuses. No ICC
/// profile is part of the repository: the tests use a stand-in built here (only its header and description matter to
/// the writer), and the comparison with the reference takes InDesign's profile out of the reference itself.
/// </summary>
public sealed partial class PdfXTests
{
    /// <summary>A minimal ICC-shaped stand-in: header with the colour space and 'acsp', one 'desc' tag (v2).</summary>
    internal static byte[] FakeProfile(string space, string description)
    {
        var text = Encoding.ASCII.GetBytes(description + "\0");
        var tag = new byte[12 + text.Length];
        "desc"u8.CopyTo(tag);
        WriteInt(tag, 8, text.Length);
        text.CopyTo(tag, 12);
        var profile = new byte[144 + tag.Length];
        WriteInt(profile, 0, profile.Length);
        Encoding.ASCII.GetBytes(space == "CMYK" ? "prtr" : "mntr").CopyTo(profile, 12);
        Encoding.ASCII.GetBytes(space.PadRight(4)).CopyTo(profile, 16);
        "Lab "u8.ToArray().CopyTo(profile, 20);
        "acsp"u8.ToArray().CopyTo(profile, 36);
        WriteInt(profile, 128, 1);
        "desc"u8.ToArray().CopyTo(profile, 132);
        WriteInt(profile, 136, 144);
        WriteInt(profile, 140, tag.Length);
        tag.CopyTo(profile, 144);
        return profile;

        static void WriteInt(byte[] data, int at, int value)
        {
            data[at] = (byte)(value >> 24);
            data[at + 1] = (byte)(value >> 16);
            data[at + 2] = (byte)(value >> 8);
            data[at + 3] = (byte)value;
        }
    }

    private static readonly byte[] Cmyk = FakeProfile("CMYK", "Test CMYK condition");
    private static readonly byte[] Rgb = FakeProfile("RGB", "Test RGB");

    private static IdmlDocument CmykDocument()
    {
        var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792) });
        var spot = document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Pages[0].AddRectangle(new Rect(54, 94, 200, 120), new ShapeStyle { Fill = spot, Stroke = Swatch.None });
        var style = document.Styles.AddParagraphStyle("Body", new ParagraphFormat { FontFamily = "Liberation Sans", PointSize = 12 });
        document.Pages[0].AddText(new Rect(54, 250, 300, 40), "PDF/X text", style);
        return document;
    }

    private static PdfExportOptions Options(PdfXStandard standard, byte[]? rgb = null)
    {
        var options = TestSupport.ExportOptions();
        options.PdfX = standard;
        options.OutputProfile = Cmyk;
        options.OutputConditionIdentifier = "CGATS TR 001";
        options.RgbProfile = rgb;
        options.Title = "source.indd";
        return options;
    }

    private static string Latin1(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    [Fact]
    public void PdfX4_writes_the_output_intent_info_xmp_and_id_as_indesign_does()
    {
        using var document = CmykDocument();
        var bytes = TestSupport.Export(document, Options(PdfXStandard.PdfX4));
        using var pdf = PdfDocument.Open(bytes);
        var text = Latin1(bytes);

        Assert.StartsWith("%PDF-1.6", text, StringComparison.Ordinal);
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        var intent = (DictionaryToken)Resolve(pdf, ((ArrayToken)Resolve(pdf, catalog.Data["OutputIntents"])).Data[0]);
        Assert.Equal("OutputIntent", NameOf(pdf, intent, "Type"));
        Assert.Equal("GTS_PDFX", NameOf(pdf, intent, "S"));
        Assert.Equal("CGATS TR 001", ((StringToken)Resolve(pdf, intent.Data["OutputConditionIdentifier"])).Data);
        Assert.Equal("http://www.color.org", ((StringToken)Resolve(pdf, intent.Data["RegistryName"])).Data);
        Assert.Equal("Test CMYK condition", ((StringToken)Resolve(pdf, intent.Data["Info"])).Data);
        var profile = (StreamToken)Resolve(pdf, intent.Data["DestOutputProfile"]);
        Assert.Equal(4, NumberOf(pdf, profile.StreamDictionary, "N"));
        Assert.Equal(Cmyk, StreamBytes(pdf, profile));

        var info = pdf.Information.DocumentInformationDictionary!;
        Assert.Equal("PDF/X-4", ((StringToken)info.Data["GTS_PDFXVersion"]).Data);
        Assert.Equal("False", ((NameToken)info.Data["Trapped"]).Data);
        Assert.Equal("source.indd", pdf.Information.Title);
        Assert.Matches(@"^D:\d{14}[+-]\d\d'\d\d'$", pdf.Information.CreationDate);
        Assert.Equal(pdf.Information.CreationDate, pdf.Information.ModifiedDate);
        Assert.False(info.Data.ContainsKey("GTS_PDFXConformance"));

        var xmp = XDocument.Parse(Encoding.UTF8.GetString(StreamBytes(pdf, (StreamToken)Resolve(pdf, catalog.Data["Metadata"]))).Trim('\uFEFF').Split("?>", 2)[1].Split("<?xpacket end")[0]);
        string? Xmp(string ns, string name) => xmp.Descendants(XName.Get(name, ns)).FirstOrDefault()?.Value;
        Assert.Equal("PDF/X-4", Xmp("http://www.npes.org/pdfx/ns/id/", "GTS_PDFXVersion"));
        Assert.Equal("PDF/X-4", Xmp("http://ns.adobe.com/pdfx/1.3/", "GTS_PDFXVersion"));
        Assert.Equal("False", Xmp("http://ns.adobe.com/pdf/1.3/", "Trapped"));
        Assert.Equal("source.indd", Xmp("http://www.w3.org/1999/02/22-rdf-syntax-ns#", "li"));
        Assert.NotNull(Xmp("http://ns.adobe.com/xap/1.0/", "CreateDate"));

        Assert.Matches(@"/ID \[<[0-9A-F]{32}> <[0-9A-F]{32}>\]", text);
        Assert.Equal("0 0 612 792", Format(Numbers(pdf, pdf.GetPage(1).Dictionary.Data["TrimBox"])));
        Assert.Equal("0 0 612 792", Format(Numbers(pdf, pdf.GetPage(1).Dictionary.Data["BleedBox"])));
    }

    [Fact]
    public void PdfX1a_is_pdf_1_3_with_its_version_and_conformance()
    {
        using var document = CmykDocument();
        var bytes = TestSupport.Export(document, Options(PdfXStandard.PdfX1a2001));
        using var pdf = PdfDocument.Open(bytes);

        // reference-pdfx1a.pdf: %PDF-1.3, /GTS_PDFXConformance (PDF/X-1a:2001) /GTS_PDFXVersion (PDF/X-1:2001).
        Assert.StartsWith("%PDF-1.3", Latin1(bytes), StringComparison.Ordinal);
        var info = pdf.Information.DocumentInformationDictionary!;
        Assert.Equal("PDF/X-1:2001", ((StringToken)info.Data["GTS_PDFXVersion"]).Data);
        Assert.Equal("PDF/X-1a:2001", ((StringToken)info.Data["GTS_PDFXConformance"]).Data);
        Assert.Contains("<pdfx:GTS_PDFXConformance>PDF/X-1a:2001</pdfx:GTS_PDFXConformance>", Latin1(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void PdfX1a_refuses_transparency_rgb_and_lab_with_the_reason()
    {
        using var transparent = CmykDocument();
        transparent.Pages[0].AddRectangle(new Rect(300, 300, 50, 50), new ShapeStyle { Fill = Swatch.Black, Opacity = 50 });
        var exception = Assert.Throws<InvalidOperationException>(() => TestSupport.Export(transparent, Options(PdfXStandard.PdfX1a2001)));
        Assert.Contains("transparency", exception.Message, StringComparison.Ordinal);

        using var rgb = CmykDocument();
        rgb.Pages[0].AddRectangle(new Rect(300, 300, 50, 50), new ShapeStyle { Fill = rgb.Swatches.AddRgb("Red", 255, 0, 0) });
        Assert.Contains("RGB", Assert.Throws<InvalidOperationException>(() => TestSupport.Export(rgb, Options(PdfXStandard.PdfX1a2001))).Message, StringComparison.Ordinal);

        using var lab = CmykDocument();
        lab.Pages[0].AddRectangle(new Rect(300, 300, 50, 50), new ShapeStyle { Fill = lab.Swatches.AddSpotLab("PANTONE 185 C", 50, 74, 48) });
        Assert.Contains("Lab", Assert.Throws<InvalidOperationException>(() => TestSupport.Export(lab, Options(PdfXStandard.PdfX1a2001))).Message, StringComparison.Ordinal);

        // PDF/X-4 keeps them (RGB tagged with the RGB profile).
        using var pdf = PdfDocument.Open(TestSupport.Export(rgb, Options(PdfXStandard.PdfX4, Rgb)));
        Assert.Contains(Uses(pdf, 1).Colors, use => use.Space == "ICCBased" && use.Values == "1 0 0");
        TestSupport.Export(transparent, Options(PdfXStandard.PdfX4));
        TestSupport.Export(lab, Options(PdfXStandard.PdfX4));
    }

    [Fact]
    public void PdfX4_tags_rgb_with_the_built_in_srgb_unless_the_caller_gives_a_profile()
    {
        using var rgb = CmykDocument();
        rgb.Pages[0].AddRectangle(new Rect(300, 300, 50, 50), new ShapeStyle { Fill = rgb.Swatches.AddRgb("Red", 255, 0, 0) });

        using var builtIn = PdfDocument.Open(TestSupport.Export(rgb, Options(PdfXStandard.PdfX4)));
        Assert.Equal(Writing.SrgbProfile.Bytes, RgbProfileOf(builtIn));
        using var given = PdfDocument.Open(TestSupport.Export(rgb, Options(PdfXStandard.PdfX4, Rgb)));
        Assert.Equal(Rgb, RgbProfileOf(given));
    }

    /// <summary>The ICC profile behind the page's ICCBased colour space.</summary>
    private static byte[] RgbProfileOf(PdfDocument pdf)
    {
        var spaces = Dictionary(pdf, Dictionary(pdf, pdf.GetPage(1).Dictionary, "Resources")!, "ColorSpace")!;
        var icc = spaces.Data.Values.Select(value => Resolve(pdf, value)).OfType<ArrayToken>().Single(array => ((NameToken)array.Data[0]).Data == "ICCBased");
        var stream = (StreamToken)Resolve(pdf, icc.Data[1]);
        Assert.Equal(3, NumberOf(pdf, stream.StreamDictionary, "N"));
        return StreamBytes(pdf, stream);
    }

    [Fact]
    public void PdfX4_needs_a_cmyk_output_profile()
    {
        using var document = CmykDocument();
        var missing = Options(PdfXStandard.PdfX4);
        missing.OutputProfile = null;
        Assert.Contains("ICC profile", Assert.Throws<ArgumentException>(() => TestSupport.Export(document, missing)).Message, StringComparison.Ordinal);
        var wrong = Options(PdfXStandard.PdfX4);
        wrong.OutputProfile = Rgb;
        Assert.Contains("CMYK", Assert.Throws<ArgumentException>(() => TestSupport.Export(document, wrong)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfX_leaves_out_link_annotations_and_says_so()
    {
        using var document = CmykDocument();
        var box = document.Pages[0].AddRectangle(new Rect(300, 300, 50, 50), new ShapeStyle { Fill = Swatch.Black });
        document.DesignMap.Add(
            new XElement("HyperlinkURLDestination", new XAttribute("Self", "HyperlinkURLDestination/u"), new XAttribute("Name", "u"),
                new XAttribute("DestinationURL", "https://example.com"), new XAttribute("DestinationUniqueKey", "1")),
            new XElement("HyperlinkPageItemSource", new XAttribute("Self", "src"), new XAttribute("Name", "src"), new XAttribute("SourcePageItem", box.Id)),
            new XElement("Hyperlink", new XAttribute("Self", "h"), new XAttribute("Name", "h"), new XAttribute("Source", "src"), new XAttribute("Visible", "false"),
                new XElement("Properties", new XElement("Destination", new XAttribute("type", "object"), "HyperlinkURLDestination/u"))));
        Assert.True(PdfDocument.Open(TestSupport.Export(document)).GetPage(1).Dictionary.Data.ContainsKey("Annots"));

        using var output = new MemoryStream();
        var result = IdmlPdf.Export(document, output, Options(PdfXStandard.PdfX4));
        using var pdf = PdfDocument.Open(output.ToArray());

        Assert.False(pdf.GetPage(1).Dictionary.Data.ContainsKey("Annots"));
        Assert.Contains(result.Warnings, warning => warning.Contains("hyperlinks are left out", StringComparison.Ordinal));
    }

    [Fact]
    public void PdfX_options_are_named_in_json()
    {
        var options = PdfJson.ParseExportOptions($$"""{ "pdfX": "PDF/X-1a:2001", "outputProfileBase64": "{{Convert.ToBase64String(Cmyk)}}", "outputCondition": "Web", "outputConditionIdentifier": "CGATS TR 001", "rgbProfile": "srgb.icc" }""");
        Assert.Equal(PdfXStandard.PdfX1a2001, options.PdfX);
        Assert.Equal(Cmyk, options.OutputProfile);
        Assert.Equal("Web", options.OutputCondition);
        Assert.Equal("CGATS TR 001", options.OutputConditionIdentifier);
        Assert.Equal("srgb.icc", options.RgbProfilePath);
        Assert.Equal(PdfXStandard.PdfX4, PdfJson.ParseExportOptions("""{ "pdfX": "X-4" }""").PdfX);
        Assert.Throws<ArgumentException>(() => PdfJson.ParseExportOptions("""{ "pdfX": "X-3" }"""));
    }

    // ---- against InDesign's own PDFs (when the doc-samples are present) -------------------------------------

    /// <summary>
    /// 12-pdf-output exported as PDF/X-4 with InDesign's own output profile and sRGB profile (taken out of
    /// reference-pdfx4.pdf at run time; neither is in the repository): the output intent's keys and values, the
    /// profile's bytes, the PDF/X keys of the Info dictionary and XMP, the version, and every page's boxes equal the
    /// reference's; RGB images are ICCBased as there. PDF/X-1a refuses the sample: it needs transparency flattening and
    /// RGB conversion (InDesign's reference-pdfx1a.pdf has p2 flattened and the RGB images converted).
    /// </summary>
    [Fact]
    public void PdfX4_of_12_pdf_output_matches_the_reference_key_for_key()
    {
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == "12-pdf-output") is not { } sample)
        {
            return;
        }
        var referenceBytes = File.ReadAllBytes(Path.Combine(sample.Directory, "reference-pdfx4.pdf"));
        using var reference = PdfDocument.Open(referenceBytes);
        var referenceIntent = (DictionaryToken)Resolve(reference, ((ArrayToken)Resolve(reference, reference.Structure.Catalog.CatalogDictionary.Data["OutputIntents"])).Data[0]);
        var cmyk = StreamBytes(reference, (StreamToken)Resolve(reference, referenceIntent.Data["DestOutputProfile"]));
        var images = reference.GetPage(2).Dictionary;
        var rgb = Resolve(reference, Dictionary(reference, Dictionary(reference, images, "Resources")!, "ColorSpace")!.Data["CS0"]) is ArrayToken icc
            ? StreamBytes(reference, (StreamToken)Resolve(reference, icc.Data[1]))
            : throw new InvalidOperationException("No ICCBased space on p2 of the reference.");

        if (SpotColorTests.SampleExport("12-pdf-output", "reference-pdfx4.pdf", options =>
            {
                options.PdfX = PdfXStandard.PdfX4;
                options.OutputProfile = cmyk;
                options.OutputConditionIdentifier = "CGATS TR 001";
                options.RgbProfile = rgb;
            }) is not var (ours, theirs))
        {
            return;
        }
        using (ours)
        using (theirs)
        {
            static DictionaryToken Intent(PdfDocument pdf) =>
                (DictionaryToken)Resolve(pdf, ((ArrayToken)Resolve(pdf, pdf.Structure.Catalog.CatalogDictionary.Data["OutputIntents"])).Data[0]);
            var (a, b) = (Intent(theirs), Intent(ours));
            Assert.Equal(a.Data.Keys.Order(StringComparer.Ordinal), b.Data.Keys.Order(StringComparer.Ordinal));
            foreach (var key in (string[])["Type", "S", "OutputConditionIdentifier", "RegistryName", "Info"])
            {
                Assert.Equal(Resolve(theirs, a.Data[key]).ToString(), Resolve(ours, b.Data[key]).ToString());
            }
            Assert.Equal(cmyk, StreamBytes(ours, (StreamToken)Resolve(ours, b.Data["DestOutputProfile"])));
            Assert.True(ours.Structure.Catalog.CatalogDictionary.Data.ContainsKey("Metadata"));

            var (infoA, infoB) = (theirs.Information.DocumentInformationDictionary!, ours.Information.DocumentInformationDictionary!);
            foreach (var key in (string[])["GTS_PDFXVersion", "Trapped"])
            {
                Assert.Equal(infoA.Data[key].ToString(), infoB.Data[key].ToString());
            }
            foreach (var key in (string[])["CreationDate", "ModDate", "Title", "Producer", "Creator"])
            {
                Assert.True(infoB.Data.ContainsKey(key), key);
            }
            Assert.Equal(theirs.Version, ours.Version);
            for (var page = 1; page <= theirs.NumberOfPages; page++)
            {
                foreach (var box in (string[])["MediaBox", "TrimBox", "BleedBox"])
                {
                    Assert.Equal(Format(Numbers(theirs, theirs.GetPage(page).Dictionary.Data[box])), Format(Numbers(ours, ours.GetPage(page).Dictionary.Data[box])));
                }
            }
            Assert.Matches(PdfXVersionXmp(), Encoding.Latin1.GetString(TestSupport.Export(IdmlDocument.Open(sample.Idml!), new PdfExportOptions
            {
                Fonts = sample.FontOptions(TestSupport.FontDirectory),
                PdfX = PdfXStandard.PdfX4,
                OutputProfile = cmyk,
                RgbProfile = rgb,
                DocumentPath = sample.Idml,
                CompressContent = false,
            })));
        }

        // Without an RGB profile the RGB images are tagged with the built-in sRGB (it was refused before).
        using (var builtIn = PdfDocument.Open(TestSupport.Export(IdmlDocument.Open(sample.Idml!), WithLinks(new PdfExportOptions
        {
            Fonts = sample.FontOptions(TestSupport.FontDirectory),
            PdfX = PdfXStandard.PdfX4,
            OutputProfile = cmyk,
            DocumentPath = sample.Idml,
        }))))
        {
            var photo = Dictionary(builtIn, Dictionary(builtIn, builtIn.GetPage(2).Dictionary, "Resources")!, "XObject")!.Data.Values
                .Select(value => (StreamToken)Resolve(builtIn, value))
                .First(image => NameOf(builtIn, image.StreamDictionary, "Subtype") == "Image" && image.StreamDictionary.Data.ContainsKey("ColorSpace") && Resolve(builtIn, image.StreamDictionary.Data["ColorSpace"]) is ArrayToken);
            var space = (ArrayToken)Resolve(builtIn, photo.StreamDictionary.Data["ColorSpace"]);
            Assert.Equal("ICCBased", ((NameToken)space.Data[0]).Data);
            Assert.Equal(Writing.SrgbProfile.Bytes, StreamBytes(builtIn, (StreamToken)Resolve(builtIn, space.Data[1])));
        }

        var x1a = new PdfExportOptions { Fonts = sample.FontOptions(TestSupport.FontDirectory), PdfX = PdfXStandard.PdfX1a2001, OutputProfile = cmyk, DocumentPath = sample.Idml };
        foreach (var directory in sample.LinkDirectories)
        {
            x1a.LinkDirectories.Add(directory);
        }
        using var document = IdmlDocument.Open(sample.Idml!);
        Assert.Contains("PDF/X-1a:2001", Assert.Throws<InvalidOperationException>(() => TestSupport.Export(document, x1a)).Message, StringComparison.Ordinal);
    }

    private static PdfExportOptions WithLinks(PdfExportOptions options)
    {
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == "12-pdf-output") is { } sample)
        {
            foreach (var directory in sample.LinkDirectories)
            {
                options.LinkDirectories.Add(directory);
            }
        }
        return options;
    }

    // ---- the built-in sRGB profile ---------------------------------------------------------------------------

    private static int Int(byte[] data, int at) => (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];

    private static double Fixed(byte[] data, int at) => Int(data, at) / 65536.0;

    private static string Ascii(byte[] data, int at, int length = 4) => Encoding.ASCII.GetString(data, at, length);

    /// <summary>The tags of an ICC profile: signature → (offset, size).</summary>
    private static Dictionary<string, (int Offset, int Size)> Tags(byte[] profile) =>
        Enumerable.Range(0, Int(profile, 128)).ToDictionary(i => Ascii(profile, 132 + (12 * i)), i => (Int(profile, 136 + (12 * i)), Int(profile, 140 + (12 * i))));

    [Fact]
    public void The_built_in_srgb_profile_is_a_valid_v2_display_profile()
    {
        var profile = Writing.SrgbProfile.Bytes;

        Assert.Equal(profile.Length, Int(profile, 0));
        Assert.Equal(0x02100000, Int(profile, 8));
        Assert.Equal("mntr", Ascii(profile, 12));
        Assert.Equal("RGB ", Ascii(profile, 16));
        Assert.Equal("XYZ ", Ascii(profile, 20));
        Assert.Equal("acsp", Ascii(profile, 36));
        Assert.Equal([0.9642, 1.0, 0.8249], [Fixed(profile, 68), Fixed(profile, 72), Fixed(profile, 76)], (a, b) => Math.Abs(a - b) < 1.0 / 65536);
        Assert.All(profile.AsSpan(84, 44).ToArray(), value => Assert.Equal(0, value)); // profile ID (v2: reserved) and reserved bytes
        Assert.Equal(0, profile.Length % 4);

        var tags = Tags(profile);
        Assert.Equal(["bTRC", "bXYZ", "cprt", "desc", "gTRC", "gXYZ", "rTRC", "rXYZ", "wtpt"], tags.Keys.Order(StringComparer.Ordinal));
        var tableEnd = 132 + (12 * tags.Count);
        foreach (var (signature, (offset, size)) in tags)
        {
            Assert.True(offset >= tableEnd && offset + size <= profile.Length, signature);
            Assert.Equal(0, offset % 4);
        }
        // Distinct elements do not overlap (the three TRC tags share one).
        var elements = tags.Values.Distinct().OrderBy(element => element.Offset).ToList();
        for (var i = 1; i < elements.Count; i++)
        {
            Assert.True(elements[i - 1].Offset + elements[i - 1].Size <= elements[i].Offset);
        }
        Assert.Equal(tags["rTRC"], tags["gTRC"]);
        Assert.Equal(tags["rTRC"], tags["bTRC"]);

        Assert.Equal("desc", Ascii(profile, tags["desc"].Offset));
        Assert.Equal("text", Ascii(profile, tags["cprt"].Offset));
        var copyright = Ascii(profile, tags["cprt"].Offset + 8, tags["cprt"].Size - 9);
        Assert.DoesNotContain("Hewlett", copyright, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("International Color Consortium", copyright, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CoreIdml", copyright, StringComparison.Ordinal);
        Assert.Equal("RGB", PdfRendering.IccSpace(profile));
        Assert.StartsWith("sRGB IEC 61966-2-1", PdfRendering.IccDescription(profile), StringComparison.Ordinal);
    }

    [Fact]
    public void The_built_in_srgb_profile_holds_the_published_d50_colorants_and_tone_curve()
    {
        var profile = Writing.SrgbProfile.Bytes;
        var tags = Tags(profile);
        double[] Xyz(string tag) => [Fixed(profile, tags[tag].Offset + 8), Fixed(profile, tags[tag].Offset + 12), Fixed(profile, tags[tag].Offset + 16)];

        // sRGB (IEC 61966-2-1) adapted to D50 with Bradford, as published (Lindbloom), to s15Fixed16 precision.
        const double Precision = 0.5 / 65536 + 1e-12;
        Assert.Equal([0.4360747, 0.2225045, 0.0139322], Xyz("rXYZ"), (a, b) => Math.Abs(a - b) <= Precision);
        Assert.Equal([0.3850649, 0.7168786, 0.0971045], Xyz("gXYZ"), (a, b) => Math.Abs(a - b) <= Precision);
        Assert.Equal([0.1430804, 0.0606169, 0.7141733], Xyz("bXYZ"), (a, b) => Math.Abs(a - b) <= Precision);
        Assert.Equal([0.9642, 1.0, 0.8249], Xyz("wtpt"), (a, b) => Math.Abs(a - b) <= Precision);

        // Independently: the same matrix from the IEC primaries and D65 white, Bradford-adapted to D50.
        var computed = BradfordD50FromPrimaries();
        string[] columns = ["rXYZ", "gXYZ", "bXYZ"];
        for (var column = 0; column < 3; column++)
        {
            Assert.Equal(computed.Select(row => row[column]), Xyz(columns[column]), (a, b) => Math.Abs(a - b) < 2e-4);
        }

        var curve = tags["rTRC"].Offset;
        Assert.Equal("curv", Ascii(profile, curve));
        var points = Int(profile, curve + 8);
        Assert.Equal(1024, points);
        for (var i = 0; i < points; i++)
        {
            var encoded = i / (double)(points - 1);
            var linear = encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
            var sample = (profile[curve + 12 + (2 * i)] << 8) | profile[curve + 13 + (2 * i)];
            Assert.True(Math.Abs((sample / 65535.0) - linear) <= 0.5 / 65535 + 1e-12, $"sample {i}");
        }
    }

    /// <summary>sRGB to XYZ (D65) from the IEC 61966-2-1 chromaticities, then Bradford to D50 (0.96422, 1, 0.82521).</summary>
    private static double[][] BradfordD50FromPrimaries()
    {
        static double[] Xyz(double x, double y) => [x / y, 1, (1 - x - y) / y];
        double[][] primaries = [Xyz(0.64, 0.33), Xyz(0.30, 0.60), Xyz(0.15, 0.06)];
        double[] white = [0.95047, 1.0, 1.08883];
        var p = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                p[r, c] = primaries[c][r];
            }
        }
        var s = Solve(p, white);
        var m = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                m[r, c] = p[r, c] * s[c];
            }
        }
        double[,] bradford = { { 0.8951, 0.2664, -0.1614 }, { -0.7502, 1.7135, 0.0367 }, { 0.0389, -0.0685, 1.0296 } };
        double[] d50 = [0.96422, 1.0, 0.82521];
        var source = Multiply(bradford, white);
        var target = Multiply(bradford, d50);
        var scale = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            scale[i, i] = target[i] / source[i];
        }
        var adapt = Product(Inverse(bradford), Product(scale, bradford));
        var result = Product(adapt, m);
        return Enumerable.Range(0, 3).Select(r => Enumerable.Range(0, 3).Select(c => result[r, c]).ToArray()).ToArray();

        static double[] Multiply(double[,] a, double[] v) => Enumerable.Range(0, 3).Select(r => (a[r, 0] * v[0]) + (a[r, 1] * v[1]) + (a[r, 2] * v[2])).ToArray();
        static double[,] Product(double[,] a, double[,] b)
        {
            var c = new double[3, 3];
            for (var r = 0; r < 3; r++)
            {
                for (var k = 0; k < 3; k++)
                {
                    c[r, k] = (a[r, 0] * b[0, k]) + (a[r, 1] * b[1, k]) + (a[r, 2] * b[2, k]);
                }
            }
            return c;
        }
        static double[,] Inverse(double[,] a)
        {
            var det = (a[0, 0] * ((a[1, 1] * a[2, 2]) - (a[1, 2] * a[2, 1]))) - (a[0, 1] * ((a[1, 0] * a[2, 2]) - (a[1, 2] * a[2, 0]))) + (a[0, 2] * ((a[1, 0] * a[2, 1]) - (a[1, 1] * a[2, 0])));
            var inv = new double[3, 3];
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var (r1, r2) = ((c + 1) % 3, (c + 2) % 3);
                    var (c1, c2) = ((r + 1) % 3, (r + 2) % 3);
                    inv[r, c] = ((a[r1, c1] * a[r2, c2]) - (a[r1, c2] * a[r2, c1])) / det;
                }
            }
            return inv;
        }
        static double[] Solve(double[,] a, double[] b) => Multiply(Inverse(a), b);
    }

    [GeneratedRegex("<pdfxid:GTS_PDFXVersion>PDF/X-4</pdfxid:GTS_PDFXVersion>")]
    private static partial Regex PdfXVersionXmp();
}
