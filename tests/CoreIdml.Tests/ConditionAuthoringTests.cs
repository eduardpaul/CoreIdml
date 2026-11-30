using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Json;
using CoreIdml.Xml;

namespace CoreIdml.Tests;

/// <summary>
/// Authoring conditional text. The fixture has the shapes InDesign 20 wrote in doc-samples 11-long-conditional-text
/// (the sample's five stories with other words): Condition and ConditionSet elements, AppliedConditions in designmap
/// order, and HiddenText at the end of the run before it (a span mid-sentence keeps the spaces on both sides; the
/// middle of three spans; the end of a story), or after a paragraph break at the start of the run after it, with an
/// empty [Basic Paragraph] when the hidden text ends with a paragraph break. The sample-based check is
/// CoreIdml.Pdf.Tests' ConditionAuthoringSampleTests.
/// </summary>
public sealed class ConditionAuthoringTests
{
    private const string Body = "ParagraphStyle/Body";

    private static XElement Paragraph(string style, params object[] content) =>
        new("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", style), content);

    private static XElement Run(string? conditions, params object[] content) =>
        new("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle),
            conditions is null ? null : new XAttribute("AppliedConditions", conditions), content);

    private static XElement Text(string text) => new("Content", text);

    private static XElement Hidden(params XElement[] paragraphs) => new("HiddenText", paragraphs);

    /// <summary>The sample's five stories, as InDesign wrote them (Draft and Online hidden), with other words.</summary>
    private static XElement[] Stories() =>
    [
        // p1: a hidden span mid-sentence; the runs around it are alike, so one run holds both and the spaces stay.
        Paragraph(Body,
            Run(null, Text("The carriage went to town ")),
            Run("Condition/Print", Text("[print: by the road]")),
            Run(null, Text(" "), Hidden(Paragraph(Body, Run("Condition/Online", Text("[online: by the river]")))), Text(" and came back."))),
        // p2: the middle of three spans.
        Paragraph(Body,
            Run("Condition/Print", Text("One.")),
            Run(null, Text(" "), Hidden(Paragraph(Body, Run("Condition/Online", Text("Two hidden.")))), Text(" ")),
            Run("Condition/Editor", Text("Three."))),
        // p3: a whole paragraph with its break, then InDesign's empty [Basic Paragraph].
        Paragraph(Body,
            Run(null, Text("First paragraph."), new XElement("Br"),
                Hidden(
                    Paragraph(Body, Run("Condition/Draft", Text("Draft paragraph."), new XElement("Br"))),
                    Paragraph(IdmlNames.BasicParagraphStyle, Run(null))),
                Text("Last paragraph."))),
        // p4: two conditions, one visible: shown.
        Paragraph(Body,
            Run(null, Text("A: ")),
            Run("Condition/Online Condition/Print", Text("pair one")),
            Run(null, Text(" then B: ")),
            Run("Condition/Editor Condition/Print", Text("pair two")),
            Run(null, Text(" end."))),
        // p5: hidden text at the end of the story.
        Paragraph(Body,
            Run(null, Text("Print: ")),
            Run("Condition/Print", Text("print words.")),
            Run(null, Text(" Web: "), Hidden(Paragraph(Body, Run("Condition/Online", Text("web words.")))))),
    ];

    private static XElement ConditionElement(string name, string method, string color, bool visible) =>
        new("Condition", new XAttribute("Self", $"Condition/{name}"), new XAttribute("Name", name), new XAttribute("IndicatorMethod", method),
            new XAttribute("UnderlineIndicatorAppearance", "Wavy"), new XAttribute("Visible", visible ? "true" : "false"),
            new XElement("Properties", new XElement("IndicatorColor", new XAttribute("type", "enumeration"), color)));

    private static XElement SetElement(string name, params (string Condition, bool Visible)[] pairs) =>
        new("ConditionSet", new XAttribute("Self", $"ConditionSet/{name}"), new XAttribute("Name", name),
            new XElement("Properties", new XElement("SetConditions", pairs.Select(pair =>
                new XElement("VisibilityPair", new XAttribute("Condition", $"Condition/{pair.Condition}"), new XAttribute("Visibility", pair.Visible ? "true" : "false"))))));

    /// <summary>The designmap elements as InDesign wrote them in the sample.</summary>
    private static XElement[] Definitions() =>
    [
        ConditionElement("Draft", "UseUnderline", "Gray", false),
        ConditionElement("Editor", "UseHighlight", "Green", true),
        ConditionElement("Online", "UseHighlight", "Red", false),
        ConditionElement("Print", "UseHighlight", "Blue", true),
        SetElement("Print Set", ("Draft", false), ("Editor", true), ("Online", false), ("Print", true)),
        SetElement("Web Set", ("Draft", false), ("Editor", true), ("Online", true), ("Print", false)),
    ];

    /// <summary>A document holding the fixture stories (and, with <paramref name="conditions"/>, the sample's definitions).</summary>
    private static (IdmlDocument Document, List<Story> Stories) Fixture(bool conditions = true)
    {
        var document = IdmlDocument.Create();
        document.Styles.AddParagraphStyle("Body", new ParagraphFormat { PointSize = 10 });
        var stories = new List<Story>();
        foreach (var (paragraph, i) in Stories().Select((paragraph, i) => (paragraph, i)))
        {
            var story = document.Pages[0].AddText(new Rect(0, i * 60, 300, 50), "x").Story;
            story.Element.Elements("ParagraphStyleRange").Remove();
            story.Element.Add(paragraph);
            stories.Add(story);
        }
        if (conditions)
        {
            document.DesignMap.Elements().First(element => element.Name.LocalName == "Preferences").AddBeforeSelf(Definitions());
        }
        return (document, stories);
    }

    private static string Canonical(XElement element)
    {
        var copy = new XElement(element);
        foreach (var text in copy.DescendantNodesAndSelf().OfType<XText>()
            .Where(text => text.Parent is { } parent && parent.Name.LocalName != "Content" && parent.HasElements && string.IsNullOrWhiteSpace(text.Value)).ToList())
        {
            text.Remove();
        }
        foreach (var each in copy.DescendantsAndSelf())
        {
            each.ReplaceAttributes(each.Attributes().OrderBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal).ToList());
        }
        return copy.ToString(SaveOptions.DisableFormatting);
    }

    private static List<string> Xml(IEnumerable<Story> stories) => [.. stories.Select(story => Canonical(story.Element.Element("ParagraphStyleRange")!.Parent!))];

    private static List<string> Expected(IdmlDocument document, List<Story> stories) => Xml(stories);

    private static string Definitions(IdmlDocument document) =>
        string.Concat(document.DesignMap.Elements().Where(element => element.Name.LocalName is "Condition" or "ConditionSet").Select(Canonical));

    /// <summary>Removes every condition, keeping the text; checks it is all there, unconditional.</summary>
    private static void Strip(IdmlDocument document)
    {
        foreach (var set in document.Conditions.Sets)
        {
            document.Conditions.DeleteSet(set.Name);
        }
        foreach (var condition in document.Conditions.All)
        {
            document.Conditions.Delete(condition.Name, deleteText: false);
        }
    }

    /// <summary>Marks the fixture's text as InDesign had it, with the public API (finds and a paragraph index).</summary>
    private static void Author(IdmlDocument document, List<Story> stories)
    {
        var catalog = document.Conditions;
        catalog.Define("Print", new ConditionOptions { Indicator = ConditionIndicator.Highlight, IndicatorColor = "Blue" });
        catalog.Define("Online", new ConditionOptions { Indicator = ConditionIndicator.Highlight, IndicatorColor = "Red" });
        catalog.Define("Editor", new ConditionOptions { Indicator = ConditionIndicator.Highlight, IndicatorColor = "Green" });
        catalog.Define("Draft", new ConditionOptions { Indicator = ConditionIndicator.Underline, IndicatorColor = "Gray", Underline = ConditionUnderline.Wavy });

        Assert.Equal(1, stories[0].ApplyConditions(TextTarget.Text("[print: by the road]"), ["Print"]));
        Assert.Equal(1, stories[0].ApplyConditions(TextTarget.Text("[online: by the river]"), ["Online"]));
        Assert.Equal(1, stories[1].ApplyConditions(TextTarget.Text("One."), ["Print"]));
        Assert.Equal(1, stories[1].ApplyConditions(TextTarget.Text("Two hidden."), ["Online"]));
        Assert.Equal(1, stories[1].ApplyConditions(TextTarget.Text("Three."), ["Editor"]));
        Assert.Equal(1, stories[2].ApplyConditions(TextTarget.Paragraph(1), ["Draft"]));
        // Applied one at a time, in the other order: the run lists them in designmap order all the same.
        Assert.Equal(1, stories[3].ApplyConditions(TextTarget.Text("pair two"), ["Print"]));
        Assert.Equal(1, stories[3].ApplyConditions(TextTarget.Text("pair two"), ["Editor"]));
        Assert.Equal(1, stories[3].ApplyConditions(TextTarget.Text("pair one"), ["Print", "Online"]));
        Assert.Equal(1, stories[4].ApplyConditions(TextTarget.Text("print words."), ["Print"]));
        Assert.Equal(1, stories[4].ApplyConditions(TextTarget.Text("web words."), ["Online"]));

        catalog.DefineSet("Print Set", ["Print", "Editor"]);
        catalog.DefineSet("Web Set", ["Online", "Editor"]);
        catalog.SetVisible(["Draft", "Online"], false);
    }

    [Fact]
    public void Stripped_and_authored_again_the_stories_are_as_InDesign_writes_them()
    {
        var (document, stories) = Fixture();
        using var owned = document;
        var expected = Expected(document, stories);
        var definitions = Definitions(document);

        Strip(document);
        Assert.Empty(document.DesignMap.Elements("Condition"));
        Assert.Equal(
            ["The carriage went to town [print: by the road] [online: by the river] and came back.", "One. Two hidden. Three.",
                "First paragraph.\nDraft paragraph.\nLast paragraph.", "A: pair one then B: pair two end.", "Print: print words. Web: web words."],
            stories.Select(story => story.Text));
        // Without conditions, each paragraph range is one run: the split ranges merged back.
        Assert.All(stories, story => Assert.Single(story.Element.Descendants("CharacterStyleRange")));

        Author(document, stories);

        Assert.Equal(expected, Xml(stories));
        Assert.Equal(definitions, Definitions(document));
    }

    [Fact]
    public void Showing_puts_the_text_back_at_its_place_and_hiding_again_restores_InDesigns_form()
    {
        var (document, stories) = Fixture();
        using var owned = document;
        var expected = Expected(document, stories);

        document.Conditions.SetVisible(["Online", "Draft"], true);

        Assert.All(stories, story => Assert.Empty(story.Element.Descendants("HiddenText")));
        // The span is its own run between the alike runs that held it; the paragraph is back with its break.
        Assert.Equal(Canonical(new XElement("Story", Paragraph(Body,
            Run(null, Text("The carriage went to town ")),
            Run("Condition/Print", Text("[print: by the road]")),
            Run(null, Text(" ")),
            Run("Condition/Online", Text("[online: by the river]")),
            Run(null, Text(" and came back."))))), Canonical(new XElement("Story", stories[0].Element.Elements("ParagraphStyleRange"))));
        Assert.Equal(Canonical(new XElement("Story", Paragraph(Body,
            Run(null, Text("First paragraph."), new XElement("Br")),
            Run("Condition/Draft", Text("Draft paragraph."), new XElement("Br")),
            Run(null, Text("Last paragraph."))))), Canonical(new XElement("Story", stories[2].Element.Elements("ParagraphStyleRange"))));
        Assert.Equal("First paragraph.\nDraft paragraph.\nLast paragraph.", stories[2].Text);

        document.Conditions.SetVisible(["Online", "Draft"], false);
        Assert.Equal(expected, Xml(stories));
    }

    [Fact]
    public void Text_with_one_visible_condition_is_shown_and_hidden_once_all_are_hidden()
    {
        var (document, stories) = Fixture();
        using var owned = document;

        // "pair one" has Online (hidden) and Print (visible): shown. Hiding Print hides it, and the Print runs elsewhere;
        // "pair two" keeps Editor, visible.
        Assert.Equal("A: pair one then B: pair two end.", stories[3].Text);
        document.Conditions.SetVisible(["Print"], false);

        Assert.Equal("A:  then B: pair two end.", stories[3].Text);
        var hidden = Assert.Single(stories[3].Element.Descendants("HiddenText"));
        Assert.Equal("Condition/Online Condition/Print", hidden.Descendants("CharacterStyleRange").Single().Attribute("AppliedConditions")!.Value);
        // p2: Print's "One." opens the story, so it starts the run after it.
        Assert.Equal("  Three.", stories[1].Text);
        Assert.Equal("HiddenText", stories[1].Element.Descendants("CharacterStyleRange").First().Elements().First().Name.LocalName);
        // Two hidden runs side by side ("One." and " " Online's "Two hidden.") are not: the space between them shows.
        Assert.Equal(2, stories[1].Element.Descendants("HiddenText").Count());
    }

    [Fact]
    public void Deleting_a_condition_in_use_needs_a_choice_for_its_text()
    {
        var (document, stories) = Fixture();
        using var owned = document;

        var error = Assert.Throws<IdmlException>(() => document.Conditions.Delete("Online"));
        Assert.Contains("applied to 4 run(s)", error.Message, StringComparison.Ordinal);
        Assert.NotNull(document.Conditions.Find("Online"));

        // Kept: unconditional and shown, except "pair one", which keeps Print.
        Assert.Equal(4, document.Conditions.Delete("Online", deleteText: false));
        Assert.Equal("The carriage went to town [print: by the road] [online: by the river] and came back.", stories[0].Text);
        Assert.Equal("Condition/Print", stories[3].Element.Descendants("CharacterStyleRange").ElementAt(1).Attribute("AppliedConditions")!.Value);
        Assert.DoesNotContain(document.DesignMap.Descendants("VisibilityPair"), pair => pair.Attribute("Condition")!.Value == "Condition/Online");

        // Deleted: the hidden Draft paragraph goes, with its break.
        Assert.Equal(1, document.Conditions.Delete("Draft", deleteText: true));
        Assert.Equal("First paragraph.\nLast paragraph.", stories[2].Text);
        Assert.Empty(stories[2].Element.Descendants("HiddenText"));
        Assert.Equal(["First paragraph.", "Last paragraph."], stories[2].ContentRuns.Select(run => run.Text));

        Assert.Equal(0, document.Conditions.Delete(document.Conditions.Define("Unused").Name));
    }

    [Fact]
    public void Renaming_a_condition_renames_it_in_runs_hidden_ones_included_and_in_sets()
    {
        var (document, stories) = Fixture();
        using var owned = document;

        document.Conditions.Rename("Online", "Web");

        Assert.Equal(["Draft", "Editor", "Print", "Web"], document.Conditions.All.Select(condition => condition.Name));
        Assert.Equal("Condition/Web", stories[0].Element.Descendants("HiddenText").Single().Descendants("CharacterStyleRange").Single().Attribute("AppliedConditions")!.Value);
        // Runs list conditions in designmap order: Print now comes before Web.
        Assert.Equal("Condition/Print Condition/Web", stories[3].Element.Descendants("CharacterStyleRange").ElementAt(1).Attribute("AppliedConditions")!.Value);
        Assert.Equal(["Condition/Draft", "Condition/Editor", "Condition/Print", "Condition/Web"],
            document.Conditions.FindSet("Web Set")!.Element.Descendants("VisibilityPair").Select(pair => pair.Attribute("Condition")!.Value));
        Assert.True(document.Conditions.FindSet("Web Set")!.Visibility["Web"]);
        Assert.Throws<IdmlException>(() => document.Conditions.Rename("Web", "Print"));
        Assert.Throws<IdmlException>(() => document.Conditions.Rename("Web", "Two words"));
    }

    [Fact]
    public void A_new_condition_is_written_as_InDesign_writes_one()
    {
        using var document = IdmlDocument.Create();

        document.Conditions.Define("Print");
        document.Conditions.Define("Draft", new ConditionOptions { Visible = false, Indicator = ConditionIndicator.Highlight, IndicatorColor = "dark green", Underline = ConditionUnderline.Dashed });
        document.Conditions.Define("Web");

        // Alphabetical, before the preferences; every attribute InDesign writes, the colour as a UI colour enumeration.
        var conditions = document.DesignMap.Elements("Condition").ToList();
        Assert.Equal(["Draft", "Print", "Web"], conditions.Select(condition => condition.Attribute("Name")!.Value));
        Assert.Equal("Preferences", conditions[^1].ElementsAfterSelf().First().Name.LocalName);
        // Defaults: underline, wavy, visible, the first UI colour no condition uses.
        Assert.Equal(Canonical(ConditionElement("Print", "UseUnderline", "LightBlue", true)), Canonical(conditions[1]));
        Assert.Equal("Red", document.Conditions.Find("Web")!.IndicatorColor);
        Assert.Equal("""<Condition IndicatorMethod="UseHighlight" Name="Draft" Self="Condition/Draft" UnderlineIndicatorAppearance="Dashed" Visible="false"><Properties><IndicatorColor type="enumeration">DarkGreen</IndicatorColor></Properties></Condition>""",
            Canonical(conditions[0]));
        Assert.Throws<IdmlException>(() => document.Conditions.Define("Print Only"));
        Assert.Throws<IdmlException>(() => document.Conditions.Define("X", new ConditionOptions { IndicatorColor = "Mauve" }));
        Assert.Throws<IdmlException>(() => document.Conditions.Define(" "));

        // Changing one changes only what is given.
        document.Conditions.Define("Print", new ConditionOptions { IndicatorColor = "Blue" });
        Assert.Equal(("Blue", ConditionIndicator.Underline, true), (document.Conditions.Find("print")!.IndicatorColor, document.Conditions.Find("Print")!.Indicator, document.Conditions.Find("Print")!.Visible));
    }

    [Fact]
    public void Applying_a_set_sets_each_conditions_visibility_and_makes_it_active()
    {
        var (document, stories) = Fixture();
        using var owned = document;

        document.Conditions.ApplySet("Web Set");

        Assert.Equal([false, true, true, false], document.Conditions.All.Select(condition => condition.Visible));
        Assert.Equal("Web Set", document.Conditions.ActiveSet?.Name);
        Assert.Equal("ConditionSet/Web Set", document.DesignMap.Element("ConditionalTextPreference")!.Attribute("ActiveConditionSet")!.Value);
        Assert.Equal("Print:  Web: web words.", stories[4].Text);
        Assert.Equal("The carriage went to town  [online: by the river] and came back.", stories[0].Text);

        // A set made now records the current visibility; redefining one replaces its pairs.
        var current = document.Conditions.DefineSet("Now");
        Assert.Equal(new Dictionary<string, bool> { ["Draft"] = false, ["Editor"] = true, ["Online"] = true, ["Print"] = false }, current.Visibility);
        document.Conditions.DefineSet("Now", ["Draft"]);
        Assert.Equal([true, false, false, false], document.Conditions.FindSet("Now")!.Visibility.Values);
        Assert.Equal(["Print Set", "Web Set", "Now"], document.Conditions.Sets.Select(set => set.Name));

        document.Conditions.DeleteSet("Web Set");
        Assert.Null(document.Conditions.ActiveSet);
        Assert.Equal("n", document.DesignMap.Element("ConditionalTextPreference")!.Attribute("ActiveConditionSet")!.Value);
    }

    [Fact]
    public void Applying_to_a_run_splits_only_where_needed_and_keeps_its_formatting()
    {
        using var document = IdmlDocument.Create();
        var story = document.Pages[0].AddText(new Rect(0, 0, 300, 100), "Alpha beta gamma").Story;
        var run = story.Element.Descendants("CharacterStyleRange").Single();
        run.SetAttributeValue("FontStyle", "Bold");
        document.Conditions.Define("Print");

        Assert.Equal(1, story.ApplyConditions(TextTarget.Text("beta"), ["Print"]));

        var runs = story.Element.Descendants("CharacterStyleRange").ToList();
        Assert.Equal(["Alpha ", "beta", " gamma"], runs.Select(range => range.Value));
        Assert.All(runs, range => Assert.Equal("Bold", range.Attribute("FontStyle")?.Value));
        Assert.Equal([null, "Condition/Print", null], runs.Select(range => range.Attribute("AppliedConditions")?.Value));

        // By run index: the whole Content element; again: nothing changes.
        Assert.Equal(1, story.ApplyConditions(TextTarget.Run(1), ["Print"]));
        Assert.Equal(3, story.Element.Descendants("CharacterStyleRange").Count());
        // Removed again, the runs merge back into one.
        Assert.Equal(1, story.RemoveConditions(TextTarget.Run(1)));
        Assert.Equal("Alpha beta gamma", Assert.Single(story.Element.Descendants("CharacterStyleRange")).Value);
        Assert.Equal(0, story.ApplyConditions(TextTarget.Text("delta"), ["Print"]));
        Assert.Throws<IdmlException>(() => story.ApplyConditions(TextTarget.Text("beta"), ["Online"]));
        Assert.Throws<IdmlException>(() => story.ApplyConditions(TextTarget.Paragraph(3), ["Print"]));
        Assert.Throws<IdmlException>(() => story.ApplyConditions(new TextTarget { RunIndex = 0, Find = "x" }, ["Print"]));
    }

    [Fact]
    public void Removing_one_condition_shows_text_whose_other_condition_is_visible()
    {
        var (document, stories) = Fixture();
        using var owned = document;
        stories[0].ApplyConditions(TextTarget.Text("[print: by the road]"), ["Online"]);
        Assert.Equal("The carriage went to town [print: by the road]  and came back.", stories[0].Text);

        document.Conditions.SetVisible(["Print"], false);
        Assert.Equal("The carriage went to town   and came back.", stories[0].Text);
        // The two hidden spans are not side by side (a space between): two HiddenText elements in one run.
        Assert.Equal(2, stories[0].Element.Descendants("HiddenText").Count());

        // Hidden runs are addressed by run index too (idml_get_story lists them with hidden: true).
        var hiddenRun = stories[0].ContentRuns.Single(run => run.Text == "[print: by the road]");
        Assert.True(hiddenRun.IsHidden);
        Assert.Equal(1, stories[0].RemoveConditions(TextTarget.Run(hiddenRun.Index), ["Print"]));
        Assert.Equal("The carriage went to town   and came back.", stories[0].Text);
        document.Conditions.SetVisible(["Online"], true);
        Assert.Equal("The carriage went to town [print: by the road] [online: by the river] and came back.", stories[0].Text);
        Assert.Equal(["Online"], stories[0].ContentRuns.Single(run => run.Text == "[print: by the road]").Conditions);
    }

    [Fact]
    public void A_hidden_paragraph_with_its_own_style_keeps_it_in_the_hidden_text()
    {
        using var document = IdmlDocument.Create();
        var heading = document.Styles.AddParagraphStyle("Heading", new ParagraphFormat { PointSize = 14 });
        var story = document.Pages[0].AddText(new Rect(0, 0, 300, 100), "Intro").Story;
        story.AddParagraph("Note for editors", heading);
        story.AddParagraph("Body text");
        document.Conditions.Define("Editor", new ConditionOptions { Visible = false });

        story.ApplyConditions(TextTarget.Paragraph(1), ["Editor"]);

        Assert.Equal("Intro\nBody text", story.Text);
        var hidden = Assert.Single(story.Element.Descendants("HiddenText"));
        Assert.Equal([heading.Reference, IdmlNames.BasicParagraphStyle], hidden.Elements("ParagraphStyleRange").Select(range => range.Attribute("AppliedParagraphStyle")!.Value));
        // From memory: after a paragraph break, it opens the next paragraph's run.
        Assert.Equal("Body text", hidden.ElementsAfterSelf("Content").Single().Value);

        document.Conditions.SetVisible(["Editor"], true);
        Assert.Equal("Intro\nNote for editors\nBody text", story.Text);
        Assert.Equal([IdmlNames.BasicParagraphStyle, heading.Reference, IdmlNames.BasicParagraphStyle],
            story.Element.Elements("ParagraphStyleRange").Select(range => range.Attribute("AppliedParagraphStyle")!.Value));
    }

    [Fact]
    public void An_anchored_table_in_hidden_text_moves_with_it()
    {
        using var document = IdmlDocument.Create();
        var story = document.Pages[0].AddText(new Rect(0, 0, 300, 200), "Before").Story;
        story.AddTable(2, 2);
        story.AddParagraph("After");
        document.Conditions.Define("Draft");

        // The table's paragraph: its anchor and break.
        story.ApplyConditions(TextTarget.Paragraph(1), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);

        var hidden = Assert.Single(story.Element.Descendants("HiddenText"));
        Assert.Single(hidden.Descendants("Table"));
        Assert.Equal("Before\nAfter", story.Text);
        document.Conditions.SetVisible(["Draft"], true);
        Assert.Empty(story.Element.Descendants("HiddenText"));
        Assert.Single(story.Element.Descendants("Table"));
    }

    [Fact]
    public void Saved_and_reopened_the_document_keeps_the_hidden_text()
    {
        var (document, stories) = Fixture();
        using var owned = document;
        document.Conditions.SetVisible(["Online", "Draft"], true);
        document.Conditions.SetVisible(["Online", "Draft"], false);

        using var reopened = IdmlDocument.Open(document.ToArray());

        Assert.Equal(Xml(stories), Xml(reopened.Stories.Where(story => stories.Any(original => original.Id == story.Id))));
        Assert.DoesNotContain(IdmlValidator.Validate(reopened).Issues, issue => issue.Severity == IssueSeverity.Error);
    }
    private const string ConditionalSpec = """
        { "conditions": [ { "name": "Print", "indicator": "highlight", "indicatorColor": "Blue" },
                          { "name": "Online", "visible": false, "indicator": "highlight", "indicatorColor": "Red" },
                          { "name": "Draft", "visible": false } ],
          "paragraphStyles": [ { "name": "Body", "size": 10 } ],
          "pages": [ { "items": [ { "type": "text", "x": 36, "y": 36, "width": 300, "height": 200, "paragraphs": [
            { "style": "Body", "runs": [ { "text": "Mrs. Smith went " }, { "text": "by carriage", "conditions": [ "Print" ] }, { "text": " " },
                                       { "text": "through the website", "conditions": [ "Online" ] }, { "text": " to town." } ] },
            { "style": "Body", "text": "A draft paragraph.", "conditions": [ "Draft" ] },
            { "style": "Body", "runs": [ { "text": "Last " }, { "text": "words.", "conditions": [ "Online", "Print" ] } ] } ] } ] } ] }
        """;

    [Fact]
    public void A_spec_defines_conditions_and_puts_them_on_runs_and_paragraphs_as_InDesign_writes_them()
    {
        Assert.Empty(IdmlJson.CheckSpec(ConditionalSpec));
        using var document = IdmlJson.CreateDocument(ConditionalSpec);
        var story = document.Pages[0].PageItems.OfType<TextFrame>().Single().Story;

        Assert.Equal(["Draft", "Online", "Print"], document.Conditions.All.Select(condition => condition.Name));
        Assert.Equal("Mrs. Smith went by carriage  to town.\nLast words.", story.Text);
        // The hidden span in the run before it (spaces kept), the hidden paragraph after the break with InDesign's empty
        // last paragraph, and a run with Print and Online, listed in designmap order, shown.
        Assert.Equal(Canonical(new XElement("Story", Paragraph(Body,
            Run(null, Text("Mrs. Smith went ")),
            Run("Condition/Print", Text("by carriage")),
            Run(null, Text(" "), Hidden(Paragraph(Body, Run("Condition/Online", Text("through the website")))), Text(" to town."), new XElement("Br"),
                Hidden(Paragraph(Body, Run("Condition/Draft", Text("A draft paragraph."), new XElement("Br"))), Paragraph(IdmlNames.BasicParagraphStyle, Run(null))),
                Text("Last ")),
            Run("Condition/Online Condition/Print", Text("words."))))),
            Canonical(new XElement("Story", story.Element.Elements("ParagraphStyleRange"))));

        // idml_apply adds to a document that has the conditions already; a run's condition stays off its paragraph break.
        IdmlJson.Apply(document, """
            { "pages": [ { "items": [ { "type": "text", "x": 36, "y": 300, "width": 300, "height": 100, "paragraphs": [
              { "runs": [ { "text": "Web only", "conditions": [ "Online" ] } ] }, { "text": "Shown." } ] } ] } ] }
            """);
        // An empty conditional run or paragraph has no text to mark: nothing happens.
        IdmlJson.Apply(document, """{ "pages": [ { "items": [ { "type": "text", "x": 0, "y": 0, "width": 99, "height": 99, "paragraphs": [ { "conditions": [ "Draft" ], "runs": [ { "text": "", "conditions": [ "Print" ] } ] } ] } ] } ] }""");
        Assert.DoesNotContain(document.Pages[2].PageItems.OfType<TextFrame>().Single().Story.Element.Descendants("CharacterStyleRange"), run => run.Attribute("AppliedConditions") is not null);
        var added = document.Pages[1].PageItems.OfType<TextFrame>().Single().Story;
        Assert.Equal("\nShown.", added.Text);
        Assert.Equal("Br", added.Element.Descendants("HiddenText").Single().ElementsAfterSelf().First().Name.LocalName);
    }

    [Fact]
    public void A_spec_names_its_condition_mistakes()
    {
        var error = Assert.Throws<IdmlException>(() => IdmlJson.CreateDocument("""
            { "conditions": [ { "name": "Print Only" }, { "name": "Web", "indicator": "glow", "indicatorColor": "Mauve", "underlineStyle": "zigzag" } ],
              "pages": [ { "items": [ { "type": "text", "x": 0, "y": 0, "width": 100, "height": 100,
                "paragraphs": [ { "conditions": [ "Draft" ], "runs": [ { "text": "x", "conditions": [ "Web", "Nope" ] } ] } ] } ] } ] }
            """));
        Assert.Contains("conditions[0]: Condition name 'Print Only' has a space", error.Message, StringComparison.Ordinal);
        Assert.Contains("conditions[1]: Unknown indicator 'glow'", error.Message, StringComparison.Ordinal);
        Assert.Contains("Unknown underlineStyle 'zigzag'", error.Message, StringComparison.Ordinal);
        Assert.Contains("Unknown indicatorColor 'Mauve'", error.Message, StringComparison.Ordinal);
        Assert.Contains("paragraphs[0]: conditions: no condition 'Draft'", error.Message, StringComparison.Ordinal);
        Assert.Contains("runs[0]: conditions: no condition 'Nope'", error.Message, StringComparison.Ordinal);
        var warnings = IdmlJson.CheckSpec("""{ "conditions": [ { "name": "A", "visibility": false } ], "pages": [ { "items": [ { "type": "text", "x": 0, "y": 0, "width": 9, "height": 9, "paragraphs": [ { "runs": [ { "text": "x", "condition": [ "A" ] } ] } ] } ] } ] }""");
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("conditions[0]: unknown field 'visibility'", warnings[0], StringComparison.Ordinal);
        Assert.StartsWith("pages[0].items[0].paragraphs[0].runs[0]: unknown field 'condition'", warnings[1], StringComparison.Ordinal);
        Assert.Contains("'conditions'", warnings[1], StringComparison.Ordinal);
    }
}
