using System.Text.Json;
using System.Text.Json.Nodes;
using CoreIdml.Dom;
using CoreIdml.TestSupport;

namespace CoreIdml.Tests;

/// <summary>Masters through the MCP tools and the command line: create, summarize, find, edit, override, apply.</summary>
public class MasterToolTests
{
    private const string Spec = """
        { "page": { "size": "Letter", "facingPages": true },
          "masters": [
            { "name": "A-Master", "items": [ { "type": "rectangle", "name": "Band", "x": 0, "y": 0, "width": 612, "height": 30, "fill": "Black" } ],
              "right": [ { "type": "text", "name": "Folio", "x": 500, "y": 750, "width": 60, "height": 14, "paragraphs": [ { "runs": [ { "marker": "pageNumber" } ] } ] } ] },
            { "name": "B-Opener", "basedOn": "A", "items": [ { "type": "rectangle", "name": "Panel", "x": 36, "y": 100, "width": 200, "height": 200, "fill": "Black" } ] } ],
          "pages": [ {}, { "master": "B-Opener" }, {} ] }
        """;

    private static string Created(McpTestClient client)
    {
        var path = TestFiles.TempPath(".idml");
        client.CallJson("idml_create", new JsonObject { ["spec"] = JsonNode.Parse(Spec), ["outPath"] = path });
        return path;
    }

    [Fact]
    public void Create_reports_masters_and_each_pages_master()
    {
        var client = new McpTestClient();
        var path = TestFiles.TempPath(".idml");

        var result = client.CallJson("idml_create", new JsonObject { ["spec"] = JsonNode.Parse(Spec), ["outPath"] = path });

        Assert.Equal(["A-Master", "B-Opener", "A-Master"], result.GetProperty("pages").EnumerateArray().Select(page => page.GetProperty("master").GetString()));
        var masters = result.GetProperty("masters").EnumerateArray().ToList();
        Assert.Equal(["A-Master", "B-Opener"], masters.Select(master => master.GetProperty("name").GetString()));
        var band = masters[0].GetProperty("items")[0];
        Assert.Equal(("Band", "A-Master", "left"), (band.GetProperty("name").GetString(), band.GetProperty("master").GetString(), band.GetProperty("side").GetString()));
        Assert.False(band.TryGetProperty("pageIndex", out _));
        Assert.Empty(result.GetProperty("warnings").EnumerateArray());
    }

    [Fact]
    public void The_summary_lists_masters_and_each_pages_master()
    {
        var client = new McpTestClient();
        var path = Created(client);

        var summary = client.CallJson("idml_summarize", new JsonObject { ["path"] = path });
        var filtered = client.CallJson("idml_summarize", new JsonObject { ["path"] = path, ["pages"] = new JsonArray(0), ["sections"] = new JsonArray("masters") });

        Assert.Equal(["A-Master", "B-Opener", "A-Master"], summary.GetProperty("pages").EnumerateArray().Select(page => page.GetProperty("master").GetString()));
        var masters = summary.GetProperty("masters").EnumerateArray().ToList();
        Assert.Equal(("A-Master", "A"), (masters[0].GetProperty("name").GetString(), masters[0].GetProperty("prefix").GetString()));
        Assert.Equal([0, 2], masters[0].GetProperty("usedBy").EnumerateArray().Select(index => index.GetInt32()));
        Assert.Equal("A-Master", masters[1].GetProperty("basedOn").GetString());
        var right = masters[0].GetProperty("pages")[1];
        Assert.Equal("right", right.GetProperty("side").GetString());
        Assert.Equal(["Band", "Folio"], right.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(500, right.GetProperty("items")[1].GetProperty("x").GetDouble(), 3);
        // A page filter keeps the masters those pages show; sections leave out the rest.
        Assert.Equal(["A-Master"], filtered.GetProperty("masters").EnumerateArray().Select(master => master.GetProperty("name").GetString()));
        Assert.False(filtered.TryGetProperty("pages", out _));
        // The folio's story lists its master frames.
        var folio = right.GetProperty("items")[1].GetProperty("storyId").GetString();
        Assert.Single(summary.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("id").GetString() == folio).GetProperty("frames").EnumerateArray());
    }

    [Fact]
    public void Set_master_and_add_page_apply_masters_and_hide_master_items()
    {
        var client = new McpTestClient();
        var path = Created(client);

        var set = client.CallJson("idml_set_master", new JsonObject { ["path"] = path, ["pages"] = new JsonArray(0, 2), ["master"] = "B", ["inPlace"] = true });
        client.CallJson("idml_set_master", new JsonObject { ["path"] = path, ["pageIndex"] = 1, ["master"] = "none", ["showMasterItems"] = false, ["inPlace"] = true });
        var added = client.CallJson("idml_add_page", new JsonObject { ["path"] = path, ["master"] = "A-Master", ["at"] = 0, ["inPlace"] = true });
        var missing = client.CallError("idml_set_master", new JsonObject { ["path"] = path, ["pageIndex"] = 0, ["master"] = "Z", ["inPlace"] = true });

        Assert.Equal("B-Opener", set.GetProperty("pages")[0].GetProperty("master").GetString());
        Assert.Equal(0, added.GetProperty("pageIndex").GetInt32());
        Assert.Contains("No master 'Z' (masters: A-Master, B-Opener", missing, StringComparison.Ordinal);
        using var document = IdmlDocument.Open(path);
        Assert.Equal(["A-Master", "B-Opener", null, "B-Opener"], document.Pages.Select(page => page.AppliedMaster?.Name));
        Assert.False(document.Pages[2].Spread.ShowMasterItems);
    }

