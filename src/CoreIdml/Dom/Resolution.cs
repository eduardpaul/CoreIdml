using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>
/// Resolves effective attribute values through IDML's inheritance, the way InDesign applies them:
/// <list type="bullet">
/// <item>text: run (local formatting), character style and its BasedOn chain, paragraph (local), paragraph style and its BasedOn chain;</item>
/// <item>page items: the item, then its object style and the object style's BasedOn chain;</item>
/// <item>table cells: the cell, then its cell style chain (or its table style's region cell style chain).</item>
/// </list>
/// A value is looked up as an attribute first, then as a <c>Properties</c> child (<c>AppliedFont</c>, <c>Leading</c>,
/// <c>BasedOn</c>, ...). Read-only and cached per instance; create one per rendering pass.
/// </summary>
public sealed class AttributeResolver
{
    private const int MaxDepth = 32;

    private readonly IdmlDocument document;
    private readonly Dictionary<string, XElement?> styleCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<XElement>> chainCache = new(StringComparer.Ordinal);

    public AttributeResolver(IdmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        this.document = document;
    }

    /// <summary>The raw value of <paramref name="name"/> on one element (attribute, else <c>Properties</c> child).</summary>
    public static string? Own(XElement element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Attribute(name)?.Value ?? element.Element(IdmlXml.Properties)?.Element(name)?.Value;
    }

    /// <summary>
    /// Elements that define the formatting of text at <paramref name="element"/> (a Content, Br, run or anything
    /// inside a run), most specific first.
    /// </summary>
    public IReadOnlyList<XElement> TextChain(XElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var run = element.AncestorsAndSelf("CharacterStyleRange").FirstOrDefault();
        var paragraph = element.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault();
        var chain = new List<XElement>(12);
        if (run is not null)
        {
            chain.Add(run);
            chain.AddRange(StyleChain(run.Attribute("AppliedCharacterStyle")?.Value));
        }
        if (paragraph is not null)
        {
            chain.Add(paragraph);
            chain.AddRange(StyleChain(paragraph.Attribute("AppliedParagraphStyle")?.Value));
        }
        return chain;
    }

    /// <summary>The effective value of a character or paragraph attribute for text at <paramref name="element"/>.</summary>
    public string? Text(XElement element, string name) => First(TextChain(element), name);

    /// <summary>The effective value of a paragraph attribute (paragraph and paragraph style chain only).</summary>
    public string? Paragraph(XElement paragraphRange, string name)
    {
        ArgumentNullException.ThrowIfNull(paragraphRange);
        return Own(paragraphRange, name) ?? First(StyleChain(paragraphRange.Attribute("AppliedParagraphStyle")?.Value), name);
    }

    /// <summary>The item, then its object style chain.</summary>
    public IReadOnlyList<XElement> ObjectChain(XElement item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var chain = new List<XElement>(4) { item };
        chain.AddRange(StyleChain(item.Attribute("AppliedObjectStyle")?.Value));
        return chain;
    }

    /// <summary>
    /// The effective value of a page item attribute (FillColor, StrokeWeight, corner options, ...): the item's own
    /// value, else its object style chain's, unless the style leaves the attribute's category alone
    /// (<see cref="ObjectStyleCategory"/>).
    /// </summary>
    public string? Item(XElement item, string name)
    {
        var chain = ObjectChain(item);
        return ObjectStyleCategory(name) is { } category && !StylesControl(chain, category) ? Own(item, name) : First(chain, name);
    }

