using System.Xml.Linq;
using CoreIdml.Dom;

namespace CoreIdml.Json;

public static partial class IdmlJson
{
    /// <summary>
    /// The hyperlinks, anchors and bookmarks a spec asks for. A run's anchor and its hyperlink source are written into
    /// the run as soon as it is added, before anything else changes the story (applying the spec's conditions splits
    /// and merges runs, and moves hidden ones into <c>HiddenText</c>; the anchor and source elements move with their
    /// text). The hyperlinks themselves and the bookmarks are made once everything is drawn, since they may go to an
    /// anchor or a page that comes later. Through <see cref="HyperlinkCatalog"/>, so they are written as the authoring
    /// tools write them (as InDesign does, see there).
    /// </summary>
    private sealed class SpecLinks
    {
        public List<(XElement Source, HyperlinkSpec Link)> TextLinks { get; } = [];

        public List<(PageItem Item, HyperlinkSpec Link)> ItemLinks { get; } = [];

        /// <summary>Writes a run's anchor and hyperlink source (the run just added to <paramref name="paragraph"/>).</summary>
        public void AddRun(Story story, Paragraph paragraph, RunSpec run)
        {
            if (run.Anchor is null && run.Hyperlink is null)
            {
                return;
            }
            // The run's own text: plain text without breaks (checked before the build), so one Content.
            var contents = paragraph.Element.Elements("CharacterStyleRange").Last().Elements("Content").ToList();
            var catalog = story.Document.Hyperlinks;
            if (run.Anchor is { } anchor)
            {
                catalog.AddAnchor(TextRanges.ContentRange(story, contents[0], contents[^1]), anchor);
            }
            if (run.Hyperlink is { } link)
            {
                TextLinks.Add((catalog.WrapTextSource(contents[0], contents[^1], story), link));
            }
        }
    }

    /// <summary>Makes the hyperlinks (their anchors and text sources are in place already), then the bookmarks.</summary>
    private static void RenderLinks(IdmlDocument document, DocumentSpec spec, SpecLinks links)
    {
        if (links.TextLinks.Count == 0 && links.ItemLinks.Count == 0 && spec.Bookmarks is not { Count: > 0 })
        {
            return;
        }
        var catalog = document.Hyperlinks;
        foreach (var (source, link) in links.TextLinks)
        {
            catalog.AddOnTextSource(source, SpecTarget(document, link.Url, link.Page, link.Anchor), LinkOptions(link));
        }
        foreach (var (item, link) in links.ItemLinks)
        {
            catalog.Add(item, SpecTarget(document, link.Url, link.Page, link.Anchor), LinkOptions(link));
        }
        void AddBookmarks(List<BookmarkSpec>? bookmarks, Bookmark? parent)
        {
            foreach (var bookmark in bookmarks ?? [])
            {
                var added = catalog.AddBookmark(bookmark.Name, SpecTarget(document, null, bookmark.Page, bookmark.Anchor), parent);
                AddBookmarks(bookmark.Children, added);
            }
        }
        AddBookmarks(spec.Bookmarks, null);
    }

    private static HyperlinkTarget SpecTarget(IdmlDocument document, string? url, int? page, string? anchor) =>
        url is not null ? HyperlinkTarget.Url(url)
        : page is { } index ? HyperlinkTarget.ToPage(document.Pages[index])
        : HyperlinkTarget.ToAnchor(document.Hyperlinks.FindAnchor(anchor!)!);

    private static HyperlinkOptions LinkOptions(HyperlinkSpec link) => new() { Name = link.Name, Visible = link.Visible, BorderColor = link.BorderColor };