    [Fact]
    public void Master_items_are_found_edited_overridden_and_deleted_by_the_item_tools()
    {
        var client = new McpTestClient();
        var path = Created(client);

        var found = client.CallJson("idml_find", new JsonObject { ["path"] = path, ["name"] = "Band" });
        var items = found.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal("A-Master", item.GetProperty("master").GetString()));
        Assert.Equal(["left", "right"], items.Select(item => item.GetProperty("side").GetString()));
        var rightBand = items[1].GetProperty("id").GetString()!;

        // Without pageIndex the master changes: every page applying it.
        var moved = client.CallJson("idml_edit_item", new JsonObject { ["path"] = path, ["itemId"] = rightBand, ["height"] = 40, ["inPlace"] = true });
        Assert.Equal(("A-Master", 40.0), (moved.GetProperty("master").GetString(), moved.GetProperty("height").GetDouble()));
        // With pageIndex the master item is overridden on that page (page 0 is a right page).
        var overridden = client.CallJson("idml_edit_item", new JsonObject { ["path"] = path, ["itemId"] = rightBand, ["pageIndex"] = 0, ["y"] = 10, ["inPlace"] = true });
        Assert.Equal((0, 10.0, "Band"), (overridden.GetProperty("pageIndex").GetInt32(), overridden.GetProperty("y").GetDouble(), overridden.GetProperty("name").GetString()));
        // Page 2 (a right page) loses the band on that page only.
        client.CallJson("idml_delete_item", new JsonObject { ["path"] = path, ["itemId"] = rightBand, ["pageIndex"] = 2, ["inPlace"] = true });
        var refused = client.CallError("idml_delete_item", new JsonObject { ["path"] = path, ["itemId"] = overridden.GetProperty("id").GetString(), ["pageIndex"] = 2, ["inPlace"] = true });
        Assert.Contains("pageIndex is for master items", refused, StringComparison.Ordinal);

        using var document = IdmlDocument.Open(path);
        var copy = overridden.GetProperty("id").GetString()!;
        Assert.Equal($"{rightBand} {copy}", document.Pages[0].GetAttribute("OverrideList"));
        Assert.Equal($"{rightBand} n", document.Pages[2].GetAttribute("OverrideList"));
        Assert.Equal(40, document.MasterSpreads[0].PageItems.Single(item => item.Id == rightBand).Bounds.Height, 3);
        Assert.DoesNotContain(document.Pages[2].MasterItems, item => item.Id == rightBand);
        Assert.Contains(document.Pages[1].MasterItems, item => item.Name == "Band"); // a left page: the left band
    }

    [Fact]
    public void Apply_adds_masters_and_reports_their_items()
    {
        var client = new McpTestClient();
        var path = CliAndMcpTests.DocumentWithText("Body");

        var result = client.CallJson("idml_apply", new JsonObject
        {
            ["path"] = path,
            ["spec"] = JsonNode.Parse("""{ "masters": [ { "name": "Chapter", "items": [ { "type": "line", "name": "Rule", "x": 36, "y": 30, "x2": 559, "y2": 30 } ] } ], "pages": [ { "index": 0, "master": "Chapter" } ] }"""),
            ["outPath"] = path + ".out.idml",
        });

        var added = Assert.Single(result.GetProperty("added").EnumerateArray());
        Assert.Equal(("Rule", "B-Chapter"), (added.GetProperty("name").GetString(), added.GetProperty("master").GetString()));
        using var document = IdmlDocument.Open(path + ".out.idml");
        Assert.Equal("B-Chapter", document.Pages[0].AppliedMaster?.Name);
    }

    [Fact]
    public void The_command_line_applies_masters_and_removes_master_items_from_a_page()
    {
        var path = Created(new McpTestClient());
        string band;
        using (var document = IdmlDocument.Open(path))
        {
            band = document.MasterSpreads[0].Pages[1].PageItems.First(item => item.Name == "Band").Id;
        }

        var set = CliRunner.Run("set-master", path, "B", "--pages", "0,2", "--in-place");
        var hide = CliRunner.Run("set-master", path, "--page", "1", "--hide-master-items", "--in-place");
        var add = CliRunner.Run("add-page", path, "--master", "none", "--in-place");
        var delete = CliRunner.Run("delete-item", path, band, "--page", "0", "--in-place");
        var summary = CliRunner.Run("summary", path, "--sections", "masters");

        Assert.Equal((0, 0, 0, 0, 0), (set.ExitCode, hide.ExitCode, add.ExitCode, delete.ExitCode, summary.ExitCode));
        Assert.Contains("set-master", Cli.Cli.Usage(), StringComparison.Ordinal);
        Assert.Equal(2, JsonElement.Parse(summary.Out).GetProperty("masters").GetArrayLength());
        using var reopened = IdmlDocument.Open(path);
        Assert.Equal(["B-Opener", "B-Opener", "B-Opener", null], reopened.Pages.Select(page => page.AppliedMaster?.Name));
        Assert.False(reopened.Pages[1].Spread.ShowMasterItems);
        Assert.Equal($"{band} n", reopened.Pages[0].GetAttribute("OverrideList"));
    }
}
