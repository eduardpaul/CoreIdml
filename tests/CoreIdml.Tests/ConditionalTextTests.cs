using System.Text.Json;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Json;
using CoreIdml.Xml;

namespace CoreIdml.Tests;

/// <summary>
/// Conditional text, stored as in InDesign 20's doc-samples 11-long-conditional-text: text whose conditions are all
/// hidden sits in a <c>HiddenText</c> element and is not part of the story's current text; text with one visible
/// condition among hidden ones (p4: Print + Online) is shown. Hidden runs keep their run indices.
/// </summary>
public sealed class ConditionalTextTests
{
    private static XElement Run(string? conditions, params object[] content) =>
        new("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle),
            conditions is null ? null : new XAttribute("AppliedConditions", conditions), content);

    /// <summary>
    /// The sample's p1, p3 and p4 in one story: "Visit [Print: by carriage] [hidden Online span] today." then a hidden
    /// Draft paragraph (its break hidden with it), then "Overlap [Print+Online] stays."
    /// </summary>
    private static Story ConditionalStory(IdmlDocument document)
    {
        var frame = document.Pages[0].AddText(new Rect(0, 0, 300, 100), "Visit ");
        var run = frame.Story.Element.Descendants("CharacterStyleRange").First();
        run.AddAfterSelf(
            Run("Condition/Print", new XElement("Content", "by carriage")),
            Run(null,
                new XElement("Content", " "),
                new XElement("HiddenText",
                    new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", IdmlNames.BasicParagraphStyle),
                        Run("Condition/Online", new XElement("Content", "through the website")))),
                new XElement("Content", " today."),
                new XElement("Br"),
                new XElement("HiddenText",
                    new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", IdmlNames.BasicParagraphStyle),
                        Run("Condition/Draft", new XElement("Content", "A draft paragraph."), new XElement("Br")))),
                new XElement("Content", "Overlap ")),
            Run("Condition/Online Condition/Print", new XElement("Content", "Print and Online")),
            Run(null, new XElement("Content", " stays.")));
        return frame.Story;
    }

    [Fact]
    public void Story_text_leaves_out_hidden_text_and_keeps_both_spaces_around_it()
    {
        using var document = IdmlDocument.Create();
        var story = ConditionalStory(document);

        // InDesign leaves the text around a hidden span untouched: the spaces on both sides stay (p1, p2).
        Assert.Equal("Visit by carriage  today.\nOverlap Print and Online stays.", story.Text);
        Assert.Equal(9, story.WordCount);
    }

    [Fact]
    public void Hidden_runs_keep_their_index_and_list_their_conditions()
    {
        using var document = IdmlDocument.Create();
        var story = ConditionalStory(document);

        var runs = story.ContentRuns;

        Assert.Equal(["Visit ", "by carriage", " ", "through the website", " today.", "A draft paragraph.", "Overlap ", "Print and Online", " stays."],
            runs.Select(run => run.Text));
        Assert.Equal([false, false, false, true, false, true, false, false, false], runs.Select(run => run.IsHidden));
        Assert.Equal(["Online", "Print"], runs[7].Conditions);

        var json = JsonElement.Parse(IdmlJson.GetStoryJson(document, story.Id));
        var summaries = json.GetProperty("runs").EnumerateArray().ToList();
        Assert.Equal([false, false, false, true, false, true, false, false, false],
            summaries.Select(run => run.TryGetProperty("hidden", out var hidden) && hidden.GetBoolean()));
        Assert.Equal(["Print"], summaries[1].GetProperty("conditions").EnumerateArray().Select(name => name.GetString()));
        Assert.False(summaries[0].TryGetProperty("conditions", out _));
        Assert.Equal(9, json.GetProperty("wordCount").GetInt32());
    }

    [Fact]
    public void A_hidden_paragraph_break_does_not_end_a_paragraph()
    {
        using var document = IdmlDocument.Create();
        var story = ConditionalStory(document);

        var paragraphs = story.Paragraphs();

        Assert.Equal(["Visit by carriage  today.", "Overlap Print and Online stays."], paragraphs.Select(paragraph => paragraph.Text));
    }

    [Fact]
    public void Replacing_text_leaves_hidden_text_alone()
    {
        using var document = IdmlDocument.Create();
        var story = ConditionalStory(document);

        Assert.Equal(0, story.ReplaceText("draft", "final"));
        Assert.Equal(0, story.ReplaceText("website", "agent"));
        Assert.Equal(1, story.ReplaceText("carriage", "coach"));

        Assert.Equal("A draft paragraph.", story.ContentRuns[5].Text);
        Assert.Equal("through the website", story.ContentRuns[3].Text);
        Assert.Equal("Visit by coach  today.\nOverlap Print and Online stays.", story.Text);
    }

    [Fact]
    public void The_overset_estimate_ignores_hidden_text()
    {
        using var document = IdmlDocument.Create();
        var story = ConditionalStory(document);
        var estimate = TextFit.Estimate(story);
        story.Element.Descendants("HiddenText").First().Descendants("Content").First().Value =
            string.Concat(Enumerable.Repeat("a long hidden passage ", 200));

        Assert.Equal(estimate, TextFit.Estimate(story));
    }
}
