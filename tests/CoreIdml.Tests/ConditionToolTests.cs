using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIdml.TestSupport;

namespace CoreIdml.Tests;

/// <summary>Conditional text through idml_conditions, idml_batch and the command line; the summary, story and validation see the result.</summary>
public class ConditionToolTests
{
    private const string Spec = """
        { "page": { "size": "Letter" },
          "pages": [ { "items": [ { "type": "text", "name": "Body", "x": 36, "y": 36, "width": 400, "height": 200,
            "paragraphs": [ { "text": "Visit us in the shop or online today." }, { "text": "Note for the editor." }, { "text": "Closing line." } ] } ] } ] }
        """;

    private static (string Path, string Story) Created(McpTestClient client)
    {
        var path = TestFiles.TempPath(".idml");
        var created = client.CallJson("idml_create", new JsonObject { ["spec"] = JsonNode.Parse(Spec), ["outPath"] = path });
        return (path, created.GetProperty("pages")[0].GetProperty("items")[0].GetProperty("story").GetString()!);
    }

    private static JsonObject Op(string action, JsonObject? arguments = null)
    {
        var op = arguments ?? [];
        op["action"] = action;
        return new JsonObject { ["tool"] = "idml_conditions", ["arguments"] = op };
    }

    [Fact]
    public void A_batch_defines_applies_and_hides_conditions_and_the_reads_follow()
    {
        var client = new McpTestClient();
        var (path, story) = Created(client);

        var dryRun = client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["dryRun"] = true,
            ["operations"] = new JsonArray(
                Op("define", new JsonObject { ["name"] = "Online", ["indicator"] = "highlight", ["indicatorColor"] = "Red" }),
                Op("apply", new JsonObject { ["conditions"] = new JsonArray("Online"), ["find"] = "or online " }),
                Op("hide", new JsonObject { ["conditions"] = new JsonArray("Online") })),
        });
        Assert.Contains(dryRun.GetProperty("diff").GetProperty("changes").EnumerateArray(), change => change.GetProperty("kind").GetString() == "runs-restructured"
            && change.GetProperty("after").GetString()!.StartsWith("Visit us in the shop today.", StringComparison.Ordinal));
        using (var unchanged = IdmlDocument.Open(path))
        {
            Assert.Empty(unchanged.Conditions.All);
        }

        client.CallJson("idml_batch", new JsonObject
        {
            ["path"] = path,
            ["inPlace"] = true,
            ["operations"] = new JsonArray(
                Op("define", new JsonObject { ["name"] = "Online", ["indicator"] = "highlight", ["indicatorColor"] = "Red" }),
                Op("define", new JsonObject { ["name"] = "Editor", ["visible"] = false }),
                Op("apply", new JsonObject { ["conditions"] = new JsonArray("Online"), ["find"] = "or online " }),
                Op("apply", new JsonObject { ["conditions"] = new JsonArray("Editor"), ["storyId"] = story, ["paragraphIndex"] = 1 }),
                Op("hide", new JsonObject { ["conditions"] = new JsonArray("Online") }),
                Op("defineSet", new JsonObject { ["name"] = "Web", ["visibleConditions"] = new JsonArray("Online") })),
        });

        var storyJson = client.CallJson("idml_get_story", new JsonObject { ["path"] = path, ["storyId"] = story, ["includeParagraphs"] = true });
        Assert.Equal("Visit us in the shop today.\nClosing line.", storyJson.GetProperty("text").GetString());
        var hidden = storyJson.GetProperty("runs").EnumerateArray().Where(run => run.TryGetProperty("hidden", out var flag) && flag.GetBoolean()).ToList();
        Assert.Equal(["or online ", "Note for the editor."], hidden.Select(run => run.GetProperty("text").GetString()));
        Assert.Equal(["Editor"], hidden[1].GetProperty("conditions").EnumerateArray().Select(name => name.GetString()));
        var summary = client.CallJson("idml_summarize", new JsonObject { ["path"] = path, ["sections"] = new JsonArray("conditions") });
        Assert.Equal([("Editor", false), ("Online", false)], summary.GetProperty("conditions").EnumerateArray().Select(condition => (condition.GetProperty("name").GetString(), condition.GetProperty("visible").GetBoolean())));
        Assert.Equal(["Online"], summary.GetProperty("conditionSets")[0].GetProperty("visible").EnumerateArray().Select(name => name.GetString()));
        Assert.True(client.CallJson("idml_validate", new JsonObject { ["path"] = path }).GetProperty("isValid").GetBoolean());

        // A dry run of show says what the story would show.
        var preview = client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "show", ["conditions"] = new JsonArray("Online"), ["dryRun"] = true });
        var shownText = Assert.Single(preview.GetProperty("diff").GetProperty("changes").EnumerateArray());
        Assert.Equal(("shown-text-changed", "Visit us in the shop or online today.\nClosing line."),(shownText.GetProperty("kind").GetString(), shownText.GetProperty("after").GetString()));

        // Applying the set shows Online; showing all brings back the editor's note.
        var applied = client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "applySet", ["name"] = "Web", ["inPlace"] = true });
        Assert.True(applied.GetProperty("conditionSets")[0].GetProperty("active").GetBoolean());
        var shown = client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "show", ["inPlace"] = true });
        Assert.All(shown.GetProperty("conditions").EnumerateArray(), condition => Assert.True(condition.GetProperty("visible").GetBoolean()));
        Assert.Equal("Visit us in the shop or online today.\nNote for the editor.\nClosing line.",
            client.CallJson("idml_get_story", new JsonObject { ["path"] = path, ["storyId"] = story }).GetProperty("text").GetString());
    }

    [Fact]
    public void Errors_name_what_is_missing_and_deleting_text_needs_a_choice()
    {
        var client = new McpTestClient();
        var (path, story) = Created(client);
        client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "define", ["name"] = "Print", ["inPlace"] = true });
        var applied = client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "apply", ["conditions"] = new JsonArray("Print"), ["storyId"] = story, ["runIndex"] = 2, ["inPlace"] = true });
        Assert.Equal((1, story), (applied.GetProperty("changed").GetInt32(), applied.GetProperty("stories")[0].GetString()));
        Assert.Equal(1, applied.GetProperty("conditions")[0].GetProperty("runs").GetInt32());

        Assert.Contains("No condition 'Draft'", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "apply", ["conditions"] = new JsonArray("Draft"), ["find"] = "Closing", ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("Say which text", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "apply", ["conditions"] = new JsonArray("Print"), ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("needs 'name'", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "define", ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("Unknown action", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "toggle", ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("deleteText", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "delete", ["name"] = "Print", ["inPlace"] = true }), StringComparison.Ordinal);
        Assert.Contains("outPath", client.CallError("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "hide" }), StringComparison.Ordinal);

        var deleted = client.CallJson("idml_conditions", new JsonObject { ["path"] = path, ["action"] = "delete", ["name"] = "Print", ["deleteText"] = true, ["inPlace"] = true });
        Assert.Equal(1, deleted.GetProperty("changed").GetInt32());
        Assert.Equal(0, deleted.GetProperty("conditions").GetArrayLength());
        // A run index is the run's text without the paragraph break before it: an empty last paragraph is left.
        Assert.Equal("Visit us in the shop or online today.\nNote for the editor.\n",
            client.CallJson("idml_get_story", new JsonObject { ["path"] = path, ["storyId"] = story }).GetProperty("text").GetString());
    }

    [Fact]
    public void The_command_line_defines_applies_hides_and_renames_conditions()
    {
        var (path, story) = Created(new McpTestClient());
        var output = TestFiles.TempPath(".idml");

        var define = CliRunner.Run("conditions", path, "define", "Editor", "--hidden", "--indicator", "underline", "--color", "gray", "--in-place");
        var apply = CliRunner.Run("conditions", path, "apply", "--conditions", "Editor", "--story", story, "--paragraph", "1", "--in-place");
        var rename = CliRunner.Run("conditions", path, "rename", "Editor", "--new-name", "Review", "-o", output);
        var set = CliRunner.Run("conditions", output, "defineSet", "Final copy", "--visible-conditions", "", "--in-place");
        var noChoice = CliRunner.Run("conditions", output, "delete", "Review", "--in-place");
        var keep = CliRunner.Run("conditions", output, "delete", "Review", "--keep-text", "--in-place");

        Assert.Equal((0, 0, 0, 0, 2, 0), (define.ExitCode, apply.ExitCode, rename.ExitCode, set.ExitCode, noChoice.ExitCode, keep.ExitCode));
        Assert.Contains("conditions", Cli.Cli.Usage(), StringComparison.Ordinal);
        var renamed = JsonElement.Parse(rename.Out).GetProperty("conditions")[0];
        Assert.Equal(("Review", false, "underline", "Gray"), (renamed.GetProperty("name").GetString(), renamed.GetProperty("visible").GetBoolean(),
            renamed.GetProperty("indicator").GetString(), renamed.GetProperty("indicatorColor").GetString()));
        using (var before = IdmlDocument.Open(path))
        {
            Assert.Equal("Visit us in the shop or online today.\nClosing line.", before.FindStory(story)!.Text);
        }
        using var after = IdmlDocument.Open(output);
        Assert.Equal("Visit us in the shop or online today.\nNote for the editor.\nClosing line.", after.FindStory(story)!.Text);
        Assert.Empty(after.Conditions.All);
        Assert.Equal("Final copy", Assert.Single(after.Conditions.Sets).Name);
    }
}
