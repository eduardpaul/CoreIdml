using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Writing;

namespace CoreIdml.Pdf.Rendering;

/// <summary>
/// Hyperlinks, cross-references and bookmarks as InDesign 20 exports them with Hyperlinks and Bookmarks on
/// (11-long-links-bookmarks, 11-long-toc-index, 11-long-data-merge, 12-pdf-accessibility, measured in their
/// <c>reference.pdf</c>):
/// <list type="bullet">
/// <item>A link annotation per line of a text source (<c>HyperlinkTextSource</c>, and a cross-reference's
/// <c>CrossReferenceSource</c>), from the start of its first glyph to the end of its last, over the font's bounding box
/// (12.847 pt at 10 pt Liberation Serif); a page item source (<c>HyperlinkPageItemSource</c>) gets one over the item
/// with 2 pt to spare on every side. Hidden hyperlinks (InDesign's own, for tables of contents and indexes) too.</item>
/// <item>A URL destination opens its URI; the others go to a named destination, <c>document.indd:Name:key</c> (the
/// document's name, the destination's <c>Name</c> and <c>DestinationUniqueKey</c>), defined in the catalog's
/// <c>/Names</c>. A text anchor (<c>HyperlinkTextDestination</c>, <c>ParagraphDestination</c>) is
/// <c>/XYZ left top null</c>, 1 pt left of the character after it and 1 pt below the top of its line's leading, rounded
/// down to whole points ("The Ball", 16 pt on 19 pt leading, baseline 690.35 at x 36: <c>/XYZ 35 708</c>); a page
/// destination's view is <c>/XYZ null null null</c> (Fixed) or <c>/Fit</c> (Fit in Window).</item>
/// <item>The appearance: an invisible rectangle has a zero-width border, a visible one its colour and width (Thin is the
/// default 1 pt and is not written, Medium 2 pt), and the highlight unless it is Invert, the PDF default.</item>
/// <item>Bookmarks become the outline, nested and open, each going to its destination's name.</item>
/// </list>
/// From memory (no sample has them): Thick (3 pt), dashed borders, the Outline and Inset highlights, the colours other
/// than Blue, Red, Green and Black, page destination views other than Fixed and Fit in Window. Not done: links to
/// other documents (<c>HyperlinkExternalPageDestination</c>), a group as a page item source (its items are drawn one
/// by one), bookmarks to page items.
/// </summary>
internal sealed partial class IdmlRenderer
{
    private LinkCatalog? links;
    private readonly List<(string Source, Rect Area)> pageLinkAreas = [];
    private readonly Dictionary<string, (int Page, Point Top)> anchorPositions = new(StringComparer.Ordinal);

    private LinkCatalog Links => links ??= LinkCatalog.Read(document,
        options.DocumentPath is { } path ? Path.GetFileNameWithoutExtension(path) + ".indd:" : string.Empty);

    private bool WantsLinks => options.IncludeHyperlinks || options.IncludeBookmarks;

    /// <summary>The matrix from the content being written to the PDF page's default space.</summary>
    private CoreIdml.Matrix ToPage(ContentBuilder content) => content.CurrentMatrix.Then(formMatrix);

