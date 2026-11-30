using CoreIdml.Dom;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Masters read back from InDesign's own IDML (doc-samples 01-doc-masters, when present): which master items each
/// page shows, as the page labels and the reference PDF have them.
/// </summary>
public sealed class MasterPageSampleTests
{
    private static IdmlDocument? Open(string name) =>
        VisualSample.Discover().FirstOrDefault(sample => sample.Name == name) is { Idml: { } idml } ? IdmlDocument.Open(idml) : null;

    [Fact]
    public void Each_page_shows_the_master_items_InDesign_draws_on_it()
    {
        using var document = Open("01-doc-masters");
        if (document is null)
        {
            return;
        }
        string[] aLeft = ["u134", "u136", "u14a", "u6a2", "u135"];  // A-Band, A-Content, A-Folio, A-Primary, A-Top (uf0, the primary frame, overridden)
        string[] aRight = ["u14f", "u151", "u165", "u68b", "u150"];
        string[][] expected =
        [
            [],                                                     // p1: [None]
            aLeft,                                                  // p2: A-Master, left page
            aRight,                                                 // p3
            [.. aLeft, "u326", "u33a"],                             // p4: A's items, then B's (B-Master's page overrides uf0)
            [.. aRight, "u33e", "u352"],                            // p5
            ["u360", "u374"],                                       // p6: the one-page C-Master on a left page
            [.. aRight, "u352"],                                    // p7: B-Sidebar u33e overridden (moved and recoloured as u675)
            [.. aLeft, "u33a"],                                     // p8: B-Sidebar u326 overridden, then deleted: "u326 n"
            [.. aRight, "u352"],                                    // p9: u33e detached ("u33e n"); the detached copy u677 is a page item
            [],                                                     // p10: Hide Master Items
            [],                                                     // p11
            ["u134", "u136", "u14a", "u135"],                       // p12: A-Primary u6a2 overridden by the filled frame u6a6
        ];

        var pages = document.Pages;
        Assert.Equal(expected.Length, pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            Assert.Equal(expected[i], pages[i].MasterItems.Select(item => item.Id));
        }
        Assert.Equal("u677", Assert.Single(pages[8].PageItems, item => item.Name == "B-Sidebar").Id);
        Assert.Equal("u2e2", pages[6].AppliedMaster?.Id);
        Assert.Equal(("B", "Master", "A-Master"), (pages[3].AppliedMaster!.Prefix, pages[3].AppliedMaster!.BaseName, pages[3].AppliedMaster!.BasedOn?.Name));
        Assert.Equal(["u2eb", "u2ec"], document.FindMasterSpread("B")!.Pages.Select(page => page.Id));
        Assert.Equal("u35f", pages[5].MasterPage?.Id);
        Assert.False(pages[9].Spread.ShowMasterItems);
        // InDesign's own masters, overrides, deleted and detached overrides and one-page master raise nothing.
        Assert.DoesNotContain(IdmlValidator.Validate(document).Issues, issue => issue.Code.Contains("master", StringComparison.Ordinal));
    }

    [Fact]
    public void An_override_made_here_takes_the_form_of_InDesigns()
    {
        using var document = Open("01-doc-masters");
        if (document is null)
        {
            return;
        }
        // p5 shows B-Sidebar u33e; overriding it as p7 does in InDesign.
        var page = document.Pages[4];
        var sidebar = document.FindMasterSpread("B-Master")!.PageItems.Single(item => item.Id == "u33e");
        var theirs = document.Pages[6].PageItems.Single(item => item.Id == "u675").Element;

        var ours = page.OverrideMasterItem(sidebar).Element;

        Assert.Equal(theirs.Attributes().Select(a => a.Name.LocalName).Except(["OverriddenPageItemProps"]).Order(),
            ours.Attributes().Select(a => a.Name.LocalName).Except(["OverriddenPageItemProps"]).Order());
        Assert.Equal(theirs.Elements().Select(e => e.Name.LocalName), ours.Elements().Select(e => e.Name.LocalName));
        // Not moved: same place as the master item on the same (right) page of the same size.
        Assert.Equal(sidebar.Element.Attribute("ItemTransform")!.Value, ours.Attribute("ItemTransform")!.Value);
        Assert.Equal("u30a u46f u33e " + ours.Attribute("Self")!.Value, page.GetAttribute("OverrideList"));
        Assert.DoesNotContain("u33e", page.MasterItems.Select(item => item.Id));
    }
}
