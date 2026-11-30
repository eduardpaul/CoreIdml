using CoreIdml.Dom;
using CoreIdml.Pdf.Writing;
using UglyToad.PdfPig;
using static CoreIdml.Pdf.Tests.PdfStructure;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Spot colours, [Registration] and Lab colours, as InDesign 20 writes them (measured in the reference.pdf of
/// doc-samples 03-color-swatches p1 and p3, 12-pdf-output p1, 03-color-overprint p4 and 03-color-gradients p5): a
/// Separation space per spot ink over the space the swatch is defined in, selected with its tint; Lab colours in a Lab
/// space; a gradient between spot inks as a DeviceN shading.
/// </summary>
public sealed class SpotColorTests
{
    private static PdfDocument Export(IdmlDocument document) => PdfDocument.Open(TestSupport.Export(document));

    private static IdmlDocument NewDocument() => IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792) });

    [Fact]
    public void A_spot_colour_and_its_tint_are_one_separation_at_two_tints()
    {
        using var document = NewDocument();
        var spot = document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Pages[0].AddRectangle(new Rect(54, 94, 200, 120), new ShapeStyle { Fill = spot, Stroke = Swatch.None });
        document.Pages[0].AddRectangle(new Rect(284, 94, 200, 120), new ShapeStyle { Fill = spot, FillTint = 40, Stroke = Swatch.None });

        using var pdf = Export(document);
        var colors = Uses(pdf, 1).Colors;

        // 12-pdf-output p1: /CS0 cs 1 scn, then 0.4 scn, in
        // [/Separation /Spot#20Orange /DeviceCMYK <</C0 [0 0 0 0] /C1 [0 0.7 1 0] /FunctionType 2 /N 1 ...>>].
        const string Space = "Separation Spot Orange DeviceCMYK C0=[0 0 0 0] C1=[0 0.7 1 0]";
        Assert.Equal([new ColorUse(false, Space, "1"), new ColorUse(false, Space, "0.4")], colors);
    }

    [Fact]
    public void Spots_defined_in_rgb_and_lab_keep_that_alternate()
    {
        using var document = NewDocument();
        var lab = document.Swatches.AddSpotLab("PANTONE 185 C", 50, 74, 48);
        var rgb = document.Swatches.AddSpotRgb("Custom Spot RGB", 0, 120, 200);
        document.Pages[0].AddRectangle(new Rect(36, 70, 263, 100), new ShapeStyle { Fill = lab, FillTint = 40 });
        document.Pages[0].AddRectangle(new Rect(36, 250, 263, 100), new ShapeStyle { Fill = rgb });

        using var pdf = Export(document);
        var colors = Uses(pdf, 1).Colors;

        // 03-color-swatches p3: the Lab alternate is a Lab space (D50) going from L* 100 to the swatch's value; the RGB
        // one goes from white.
        Assert.Contains(new ColorUse(false, "Separation PANTONE 185 C Lab white=[0.9642 1 0.8249] C0=[100 0 0] C1=[50 74 48]", "0.4"), colors);
        Assert.Contains(new ColorUse(false, "Separation Custom Spot RGB DeviceRGB C0=[1 1 1] C1=[0 0.4706 0.7843]", "1"), colors);
    }

    [Fact]
    public void Spot_text_and_spot_strokes_select_the_separation()
    {
        using var document = NewDocument();
        var spot = document.Swatches.AddSpotCmyk("Spot Teal", 100, 0, 40, 10);
        document.Pages[0].AddRectangle(new Rect(54, 94, 200, 120), new ShapeStyle { Fill = Swatch.None, Stroke = spot, StrokeWeight = 4 });
        var style = document.Styles.AddParagraphStyle("Spot", new ParagraphFormat { FontFamily = "Liberation Sans", PointSize = 36, FillColor = spot });
        document.Pages[0].AddText(new Rect(54, 250, 400, 60), "Spot text", style);

        using var pdf = Export(document);
        var colors = Uses(pdf, 1).Colors;

        const string Space = "Separation Spot Teal DeviceCMYK C0=[0 0 0 0] C1=[1 0 0.4 0.1]";
        Assert.Contains(new ColorUse(true, Space, "1"), colors);
        Assert.Contains(new ColorUse(false, Space, "1"), colors);
    }

    [Fact]
    public void Registration_prints_on_all_separations()
    {
        using var document = NewDocument();
        document.Pages[0].AddRectangle(new Rect(54, 94, 80, 80), new ShapeStyle { Fill = Swatch.Registration, Stroke = Swatch.None });

        using var pdf = Export(document);

        // 03-color-swatches p1: [/Separation /All /DeviceCMYK <</C0 [0 0 0 0] /C1 [1 1 1 1] ...>>] at 1.
        Assert.Equal([new ColorUse(false, "Separation All DeviceCMYK C0=[0 0 0 0] C1=[1 1 1 1]", "1")], Uses(pdf, 1).Colors);
    }

    [Fact]
    public void Process_lab_colours_are_written_in_a_lab_space()
    {
        using var document = NewDocument();
        var lab = document.Swatches.AddLab("Lab orange", 50, 70, 50);
        document.Pages[0].AddRectangle(new Rect(54, 94, 80, 80), new ShapeStyle { Fill = lab, Stroke = Swatch.None });

        using var pdf = Export(document);

        // 03-color-swatches p1: /CS0 cs 50 70 50 sc in [/Lab <</WhitePoint [0.964203 1 0.824905] ...>>].
        Assert.Equal([new ColorUse(false, "Lab white=[0.9642 1 0.8249]", "50 70 50")], Uses(pdf, 1).Colors);
    }

    [Fact]
    public void An_ink_converted_to_process_is_drawn_by_its_process_values()
    {
        using var document = NewDocument();
        var spot = document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Package.GetXml("Resources/Graphic.xml").Root!.Elements("Ink").Single(ink => ink.Attribute("Name")?.Value == "Spot Orange").SetAttributeValue("ConvertToProcess", "true");
        document.Pages[0].AddRectangle(new Rect(54, 94, 80, 80), new ShapeStyle { Fill = spot, Stroke = Swatch.None });

        using var pdf = Export(document);

        Assert.Empty(Uses(pdf, 1).Colors);
    }

    [Fact]
    public void A_gradient_between_two_spots_is_a_devicen_shading_of_both_inks()
    {
        using var document = NewDocument();
        var orange = document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        var teal = document.Swatches.AddSpotCmyk("Spot Teal", 90, 0, 40, 0);
        var gradient = document.Swatches.AddGradient("G Spot", GradientType.Linear, new GradientStop(orange, 0), new GradientStop(teal, 100));
        document.Pages[0].AddRectangle(new Rect(36, 94, 540, 60), new ShapeStyle { Fill = gradient, Stroke = Swatch.None });

        var bytes = TestSupport.Export(document, new PdfExportOptions { Fonts = TestSupport.Fonts(), CompressContent = false });
        var text = System.Text.Encoding.Latin1.GetString(bytes);

        // 03-color-gradients p5: [/DeviceN [/Spot#20Orange /Spot#20Teal] /DeviceCMYK <type 4 function> <</Subtype
        // /NChannel /Colorants ...>>], one segment from /C0 [1 0] to /C1 [0 1].
        Assert.Contains("[/DeviceN [/Spot#20Orange /Spot#20Teal] /DeviceCMYK ", text, StringComparison.Ordinal);
        Assert.Contains("/C0 [1 0] /C1 [0 1] /N 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mixed_ink_is_a_devicen_of_its_inks_at_their_percentages()
    {
        using var document = NewDocument();
        document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Swatches.AddSpotCmyk("Spot Teal", 100, 0, 40, 10);
        // As 03-color-swatches stores "Mixed Ink Orange Teal Black" (Graphic.xml).
        document.Package.GetXml("Resources/Graphic.xml").Root!.Add(new System.Xml.Linq.XElement("MixedInk",
            new System.Xml.Linq.XAttribute("Self", "MixedInk/Mixed Ink Orange Teal Black"), new System.Xml.Linq.XAttribute("Model", "Mixedinkmodel"),
            new System.Xml.Linq.XAttribute("Space", "MixedInk"), new System.Xml.Linq.XAttribute("InkList", "Ink/Spot%20Orange Ink/Spot%20Teal Ink/$ID/Process%20Black"),
            new System.Xml.Linq.XAttribute("InkPercentages", "60 30 20"), new System.Xml.Linq.XAttribute("BaseColor", "n"),
            new System.Xml.Linq.XAttribute("Name", "Mixed Ink Orange Teal Black")));
        var mixed = document.Swatches.Find("Mixed Ink Orange Teal Black")!;
        document.Pages[0].AddRectangle(new Rect(36, 70, 100, 95), new ShapeStyle { Fill = mixed, Stroke = Swatch.None });

        using var pdf = Export(document);

        // 03-color-swatches p4: /CS0 cs 0.6 0.3 0.2 scn in [/DeviceN [/Spot#20Orange /Spot#20Teal /Black] /DeviceCMYK
        // <type 4> <</Colorants <<both Separations>> /Process <</ColorSpace /DeviceCMYK ...>> /Subtype /NChannel>>].
        Assert.Equal(
            [new ColorUse(false, "DeviceN Spot Orange|Spot Teal|Black DeviceCMYK colorants=Separation Spot Orange DeviceCMYK C0=[0 0 0 0] C1=[0 0.7 1 0]|Separation Spot Teal DeviceCMYK C0=[0 0 0 0] C1=[1 0 0.4 0.1] process=DeviceCMYK", "0.6 0.3 0.2")],
            Uses(pdf, 1).Colors);
    }

    [Fact]
    public void The_ink_mix_function_is_the_one_indesign_writes()
    {
        var orange = new ColorInk("Spot Orange", new ResolvedColor(ColorSpaceKind.Cmyk, [0, 0.7, 1, 0]));
        var teal = new ColorInk("Spot Teal", new ResolvedColor(ColorSpaceKind.Cmyk, [1, 0, 0.4, 0.1]));

        // 03-color-swatches p4, the tint transform of [/DeviceN [/Spot#20Orange /Spot#20Teal /Black] /DeviceCMYK ...]
        // (object 30 of its reference.pdf), whitespace normalised.
        const string Expected = "{1.000000 4 1 roll 1.000000 4 1 roll 1.000000 4 1 roll 0 index 1.000000 cvr exch sub 4 1 roll 7 -1 roll 3 index 0.000000 mul 1.000000 cvr exch sub mul 2 index 1.000000 mul 1.000000 cvr exch sub mul 1.000000 cvr exch sub 7 1 roll 6 -1 roll 3 index 0.700000 mul 1.000000 cvr exch sub mul 2 index 0.000000 mul 1.000000 cvr exch sub mul 1.000000 cvr exch sub 6 1 roll 5 -1 roll 3 index 1.000000 mul 1.000000 cvr exch sub mul 2 index 0.400000 mul 1.000000 cvr exch sub mul 1.000000 cvr exch sub 5 1 roll 4 -1 roll 3 index 0.000000 mul 1.000000 cvr exch sub mul 2 index 0.100000 mul 1.000000 cvr exch sub mul 1.000000 cvr exch sub 4 1 roll pop pop pop }";
        Assert.Equal(Expected, PdfDocumentBuilder.InkMixFunction([orange, teal, ColorInk.ProcessInks[3]]));
    }

    [Fact]
    public void A_tinted_spot_keeps_its_ink_and_scales_its_tint()
    {
        var spot = ResolvedColor.Mix([new ColorInk("Spot", new ResolvedColor(ColorSpaceKind.Cmyk, [0, 0.7, 1, 0]))], [1]);
        var tinted = spot.WithTint(40);

        Assert.Equal([0.4], tinted.InkTints);
        Assert.Equal("Spot", Assert.Single(tinted.Inks!).Name);
        Assert.Equal([0, 0.28, 0.4, 0], tinted.Components.Select(value => Math.Round(value, 6)));
    }

    // ---- against InDesign's own PDFs (when the doc-samples are present) -------------------------------------

    /// <summary>
    /// Every colour our page selects in a Separation, DeviceN or Lab space is one InDesign's page selects, with the
    /// same space definition (ink name, alternate, tint transform end points) and the same tints, and the other way
    /// round (03-color-swatches p1 [Registration] and Lab, p3 spots in Lab, CMYK and RGB at 100% and 40%, p4 a mixed ink
    /// of two spots and Black and the 16 swatches of a mixed ink group; 12-pdf-output
    /// p1 spot fill, tint and text; 03-color-overprint p4 spot fill and tint).
    /// </summary>
    [Theory]
    [InlineData("03-color-swatches", 1)]
    [InlineData("03-color-swatches", 3)]
    [InlineData("03-color-swatches", 4)]
    [InlineData("12-pdf-output", 1)]
    [InlineData("03-color-overprint", 4)]
    public void Spot_and_lab_colours_match_the_reference(string name, int page)
    {
        if (SampleExport(name) is not var (ours, theirs))
        {
            return;
        }
        using (ours)
        using (theirs)
        {
            var expected = Uses(theirs, page).Colors.Distinct().OrderBy(use => use.ToString(), StringComparer.Ordinal).ToList();
            var actual = Uses(ours, page).Colors.Distinct().OrderBy(use => use.ToString(), StringComparer.Ordinal).ToList();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>Our export of a doc-sample and InDesign's reference, or null when the samples are not present.</summary>
    internal static (PdfDocument Ours, PdfDocument Theirs)? SampleExport(string name, string reference = "reference.pdf", Action<PdfExportOptions>? configure = null)
    {
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == name) is not { Idml: { } idml } sample)
        {
            return null;
        }
        var options = new PdfExportOptions { Fonts = sample.FontOptions(TestSupport.FontDirectory), DocumentPath = idml };
        foreach (var directory in sample.LinkDirectories)
        {
            options.LinkDirectories.Add(directory);
        }
        configure?.Invoke(options);
        using var document = IdmlDocument.Open(idml);
        return (PdfDocument.Open(TestSupport.Export(document, options)), PdfDocument.Open(File.ReadAllBytes(Path.Combine(sample.Directory, reference))));
    }
}
