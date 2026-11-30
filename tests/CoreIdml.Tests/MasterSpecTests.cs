using CoreIdml.Dom;
using CoreIdml.Json;

namespace CoreIdml.Tests;

/// <summary>
/// Masters in the document spec: <c>masters</c> (items, left, right, basedOn, margins), <c>pages[].master</c> and the
/// page-number <c>marker</c>, which InDesign stores as <c>&lt;?ACE 18?&gt;</c> (01-doc-masters' A-Folio story u138:
/// <c>&lt;Content&gt;Page &lt;?ACE 18?&gt; of &lt;/Content&gt;</c>).
/// </summary>
public class MasterSpecTests
{
    private const string Folios = """
        {
          "page": { "size": "Letter", "facingPages": true },
          "paragraphStyles": [ { "name": "Folio", "size": 8 } ],
          "masters": [ {
            "name": "A-Master", "margins": { "all": 54 },
            "items": [ { "type": "line", "name": "Rule", "x": 54, "y": 40, "x2": 558, "y2": 40 } ],
            "left":  [ { "type": "text", "name": "Folio", "x": 54, "y": 750, "width": 60, "height": 14,
                         "paragraphs": [ { "style": "Folio", "runs": [ { "text": "Page " }, { "marker": "pageNumber" } ] } ] } ],
            "right": [ { "type": "text", "name": "Folio", "x": 498, "y": 750, "width": 60, "height": 14,
                         "paragraphs": [ { "style": "Folio", "align": "right", "runs": [ { "marker": "pageNumber" } ] } ] } ] } ],
          "pages": [ { "items": [] }, { "items": [] }, { "items": [] } ]
        }
        """;

