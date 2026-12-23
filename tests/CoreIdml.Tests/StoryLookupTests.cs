using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Json;
using CoreIdml.Xml;

namespace CoreIdml.Tests;

/// <summary>FindStory (and TextFrame.Story) keep up with every way a document's stories can change.</summary>
public class StoryLookupTests
{
    [Fact]
    public void Stories_added_and_removed_are_found_and_forgotten()
    {
        using var document = IdmlDocument.Create();
        var first = document.Pages[0].AddText(new Rect(0, 0, 100, 20), "uno");
        Assert.Equal("uno", first.Story.Text);
        var second = document.Pages[0].AddText(new Rect(0, 30, 100, 20), "dos");
        Assert.Equal("dos", second.Story.Text);
        var id = second.StoryId;

        second.Remove();

        Assert.Null(document.FindStory(id));
        Assert.Equal("uno", first.Story.Text);
    }

    [Fact]
    public void A_story_part_replaced_or_unlisted_is_looked_up_again()
    {
        using var document = IdmlDocument.Create();
        var frame = document.Pages[0].AddText(new Rect(0, 0, 100, 20), "antes");
        var story = frame.Story;

        // The part replaced by new XML: the old element is no longer the story.
        var replacement = new XDocument(document.Package.GetXml(story.PartPath));
        replacement.Root!.Element("Story")!.Descendants("Content").Single().Value = "después";
        document.Package.SetXml(story.PartPath, replacement);
        Assert.Equal("después", frame.Story.Text);

        // Removed from designmap.xml by hand: no longer a story of the document.
        document.DesignMap.Elements(IdmlNames.PackagingNamespace + "Story").Single(e => e.Attribute("src")?.Value == story.PartPath).Remove();
        Assert.Null(document.FindStory(frame.StoryId));
    }

    [Fact]
    public void A_story_whose_id_changes_is_found_by_its_new_id()
    {
        using var document = IdmlDocument.Create();
        var frame = document.Pages[0].AddText(new Rect(0, 0, 100, 20), "texto");
        var oldId = frame.StoryId;
        Assert.NotNull(document.FindStory(oldId));

        frame.Story.Element.SetAttributeValue("Self", "renamed");

        Assert.Null(document.FindStory(oldId));
        Assert.Equal("texto", document.FindStory("renamed")!.Text);
    }

