using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Rendering;
using CoreIdml.Xml;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// No Break (<c>NoBreak="true"</c> on a character range), from doc-samples 07-char-language-nobreak p2: "Mr. Bennet",
/// "Netherfield Park" and "four or five thousand" with No Break, Liberation Serif 13 pt on 12.5 pt leading in a
/// 249.75 pt column, next to the same text without it. InDesign breaks both columns into the same five lines (none of
/// the phrases falls at a line end there), so the sample pins that No Break moves nothing it need not move; that a
/// phrase falling at a line end moves to the next line whole is InDesign's documented behaviour, not measured.
/// </summary>
public sealed class NoBreakTests
{
    private static readonly string[] Parts =
    [
        "“My dear ", "Mr. Bennet", ",” said his lady to him one day, “have you heard that ", "Netherfield Park",
        " is let at last? Mrs. Long says that it is taken by a young man of large fortune from the north of England, ",
        "four or five thousand", " a year.”",
    ];

    private static readonly string[] Phrases = [Parts[1], Parts[3], Parts[5]];

    /// <summary>The lines of the paragraph set in a column <paramref name="width"/> wide (odd parts with No Break).</summary>
    private static List<string> Lines(double width, bool noBreak)
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var style = document.Styles.AddParagraphStyle("Body", new ParagraphFormat { FontFamily = "Liberation Serif", PointSize = 13, Leading = 12.5 });
        var frame = document.Pages[0].AddText(new Rect(0, 0, width, 400), Parts[0], style);
        var last = frame.Story.Element.Descendants("CharacterStyleRange").First();
        for (var i = 1; i < Parts.Length; i++)
        {
            var range = new XElement("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle),
                noBreak && i % 2 == 1 ? new XAttribute("NoBreak", "true") : null, new XElement("Content", Parts[i]));
            last.AddAfterSelf(range);
            last = range;
        }
        var runs = new IdmlRenderer(document, TestSupport.ExportOptions()).LayoutStory(frame.Story).OpsByFrame.Values
            .SelectMany(ops => ops).OfType<GlyphRunOp>().Where(run => run.Text.Length > 0).ToList();
        return runs.GroupBy(run => Math.Round(run.Y, 2)).OrderBy(line => line.Key)
            .Select(line => string.Concat(line.Select(run => run.Text)).Trim()).ToList();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_sample_column_breaks_as_InDesign_with_and_without_no_break(bool noBreak)
    {
        // reference.pdf p2, both columns.
        Assert.Equal(
        [
            "“My dear Mr. Bennet,” said his lady to him one",
            "day, “have you heard that Netherfield Park is",
            "let at last? Mrs. Long says that it is taken by a",
            "young man of large fortune from the north of",
            "England, four or five thousand a year.”",
        ], Lines(249.75, noBreak));
    }

    [Fact]
    public void No_line_ends_inside_text_with_no_break()
    {
        var splitWithout = 0;
        for (var width = 120.0; width <= 250; width += 3)
        {
            var with = Lines(width, noBreak: true);
            Assert.DoesNotContain(with, line => Phrases.Any(phrase => SplitsAtEnd(line, phrase)));
            splitWithout += Lines(width, noBreak: false).Count(line => Phrases.Any(phrase => SplitsAtEnd(line, phrase)));
        }
        // The widths do put a phrase across a line end when it has no No Break, so the check above means something.
        Assert.True(splitWithout > 0);
    }

    [Fact]
    public void A_spec_run_with_no_break_is_written_as_InDesign_stores_it_and_never_breaks_inside()
    {
        var splitWithout = 0;
        for (var width = 120.0; width <= 250; width += 6)
        {
            using var with = SpecDocument(width, noBreak: true);
            using var without = SpecDocument(width, noBreak: false);
            Assert.DoesNotContain(SpecLines(with), line => SplitsAtEnd(line, "Mr. Bennet"));
            splitWithout += SpecLines(without).Count(line => SplitsAtEnd(line, "Mr. Bennet"));
        }
        Assert.True(splitWithout > 0);

        using var document = SpecDocument(200, noBreak: true);
        var path = Path.Combine(TestSupport.OutputDirectory(nameof(NoBreakTests)), "spec-nobreak.idml");
        document.Save(path);
        using var reopened = IdmlDocument.Open(path);
        XElement Range(Func<string, bool> text) => reopened.Stories.SelectMany(story => story.Element.Descendants("Content"))
            .Single(content => text(content.Value)).Parent!;
        var range = Range(text => text == "Mr. Bennet");
        Assert.Equal("true", range.Attribute("NoBreak")?.Value);
        Assert.Null(Range(text => text.StartsWith('\u201c')).Attribute("NoBreak"));
    }

    /// <summary>The p2 paragraph made from a spec, "Mr. Bennet" a run of its own (with noBreak when asked).</summary>
    private static IdmlDocument SpecDocument(double width, bool noBreak) =>
        CoreIdml.Json.IdmlJson.CreateDocument($$"""
        { "pages": [ { "items": [ { "type": "text", "x": 0, "y": 0, "width": {{width.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "height": 400,
          "paragraphs": [ { "font": "Liberation Serif", "size": 13, "leading": 12.5, "runs": [
            { "text": "“My dear " }, { "text": "Mr. Bennet"{{(noBreak ? ", \"noBreak\": true" : string.Empty)}} },
            { "text": ",” said his lady to him one day, “have you heard that Netherfield Park is let at last?" } ] } ] } ] } ] }
        """);

    private static List<string> SpecLines(IdmlDocument document)
    {
        var story = document.Stories.Single(story => story.Text.Length > 0);
        var runs = new IdmlRenderer(document, TestSupport.ExportOptions()).LayoutStory(story).OpsByFrame.Values
            .SelectMany(ops => ops).OfType<GlyphRunOp>().Where(run => run.Text.Length > 0).ToList();
        return runs.GroupBy(run => Math.Round(run.Y, 2)).OrderBy(line => line.Key)
            .Select(line => string.Concat(line.Select(run => run.Text)).Trim()).ToList();
    }

    /// <summary>
    /// The line ends inside <paramref name="phrase"/>: with a start of it followed by a space ("Mr.") or with a
    /// hyphenated start of a word of it ("Nether-").
    /// </summary>
    private static bool SplitsAtEnd(string line, string phrase)
    {
        for (var length = 1; length < phrase.Length; length++)
        {
            var start = phrase[..length];
            if ((phrase[length] == ' ' && line.EndsWith(start, StringComparison.Ordinal))
                || (char.IsLetter(phrase[length]) && char.IsLetter(start[^1]) && line.EndsWith(start + "-", StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }
}
