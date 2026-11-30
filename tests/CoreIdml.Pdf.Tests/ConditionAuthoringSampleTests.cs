using System.Xml.Linq;
using CoreIdml.Dom;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Conditional text authored with <see cref="ConditionCatalog"/> and <see cref="StoryConditions"/> against InDesign's
/// own file (doc-samples 11-long-conditional-text, when present): the conditions are stripped from InDesign's IDML,
/// put back through the API from what InDesign's runs and designmap say, and the result compared with InDesign's
/// XML and with both reference PDFs (<c>reference.pdf</c> as saved, Draft and Online hidden;
/// <c>reference-allvisible.pdf</c> with every condition shown).
/// </summary>
public sealed class ConditionAuthoringSampleTests
{
    private const string SampleName = "11-long-conditional-text";

    private static VisualSample? Sample() => VisualSample.Discover().FirstOrDefault(sample => sample.Name == SampleName && sample.Idml is not null);

    /// <summary>The element with its indentation removed and attributes in name order, as text.</summary>
    internal static string Canonical(XElement element)
    {
        var copy = new XElement(element);
        foreach (var text in copy.DescendantNodesAndSelf().OfType<XText>()
            .Where(text => text.Parent is { } parent && parent.Name.LocalName != "Content" && parent.HasElements && string.IsNullOrWhiteSpace(text.Value)).ToList())
        {
            text.Remove();
        }
        foreach (var each in copy.DescendantsAndSelf())
        {
            var attributes = each.Attributes().OrderBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal).ToList();
            each.ReplaceAttributes(attributes);
        }
        return copy.ToString(SaveOptions.DisableFormatting);
    }

    private static Dictionary<string, string> StoryXml(IdmlDocument document) =>
        document.Stories.ToDictionary(story => story.Id, story => Canonical(story.Element), StringComparer.Ordinal);

    private static string ConditionXml(IdmlDocument document) =>
        string.Concat(document.DesignMap.Elements().Where(element => element.Name.LocalName is "Condition" or "ConditionSet" or "ConditionalTextPreference").Select(Canonical));

    /// <summary>Strips every condition (text kept), then authors InDesign's conditions again from its own file.</summary>
    private static void Rebuild(IdmlDocument document, IdmlDocument indesign)
    {
        var catalog = document.Conditions;
        foreach (var set in catalog.Sets)
        {
            catalog.DeleteSet(set.Name);
        }
        foreach (var condition in catalog.All)
        {
            catalog.Delete(condition.Name, deleteText: false);
        }
        Assert.Empty(document.DesignMap.Elements("Condition"));
        Assert.All(document.Stories, story =>
        {
            Assert.Empty(story.Element.Descendants("HiddenText"));
            Assert.DoesNotContain(story.Element.Descendants("CharacterStyleRange"), run => run.Attribute("AppliedConditions") is not null);
            // Every run of the sample is unformatted text: without conditions, a paragraph range is one run.
            Assert.All(story.Element.Descendants("ParagraphStyleRange"), range => Assert.Single(range.Elements("CharacterStyleRange")));
        });

        // InDesign's conditions, all visible while the text is marked; then hidden as InDesign has them.
        foreach (var condition in indesign.Conditions.All)
        {
            catalog.Define(condition.Name, new ConditionOptions { Indicator = condition.Indicator, IndicatorColor = condition.IndicatorColor, Underline = condition.Underline });
        }
        foreach (var story in indesign.Stories)
        {
            var target = document.FindStory(story.Id)!;
            foreach (var run in story.Runs.Where(run => run.Element.Attribute("AppliedConditions") is not null))
            {
                var names = run.Element.Attribute("AppliedConditions")!.Value.Split(' ').Select(reference => reference["Condition/".Length..]).ToList();
                var text = run.Text;
                if (text.EndsWith('\n'))
                {
                    // A whole paragraph with its break (p3): by paragraph index.
                    var paragraph = target.Paragraphs().Single(candidate => candidate.Text == text.TrimEnd('\n'));
                    Assert.Equal(1, target.ApplyConditions(TextTarget.Paragraph(paragraph.Index), names));
                }
                else
                {
                    Assert.Equal(1, target.ApplyConditions(TextTarget.Text(text), names));
                }
            }
        }
        foreach (var set in indesign.Conditions.Sets)
        {
            catalog.DefineSet(set.Name, set.Visibility.Where(pair => pair.Value).Select(pair => pair.Key));
        }
        catalog.SetVisible(indesign.Conditions.All.Where(condition => !condition.Visible).Select(condition => condition.Name), false);
    }

    [Fact]
    public void Conditions_authored_again_give_InDesigns_xml_and_hiding_again_returns_to_it()
    {
        if (Sample() is not { } sample)
        {
            return;
        }
        using var indesign = IdmlDocument.Open(sample.Idml!);
        using var document = IdmlDocument.Open(sample.Idml!);
        var expected = StoryXml(indesign);

        Rebuild(document, indesign);

        Assert.Equal(expected, StoryXml(document));
        Assert.Equal(ConditionXml(indesign), ConditionXml(document));

        // Showing every condition takes all text out of HiddenText; hiding Draft and Online again gives InDesign's XML.
        document.Conditions.SetVisible(document.Conditions.All.Select(condition => condition.Name), true);
        Assert.All(document.Stories, story => Assert.Empty(story.Element.Descendants("HiddenText")));
        document.Conditions.SetVisible(["Draft", "Online"], false);
        Assert.Equal(expected, StoryXml(document));
    }

    [Fact]
    public void Showing_and_hiding_again_on_InDesigns_own_file_changes_nothing()
    {
        if (Sample() is not { } sample)
        {
            return;
        }
        using var indesign = IdmlDocument.Open(sample.Idml!);
        using var document = IdmlDocument.Open(sample.Idml!);

        foreach (var condition in indesign.Conditions.All.Where(condition => !condition.Visible))
        {
            document.Conditions.SetVisible([condition.Name], true);
            Assert.NotEqual(StoryXml(indesign), StoryXml(document));
            document.Conditions.SetVisible([condition.Name], false);
            Assert.Equal(StoryXml(indesign), StoryXml(document));
        }
    }

    [Fact]
    public void The_rebuilt_document_prints_as_both_references()
    {
        if (Sample() is not { } sample)
        {
            return;
        }
        using var indesign = IdmlDocument.Open(sample.Idml!);
        using var document = IdmlDocument.Open(sample.Idml!);
        Rebuild(document, indesign);
        var options = new PdfExportOptions { Fonts = sample.FontOptions(TestSupport.FontDirectory), DocumentPath = sample.Idml };
        options.LinkDirectories.Add(Path.Combine(sample.Directory, "links"));
        var directory = TestSupport.OutputDirectory(nameof(The_rebuilt_document_prints_as_both_references));

        var asSaved = Compare(document, options, Path.Combine(sample.Directory, "reference.pdf"), sample, Path.Combine(directory, "saved"));
        document.Conditions.SetVisible(document.Conditions.All.Select(condition => condition.Name), true);
        var allVisible = Compare(document, options, Path.Combine(sample.Directory, "reference-allvisible.pdf"), sample, Path.Combine(directory, "allvisible"));

        Assert.All(asSaved, diff => Assert.True(diff.DiffRatio == 0, $"reference.pdf {diff}"));
        Assert.All(allVisible, diff => Assert.True(diff.DiffRatio == 0, $"reference-allvisible.pdf {diff}"));
    }

    private static List<PageDiff> Compare(IdmlDocument document, PdfExportOptions options, string referencePath, VisualSample sample, string directory)
    {
        Directory.CreateDirectory(directory);
        using var stream = new MemoryStream();
        IdmlPdf.Export(document, stream, options);
        var ours = stream.ToArray();
        var reference = File.ReadAllBytes(referencePath);
        Assert.Equal(Rasterizer.PageCount(reference), Rasterizer.PageCount(ours));
        return [.. Enumerable.Range(0, Rasterizer.PageCount(ours)).Select(page => VisualDiff.Compare(page + 1,
            Rasterizer.Render(reference, page, sample.Dpi), Rasterizer.Render(ours, page, sample.Dpi), sample.Tolerance, Path.Combine(directory, $"diff-{page + 1}.png")))];
    }
}