    /// <summary>
    /// The object style category (<c>EnableFill</c>, <c>EnableStroke</c>, <c>EnableStrokeAndCornerOptions</c>) that
    /// holds a page item attribute, or null when the attribute belongs to none of them. An object style whose category
    /// is off (its check box cleared in Object Style Options) does not touch those attributes: the item keeps its own
    /// values. In 02-item-object-styles p3, "OS Stroke Only" (<c>EnableFill="false"</c>) leaves the ovals' fill alone
    /// and "OS Fill Only" (<c>EnableStroke="false"</c>) the polygon's stroke; InDesign writes those values on the item.
    /// Which attribute is in which category follows InDesign's dialog (from memory, not measured: the samples only
    /// clear Fill and Stroke): weight, type, colour, tint, gap and overprint are Stroke; alignment, caps, joins,
    /// arrowheads and corners are Stroke and Corner Options.
    /// </summary>
    internal static string? ObjectStyleCategory(string name) => name switch
    {
        "FillColor" or "FillTint" or "OverprintFill" => "EnableFill",
        _ when name.StartsWith("GradientFill", StringComparison.Ordinal) => "EnableFill",
        "StrokeWeight" or "StrokeType" or "StrokeColor" or "StrokeTint" or "OverprintStroke" or "GapColor" or "GapTint"
            or "OverprintGap" or "StrokeDashAndGap" => "EnableStroke",
        _ when name.StartsWith("GradientStroke", StringComparison.Ordinal) => "EnableStroke",
        "StrokeAlignment" or "EndCap" or "EndJoin" or "MiterLimit" or "LeftLineEnd" or "RightLineEnd" or "LeftArrowHeadScale"
            or "RightArrowHeadScale" or "ArrowHeadAlignment" => "EnableStrokeAndCornerOptions",
        _ when name.EndsWith("CornerOption", StringComparison.Ordinal) || name.EndsWith("CornerRadius", StringComparison.Ordinal)
            => "EnableStrokeAndCornerOptions",
        _ => null,
    };

    /// <summary>
    /// The text frame category that holds a <c>TextFramePreference</c> attribute: baseline options (first baseline
    /// offset), auto-sizing, column rules, footnotes, and general options for everything else (columns, inset, vertical
    /// justification, ignore wrap). In 02-item-object-styles p1 "OS Text Frame" enables only the general options
    /// (two columns, 8 pt inset).
    /// </summary>
    internal static string FramePreferenceCategory(string name) =>
        name is "FirstBaselineOffset" or "MinimumFirstBaselineOffset" ? "EnableTextFrameBaselineOptions"
        : name.Contains("AutoSizing", StringComparison.Ordinal) ? "EnableTextFrameAutoSizingOptions"
        : name.StartsWith("ColumnRule", StringComparison.Ordinal) ? "EnableTextFrameColumnRuleOptions"
        : name.StartsWith("Footnotes", StringComparison.Ordinal) ? "EnableTextFrameFootnoteOptions"
        : "EnableTextFrameGeneralOptions";

    /// <summary>
    /// Whether the object styles of an <see cref="ObjectChain"/> control a category (<c>EnableFill</c>,
    /// <c>EnableTextFrameGeneralOptions</c>, ...). The most specific style that says decides for its whole BasedOn
    /// chain: a style inherits the values of the style it is based on, so clearing a category leaves those alone too.
    /// A style without the flag (the built-in [None]) controls every category.
    /// </summary>
    internal static bool StylesControl(IReadOnlyList<XElement> objectChain, string category)
    {
        for (var i = 1; i < objectChain.Count; i++)
        {
            if (objectChain[i].Attribute(category)?.Value is { } value)
            {
                return value != "false";
            }
        }
        return true;
    }

    /// <summary>
    /// The effective <c>BlendingSetting</c> attribute (Opacity, BlendMode, ...) of a page item: its own
    /// <c>TransparencySetting</c>, then its object style chain's when the style applies its object transparency
    /// (<c>ObjectStyleObjectEffectsCategorySettings@EnableTransparency</c>).
    /// </summary>
    public string? Blending(XElement item, string name)
    {
        ArgumentNullException.ThrowIfNull(item);
        var chain = ObjectChain(item);
        var styles = true;
        for (var i = 1; i < chain.Count; i++)
        {
            if (chain[i].Element("ObjectStyleObjectEffectsCategorySettings")?.Attribute("EnableTransparency")?.Value is { } value)
            {
                styles = value != "false";
                break;
            }
        }
        for (var i = 0; i < (styles ? chain.Count : 1); i++)
        {
            if (chain[i].Element("TransparencySetting")?.Element("BlendingSetting")?.Attribute(name)?.Value is { } value)
            {
                return value;
            }
        }
        return null;
    }

    /// <summary>
    /// The effective value of a <c>TextFramePreference</c> attribute (TextColumnCount, FirstBaselineOffset, ...) or
    /// property (InsetSpacing) of a text frame: its own preference, then its object style's when the style controls
    /// the attribute's category (<see cref="FramePreferenceCategory"/>).
    /// </summary>
    public XElement? FramePreferenceSource(XElement textFrame, string name)
    {
        ArgumentNullException.ThrowIfNull(textFrame);
        return FramePreferenceSource(ObjectChain(textFrame), name);
    }

