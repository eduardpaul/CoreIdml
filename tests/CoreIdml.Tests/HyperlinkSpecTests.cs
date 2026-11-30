using CoreIdml.Dom;
using CoreIdml.Json;

namespace CoreIdml.Tests;

/// <summary>Hyperlinks, anchors and bookmarks in a document spec (idml_create, idml_apply), made through <see cref="HyperlinkCatalog"/>.</summary>
public class HyperlinkSpecTests
{
    private const string Spec = """
        { "page": { "size": "Letter" },
          "pages": [
            { "items": [
                { "type": "text", "name": "Links", "x": 36, "y": 36, "width": 400, "height": 100,
                  "paragraphs": [ { "runs": [
                    { "text": "Visit " },
                    { "text": "our website", "hyperlink": { "url": "https://example.com", "visible": true, "borderColor": "Blue" } },
                    { "text": ", see " },
                    { "text": "the results", "hyperlink": { "anchor": "Results", "name": "To results" } },
                    { "text": " or " },
                    { "text": "page two", "hyperlink": { "page": 1 } } ] } ] },
                { "type": "rectangle", "name": "Logo", "x": 36, "y": 200, "width": 100, "height": 50, "fill": "Black", "hyperlink": { "url": "mailto:info@example.com" } } ] },
            { "items": [
                { "type": "text", "name": "Body", "x": 36, "y": 36, "width": 400, "height": 100,
                  "paragraphs": [ { "runs": [ { "text": "Results", "anchor": "Results" } ] }, { "text": "There were many." } ] } ] } ],
          "bookmarks": [
            { "name": "Start", "page": 0, "children": [ { "name": "Results", "anchor": "Results" } ] },
            { "name": "Second page", "page": 1 } ] }
        """;

    [Fact]
    public void A_spec_makes_hyperlinks_anchors_and_bookmarks()
    {
        using var document = IdmlJson.CreateDocument(Spec);
        var links = document.Hyperlinks;

        Assert.Equal(["our website", "To results", "page two", "Hyperlink"], links.All.Select(link => link.Name));
        var site = links.All[0];
        Assert.Equal(("text", "https://example.com", true, "Blue"), (site.Kind, site.Url, site.Visible, site.BorderColor));
        Assert.Equal("Results", links.All[1].Anchor?.Name);
        Assert.Equal(document.Pages[1].Id, links.All[2].Page?.Id);
        Assert.Equal(("pageItem", "mailto:info@example.com"), (links.All[3].Kind, links.All[3].Url));
        Assert.Equal("Visit our website, see the results or page two", document.Pages[0].PageItems.OfType<TextFrame>().Single().Story.Text);
        // The anchor goes before the run's text, in its CharacterStyleRange.
        var anchor = Assert.Single(links.Anchors);
        Assert.Equal("Content", ((System.Xml.Linq.XElement)anchor.Element.NextNode!).Name.LocalName);
        Assert.Equal("Results\nThere were many.", anchor.Story.Text);
        Assert.Equal(["Start", "Second page"], links.Bookmarks.Select(bookmark => bookmark.Name));
        Assert.Equal(("Results", "Results"), (links.Bookmarks[0].Children.Single().Name, links.Bookmarks[0].Children.Single().Anchor?.Name));
        Assert.Empty(IdmlValidator.Validate(document).Issues);
        Assert.Empty(IdmlJson.CheckSpec(Spec));
    }

    [Fact]
    public void Apply_adds_links_to_an_existing_document_and_its_anchors()
    {
        using var document = IdmlJson.CreateDocument(Spec);

        IdmlJson.Apply(document, """
            { "pages": [ { "items": [ { "type": "text", "x": 36, "y": 36, "width": 300, "height": 40,
                "paragraphs": [ { "runs": [ { "text": "Back to the results", "hyperlink": { "anchor": "Results" } } ] } ] } ] } ],
              "bookmarks": [ { "name": "Third page", "page": 2 } ] }
            """);

        Assert.Equal("Results", document.Hyperlinks.Find("Back to the results")?.Anchor?.Name);
        Assert.Equal(["Start", "Second page", "Third page"], document.Hyperlinks.Bookmarks.Select(bookmark => bookmark.Name));
    }

    [Fact]
    public void Link_errors_are_found_before_anything_is_built()
    {
        var error = Assert.Throws<IdmlException>(() => IdmlJson.CreateDocument("""
            { "masters": [ { "name": "A-Master", "items": [ { "type": "rectangle", "x": 0, "y": 0, "width": 10, "height": 10, "hyperlink": { "url": "https://a" } } ] } ],
              "pages": [ { "items": [ { "type": "text", "x": 0, "y": 0, "width": 100, "height": 100, "paragraphs": [ { "runs": [
                { "text": "a\nb", "hyperlink": { "url": "https://a" } },
                { "text": "c", "hyperlink": { "url": "https://a", "page": 0 } },
                { "text": "d", "hyperlink": { "anchor": "Nowhere" } },
                { "text": "e", "hyperlink": { "page": 3 } },
                { "text": "f", "hyperlink": { "url": "https://a", "borderColor": "Mauve" } },
                { "text": "g", "anchor": "Twice" }, { "text": "h", "anchor": "Twice" } ] } ] } ] } ],
              "bookmarks": [ { "name": "", "url": "https://a" } ] }
            """));

        Assert.Contains("masters[0]: hyperlink and anchor go on page items and runs", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[0]: A run with hyperlink or anchor needs text, without line breaks", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[1].hyperlink: Give one destination", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[2].hyperlink: No anchor 'Nowhere'", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[3].hyperlink: page 3 does not exist: the document will have 1 page(s)", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[4].hyperlink: Unknown borderColor 'Mauve'", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[6]: anchor 'Twice' is named twice", error.Message, StringComparison.Ordinal);
        Assert.Contains("bookmarks[0]: A bookmark needs a name.", error.Message, StringComparison.Ordinal);
        Assert.Contains("bookmarks[0]: Give one destination: page or anchor.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_checker_names_fields_a_link_or_bookmark_does_not_have()
    {
        var warnings = IdmlJson.CheckSpec("""
            { "pages": [ { "items": [ { "type": "rectangle", "link": { "url": "https://a" },
                "hyperlink": { "url": "https://a", "colour": "Blue" } } ] } ],
              "bookmarks": [ { "name": "A", "page": 0, "children": [ { "title": "B" } ] } ] }
            """);

        Assert.Contains(warnings, warning => warning.Contains("pages[0].items[0]: unknown field 'link'", StringComparison.Ordinal) && warning.Contains("hyperlink", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.StartsWith("pages[0].items[0].hyperlink: unknown field 'colour'", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.StartsWith("bookmarks[0].children[0]: unknown field 'title'", StringComparison.Ordinal));
    }
}
