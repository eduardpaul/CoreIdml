using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Json;
using UglyToad.PdfPig;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Hyperlinks, cross-references and anchors together with conditional text. No sample has both, so the behaviour is
/// chosen (from memory of InDesign where it is known, else the safe choice) and checked here: nothing crashes, no text is
/// lost or doubled, the document validates, saves, reopens and exports, and hiding then showing gives the XML back.
/// </summary>
public sealed partial class HyperlinkTests
{
    private static (IdmlDocument Document, Story Text, Story Headings) Conditional()
    {
        var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792), PageCount = 2 });
        var text = document.Pages[0].AddText(new Rect(36, 36, 400, 200), "Visit our website for details today.\nSecond paragraph here.").Story;
        var headings = document.Pages[1].AddText(new Rect(36, 36, 400, 200), "The Ball\nBody text.").Story;
        document.Conditions.Define("Draft");
        return (document, text, headings);
    }

    private static bool IsHidden(XElement element) => element.Ancestors("HiddenText").Any();

    private static string StoryXml(Story story) => story.Element.ToString(SaveOptions.DisableFormatting);

    /// <summary>Every Content of every story, hidden text included: what must never be lost or doubled.</summary>
    private static string AllText(IdmlDocument document) =>
        string.Join("|", document.Stories.Select(story => string.Concat(story.Element.Descendants("Content").Select(content => content.Value))));

    /// <summary>Validates, saves and reopens (keeping every character), exports; returns the reopened document's PDF.</summary>
    private static PdfDocument Sound(IdmlDocument document)
    {
        Assert.Empty(IdmlValidator.Validate(document).Issues);
        var reopened = IdmlDocument.Open(document.ToArray());
        Assert.Equal(AllText(document), AllText(reopened));
        Assert.Equal(document.Stories.Select(story => story.Text), reopened.Stories.Select(story => story.Text));
        return PdfDocument.Open(TestSupport.Export(reopened, Options()));
    }

    [Fact]
    public void A_condition_on_a_whole_hyperlink_hides_it_with_its_text_and_showing_gives_it_back()
    {
        var (document, text, _) = Conditional();
        using var _ = document;
        document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        var before = StoryXml(text);
        var all = AllText(document);

        text.ApplyConditions(TextTarget.Text("our website"), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);

        // The source moves into HiddenText whole (the run is split around it); the hyperlink stays, with no annotation.
        var source = text.Element.Descendants("HyperlinkTextSource").Single();
        Assert.True(IsHidden(source));
        Assert.StartsWith("Visit  for details", text.Text, StringComparison.Ordinal);
        Assert.Equal(all, AllText(document));
        using (var pdf = Sound(document))
        {
            Assert.Empty(Links(pdf, 1));
        }

        document.Conditions.SetVisible(["Draft"], true);
        text.RemoveConditions(TextTarget.Text("our website"));
        Assert.Equal(before, StoryXml(text));
        using (var pdf = Sound(document))
        {
            Assert.Equal(Url, Assert.Single(Links(pdf, 1)).Uri);
        }
    }

    [Fact]
    public void A_condition_on_a_whole_cross_reference_hides_it_and_part_of_a_source_is_refused()
    {
        var (document, text, headings) = Conditional();
        using var _ = document;
        var anchor = document.Hyperlinks.AddAnchor(headings.ParagraphRange(0), "Ball", paragraph: true);
        document.Hyperlinks.AddCrossReference(text.FindRange("details"), anchor, "Full Paragraph");
        document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        var before = StoryXml(text);

        // Part of a hyperlink's or cross-reference's text: refused, nothing changed.
        Assert.Throws<IdmlException>(() => text.ApplyConditions(TextTarget.Text("website"), ["Draft"]));
        Assert.Throws<IdmlException>(() => text.ApplyConditions(TextTarget.Text("Ball"), ["Draft"]));
        Assert.Equal(before, StoryXml(text));

        text.ApplyConditions(TextTarget.Text("“The Ball”"), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);
        Assert.Contains("for  today.", text.Text, StringComparison.Ordinal);
        using (Sound(document))
        {
        }
        document.Conditions.SetVisible(["Draft"], true);
        Assert.Contains("for “The Ball” today.", text.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_paragraph_or_text_holding_links_and_anchors_hides_and_shows_back()
    {
        var (document, text, _) = Conditional();
        using var _ = document;
        document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        document.Hyperlinks.AddAnchor(text.FindRange("details"), "Details");
        var before = StoryXml(text);
        var all = AllText(document);

        text.ApplyConditions(TextTarget.Paragraph(0), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);
        Assert.Equal("Second paragraph here.", text.Text);
        Assert.Equal(all, AllText(document));
        Assert.Equal(["Details"], document.Hyperlinks.Anchors.Select(anchor => anchor.Name));
        using (Sound(document))
        {
        }

        document.Conditions.SetVisible(["Draft"], true);
        text.RemoveConditions(TextTarget.Paragraph(0));
        Assert.Equal(before, StoryXml(text));
    }

    [Fact]
    public void Part_of_a_link_over_two_formats_hides_inside_it_and_shows_back_without_losing_its_runs()
    {
        // HiddenText in a run inside the source (not a paragraph range): the runs go back in place, as they came from
        // the same paragraph range.
        using var document = IdmlDocument.Create();
        var bold = document.Styles.AddCharacterStyle("Bold", new CharacterFormat { FontStyle = "Bold" });
        var frame = document.Pages[0].AddTextFrame(new Rect(36, 36, 400, 200));
        frame.Story.AddParagraph("Read ").AddText("the full", bold).AddText(" novel online.");
        document.Conditions.Define("Draft");
        document.Hyperlinks.Add(frame.Story.FindRange("Read the full novel"), HyperlinkTarget.Url(Url));
        frame.Story.ApplyConditions(TextTarget.Text("the full"), ["Draft"]);
        var shown = StoryXml(frame.Story);

        document.Conditions.SetVisible(["Draft"], false);
        Assert.Equal("Read  novel online.", frame.Story.Text);
        Assert.Equal("HyperlinkTextSource", frame.Story.Element.Descendants("HiddenText").Single().Ancestors().Skip(1).First().Name.LocalName);
        using (Sound(document))
        {
        }
        document.Conditions.SetVisible(["Draft"], true);

        Assert.Equal(shown, StoryXml(frame.Story));
        Assert.Equal("Bold", frame.Story.Element.Descendants("CharacterStyleRange").Single(run => run.Value == "the full").Attribute("AppliedCharacterStyle")!.Value[15..]);
    }

    [Fact]
    public void Links_next_to_hidden_text_work_and_links_across_it_are_refused()
    {
        var (document, text, _) = Conditional();
        using var _ = document;
        var original = StoryXml(text);
        text.ApplyConditions(TextTarget.Text("website "), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);

        // "our for" is shown as one text but holds hidden "website ": the source would hold the HiddenText.
        Assert.Throws<IdmlException>(() => document.Hyperlinks.Add(text.FindRange("our for"), HyperlinkTarget.Url(Url)));
        var link = document.Hyperlinks.Add(text.FindRange("our "), HyperlinkTarget.Url(Url));
        var after = document.Hyperlinks.Add(text.FindRange("for"), HyperlinkTarget.Url(Url), new HyperlinkOptions { Name = "For" });
        using (var pdf = Sound(document))
        {
            Assert.Equal(2, Links(pdf, 1).Count);
        }

        document.Conditions.SetVisible(["Draft"], true);
        Assert.StartsWith("Visit our website for details", text.Text, StringComparison.Ordinal);
        link.Remove();
        after.Remove();
        text.RemoveConditions(TextTarget.Text("website "));
        Assert.Equal(original, StoryXml(text));
    }

    [Fact]
    public void A_hyperlink_whose_text_is_hidden_can_be_removed_and_the_text_shows_again()
    {
        var (document, text, _) = Conditional();
        using var _ = document;
        var original = StoryXml(text);
        var link = document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        text.ApplyConditions(TextTarget.Paragraph(0), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);

        link.Remove();
        using (Sound(document))
        {
        }

        document.Conditions.SetVisible(["Draft"], true);
        text.RemoveConditions(TextTarget.Paragraph(0));
        Assert.Equal(original, StoryXml(text));
    }

    [Fact]
    public void Cross_references_quote_only_the_shown_text_and_refuse_hidden_anchors()
    {
        var (document, text, headings) = Conditional();
        using var _ = document;
        var ball = document.Hyperlinks.AddAnchor(headings.ParagraphRange(0), "Ball", paragraph: true);
        var body = document.Hyperlinks.AddAnchor(headings.ParagraphRange(1), "Body", paragraph: true);
        headings.ApplyConditions(TextTarget.Text("Ball"), ["Draft"]);
        document.Conditions.SetVisible(["Draft"], false);

        // "The Ball" with "Ball" hidden is shown as "The ": that is what is quoted (closing quote after the space).
        var xref = document.Hyperlinks.AddCrossReference(text.FindRange("details"), ball, "Full Paragraph");
        Assert.Equal("“The ”", xref.Text);

        // An anchor in hidden text: no cross-reference to it, and update leaves one made before as it is.
        var toBody = document.Hyperlinks.AddCrossReference(text.FindRange("today"), body, "Full Paragraph");
        headings.ApplyConditions(TextTarget.Paragraph(1), ["Draft"]);
        Assert.Throws<IdmlException>(() => document.Hyperlinks.AddCrossReference(text.FindRange("Visit"), body, "Full Paragraph"));
        document.Hyperlinks.UpdateCrossReferences();
        Assert.Equal("“Body text.”", toBody.Text);
        Assert.Throws<IdmlException>(() => document.Hyperlinks.UpdateCrossReferences(only: toBody));
        // A link to the hidden anchor exports without an action; a bookmark to it is left out of the outline.
        document.Hyperlinks.AddBookmark("Body", HyperlinkTarget.ToAnchor(body));
        using var pdf = Sound(document);
        Assert.All(Links(pdf, 1).Where(link => link.Destination is not null), link => Assert.Contains(link.Destination!, Destinations(pdf).Keys));
        Assert.Empty(Outline(pdf));
    }

    [Fact]
    public void Deleting_a_condition_with_its_text_removes_hyperlinks_on_it_but_not_anchors_others_use()
    {
        var (document, text, headings) = Conditional();
        using var _ = document;
        document.Conditions.Define("Old");
        var link = document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        text.ApplyConditions(TextTarget.Text("our website"), ["Draft"]);
        var anchor = document.Hyperlinks.AddAnchor(headings.FindRange("Body"), "Body");
        document.Hyperlinks.Add(text.FindRange("details"), HyperlinkTarget.ToAnchor(anchor), new HyperlinkOptions { Name = "To body" });
        headings.ApplyConditions(TextTarget.Paragraph(1), ["Old"]);
        var before = AllText(document);

        // The anchor in "Old" text is still used: refused, nothing changed.
        Assert.Throws<IdmlException>(() => document.Conditions.Delete("Old", deleteText: true));
        Assert.Equal(before, AllText(document));
        Assert.NotNull(document.Conditions.Find("Old"));

        // The linked text goes, and its hyperlink and URL destination with it.
        document.Conditions.Delete("Draft", deleteText: true);
        Assert.Null(document.Hyperlinks.Find(link.Name));
        Assert.Empty(document.DesignMap.Elements("HyperlinkURLDestination"));
        Assert.StartsWith("Visit  for details", text.Text, StringComparison.Ordinal);
        using (Sound(document))
        {
        }
    }

    [Fact]
    public void Hidden_text_the_condition_tools_cannot_place_is_refused_before_anything_changes()
    {
        var (document, text, _) = Conditional();
        using var _ = document;
        var link = document.Hyperlinks.Add(text.FindRange("our website"), HyperlinkTarget.Url(Url));
        // As an InDesign document could have it: hidden text directly in a hyperlink source.
        link.SourceElement!.Add(new XElement("HiddenText", new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", "ParagraphStyle/$ID/NormalParagraphStyle"),
            new XElement("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", "CharacterStyle/$ID/[No character style]"), new XAttribute("AppliedConditions", "Condition/Draft"),
                new XElement("Content", " extra")))));
        var before = StoryXml(text);

        var error = Assert.Throws<IdmlException>(() => text.ApplyConditions(TextTarget.Text("today"), ["Draft"]));
        Assert.Equal(IdmlErrorKind.Unsupported, error.Kind);
        Assert.Equal(before, StoryXml(text));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_spec_mixing_links_anchors_and_conditions_builds_and_round_trips(bool visible, bool linkAfter)
    {
        // Review case: a linked run next to a conditional one crashed (the run kept for the link had been merged away).
        var link = """{ "text": "our site", "hyperlink": { "url": "https://example.com/site" } }""";
        var draft = """{ "text": "draft", "conditions": ["Draft"] }""";
        const string visit = """{ "text": "Visit " }""";
        const string now = """{ "text": " now " }""";
        const string end = """{ "text": " end" }""";
        var runs = string.Join(", ", linkAfter ? [visit, draft, now, link, end] : new[] { visit, link, now, draft, end });
        var spec = $$"""
            { "page": { "size": "Letter" },
              "conditions": [ { "name": "Draft", "visible": {{(visible ? "true" : "false")}} } ],
              "pages": [ { "items": [
                { "type": "text", "x": 36, "y": 36, "width": 400, "height": 100, "paragraphs": [
                  { "runs": [ {{runs}} ] },
                  { "runs": [ { "text": "Both", "conditions": ["Draft"], "hyperlink": { "anchor": "Notes" } },
                              { "text": " notes", "anchor": "Notes", "conditions": ["Draft"] }, { "text": " and more" } ] } ] } ] } ],
              "bookmarks": [ { "name": "Notes", "anchor": "Notes" } ] }
            """;

        using var document = IdmlJson.CreateDocument(spec);

        var story = document.Pages[0].PageItems.OfType<TextFrame>().Single().Story;
        var shownFirst = linkAfter ? "Visit draft now our site end" : "Visit our site now draft end";
        Assert.Equal(visible ? shownFirst + "\nBoth notes and more" : shownFirst.Replace("draft", string.Empty, StringComparison.Ordinal) + "\n and more", story.Text);
        Assert.Equal("Visit our site now draft endBoth notes and more".Length, AllText(document).Length);
        Assert.Equal(["our site", "Both"], document.Hyperlinks.All.Select(hyperlink => hyperlink.Name));
        Assert.Equal(("our site", "https://example.com/site"), (document.Hyperlinks.All[0].Text, document.Hyperlinks.All[0].Url));
        Assert.Equal(("Both", "Notes"), (document.Hyperlinks.All[1].Text, document.Hyperlinks.All[1].Anchor?.Name));
        Assert.Equal(visible, !IsHidden(document.Hyperlinks.All[1].SourceElement!));
        using (var pdf = Sound(document))
        {
            Assert.Equal(visible ? 2 : 1, Links(pdf, 1).Count);
            Assert.Equal(visible ? 1 : 0, Outline(pdf).Count);
        }
        var hiddenOrShown = StoryXml(story);
        document.Conditions.SetVisible(["Draft"], !visible);
        document.Conditions.SetVisible(["Draft"], visible);
        Assert.Equal(hiddenOrShown, StoryXml(story));
    }
}