    public string? FramePreference(XElement textFrame, string name) =>
        FramePreferenceSource(textFrame, name) is { } preference ? Own(preference, name) : null;

    /// <summary><see cref="FramePreferenceSource(XElement, string)"/> for a frame's <see cref="ObjectChain"/> computed once.</summary>
    internal static XElement? FramePreferenceSource(IReadOnlyList<XElement> objectChain, string name)
    {
        var count = StylesControl(objectChain, FramePreferenceCategory(name)) ? objectChain.Count : Math.Min(1, objectChain.Count);
        for (var i = 0; i < count; i++)
        {
            if (objectChain[i].Element("TextFramePreference") is { } preference && Own(preference, name) is not null)
            {
                return preference;
            }
        }
        return null;
    }

    /// <summary><see cref="FramePreference(XElement, string)"/> for a frame's <see cref="ObjectChain"/> computed once.</summary>
    internal static string? FramePreference(IReadOnlyList<XElement> objectChain, string name) =>
        FramePreferenceSource(objectChain, name) is { } preference ? Own(preference, name) : null;

    /// <summary>
    /// The cell, then its cell style chain. A cell without a cell style of its own ([None]) takes the cell style its
    /// table style gives its region instead (<see cref="RegionCellStyle"/>).
    /// </summary>
    public string? Cell(XElement cell, string name)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (Own(cell, name) is { } value)
        {
            return value;
        }
        var style = cell.Attribute("AppliedCellStyle")?.Value;
        if (style is null or IdmlNames.NoCellStyle && RegionCellStyle(cell) is { } region)
        {
            style = region;
        }
        return First(StyleChain(style), name);
    }

    /// <summary>
    /// The cell style the table style applies to the region of <paramref name="cell"/>, or null. Header and footer
    /// rows come before the left and right columns, which come before the body (InDesign's order of precedence;
    /// in 09-style-table-cell-styles p2 the corner cells take the header and footer styles). A region marked "same
    /// as body" (<c>HeaderRegionSameAsBodyRegion</c>, ...) takes the body's style.
    /// </summary>
    public string? RegionCellStyle(XElement cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (cell.Parent is not { Name.LocalName: "Table" } table)
        {
            return null;
        }
        var name = (cell.Attribute("Name")?.Value ?? "0:0").Split(':');
        var column = IdmlXml.ParseDouble(name[0]) ?? 0;
        var row = name.Length > 1 ? IdmlXml.ParseDouble(name[1]) ?? 0 : 0;
        var columnSpan = IdmlXml.ParseDouble(cell.Attribute("ColumnSpan")?.Value) ?? 1;
        double Count(string attribute) => IdmlXml.ParseDouble(table.Attribute(attribute)?.Value) ?? 0;
        var header = Count("HeaderRowCount");
        var footer = Count("FooterRowCount");
        var rows = header + Count("BodyRowCount") + footer;
        var columns = Count("ColumnCount");
        var region = row < header ? "Header"
            : row >= rows - footer ? "Footer"
            : column == 0 ? "LeftColumn"
            : column + columnSpan >= columns ? "RightColumn"
            : "Body";
        if (region != "Body" && Table(table, region + "RegionSameAsBodyRegion") == "true")
        {
            region = "Body";
        }
        return Table(table, region + "RegionCellStyle") is { } style and not IdmlNames.NoReference ? style : null;
    }

    /// <summary>The table, then its table style chain.</summary>
    public string? Table(XElement table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Own(table, name) ?? First(StyleChain(table.Attribute("AppliedTableStyle")?.Value), name);
    }

    /// <summary>A style (paragraph, character, object, cell, table) and its BasedOn ancestors, most specific first.</summary>
    public IReadOnlyList<XElement> StyleChain(string? reference)
    {
        if (reference is null || reference == IdmlNames.NoReference)
        {
            return [];
        }
        if (chainCache.TryGetValue(reference, out var cached))
        {
            return cached;
        }
        var chain = new List<XElement>();
        var current = reference;
        for (var depth = 0; current is not null && depth < MaxDepth; depth++)
        {
            var style = FindStyle(current);
            if (style is null || chain.Contains(style))
            {
                break;
            }
            chain.Add(style);
            var basedOn = style.Element(IdmlXml.Properties)?.Element("BasedOn");
            var value = basedOn?.Value;
            if (string.IsNullOrEmpty(value) || value == IdmlNames.NoReference)
            {
                break;
            }
            // BasedOn is an object reference ("ParagraphStyle/Body") or, for built-ins, a bare name ("$ID/[No paragraph style]").
            current = basedOn!.Attribute("type")?.Value == "object" || (value.Contains('/', StringComparison.Ordinal) && !value.StartsWith("$ID/", StringComparison.Ordinal))
                ? value
                : style.Name.LocalName + "/" + value;
        }
        chainCache[reference] = chain;
        return chain;
    }

    /// <summary>Finds a style element by its Self reference in Resources/Styles.xml.</summary>
    public XElement? FindStyle(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!styleCache.TryGetValue(reference, out var style))
        {
            if (styleCache.Count == 0)
            {
                foreach (var element in document.StylesRoot.Descendants())
                {
                    if (element.Attribute("Self")?.Value is { } self)
                    {
                        styleCache.TryAdd(self, element);
                    }
                }
                styleCache.TryGetValue(reference, out style);
            }
            styleCache.TryAdd(reference, style);
        }
        return style;
    }

    /// <summary>The first value of <paramref name="name"/> along a chain from <see cref="TextChain"/> or <see cref="ObjectChain"/>.</summary>
    internal static string? First(IReadOnlyList<XElement> chain, string name)
    {
        foreach (var element in chain)
        {
            if (Own(element, name) is { } value)
            {
                return value;
            }
        }
        return null;
    }
}

