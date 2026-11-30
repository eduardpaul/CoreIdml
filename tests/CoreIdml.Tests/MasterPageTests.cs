using System.Xml.Linq;
using CoreIdml.Dom;

namespace CoreIdml.Tests;

/// <summary>
/// Masters as the DOM writes them, checked against the shapes InDesign 20 wrote in doc-samples 01-doc-masters
/// (Letter, facing pages): the MasterSpread attributes, the page layout of two-page and one-page masters, based-on
/// masters as <c>AppliedMaster</c> on the master's pages, and <c>OverrideList</c> as pairs of ids.
/// </summary>
public class MasterPageTests
{
    private static IdmlDocument Letter(bool facing = true, int pages = 2) =>
        IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792), FacingPages = facing, PageCount = pages });

    [Fact]
    public void A_new_master_is_written_like_InDesigns()
    {
        using var document = Letter();
        var master = document.AddMasterSpread("B-Chapter");

        // MasterSpread_u2e2.xml: Self, ItemTransform="1 0 0 1 0 0", Name="B-Master" NamePrefix="B" BaseName="Master"
        // ShowMasterItems="true" PageCount="2" PrimaryTextFrame="n" (u356, which has no primary text frame).
        var element = master.Element;
        Assert.Equal("1 0 0 1 0 0", element.Attribute("ItemTransform")!.Value);
        Assert.Equal(("B-Chapter", "B", "Chapter"), (element.Attribute("Name")!.Value, element.Attribute("NamePrefix")!.Value, element.Attribute("BaseName")!.Value));
        Assert.Equal(("true", "2", "n"), (element.Attribute("ShowMasterItems")!.Value, element.Attribute("PageCount")!.Value, element.Attribute("PrimaryTextFrame")!.Value));
        // Its pages: left at -612, right at 0, both 396 up, named after the prefix, applying no master.
        var pages = element.Elements("Page").ToList();
        Assert.Equal(["1 0 0 1 -612 -396", "1 0 0 1 0 -396"], pages.Select(page => page.Attribute("ItemTransform")!.Value));
        Assert.All(pages, page =>
        {
            Assert.Equal("B", page.Attribute("Name")!.Value);
            Assert.Equal("0 0 792 612", page.Attribute("GeometricBounds")!.Value);
            Assert.Equal(("n", "", "1 0 0 1 0 0"), (page.Attribute("AppliedMaster")!.Value, page.Attribute("OverrideList")!.Value, page.Attribute("MasterPageTransform")!.Value));
        });
        // designmap.xml lists master spreads together, before the spreads.
        var manifest = document.DesignMap.Elements().Where(e => e.Name.LocalName is "MasterSpread" or "Spread" && e.Name.Namespace != XNamespace.None)
            .Select(e => e.Attribute("src")!.Value).ToList();
        Assert.Equal(master.PartPath, manifest[1]);
        Assert.StartsWith("Spreads/", manifest[2], StringComparison.Ordinal);
    }

    [Fact]
    public void A_one_page_master_is_centred_on_the_spread_even_in_a_facing_document()
    {
        using var document = Letter();
        // MasterSpread_u356.xml (C-Master, PageCount="1"): its page at "1 0 0 1 -306 -396".
        var master = document.AddMasterSpread("C-Master", pageCount: 1);

        Assert.Equal("1 0 0 1 -306 -396", Assert.Single(master.Pages).GetAttribute("ItemTransform"));
        Assert.Equal("1", master.GetAttribute("PageCount"));
        using var single = Letter(facing: false);
        Assert.Single(single.AddMasterSpread("Body").Pages);
        Assert.Throws<IdmlException>(() => single.AddMasterSpread("Three", pageCount: 3));
    }

    [Fact]
    public void The_default_A_Master_is_unchanged_for_documents_that_do_not_author_masters()
    {
        using var document = Letter();
        var master = Assert.Single(document.MasterSpreads);

        Assert.Equal(("A-Master", "A", "Master"), (master.Name, master.Prefix, master.BaseName));
        Assert.Null(master.GetAttribute("PrimaryTextFrame"));
        Assert.All(document.Pages, page => Assert.Equal(master.Id, page.AppliedMaster?.Id));
    }

    [Fact]
    public void Names_split_into_prefix_and_base_name_and_find_by_either()
    {
        using var document = Letter();
        var chapter = document.AddMasterSpread("Chapter");
        var cover = document.AddMasterSpread("Front-Cover");
        var toc = document.AddMasterSpread("TOC-Contents");

        Assert.Equal(("B", "Chapter"), (chapter.Prefix, chapter.BaseName));
        // A part before '-' longer than four characters is not a prefix.
        Assert.Equal(("C", "Front-Cover", "C-Front-Cover"), (cover.Prefix, cover.BaseName, cover.Name));
        Assert.Equal(("TOC", "Contents"), (toc.Prefix, toc.BaseName));
        Assert.Equal(chapter.Id, document.FindMasterSpread("B-Chapter")?.Id);
        Assert.Equal(chapter.Id, document.FindMasterSpread("B")?.Id);
        Assert.Equal(toc.Id, document.FindMasterSpread("toc")?.Id);
        Assert.Null(document.FindMasterSpread("Z"));
        Assert.Throws<IdmlException>(() => document.AddMasterSpread("B-Other"));
    }

    [Fact]
    public void Renaming_a_master_renames_its_pages()
    {
        using var document = Letter();
        var master = document.MasterSpreads[0];

        master.Prefix = "P";
        master.BaseName = "Body";

        Assert.Equal(("P-Body", "P", "Body"), (master.GetAttribute("Name"), master.GetAttribute("NamePrefix"), master.GetAttribute("BaseName")));
        Assert.All(master.Pages, page => Assert.Equal("P", page.Name));
        document.AddMasterSpread("B-Other");
        Assert.Throws<IdmlException>(() => master.Prefix = "B");
        Assert.Throws<IdmlException>(() => master.Prefix = "TOOLONG");
    }

    [Fact]
    public void A_based_on_master_is_applied_to_its_own_pages_and_loops_are_refused()
    {
        using var document = Letter();
        var a = document.MasterSpreads[0];
        // MasterSpread_u2e2.xml: B-Master's pages carry AppliedMaster="ud6" (A-Master).
        var b = document.AddMasterSpread("B-Master", basedOn: a);
        var c = document.AddMasterSpread("C-Master", basedOn: b);

        Assert.All(b.Pages, page => Assert.Equal(a.Id, page.GetAttribute("AppliedMaster")));
        Assert.Equal(b.Id, c.BasedOn?.Id);
        Assert.Throws<IdmlException>(() => a.BasedOn = c);
        Assert.Throws<IdmlException>(() => a.BasedOn = a);
        Assert.Null(a.BasedOn);
        c.BasedOn = null;
        Assert.All(c.Pages, page => Assert.Equal("n", page.GetAttribute("AppliedMaster")));
    }

    [Fact]
    public void Applying_a_master_writes_its_id_or_n_and_resets_the_overrides()
    {
        using var document = Letter();
        var b = document.AddMasterSpread("B-Master");
        var page = document.Pages[0];
        page.SetAttribute("OverrideList", "u1 u2");
        page.SetAttribute("MasterPageTransform", "1 0 0 1 5 5");

        page.AppliedMaster = b;

        Assert.Equal((b.Id, "", "1 0 0 1 0 0"), (page.GetAttribute("AppliedMaster"), page.GetAttribute("OverrideList"), page.GetAttribute("MasterPageTransform")));
        page.AppliedMaster = null;
        Assert.Equal("n", page.GetAttribute("AppliedMaster"));
        var added = document.AddPage(b);
        Assert.Equal([added.Id], b.AppliedTo.Select(p => p.Id));
        var inserted = document.InsertPage(0, null);
        Assert.Null(inserted.AppliedMaster);
        Assert.Equal(b.Id, document.InsertPage(1, b).AppliedMaster?.Id);
    }

    [Fact]
    public void Left_pages_show_the_left_master_page_and_one_page_masters_show_on_both()
    {
        using var document = Letter(pages: 3);
        var a = document.MasterSpreads[0];
        var c = document.AddMasterSpread("C-Master", pageCount: 1);
        var (right, left) = (document.Pages[0], document.Pages[1]);

        Assert.Equal(a.Pages[1].Id, right.MasterPage?.Id);
        Assert.Equal(a.Pages[0].Id, left.MasterPage?.Id);
        // A master item at x 20 on the left master page lands at x 20 of the left document page.
        var band = a.Pages[0].AddRectangle(new Rect(20, 30, 100, 10));
        Assert.Equal(new Point(20, 30), left.FromSpread(Transformed(band.SpreadBounds, left.MasterToPage)).TopLeft());
        left.AppliedMaster = c;
        Assert.Equal(c.Pages[0].Id, left.MasterPage?.Id);
        document.Pages[2].AppliedMaster = c;
        Assert.Equal(c.Pages[0].Id, document.Pages[2].MasterPage?.Id);
    }

    [Fact]
    public void Master_items_come_from_the_based_on_masters_first_and_honour_overrides_and_hide()
    {
        using var document = Letter(pages: 3);
        var a = document.MasterSpreads[0];
        var b = document.AddMasterSpread("B-Master", basedOn: a);
        var aBand = a.Pages[1].AddRectangle(new Rect(0, 0, 612, 20), name: "A-Band");
        var aLeftOnly = a.Pages[0].AddRectangle(new Rect(0, 0, 612, 20), name: "A-Left");
        var bNote = b.Pages[1].AddRectangle(new Rect(0, 700, 100, 20), name: "B-Note");
        var page = document.Pages[0]; // a right page
        page.AppliedMaster = b;

        Assert.Equal(["A-Band", "B-Note"], page.MasterItems.Select(item => item.Name));
        // B's master page overriding A's band hides it on every page using B.
        b.Pages[1].SetAttribute("OverrideList", aBand.Id + " n");
        Assert.Equal(["B-Note"], page.MasterItems.Select(item => item.Name));
        b.Pages[1].SetAttribute("OverrideList", string.Empty);
        page.Spread.ShowMasterItems = false;
        Assert.Equal("false", page.Spread.GetAttribute("ShowMasterItems"));
        Assert.Empty(page.MasterItems);
        // The left page shows A's left master page only.
        Assert.Equal([aLeftOnly.Id], document.Pages[1].MasterItems.Select(item => item.Id));
    }

    [Fact]
    public void Overriding_a_master_item_copies_it_and_pairs_the_ids()
    {
        using var document = Letter(pages: 2);
        var a = document.MasterSpreads[0];
        var sidebar = a.Pages[1].AddRectangle(new Rect(460, 15, 88, 320), new ShapeStyle { Fill = Swatch.Black }, "B-Sidebar");
        sidebar.SetAttribute("AllowOverrides", "true");
        var folio = a.Pages[1].AddText(new Rect(500, 750, 60, 20), "Folio", name: "Folio");
        var page = document.Pages[0];
        var storiesBefore = document.Stories.Count;

        var copy = page.OverrideMasterItem(sidebar);
        var text = page.OverrideMasterItem(folio);

        // Spread_u1f0.xml p7: OverrideList="… u33e u675", the copy u675 a plain item at the back, same name, no AllowOverrides.
        Assert.Equal($"{sidebar.Id} {copy.Id} {folio.Id} {text.Id}", page.GetAttribute("OverrideList"));
        Assert.Equal(page.Spread.Id, copy.Spread.Id);
        // Each override goes behind the page's own items.
        Assert.Equal([text.Element, copy.Element], page.Spread.Element.Elements().Where(e => PageItem.IsPageItemKind(e.Name.LocalName)).Take(2));
        Assert.Equal("B-Sidebar", copy.Name);
        Assert.Null(copy.GetAttribute("AllowOverrides"));
        Assert.Equal(new Rect(460, 15, 88, 320), copy.Bounds);
        Assert.NotEqual(folio.StoryId(), text.StoryId());
        Assert.Equal(storiesBefore + 1, document.Stories.Count);
        Assert.DoesNotContain(page.MasterItems, item => item.Id == sidebar.Id || item.Id == folio.Id);
        Assert.Equal(copy.Id, page.OverrideMasterItem(sidebar).Id);
        Assert.Throws<IdmlException>(() => document.Pages[1].OverrideMasterItem(sidebar)); // a left page shows A's left page only
    }

    [Fact]
    public void Deleting_an_override_keeps_the_master_item_hidden_and_deleting_the_master_item_drops_the_pair()
    {
        using var document = Letter(pages: 2);
        var a = document.MasterSpreads[0];
        var sidebar = a.Pages[1].AddRectangle(new Rect(460, 15, 88, 320), name: "Sidebar");
        var band = a.Pages[1].AddRectangle(new Rect(0, 0, 612, 20), name: "Band");
        var page = document.Pages[0];
        page.OverrideMasterItem(sidebar).Remove();
        var bandCopy = page.OverrideMasterItem(band);

        // Spread_u233.xml p8: an override deleted on the page leaves "u326 n".
        Assert.Equal($"{sidebar.Id} n {band.Id} {bandCopy.Id}", page.GetAttribute("OverrideList"));
        Assert.DoesNotContain(page.MasterItems, item => item.Id == sidebar.Id);
        Assert.Throws<IdmlException>(() => page.OverrideMasterItem(sidebar));
        band.Remove();
        Assert.Equal($"{sidebar.Id} n", page.GetAttribute("OverrideList"));
        Assert.Equal("Band", document.AllPageItems.Single(item => item.Id == bandCopy.Id).Name);
    }

    [Fact]
    public void Removing_a_master_reapplies_its_pages_and_deletes_its_part_and_stories()
    {
        using var document = Letter(pages: 3);
        var a = document.MasterSpreads[0];
        var b = document.AddMasterSpread("B-Master", basedOn: a);
        var c = document.AddMasterSpread("C-Master", basedOn: b);
        b.Pages[0].AddText(new Rect(10, 10, 100, 20), "Running head");
        document.Pages[1].AppliedMaster = b;
        var stories = document.Stories.Count;

        b.Remove(replacement: a);

        Assert.False(document.Package.Contains(b.PartPath));
        Assert.Equal(2, document.MasterSpreads.Count);
        Assert.Equal(stories - 1, document.Stories.Count);
        Assert.Equal(a.Id, document.Pages[1].AppliedMaster?.Id);
        Assert.Equal(a.Id, document.FindMasterSpread("C")!.BasedOn?.Id);
        document.FindMasterSpread("C")!.Remove();
        a.Remove();
        Assert.All(document.Pages, page => Assert.Null(page.AppliedMaster));
    }

    [Fact]
    public void Master_items_are_found_by_name_after_the_pages_and_cannot_move_onto_a_page()
    {
        using var document = Letter();
        var a = document.MasterSpreads[0];
        var masterBand = a.Pages[0].AddRectangle(new Rect(0, 0, 612, 20), name: "Band");

        Assert.Null(document.FindPageItem("Band"));
        Assert.Equal(masterBand.Id, document.FindPageItem("Band", includeMasters: true)?.Id);
        var pageBand = document.Pages[0].AddRectangle(new Rect(0, 0, 612, 20), name: "Band");
        Assert.Equal(pageBand.Id, document.FindPageItem("Band", includeMasters: true)?.Id);
        Assert.Equal(2, document.FindPageItems("Band", includeMasters: true).Count());
        Assert.Contains(document.AllPageItemsWithMasters, item => item.Id == masterBand.Id);
        Assert.Throws<IdmlException>(() => document.MovePageItem(masterBand, 0, 0, document.Pages[0]));
        // A copy onto a document page is a plain document item.
        masterBand.SetAttribute("AllowOverrides", "true");
        Assert.Null(document.DuplicatePageItem(masterBand, document.Pages[0]).GetAttribute("AllowOverrides"));
    }

    [Fact]
    public void Masters_survive_a_save_and_reopen()
    {
        using var document = Letter(pages: 3);
        var b = document.AddMasterSpread("B-Opener", basedOn: document.MasterSpreads[0], pageCount: 1);
        b.Pages[0].AddText(new Rect(36, 36, 200, 30), "Opener");
        document.Pages[2].AppliedMaster = b;
        document.Pages[2].Spread.ShowMasterItems = false;

        using var reopened = IdmlDocument.Open(document.ToArray());

        var master = reopened.FindMasterSpread("B-Opener")!;
        Assert.Equal(("B", "Opener", 1), (master.Prefix, master.BaseName, master.Pages.Count));
        Assert.Equal("A-Master", master.BasedOn?.Name);
        Assert.Equal(master.Id, reopened.Pages[2].AppliedMaster?.Id);
        Assert.False(reopened.Pages[2].Spread.ShowMasterItems);
        Assert.Equal("Opener", reopened.FindStory(((TextFrame)master.PageItems[0]).StoryId)!.Text);
        Assert.True(IdmlValidator.Validate(reopened).IsValid);
    }

    [Fact]
    public void Validation_accepts_overrides_and_reports_loops_missing_masters_and_dangling_overrides()
    {
        using var document = Letter(pages: 2);
        var a = document.MasterSpreads[0];
        var b = document.AddMasterSpread("B-Master", basedOn: a);
        var band = a.Pages[1].AddRectangle(new Rect(0, 0, 612, 20), name: "Band");
        var note = b.Pages[1].AddRectangle(new Rect(0, 700, 100, 20), name: "Note");
        var page = document.Pages[0];
        page.AppliedMaster = b;
        page.OverrideMasterItem(band);
        page.OverrideMasterItem(note).Remove();
        Assert.DoesNotContain(IdmlValidator.Validate(document).Issues, issue => issue.Code.StartsWith("master", StringComparison.Ordinal));

        // A loop the setter refuses, written into the XML: A based on B, B based on A.
        foreach (var masterPage in a.Pages)
        {
            masterPage.SetAttribute("AppliedMaster", b.Id);
        }
        document.AddMasterSpread("C-Lost").Pages[0].SetAttribute("AppliedMaster", "u999");
        page.SetAttribute("OverrideList", page.GetAttribute("OverrideList") + " u998 n");
        document.Pages[1].SetAttribute("OverrideList", $"{band.Id} u997");

        var issues = IdmlValidator.Validate(document).Issues;

        Assert.Equal(["master-cycle", "master-cycle"], issues.Where(issue => issue.Code == "master-cycle").Select(issue => issue.Code));
        Assert.Contains(issues, issue => issue.Message == "Master 'A-Master' is based on itself (A-Master → B-Master → A-Master).");
        Assert.Contains(issues, issue => issue is { Code: "missing-master", Severity: IssueSeverity.Error } && issue.Message.Contains("'C-Lost' is based on master 'u999'", StringComparison.Ordinal));
        var dangling = issues.Where(issue => issue.Code == "master-override-missing").ToList();
        Assert.All(dangling, issue => Assert.Equal(IssueSeverity.Warning, issue.Severity));
        Assert.Contains(dangling, issue => issue.Message.StartsWith("Page '1' overrides 'u998'", StringComparison.Ordinal));
        Assert.Contains(dangling, issue => issue.Message == $"Page '2' overrides '{band.Id}' with 'u997', which is not on its spread.");
    }

    private static Rect Transformed(Rect rect, Matrix matrix)
    {
        var a = matrix.Apply(new Point(rect.Left, rect.Top));
        var b = matrix.Apply(new Point(rect.Right, rect.Bottom));
        return Rect.FromEdges(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }
}

internal static class MasterTestExtensions
{
    public static Point TopLeft(this Rect rect) => new(rect.Left, rect.Top);

    public static string StoryId(this PageItem item) => ((TextFrame)item).StoryId;
}
