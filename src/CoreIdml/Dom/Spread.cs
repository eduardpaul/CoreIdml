using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>A spread: one or two pages plus the page items laid out on them, stored in its own package part.</summary>
public class Spread : IdmlNode
{
    internal Spread(IdmlDocument document, string partPath, XElement element)
        : base(document, element)
    {
        PartPath = partPath;
    }

    /// <summary>Package path of the part holding this spread (e.g. <c>Spreads/Spread_u1f0.xml</c>).</summary>
    public string PartPath { get; }

    public Matrix Transform => Matrix.Parse(GetAttribute("ItemTransform"));

    /// <summary>
    /// Whether the pages of this spread show their master's items (<c>Spread@ShowMasterItems</c>; InDesign's Hide/Show
    /// Master Items, a per-spread switch: 01-doc-masters p10 and p11 share one spread with it off).
    /// </summary>
    public bool ShowMasterItems
    {
        get => GetAttribute("ShowMasterItems") != "false";
        set => SetAttribute("ShowMasterItems", value ? "true" : "false");
    }

    public IReadOnlyList<Page> Pages => Element.Elements("Page").Select(page => new Page(Document, this, page)).ToList();

    /// <summary>Top-level page items in z-order (back to front).</summary>
    public IReadOnlyList<PageItem> PageItems =>
        Element.Elements().Select(element => PageItem.TryWrap(Document, this, element)).OfType<PageItem>().ToList();

    /// <summary>Every page item, including items nested inside groups.</summary>
    public IEnumerable<PageItem> AllPageItems => PageItems.SelectMany(item => item.SelfAndDescendants());

    /// <summary>
    /// The text frames in <see cref="AllPageItems"/> order (only those of <paramref name="storyId"/> when given),
    /// walking the XML the same way (into groups and frames) without wrapping every other item.
    /// </summary>
    internal List<TextFrame> TextFrames(string? storyId = null)
    {
        var frames = new List<TextFrame>();
        CollectTextFrames(Element, storyId, frames);
        return frames;
    }

    private void CollectTextFrames(XElement container, string? storyId, List<TextFrame> output)
    {
        foreach (var child in container.Elements())
        {
            var kind = child.Name.LocalName;
            if (!PageItem.IsPageItemKind(kind))
            {
                continue;
            }
            if (kind is "TextFrame" or "EndnoteTextFrame" && (storyId is null || (child.Attribute("ParentStory")?.Value ?? string.Empty) == storyId))
            {
                output.Add(new TextFrame(Document, this, child));
            }
            if (PageItem.HoldsItems(kind))
            {
                CollectTextFrames(child, storyId, output);
            }
        }
    }

    internal Page AppendPage(double x, Size size, MasterSpread? master, string? name = null)
    {
        var pages = Element.Elements("Page").ToList();
        var page = new XElement("Page",
            new XAttribute("Self", Document.NewId()),
            new XAttribute("GeometricBounds", IdmlXml.FormatList(0, 0, size.Height, size.Width)),
            new XAttribute("ItemTransform", Matrix.Translation(x, -size.Height / 2).ToString()),
            new XAttribute("Name", name ?? NextPageName()),
            new XAttribute("AppliedTrapPreset", "TrapPreset/$ID/kDefaultTrapStyleName"),
            new XAttribute("OverrideList", string.Empty),
            new XAttribute("AppliedMaster", master?.Id ?? IdmlNames.NoReference),
            new XAttribute("MasterPageTransform", Matrix.Identity.ToString()),
            new XAttribute("TabOrder", string.Empty),
            new XAttribute("GridStartingPoint", "TopOutside"),
            new XAttribute("UseMasterGrid", "true"),
            new XElement("Properties", new XElement("PageColor", new XAttribute("type", "enumeration"), "UseMasterColor")));

        var margins = Document.DefaultMarginPreference is { } defaults
            ? new XElement(defaults)
            : new XElement("MarginPreference");
        if (Document.DefaultMarginPreference is null)
        {
            IdmlDocument.SetMargins(margins, Spacing.All(36), 1, 12, size.Width);
        }
        page.Add(margins);

        // Pages come before page items; a new page goes right after the last existing page.
        if (pages.Count > 0)
        {
            pages[^1].AddAfterSelf(page);
        }
        else if (Element.Elements().FirstOrDefault(element => element.Name.LocalName is not ("Properties" or "FlattenerPreference")) is { } firstItem)
        {
            firstItem.AddBeforeSelf(page);
        }
        else
        {
            Element.Add(page);
        }

        var count = pages.Count + 1;
        SetAttribute("PageCount", count.ToString(CultureInfo.InvariantCulture));
        if (this is not MasterSpread)
        {
            SetAttribute("BindingLocation", Document.FacingPages && (count == 2 || x < 0) ? "1" : "0");
        }
        return new Page(Document, this, page);
    }