/// <summary>The colour space of a <see cref="ResolvedColor"/>.</summary>
public enum ColorSpaceKind
{
    Gray,
    Rgb,
    Cmyk,
}

/// <summary>
/// A device colour with components in 0..1 (gray: 1 = white; CMYK: 1 = full ink). A colour that prints on inks of its
/// own (a spot colour, a mixed ink, [Registration]) also lists them in <see cref="Inks"/> with their tints in
/// <see cref="InkTints"/>; <see cref="Space"/> and <see cref="Components"/> are then its process equivalent (the
/// alternate colour InDesign gives the ink). A process colour defined in L*a*b* keeps its values in <see cref="Lab"/>.
/// </summary>
public sealed record ResolvedColor(ColorSpaceKind Space, IReadOnlyList<double> Components)
{
    public static readonly ResolvedColor White = new(ColorSpaceKind.Cmyk, [0, 0, 0, 0]);

    /// <summary>
    /// The inks the colour prints on, or null for a process colour: one spot ink for a spot colour or a tint of one
    /// ("All" for [Registration], which prints on every separation), several (spot and process inks) for a mixed ink.
    /// </summary>
    public IReadOnlyList<ColorInk>? Inks { get; init; }

    /// <summary>The tint of each of <see cref="Inks"/>, 0..1 (1 = solid ink).</summary>
    public IReadOnlyList<double>? InkTints { get; init; }

    /// <summary>
    /// L* (0-100), a* and b* (-128-127) of a process colour defined in Lab (D50, as InDesign stores it), or null.
    /// <see cref="Components"/> then holds an approximate sRGB equivalent.
    /// </summary>
    public IReadOnlyList<double>? Lab { get; init; }

    /// <summary>
    /// Whether what is painted in this colour overprints (InDesign's Overprint Fill or Overprint Stroke attribute of the
    /// item, text or rule it was resolved for): the inks it does not use leave the inks under it printed instead of
    /// knocking them out.
    /// </summary>
    public bool Overprint { get; init; }

    /// <summary>
    /// The [Black] swatch at 100% (<c>ColorOverride="Specialblack"</c>, untinted), which overprints when the document
    /// says so (Overprint [Black] Swatch at 100%, <c>DocumentPreference@OverprintBlack</c>).
    /// </summary>
    public bool IsBlackSwatch { get; init; }

