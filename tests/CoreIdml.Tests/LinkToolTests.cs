using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Tests;

/// <summary>
/// Hyperlinks, bookmarks and conditions through the MCP tools and the command line: the PDF switches of
/// <c>idml_to_pdf</c> / <c>to-pdf</c>, and what <c>idml_summarize</c> lists.
/// </summary>
public sealed class LinkToolTests
{
    /// <summary>
    /// A two-page document as InDesign stores links (doc-samples 11-long-links-bookmarks): a URL link on text, a page
    /// link on a box, a hidden cross-reference to a heading anchor on page 2, bookmarks "The Ball" with "Page two" nested
    /// under it.
    /// </summary>
    internal static string LinkedIdml()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792), PageCount = 2 });
        var text = document.Pages[0].AddText(new Rect(36, 90, 500, 100), "Visit the ");
        text.Story.Element.Descendants("CharacterStyleRange").First().Add(
            new XElement("HyperlinkTextSource", new XAttribute("Self", "src1"), new XAttribute("Name", "Agent link source"), new XElement("Content", "estate agent")),
            new XElement("Content", ". See "),
            new XElement("CrossReferenceSource", new XAttribute("Self", "src3"), new XAttribute("Name", "Xref source"), new XElement("Content", "The Ball")));
        var box = document.Pages[0].AddRectangle(new Rect(36, 220, 160, 50), name: "box");
        var heading = document.Pages[1].AddText(new Rect(36, 90, 500, 100), string.Empty);
        heading.Story.Element.Descendants("CharacterStyleRange").First().Add(
            new XElement("HyperlinkTextDestination", new XAttribute("Self", "HyperlinkTextDestination/Ballroom"), new XAttribute("Name", "Ballroom"), new XAttribute("DestinationUniqueKey", "5")),
            new XElement("Content", "The Ball"));

        static XElement Hyperlink(string self, string name, string source, string destination, bool hidden = false) =>
            new("Hyperlink", new XAttribute("Self", self), new XAttribute("Name", name), new XAttribute("Source", source),
                new XAttribute("Visible", "false"), new XAttribute("Highlight", "None"), new XAttribute("Width", "Thin"),
                new XAttribute("BorderStyle", "Solid"), new XAttribute("Hidden", hidden ? "true" : "false"),
                new XElement("Properties", new XElement("Destination", new XAttribute("type", "object"), destination)));
        document.DesignMap.Add(
            new XElement("HyperlinkPageDestination", new XAttribute("Self", "HyperlinkPageDestination/Page two"), new XAttribute("Name", "Page two"),
                new XAttribute("DestinationPage", document.Pages[1].Id), new XAttribute("ViewSetting", "FitWindow"), new XAttribute("DestinationUniqueKey", "4")),
            new XElement("HyperlinkURLDestination", new XAttribute("Self", "HyperlinkURLDestination/Agent URL"), new XAttribute("Name", "Agent URL"),
                new XAttribute("DestinationURL", "https://example.com/agent"), new XAttribute("DestinationUniqueKey", "1")),
            new XElement("HyperlinkPageItemSource", new XAttribute("Self", "src4"), new XAttribute("Name", "Box source"), new XAttribute("SourcePageItem", box.Id)),
            Hyperlink("u128", "Agent link", "src1", "HyperlinkURLDestination/Agent URL"),
            Hyperlink("u12f", "Box link", "src4", "HyperlinkPageDestination/Page two"),
            Hyperlink("u1de", "Xref", "src3", "HyperlinkTextDestination/Ballroom", hidden: true),
            new XElement("Bookmark", new XAttribute("Self", "b1"), new XAttribute("Name", "The Ball"), new XAttribute("Destination", "HyperlinkTextDestination/Ballroom"),
                new XElement("Bookmark", new XAttribute("Self", "b2"), new XAttribute("Name", "Page two"), new XAttribute("Destination", "HyperlinkPageDestination/Page two"))));
        var path = TestFiles.TempPath(".idml");
        document.Save(path);
        return path;
    }

    private static string PdfText(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    [Fact]
    public void To_pdf_writes_links_and_bookmarks_unless_told_not_to()
    {
        var path = LinkedIdml();
        var client = new McpTestClient();
        var on = TestFiles.TempPath(".pdf");
        var off = TestFiles.TempPath(".pdf");
        var viaOptions = TestFiles.TempPath(".pdf");

        client.CallJson("idml_to_pdf", new JsonObject { ["path"] = path, ["outPath"] = on, ["fonts"] = new JsonArray(TestFiles.Fonts) });
        client.CallJson("idml_to_pdf", new JsonObject
        {
            ["path"] = path, ["outPath"] = off, ["fonts"] = new JsonArray(TestFiles.Fonts), ["includeHyperlinks"] = false, ["includeBookmarks"] = false,
        });
        client.CallJson("idml_to_pdf", new JsonObject
        {
            ["path"] = path, ["outPath"] = viaOptions, ["fonts"] = new JsonArray(TestFiles.Fonts), ["options"] = new JsonObject { ["includeHyperlinks"] = false },
        });

        Assert.Contains("/Annots", PdfText(on), StringComparison.Ordinal);
        Assert.Contains("/Outlines", PdfText(on), StringComparison.Ordinal);
        Assert.DoesNotContain("/Annots", PdfText(off), StringComparison.Ordinal);
        Assert.DoesNotContain("/Outlines", PdfText(off), StringComparison.Ordinal);
        Assert.DoesNotContain("/Annots", PdfText(viaOptions), StringComparison.Ordinal);
        Assert.Contains("/Outlines", PdfText(viaOptions), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_to_pdf_leaves_out_links_and_bookmarks_with_no_links_and_no_bookmarks()
    {
        var path = LinkedIdml();
        var pdf = TestFiles.TempPath(".pdf");

        var (exitCode, output, error, _) = CliRunner.Run("to-pdf", path, "-o", pdf, "--fonts", TestFiles.Fonts, "--no-links", "--no-bookmarks");

        Assert.True(exitCode == 0, error);
        Assert.Equal(pdf, JsonElement.Parse(output).GetProperty("outPath").GetString());
        Assert.DoesNotContain("/Annots", PdfText(pdf), StringComparison.Ordinal);
        Assert.DoesNotContain("/Outlines", PdfText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Summarize_lists_hyperlinks_and_bookmarks()
    {
        var path = LinkedIdml();
        var client = new McpTestClient();

        var summary = client.CallJson("idml_summarize", new JsonObject { ["path"] = path, ["sections"] = new JsonArray("hyperlinks") });

        var links = summary.GetProperty("hyperlinks").EnumerateArray().ToList();
        Assert.Equal(["Agent link", "Box link", "Xref"], links.Select(link => link.GetProperty("name").GetString()));
        Assert.Equal(["text", "pageItem", "crossReference"], links.Select(link => link.GetProperty("source").GetString()));
        Assert.Equal("estate agent", links[0].GetProperty("text").GetString());
        Assert.Equal("https://example.com/agent", links[0].GetProperty("url").GetString());
        Assert.Equal("2", links[1].GetProperty("page").GetString());
        Assert.Equal("Ballroom", links[2].GetProperty("anchor").GetString());
        Assert.True(links[2].GetProperty("hidden").GetBoolean());
        Assert.False(links[0].TryGetProperty("hidden", out _));
        var bookmark = Assert.Single(summary.GetProperty("bookmarks").EnumerateArray());
        Assert.Equal("The Ball", bookmark.GetProperty("title").GetString());
        Assert.Equal("Page two", Assert.Single(bookmark.GetProperty("children").EnumerateArray()).GetProperty("title").GetString());
        Assert.False(summary.TryGetProperty("pages", out _));
        Assert.False(summary.TryGetProperty("conditions", out _));
    }

    [Fact]
    public void Summarize_lists_conditions_with_the_visibility_InDesign_shows()
    {
        // As in doc-samples 11-long-conditional-text: Print shown, Online hidden, a "Web Set" that would show Online
        // defined but not active. InDesign follows Condition@Visible (the reference hides the Online text).
        using var document = IdmlDocument.Create();
        static XElement Condition(string name, bool visible) =>
            new("Condition", new XAttribute("Self", "Condition/" + name), new XAttribute("Name", name), new XAttribute("Visible", visible ? "true" : "false"));
        static XElement Set(string name, params (string Condition, bool Visible)[] pairs) =>
            new("ConditionSet", new XAttribute("Self", "ConditionSet/" + name), new XAttribute("Name", name),
                new XElement("Properties", new XElement("SetConditions", pairs.Select(pair =>
                    new XElement("VisibilityPair", new XAttribute("Condition", "Condition/" + pair.Condition), new XAttribute("Visibility", pair.Visible ? "true" : "false"))))));
        document.DesignMap.Add(Condition("Online", visible: false), Condition("Print", visible: true),
            Set("Print Set", ("Online", false), ("Print", true)), Set("Web Set", ("Online", true), ("Print", false)));
        var preference = document.DesignMap.Element("ConditionalTextPreference");
        if (preference is null)
        {
            document.DesignMap.Add(preference = new XElement("ConditionalTextPreference"));
        }
        preference.SetAttributeValue("ActiveConditionSet", "ConditionSet/Print Set");

        var summary = JsonElement.Parse(CoreIdml.Json.IdmlJson.SummarizeToJson(document, """{"sections":["conditions"]}"""));

        Assert.Equal([("Online", false), ("Print", true)],
            summary.GetProperty("conditions").EnumerateArray().Select(c => (c.GetProperty("name").GetString(), c.GetProperty("visible").GetBoolean())));
        var sets = summary.GetProperty("conditionSets").EnumerateArray().ToList();
        Assert.Equal(["Print Set", "Web Set"], sets.Select(set => set.GetProperty("name").GetString()));
        Assert.True(sets[0].GetProperty("active").GetBoolean());
        Assert.False(sets[1].TryGetProperty("active", out _));
        Assert.Equal(["Online"], sets[1].GetProperty("visible").EnumerateArray().Select(name => name.GetString()));
        Assert.False(summary.TryGetProperty("hyperlinks", out _));
    }

    [Fact]
    public void A_document_without_them_lists_no_conditions_hyperlinks_or_bookmarks()
    {
        using var document = IdmlDocument.Open(TestFiles.Article);

        var summary = JsonElement.Parse(CoreIdml.Json.IdmlJson.SummarizeToJson(document));

        foreach (var key in new[] { "conditions", "conditionSets", "hyperlinks", "bookmarks" })
        {
            Assert.False(summary.TryGetProperty(key, out _), key);
        }
    }

    [Fact]
    public void Define_style_writes_no_break()
    {
        var path = CliAndMcpTests.CopyOf(TestFiles.Article);
        var client = new McpTestClient();

        client.CallText("idml_define_style", new JsonObject { ["path"] = path, ["kind"] = "character", ["name"] = "Name", ["noBreak"] = true, ["inPlace"] = true });

        using var document = IdmlDocument.Open(path);
        var style = document.Styles.CharacterStyles.Single(style => style.DisplayName == "Name");
        Assert.Equal("true", style.Element.Attribute("NoBreak")?.Value);
    }
}
