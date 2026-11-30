using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Rendering;
using CoreIdml.Xml;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Conditional text: InDesign 20's export of the doc-samples 11-long-conditional-text package leaves out the text in
/// <c>HiddenText</c> (its conditions are all hidden) without closing the gap: both spaces around a hidden span stay
/// (p1, p2), and a hidden paragraph takes its paragraph break with it (p3: the next paragraph sits one line below the
/// first). A run with a visible condition among hidden ones is drawn (p4).
/// </summary>
public sealed class ConditionalTextTests
{
    private static XElement Run(string? conditions, params object[] content) =>
        new("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle),
            conditions is null ? null : new XAttribute("AppliedConditions", conditions), content);

    /// <summary>
    /// "In person [Print: by carriage] [hidden] and [Print+Online: told]." then a hidden paragraph, then "Last.", in a
    /// frame of <paramref name="bounds"/>.
    /// </summary>
    private static TextFrame ConditionalFrame(IdmlDocument document, Rect bounds, string hidden)
    {
        var style = document.Styles.AddParagraphStyle("Body", new ParagraphFormat { FontFamily = "Liberation Serif", PointSize = 10, Leading = 12 });
        var frame = document.Pages[0].AddText(bounds, "In person ", style);
        frame.Story.Element.Descendants("CharacterStyleRange").First().AddAfterSelf(
            Run("Condition/Print", new XElement("Content", "by carriage")),
            Run(null,
                new XElement("Content", " "),
                new XElement("HiddenText",
                    new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", style.Reference),
                        Run("Condition/Online", new XElement("Content", hidden)))),
                new XElement("Content", " and ")),
            Run("Condition/Online Condition/Print", new XElement("Content", "told")),
            Run(null,
                new XElement("Content", "."),
                new XElement("Br"),
                new XElement("HiddenText",
                    new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", style.Reference),
                        Run("Condition/Draft", new XElement("Content", hidden), new XElement("Br")))),
                new XElement("Content", "Last.")));
        return frame;
    }

    [Fact]
    public void Hidden_text_is_not_drawn_and_leaves_both_spaces()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var frame = ConditionalFrame(document, new Rect(0, 0, 400, 100), "through the website");

        var runs = new IdmlRenderer(document, TestSupport.ExportOptions()).LayoutStory(frame.Story).OpsByFrame.Values
            .SelectMany(ops => ops).OfType<GlyphRunOp>().Where(run => run.Text.Length > 0).ToList();
        var lines = runs.GroupBy(run => run.Y).OrderBy(line => line.Key).Select(line => string.Concat(line.Select(run => run.Text)).Trim()).ToList();

        Assert.Equal(["In person by carriage  and told.", "Last."], lines);
        // The hidden paragraph and its break take no room: "Last." is on the next line, one leading down.
        var baselines = runs.Select(run => run.Y).Distinct().Order().ToList();
        Assert.Equal(12, Math.Abs(baselines[1] - baselines[0]), 3);
    }

    [Fact]
    public void Hidden_text_does_not_count_towards_overset()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var frame = ConditionalFrame(document, new Rect(0, 0, 400, 30), string.Concat(Enumerable.Repeat("a long hidden passage ", 50)));

        using var measurer = new TextMeasurer(document, TestSupport.ExportOptions().Fonts);
        var fit = measurer.CheckFit(frame.Story);

        Assert.False(fit.Overset);
        Assert.Equal(2, fit.Lines);
    }
}
