using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>How a hyperlink's rectangle is highlighted while clicked (<c>Hyperlink@Highlight</c>).</summary>
public enum HyperlinkHighlight
{
    None,
    Invert,
    Outline,
    Inset,
}

/// <summary>The width of a visible hyperlink's rectangle (<c>Hyperlink@Width</c>: Thin 1 pt, Medium 2 pt, Thick 3 pt).</summary>
public enum HyperlinkWidth
{
    Thin,
    Medium,
    Thick,
}

/// <summary>The view a page destination opens at (<c>HyperlinkPageDestination@ViewSetting</c>).</summary>
public enum PageView
{
    /// <summary>Fixed: the zoom and position the reader has (InDesign's default for hyperlinks; <c>/XYZ</c> in the PDF).</summary>
    Fixed,

    /// <summary>Fit in Window (<c>/Fit</c>).</summary>
    FitWindow,

    /// <summary>Fit Width (<c>/FitH</c>).</summary>
    FitWidth,

    /// <summary>Fit Height (<c>/FitV</c>).</summary>
    FitHeight,

    /// <summary>Fit Visible (<c>/FitBH</c>).</summary>
    FitVisible,

    /// <summary>Inherit Zoom.</summary>
    InheritZoom,
}

/// <summary>Where a hyperlink or bookmark goes: build one with <see cref="Url"/>, <see cref="ToPage"/>, <see cref="ToAnchor"/> or <see cref="ToItem"/>.</summary>
public abstract record HyperlinkTarget
{
    private protected HyperlinkTarget()
    {
    }

    /// <summary>
    /// A web address, or an email address (<c>mailto:name@example.com</c>; an address alone gets the <c>mailto:</c>).
    /// <paramref name="name"/> names the destination (default: the URL); a destination of that name is reused.
    /// </summary>
    public static HyperlinkTarget Url(string url, string? name = null) => new UrlTarget(url, name);

    /// <summary>A page of this document, opened at <paramref name="view"/> (default Fixed for hyperlinks, Fit in Window for bookmarks).</summary>
    public static HyperlinkTarget ToPage(Page page, PageView? view = null, string? name = null) => new PageTarget(page, view, name);

    /// <summary>A text anchor (<see cref="HyperlinkCatalog.AddAnchor"/>).</summary>
    public static HyperlinkTarget ToAnchor(TextAnchor anchor) => new AnchorTarget(anchor);

    /// <summary>A page item: bookmarks only.</summary>
    public static HyperlinkTarget ToItem(PageItem item) => new ItemTarget(item);
}

internal sealed record UrlTarget(string Address, string? Name) : HyperlinkTarget;

internal sealed record PageTarget(Page Page, PageView? View, string? Name) : HyperlinkTarget;

internal sealed record AnchorTarget(TextAnchor Anchor) : HyperlinkTarget;

internal sealed record ItemTarget(PageItem Item) : HyperlinkTarget;

/// <summary>Where a cross-reference's text goes relative to the text range it is given.</summary>
public enum CrossReferencePlacement
{
    /// <summary>The generated text replaces the range (InDesign's Insert Cross-Reference over a selection).</summary>
    Replace,

    /// <summary>Inserted where the range starts; the range's text stays.</summary>
    Before,

    /// <summary>Inserted where the range ends; the range's text stays.</summary>
    After,
}

/// <summary>A new hyperlink's name and look; unset fields take InDesign's defaults.</summary>
public sealed class HyperlinkOptions
{
    /// <summary>The hyperlink's name (unique in the document). Default: the source text, or "Hyperlink" for a page item.</summary>
    public string? Name { get; set; }

    /// <summary>The source's name. Default: the hyperlink's.</summary>
    public string? SourceName { get; set; }

    /// <summary>Visible Rectangle. Default false (Invisible Rectangle).</summary>
    public bool? Visible { get; set; }

    /// <summary>Default None.</summary>
    public HyperlinkHighlight? Highlight { get; set; }

    /// <summary>Default Thin.</summary>
    public HyperlinkWidth? Width { get; set; }

    /// <summary>A dashed border instead of a solid one. Default false.</summary>
    public bool? Dashed { get; set; }

    /// <summary>One of InDesign's interface colours (Black, Blue, Red, Green, ...). Default Black.</summary>
    public string? BorderColor { get; set; }

    /// <summary>A character style applied to the source text (and recorded on the source).</summary>
    public CharacterStyle? CharacterStyle { get; set; }
}

/// <summary>
/// The document's hyperlinks, cross-references, text anchors and bookmarks, and how to add, change and remove them,
/// written as InDesign 20 writes them (measured in doc-samples 11-long-links-bookmarks):
/// <list type="bullet">
/// <item>designmap.xml holds, after the stories and in this order, the <c>HyperlinkPageDestination</c>s,
/// <c>HyperlinkURLDestination</c>s, <c>HyperlinkPageItemSource</c>s, <c>Hyperlink</c>s and <c>Bookmark</c>s (each
/// kind in the order it was made, whatever the order of making across kinds: the URL destinations, keys 1 to 3, come
/// after the page destinations, keys 4 and 7).</item>
/// <item>Destinations are named objects: <c>Self</c> is the kind and the name (<c>HyperlinkURLDestination/Library
/// URL</c>), and each has a <c>DestinationUniqueKey</c>, 1, 2, 3, ... across every kind in the order they were made,
/// which the <c>Hyperlink</c> repeats and the PDF's named destinations end with.</item>
/// <item>A text source is a <c>HyperlinkTextSource</c> wrapping the <c>Content</c> inside its
/// <c>CharacterStyleRange</c>; a cross-reference's is a <c>CrossReferenceSource</c> holding the text the format
/// generated; a page item's is a <c>HyperlinkPageItemSource</c> in designmap.xml, nothing on the item itself.</item>
/// <item>Text anchors (<c>HyperlinkTextDestination</c>, and <c>ParagraphDestination</c> for a cross-reference to a
/// paragraph) are empty elements in the story, before the character they mark; the later one goes first.</item>
/// <item>A bookmark to a page made its own hidden page destination (<c>Bookmark 3</c>, Fit in Window); one to a page a
/// hyperlink already went to reused that one.</item>
/// </list>
/// </summary>
public sealed class HyperlinkCatalog
{
    /// <summary>The kinds of designmap.xml element this catalog writes, in the order InDesign keeps them.</summary>
    private static readonly string[] Order = ["HyperlinkPageDestination", "HyperlinkURLDestination", "HyperlinkPageItemSource", "Hyperlink", "Bookmark"];

