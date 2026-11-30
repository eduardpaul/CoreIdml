using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIdml.Dom;
using CoreIdml.TestSupport;

namespace CoreIdml.Tests;

/// <summary>Hyperlinks, cross-references, anchors and bookmarks through idml_hyperlinks, idml_batch and the command line.</summary>
public class HyperlinkToolTests
{
    /// <summary>
    /// Two Letter pages: an intro frame on page 1, and a body story threaded from a short frame on page 1 to page 2,
    /// whose "Results" heading only fits on page 2.
    /// </summary>
    private const string Spec = """
        { "page": { "size": "Letter" },
          "paragraphStyles": [ { "name": "Body", "font": "Liberation Serif", "size": 10, "leading": 12 } ],
          "pages": [
            { "items": [
                { "type": "text", "name": "Intro", "x": 36, "y": 36, "width": 400, "height": 60, "style": "Body",
                  "text": "Visit our website for details. See the results.\nWrite to us." },
                { "type": "rectangle", "name": "Logo", "x": 36, "y": 120, "width": 100, "height": 50, "fill": "Black" },
                { "type": "text", "name": "Body", "x": 36, "y": 200, "width": 400, "height": 26, "style": "Body",
                  "text": "Method\nWe counted the birds.\nResults\nThere were many." } ] },
            { "items": [
                { "type": "text", "name": "Body 2", "x": 36, "y": 36, "width": 400, "height": 300, "continueFrom": "Body" } ] } ] }
        """;

    private static (string Path, string Intro, string Body) Created(McpTestClient client)
    {
        var path = TestFiles.TempPath(".idml");
        var created = client.CallJson("idml_create", new JsonObject { ["spec"] = JsonNode.Parse(Spec), ["outPath"] = path });
        var items = created.GetProperty("pages")[0].GetProperty("items").EnumerateArray().ToList();
        return (path, items[0].GetProperty("story").GetString()!, items[2].GetProperty("story").GetString()!);
    }

    private static JsonObject Op(JsonObject arguments) => new() { ["tool"] = "idml_hyperlinks", ["arguments"] = arguments };