    private static Rect MapBounds(CoreIdml.Matrix matrix, Rect rect)
    {
        Point[] corners = [matrix.Apply(new Point(rect.Left, rect.Top)), matrix.Apply(new Point(rect.Right, rect.Top)),
            matrix.Apply(new Point(rect.Left, rect.Bottom)), matrix.Apply(new Point(rect.Right, rect.Bottom))];
        return Rect.FromEdges(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
    }

    /// <summary>Notes where a line's hyperlink text is drawn on the current page.</summary>
    private void RecordLinkArea(LinkAreaOp area, ContentBuilder content)
    {
        if (options.IncludeHyperlinks && Links.BySource.ContainsKey(area.Source))
        {
            pageLinkAreas.Add((area.Source, MapBounds(ToPage(content), area.Area)));
        }
    }

    /// <summary>Notes where text anchors land (the first place they are drawn).</summary>
    private void RecordAnchor(AnchorOp anchor, ContentBuilder content)
    {
        if (!WantsLinks)
        {
            return;
        }
        var top = ToPage(content).Apply(anchor.Top);
        foreach (var destination in anchor.Destinations)
        {
            anchorPositions.TryAdd(destination, (Pdf.PageCount, top));
        }
    }

    /// <summary>Notes where a page item that is a hyperlink source is drawn (<paramref name="bounds"/> in its own space).</summary>
    private void RecordItemLink(PageItem item, Rect bounds, ContentBuilder content)
    {
        if (options.IncludeHyperlinks && Links.ItemSources.TryGetValue(item.Id, out var source))
        {
            // 11-long-links-bookmarks p1: the 160 x 50 pt box (no stroke) has its link 2 pt outside it on every side.
            pageLinkAreas.Add((source, MapBounds(ToPage(content), bounds).Inflate(2)));
        }
    }

    /// <summary>
    /// The link annotations of the page just drawn, in the order their sources were drawn (11-long-data-merge: three
    /// links in reading order, made in the opposite order).
    /// </summary>
    private List<PdfLink> TakePageLinks()
    {
        var result = new List<PdfLink>();
        if (pageLinkAreas.Count == 0)
        {
            return result;
        }
        foreach (var (hyperlink, area) in pageLinkAreas
            .SelectMany(area => Links.BySource[area.Source].Select(hyperlink => (Hyperlink: hyperlink, area.Area))))
        {
            result.Add(new PdfLink(area, hyperlink.Uri, hyperlink.Destination is { } destination ? Links.Destinations.GetValueOrDefault(destination)?.Name : null,
                hyperlink.Visible, hyperlink.Width, hyperlink.Color, hyperlink.Highlight, hyperlink.Dashed));
        }
        pageLinkAreas.Clear();
        return result.Where(link => link.Uri is not null || link.Destination is not null).ToList();
    }

    /// <summary>
    /// After the last page: the named destinations (text anchors where they were drawn, page destinations on their
    /// page when it was exported) and the bookmarks.
    /// </summary>
    private void FinishLinks(IReadOnlyList<Page> exported)
    {
        if (!WantsLinks || Links.IsEmpty)
        {
            return;
        }
        var pageIndex = exported.Select((page, index) => (page.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);
        foreach (var destination in Links.Destinations.Values)
        {
            if (destination.Page is { } page)
            {
                if (pageIndex.TryGetValue(page, out var index))
                {
                    Pdf.AddDestination(destination.Name, index, destination.View);
                }
            }
            else if (destination.Self is { } self && anchorPositions.TryGetValue(self, out var anchor))
            {
                var view = string.Create(CultureInfo.InvariantCulture,
                    $"/XYZ {Math.Floor(anchor.Top.X - 1)} {Math.Floor(anchor.Top.Y - 1)} null");
                Pdf.AddDestination(destination.Name, anchor.Page, view);
            }
        }
        if (options.IncludeBookmarks)
        {
            Pdf.SetOutline(OutlineItems(Links.Bookmarks));
        }
    }

    private List<PdfOutlineItem> OutlineItems(IReadOnlyList<LinkCatalog.Bookmark> bookmarks) =>
        bookmarks.Select(bookmark => Links.Destinations.GetValueOrDefault(bookmark.Destination ?? string.Empty) is { } destination
                && Pdf.HasDestination(destination.Name)
                ? new PdfOutlineItem(bookmark.Title, destination.Name, OutlineItems(bookmark.Children))
                : null)
            .OfType<PdfOutlineItem>()
            .ToList();
}

/// <summary>The document's hyperlinks, destinations and bookmarks (designmap.xml and the stories' text anchors).</summary>
internal sealed class LinkCatalog
{
    /// <summary>A hyperlink's target and appearance.</summary>
    public sealed record Hyperlink(string? Uri, string? Destination, bool Visible, double Width, double[] Color, string Highlight, bool Dashed);

    /// <summary>A destination: its PDF name, and its page and view (page destinations) or its anchor element (text).</summary>
    public sealed record Destination(string Name, string? Page, string View, string? Self);

    public sealed record Bookmark(string Title, string? Destination, IReadOnlyList<Bookmark> Children);

    /// <summary>Hyperlinks by the <c>Self</c> of their source (a text source, cross-reference source or page item source).</summary>
    public Dictionary<string, List<Hyperlink>> BySource { get; } = new(StringComparer.Ordinal);

    /// <summary>Page item id → the <c>HyperlinkPageItemSource</c> that makes it a link.</summary>
    public Dictionary<string, string> ItemSources { get; } = new(StringComparer.Ordinal);

    /// <summary>Destinations by <c>Self</c> (page and text destinations; URL destinations are written into the links).</summary>
    public Dictionary<string, Destination> Destinations { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<Bookmark> Bookmarks { get; private set; } = [];

    public bool IsEmpty => BySource.Count == 0 && Bookmarks.Count == 0;

    /// <summary>
    /// InDesign's interface colours as the border of a visible link (<c>BorderColor</c>). Blue, Red and Green measured in
    /// 11-long-links-bookmarks (Green is 0.31 1 0.31); the others from memory (InDesign's layer colours).
    /// </summary>
    private static readonly Dictionary<string, double[]> UiColors = new(StringComparer.Ordinal)
    {
        ["Black"] = [0, 0, 0], ["Blue"] = [0, 0, 1], ["Red"] = [1, 0, 0], ["Green"] = [0.31, 1, 0.31],
        ["LightBlue"] = [0.31, 0.6, 1], ["Yellow"] = [1, 1, 0.31], ["Magenta"] = [1, 0.31, 1], ["Cyan"] = [0, 1, 1],
        ["Gray"] = [0.5, 0.5, 0.5], ["Orange"] = [1, 0.4, 0], ["DarkGreen"] = [0, 0.33, 0], ["Teal"] = [0, 0.6, 0.6],
        ["Tan"] = [0.8, 0.6, 0.4], ["Brown"] = [0.6, 0.2, 0], ["Violet"] = [0.6, 0.2, 1], ["Gold"] = [1, 0.6, 0],
        ["DarkBlue"] = [0, 0, 0.53], ["Pink"] = [1, 0.6, 0.8], ["Lavender"] = [0.6, 0.6, 1], ["BrickRed"] = [0.6, 0, 0],
        ["OliveGreen"] = [0.4, 0.4, 0], ["Peach"] = [1, 0.6, 0.6], ["Burgundy"] = [0.6, 0, 0.2], ["GrassGreen"] = [0.6, 0.8, 0],
        ["Ochre"] = [0.6, 0.4, 0], ["Purple"] = [0.4, 0, 0.4], ["LightGray"] = [0.73, 0.73, 0.73],
    };

    /// <summary>Reads the hyperlinks, destinations and bookmarks of <paramref name="document"/>.</summary>
    /// <param name="document">The document.</param>
    /// <param name="prefix">Put before every destination name: InDesign's is the document's name and a colon.</param>
    public static LinkCatalog Read(IdmlDocument document, string prefix)
    {
        var catalog = new LinkCatalog();
        var map = document.DesignMap;
        string Name(XElement destination) =>
            prefix + destination.Attribute("Name")?.Value + ":" + destination.Attribute("DestinationUniqueKey")?.Value;
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in map.Elements())
        {
            var self = element.Attribute("Self")?.Value;
            switch (element.Name.LocalName)
            {
                case "HyperlinkURLDestination" when self is not null:
                    urls[self] = element.Attribute("DestinationURL")?.Value ?? string.Empty;
                    break;
                case "HyperlinkPageDestination" when self is not null:
                    catalog.Destinations[self] = new Destination(Name(element), element.Attribute("DestinationPage")?.Value,
                        element.Attribute("ViewSetting")?.Value switch
                        {
                            "FitWindow" => "/Fit",
                            "FitWidth" => "/FitH null",
                            "FitHeight" => "/FitV null",
                            "FitVisible" => "/FitBH null",
                            _ => "/XYZ null null null",
                        }, null);
                    break;
                case "HyperlinkPageItemSource" when self is not null && element.Attribute("SourcePageItem")?.Value is { } item:
                    catalog.ItemSources[item] = self;
                    break;
            }
        }
        var hyperlinks = map.Elements("Hyperlink").ToList();
        var bookmarks = map.Elements("Bookmark").ToList();
        if (hyperlinks.Count == 0 && bookmarks.Count == 0)
        {
            return catalog;
        }
        // Text anchors live in the stories.
        foreach (var story in document.Stories)
        {
            foreach (var anchor in story.Element.Descendants().Where(element => element.Name.LocalName is "HyperlinkTextDestination" or "ParagraphDestination"))
            {
                if (anchor.Attribute("Self")?.Value is { } self)
                {
                    catalog.Destinations[self] = new Destination(Name(anchor), null, string.Empty, self);
                }
            }
        }
        foreach (var hyperlink in hyperlinks)
        {
            if (hyperlink.Attribute("Source")?.Value is not { } source)
            {
                continue;
            }
            var properties = hyperlink.Element("Properties");
            var target = properties?.Element("Destination")?.Value ?? hyperlink.Attribute("Destination")?.Value;
            string? uri = null;
            string? destination = null;
            if (target is not null && urls.TryGetValue(target, out var url))
            {
                uri = url;
            }
            else if (target is not null && catalog.Destinations.ContainsKey(target))
            {
                destination = target;
            }
            else
            {
                continue;
            }
            var color = properties?.Element("BorderColor") is { } border
                ? border.Elements("ListItem").Select(item => Values.Number(item.Value, 0) / 255).ToArray() is { Length: 3 } rgb ? rgb
                    : UiColors.GetValueOrDefault(border.Value) ?? UiColors["Black"]
                : UiColors["Black"];
            var entry = new Hyperlink(
                uri, destination,
                hyperlink.Attribute("Visible")?.Value == "true",
                hyperlink.Attribute("Width")?.Value switch { "Medium" => 2, "Thick" => 3, _ => 1 },
                color,
                hyperlink.Attribute("Highlight")?.Value switch { "None" => "N", "Outline" => "O", "Inset" => "P", _ => "I" },
                hyperlink.Attribute("BorderStyle")?.Value == "Dashed");
            if (!catalog.BySource.TryGetValue(source, out var list))
            {
                catalog.BySource[source] = list = [];
            }
            list.Add(entry);
        }
        catalog.Bookmarks = ReadBookmarks(map);
        return catalog;
    }

    private static List<Bookmark> ReadBookmarks(XElement parent) =>
        parent.Elements("Bookmark")
            .Select(bookmark => new Bookmark(bookmark.Attribute("Name")?.Value ?? string.Empty, bookmark.Attribute("Destination")?.Value, ReadBookmarks(bookmark)))
            .ToList();
}