    [Fact]
    public void New_stories_go_after_the_last_one_whatever_was_done_to_the_manifest_before()
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageCount = 2 });
        var page = document.Pages[0];
        TextFrame Add(string text) => page.AddText(new Rect(0, 0, 100, 20), text);
        var (a, b, c) = (Add("a").Story, Add("b").Story, Add("c").Story);
        Assert.Equal([a.PartPath, b.PartPath, c.PartPath], document.StoryPaths);
        var backing = document.DesignMap.Attribute("StoryList")!.Value.Split(' ')[0];
        Assert.Equal($"{backing} {a.Id} {b.Id} {c.Id}", document.DesignMap.Attribute("StoryList")!.Value);

        // Reordered by hand, in the manifest and in the StoryList.
        XElement Reference(Story story) => References(document).Single(reference => reference.Attribute("src")!.Value == story.PartPath);
        var moved = Reference(c);
        moved.Remove();
        Reference(a).AddBeforeSelf(moved);
        document.DesignMap.SetAttributeValue("StoryList", $"{c.Id} {b.Id} {a.Id}");
        var d = Add("d").Story;
        Assert.Equal([c.PartPath, a.PartPath, b.PartPath, d.PartPath], document.StoryPaths);
        Assert.Equal($"{c.Id} {b.Id} {a.Id} {d.Id}", document.DesignMap.Attribute("StoryList")!.Value);

        // The last one unlisted, another renamed so that it lists something else, a third pointed at another part.
        Reference(d).Remove();
        Reference(b).Name = "Other";
        Reference(a).SetAttributeValue("src", d.PartPath);
        var e = Add("e").Story;
        Assert.Equal([c.PartPath, d.PartPath, e.PartPath], document.StoryPaths);
        Assert.Equal(["c", "d", "e"], document.Stories.Select(story => story.Text));
        Assert.Null(document.FindStory(a.Id));
        Assert.Null(document.FindStory(b.Id));
        Assert.Equal("d", document.FindStory(d.Id)!.Text);
        Assert.Equal("e", document.FindStory(e.Id)!.Text);

        // Every reference stays with its kind: no story among the spreads, nothing after the stories.
        var kinds = document.DesignMap.Elements().Where(element => element.Name.Namespace == IdmlNames.PackagingNamespace).Select(element => element.Name.LocalName);
        Assert.Equal(["Graphic", "Fonts", "Styles", "Preferences", "Tags", "MasterSpread", "Spread", "Spread", "BackingStory", "Story", "Story", "Story"], kinds);
    }

    [Fact]
    public void Stories_of_a_spec_are_listed_in_order_after_deletions_moves_and_imports()
    {
        const string Spec = """
            {"pages":[
              {"items":[{"type":"text","name":"a","x":0,"y":0,"width":50,"height":20,"text":"a"},{"type":"text","x":0,"y":30,"width":50,"height":20,"text":"b"}]},
              {"items":[{"type":"text","x":0,"y":0,"width":50,"height":20,"continueFrom":"a"},{"type":"text","x":0,"y":30,"width":50,"height":20,"text":"c"}]}]}
            """;
        void Check(IdmlDocument document, params string[] texts)
        {
            Assert.Equal(texts, document.Stories.Select(story => story.Text));
            // A blank document's list starts with its backing story.
            Assert.Equal(document.Stories.Select(story => story.Id), document.DesignMap.Attribute("StoryList")!.Value.Split(' ').Skip(1));
            Assert.All(document.Stories, story => Assert.Same(story.Element, document.FindStory(story.Id)!.Element));
        }
        using var document = IdmlJson.CreateDocument(Spec);
        Check(document, "a", "b", "c");

        document.Pages[0].PageItems.OfType<TextFrame>().Single(frame => frame.Story.Text == "b").Remove();
        Check(document, "a", "c");
        document.MovePage(1, 0);
        IdmlJson.Apply(document, Spec);
        Check(document, "a", "c", "a", "b", "c");

        using var source = IdmlJson.CreateDocument(Spec);
        document.ImportPages(source, 1);
        Check(document, "a", "c", "a", "b", "c", "a", "c");
        document.DeletePage(3);
        document.Pages[0].AddText(new Rect(0, 60, 50, 20), "d");
        Check(document, "a", "c", "a", "b", "a", "c", "d");

        // Kept without a list to add to: the ids start one, as before.
        document.DesignMap.Attribute("StoryList")!.Remove();
        IdmlJson.Apply(document, Spec);
        Assert.Equal(string.Join(' ', document.Stories.Skip(7).Select(story => story.Id)), document.DesignMap.Attribute("StoryList")!.Value);
    }

    /// <summary>
    /// The work for a document grows with its size, not with its square: four times the pages allocate about four times
    /// the memory (more than ten times when each new story read all the others). Memory rather than time, which
    /// depends on the machine.
    /// </summary>
    [Fact]
    public void Creating_a_document_allocates_in_proportion_to_its_pages()
    {
        static long Allocated(int pages)
        {
            var spec = new DocumentSpec
            {
                Pages = [.. Enumerable.Range(0, pages).Select(_ => new PageSpec
                {
                    Items = [.. Enumerable.Range(0, 40).Select(i => new ItemSpec { Type = "text", X = 10, Y = 10 + (i * 15), Width = 200, Height = 14, Text = "Text", Layer = "Text" })],
                })],
            };
            var before = GC.GetAllocatedBytesForCurrentThread();
            using var document = IdmlJson.CreateDocument(spec);
            Assert.Equal(pages * 40, document.Stories.Count);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Allocated(2);

        var ratio = (double)Allocated(60) / Allocated(15);

        Assert.InRange(ratio, 2, 6);
    }

    private static IEnumerable<XElement> References(IdmlDocument document) => document.DesignMap.Elements(IdmlNames.PackagingNamespace + "Story");
}