    [Fact]
    public void A_batch_adds_links_cross_references_and_bookmarks_that_summarize_validate_and_export()
    {
        var client = new McpTestClient();
        var (path, intro, body) = Created(client);

        var result = client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                Op(new JsonObject { ["action"] = "add", ["storyId"] = intro, ["find"] = "our website", ["url"] = "https://example.com", ["visible"] = true, ["borderColor"] = "Blue" }),
                Op(new JsonObject { ["action"] = "add", ["find"] = "Write to us", ["url"] = "info@example.com", ["name"] = "Mail" }),
                Op(new JsonObject { ["action"] = "add", ["find"] = "details", ["page"] = 1, ["name"] = "unused" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "anchor", ["storyId"] = body, ["paragraphIndex"] = 2, ["paragraph"] = true, ["name"] = "Results" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "crossReference", ["storyId"] = intro, ["find"] = "the results", ["anchor"] = "Results", ["name"] = "See results" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "bookmark", ["name"] = "Results", ["anchor"] = "Results" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "bookmark", ["name"] = "Second page", ["page"] = 1, ["parent"] = "Results" })),
        });

        Assert.Equal(7, result.GetProperty("operations").GetInt32());
        var xref = result.GetProperty("results")[4].GetProperty("result");
        // The heading is in the second frame: the composer puts it on page 2 (the first frame's page would say 1).
        Assert.Equal(("crossReference", "“Results” on page 2", "Full Paragraph & Page Number"),
            (xref.GetProperty("kind").GetString(), xref.GetProperty("text").GetString(), xref.GetProperty("format").GetString()));
        var summary = client.CallJson("idml_summarize", new JsonObject { ["path"] = path, ["sections"] = new JsonArray("hyperlinks") });
        var links = summary.GetProperty("hyperlinks").EnumerateArray().ToList();
        Assert.Equal(["our website", "Mail", "unused", "See results"], links.Select(link => link.GetProperty("name").GetString()));
        Assert.Equal("mailto:info@example.com", links[1].GetProperty("url").GetString());
        Assert.Equal("2", links[2].GetProperty("page").GetString());
        Assert.Equal(("Results", "Full Paragraph & Page Number"), (links[3].GetProperty("anchor").GetString(), links[3].GetProperty("format").GetString()));
        var bookmark = Assert.Single(summary.GetProperty("bookmarks").EnumerateArray());
        Assert.Equal(("Results", "Results", "2"), (bookmark.GetProperty("title").GetString(), bookmark.GetProperty("anchor").GetString(), bookmark.GetProperty("children")[0].GetProperty("page").GetString()));
        Assert.Equal(("Results", body, true), (summary.GetProperty("anchors")[0].GetProperty("name").GetString(), summary.GetProperty("anchors")[0].GetProperty("storyId").GetString(), summary.GetProperty("anchors")[0].GetProperty("paragraph").GetBoolean()));
        Assert.True(client.CallJson("idml_validate", new JsonObject { ["path"] = path }).GetProperty("isValid").GetBoolean());

        var pdf = TestFiles.TempPath(".pdf");
        client.CallJson("idml_to_pdf", new JsonObject { ["path"] = path, ["outPath"] = pdf });
        var bytes = Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
        Assert.Contains("(https://example.com)", bytes, StringComparison.Ordinal);
        Assert.Contains("(mailto:info@example.com)", bytes, StringComparison.Ordinal);
        Assert.Contains("/Outlines", bytes, StringComparison.Ordinal);
    }

    [Fact]
    public void Edit_retargets_and_restyles_remove_unwraps_and_update_regenerates()
    {
        var client = new McpTestClient();
        var (path, intro, body) = Created(client);
        client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                Op(new JsonObject { ["action"] = "add", ["storyId"] = intro, ["runIndex"] = 0, ["find"] = "website", ["url"] = "https://example.com/a", ["name"] = "Site" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "anchor", ["storyId"] = body, ["find"] = "Method", ["name"] = "Method" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "crossReference", ["storyId"] = intro, ["find"] = "results", ["insert"] = "after", ["anchor"] = "Method", ["format"] = "Page Number", ["name"] = "Where" })),
        });
        Assert.Contains("results" + "page 1", ReadText(path, intro), StringComparison.Ordinal);

        var edited = client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "edit", ["id"] = "Site", ["url"] = "https://example.com/b", ["visible"] = true, ["width"] = "thick", ["highlight"] = "outline", ["name"] = "Website", ["inPlace"] = true });
        Assert.Equal(("Website", "https://example.com/b"), (edited.GetProperty("name").GetString(), edited.GetProperty("url").GetString()));
        client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "edit", ["id"] = "Where", ["format"] = "Text Anchor Name", ["inPlace"] = true });
        Assert.Contains("results“Method”.", ReadText(path, intro), StringComparison.Ordinal);
        using (var document = IdmlDocument.Open(path))
        {
            var link = document.Hyperlinks.Find("Website")!;
            Assert.Equal((true, HyperlinkWidth.Thick, HyperlinkHighlight.Outline), (link.Visible, link.Width, link.Highlight));
            // The old URL destination went: nothing else used it.
            Assert.Equal(["https://example.com/b"], document.DesignMap.Elements("HyperlinkURLDestination").Select(e => e.Attribute("DestinationURL")!.Value));
        }

        // A dry run reports and saves nothing; edits need an output.
        var before = File.ReadAllBytes(path);
        var dry = client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "remove", ["id"] = "Website", ["dryRun"] = true });
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Contains("outPath", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "remove", ["id"] = "Website" }), StringComparison.Ordinal);

        var output = TestFiles.TempPath(".idml");
        var removed = client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "remove", ["id"] = "Website", ["outPath"] = output });
        Assert.Equal(("Website", "hyperlink"), (removed.GetProperty("removed").GetString(), removed.GetProperty("kind").GetString()));
        using (var document = IdmlDocument.Open(output))
        {
            Assert.Null(document.Hyperlinks.Find("Website"));
            Assert.StartsWith("Visit our website for details.", document.RequireStory(intro).Text, StringComparison.Ordinal);
            Assert.Empty(document.RequireStory(intro).Element.Descendants("HyperlinkTextSource"));
        }

        // The "Results" heading is on page 2; once the first frame is tall enough to hold it, update says page 1.
        client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                Op(new JsonObject { ["action"] = "add", ["kind"] = "anchor", ["storyId"] = body, ["paragraphIndex"] = 2, ["paragraph"] = true, ["name"] = "Results" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "crossReference", ["storyId"] = intro, ["find"] = "Write to us", ["insert"] = "after", ["anchor"] = "Results", ["format"] = "Page Number", ["name"] = "Results page" })),
        });
        Assert.EndsWith("Write to uspage 2.", ReadText(path, intro), StringComparison.Ordinal);
        client.CallJson("idml_edit_item", new JsonObject { ["path"] = path, ["name"] = "Body", ["height"] = 100, ["inPlace"] = true });
        Assert.EndsWith("Write to uspage 2.", ReadText(path, intro), StringComparison.Ordinal);
        var update = client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "update", ["inPlace"] = true });
        Assert.Equal(1, update.GetProperty("updated").GetInt32());
        Assert.EndsWith("Write to uspage 1.", ReadText(path, intro), StringComparison.Ordinal);
    }

    [Fact]
    public void Mistakes_are_reported_as_input_errors_naming_what_exists()
    {
        var client = new McpTestClient();
        var (path, intro, body) = Created(client);

        Assert.Contains("No text anchor 'Nowhere'", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["kind"] = "crossReference", ["storyId"] = intro, ["find"] = "results", ["anchor"] = "Nowhere", ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("Pass the destination", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["find"] = "website", ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("one destination", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["find"] = "website", ["url"] = "https://a", ["page"] = 0, ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("not in one paragraph", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["storyId"] = body, ["runIndex"] = 0, ["lastRunIndex"] = 1, ["url"] = "https://a", ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("is not in", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["storyId"] = intro, ["find"] = "nowhere", ["url"] = "https://a", ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("No hyperlink, bookmark or anchor 'Ghost'", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "remove", ["id"] = "Ghost", ["dryRun"] = true }), StringComparison.Ordinal);
        Assert.Contains("Unknown border colour", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["find"] = "website", ["url"] = "https://a", ["borderColor"] = "Mauve", ["dryRun"] = true }), StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_adds_edits_and_removes_links_and_bookmarks()
    {
        var (path, intro, _) = Created(new McpTestClient());

        var add = CliRunner.Run("hyperlinks", path, "add", "--story", intro, "--find", "our website", "--url", "https://example.com", "--visible", "--border-color", "Red", "--in-place");
        var bookmark = CliRunner.Run("hyperlinks", path, "add", "--kind", "bookmark", "--name", "Start", "--page", "0", "--in-place");
        var edit = CliRunner.Run("hyperlinks", path, "edit", "--id", "our website", "--invisible", "--in-place");
        var rename = CliRunner.Run("hyperlinks", path, "edit", "--id", "Start", "--name", "Cover", "--in-place");
        var summary = CliRunner.Run("summary", path, "--sections", "hyperlinks");

        Assert.Equal((0, 0, 0, 0, 0), (add.ExitCode, bookmark.ExitCode, edit.ExitCode, rename.ExitCode, summary.ExitCode));
        Assert.Contains("hyperlinks", Cli.Cli.Usage(), StringComparison.Ordinal);
        var parsed = JsonElement.Parse(summary.Out);
        Assert.Equal("Cover", parsed.GetProperty("bookmarks")[0].GetProperty("title").GetString());
        using (var document = IdmlDocument.Open(path))
        {
            Assert.False(document.Hyperlinks.Find("our website")!.Visible);
        }
        var remove = CliRunner.Run("hyperlinks", path, "remove", "--id", "Cover", "--in-place");
        var missing = CliRunner.Run("hyperlinks", path, "remove", "--id", "Cover", "--in-place");
        Assert.Equal((0, 3), (remove.ExitCode, missing.ExitCode));
    }

    [Fact]
    public void Conditions_and_hyperlinks_work_together_through_the_tools()
    {
        // From memory (no sample has both): a condition goes on a whole hyperlink, which then hides with its text; part of
        // one, a link across hidden text and a cross-reference to hidden text are refused; a batch with a refused step
        // saves nothing.
        var client = new McpTestClient();
        var (path, intro, body) = Created(client);
        var batch = client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                Op(new JsonObject { ["action"] = "add", ["storyId"] = intro, ["find"] = "our website", ["url"] = "https://example.com", ["name"] = "Site" }),
                Op(new JsonObject { ["action"] = "add", ["kind"] = "anchor", ["storyId"] = body, ["paragraphIndex"] = 2, ["paragraph"] = true, ["name"] = "Results" }),
                new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = new JsonObject { ["action"] = "define", ["name"] = "Draft" } },
                new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = new JsonObject { ["action"] = "apply", ["storyId"] = intro, ["find"] = "our website", ["conditions"] = new JsonArray("Draft") } },
                new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = new JsonObject { ["action"] = "hide", ["conditions"] = new JsonArray("Draft") } },
                Op(new JsonObject { ["action"] = "add", ["kind"] = "crossReference", ["storyId"] = intro, ["find"] = "Write to us", ["insert"] = "after", ["anchor"] = "Results", ["format"] = "Page Number", ["name"] = "Where" })),
        });
        Assert.Equal(6, batch.GetProperty("operations").GetInt32());
        Assert.StartsWith("Visit  for details.", ReadText(path, intro), StringComparison.Ordinal);
        Assert.True(client.CallJson("idml_validate", new JsonObject { ["path"] = path }).GetProperty("isValid").GetBoolean());
        var summary = client.CallJson("idml_summarize", new JsonObject { ["path"] = path, ["sections"] = new JsonArray("hyperlinks") });
        Assert.Equal(["Site", "Where"], summary.GetProperty("hyperlinks").EnumerateArray().Select(link => link.GetProperty("name").GetString()));
        var pdf = TestFiles.TempPath(".pdf");
        client.CallJson("idml_to_pdf", new JsonObject { ["path"] = path, ["outPath"] = pdf });
        Assert.DoesNotContain("(https://example.com)", Encoding.Latin1.GetString(File.ReadAllBytes(pdf)), StringComparison.Ordinal);

        var before = File.ReadAllBytes(path);
        Assert.Contains("runs across hidden text", client.CallError("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "add", ["storyId"] = intro, ["find"] = "Visit  for", ["url"] = "https://a", ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("not on part of its text", client.CallError("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = new JsonObject { ["action"] = "show", ["conditions"] = new JsonArray("Draft") } },
                new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = new JsonObject { ["action"] = "apply", ["storyId"] = intro, ["find"] = "website", ["conditions"] = new JsonArray("Draft") } }),
        }), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(path));

        client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "show", ["conditions"] = new JsonArray("Draft"), ["inPlace"] = true });
        Assert.StartsWith("Visit our website for details.", ReadText(path, intro), StringComparison.Ordinal);
        client.CallJson("idml_hyperlinks", new JsonObject { ["path"] = path, ["action"] = "remove", ["id"] = "Site", ["inPlace"] = true });
        Assert.True(client.CallJson("idml_validate", new JsonObject { ["path"] = path }).GetProperty("isValid").GetBoolean());
    }

    private static string ReadText(string path, string storyId)
    {
        using var document = IdmlDocument.Open(path);
        return document.RequireStory(storyId).Text;
    }
}