    /// <summary>
    /// Applies a tint in percent (100 = unchanged), as InDesign does: process colours are scaled (CMYK) or mixed with
    /// white (RGB), and a spot colour or mixed ink keeps its inks at a lower tint (a 40% tint of a spot is the spot at
    /// 0.4, 03-color-swatches p3).
    /// </summary>
    public ResolvedColor WithTint(double percent)
    {
        if (percent is < 0 or >= 100)
        {
            return this;
        }
        var t = percent / 100;
        if (Inks is { Count: > 0 } inks && InkTints is { } tints)
        {
            return Mix(inks, tints.Select(value => value * t).ToArray()) with { Overprint = Overprint };
        }
        return Space switch
        {
            ColorSpaceKind.Cmyk => this with { Components = Components.Select(value => value * t).ToArray(), Lab = null, IsBlackSwatch = false },
            // Additive spaces tint towards white.
            _ => this with { Components = Components.Select(value => 1 - ((1 - value) * t)).ToArray(), Lab = null, IsBlackSwatch = false },
        };
    }

    /// <summary>
    /// A colour printed on <paramref name="inks"/> at <paramref name="tints"/> (0..1 each). Its process equivalent is
    /// what the PDF's tint transform gives: one ink goes from paper to its alternate (in L*a*b* for a Lab alternate);
    /// several inks combine in CMYK, each channel 1 − ∏(1 − tint × ink), the function InDesign writes for a mixed
    /// ink's DeviceN space (03-color-swatches p4).
    /// </summary>
    public static ResolvedColor Mix(IReadOnlyList<ColorInk> inks, IReadOnlyList<double> tints)
    {
        ArgumentNullException.ThrowIfNull(inks);
        ArgumentNullException.ThrowIfNull(tints);
        if (inks.Count == 1)
        {
            var alternate = inks[0].Alternate;
            var t = Math.Clamp(tints[0], 0, 1);
            ResolvedColor process;
            if (alternate.Lab is [var l, var a, var b])
            {
                process = LabColor.ToRgb(100 + ((l - 100) * t), a * t, b * t) with { Lab = null };
            }
            else
            {
                process = alternate.Space == ColorSpaceKind.Cmyk
                    ? new ResolvedColor(ColorSpaceKind.Cmyk, alternate.Components.Select(value => value * t).ToArray())
                    : new ResolvedColor(alternate.Space, alternate.Components.Select(value => 1 - ((1 - value) * t)).ToArray());
            }
            return process with { Inks = inks, InkTints = [t] };
        }
        var cmyk = new double[] { 1, 1, 1, 1 };
        for (var i = 0; i < inks.Count; i++)
        {
            var ink = inks[i].Cmyk();
            for (var k = 0; k < 4; k++)
            {
                cmyk[k] *= 1 - (Math.Clamp(tints[i], 0, 1) * ink[k]);
            }
        }
        return new ResolvedColor(ColorSpaceKind.Cmyk, cmyk.Select(value => 1 - value).ToArray()) { Inks = inks, InkTints = tints.ToArray() };
    }

    /// <summary>
    /// Approximate CMYK (naive, uncalibrated conversion from RGB: K = 1 − max, the rest scaled under it), 0..1 per
    /// channel.
    /// </summary>
    public IReadOnlyList<double> ToCmyk()
    {
        if (Space == ColorSpaceKind.Cmyk)
        {
            return Components;
        }
        var (r, g, b) = ToRgb();
        var k = 1 - Math.Max(r, Math.Max(g, b));
        return k >= 1 - 1e-9 ? [0, 0, 0, 1] : [(1 - r - k) / (1 - k), (1 - g - k) / (1 - k), (1 - b - k) / (1 - k), k];
    }

    /// <summary>Approximate sRGB (naive, uncalibrated CMYK conversion), 0..1 per channel.</summary>
    public (double R, double G, double B) ToRgb() => Space switch
    {
        ColorSpaceKind.Gray => (Components[0], Components[0], Components[0]),
        ColorSpaceKind.Rgb => (Components[0], Components[1], Components[2]),
        _ => ((1 - Components[0]) * (1 - Components[3]), (1 - Components[1]) * (1 - Components[3]), (1 - Components[2]) * (1 - Components[3])),
    };
}