    private readonly IdmlDocument document;

    internal HyperlinkCatalog(IdmlDocument document) => this.document = document;

    private XElement Map => document.DesignMap;

    /// <summary>Every hyperlink and cross-reference, in designmap.xml order.</summary>
    public IReadOnlyList<Hyperlink> All => Map.Elements("Hyperlink").Select(element => new Hyperlink(document, element)).ToList();

    /// <summary>A hyperlink by name or id.</summary>
    public Hyperlink? Find(string nameOrId) =>
        All.FirstOrDefault(link => link.Id == nameOrId) ?? All.FirstOrDefault(link => link.Name == nameOrId);

    /// <summary>The text anchors (text and paragraph destinations) of every story.</summary>
    public IReadOnlyList<TextAnchor> Anchors =>
        document.Stories.SelectMany(story => story.Element.Descendants()
            .Where(element => element.Name.LocalName is "HyperlinkTextDestination" or "ParagraphDestination")
            .Select(element => new TextAnchor(document, element, story))).ToList();

    /// <summary>A text anchor by name or id (text anchors first, then paragraph destinations).</summary>
    public TextAnchor? FindAnchor(string nameOrId)
    {
        var anchors = Anchors;
        return anchors.FirstOrDefault(anchor => anchor.Id == nameOrId)
            ?? anchors.FirstOrDefault(anchor => !anchor.IsParagraph && anchor.Name == nameOrId)
            ?? anchors.FirstOrDefault(anchor => anchor.Name == nameOrId);
    }

    /// <summary>The top-level bookmarks, in order (nested ones are their <see cref="Bookmark.Children"/>).</summary>
    public IReadOnlyList<Bookmark> Bookmarks => Map.Elements("Bookmark").Select(element => new Bookmark(document, element)).ToList();

    /// <summary>Every bookmark, depth first.</summary>
    public IReadOnlyList<Bookmark> AllBookmarks => Map.Descendants("Bookmark").Select(element => new Bookmark(document, element)).ToList();

    /// <summary>A bookmark by id, or by name (the first in outline order).</summary>
    public Bookmark? FindBookmark(string nameOrId) =>
        AllBookmarks.FirstOrDefault(bookmark => bookmark.Id == nameOrId) ?? AllBookmarks.FirstOrDefault(bookmark => bookmark.Name == nameOrId);

    /// <summary>The cross-reference formats.</summary>
    public IReadOnlyList<CrossReferenceFormat> Formats => Map.Elements("CrossReferenceFormat").Select(element => new CrossReferenceFormat(document, element)).ToList();

