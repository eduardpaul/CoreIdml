using System.Xml.Linq;
using CoreIdml.Dom;

namespace CoreIdml.Json;

public static partial class IdmlJson
{
    /// <summary>
    /// The document's conditions (each with <c>Condition@Visible</c>, which is what InDesign shows: in doc-samples
    /// 11-long-conditional-text the "Web Set" shows Online, but no set is active and Online text is hidden in the
    /// reference) and condition sets. Left out when the document has no conditions.
    /// </summary>
    private static void DescribeConditions(IdmlDocument document, DocumentSummary summary)
    {
        var map = document.DesignMap;
        var conditions = map.Elements("Condition").ToList();
        if (conditions.Count == 0)
        {
            return;
        }
        static string NameOf(XElement element) => element.Attribute("Name")?.Value ?? string.Empty;
        var names = conditions.Where(condition => condition.Attribute("Self") is not null)
            .ToDictionary(condition => condition.Attribute("Self")!.Value, NameOf, StringComparer.Ordinal);
        summary.Conditions = conditions.Select(condition => new ConditionSummary { Name = NameOf(condition), Visible = condition.Attribute("Visible")?.Value != "false" }).ToList();
        var active = map.Element("ConditionalTextPreference")?.Attribute("ActiveConditionSet")?.Value;
        var sets = map.Elements("ConditionSet").Select(set => new ConditionSetSummary
        {
            Name = NameOf(set),
            Active = set.Attribute("Self")?.Value is { } self && self == active ? true : null,
            Visible = set.Descendants("VisibilityPair")
                .Where(pair => pair.Attribute("Visibility")?.Value == "true")
                .Select(pair => names.GetValueOrDefault(pair.Attribute("Condition")?.Value ?? string.Empty) ?? pair.Attribute("Condition")?.Value ?? string.Empty)
                .ToList(),
        }).ToList();
        summary.ConditionSets = sets.Count > 0 ? sets : null;
    }

    /// <summary>
    /// The document's hyperlinks (with what they are on and where they go) and its bookmarks as a tree of titles. Left
    /// out when the document has none.
    /// </summary>
    private static void DescribeHyperlinks(IdmlDocument document, DocumentSummary summary, int maxTextLength)
    {
        var map = document.DesignMap;
        var hyperlinks = map.Elements("Hyperlink").ToList();
        var bookmarks = map.Elements("Bookmark").ToList();
        if (hyperlinks.Count == 0 && bookmarks.Count == 0)
        {
            return;
        }
        if (hyperlinks.Count > 0)
        {
            // Sources and anchors live in the stories; URL, page and page item sources in designmap.xml.
            var sources = new Dictionary<string, (string Kind, string? Text, string? SourceId)>(StringComparer.Ordinal);
            var anchors = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var story in document.Stories)
            {
                foreach (var element in story.Element.Descendants())
                {
                    var self = element.Attribute("Self")?.Value;
                    switch (element.Name.LocalName)
                    {
                        case "HyperlinkTextSource" when self is not null:
                            sources[self] = ("text", TextOps.GetText(element), story.Id);
                            break;
                        case "CrossReferenceSource" when self is not null:
                            sources[self] = ("crossReference", TextOps.GetText(element), story.Id);
                            break;
                        case "HyperlinkTextDestination" or "ParagraphDestination" when self is not null:
                            anchors[self] = element.Attribute("Name")?.Value ?? self;
                            break;
                    }
                }
            }
            var pageNames = document.Pages.ToDictionary(page => page.Id, page => page.Name, StringComparer.Ordinal);
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            var pages = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var element in map.Elements())
            {
                var self = element.Attribute("Self")?.Value;
                switch (element.Name.LocalName)
                {
                    case "HyperlinkURLDestination" when self is not null:
                        urls[self] = element.Attribute("DestinationURL")?.Value ?? string.Empty;
                        break;
                    case "HyperlinkPageDestination" when self is not null:
                        pages[self] = pageNames.GetValueOrDefault(element.Attribute("DestinationPage")?.Value ?? string.Empty);
                        break;
                    case "HyperlinkPageItemSource" when self is not null:
                        sources[self] = ("pageItem", null, element.Attribute("SourcePageItem")?.Value);
                        break;
                }
            }
            summary.Hyperlinks = hyperlinks.Select(hyperlink =>
            {
                var source = sources.GetValueOrDefault(hyperlink.Attribute("Source")?.Value ?? string.Empty);
                var target = hyperlink.Element("Properties")?.Element("Destination")?.Value ?? string.Empty;
                return new HyperlinkSummary
                {
                    Name = hyperlink.Attribute("Name")?.Value ?? string.Empty,
                    Source = source.Kind ?? "unknown",
                    Text = source.Text is null ? null : Truncate(source.Text, maxTextLength),
                    SourceId = source.SourceId,
                    Url = urls.TryGetValue(target, out var url) ? url : null,
                    Page = pages.TryGetValue(target, out var page) ? page ?? string.Empty : null,
                    Anchor = anchors.GetValueOrDefault(target),
                    Hidden = hyperlink.Attribute("Hidden")?.Value == "true" ? true : null,
                };
            }).ToList();
        }
        if (bookmarks.Count > 0)
        {
            summary.Bookmarks = Bookmarks(map);
        }

        static List<BookmarkSummary> Bookmarks(XElement parent) =>
            parent.Elements("Bookmark").Select(bookmark => new BookmarkSummary
            {
                Title = bookmark.Attribute("Name")?.Value ?? string.Empty,
                Children = bookmark.Elements("Bookmark").Any() ? Bookmarks(bookmark) : null,
            }).ToList();
    }
}