/// <summary>
/// An ink a <see cref="ResolvedColor"/> prints on: a spot ink (named as its swatch, "PANTONE 185 C") with the colour it
/// stands for at 100% in its alternate space (CMYK, RGB or Lab, as the swatch defines it), or one of the process inks
/// (<see cref="IsProcess"/>: "Cyan", "Magenta", "Yellow", "Black", as PDF names them) in a mixed ink.
/// </summary>
public sealed record ColorInk(string Name, ResolvedColor Alternate, bool IsProcess = false)
{
    /// <summary>The four process inks, as a mixed ink lists them.</summary>
    public static IReadOnlyList<ColorInk> ProcessInks { get; } =
    [
        new("Cyan", new ResolvedColor(ColorSpaceKind.Cmyk, [1, 0, 0, 0]), true),
        new("Magenta", new ResolvedColor(ColorSpaceKind.Cmyk, [0, 1, 0, 0]), true),
        new("Yellow", new ResolvedColor(ColorSpaceKind.Cmyk, [0, 0, 1, 0]), true),
        new("Black", new ResolvedColor(ColorSpaceKind.Cmyk, [0, 0, 0, 1]), true),
    ];

    /// <summary>The ink at 100% in CMYK (an RGB or Lab alternate through <see cref="ResolvedColor.ToCmyk"/>).</summary>
    public IReadOnlyList<double> Cmyk() => Alternate.ToCmyk();
}

/// <summary>CIE L*a*b* conversions.</summary>
internal static class LabColor
{
    /// <summary>
    /// CIE L*a*b* (D50, as InDesign stores it) to sRGB, without chromatic adaptation (approximate), keeping the Lab
    /// values in <see cref="ResolvedColor.Lab"/>.
    /// </summary>
    public static ResolvedColor ToRgb(double l, double a, double b)
    {
        static double F(double t) => t > 6.0 / 29 ? t * t * t : 3 * (6.0 / 29) * (6.0 / 29) * (t - (4.0 / 29));
        var fy = (l + 16) / 116;
        var x = 0.9642 * F(fy + (a / 500));
        var y = 1.0 * F(fy);
        var z = 0.8249 * F(fy - (b / 200));
        static double Gamma(double c) => Math.Clamp(c <= 0.0031308 ? 12.92 * c : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055, 0, 1);
        var r = Gamma((3.1338561 * x) - (1.6168667 * y) - (0.4906146 * z));
        var g = Gamma((-0.9787684 * x) + (1.9161415 * y) + (0.0334540 * z));
        var bl = Gamma((0.0719453 * x) - (0.2289914 * y) + (1.4052427 * z));
        return new ResolvedColor(ColorSpaceKind.Rgb, [r, g, bl]) { Lab = [l, a, b] };
    }
}

/// <summary>The kind of a gradient swatch (<c>Gradient@Type</c>).</summary>
public enum GradientType
{
    Linear,
    Radial,
}

/// <summary>
/// A stop of a gradient swatch to add (<see cref="SwatchCatalog.AddGradient"/>): a colour swatch, its location in
/// percent (0-100) and, from the second stop on, the midpoint between the previous stop and this one in percent of
/// that span (13-87, as InDesign allows; 50 is an even blend).
/// </summary>
public sealed record GradientStop(Swatch Color, double Location, double Midpoint = 50);

/// <summary>
/// A gradient stop: its colour, its location along the gradient (0..1) and the midpoint between the previous stop and
/// this one (0..1 of that span, where the two colours mix half and half; 0.5 is an even blend). <see cref="SpotInk"/>
/// names the spot ink the colour prints on, or is null for a process colour.
/// </summary>
public sealed record ResolvedGradientStop(ResolvedColor Color, double Location, double Midpoint, string? SpotInk);

/// <summary>A gradient swatch resolved to device colours (see <see cref="SwatchCatalog.ResolveGradient"/>).</summary>
public sealed record ResolvedGradient(GradientType Type, IReadOnlyList<ResolvedGradientStop> Stops);

/// <summary>One anchor of a page item path with its Bézier direction handles (inner coordinates).</summary>
public readonly record struct PathPoint(Point Anchor, Point LeftDirection, Point RightDirection);

/// <summary>One closed or open sub-path of a page item.</summary>
public sealed record PathContour(bool IsOpen, IReadOnlyList<PathPoint> Points);
