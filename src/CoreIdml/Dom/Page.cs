using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>
/// A page. Methods that add items take rectangles in page coordinates: origin at the page's top-left corner,
/// points, y growing downwards.
/// </summary>
public sealed class Page : IdmlNode
{
    internal Page(IdmlDocument document, Spread spread, XElement element)
        : base(document, element)
    {
        Spread = spread;
    }

    public Spread Spread { get; }

    /// <summary>The page label as shown in the Pages panel ("1", "2", "iv", ...).</summary>
    public string Name => GetAttribute("Name") ?? string.Empty;

    /// <summary>Position of this page in the whole document (0-based).</summary>
    public int Index => Document.Pages.ToList().FindIndex(page => page.Id == Id);

    public Size Size
    {
        get
        {
            var bounds = IdmlXml.ParseList(GetAttribute("GeometricBounds"));
            return bounds.Length == 4 ? new Size(bounds[3] - bounds[1], bounds[2] - bounds[0]) : Document.PageSize;
        }
    }

    /// <summary>
    /// The master spread applied to this page, if any (<c>AppliedMaster</c>: the master's id, or <c>n</c> for [None]).
    /// On a master's own page it is the master that master is based on. Applying another master resets
    /// <see cref="MasterPageTransform"/> and drops the page's overrides: the overriding copies stay on the page as
    /// ordinary items, as in InDesign.
    /// </summary>
    public MasterSpread? AppliedMaster
    {
        get
        {
            var id = GetAttribute("AppliedMaster");
            return string.IsNullOrEmpty(id) || id == IdmlNames.NoReference ? null : Document.MasterSpreads.FirstOrDefault(master => master.Id == id);
        }
        set
        {
            if (value is not null && value.Document != Document)
            {
                throw new IdmlException("The master belongs to another document.");
            }
            if (value is not null && Spread is MasterSpread own && value.IsBasedOn(own))
            {
                throw new IdmlException($"Master '{own.Name}' cannot be based on '{value.Name}': that master {(value.Id == own.Id ? "is itself" : "is based on it")}.");
            }
            var id = value?.Id ?? IdmlNames.NoReference;
            if (GetAttribute("AppliedMaster") == id)
            {
                return;
            }
            SetAttribute("AppliedMaster", id);
            SetAttribute("MasterPageTransform", Matrix.Identity.ToString());
            SetAttribute("OverrideList", string.Empty);
        }
    }

    /// <summary>Extra transform applied to master items on this page (<c>MasterPageTransform</c>).</summary>
    public Matrix MasterPageTransform => Matrix.Parse(GetAttribute("MasterPageTransform"));

    /// <summary>
    /// The page of <see cref="AppliedMaster"/> drawn behind this one: in a two-page master, its left page for left
    /// pages and its right page for the others; a one-page master's only page for every page (01-doc-masters p6 applies
    /// the one-page C-Master to a left page of a facing document).
    /// </summary>
    public Page? MasterPage => MasterPageFor(AppliedMaster);

    /// <summary>
    /// Maps the spread coordinates of <see cref="MasterPage"/>'s master to this page's spread coordinates: out of the
    /// master page, through <see cref="MasterPageTransform"/>, onto this page. Identity-like (a translation) unless the
    /// master's page size differs from this page's and InDesign stored a scaling transform.
    /// </summary>
    public Matrix MasterToPage => MasterPage is { } masterPage ? MasterToPageVia(masterPage) : Matrix.Identity;

    /// <summary>
    /// The master items shown on this page, back to front: the items of the masters it is based on first, then its
    /// master's own, each on the master page drawn behind this page (<see cref="MasterPage"/>). Items this page
    /// overrides (or overrode and then deleted or detached) are left out, as are the items the masters themselves
    /// override, and every item when the spread hides master items (<see cref="Spread.ShowMasterItems"/>).
    /// </summary>
    public IReadOnlyList<PageItem> MasterItems => [.. MasterLayers().SelectMany(layer => layer.Items)];

