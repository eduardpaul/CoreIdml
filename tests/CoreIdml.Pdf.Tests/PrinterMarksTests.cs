using CoreIdml.Dom;
using CoreIdml.Pdf.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using static CoreIdml.Pdf.Tests.PdfStructure;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Printer's marks, as InDesign 20 exports All Printer's Marks with Use Document Bleed Settings (default type, 0.25 pt,
/// 6 pt offset). The numbers are measured in two local exports kept out of the sample package because their page
/// information embeds Minion Pro (12-pdf-output reference-marks.pdf, 01-doc-bleed-slug reference-bleed-marks.pdf; see
/// tests/doc-samples/TESTING.md): a Letter page with a 9 pt bleed. Compared with pdf_oxide at 288 dpi, every pixel
/// outside the trim of our export equals the reference's except the page information line (another font, and the date).
/// </summary>
public sealed class PrinterMarksTests
{
    // [/Separation /All /DeviceGray] at tint 1 (Registration) and 0 (the white halo under each mark).
    private const string Registration = "Separation All DeviceGray C0=[1] C1=[0] 1";
    private const string White = "Separation All DeviceGray C0=[1] C1=[0] 0";

    private static IdmlDocument Letter(double bleed = 9, double slugTopBottom = 0, double slugSides = 0)
    {
        var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792) });
        var preference = document.Package.GetXml("Resources/Preferences.xml").Root!.Element("DocumentPreference")!;
        foreach (var side in (string[])["DocumentBleedTopOffset", "DocumentBleedBottomOffset", "DocumentBleedInsideOrLeftOffset", "DocumentBleedOutsideOrRightOffset"])
        {
            preference.SetAttributeValue(side, bleed);
        }
        preference.SetAttributeValue("SlugTopOffset", slugTopBottom);
        preference.SetAttributeValue("SlugBottomOffset", slugTopBottom);
        preference.SetAttributeValue("SlugInsideOrLeftOffset", slugSides);
        preference.SetAttributeValue("SlugRightOrOutsideOffset", slugSides);
        document.Pages[0].AddRectangle(new Rect(100, 100, 200, 100), new ShapeStyle { Fill = document.Swatches.AddCmyk("C", 100, 0, 0, 0), Stroke = Swatch.None });
        return document;
    }

    private static PdfDocument Export(IdmlDocument document, PrinterMarks marks = PrinterMarks.All, bool bleed = true)
    {
        var options = TestSupport.ExportOptions();
        options.IncludeBleed = bleed;
        options.PrinterMarks = marks;
        options.DocumentPath = Path.Combine(TestSupport.OutputDirectory(nameof(PrinterMarksTests)), "source.idml");
        return PdfDocument.Open(TestSupport.Export(document, options));
    }

    private static string Box(PdfDocument pdf, string name) =>
        Format(Numbers(pdf, pdf.GetPage(1).Dictionary.Data[name]));

    [Fact]
    public void The_page_grows_by_the_bleed_marks_reach_and_keeps_the_trim_and_bleed_boxes()
    {
        using var document = Letter();
        using var pdf = Export(document);

        // reference-marks.pdf: MediaBox and CropBox [0 0 672 852], BleedBox [21 21 651 831], TrimBox and ArtBox [30 30 642 822].
        Assert.Equal("0 0 672 852", Box(pdf, "MediaBox"));
        Assert.Equal("0 0 672 852", Box(pdf, "CropBox"));
        Assert.Equal("21 21 651 831", Box(pdf, "BleedBox"));
        Assert.Equal("30 30 642 822", Box(pdf, "TrimBox"));
        Assert.Equal("30 30 642 822", Box(pdf, "ArtBox"));
    }

    [Fact]
    public void A_larger_slug_makes_the_page_larger_still()
    {
        using var document = Letter(slugTopBottom: 36, slugSides: 18);
        using var pdf = Export(document);

        // reference-bleed-marks.pdf (slug 36 top and bottom, 18 at the sides): [0 0 672 864], trim [30 36 642 828].
        Assert.Equal("0 0 672 864", Box(pdf, "MediaBox"));
        Assert.Equal("21 27 651 837", Box(pdf, "BleedBox"));
        Assert.Equal("30 36 642 828", Box(pdf, "TrimBox"));
    }

    [Fact]
    public void Crop_and_bleed_marks_are_registration_lines_over_a_white_halo()
    {
        using var document = Letter();
        using var pdf = Export(document, PrinterMarks.Crop | PrinterMarks.Bleed);
        var lines = Uses(pdf, 1).Lines;

        // Crop marks 6 to 21 pt outside the trim (q 1 0 0 1 24 822 cm 0 0 m -15 0 l ...), bleed marks 3 to 21 pt outside
        // the bleed (q 1 0 0 1 18 831 cm 0 0 m -18 0 l ...): 1.25 pt at tint 0, then 0.25 pt at tint 1.
        Assert.Contains(new Line(24, 822, 9, 822, White, 1.25), lines);
        Assert.Contains(new Line(24, 822, 9, 822, Registration, 0.25), lines);
        Assert.Contains(new Line(648, 30, 663, 30, Registration, 0.25), lines);
        Assert.Contains(new Line(30, 828, 30, 843, Registration, 0.25), lines);
        Assert.Contains(new Line(642, 24, 642, 9, Registration, 0.25), lines);
        Assert.Contains(new Line(18, 831, 0, 831, Registration, 0.25), lines);
        Assert.Contains(new Line(654, 21, 672, 21, Registration, 0.25), lines);
        Assert.Contains(new Line(651, 834, 651, 852, Registration, 0.25), lines);
        Assert.Equal(32, lines.Count);
    }

    [Fact]
    public void Registration_targets_sit_13_5_points_outside_the_middle_of_each_side()
    {
        using var document = Letter();
        using var pdf = Export(document, PrinterMarks.Registration);
        var lines = Uses(pdf, 1).Lines;

        // q 1 0 0 1 330 835.5 cm 0 0 m 12 0 l S (top), 336 16.5 (bottom), 16.5 426 (left), 655.5 426 (right); the white
        // cross inside the filled disc: 333 to 339.
        Assert.Contains(new Line(330, 835.5, 342, 835.5, Registration, 0.25), lines);
        Assert.Contains(new Line(336, 841.5, 336, 829.5, Registration, 0.25), lines);
        Assert.Contains(new Line(333, 835.5, 339, 835.5, White, 0.25), lines);
        Assert.Contains(new Line(330, 16.5, 342, 16.5, Registration, 0.25), lines);
        Assert.Contains(new Line(10.5, 426, 22.5, 426, Registration, 0.25), lines);
        Assert.Contains(new Line(649.5, 426, 661.5, 426, Registration, 0.25), lines);
    }

    [Fact]
    public void Colour_bars_are_a_registration_ramp_and_the_process_colours_above_the_trim()
    {
        using var document = Letter();
        using var pdf = Export(document, PrinterMarks.ColorBars);
        var boxes = Uses(pdf, 1).Boxes;

        // 36.5 842.5 14 -14 re f at tint 1, ... 0 at 176.5; 0 0 1 0 k at 481.5 ... 0 0 0 0.5 k at 621.5.
        Assert.Contains(new Box(36.5, 828.5, 14, 14, Registration), boxes);
        Assert.Contains(new Box(106.5, 828.5, 14, 14, "Separation All DeviceGray C0=[1] C1=[0] 0.5"), boxes);
        Assert.Contains(new Box(176.5, 828.5, 14, 14, White), boxes);
        Assert.Contains(new Box(481.5, 828.5, 14, 14, "DeviceCMYK 0 0 1 0"), boxes);
        Assert.Contains(new Box(523.5, 828.5, 14, 14, "DeviceCMYK 1 1 0 0"), boxes);
        Assert.Contains(new Box(621.5, 828.5, 14, 14, "DeviceCMYK 0 0 0 0.5"), boxes);
        Assert.Equal(22, boxes.Count);
    }

    [Fact]
    public void The_page_information_names_the_document_and_page_in_an_embedded_font()
    {
        using var document = Letter();
        using var pdf = Export(document, PrinterMarks.PageInformation);

        // Each line is drawn twice (a white 0.4 pt outline, then the fill): read the filled letters.
        var letters = pdf.GetPage(1).Letters.Where(letter => letter.RenderingMode.ToString() == "Fill").ToList();
        var line = string.Concat(letters.Select(letter => letter.Value));
        Assert.StartsWith("source.idml   1", line, StringComparison.Ordinal);
        var first = letters[0];
        // Baseline 15 pt below the trim, from 10 pt inside its left edge (6 0 0 6 40 15 Tm).
        Assert.Equal(40, first.StartBaseLine.X, 0.01);
        Assert.Equal(15, first.StartBaseLine.Y, 0.01);
        Assert.Equal(6, first.PointSize, 0.01);
        // The date and time end 12 pt inside the right edge of the trim.
        Assert.Equal(630, letters[^1].EndBaseLine.X, 0.05);
        var name = first;
        Assert.EndsWith("+LiberationSerif", name.FontName ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_marks_the_page_is_the_bleed()
    {
        using var document = Letter();
        using var pdf = Export(document, PrinterMarks.None);

        Assert.Equal("0 0 630 810", Box(pdf, "MediaBox"));
        Assert.False(pdf.GetPage(1).Dictionary.Data.ContainsKey("CropBox"));
        Assert.Empty(Uses(pdf, 1).Lines);
    }

    [Fact]
    public void Marks_are_named_in_json()
    {
        Assert.Equal(PrinterMarks.All, PdfJson.ParseExportOptions("""{ "printerMarks": ["all"] }""").PrinterMarks);
        Assert.Equal(PrinterMarks.Crop | PrinterMarks.ColorBars, PdfJson.ParseExportOptions("""{ "printerMarks": ["crop", "colorBars"], "markWeight": 0.5 }""").PrinterMarks);
        Assert.Equal(0.5, PdfJson.ParseExportOptions("""{ "markWeight": 0.5 }""").MarkWeight);
        Assert.Throws<ArgumentException>(() => PdfJson.ParseExportOptions("""{ "printerMarks": ["stars"] }"""));
    }
}