    /// <summary>
    /// A cross-reference format by name. InDesign's eight built-in formats ("Full Paragraph &amp; Page Number",
    /// "Full Paragraph", "Paragraph Text &amp; Page Number", "Paragraph Text", "Paragraph Number &amp; Page Number",
    /// "Paragraph Number", "Text Anchor Name &amp; Page Number", "Text Anchor Name", "Page Number") are added as
    /// InDesign defines them when the document lacks them.
    /// </summary>
    public CrossReferenceFormat RequireFormat(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var found = Formats.FirstOrDefault(format => format.Name == name) ?? Formats.FirstOrDefault(format => string.Equals(format.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found is not null)
        {
            return found;
        }
        return CrossReferenceText.AddBuiltInFormat(document, name)
            ?? throw new IdmlException(IdmlErrorKind.NotFound, $"No cross-reference format \"{name}\" (formats: {string.Join(", ", Formats.Select(format => format.Name).Union(CrossReferenceText.BuiltInNames))}).");
    }

    // ---- adding ---------------------------------------------------------------------------------------------

    /// <summary>Makes the text of <paramref name="source"/> a hyperlink to <paramref name="target"/>.</summary>
    public Hyperlink Add(TextRange source, HyperlinkTarget target, HyperlinkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        CheckSameDocument(source.Story.Document);
        options ??= new HyperlinkOptions();
        var name = UniqueHyperlinkName(options.Name, source.Text);
        var destination = Destination(target, forBookmark: false);
        CheckNotLinked(source);
        var (first, last) = TextRanges.Isolate(source);
        var style = ApplyCharacterStyle(source.Story, first, last, options.CharacterStyle);
        var element = new XElement("HyperlinkTextSource",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", options.SourceName ?? name),
            new XAttribute("Hidden", "false"),
            new XAttribute("AppliedCharacterStyle", style));
        TextRanges.WrapContents(first, last, element, source.Story);
        return AddHyperlink(name, element.Attribute("Self")!.Value, destination, options, visibleByDefault: false);
    }

    /// <summary>
    /// Wraps the text from <paramref name="first"/> to <paramref name="last"/> in a <c>HyperlinkTextSource</c> whose
    /// hyperlink <see cref="AddOnTextSource"/> makes later (the document spec writes sources first, destinations last).
    /// </summary>
    internal XElement WrapTextSource(XElement first, XElement last, Story story)
    {
        var element = new XElement("HyperlinkTextSource",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", string.Empty),
            new XAttribute("Hidden", "false"),
            new XAttribute("AppliedCharacterStyle", IdmlNames.NoReference));
        TextRanges.WrapContents(first, last, element, story);
        return element;
    }

    /// <summary>The hyperlink of a source from <see cref="WrapTextSource"/>, named after its text by default.</summary>
    internal Hyperlink AddOnTextSource(XElement source, HyperlinkTarget target, HyperlinkOptions options)
    {
        var name = UniqueHyperlinkName(options.Name, TextOps.GetText(source));
        var destination = Destination(target, forBookmark: false);
        source.SetAttributeValue("Name", options.SourceName ?? name);
        return AddHyperlink(name, source.Attribute("Self")!.Value, destination, options, visibleByDefault: false);
    }

    /// <summary>Makes a page item (a frame, a shape, a group) a hyperlink to <paramref name="target"/>.</summary>
    public Hyperlink Add(PageItem source, HyperlinkTarget target, HyperlinkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        CheckSameDocument(source.Document);
        options ??= new HyperlinkOptions();
        if (Map.Elements("HyperlinkPageItemSource").Any(element => element.Attribute("SourcePageItem")?.Value == source.Id))
        {
            throw new IdmlException($"Item \"{source.Id}\" is already a hyperlink source; edit that hyperlink instead.");
        }
        var name = UniqueHyperlinkName(options.Name, "Hyperlink");
        var destination = Destination(target, forBookmark: false);
        var element = new XElement("HyperlinkPageItemSource",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", options.SourceName ?? name),
            new XAttribute("SourcePageItem", source.Id),
            new XAttribute("Hidden", "false"));
        Insert(element);
        return AddHyperlink(name, element.Attribute("Self")!.Value, destination, options, visibleByDefault: false);
    }

    /// <summary>
    /// Adds a cross-reference to <paramref name="anchor"/>: the text <paramref name="format"/> builds (default "Full
    /// Paragraph &amp; Page Number") from the anchor's paragraph and page, in a <c>CrossReferenceSource</c> that replaces
    /// <paramref name="source"/> or goes at its start or end (<paramref name="placement"/>), and the hyperlink to the
    /// anchor (invisible by default, as InDesign makes them). <paramref name="locate"/> finds the page the anchor is on
    /// (see <see cref="UpdateCrossReferences"/>).
    /// </summary>
    public Hyperlink AddCrossReference(TextRange source, TextAnchor anchor, string? format = null, HyperlinkOptions? options = null,
        CrossReferencePlacement placement = CrossReferencePlacement.Replace, Func<TextAnchor, Page?>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(anchor);
        CheckSameDocument(source.Story.Document);
        options ??= new HyperlinkOptions();
        var crossFormat = RequireFormat(format ?? CrossReferenceText.DefaultFormat);
        var text = CrossReferenceText.Generate(document, crossFormat, anchor, source.Start.Content, locate);
        var name = UniqueHyperlinkName(options.Name, "Cross-Reference");
        var destination = Destination(new AnchorTarget(anchor), forBookmark: false);
        CheckNotLinked(source);
        var content = TextRanges.Insert(source, text, placement);
        var style = ApplyCharacterStyle(source.Story, content, content, options.CharacterStyle);
        var element = new XElement("CrossReferenceSource",
            new XAttribute("Self", document.NewId()),
            new XAttribute("AppliedFormat", crossFormat.Id),
            new XAttribute("Name", options.SourceName ?? name),
            new XAttribute("Hidden", "false"),
            new XAttribute("AppliedCharacterStyle", style));
        TextRanges.WrapContents(content, content, element, source.Story);
        return AddHyperlink(name, element.Attribute("Self")!.Value, destination, options, visibleByDefault: false);
    }

    /// <summary>
    /// Adds a named text anchor where <paramref name="at"/> starts (a <c>HyperlinkTextDestination</c>), or with
    /// <paramref name="paragraph"/> at the start of its paragraph (a <c>ParagraphDestination</c>, what a
    /// cross-reference to a paragraph points at).
    /// </summary>
    public TextAnchor AddAnchor(TextRange at, string name, bool paragraph = false)
    {
        ArgumentNullException.ThrowIfNull(at);
        ArgumentException.ThrowIfNullOrEmpty(name);
        CheckSameDocument(at.Story.Document);
        var kind = paragraph ? "ParagraphDestination" : "HyperlinkTextDestination";
        var self = kind + "/" + IdmlXml.EscapeSelfName(name);
        if (Anchors.Any(anchor => anchor.Id == self))
        {
            throw new IdmlException($"A {(paragraph ? "paragraph" : "text")} anchor named \"{name}\" exists already.");
        }
        var point = paragraph ? new TextPoint(TextRanges.SegmentOf(at.Story, at.Start.Content).First(content => !TextVisibility.IsHidden(content)), 0) : at.Start;
        var marker = new XElement(kind,
            new XAttribute("Self", self),
            new XAttribute("Name", name),
            new XAttribute("Hidden", "false"),
            new XAttribute("DestinationUniqueKey", NextKey()));
        TextRanges.InsertMarker(point, marker);
        return new TextAnchor(document, marker, at.Story);
    }

    /// <summary>
    /// Adds a bookmark to <paramref name="target"/> (a page, a text anchor or a page item), last under
    /// <paramref name="parent"/> (top level when null) or at <paramref name="index"/> among its siblings.
    /// </summary>
    public Bookmark AddBookmark(string name, HyperlinkTarget target, Bookmark? parent = null, int? index = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(target);
        if (target is UrlTarget)
        {
            throw new IdmlException("A bookmark goes to a page, a text anchor or a page item, not to a URL.");
        }
        var destination = Destination(target, forBookmark: true);
        var element = new XElement("Bookmark",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", name),
            new XAttribute("Destination", destination.Attribute("Self")!.Value));
        var bookmark = new Bookmark(document, element);
        bookmark.Place(parent, index, adding: true);
        return bookmark;
    }

    /// <summary>
    /// Generates the text of every cross-reference (or of <paramref name="only"/>) again from its format, its
    /// destination's paragraph and the page that is on; returns how many changed. InDesign does not do this when it
    /// opens a document: it shows the stored text and flags the cross-references whose destination changed as out of
    /// date until they are updated (from memory). Cross-references to text that is hidden (conditional or deleted)
    /// keep their text. <paramref name="locate"/> finds an anchor's page: pass a composer's
    /// (CoreIdml.Pdf's <c>TextMeasurer.PageOf</c>) for threaded stories; without one, the page of the anchor's frame
    /// when its story has one frame, else of its first frame.
    /// </summary>
    public int UpdateCrossReferences(Func<TextAnchor, Page?>? locate = null, Hyperlink? only = null)
    {
        var changed = 0;
        foreach (var link in only is null ? All : [only])
        {
            if (link.SourceElement is not { Name.LocalName: "CrossReferenceSource" } source || link.Anchor is not { } anchor)
            {
                continue;
            }
            if (only is null && TextVisibility.IsHidden(anchor.Element))
            {
                // Its destination is hidden: the stored text stays until it is shown (one asked for alone is refused).
                continue;
            }
            var format = Formats.FirstOrDefault(candidate => candidate.Id == source.Attribute("AppliedFormat")?.Value)
                ?? throw new IdmlException(IdmlErrorKind.NotFound, $"Cross-reference \"{link.Name}\" uses format \"{source.Attribute("AppliedFormat")?.Value}\", which does not exist.");
            var text = CrossReferenceText.Generate(document, format, anchor, source, locate);
            if (TextOps.GetText(source) != text)
            {
                CrossReferenceText.SetSourceText(source, text);
                changed++;
            }
        }
        return changed;
    }

    // ---- shared plumbing --------------------------------------------------------------------------------------

    /// <summary>
    /// InDesign refuses a hyperlink on text that is already (or holds) a hyperlink or cross-reference source. Text
    /// running across hidden conditional text (or deleted tracked text) is refused too: the source would hold the
    /// <c>HiddenText</c>, which the condition tools cannot show again (from memory: no sample links over hidden text).
    /// </summary>
    private static void CheckNotLinked(TextRange range)
    {
        if (range.Start.Content != range.End.Content)
        {
            var between = range.Story.Element.Descendants()
                .SkipWhile(element => element != range.Start.Content)
                .TakeWhile(element => element != range.End.Content);
            if (between.FirstOrDefault(TextVisibility.IsHiddenScope) is not null)
            {
                throw new IdmlException($"The text \"{range.Text}\" runs across hidden text (hidden conditional or deleted tracked text); show it first, or link the text on either side.");
            }
        }
        var segment = TextRanges.SegmentOf(range.Story, range.Start.Content);
        var from = segment.IndexOf(range.Start.Content);
        var to = segment.IndexOf(range.End.Content);
        foreach (var content in segment.Skip(Math.Max(0, from)).Take(Math.Max(1, to - from + 1)))
        {
            if (content.Ancestors().FirstOrDefault(element => element.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource") is { } source)
            {
                throw new IdmlException($"The text is already part of the hyperlink source \"{source.Attribute("Name")?.Value}\"; edit or remove that hyperlink instead.");
            }
        }
    }

    private void CheckSameDocument(IdmlDocument other)
    {
        if (!ReferenceEquals(other, document))
        {
            throw new IdmlException("The text or item belongs to another document.");
        }
    }

    private Hyperlink AddHyperlink(string name, string source, XElement destination, HyperlinkOptions options, bool visibleByDefault)
    {
        var element = new XElement("Hyperlink",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", name),
            new XAttribute("Source", source),
            new XAttribute("Visible", (options.Visible ?? visibleByDefault) ? "true" : "false"),
            new XAttribute("Highlight", (options.Highlight ?? HyperlinkHighlight.None).ToString()),
            new XAttribute("Width", (options.Width ?? HyperlinkWidth.Thin).ToString()),
            new XAttribute("BorderStyle", options.Dashed == true ? "Dashed" : "Solid"),
            new XAttribute("Hidden", "false"),
            new XAttribute("DestinationUniqueKey", destination.Attribute("DestinationUniqueKey")?.Value ?? "0"),
            new XElement(IdmlXml.Properties,
                new XElement("BorderColor", new XAttribute("type", "enumeration"), Hyperlink.CheckColor(options.BorderColor ?? "Black")),
                new XElement("Destination", new XAttribute("type", "object"), destination.Attribute("Self")!.Value)));
        Insert(element);
        return new Hyperlink(document, element);
    }

    /// <summary>
    /// The style applied to a new source: with <paramref name="style"/>, the text gets runs of its own in that style
    /// (InDesign's New Hyperlink "Character Style"; from memory, the sample applies none) and the source records it.
    /// </summary>
    private static string ApplyCharacterStyle(Story story, XElement first, XElement last, CharacterStyle? style)
    {
        if (style is null)
        {
            return IdmlNames.NoReference;
        }
        foreach (var run in TextRanges.IsolateRuns(first, last, story))
        {
            run.SetAttributeValue("AppliedCharacterStyle", style.Reference);
        }
        return style.Reference;
    }

    private string UniqueHyperlinkName(string? requested, string fallback)
    {
        var names = Map.Elements("Hyperlink").Select(element => element.Attribute("Name")?.Value).ToHashSet(StringComparer.Ordinal);
        if (requested is { Length: > 0 })
        {
            return names.Contains(requested) ? throw new IdmlException($"A hyperlink named \"{requested}\" exists already.") : requested;
        }
        var stem = fallback.Replace('\n', ' ').Trim();
        stem = stem.Length > 64 ? stem[..64] : stem.Length == 0 ? "Hyperlink" : stem;
        var name = stem;
        for (var number = 2; names.Contains(name); number++)
        {
            name = $"{stem} {number.ToString(CultureInfo.InvariantCulture)}";
        }
        return name;
    }

    /// <summary>The next <c>DestinationUniqueKey</c>: one more than any in the document.</summary>
    internal int NextKey()
    {
        var keys = Map.Descendants().Concat(document.Stories.SelectMany(story => story.Element.Descendants()))
            .Select(element => element.Attribute("DestinationUniqueKey")?.Value)
            .Select(value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key) ? key : 0);
        return keys.DefaultIfEmpty(0).Max() + 1;
    }

    /// <summary>
    /// The destination element for a target: a URL or page destination found or made in designmap.xml, a text anchor,
    /// or (bookmarks) a page item.
    /// </summary>
    internal XElement Destination(HyperlinkTarget target, bool forBookmark)
    {
        switch (target)
        {
            case UrlTarget url:
                return UrlDestination(url);
            case PageTarget page:
                return PageDestination(page, forBookmark);
            case AnchorTarget anchor:
                CheckSameDocument(anchor.Anchor.Document);
                if (anchor.Anchor.Element.Parent is null)
                {
                    throw new IdmlException($"Text anchor \"{anchor.Anchor.Name}\" was removed.");
                }
                return anchor.Anchor.Element;
            case ItemTarget item when forBookmark:
                CheckSameDocument(item.Item.Document);
                return item.Item.Element;
            case ItemTarget:
                throw new IdmlException("A hyperlink goes to a URL, a page or a text anchor; only bookmarks go to page items.");
            default:
                throw new ArgumentOutOfRangeException(nameof(target));
        }
    }

    private XElement UrlDestination(UrlTarget target)
    {
        var url = target.Address.Trim();
        if (url.Length == 0)
        {
            throw new IdmlException("The URL is empty.");
        }
        // An email address alone: InDesign's Email hyperlinks are URL destinations with a mailto: address (from memory:
        // the sample has none).
        if (!url.Contains(':', StringComparison.Ordinal) && url.Contains('@', StringComparison.Ordinal) && !url.Contains('/', StringComparison.Ordinal))
        {
            url = "mailto:" + url;
        }
        var existing = Map.Elements("HyperlinkURLDestination").ToList();
        if (target.Name is { Length: > 0 } name)
        {
            if (existing.FirstOrDefault(element => element.Attribute("Name")?.Value == name) is { } named)
            {
                return named.Attribute("DestinationURL")?.Value == url
                    ? named
                    : throw new IdmlException($"A URL destination named \"{name}\" exists already, for {named.Attribute("DestinationURL")?.Value}.");
            }
        }
        else if (existing.FirstOrDefault(element => element.Attribute("DestinationURL")?.Value == url && element.Attribute("Hidden")?.Value != "true") is { } shared)
        {
            return shared;
        }
        var destinationName = UniqueDestinationName("HyperlinkURLDestination", target.Name ?? url);
        var element = new XElement("HyperlinkURLDestination",
            new XAttribute("Self", "HyperlinkURLDestination/" + IdmlXml.EscapeSelfName(destinationName)),
            new XAttribute("DestinationUniqueKey", NextKey()),
            new XAttribute("Name", destinationName),
            new XAttribute("DestinationURL", url),
            new XAttribute("Hidden", "false"));
        Insert(element);
        return element;
    }

    private XElement PageDestination(PageTarget target, bool forBookmark)
    {
        CheckSameDocument(target.Page.Document);
        var existing = Map.Elements("HyperlinkPageDestination").ToList();
        var view = target.View;
        if (target.Name is { Length: > 0 } name && existing.FirstOrDefault(element => element.Attribute("Name")?.Value == name) is { } named)
        {
            return named.Attribute("DestinationPage")?.Value == target.Page.Id
                ? named
                : throw new IdmlException($"A page destination named \"{name}\" exists already, for another page.");
        }
        // A shared destination to the same page is reused (the sample's "Page three" bookmark reuses the hyperlink's).
        if (target.Name is null && existing.FirstOrDefault(element => element.Attribute("DestinationPage")?.Value == target.Page.Id
                && element.Attribute("Hidden")?.Value != "true"
                && (view is null || element.Attribute("ViewSetting")?.Value == view.ToString())) is { } shared)
        {
            return shared;
        }
        // A bookmark's own destination is hidden and named after it ("Bookmark 3" for the third, Fit in Window), a
        // hyperlink's is shared and named after the page (from memory: the sample's hyperlink destination has a name
        // its script gave).
        var hidden = forBookmark && target.Name is null;
        var stem = target.Name ?? (forBookmark
            ? "Bookmark " + (Map.Descendants("Bookmark").Count() + 1).ToString(CultureInfo.InvariantCulture)
            : "Page " + target.Page.Name);
        var destinationName = UniqueDestinationName("HyperlinkPageDestination", stem);
        var element = new XElement("HyperlinkPageDestination",
            new XAttribute("Self", "HyperlinkPageDestination/" + IdmlXml.EscapeSelfName(destinationName)),
            new XAttribute("Name", destinationName),
            new XAttribute("NameManually", "true"),
            new XAttribute("DestinationPage", target.Page.Id),
            new XAttribute("ViewSetting", (view ?? (forBookmark ? PageView.FitWindow : PageView.Fixed)).ToString()),
            new XAttribute("ViewPercentage", "100"),
            new XAttribute("Hidden", hidden ? "true" : "false"),
            new XAttribute("DestinationUniqueKey", NextKey()),
            new XElement(IdmlXml.Properties,
                new XElement("ViewBounds", new XAttribute("Top", "1e+256"), new XAttribute("Left", "1e+256"), new XAttribute("Bottom", "1e+256"), new XAttribute("Right", "1e+256"))));
        Insert(element);
        return element;
    }

    private string UniqueDestinationName(string kind, string stem)
    {
        var selves = Map.Elements(kind).Select(element => element.Attribute("Self")?.Value).ToHashSet(StringComparer.Ordinal);
        var name = stem;
        for (var number = 2; selves.Contains(kind + "/" + IdmlXml.EscapeSelfName(name)); number++)
        {
            name = $"{stem} {number.ToString(CultureInfo.InvariantCulture)}";
        }
        return name;
    }

    /// <summary>Puts a new designmap.xml element after the others of its kind, in the order InDesign keeps them.</summary>
    internal void Insert(XElement element)
    {
        var rank = Array.IndexOf(Order, element.Name.LocalName);
        for (var kind = rank; kind >= 0; kind--)
        {
            if (Map.Elements(Order[kind]).LastOrDefault() is { } last)
            {
                last.AddAfterSelf(element);
                return;
            }
        }
        for (var kind = rank + 1; kind < Order.Length; kind++)
        {
            if (Map.Elements(Order[kind]).FirstOrDefault() is { } next)
            {
                next.AddBeforeSelf(element);
                return;
            }
        }
        var anchor = Map.Elements(IdmlNames.PackagingNamespace + "Story").LastOrDefault()
            ?? Map.Elements(IdmlNames.PackagingNamespace + "BackingStory").LastOrDefault();
        if (anchor is null)
        {
            Map.Add(element);
        }
        else
        {
            anchor.AddAfterSelf(element);
        }
    }

    /// <summary>
    /// Refuses to delete <paramref name="runs"/> when they hold a text anchor that a hyperlink, cross-reference or
    /// bookmark outside them goes to: deleting the text would leave those going nowhere (they must be removed or
    /// retargeted first).
    /// </summary>
    internal void CheckAnchorsNotUsed(IEnumerable<XElement> runs)
    {
        var deleted = runs.ToList();
        foreach (var anchor in deleted.SelectMany(run => run.Descendants()).Where(element => element.Name.LocalName is "HyperlinkTextDestination" or "ParagraphDestination"))
        {
            var self = anchor.Attribute("Self")?.Value;
            // A hyperlink whose own text is deleted too goes with it; any other one would be left going nowhere.
            bool Survives(XElement link) =>
                ResolveSource(link.Attribute("Source")?.Value).Element is not { } source || !deleted.Any(run => run.Descendants().Contains(source));
            var users = Map.Elements("Hyperlink").Where(link => Hyperlink.TargetOf(link) == self && Survives(link))
                .Select(link => "hyperlink \"" + link.Attribute("Name")?.Value + "\"")
                .Concat(Map.Descendants("Bookmark").Where(bookmark => bookmark.Attribute("Destination")?.Value == self).Select(bookmark => "bookmark \"" + bookmark.Attribute("Name")?.Value + "\""))
                .ToList();
            if (users.Count > 0)
            {
                throw new IdmlException($"The text to delete holds text anchor \"{anchor.Attribute("Name")?.Value}\", which {string.Join(", ", users)} go(es) to; remove or retarget them first.");
            }
        }
    }

    /// <summary>Removes the hyperlinks whose text source is gone or holds no text any more, with their unused destinations.</summary>
    internal int RemoveSourceless()
    {
        var removed = 0;
        foreach (var story in document.Stories)
        {
            foreach (var empty in story.Element.Descendants().Where(element => element.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource" && !element.Descendants("Content").Any()).ToList())
            {
                TextRanges.Unwrap(empty);
            }
        }
        foreach (var link in Map.Elements("Hyperlink").ToList())
        {
            if (ResolveSource(link.Attribute("Source")?.Value).Element is null)
            {
                var target = Hyperlink.TargetOf(link);
                link.Remove();
                DropIfUnused(target);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>Whether a hyperlink or bookmark other than <paramref name="except"/> goes to the destination.</summary>
    internal bool IsUsed(string destination, XElement? except = null) =>
        Map.Elements("Hyperlink").Any(link => link != except && Hyperlink.TargetOf(link) == destination)
        || Map.Descendants("Bookmark").Any(bookmark => bookmark != except && bookmark.Attribute("Destination")?.Value == destination);

    /// <summary>Removes a URL or page destination in designmap.xml once nothing goes to it (text anchors stay: remove them by name).</summary>
    internal void DropIfUnused(string? destination)
    {
        if (destination is null || IsUsed(destination))
        {
            return;
        }
        Map.Elements().FirstOrDefault(element => element.Name.LocalName is "HyperlinkURLDestination" or "HyperlinkPageDestination"
            && element.Attribute("Self")?.Value == destination)?.Remove();
    }

    /// <summary>The element a destination reference names: in designmap.xml, in a story, or a page item.</summary>
    internal XElement? ResolveDestination(string? reference)
    {
        if (reference is null)
        {
            return null;
        }
        return Map.Elements().FirstOrDefault(element => element.Attribute("Self")?.Value == reference && element.Name.LocalName.Contains("Destination", StringComparison.Ordinal))
            ?? document.Stories.SelectMany(story => story.Element.Descendants())
                .FirstOrDefault(element => element.Name.LocalName is "HyperlinkTextDestination" or "ParagraphDestination" && element.Attribute("Self")?.Value == reference)
            ?? document.AllPageItemsWithMasters.FirstOrDefault(item => item.Id == reference)?.Element;
    }

    /// <summary>The source element of a hyperlink: a text or cross-reference source in a story, or a page item source.</summary>
    internal (XElement? Element, Story? Story) ResolveSource(string? self)
    {
        if (self is null)
        {
            return (null, null);
        }
        if (Map.Elements("HyperlinkPageItemSource").FirstOrDefault(element => element.Attribute("Self")?.Value == self) is { } itemSource)
        {
            return (itemSource, null);
        }
        foreach (var story in document.Stories)
        {
            if (story.Element.Descendants().FirstOrDefault(element => element.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource"
                    && element.Attribute("Self")?.Value == self) is { } textSource)
            {
                return (textSource, story);
            }
        }
        return (null, null);
    }
}

/// <summary>A hyperlink or cross-reference (<c>Hyperlink</c> in designmap.xml): its source, destination and look.</summary>
public sealed class Hyperlink : IdmlNode
{
    /// <summary>InDesign's interface colours, the values of <c>BorderColor</c> (from memory, except the four the sample uses).</summary>
    internal static readonly string[] Colors =
    [
        "Black", "Blue", "Red", "Green", "LightBlue", "Yellow", "Magenta", "Cyan", "Gray", "Orange", "DarkGreen", "Teal",
        "Tan", "Brown", "Violet", "Gold", "DarkBlue", "Pink", "Lavender", "BrickRed", "OliveGreen", "Peach", "Burgundy",
        "GrassGreen", "Ochre", "Purple", "LightGray",
    ];

    internal Hyperlink(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    private HyperlinkCatalog Catalog => Document.Hyperlinks;

    /// <summary>The name shown in InDesign's Hyperlinks panel (unique in the document).</summary>
    public string Name
    {
        get => GetAttribute("Name") ?? string.Empty;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            if (value != Name && Document.DesignMap.Elements("Hyperlink").Any(element => element.Attribute("Name")?.Value == value))
            {
                throw new IdmlException($"A hyperlink named \"{value}\" exists already.");
            }
            SetAttribute("Name", value);
        }
    }

    /// <summary>"text", "crossReference" or "pageItem"; "unknown" when the source is missing.</summary>
    public string Kind => SourceElement?.Name.LocalName switch
    {
        "HyperlinkTextSource" => "text",
        "CrossReferenceSource" => "crossReference",
        "HyperlinkPageItemSource" => "pageItem",
        _ => "unknown",
    };

    /// <summary>The source element (<c>HyperlinkTextSource</c>, <c>CrossReferenceSource</c>, <c>HyperlinkPageItemSource</c>).</summary>
    public XElement? SourceElement => Catalog.ResolveSource(GetAttribute("Source")).Element;

    /// <summary>The linked text (text and cross-reference sources).</summary>
    public string? Text => SourceElement is { Name.LocalName: not "HyperlinkPageItemSource" } source ? TextOps.GetText(source) : null;

    /// <summary>The page item a page item source links.</summary>
    public string? SourceItemId => SourceElement is { Name.LocalName: "HyperlinkPageItemSource" } source ? source.Attribute("SourcePageItem")?.Value : null;

    /// <summary>The destination's <c>Self</c>.</summary>
    public string? Target => TargetOf(Element);

    /// <summary>The URL of a URL destination.</summary>
    public string? Url => DestinationElement is { Name.LocalName: "HyperlinkURLDestination" } url ? url.Attribute("DestinationURL")?.Value : null;

    /// <summary>The page of a page destination.</summary>
    public Page? Page => DestinationElement is { Name.LocalName: "HyperlinkPageDestination" } page
        ? Document.Pages.FirstOrDefault(candidate => candidate.Id == page.Attribute("DestinationPage")?.Value)
        : null;

    /// <summary>The text anchor of a text or paragraph destination.</summary>
    public TextAnchor? Anchor => Target is { } target ? Catalog.FindAnchor(target) is { } anchor && anchor.Id == target ? anchor : null : null;

    /// <summary>A cross-reference's format.</summary>
    public CrossReferenceFormat? Format =>
        SourceElement is { Name.LocalName: "CrossReferenceSource" } source
            ? Catalog.Formats.FirstOrDefault(format => format.Id == source.Attribute("AppliedFormat")?.Value)
            : null;

    private XElement? DestinationElement => Catalog.ResolveDestination(Target);

    /// <summary>Visible Rectangle.</summary>
    public bool Visible
    {
        get => GetAttribute("Visible") == "true";
        set => SetAttribute("Visible", value ? "true" : "false");
    }

    public HyperlinkHighlight Highlight
    {
        get => Enum.TryParse<HyperlinkHighlight>(GetAttribute("Highlight"), out var value) ? value : HyperlinkHighlight.None;
        set => SetAttribute("Highlight", value.ToString());
    }

    public HyperlinkWidth Width
    {
        get => Enum.TryParse<HyperlinkWidth>(GetAttribute("Width"), out var value) ? value : HyperlinkWidth.Thin;
        set => SetAttribute("Width", value.ToString());
    }

    /// <summary>Dashed border (<c>BorderStyle="Dashed"</c>) instead of solid.</summary>
    public bool Dashed
    {
        get => GetAttribute("BorderStyle") == "Dashed";
        set => SetAttribute("BorderStyle", value ? "Dashed" : "Solid");
    }

    /// <summary>The border's interface colour (<c>Properties/BorderColor</c>).</summary>
    public string BorderColor
    {
        get => Element.Element(IdmlXml.Properties)?.Element("BorderColor")?.Value is { Length: > 0 } color ? color : "Black";
        set
        {
            var properties = Element.Element(IdmlXml.Properties) ?? new XElement(IdmlXml.Properties);
            if (properties.Parent is null)
            {
                Element.AddFirst(properties);
            }
            var border = properties.Element("BorderColor");
            if (border is null)
            {
                border = new XElement("BorderColor");
                properties.AddFirst(border);
            }
            border.ReplaceAll(new XAttribute("type", "enumeration"), CheckColor(value));
        }
    }

    internal static string CheckColor(string color) =>
        Colors.FirstOrDefault(name => string.Equals(name, color, StringComparison.OrdinalIgnoreCase))
            ?? throw new IdmlException($"Unknown border colour \"{color}\" (InDesign's colours: {string.Join(", ", Colors)}).");

    internal static string? TargetOf(XElement hyperlink) =>
        hyperlink.Element(IdmlXml.Properties)?.Element("Destination")?.Value ?? hyperlink.Attribute("Destination")?.Value;

    /// <summary>
    /// Points the hyperlink at another destination. The old URL or page destination is removed when nothing else goes
    /// to it. A cross-reference goes to text anchors only, and its text is generated again.
    /// </summary>
    public void SetTarget(HyperlinkTarget target, Func<TextAnchor, Page?>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var crossReference = Kind == "crossReference";
        if (crossReference && target is not AnchorTarget)
        {
            throw new IdmlException($"Cross-reference \"{Name}\" goes to a text anchor; remove it and add a hyperlink for other destinations.");
        }
        var old = Target;
        var destination = Catalog.Destination(target, forBookmark: false);
        var properties = Element.Element(IdmlXml.Properties) ?? new XElement(IdmlXml.Properties);
        if (properties.Parent is null)
        {
            Element.Add(properties);
        }
        var reference = properties.Element("Destination");
        if (reference is null)
        {
            reference = new XElement("Destination");
            properties.Add(reference);
        }
        reference.ReplaceAll(new XAttribute("type", "object"), destination.Attribute("Self")!.Value);
        Element.Attribute("Destination")?.Remove();
        SetAttribute("DestinationUniqueKey", destination.Attribute("DestinationUniqueKey")?.Value ?? "0");
        if (old != Target)
        {
            Catalog.DropIfUnused(old);
        }
        if (crossReference)
        {
            Catalog.UpdateCrossReferences(locate, this);
        }
    }

    /// <summary>Gives a cross-reference another format and generates its text again.</summary>
    public void SetFormat(string format, Func<TextAnchor, Page?>? locate = null)
    {
        if (SourceElement is not { Name.LocalName: "CrossReferenceSource" } source)
        {
            throw new IdmlException($"Hyperlink \"{Name}\" is not a cross-reference.");
        }
        source.SetAttributeValue("AppliedFormat", Catalog.RequireFormat(format).Id);
        Catalog.UpdateCrossReferences(locate, this);
    }

    /// <summary>
    /// Removes the hyperlink. Its text stays as plain text (a cross-reference keeps the text it generated, as InDesign
    /// does when a cross-reference is deleted), a page item stops being a source, and its URL or page destination goes
    /// when nothing else uses it. Text anchors stay until removed themselves.
    /// </summary>
    public void Remove()
    {
        var target = Target;
        var source = GetAttribute("Source");
        Element.Remove();
        if (source is not null && !Document.DesignMap.Elements("Hyperlink").Any(link => link.Attribute("Source")?.Value == source))
        {
            switch (Catalog.ResolveSource(source).Element)
            {
                case { Name.LocalName: "HyperlinkPageItemSource" } itemSource:
                    itemSource.Remove();
                    break;
                case { } textSource:
                    TextRanges.Unwrap(textSource);
                    break;
            }
        }
        Catalog.DropIfUnused(target);
    }
}

/// <summary>A named place in a story's text that hyperlinks, cross-references and bookmarks go to.</summary>
public sealed class TextAnchor : IdmlNode
{
    internal TextAnchor(IdmlDocument document, XElement element, Story story)
        : base(document, element)
    {
        Story = story;
    }

    public Story Story { get; }

    public string Name => GetAttribute("Name") ?? string.Empty;

    /// <summary>A paragraph destination (cross-references to a paragraph), not a text anchor.</summary>
    public bool IsParagraph => Element.Name.LocalName == "ParagraphDestination";

    /// <summary>The text of the paragraph the anchor is in.</summary>
    public string ParagraphText => CrossReferenceText.ParagraphText(Story, Element);

    /// <summary>Removes the anchor. Hyperlinks, cross-references and bookmarks going to it must be removed first.</summary>
    public void Remove()
    {
        var users = Document.DesignMap.Elements("Hyperlink").Where(link => Hyperlink.TargetOf(link) == Id).Select(link => "hyperlink \"" + link.Attribute("Name")?.Value + "\"")
            .Concat(Document.DesignMap.Descendants("Bookmark").Where(bookmark => bookmark.Attribute("Destination")?.Value == Id).Select(bookmark => "bookmark \"" + bookmark.Attribute("Name")?.Value + "\""))
            .ToList();
        if (users.Count > 0)
        {
            throw new IdmlException($"Text anchor \"{Name}\" is used by {string.Join(", ", users)}; remove or retarget them first.");
        }
        TextRanges.RemoveMarker(Element);
    }
}

/// <summary>A bookmark (<c>Bookmark</c> in designmap.xml, nested for the outline's levels): what the PDF outline shows.</summary>
public sealed class Bookmark : IdmlNode
{
    internal Bookmark(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    public string Name
    {
        get => GetAttribute("Name") ?? string.Empty;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            SetAttribute("Name", value);
        }
    }

    /// <summary>The bookmark it is nested under, or null at the top level.</summary>
    public Bookmark? Parent => Element.Parent is { Name.LocalName: "Bookmark" } parent ? new Bookmark(Document, parent) : null;

    public IReadOnlyList<Bookmark> Children => Element.Elements("Bookmark").Select(child => new Bookmark(Document, child)).ToList();

    /// <summary>The destination's <c>Self</c> (a page destination, a text anchor, or a page item's id).</summary>
    public string? Target => GetAttribute("Destination");

    /// <summary>The page of a page destination.</summary>
    public Page? Page => Document.Hyperlinks.ResolveDestination(Target) is { Name.LocalName: "HyperlinkPageDestination" } page
        ? Document.Pages.FirstOrDefault(candidate => candidate.Id == page.Attribute("DestinationPage")?.Value)
        : null;

    /// <summary>The text anchor it goes to.</summary>
    public TextAnchor? Anchor => Target is { } target && Document.Hyperlinks.FindAnchor(target) is { } anchor && anchor.Id == target ? anchor : null;

    /// <summary>The page item it goes to.</summary>
    public string? ItemId => Document.Hyperlinks.ResolveDestination(Target) is { } element && element.Name.LocalName is not ("HyperlinkPageDestination" or "HyperlinkTextDestination" or "ParagraphDestination")
        ? Target
        : null;

    /// <summary>Points the bookmark elsewhere; its old hidden page destination goes when nothing else uses it.</summary>
    public void SetTarget(HyperlinkTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target is UrlTarget)
        {
            throw new IdmlException("A bookmark goes to a page, a text anchor or a page item, not to a URL.");
        }
        var old = Target;
        var destination = Document.Hyperlinks.Destination(target, forBookmark: true);
        SetAttribute("Destination", destination.Attribute("Self")!.Value);
        if (old != Target)
        {
            Document.Hyperlinks.DropIfUnused(old);
        }
    }

    /// <summary>
    /// Moves the bookmark under <paramref name="parent"/> (null: the top level), at <paramref name="index"/> among its
    /// new siblings (default last). Its children move with it.
    /// </summary>
    public void Move(Bookmark? parent, int? index = null) => Place(parent, index, adding: false);

    internal void Place(Bookmark? parent, int? index, bool adding)
    {
        if (parent is not null && (parent.Element == Element || parent.Element.Ancestors().Contains(Element)))
        {
            throw new IdmlException($"Bookmark \"{Name}\" cannot go under itself.");
        }
        var container = parent?.Element ?? Document.DesignMap;
        if (!adding)
        {
            Element.Remove();
        }
        var siblings = container.Elements("Bookmark").ToList();
        if (index is < 0 || index > siblings.Count)
        {
            throw new IdmlException(IdmlErrorKind.NotFound, $"Index {index} is out of range: there are {siblings.Count} bookmark(s) at that level.");
        }
        var at = index ?? siblings.Count;
        if (at < siblings.Count)
        {
            siblings[at].AddBeforeSelf(Element);
        }
        else if (siblings.Count > 0)
        {
            siblings[^1].AddAfterSelf(Element);
        }
        else if (parent is not null)
        {
            parent.Element.Add(Element);
        }
        else
        {
            Document.Hyperlinks.Insert(Element);
        }
    }

    /// <summary>Removes the bookmark and those nested under it; hidden page destinations nothing else uses go too.</summary>
    public void Remove()
    {
        var targets = Element.DescendantsAndSelf("Bookmark").Select(bookmark => bookmark.Attribute("Destination")?.Value).ToList();
        Element.Remove();
        foreach (var target in targets)
        {
            Document.Hyperlinks.DropIfUnused(target);
        }
    }
}

/// <summary>A cross-reference format (<c>CrossReferenceFormat</c>): the building blocks of the text a cross-reference shows.</summary>
public sealed class CrossReferenceFormat : IdmlNode
{
    internal CrossReferenceFormat(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    public string Name => GetAttribute("Name") ?? string.Empty;
}