    /// <summary>
    /// Copies a master item onto this page as an override, as InDesign's Override does: the copy sits where the master
    /// draws it, the master item stops showing on this page, and the page's <c>OverrideList</c> pairs the master
    /// item's id with the copy's (01-doc-masters p7: <c>OverrideList="… u33e u675"</c>, the copy u675 a plain item on
    /// the document spread, with the master item's name and no <c>AllowOverrides</c>). A text frame gets its own copy
    /// of its story. Overriding an item twice returns the existing copy.
    /// </summary>
    public PageItem OverrideMasterItem(PageItem masterItem)
    {
        ArgumentNullException.ThrowIfNull(masterItem);
        var overrides = MasterOverrides;
        if (overrides.FirstOrDefault(pair => pair.Master == masterItem.Id) is { Master: not null } existing)
        {
            return existing.Override is { } overrideId && Spread.AllPageItems.FirstOrDefault(item => item.Id == overrideId) is { } copy
                ? copy
                : throw new IdmlException($"Master item {masterItem.Id} was overridden on this page and then deleted or detached.");
        }
        if (masterItem.Parent is not null)
        {
            throw new IdmlException($"Item {masterItem.Id} is inside a group; override the group instead.");
        }
        var layer = MasterLayers().Find(layer => layer.Items.Exists(item => item.Element == masterItem.Element));
        if (layer.MasterPage is null)
        {
            throw new IdmlException($"Item {masterItem.Id} is not a master item shown on page {Name}.");
        }
        var element = Document.CopyItemElement(masterItem);
        element.Attribute("AllowOverrides")?.Remove();
        element.SetAttributeValue("ItemTransform", masterItem.Transform.Then(MasterToPageVia(layer.MasterPage)).ToString());
        // InDesign puts the override at the back of the page's items (01-doc-masters spreads u1f0 and u233: first).
        if (Spread.Element.Elements().FirstOrDefault(child => PageItem.IsPageItemKind(child.Name.LocalName)) is { } first)
        {
            first.AddBeforeSelf(element);
        }
        else
        {
            Spread.Element.Add(element);
        }
        var list = GetAttribute("OverrideList");
        var pair = masterItem.Id + " " + element.Attribute("Self")!.Value;
        SetAttribute("OverrideList", string.IsNullOrWhiteSpace(list) ? pair : list.Trim() + " " + pair);
        return PageItem.TryWrap(Document, Spread, element)!;
    }

    /// <summary>
    /// The page's overrides of master items, from <c>OverrideList</c>: InDesign writes it as pairs of ids, the master
    /// item and the page item that overrides it, or <c>n</c> when the override was deleted or detached (01-doc-masters:
    /// p2 <c>"uf0 u3bd"</c>, p8 <c>"u2ed u531 u326 n"</c> after deleting the override of u326, p9 <c>"… u33e n"</c>
    /// after detaching u33e's).
    /// </summary>
    internal IReadOnlyList<(string Master, string? Override)> MasterOverrides => ParseOverrides(GetAttribute("OverrideList"));

