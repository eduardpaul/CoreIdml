using System.Text.RegularExpressions;
using System.Xml.Linq;
using CoreIdml.Dom;
using UglyToad.PdfPig;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Hyperlinks, cross-references and bookmarks made with <see cref="HyperlinkCatalog"/>, against what InDesign wrote in
/// doc-samples 11-long-links-bookmarks (when present): the sample with its links stripped and made again has InDesign's
/// designmap.xml and story XML (ids aside) and exports the link annotations, destinations and outline of its
/// reference.pdf; removing them again gives the stripped document back.
/// </summary>
public sealed partial class HyperlinkTests
{
    private static readonly string[] LinkElements = ["HyperlinkPageDestination", "HyperlinkURLDestination", "HyperlinkPageItemSource", "Hyperlink", "Bookmark"];

    [Fact]
    public void Rebuilding_the_samples_links_gives_InDesigns_xml_and_pdf_and_removing_them_gives_the_stripped_document()
    {
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == "11-long-links-bookmarks") is not { Idml: { } idml, ReferencePdf: { } reference } sample)
        {
            return;
        }
        using var original = IdmlDocument.Open(idml);
        using var document = IdmlDocument.Open(idml);
        // InDesign's own links point at sources and destinations that exist.
        Assert.DoesNotContain(IdmlValidator.Validate(original).Issues, issue => issue.Code.StartsWith("hyperlink", StringComparison.Ordinal));
        Strip(document);
        var stripped = Canonical(document, linksOnly: false);
        Assert.DoesNotContain("Hyperlink", stripped, StringComparison.Ordinal);

        Rebuild(document);

        Assert.Equal(Canonical(original, linksOnly: true), Canonical(document, linksOnly: true));
        Assert.Equal(Canonical(original, linksOnly: false), Canonical(document, linksOnly: false));

        // The PDF: the reference's annotations (areas, borders, actions), named destinations and outline.
        var options = new PdfExportOptions { Fonts = sample.FontOptions(TestSupport.FontDirectory), DocumentPath = idml };
        using (var ours = PdfDocument.Open(TestSupport.Export(document, options)))
        using (var theirs = PdfDocument.Open(File.ReadAllBytes(reference)))
        {
            AssertSameLinks(theirs, ours);
        }

        // Removing everything again: hyperlinks (unwrapping their text), bookmarks, then the anchors.
        var catalog = document.Hyperlinks;
        foreach (var link in catalog.All)
        {
            link.Remove();
        }
        foreach (var bookmark in catalog.Bookmarks)
        {
            bookmark.Remove();
        }
        foreach (var anchor in catalog.Anchors)
        {
            anchor.Remove();
        }
        Assert.Equal(stripped, Canonical(document, linksOnly: false));
    }

    /// <summary>The sample's links made again, in the order InDesign's script made them (so the destination keys match).</summary>
    private static void Rebuild(IdmlDocument document)
    {
        var links = document.Hyperlinks;
        var p1 = document.RequireStory("u10e");
        var p2 = document.RequireStory("u150");
        var p3 = document.RequireStory("u186");
        links.Add(p1.FindRange("Netherfield estate agent"), HyperlinkTarget.Url("https://example.com/netherfield", "Netherfield URL"),
            new HyperlinkOptions { Name = "Agent link", SourceName = "Agent link source", Visible = true, BorderColor = "Blue" });
        links.Add(p1.FindRange("library site"), HyperlinkTarget.Url("https://example.com/library", "Library URL"),
            new HyperlinkOptions { Name = "Library link", SourceName = "Library link source" });
        var box = document.AllPageItems.Single(item => item.Id == "u12c");
        links.Add(box, HyperlinkTarget.Url("https://example.com/longbourn", "Longbourn URL"), new HyperlinkOptions { Name = "Box link", SourceName = "Box source" });
        links.Add(p2.FindRange("Go to page three."), HyperlinkTarget.ToPage(document.Pages[2], name: "Page three"),
            new HyperlinkOptions { Name = "To page three", SourceName = "Page source", Visible = true, Highlight = HyperlinkHighlight.Invert, Width = HyperlinkWidth.Medium, BorderColor = "Green" });
        var ballroom = links.AddAnchor(p3.FindRange("The Ball"), "Ballroom");
        links.Add(p2.FindRange("Go to the anchor named Ballroom."), HyperlinkTarget.ToAnchor(ballroom),
            new HyperlinkOptions { Name = "To ballroom", SourceName = "Anchor source", Visible = true, BorderColor = "Red" });
        var ballParagraph = links.AddAnchor(p3.ParagraphRange(0), "Ball paragraph", paragraph: true);
        links.AddCrossReference(p2.FindRange("“The Ball”"), ballParagraph, "Full Paragraph", new HyperlinkOptions { Name = "Xref", SourceName = "Xref source" });
        var ball = links.AddBookmark("The Ball", HyperlinkTarget.ToAnchor(ballroom));
        links.AddBookmark("Page three", HyperlinkTarget.ToPage(document.Pages[2]));
        links.AddBookmark("Bookmarks page", HyperlinkTarget.ToPage(document.Pages[3]));
        var proposal = links.AddAnchor(p3.FindRange("The Proposal"), "Proposal");
        links.AddBookmark("The Proposal (nested under The Ball)", HyperlinkTarget.ToAnchor(proposal), ball);
    }

    /// <summary>
    /// What a script stripping the sample's links would leave, written independently of the catalog: no link elements in
    /// designmap.xml, sources unwrapped (the cross-reference's text stays), anchors gone, split text joined again.
    /// </summary>
    private static void Strip(IdmlDocument document)
    {
        document.DesignMap.Elements().Where(element => LinkElements.Contains(element.Name.LocalName)).Remove();
        foreach (var story in document.Stories)
        {
            foreach (var element in story.Element.Descendants().Where(element => element.Name.LocalName is "HyperlinkTextDestination" or "ParagraphDestination").ToList())
            {
                element.Remove();
            }
            foreach (var element in story.Element.Descendants().Where(element => element.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource").ToList())
            {
                element.ReplaceWith(element.Nodes().ToList());
            }
            foreach (var run in story.Element.Descendants("CharacterStyleRange"))
            {
                var contents = run.Elements().ToList();
                for (var i = contents.Count - 1; i > 0; i--)
                {
                    if (contents[i].Name.LocalName == "Content" && contents[i - 1].Name.LocalName == "Content")
                    {
                        contents[i - 1].Value += contents[i].Value;
                        contents[i].Remove();
                    }
                }
            }
        }
    }

    /// <summary>
    /// The stories (in StoryList order) and designmap.xml (or only its link elements and cross-reference formats) as
    /// text without white space between elements, every <c>u</c> id replaced by its order of appearance.
    /// </summary>
    private static string Canonical(IdmlDocument document, bool linksOnly)
    {
        var parts = new List<XElement>();
        parts.AddRange(document.Stories.Select(story => new XElement(story.Element)));
        parts.AddRange(linksOnly
            ? document.DesignMap.Elements().Where(element => LinkElements.Contains(element.Name.LocalName) || element.Name.LocalName == "CrossReferenceFormat").Select(element => new XElement(element))
            : [new XElement(document.DesignMap)]);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = string.Join("\n", parts.Select(part =>
        {
            foreach (var blank in part.DescendantNodes().OfType<XText>().Where(node => string.IsNullOrWhiteSpace(node.Value) && node.Parent?.Name.LocalName != "Content").ToList())
            {
                blank.Remove();
            }
            return part.ToString(SaveOptions.DisableFormatting);
        }));
        return Regex.Replace(text, @"(?<=[""\s>])u[0-9a-f]{2,}(?=[""\s<B])", match =>
        {
            if (!ids.TryGetValue(match.Value, out var id))
            {
                ids[match.Value] = id = "#" + ids.Count;
            }
            return id;
        });
    }

    private static void AssertSameLinks(PdfDocument theirs, PdfDocument ours)
    {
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
        Assert.Equal(FlattenOutline(Outline(theirs)), FlattenOutline(Outline(ours)));
    }

    private static IEnumerable<string> FlattenOutline(IEnumerable<Bookmark> items, int depth = 0) =>
        items.SelectMany(item => FlattenOutline(item.Children, depth + 1).Prepend($"{depth} {item.Title} {item.Destination} {item.Count}"));
}
