using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Hyperlinks, cross-references and bookmarks, as InDesign 20 writes them with Hyperlinks and Bookmarks on (measured in
/// the reference.pdf of doc-samples 11-long-links-bookmarks, 11-long-toc-index and 11-long-data-merge): a link
/// annotation over each source, named destinations <c>document.indd:Name:key</c>, and the bookmarks as the outline.
/// </summary>
public sealed partial class HyperlinkTests
{
    private const string Url = "https://example.com/netherfield";

    /// <summary>
    /// The sample's cases in one document: page 1 has a URL link on text (visible, thin, blue, no highlight), the same
    /// URL on a 160 × 50 pt box, a link to page 2 (Fit in Window) and a cross-reference to a heading on page 2 (invisible);
    /// page 2 has the heading "The Ball" (Liberation Sans Bold 16 pt on 19 pt) with a text anchor. Bookmarks: "The Ball"
    /// with "Page two" nested under it.
    /// </summary>
    private static IdmlDocument LinkedDocument()
    {
        var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792), PageCount = 2 });
        var body = document.Styles.AddParagraphStyle("Body", new ParagraphFormat { FontFamily = "Liberation Serif", PointSize = 10, Leading = 12.5 });
        var head = document.Styles.AddParagraphStyle("Head", new ParagraphFormat { FontFamily = "Liberation Sans", FontStyle = "Bold", PointSize = 16, Leading = 19 });

        var text = document.Pages[0].AddText(new Rect(36, 90, 500, 100), "Visit the ", body);
        var run = text.Story.Element.Descendants("CharacterStyleRange").First();
        run.Add(
            new XElement("HyperlinkTextSource", new XAttribute("Self", "src1"), new XAttribute("Name", "Agent link source"), new XElement("Content", "Netherfield estate agent")),
            new XElement("Content", " online."), new XElement("Br"),
            new XElement("HyperlinkTextSource", new XAttribute("Self", "src2"), new XAttribute("Name", "Page source"), new XElement("Content", "Go to page two.")),
            new XElement("Br"),
            new XElement("CrossReferenceSource", new XAttribute("Self", "src3"), new XAttribute("Name", "Xref source"), new XElement("Content", "“The Ball”")));
        var box = document.Pages[0].AddRectangle(new Rect(36, 220, 160, 50), name: "box");

        var heading = document.Pages[1].AddText(new Rect(36, 90, 500, 100), string.Empty, head);
        heading.Story.Element.Descendants("CharacterStyleRange").First().Add(
            new XElement("ParagraphDestination", new XAttribute("Self", "ParagraphDestination/Ball paragraph"), new XAttribute("Name", "Ball paragraph"), new XAttribute("DestinationUniqueKey", "6")),
            new XElement("HyperlinkTextDestination", new XAttribute("Self", "HyperlinkTextDestination/Ballroom"), new XAttribute("Name", "Ballroom"), new XAttribute("DestinationUniqueKey", "5")),
            new XElement("Content", "The Ball"));

        static XElement Hyperlink(string self, string source, bool visible, string width, string highlight, string color, string destination) =>
            new("Hyperlink", new XAttribute("Self", self), new XAttribute("Name", self), new XAttribute("Source", source),
                new XAttribute("Visible", visible ? "true" : "false"), new XAttribute("Highlight", highlight), new XAttribute("Width", width),
                new XAttribute("BorderStyle", "Solid"), new XAttribute("Hidden", "false"),
                new XElement("Properties", new XElement("BorderColor", new XAttribute("type", "enumeration"), color),
                    new XElement("Destination", new XAttribute("type", "object"), destination)));
        document.DesignMap.Add(
            new XElement("HyperlinkPageDestination", new XAttribute("Self", "HyperlinkPageDestination/Page two"), new XAttribute("Name", "Page two"),
                new XAttribute("DestinationPage", document.Pages[1].Id), new XAttribute("ViewSetting", "FitWindow"), new XAttribute("DestinationUniqueKey", "4")),
            new XElement("HyperlinkURLDestination", new XAttribute("Self", "HyperlinkURLDestination/Netherfield URL"), new XAttribute("Name", "Netherfield URL"),
                new XAttribute("DestinationURL", Url), new XAttribute("DestinationUniqueKey", "1")),
            new XElement("HyperlinkPageItemSource", new XAttribute("Self", "src4"), new XAttribute("Name", "Box source"), new XAttribute("SourcePageItem", box.Id)),
            Hyperlink("u128", "src1", visible: true, "Thin", "None", "Blue", "HyperlinkURLDestination/Netherfield URL"),
            Hyperlink("u1d6", "src2", visible: true, "Medium", "Invert", "Green", "HyperlinkPageDestination/Page two"),
            Hyperlink("u1de", "src3", visible: false, "Thin", "None", "Black", "ParagraphDestination/Ball paragraph"),
            Hyperlink("u12f", "src4", visible: false, "Thin", "None", "Black", "HyperlinkURLDestination/Netherfield URL"),
            new XElement("Bookmark", new XAttribute("Self", "b1"), new XAttribute("Name", "The Ball"), new XAttribute("Destination", "HyperlinkTextDestination/Ballroom"),
                new XElement("Bookmark", new XAttribute("Self", "b2"), new XAttribute("Name", "Page two"), new XAttribute("Destination", "HyperlinkPageDestination/Page two"))));
        return document;
    }

    private static PdfExportOptions Options(bool links = true, bool bookmarks = true)
    {
        var options = TestSupport.ExportOptions();
        options.DocumentPath = Path.Combine(TestSupport.OutputDirectory(nameof(HyperlinkTests)), "source.idml");
        options.IncludeHyperlinks = links;
        options.IncludeBookmarks = bookmarks;
        return options;
    }

    // ---- reading the PDF's objects ---------------------------------------------------------------------

    private static IToken Resolve(PdfDocument pdf, IToken token) =>
        token is IndirectReferenceToken reference ? Resolve(pdf, pdf.Structure.GetObject(reference.Data).Data) : token;

    private static DictionaryToken? Dictionary(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) ? Resolve(pdf, value) as DictionaryToken : null;

    private static double[] Numbers(PdfDocument pdf, IToken token) =>
        ((ArrayToken)Resolve(pdf, token)).Data.Select(value => ((NumericToken)Resolve(pdf, value)).Double).ToArray();

    private static string? Text(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) ? Resolve(pdf, value) switch
        {
            StringToken s => s.Data,
            HexToken h => h.Data,
            NameToken n => n.Data,
            _ => null,
        } : null;

    private sealed record Link(double[] Rect, string? Uri, string? Destination, double[]? Border, double? Width, double[]? Color, string Highlight);

    private static List<Link> Links(PdfDocument pdf, int page)
    {
        var result = new List<Link>();
        if (!pdf.GetPage(page).Dictionary.Data.TryGetValue("Annots", out var annots))
        {
            return result;
        }
        foreach (var token in ((ArrayToken)Resolve(pdf, annots)).Data)
        {
            var annotation = (DictionaryToken)Resolve(pdf, token);
            var rect = Numbers(pdf, annotation.Data["Rect"]);
            rect = [Math.Min(rect[0], rect[2]), Math.Min(rect[1], rect[3]), Math.Max(rect[0], rect[2]), Math.Max(rect[1], rect[3])];
            var action = Dictionary(pdf, annotation, "A");
            var border = Dictionary(pdf, annotation, "BS");
            result.Add(new Link(rect, action is null ? null : Text(pdf, action, "URI"), action is null ? null : Text(pdf, action, "D"),
                annotation.Data.TryGetValue("Border", out var b) ? Numbers(pdf, b) : null,
                border is not null && border.Data.TryGetValue("W", out var w) ? ((NumericToken)w).Double : null,
                annotation.Data.TryGetValue("C", out var c) ? Numbers(pdf, c) : null,
                Text(pdf, annotation, "H") ?? "I"));
        }
        return result;
    }

    /// <summary>The named destinations: name → (1-based page, the view after the page reference).</summary>
    private static Dictionary<string, (int Page, string View)> Destinations(PdfDocument pdf)
    {
        var result = new Dictionary<string, (int, string)>(StringComparer.Ordinal);
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        if (Dictionary(pdf, catalog, "Names") is not { } names || Dictionary(pdf, names, "Dests") is not { } tree)
        {
            return result;
        }
        var pages = Enumerable.Range(1, pdf.NumberOfPages).ToDictionary(number => pdf.Structure.GetObject(PageReference(pdf, number)).Number, number => number);
        var array = ((ArrayToken)Resolve(pdf, tree.Data["Names"])).Data;
        for (var i = 0; i + 1 < array.Count; i += 2)
        {
            var name = Resolve(pdf, array[i]) is StringToken s ? s.Data : ((HexToken)Resolve(pdf, array[i])).Data;
            var destination = ((ArrayToken)Resolve(pdf, array[i + 1])).Data;
            var page = pages[((IndirectReferenceToken)destination[0]).Data];
            var view = string.Join(' ', destination.Skip(1).Select(token => token switch
            {
                NameToken n => "/" + n.Data,
                NumericToken n => n.Double.ToString(CultureInfo.InvariantCulture),
                _ => "null",
            }));
            result[name] = (page, view);
        }
        return result;
    }

    private static IndirectReference PageReference(PdfDocument pdf, int number)
    {
        // The page tree's kids, in order (our files and the references have one level).
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        var kids = new List<IndirectReference>();
        void Walk(IToken node)
        {
            var dictionary = (DictionaryToken)Resolve(pdf, node);
            if (dictionary.Data.TryGetValue("Kids", out var children))
            {
                foreach (var kid in ((ArrayToken)Resolve(pdf, children)).Data)
                {
                    if (Resolve(pdf, kid) is DictionaryToken child && child.Data.ContainsKey("Kids"))
                    {
                        Walk(kid);
                    }
                    else
                    {
                        kids.Add(((IndirectReferenceToken)kid).Data);
                    }
                }
            }
        }
        Walk(catalog.Data["Pages"]);
        return kids[number - 1];
    }

    private sealed record Bookmark(string Title, string Destination, int Count, IReadOnlyList<Bookmark> Children);

    private static List<Bookmark> Outline(PdfDocument pdf)
    {
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        if (Dictionary(pdf, catalog, "Outlines") is not { } root || !root.Data.ContainsKey("First"))
        {
            return [];
        }
        List<Bookmark> Siblings(IToken? first)
        {
            var list = new List<Bookmark>();
            for (var token = first; token is not null;)
            {
                var item = (DictionaryToken)Resolve(pdf, token);
                list.Add(new Bookmark(Text(pdf, item, "Title")!, Text(pdf, Dictionary(pdf, item, "A")!, "D")!,
                    item.Data.TryGetValue("Count", out var count) ? (int)((NumericToken)count).Double : 0,
                    Siblings(item.Data.GetValueOrDefault("First"))));
                token = item.Data.GetValueOrDefault("Next");
            }
            return list;
        }
        return Siblings(root.Data["First"]);
    }

    private static (double Left, double Right, double Baseline) Extent(UglyToad.PdfPig.Content.Page page, string first, string last)
    {
        var words = page.GetWords().ToList();
        var start = words.First(word => word.Text.StartsWith(first, StringComparison.Ordinal));
        var end = words.Skip(words.IndexOf(start)).First(word => word.Text.EndsWith(last, StringComparison.Ordinal));
        return (start.Letters[0].StartBaseLine.X, end.Letters[^1].EndBaseLine.X, start.Letters[0].StartBaseLine.Y);
    }

    // ---- what InDesign writes -----------------------------------------------------------------------------

    [Fact]
    public void A_text_source_gets_a_link_over_its_text_and_the_fonts_bounding_box()
    {
        using var document = LinkedDocument();
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options()));

        var links = Links(pdf, 1);
        var agent = links.Single(link => link.Uri == Url && link.Color is not null);
        var (left, right, baseline) = Extent(pdf.GetPage(1), "Netherfield", "agent");
        // 11-long-links-bookmarks p1: [72.0645 692.034 166.469 704.881] around the baseline at 695.066, 10 pt Liberation
        // Serif (head yMin -621, yMax 2010 of 2048).
        Assert.Equal(left, agent.Rect[0], 0.01);
        Assert.Equal(right, agent.Rect[2], 0.01);
        Assert.Equal(baseline - (10 * 621 / 2048.0), agent.Rect[1], 0.01);
        Assert.Equal(baseline + (10 * 2010 / 2048.0), agent.Rect[3], 0.01);
        // Visible, thin (the default border, not written), blue, no highlight.
        Assert.Null(agent.Border);
        Assert.Equal([0, 0, 1], agent.Color!);
        Assert.Equal("N", agent.Highlight);
    }

    [Fact]
    public void Visible_medium_invisible_and_page_item_links_are_written_as_InDesign_writes_them()
    {
        using var document = LinkedDocument();
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options()));

        var links = Links(pdf, 1);
        Assert.Equal(4, links.Count);
        // Medium, green, highlight Invert (the PDF default, not written): /BS W 2, /Border [0 0 2].
        var page = links.Single(link => link.Destination == "source.indd:Page two:4");
        Assert.Equal([0, 0, 2], page.Border!);
        Assert.Equal(2, page.Width);
        Assert.Equal([0.31, 1, 0.31], page.Color!, (a, b) => Math.Abs(a - b) < 0.001);
        Assert.Equal("I", page.Highlight);
        // An invisible cross-reference: a zero-width border, no colour.
        var xref = links.Single(link => link.Destination == "source.indd:Ball paragraph:6");
        Assert.Equal([0, 0, 0], xref.Border!);
        Assert.Equal(0, xref.Width);
        Assert.Null(xref.Color);
        // The box (36..196 x 522..572 in PDF space) with 2 pt to spare on every side: [34 520 198 574].
        var box = links.Single(link => link.Uri == Url && link.Color is null);
        Assert.Equal([34, 520, 198, 574], box.Rect, (a, b) => Math.Abs(a - b) < 0.01);
        // In the order the sources are drawn: the text first, line by line, then the box.
        Assert.Equal([Url, "source.indd:Page two:4", "source.indd:Ball paragraph:6", Url], links.Select(link => link.Uri ?? link.Destination));
    }

    [Fact]
    public void Destinations_are_named_and_placed_as_InDesign_places_them()
    {
        using var document = LinkedDocument();
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options()));

        var destinations = Destinations(pdf);
        var (_, _, baseline) = Extent(pdf.GetPage(2), "The", "Ball");
        // A text anchor: 1 pt left of the text and 1 pt below the top of the line's leading, rounded down
        // (11-long-links-bookmarks: "The Ball" at x 36, baseline 690.35, leading 19 -> /XYZ 35 708).
        var top = Math.Floor(baseline + 19 - 1).ToString(CultureInfo.InvariantCulture);
        Assert.Equal((2, $"/XYZ 35 {top} null"), destinations["source.indd:Ballroom:5"]);
        Assert.Equal((2, $"/XYZ 35 {top} null"), destinations["source.indd:Ball paragraph:6"]);
        // Fit in Window.
        Assert.Equal((2, "/Fit"), destinations["source.indd:Page two:4"]);
    }

    [Fact]
    public void Bookmarks_are_the_outline_nested_and_open()
    {
        using var document = LinkedDocument();
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options()));

        var outline = Outline(pdf);

        var ball = Assert.Single(outline);
        Assert.Equal(("The Ball", "source.indd:Ballroom:5", 1), (ball.Title, ball.Destination, ball.Count));
        var nested = Assert.Single(ball.Children);
        Assert.Equal(("Page two", "source.indd:Page two:4"), (nested.Title, nested.Destination));
    }

    [Fact]
    public void Links_to_pages_left_out_of_a_page_range_go_nowhere()
    {
        using var document = LinkedDocument();
        var options = Options();
        options.Pages = [1];
        using var pdf = PdfDocument.Open(TestSupport.Export(document, options));

        // Page 2 (the page link's and the cross-reference's destination) is not exported: both keep their area but no
        // action, and no link names a destination the PDF does not define. The URL links are unaffected.
        var links = Links(pdf, 1);
        Assert.Equal(4, links.Count);
        Assert.Equal(2, links.Count(link => link.Uri == Url));
        Assert.Equal(2, links.Count(link => link.Uri is null && link.Destination is null));
        var defined = Destinations(pdf);
        Assert.All(links.Where(link => link.Destination is not null), link => Assert.Contains(link.Destination!, defined.Keys));
        // The bookmarks go to page 2 too: no outline.
        Assert.Empty(Outline(pdf));
    }

    [Fact]
    public void Links_and_bookmarks_can_be_left_out()
    {
        using var document = LinkedDocument();
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options(links: false, bookmarks: false)));

        Assert.Empty(Links(pdf, 1));
        Assert.Empty(Outline(pdf));
    }

    [Fact]
    public void The_json_options_turn_links_and_bookmarks_off()
    {
        var defaults = CoreIdml.Pdf.Json.PdfJson.ParseExportOptions("{}");
        var off = CoreIdml.Pdf.Json.PdfJson.ParseExportOptions("""{"includeHyperlinks":false,"includeBookmarks":false}""");

        Assert.True(defaults.IncludeHyperlinks);
        Assert.True(defaults.IncludeBookmarks);
        Assert.False(off.IncludeHyperlinks);
        Assert.False(off.IncludeBookmarks);
    }

    [Fact]
    public void Hidden_conditional_text_has_no_link()
    {
        using var document = LinkedDocument();
        var source = document.Stories.SelectMany(story => story.Element.Descendants("HyperlinkTextSource")).First();
        var hidden = new XElement("HiddenText", new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", IdmlNames.BasicParagraphStyle),
            new XElement("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle), new XAttribute("AppliedConditions", "Condition/Online"),
                new XElement(source))));
        source.ReplaceWith(hidden);
        using var pdf = PdfDocument.Open(TestSupport.Export(document, Options()));

        Assert.DoesNotContain(Links(pdf, 1), link => link.Color is [0, 0, 1]);
    }

    // ---- against InDesign's own PDFs (when the doc-samples are present) -------------------------------------

    [Theory]
    [InlineData("11-long-links-bookmarks")]
    [InlineData("11-long-toc-index")]
    [InlineData("11-long-data-merge")]
    public void Links_destinations_and_outline_match_the_reference(string name)
    {
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == name) is not { Idml: { } idml, ReferencePdf: { } reference } sample)
        {
            return;
        }
        var options = new PdfExportOptions { Fonts = sample.FontOptions(TestSupport.FontDirectory), DocumentPath = idml };
        foreach (var directory in sample.LinkDirectories)
        {
            options.LinkDirectories.Add(directory);
        }
        using var document = IdmlDocument.Open(idml);
        using var ours = PdfDocument.Open(TestSupport.Export(document, options));
        using var theirs = PdfDocument.Open(File.ReadAllBytes(reference));

        Assert.Equal(theirs.NumberOfPages, ours.NumberOfPages);
        for (var page = 1; page <= theirs.NumberOfPages; page++)
        {
            var expected = Links(theirs, page);
            var actual = Links(ours, page);
            Assert.Equal(expected.Select(link => (link.Uri, link.Destination, link.Border is { } b ? string.Join(' ', b) : null, link.Highlight)),
                actual.Select(link => (link.Uri, link.Destination, link.Border is { } b ? string.Join(' ', b) : null, link.Highlight)));
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Rect, actual[i].Rect, (a, b) => Math.Abs(a - b) < 0.05);
                Assert.Equal(expected[i].Color ?? [], actual[i].Color ?? [], (a, b) => Math.Abs(a - b) < 0.001);
            }
        }
        Assert.Equal(Destinations(theirs), Destinations(ours));
        Assert.Equal(Flatten(Outline(theirs)), Flatten(Outline(ours)));

        static IEnumerable<string> Flatten(IEnumerable<Bookmark> items, int depth = 0) =>
            items.SelectMany(item => Flatten(item.Children, depth + 1).Prepend($"{depth} {item.Title} {item.Destination} {item.Count}"));
    }
}