    private string NextPageName()
    {
        var pages = Document.Pages;
        var lastName = pages.Count > 0 ? pages[^1].Name : null;
        return int.TryParse(lastName, CultureInfo.InvariantCulture, out var number)
            ? (number + 1).ToString(CultureInfo.InvariantCulture)
            : (Document.Pages.Count + 1).ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// A master (parent) spread whose items repeat on every page that applies it. InDesign names it
/// <c>Prefix-BaseName</c> ("A-Master"), stores both parts (<c>NamePrefix</c>, <c>BaseName</c>) and names each of its
/// pages after the prefix (01-doc-masters: pages "A", "B", "C").
/// </summary>
public sealed class MasterSpread : Spread
{
    /// <summary>InDesign limits a master's prefix to four characters.</summary>
    public const int MaxPrefixLength = 4;

    internal MasterSpread(IdmlDocument document, string partPath, XElement element)
        : base(document, partPath, element)
    {
    }

    /// <summary>The full name, <c>Prefix-BaseName</c> ("A-Master").</summary>
    public string Name => GetAttribute("Name") ?? string.Empty;

    /// <summary>
    /// The prefix pages show in the Pages panel ("A"): one to four characters, unique among the masters. Changing it
    /// renames the master and its pages.
    /// </summary>
    public string Prefix
    {
        get => GetAttribute("NamePrefix") ?? (Name.IndexOf('-', StringComparison.Ordinal) is > 0 and var dash ? Name[..dash] : Name);
        set
        {
            CheckPrefix(value);
            if (value == Prefix)
            {
                return;
            }
            if (Document.MasterSpreads.Any(master => master.Id != Id && master.Prefix == value))
            {
                throw new IdmlException($"Another master already has the prefix '{value}'.");
            }
            var baseName = BaseName;
            SetAttribute("NamePrefix", value);
            SetAttribute("Name", value + "-" + baseName);
            foreach (var page in Element.Elements("Page"))
            {
                page.SetAttributeValue("Name", value);
            }
        }
    }

    /// <summary>The name after the prefix ("Master").</summary>
    public string BaseName
    {
        get => GetAttribute("BaseName") ?? (Name.IndexOf('-', StringComparison.Ordinal) is > 0 and var dash ? Name[(dash + 1)..] : Name);
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new IdmlException("A master needs a base name.");
            }
            var prefix = Prefix;
            SetAttribute("BaseName", value);
            SetAttribute("Name", prefix + "-" + value);
        }
    }

    /// <summary>
    /// The master this one is based on: its items show behind this master's. InDesign stores it as
    /// <c>AppliedMaster</c> on each page of the master (01-doc-masters: B-Master's pages carry A-Master's id). Null for
    /// none. A master cannot be based on itself or on a master based on it.
    /// </summary>
    public MasterSpread? BasedOn
    {
        get => Pages.Select(page => page.AppliedMaster).FirstOrDefault(master => master is not null);
        set
        {
            foreach (var page in Pages)
            {
                page.AppliedMaster = value;
            }
        }
    }

    /// <summary>The document pages that apply this master (directly, not through a master based on it).</summary>
    public IReadOnlyList<Page> AppliedTo => Document.Pages.Where(page => page.GetAttribute("AppliedMaster") == Id).ToList();

    /// <summary>
    /// Deletes the master with its items (a text frame's story goes too). Pages and masters that applied it get
    /// <paramref name="replacement"/>, or no master; their overrides of its items are dropped and the overriding
    /// copies stay on the pages as ordinary items, as when InDesign applies another master.
    /// </summary>
    public void Remove(MasterSpread? replacement = null)
    {
        if (replacement is not null && (replacement.Id == Id || replacement.Document != Document))
        {
            throw new IdmlException("The replacement must be another master of the same document.");
        }
        foreach (var master in Document.MasterSpreads.Where(master => master.Id != Id))
        {
            foreach (var page in master.Pages.Where(page => page.GetAttribute("AppliedMaster") == Id))
            {
                // A replacement based on the dependant itself would make a loop: such a master gets none.
                page.AppliedMaster = replacement is not null && !replacement.IsBasedOn(master) ? replacement : null;
            }
        }
        foreach (var page in AppliedTo)
        {
            page.AppliedMaster = replacement;
        }
        Document.RemoveItems(PageItems);
        Document.RemoveManifestReference(PartPath);
        Document.Package.Remove(PartPath);
    }

    /// <summary>True when this master is <paramref name="master"/> or is based on it, through any number of masters.</summary>
    internal bool IsBasedOn(MasterSpread master)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (MasterSpread? current = this; current is not null && seen.Add(current.Id); current = current.BasedOn)
        {
            if (current.Id == master.Id)
            {
                return true;
            }
        }
        return false;
    }

    internal static void CheckPrefix(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length > MaxPrefixLength || prefix.Contains('-', StringComparison.Ordinal))
        {
            throw new IdmlException($"A master prefix is 1 to {MaxPrefixLength} characters without '-' ('{prefix}' is not).");
        }
    }
}