    [Fact]
    public void A_master_named_A_Master_fills_the_default_one_with_items_on_each_side()
    {
        Assert.Empty(IdmlJson.CheckSpec(Folios));
        using var document = IdmlJson.CreateDocument(Folios);

        var master = Assert.Single(document.MasterSpreads);
        Assert.Equal("A-Master", master.Name);
        var (left, right) = (master.Pages[0], master.Pages[1]);
        Assert.Equal(["Rule", "Folio"], left.PageItems.Select(item => item.Name));
        Assert.Equal(["Rule", "Folio"], right.PageItems.Select(item => item.Name));
        Assert.Equal(new Rect(498, 750, 60, 14), right.PageItems[1].Bounds);
        Assert.All(master.Pages, page => Assert.Equal(new Spacing(54, 54, 54, 54), page.Margins));
        // Page 1 is a right page, page 2 a left page: each shows its side's folio.
        Assert.Equal(right.PageItems[1].Id, document.Pages[0].MasterItems[1].Id);
        Assert.Equal(left.PageItems[1].Id, document.Pages[1].MasterItems[1].Id);
        var folio = ((TextFrame)left.PageItems[1]).Story.Element;
        Assert.Equal("<Content>Page </Content><Content><?ACE 18?></Content>",
            string.Concat(folio.Descendants("Content").Select(content => content.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))));
    }

    [Fact]
    public void A_name_without_prefix_takes_over_the_default_master_in_a_new_document()
    {
        using var document = IdmlJson.CreateDocument("""
            { "masters": [ { "name": "Body", "items": [ { "type": "rectangle", "name": "Band", "x": 0, "y": 0, "width": 595, "height": 20, "fill": "Black" } ] },
                           { "name": "Opener", "basedOn": "Body" } ],
              "pages": [ {}, { "master": "Opener" }, { "master": "none" } ] }
            """);

        Assert.Equal(["A-Body", "B-Opener"], document.MasterSpreads.Select(master => master.Name));
        Assert.Equal("A-Body", document.FindMasterSpread("B")!.BasedOn?.Name);
        Assert.Equal(["A-Body", "B-Opener", null], document.Pages.Select(page => page.AppliedMaster?.Name));
        Assert.Equal(["Band"], document.Pages[1].MasterItems.Select(item => item.Name));
        Assert.Empty(document.Pages[2].MasterItems);
    }

    [Fact]
    public void Apply_fills_a_master_by_prefix_renaming_it_and_adds_new_ones()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageCount = 2 });
        IdmlJson.Apply(document, """
            { "masters": [ { "name": "A-Body", "items": [ { "type": "text", "name": "Head", "x": 36, "y": 20, "width": 200, "height": 14, "text": "Report" } ] },
                           { "name": "C-Cover" }, { "name": "Back" } ],
              "pages": [ { "index": 1, "master": "C" }, { "master": "A-Master" } ] }
            """);

        Assert.Equal(["A-Body", "C-Cover", "B-Back"], document.MasterSpreads.Select(master => master.Name));
        Assert.Equal(["A-Body", "C-Cover", "A-Body"], document.Pages.Select(page => page.AppliedMaster?.Name));
        Assert.Equal("Report", ((TextFrame)document.MasterSpreads[0].PageItems.Single()).Story.Text);
        // Master items are not page items.
        Assert.DoesNotContain(document.AllPageItems, item => item.Name == "Head");
    }

    [Fact]
    public void Master_frames_thread_within_their_master()
    {
        using var document = IdmlJson.CreateDocument("""
            { "masters": [ { "name": "A-Master", "items": [
                { "type": "text", "name": "One", "x": 36, "y": 36, "width": 100, "height": 20, "text": "Long running text" },
                { "type": "text", "name": "Two", "x": 36, "y": 60, "width": 100, "height": 20, "continueFrom": "One" } ] } ] }
            """);

        var frames = document.MasterSpreads[0].PageItems.OfType<TextFrame>().ToList();
        Assert.Equal(frames[0].StoryId, frames[1].StoryId);
        Assert.Equal(frames[1].Id, frames[0].NextFrameId);
    }

    [Fact]
    public void Every_master_error_is_reported_before_anything_is_built()
    {
        var exception = Assert.Throws<IdmlException>(() => IdmlJson.CreateDocument("""
            { "masters": [ { "name": "B-One", "basedOn": "Missing" },
                           { "name": "C-Two", "basedOn": "D-Three" },
                           { "name": "D-Three", "basedOn": "C-Two" },
                           { "name": "B-Again" },
                           { "name": "E-Side", "left": [ { "type": "rectangle" } ] },
                           { "name": "F-Folio", "items": [ { "paragraphs": [ { "runs": [ { "marker": "chapter" } ] } ] } ] } ],
              "pages": [ { "master": "Z-Nothing" } ] }
            """));

        Assert.Contains("masters[0]: basedOn: No master 'Missing'", exception.Message, StringComparison.Ordinal);
        // C-Two names D-Three before it is declared: only earlier masters (or the document's) can be bases.
        Assert.Contains("masters[1]: basedOn: No master 'D-Three'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("masters[3]: Two masters have the prefix 'B'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("masters[4]: left and right need a two-page master", exception.Message, StringComparison.Ordinal);
        Assert.Contains("masters[5].items[0].paragraphs[0].runs[0]: marker 'chapter' is not known", exception.Message, StringComparison.Ordinal);
        Assert.Contains("pages[0]: No master 'Z-Nothing'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_based_on_loop_through_document_masters_is_refused()
    {
        using var document = IdmlDocument.Create();
        document.AddMasterSpread("B-Chapter", basedOn: document.MasterSpreads[0]);
        string Masters() => string.Concat(document.MasterSpreads.Select(master => master.Element.ToString()));
        var before = Masters();

        var exception = Assert.Throws<IdmlException>(() => IdmlJson.Apply(document, """{ "masters": [ { "name": "A-Master", "basedOn": "B-Chapter" } ] }"""));

        Assert.Contains("would make a loop", exception.Message, StringComparison.Ordinal);
        Assert.Equal(before, Masters());
    }

    [Fact]
    public void The_checker_knows_master_fields_and_warns_about_text_beside_a_marker()
    {
        var warnings = IdmlJson.CheckSpec("""
            { "masterPages": [],
              "masters": [ { "name": "A-Master", "parent": "B", "leftItems": [],
                             "items": [ { "paragraphs": [ { "runs": [ { "marker": "pageNumber", "text": "Page " } ] } ], "colour": "Black" } ] } ],
              "pages": [ { "appliedMaster": "A" } ] }
            """);

        Assert.Equal(
        [
            "spec: unknown field 'masterPages', ignored (did you mean 'masters'?).",
            "masters[0]: unknown field 'parent', ignored (did you mean 'basedOn'?).",
            "masters[0]: unknown field 'leftItems', ignored (did you mean 'left'?).",
            "masters[0].items[0]: unknown field 'colour', ignored.",
            "masters[0].items[0].paragraphs[0].runs[0]: a run with marker prints the marker; its text is ignored (put the text in a run of its own).",
            "pages[0]: unknown field 'appliedMaster', ignored (did you mean 'master'?).",
        ], warnings);
    }

    [Fact]
    public void A_saved_page_number_stays_on_one_line_as_InDesign_writes_it()
    {
        using var document = IdmlJson.CreateDocument(Folios);
        var story = ((TextFrame)document.MasterSpreads[0].Pages[1].PageItems[1]).Story;

        using var reopened = IdmlDocument.Open(document.ToArray());

        // The writer indented a Content holding only the marker; the white space was text: a paragraph break.
        var xml = System.Text.Encoding.UTF8.GetString(reopened.Package.GetBytes(story.PartPath).Span);
        Assert.Contains("<Content><?ACE 18?></Content>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain(reopened.FindStory(story.Id)!.Element.Descendants("Content"), content => content.Value.Length > 0);
    }

    [Fact]
    public void A_page_number_marker_works_on_document_pages_too()
    {
        using var document = IdmlJson.CreateDocument("""
            { "pages": [ { "items": [ { "type": "text", "x": 36, "y": 36, "width": 100, "height": 20,
                "paragraphs": [ { "runs": [ { "text": "p. " }, { "marker": "pageNumber", "size": 14 } ] } ] } ] } ] }
            """);

        var run = ((TextFrame)document.Pages[0].PageItems[0]).Story.Element.Descendants("CharacterStyleRange").Last();
        Assert.Equal("14", run.Attribute("PointSize")?.Value);
        Assert.Contains(run.Descendants("Content").SelectMany(content => content.Nodes()), node => node is System.Xml.Linq.XProcessingInstruction { Target: "ACE", Data: "18" });
    }
}
