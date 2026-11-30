using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Json;

namespace CoreIdml.Tests;

/// <summary>
/// Spot and Lab swatches: written as InDesign writes them (03-color-swatches Graphic.xml: <c>Model="Spot"</c>,
/// <c>SpotInkAliasSpotColorReference="n"</c>, an <c>Ink</c> named as the swatch) and resolved to their inks.
/// </summary>
public sealed class SpotSwatchTests
{
    private static XElement Graphic(IdmlDocument document) => document.Package.GetXml("Resources/Graphic.xml").Root!;

    [Fact]
    public void A_spot_swatch_is_written_with_its_own_ink_and_survives_a_round_trip()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Swatches.AddSpotLab("PANTONE 185 C", 50, 74, 48);

        using var reopened = IdmlDocument.Open(document.ToArray());
        var color = Graphic(reopened).Elements("Color").Single(element => element.Attribute("Name")?.Value == "PANTONE 185 C");
        Assert.Equal("Spot", color.Attribute("Model")?.Value);
        Assert.Equal("LAB", color.Attribute("Space")?.Value);
        Assert.Equal("50 74 48", color.Attribute("ColorValue")?.Value);
        Assert.Equal("n", color.Attribute("SpotInkAliasSpotColorReference")?.Value);
        var inks = Graphic(reopened).Elements("Ink").Select(ink => ink.Attribute("Name")?.Value).ToList();
        Assert.Contains("Spot Orange", inks);
        Assert.Contains("PANTONE 185 C", inks);
        CreateDocumentTests.AssertValid(reopened);

        var resolved = reopened.Swatches.ResolveColor("Color/PANTONE 185 C")!;
        var ink = Assert.Single(resolved.Inks!);
        Assert.Equal("PANTONE 185 C", ink.Name);
        Assert.Equal([50, 74, 48], ink.Alternate.Lab);
        Assert.Equal([1.0], resolved.InkTints);
    }

    [Fact]
    public void Tints_of_spots_and_process_colours_resolve_as_indesign_prints_them()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        document.Swatches.AddSpotCmyk("Spot Orange", 0, 70, 100, 0);
        document.Swatches.AddCmyk("Process Orange", 0, 70, 100, 0);

        var spot = document.Swatches.ResolveColor("Color/Spot Orange")!.WithTint(40);
        var process = document.Swatches.ResolveColor("Color/Process Orange")!.WithTint(40);

        Assert.Equal([0.4], spot.InkTints);
        Assert.Null(process.Inks);
        Assert.Equal(process.Components, spot.Components);
    }

    [Fact]
    public void A_spec_colour_with_spot_true_is_a_spot_swatch_the_summary_lists()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });

        IdmlJson.Apply(document, """
            { "colors": [ { "name": "PANTONE 185 C", "spot": true, "lab": [50, 74, 48] }, { "name": "Brand", "cmyk": [0, 90, 85, 0] },
                          { "name": "Teal ink", "spot": true, "hex": "#00788C" } ] }
            """);

        Assert.Equal("Spot", Graphic(document).Elements("Color").Single(color => color.Attribute("Name")?.Value == "Teal ink").Attribute("Model")?.Value);
        Assert.Equal("0 120 140", Graphic(document).Elements("Color").Single(color => color.Attribute("Name")?.Value == "Teal ink").Attribute("ColorValue")?.Value);
        Assert.Equal(["PANTONE 185 C", "Teal ink"], IdmlJson.Summarize(document).SpotInks);
        Assert.Null(document.Swatches.ResolveColor("Color/Brand")!.Inks);
    }

    [Fact]
    public void Registration_is_the_all_ink()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });

        var registration = document.Swatches.ResolveColor("Color/Registration")!;

        Assert.Equal("All", Assert.Single(registration.Inks!).Name);
        Assert.Equal([1, 1, 1, 1], registration.Components);
    }
}
