using System.Xml.Linq;
using CoreIdml.Dom;
using UglyToad.PdfPig;
using static CoreIdml.Pdf.Tests.PdfStructure;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Overprint, as InDesign 20 writes it (03-color-overprint reference.pdf, and every other reference for black): an
/// ExtGState with <c>/OP true /op true /OPM 1</c> in effect while an overprinting fill, stroke or text is painted, one
/// with <c>/OP false /op false /OPM 1</c> for the next paint that knocks out. Overprint Fill and Overprint Stroke of
/// items and text, and the [Black] swatch at 100% when the document overprints black (the default).
/// </summary>
public sealed class OverprintTests
{
    private static IdmlDocument NewDocument() => IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792) });

    /// <summary>The page's paints; the overprint mode only where they overprint (it does nothing otherwise).</summary>
    private static List<Paint> Paints(IdmlDocument document)
    {
        using var pdf = PdfDocument.Open(TestSupport.Export(document));
        return Uses(pdf, 1).Paints.Select(paint => paint.Overprint ? paint : paint with { OverprintMode = 0 }).ToList();
    }

    [Fact]
    public void Overprint_fill_paints_under_an_overprinting_state_and_the_next_fill_knocks_out()
    {
        using var document = NewDocument();
        var cyan = document.Swatches.AddCmyk("C", 100, 0, 0, 0);
        var magenta = document.Swatches.AddCmyk("M", 0, 100, 0, 0);
        document.Pages[0].AddRectangle(new Rect(320, 100, 200, 160), new ShapeStyle { Fill = cyan, Stroke = Swatch.None });
        var over = document.Pages[0].AddRectangle(new Rect(360, 140, 200, 160), new ShapeStyle { Fill = magenta, Stroke = Swatch.None });
        over.Element.SetAttributeValue("OverprintFill", "true");
        document.Pages[0].AddRectangle(new Rect(60, 400, 100, 100), new ShapeStyle { Fill = cyan, Stroke = Swatch.None });

        // 03-color-overprint p1: 1 0 0 0 k /GS0 gs ... f, 0 1 0 0 k /GS1 gs ... f (GS1: /OP true /op true /OPM 1).
        Assert.Equal(
            [new Paint("fill", "DeviceCMYK 1 0 0 0", false, 0), new Paint("fill", "DeviceCMYK 0 1 0 0", true, 1), new Paint("fill", "DeviceCMYK 1 0 0 0", false, 0)],
            Paints(document));
    }

    [Fact]
    public void Overprint_stroke_overprints_the_stroke_only()
    {
        using var document = NewDocument();
        var cyan = document.Swatches.AddCmyk("C", 100, 0, 0, 0);
        var yellow = document.Swatches.AddCmyk("Y", 0, 0, 100, 0);
        var item = document.Pages[0].AddRectangle(new Rect(320, 100, 200, 160), new ShapeStyle { Fill = cyan, Stroke = yellow, StrokeWeight = 12 });
        item.Element.SetAttributeValue("OverprintStroke", "true");

        var paints = Paints(document);

        Assert.Contains(new Paint("fill", "DeviceCMYK 1 0 0 0", false, 0), paints);
        Assert.Contains(new Paint("stroke", "DeviceCMYK 0 0 1 0", true, 1), paints);
    }

    [Fact]
    public void Black_at_100_percent_overprints_unless_the_document_says_not_to()
    {
        using var document = NewDocument();
        var style = document.Styles.AddParagraphStyle("Black", new ParagraphFormat { FontFamily = "Liberation Sans", PointSize = 24, FillColor = Swatch.Black });
        document.Pages[0].AddText(new Rect(60, 100, 300, 40), "Black text", style);
        document.Pages[0].AddRectangle(new Rect(60, 200, 100, 100), new ShapeStyle { Fill = Swatch.Black, FillTint = 50, Stroke = Swatch.Black, StrokeWeight = 1 });

        var paints = Paints(document);

        // 03-color-overprint p3 and 03-color-swatches p1: black text, black strokes and [Black] 100% fills overprint;
        // [Black] 75% does not.
        Assert.Contains(new Paint("text", "DeviceCMYK 0 0 0 1", true, 1), paints);
        Assert.Contains(new Paint("stroke", "DeviceCMYK 0 0 0 1", true, 1), paints);
        Assert.Contains(new Paint("fill", "DeviceCMYK 0 0 0 0.5", false, 0), paints);

        document.DesignMap.Element("DocumentPreference")?.SetAttributeValue("OverprintBlack", "false");
        document.Package.GetXml("Resources/Preferences.xml").Root!.Element("DocumentPreference")?.SetAttributeValue("OverprintBlack", "false");
        Assert.DoesNotContain(Paints(document), paint => paint.Overprint);
    }

    [Fact]
    public void Overprint_fill_on_text_and_a_spot_overprints_its_ink()
    {
        using var document = NewDocument();
        var spot = document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        var item = document.Pages[0].AddRectangle(new Rect(360, 140, 160, 160), new ShapeStyle { Fill = spot, Stroke = Swatch.None });
        item.Element.SetAttributeValue("OverprintFill", "true");
        var style = document.Styles.AddParagraphStyle("Spot", new ParagraphFormat { FontFamily = "Liberation Sans", PointSize = 24, FillColor = spot });
        var text = document.Pages[0].AddText(new Rect(60, 400, 300, 40), "Spot text", style);
        text.Story.Element.Descendants("CharacterStyleRange").First().SetAttributeValue("OverprintFill", "true");

        var paints = Paints(document);

        // 03-color-overprint p4: /CS0 cs 1 scn /GS1 gs ... f.
        Assert.Contains(new Paint("fill", "Separation Spot Orange DeviceCMYK C0=[0 0 0 0] C1=[0 0.7 1 0] 1", true, 1), paints);
        Assert.Contains(new Paint("text", "Separation Spot Orange DeviceCMYK C0=[0 0 0 0] C1=[0 0.7 1 0] 1", true, 1), paints);
    }

    [Fact]
    public void A_transparent_overprinting_item_overprints_inside_its_group()
    {
        using var document = NewDocument();
        var red = document.Swatches.AddCmyk("R", 0, 100, 100, 0);
        var item = document.Pages[0].AddRectangle(new Rect(100, 140, 200, 160), new ShapeStyle { Fill = red, Stroke = Swatch.None });
        item.Element.SetAttributeValue("OverprintFill", "true");
        item.Element.Add(new XElement("TransparencySetting", new XElement("BlendingSetting", new XAttribute("Opacity", "50"))));

        // 03-color-overprint p5: the 50% group is drawn under /ca 0.5 /op false, its red fill inside under /op true.
        Assert.Contains(new Paint("fill", "DeviceCMYK 0 1 1 0", true, 1), Paints(document));
    }

    [Fact]
    public void A_document_without_overprint_writes_no_overprint_state()
    {
        using var document = NewDocument();
        document.Pages[0].AddRectangle(new Rect(60, 100, 100, 100), new ShapeStyle { Fill = document.Swatches.AddCmyk("C", 100, 0, 0, 0), Stroke = Swatch.None });

        using var pdf = PdfDocument.Open(TestSupport.Export(document));

        Assert.Empty(Uses(pdf, 1).States);
    }

    // ---- against InDesign's own PDFs (when the doc-samples are present) -------------------------------------

    /// <summary>
    /// Every colour our page fills, strokes or sets text in overprints exactly when InDesign's does (the same colour
    /// painted the same way), with the overprint mode 1 InDesign uses: 03-color-overprint p1 to p5 (fill, stroke, black
    /// text and rules, spot, transparency and group), 03-color-swatches p1 (black at 100% and its tints) and
    /// 12-pdf-output p1 (a spot and black text).
    /// </summary>
    [Theory]
    [InlineData("03-color-overprint", 1)]
    [InlineData("03-color-overprint", 2)]
    [InlineData("03-color-overprint", 3)]
    [InlineData("03-color-overprint", 4)]
    [InlineData("03-color-overprint", 5)]
    [InlineData("03-color-swatches", 1)]
    [InlineData("12-pdf-output", 1)]
    public void Overprint_matches_the_reference(string name, int page)
    {
        if (SpotColorTests.SampleExport(name) is not var (ours, theirs))
        {
            return;
        }
        using (ours)
        using (theirs)
        {
            static List<string> Painted(PdfDocument pdf, int page) => Uses(pdf, page).Paints
                .Where(paint => paint.Kind is not ("image" or "shading"))
                .Select(paint => $"{paint.Kind} {paint.Color} {(paint.Overprint ? "overprint" : "knockout")}{(paint.Overprint ? $" OPM {paint.OverprintMode}" : string.Empty)}")
                .Distinct().Order(StringComparer.Ordinal).ToList();
            Assert.Equal(Painted(theirs, page), Painted(ours, page));
        }
    }

    /// <summary>
    /// Across every doc-sample page: no colour that both PDFs paint the same way (fill, stroke, text) overprints in one
    /// and knocks out in the other. This is mostly black overprint (every reference sets black text and rules under
    /// <c>/op true</c>). The exceptions are effects CoreIdml does not draw: the satins of 04-fx-shadows-glows p2 (and
    /// InDesign's knocked-out black edge pieces of its inner shadows there) and the bevel of p5, whose black shadow
    /// overprints.
    /// </summary>
    [Fact]
    public void Overprint_agrees_with_every_reference()
    {
        var mismatches = new List<string>();
        var samples = VisualSample.Discover().Where(sample => sample.Idml is not null && sample.ReferencePdf is not null).ToList();
        if (!samples.Any(sample => sample.Name == "04-fx-shadows-glows"))
        {
            return;
        }
        foreach (var sample in samples)
        {
            if (SpotColorTests.SampleExport(sample.Name) is not var (ours, theirs))
            {
                continue;
            }
            using (ours)
            using (theirs)
            {
                for (var page = 1; page <= Math.Min(ours.NumberOfPages, theirs.NumberOfPages); page++)
                {
                    static HashSet<string> Painted(PdfDocument pdf, int page) => Uses(pdf, page).Paints
                        .Where(paint => paint.Kind is not ("image" or "shading"))
                        .Select(paint => $"{paint.Kind} {paint.Color} {(paint.Overprint ? "overprint" : "knockout")}")
                        .ToHashSet(StringComparer.Ordinal);
                    var expected = Painted(theirs, page);
                    var actual = Painted(ours, page);
                    static string Other(string paint) => paint.EndsWith(" overprint", StringComparison.Ordinal)
                        ? paint[..^" overprint".Length] + " knockout"
                        : paint[..^" knockout".Length] + " overprint";
                    mismatches.AddRange(expected.Where(paint => !actual.Contains(paint) && actual.Contains(Other(paint))).Select(paint => $"{sample.Name} p{page}: {paint}"));
                }
            }
        }
        Assert.Equal(
            [
                "04-fx-shadows-glows p2: fill DeviceCMYK 0 0 0 1 knockout",
                "04-fx-shadows-glows p5: fill DeviceCMYK 0 0 0 1 overprint",
            ],
            mismatches.Where(mismatch => mismatch.StartsWith("04-fx-shadows-glows", StringComparison.Ordinal)));
        Assert.DoesNotContain(mismatches, mismatch => !mismatch.StartsWith("04-fx-shadows-glows", StringComparison.Ordinal));
    }
}