    internal static List<(string Master, string? Override)> ParseOverrides(string? list)
    {
        var ids = (list ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pairs = new List<(string, string?)>(ids.Length / 2 + 1);
        for (var i = 0; i < ids.Length; i += 2)
        {
            var copy = i + 1 < ids.Length ? ids[i + 1] : null;
            pairs.Add((ids[i], copy == IdmlNames.NoReference ? null : copy));
        }
        return pairs;
    }

    internal static string FormatOverrides(IEnumerable<(string Master, string? Override)> pairs) =>
        string.Join(' ', pairs.Select(pair => pair.Master + " " + (pair.Override ?? IdmlNames.NoReference)));

    /// <summary>
    /// The masters drawn behind this page, furthest based-on master first, each with its master page and the items
    /// it shows here. A master's items overridden by this page, or by the page of a master based on it, are left out.
    /// </summary>
    internal List<(MasterSpread Master, Page MasterPage, List<PageItem> Items)> MasterLayers()
    {
        var layers = new List<(MasterSpread, Page, List<PageItem>)>();
        if (!Spread.ShowMasterItems)
        {
            return layers;
        }
        var (chain, hidden) = MasterChain();
        foreach (var (master, masterPage) in chain)
        {
            var area = masterPage.SpreadBounds;
            var items = master.PageItems.Where(item => !hidden.Contains(item.Id) && Intersects(item.SpreadBounds, area)).ToList();
            layers.Add((master, masterPage, items));
        }
        return layers;
    }

    /// <summary>
    /// The masters behind this page, furthest based-on master first, each with the master page drawn for this page
    /// (whatever the spread's Hide Master Items), and the ids of the master items not shown here: those this page
    /// overrides and those the pages of the masters in between override (B-Master's pages override A-Master's primary
    /// text frame in 01-doc-masters, so no page applying B shows it).
    /// </summary>
    internal (List<(MasterSpread Master, Page MasterPage)> Chain, HashSet<string> Hidden) MasterChain()
    {
        var hidden = MasterOverrides.Select(pair => pair.Master).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var chain = new List<(MasterSpread, Page)>();
        // InDesign has no limit on the depth; ten covers real documents and stops a damaged loop.
        for (var master = AppliedMaster; master is not null && seen.Add(master.Id) && chain.Count < 10;)
        {
            if (MasterPageFor(master) is not { } masterPage)
            {
                break;
            }
            chain.Add((master, masterPage));
            hidden.UnionWith(masterPage.MasterOverrides.Select(pair => pair.Master));
            master = masterPage.AppliedMaster;
        }
        chain.Reverse();
        return (chain, hidden);
    }

    private Page? MasterPageFor(MasterSpread? master)
    {
        if (master is null)
        {
            return null;
        }
        var pages = master.Pages;
        return pages.Count == 0 ? null : pages.Count > 1 && !IsLeftPage ? pages[^1] : pages[0];
    }

    private Matrix MasterToPageVia(Page masterPage) => masterPage.Transform.Inverse().Then(MasterPageTransform).Then(Transform);

    /// <summary>The rectangles overlap (an item that only touches the master page's edge, from the other page of a facing master, is not on it).</summary>
    private static bool Intersects(Rect a, Rect b) => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    /// <summary>Left page of a facing-pages spread.</summary>
    public bool IsLeftPage => Transform.Tx < 0 && Document.FacingPages;

    public Matrix Transform => Matrix.Parse(GetAttribute("ItemTransform"));

    /// <summary>The page rectangle in spread coordinates.</summary>
    public Rect SpreadBounds
    {
        get
        {
            var bounds = IdmlXml.ParseList(GetAttribute("GeometricBounds"));
            var (top, left, bottom, right) = bounds.Length == 4 ? (bounds[0], bounds[1], bounds[2], bounds[3]) : (0d, 0d, Size.Height, Size.Width);
            var transform = Transform;
            var topLeft = transform.Apply(new Point(left, top));
            var bottomRight = transform.Apply(new Point(right, bottom));
            return Rect.FromEdges(
                Math.Min(topLeft.X, bottomRight.X), Math.Min(topLeft.Y, bottomRight.Y),
                Math.Max(topLeft.X, bottomRight.X), Math.Max(topLeft.Y, bottomRight.Y));
        }
    }

    public Spacing Margins
    {
        get
        {
            var margins = Element.Element("MarginPreference");
            double Read(string name) => IdmlXml.ParseDouble(margins?.Attribute(name)?.Value) ?? 0;
            return new Spacing(Read("Top"), Read("Right"), Read("Bottom"), Read("Left"));
        }
        set
        {
            var margins = Element.Element("MarginPreference");
            if (margins is null)
            {
                margins = new XElement("MarginPreference");
                Element.Add(margins);
            }
            // A damaged ColumnCount (0 or negative) is read as one column, as InDesign does.
            var columns = int.TryParse(margins.Attribute("ColumnCount")?.Value, CultureInfo.InvariantCulture, out var count) && count >= 1 ? count : 1;
            var gutter = IdmlXml.ParseDouble(margins.Attribute("ColumnGutter")?.Value) ?? 12;
            IdmlDocument.SetMargins(margins, value, columns, gutter, Size.Width);
        }
    }

    /// <summary>The area inside the margins, in page coordinates.</summary>
    public Rect ContentBounds
    {
        get
        {
            var margins = Margins;
            var size = Size;
            return new Rect(margins.Left, margins.Top, size.Width - margins.Left - margins.Right, size.Height - margins.Top - margins.Bottom);
        }
    }

    /// <summary>
    /// Page items whose centre lies on this page. Each item belongs to one page only: an item centred exactly on the
    /// edge two pages share (the spine of a facing spread) belongs to the first of them.
    /// </summary>
    public IReadOnlyList<PageItem> PageItems
    {
        get
        {
            var bounds = SpreadBounds;
            // Pages of a spread do not overlap: only a centre on this page's edge can be on an earlier page as well.
            List<Rect>? earlier = null;
            return Spread.PageItems.Where(item =>
            {
                var center = item.SpreadBounds.Center;
                if (!bounds.Contains(center))
                {
                    return false;
                }
                if (center.X > bounds.Left && center.X < bounds.Right && center.Y > bounds.Top && center.Y < bounds.Bottom)
                {
                    return true;
                }
                earlier ??= Spread.Pages.TakeWhile(page => page.Element != Element).Select(page => page.SpreadBounds).ToList();
                return !earlier.Exists(other => other.Contains(center));
            }).ToList();
        }
    }

    /// <summary>Converts a page rectangle into the spread coordinates IDML stores.</summary>
    public Rect ToSpread(Rect pageRect)
    {
        var origin = SpreadBounds;
        return pageRect.Offset(origin.X, origin.Y);
    }

    /// <summary>Converts spread coordinates into page coordinates.</summary>
    public Rect FromSpread(Rect spreadRect)
    {
        var origin = SpreadBounds;
        return spreadRect.Offset(-origin.X, -origin.Y);
    }

    /// <summary>Adds an empty text frame with a new story.</summary>
    public TextFrame AddTextFrame(Rect bounds, string? name = null) => AddTextFrame(bounds, name, out _);

    private TextFrame AddTextFrame(Rect bounds, string? name, out Story story)
    {
        story = Document.CreateStory();
        var element = NewItem("TextFrame", bounds, name, IdmlNames.NormalTextFrameStyle, PathGeometry.Rectangle(bounds.Width, bounds.Height));
        element.SetAttributeValue("ParentStory", story.Id);
        element.SetAttributeValue("PreviousTextFrame", IdmlNames.NoReference);
        element.SetAttributeValue("NextTextFrame", IdmlNames.NoReference);
        element.SetAttributeValue("ContentType", "TextType");
        element.Add(new XElement("TextFramePreference",
            new XAttribute("TextColumnCount", "1"),
            new XAttribute("TextColumnFixedWidth", IdmlXml.Format(bounds.Width)),
            new XAttribute("UseFixedColumnWidth", "false"),
            new XAttribute("VerticalJustification", "TopAlign")));
        return (TextFrame)Append(element);
    }

    /// <summary>Adds a text frame holding plain text ("\n" separates paragraphs).</summary>
    public TextFrame AddText(Rect bounds, string text, ParagraphStyle? style = null, string? name = null)
    {
        // The new story is the frame's story (fresh id), no need to look it up.
        var frame = AddTextFrame(bounds, name, out var story);
        story.SetText(text, style);
        return frame;
    }

    public GraphicFrame AddRectangle(Rect bounds, ShapeStyle? style = null, string? name = null)
    {
        var element = NewItem("Rectangle", bounds, name, IdmlNames.NormalGraphicsFrameStyle, PathGeometry.Rectangle(bounds.Width, bounds.Height));
        element.SetAttributeValue("ContentType", "Unassigned");
        var item = (GraphicFrame)Append(element);
        item.ApplyStyle(style);
        return item;
    }

    public GraphicFrame AddEllipse(Rect bounds, ShapeStyle? style = null, string? name = null)
    {
        var element = NewItem("Oval", bounds, name, IdmlNames.NormalGraphicsFrameStyle, PathGeometry.Ellipse(bounds.Width, bounds.Height));
        element.SetAttributeValue("ContentType", "Unassigned");
        var item = (GraphicFrame)Append(element);
        item.ApplyStyle(style);
        return item;
    }

    /// <summary>Adds a straight line between two points in page coordinates.</summary>
    public GraphicLine AddLine(Point from, Point to, ShapeStyle? style = null, string? name = null)
    {
        var bounds = Rect.FromEdges(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Max(from.X, to.X), Math.Max(from.Y, to.Y));
        var center = bounds.Center;
        var geometry = PathGeometry.Line(new Point(from.X - center.X, from.Y - center.Y), new Point(to.X - center.X, to.Y - center.Y));
        var element = NewItem("GraphicLine", bounds, name, IdmlNames.NormalGraphicsFrameStyle, geometry);
        var item = (GraphicLine)Append(element);
        item.ApplyStyle(style ?? new ShapeStyle { Stroke = Swatch.Black, StrokeWeight = 1 });
        return item;
    }

    /// <summary>
    /// Adds a frame holding an image read from a local file (size and resolution come from its header): a JPEG, PNG,
    /// TIFF or PSD, or the first page of a PDF or PDF-compatible Illustrator file (see <see cref="GraphicFrame.PlaceFile"/>).
    /// Image frames have no stroke, as in InDesign (its "[Normal Graphics Frame]" style would draw a 1 pt black border);
    /// call <see cref="PageItem.ApplyStyle"/> on the result to give one a border.
    /// </summary>
    public GraphicFrame AddImage(Rect bounds, string imagePath, ImageFit fit = ImageFit.Fill, string? name = null)
    {
        if (!PdfInfo.IsPdf(imagePath))
        {
            return AddImage(bounds, ImageSource.FromFile(imagePath), fit, name);
        }
        var frame = AddRectangle(bounds, new ShapeStyle { Fill = Swatch.None, Stroke = Swatch.None }, name);
        frame.PlaceFile(imagePath, fit);
        return frame;
    }

    public GraphicFrame AddImage(Rect bounds, ImageSource image, ImageFit fit = ImageFit.Fill, string? name = null)
    {
        var frame = AddRectangle(bounds, new ShapeStyle { Fill = Swatch.None, Stroke = Swatch.None }, name);
        frame.PlaceImage(image, fit);
        return frame;
    }

    /// <summary>
    /// Adds a frame holding a JPEG, PNG, TIFF or PSD file turned and cropped by <paramref name="crop"/> (see
    /// <see cref="AddImage(Rect, ImageSource, ImageFit, ImageCrop, string?)"/>).
    /// </summary>
    public GraphicFrame AddImage(Rect bounds, string imagePath, ImageFit fit, ImageCrop crop, string? name = null)
    {
        if (PdfInfo.IsPdf(imagePath))
        {
            if (!crop.IsNone)
            {
                throw new IdmlException("Only images can be turned and cropped in their frame, not PDF pages.");
            }
            return AddImage(bounds, imagePath, fit, name);
        }
        return AddImage(bounds, ImageSource.FromFile(imagePath), fit, crop, name);
    }

    /// <summary>
    /// Adds a frame holding <paramref name="image"/>, turned and cropped by <paramref name="crop"/> and fitted into
    /// <paramref name="bounds"/> (see <see cref="GraphicFrame.PlaceImage(ImageSource, ImageFit, ImageCrop)"/>). With an
    /// <see cref="ImageCrop.Area"/>, the frame shrinks to where the part shown lands when that is smaller than
    /// <paramref name="bounds"/> (<see cref="ImageFit.Fit"/>, or actual size), so the rest of the image stays hidden.
    /// </summary>
    public GraphicFrame AddImage(Rect bounds, ImageSource image, ImageFit fit, ImageCrop crop, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        // Before the frame is added: a wrong turn or crop leaves the page as it was.
        crop.Check();
        var shown = crop.Area is null ? bounds : GraphicFrame.CoveredBounds(bounds, image, fit, crop);
        var frame = AddRectangle(shown, new ShapeStyle { Fill = Swatch.None, Stroke = Swatch.None }, name);
        frame.PlaceImage(image, fit, crop);
        return frame;
    }

    private XElement NewItem(string kind, Rect pageBounds, string? name, string objectStyle, XElement geometry)
    {
        var spreadBounds = ToSpread(pageBounds);
        var center = spreadBounds.Center;
        return new XElement(kind,
            new XAttribute("Self", Document.NewId()),
            new XAttribute("ItemLayer", Document.ActiveLayerId),
            new XAttribute("Locked", "false"),
            new XAttribute("AppliedObjectStyle", objectStyle),
            new XAttribute("Visible", "true"),
            new XAttribute("Name", string.IsNullOrEmpty(name) ? IdmlNames.EmptyString : name),
            new XAttribute("ItemTransform", Matrix.Translation(center.X, center.Y).ToString()),
            new XElement("Properties", geometry));
    }

    private PageItem Append(XElement element)
    {
        Spread.Element.Add(element);
        return PageItem.TryWrap(Document, Spread, element)!;
    }
}