    /// <summary>
    /// The errors of the spec's hyperlinks, anchors and bookmarks: one destination each, pages that exist once the spec
    /// is built (<paramref name="pageCount"/>), anchors the spec or the document has, linked runs of plain text in one
    /// paragraph, known border colours, names not used twice. Masters take none (their items are drawn on each of
    /// their pages, so one hyperlink would be two).
    /// </summary>
    private static void FindLinkErrors(IdmlDocument document, DocumentSpec spec, int pageCount, Action<string, string, IdmlErrorKind> add)
    {
        var existingAnchors = document.Hyperlinks.Anchors;
        var anchors = new HashSet<string>(existingAnchors.Select(anchor => anchor.Name), StringComparer.Ordinal);
        var names = new HashSet<string>(document.Hyperlinks.All.Select(link => link.Name), StringComparer.Ordinal);
        var links = new List<(string Path, HyperlinkSpec Link)>();

        static IEnumerable<(string Path, RunSpec Run)> Runs(ItemSpec item, string path) =>
            (item.Paragraphs ?? []).SelectMany((paragraph, j) => (paragraph.Runs ?? []).Select((run, k) => ($"{path}.paragraphs[{j}].runs[{k}]", run)));

        foreach (var (master, m) in (spec.Masters ?? []).Select((master, m) => (master, m)))
        {
            foreach (var (item, i) in (master.Items ?? []).Concat(master.Left ?? []).Concat(master.Right ?? []).Select((item, i) => (item, i)))
            {
                if (item.Hyperlink is not null || Runs(item, string.Empty).Any(entry => entry.Run.Hyperlink is not null || entry.Run.Anchor is not null))
                {
                    add($"masters[{m}]", "hyperlink and anchor go on page items and runs, not on a master's (they would be made on each of its pages).", IdmlErrorKind.InvalidOperation);
                    break;
                }
            }
        }
        var pages = spec.Pages ?? [];
        for (var p = 0; p < pages.Count; p++)
        {
            var items = pages[p].Items ?? [];
            for (var i = 0; i < items.Count; i++)
            {
                var path = $"pages[{p}].items[{i}]";
                if (items[i].Hyperlink is { } itemLink)
                {
                    links.Add(($"{path}.hyperlink", itemLink));
                }
                foreach (var (runPath, run) in Runs(items[i], path))
                {
                    if (run.Hyperlink is null && run.Anchor is null)
                    {
                        continue;
                    }
                    if (run.Marker is not null || string.IsNullOrEmpty(run.Text) || run.Text.Contains('\n', StringComparison.Ordinal) || run.Text.Contains('\r', StringComparison.Ordinal))
                    {
                        add(runPath, "A run with hyperlink or anchor needs text, without line breaks and without marker.", IdmlErrorKind.InvalidOperation);
                    }
                    if (run.Anchor is { } anchor && !anchors.Add(anchor))
                    {
                        add(runPath, $"anchor '{anchor}' is named twice (or the document has it already).", IdmlErrorKind.InvalidOperation);
                    }
                    if (run.Hyperlink is { } runLink)
                    {
                        links.Add(($"{runPath}.hyperlink", runLink));
                    }
                }
            }
        }

        string? DestinationError(string? url, int? page, string? anchor, bool allowUrl)
        {
            var count = (url is null ? 0 : 1) + (page is null ? 0 : 1) + (anchor is null ? 0 : 1);
            if (count != 1 || (!allowUrl && url is not null))
            {
                return allowUrl ? "Give one destination: url, page or anchor." : "Give one destination: page or anchor.";
            }
            if (url is { } address && string.IsNullOrWhiteSpace(address))
            {
                return "url is empty.";
            }
            if (page is { } index && (index < 0 || index >= pageCount))
            {
                return $"page {index} does not exist: the document will have {pageCount} page(s), 0 to {pageCount - 1}.";
            }
            if (anchor is { } name && !anchors.Contains(name))
            {
                return $"No anchor '{name}': name one with a run's anchor.";
            }
            return null;
        }
        foreach (var (path, link) in links)
        {
            if (DestinationError(link.Url, link.Page, link.Anchor, allowUrl: true) is { } error)
            {
                add(path, error, link.Anchor is not null && error.StartsWith("No anchor", StringComparison.Ordinal) ? IdmlErrorKind.NotFound : IdmlErrorKind.InvalidOperation);
            }
            if (link.BorderColor is { } color && !Hyperlink.Colors.Contains(color, StringComparer.OrdinalIgnoreCase))
            {
                add(path, $"Unknown borderColor '{color}'. Use one of {string.Join(", ", Hyperlink.Colors)}.", IdmlErrorKind.InvalidOperation);
            }
            if (link.Name is { } name && !names.Add(name))
            {
                add(path, $"A hyperlink named '{name}' exists already.", IdmlErrorKind.InvalidOperation);
            }
        }
        void CheckBookmarks(List<BookmarkSpec>? bookmarks, string path)
        {
            for (var b = 0; b < (bookmarks?.Count ?? 0); b++)
            {
                var bookmark = bookmarks![b];
                var bookmarkPath = $"{path}[{b}]";
                if (string.IsNullOrEmpty(bookmark.Name))
                {
                    add(bookmarkPath, "A bookmark needs a name.", IdmlErrorKind.InvalidOperation);
                }
                if (DestinationError(null, bookmark.Page, bookmark.Anchor, allowUrl: false) is { } error)
                {
                    add(bookmarkPath, error, error.StartsWith("No anchor", StringComparison.Ordinal) ? IdmlErrorKind.NotFound : IdmlErrorKind.InvalidOperation);
                }
                CheckBookmarks(bookmark.Children, bookmarkPath + ".children");
            }
        }
        CheckBookmarks(spec.Bookmarks, "bookmarks");
    }
}
