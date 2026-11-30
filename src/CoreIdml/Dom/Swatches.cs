using System.Globalization;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>A reference to a swatch (colour, tint, gradient or None) usable as fill or stroke.</summary>
public sealed record Swatch(string Reference, string Name)
{
    public static readonly Swatch None = new("Swatch/None", "None");
    public static readonly Swatch Black = new("Color/Black", "Black");
    public static readonly Swatch Paper = new("Color/Paper", "Paper");
    public static readonly Swatch Registration = new("Color/Registration", "Registration");

    public override string ToString() => Name;
}

/// <summary>Swatches of the document (Resources/Graphic.xml).</summary>
public sealed class SwatchCatalog
{
    private static readonly HashSet<string> SwatchKinds = ["Color", "Swatch", "Tint", "Gradient", "MixedInk", "MixedInkGroup"];

    private readonly IdmlDocument document;

    internal SwatchCatalog(IdmlDocument document)
    {
        this.document = document;
    }

    public IReadOnlyList<Swatch> All =>
        document.GraphicRoot.Elements()
            .Where(element => SwatchKinds.Contains(element.Name.LocalName))
            .Select(element => new Swatch(element.Attribute("Self")?.Value ?? string.Empty, element.Attribute("Name")?.Value ?? string.Empty))
            .ToList();

    /// <summary>
    /// The spot inks the document's spot colours print on (the swatch names of <c>Model="Spot"</c> colours), in swatch
    /// order, leaving out inks the Ink Manager converts to process.
    /// </summary>
    public IReadOnlyList<string> SpotInks =>
        document.GraphicRoot.Elements("Color")
            .Where(color => color.Attribute("Model")?.Value == "Spot")
            .Select(color => color.Attribute("Name")?.Value)
            .OfType<string>()
            .Where(name => name.Length > 0 && !InkConvertedToProcess(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Finds a swatch by name ("Black", "Brand Red") or reference ("Color/Black").</summary>
    public Swatch? Find(string name) =>
        All.FirstOrDefault(swatch => swatch.Name == name || swatch.Reference == name || swatch.Reference == "Color/" + IdmlXml.EscapeSelfName(name));

    /// <summary>Adds (or updates) a process CMYK colour; values are percentages 0-100.</summary>
    public Swatch AddCmyk(string name, double cyan, double magenta, double yellow, double black) =>
        AddColor(name, "CMYK", IdmlXml.FormatList(Clamp(cyan, 100), Clamp(magenta, 100), Clamp(yellow, 100), Clamp(black, 100)));

    /// <summary>Adds (or updates) a process RGB colour; values 0-255.</summary>
    public Swatch AddRgb(string name, double red, double green, double blue) =>
        AddColor(name, "RGB", IdmlXml.FormatList(Clamp(red, 255), Clamp(green, 255), Clamp(blue, 255)));

    /// <summary>Adds (or updates) an RGB colour from "#RRGGBB".</summary>
    public Swatch AddHex(string name, string hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hex);
        var value = hex.TrimStart('#');
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            throw new ArgumentException($"'{hex}' is not a #RRGGBB colour.", nameof(hex));
        }
        return AddRgb(name, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    /// <summary>Adds (or updates) a process colour defined in CIE L*a*b* (L 0-100, a and b -128 to 127).</summary>
    public Swatch AddLab(string name, double l, double a, double b) =>
        AddColor(name, "LAB", LabValue(l, a, b));

    /// <summary>
    /// Adds (or updates) a spot colour: an ink of its own, named as the swatch, printed on its own plate. The CMYK
    /// percentages are its alternate, what the PDF shows on screen and what the ink prints as when converted to process.
    /// </summary>
    public Swatch AddSpotCmyk(string name, double cyan, double magenta, double yellow, double black) =>
        AddColor(name, "CMYK", IdmlXml.FormatList(Clamp(cyan, 100), Clamp(magenta, 100), Clamp(yellow, 100), Clamp(black, 100)), spot: true);

    /// <summary>Adds (or updates) a spot colour whose alternate is RGB (0-255); see <see cref="AddSpotCmyk"/>.</summary>
    public Swatch AddSpotRgb(string name, double red, double green, double blue) =>
        AddColor(name, "RGB", IdmlXml.FormatList(Clamp(red, 255), Clamp(green, 255), Clamp(blue, 255)), spot: true);

    /// <summary>
    /// Adds (or updates) a spot colour whose alternate is L*a*b* (as a colour-book ink such as a Pantone colour is
    /// defined); see <see cref="AddSpotCmyk"/>.
    /// </summary>
    public Swatch AddSpotLab(string name, double l, double a, double b) =>
        AddColor(name, "LAB", LabValue(l, a, b), spot: true);

    private static string LabValue(double l, double a, double b) =>
        IdmlXml.FormatList(Clamp(l, 100), Math.Round(Math.Clamp(a, -128, 127), 4), Math.Round(Math.Clamp(b, -128, 127), 4));

    /// <summary>
    /// Writes a colour swatch as InDesign does (03-color-swatches): <c>Model="Process"</c> or <c>Model="Spot"</c>, a
    /// spot with <c>SpotInkAliasSpotColorReference="n"</c> and an <c>Ink</c> of its own, named as the swatch.
    /// </summary>
    private Swatch AddColor(string name, string space, string value, bool spot = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var reference = "Color/" + IdmlXml.EscapeSelfName(name);
        var root = document.GraphicRoot;
        var element = root.Elements("Color").FirstOrDefault(color => color.Attribute("Self")?.Value == reference);
        if (element is null)
        {
            element = new XElement("Color",
                new XAttribute("Self", reference),
                new XAttribute("Model", spot ? "Spot" : "Process"),
                new XAttribute("Space", space),
                new XAttribute("ColorValue", value),
                new XAttribute("ColorOverride", "Normal"),
                spot ? new XAttribute("SpotInkAliasSpotColorReference", IdmlNames.NoReference) : null,
                new XAttribute("AlternateSpace", "NoAlternateColor"),
                new XAttribute("AlternateColorValue", string.Empty),
                new XAttribute("Name", name),
                new XAttribute("ColorEditable", "true"),
                new XAttribute("ColorRemovable", "true"),
                new XAttribute("Visible", "true"),
                new XAttribute("SwatchCreatorID", "7937"));
            if (root.Elements("Color").LastOrDefault() is { } lastColor)
            {
                lastColor.AddAfterSelf(element);
            }
            else
            {
                root.AddFirst(element);
            }
        }
        else
        {
            element.SetAttributeValue("Model", spot ? "Spot" : "Process");
            element.SetAttributeValue("Space", space);
            element.SetAttributeValue("ColorValue", value);
            if (spot && element.Attribute("SpotInkAliasSpotColorReference") is null)
            {
                element.SetAttributeValue("SpotInkAliasSpotColorReference", IdmlNames.NoReference);
            }
        }
        if (spot)
        {
            AddInk(name, ParseColor(element));
        }
        return new Swatch(reference, name);
    }

    /// <summary>
    /// The <c>Ink</c> of a spot colour, as InDesign lists it after the process inks: screen angle 45, frequency
    /// 70.7107, printing, the next trap order. InDesign derives the neutral density (used for trapping only) from the
    /// ink's colour by a formula of its own; this writes −log₁₀ of the alternate's luminance, an approximation.
    /// </summary>
    private void AddInk(string name, ResolvedColor? color)
    {
        var root = document.GraphicRoot;
        if (root.Elements("Ink").Any(ink => ink.Attribute("Name")?.Value == name))
        {
            return;
        }
        var (r, g, b) = color?.ToRgb() ?? (0, 0, 0);
        static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        var luminance = Math.Max(1e-3, (0.2126 * Linear(r)) + (0.7152 * Linear(g)) + (0.0722 * Linear(b)));
        var order = root.Elements("Ink").Select(ink => IdmlXml.ParseDouble(ink.Attribute("TrapOrder")?.Value) ?? 0).DefaultIfEmpty(0).Max() + 1;
        var element = new XElement("Ink",
            new XAttribute("Self", "Ink/" + IdmlXml.EscapeSelfName(name)),
            new XAttribute("Name", name),
            new XAttribute("Angle", "45"),
            new XAttribute("ConvertToProcess", "false"),
            new XAttribute("Frequency", "70.7107"),
            new XAttribute("NeutralDensity", IdmlXml.Format(Math.Round(-Math.Log10(luminance), 4))),
            new XAttribute("PrintInk", "true"),
            new XAttribute("TrapOrder", IdmlXml.Format(order)),
            new XAttribute("InkType", "Normal"));
        if (root.Elements("Ink").LastOrDefault() is { } lastInk)
        {
            lastInk.AddAfterSelf(element);
        }
        else if (root.Elements("Color").LastOrDefault() is { } lastColor)
        {
            lastColor.AddAfterSelf(element);
        }
        else
        {
            root.Add(element);
        }
    }

    /// <summary>
    /// Adds (or replaces) a gradient swatch, "Gradient/&lt;name&gt;", with at least two stops. Apply it as an item's fill or
    /// stroke; its position comes from the item's <c>GradientFillStart</c>, <c>GradientFillLength</c> and
    /// <c>GradientFillAngle</c> (the stroke equivalents for strokes), and a length of 0 spans the item.
    /// </summary>
    public Swatch AddGradient(string name, GradientType type, params IReadOnlyList<GradientStop> stops)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(stops);
        if (stops.Count < 2)
        {
            throw new ArgumentException("A gradient needs at least two stops.", nameof(stops));
        }
        var reference = "Gradient/" + IdmlXml.EscapeSelfName(name);
        var element = new XElement("Gradient",
            new XAttribute("Self", reference),
            new XAttribute("Type", type.ToString()),
            new XAttribute("Name", name),
            new XAttribute("ColorEditable", "true"),
            new XAttribute("ColorRemovable", "true"),
            new XAttribute("Visible", "true"),
            new XAttribute("SwatchCreatorID", "7937"));
        var id = IdmlXml.EscapeSelfName(name).Replace(' ', '_');
        for (var i = 0; i < stops.Count; i++)
        {
            var stop = new XElement("GradientStop",
                new XAttribute("Self", $"{id}GradientStop{i.ToString(CultureInfo.InvariantCulture)}"),
                new XAttribute("StopColor", stops[i].Color.Reference),
                new XAttribute("Location", IdmlXml.Format(Clamp(stops[i].Location, 100))));
            if (i > 0)
            {
                stop.Add(new XAttribute("Midpoint", IdmlXml.Format(Math.Clamp(stops[i].Midpoint, 13, 87))));
            }
            element.Add(stop);
        }
        var root = document.GraphicRoot;
        if (root.Elements("Gradient").FirstOrDefault(gradient => gradient.Attribute("Self")?.Value == reference) is { } existing)
        {
            existing.ReplaceWith(element);
        }
        else if ((root.Elements("Gradient").LastOrDefault() ?? root.Elements("Swatch").LastOrDefault() ?? root.Elements("Color").LastOrDefault()) is { } anchor)
        {
            anchor.AddAfterSelf(element);
        }
        else
        {
            root.AddFirst(element);
        }
        return new Swatch(reference, name);
    }

    private static double Clamp(double value, double max) => Math.Round(Math.Clamp(value, 0, max), 4);

    /// <summary>
    /// The colour a swatch reference paints with: process colours, spot colours (their inks in
    /// <see cref="ResolvedColor.Inks"/>, their alternate as the process equivalent), tints (base colour scaled, a
    /// spot's ink at the tint), mixed inks (their inks at their percentages), Paper (white) and Registration (the "All"
    /// ink). Returns null for None, gradients, mixed ink groups and unknown references.
    /// </summary>
    public ResolvedColor? ResolveColor(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || reference is "Swatch/None" or IdmlNames.NoReference)
        {
            return null;
        }
        var element = document.GraphicRoot.Elements().FirstOrDefault(e => e.Attribute("Self")?.Value == reference);
        switch (element?.Name.LocalName)
        {
            case "Color":
                return ParseColor(element);
            case "MixedInk":
                return ParseMixedInk(element);
            case "Tint" when element.Attribute("BaseColor")?.Value is { } baseReference && baseReference != reference:
                var tint = IdmlXml.ParseDouble(element.Attribute("TintValue")?.Value) ?? 100;
                return ResolveColor(baseReference)?.WithTint(tint);
            default:
                return null;
        }
    }

    /// <summary>
    /// The type and resolved stops of a gradient swatch ("Gradient/..."), stops in order of location. Null when the
    /// reference is not a gradient or a stop colour does not resolve (see <see cref="ResolveColor"/>).
    /// </summary>
    public ResolvedGradient? ResolveGradient(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || !reference.StartsWith("Gradient/", StringComparison.Ordinal))
        {
            return null;
        }
        var element = document.GraphicRoot.Elements("Gradient").FirstOrDefault(e => e.Attribute("Self")?.Value == reference);
        if (element is null)
        {
            return null;
        }
        var stops = new List<ResolvedGradientStop>();
        foreach (var stop in element.Elements("GradientStop"))
        {
            var colorReference = stop.Attribute("StopColor")?.Value;
            if (ResolveColor(colorReference) is not { } color)
            {
                return null;
            }
            stops.Add(new ResolvedGradientStop(
                color,
                Math.Clamp((IdmlXml.ParseDouble(stop.Attribute("Location")?.Value) ?? 0) / 100, 0, 1),
                Math.Clamp((IdmlXml.ParseDouble(stop.Attribute("Midpoint")?.Value) ?? 50) / 100, 0, 1),
                SpotInk(colorReference)));
        }
        if (stops.Count == 0)
        {
            return null;
        }
        var type = element.Attribute("Type")?.Value == "Radial" ? GradientType.Radial : GradientType.Linear;
        return new ResolvedGradient(type, stops.OrderBy(stop => stop.Location).ToList());
    }

    /// <summary>The spot ink a colour or tint prints on (its swatch name), or null for process colours.</summary>
    private string? SpotInk(string? reference)
    {
        for (var depth = 0; reference is not null && depth < 8; depth++)
        {
            var element = document.GraphicRoot.Elements().FirstOrDefault(e => e.Attribute("Self")?.Value == reference);
            switch (element?.Name.LocalName)
            {
                case "Color":
                    return element.Attribute("Model")?.Value == "Spot" ? element.Attribute("Name")?.Value ?? reference : null;
                case "Tint":
                    reference = element.Attribute("BaseColor")?.Value;
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    private ResolvedColor? ParseColor(XElement color)
    {
        if (color.Attribute("ColorOverride")?.Value == "Specialregistration")
        {
            // [Registration] prints on every separation: InDesign writes it as /Separation /All, alternate CMYK
            // 100/100/100/100 (03-color-swatches p1).
            return ResolvedColor.Mix([new ColorInk("All", new ResolvedColor(ColorSpaceKind.Cmyk, [1, 1, 1, 1]))], [1]);
        }
        if (ProcessValue(color) is not { } process)
        {
            return null;
        }
        if (color.Attribute("ColorOverride")?.Value == "Specialblack")
        {
            return process with { IsBlackSwatch = true };
        }
        if (color.Attribute("Model")?.Value != "Spot" || color.Attribute("Name")?.Value is not { Length: > 0 } name
            || InkConvertedToProcess(name))
        {
            return process;
        }
        // A spot colour is its own ink, named as the swatch, its colour value the alternate the PDF draws it with:
        // /Separation /PANTONE#20185#20C over /Lab, /Custom#20Spot#20CMYK over /DeviceCMYK, /Custom#20Spot#20RGB over
        // /DeviceRGB (03-color-swatches p3).
        return ResolvedColor.Mix([new ColorInk(name, process)], [1]);
    }

    /// <summary>
    /// A mixed ink swatch (a <c>MixedInk</c> of its own, or one a <c>MixedInkGroup</c> generated): its inks
    /// (<c>InkList</c>, URL-encoded <c>Ink/...</c> references, spot inks by name, process inks as
    /// <c>Ink/$ID/Process Black</c> and so on) at <c>InkPercentages</c>. InDesign writes it as a DeviceN space of those
    /// inks in that order, the process ones named /Cyan, /Magenta, /Yellow, /Black (03-color-swatches p4: "Mixed Ink
    /// Orange Teal Black" at 60/30/20 is <c>[/DeviceN [/Spot#20Orange /Spot#20Teal /Black] ...]</c> at 0.6 0.3 0.2, the
    /// group's swatches <c>[/DeviceN [/Spot#20Orange /Spot#20Teal] ...]</c>). Null when an ink cannot be found.
    /// </summary>
    private ResolvedColor? ParseMixedInk(XElement mixed)
    {
        var references = (mixed.Attribute("InkList")?.Value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var percentages = IdmlXml.ParseList(mixed.Attribute("InkPercentages")?.Value);
        if (references.Length == 0 || percentages.Length != references.Length)
        {
            return null;
        }
        var inks = new List<ColorInk>();
        foreach (var reference in references)
        {
            var name = Uri.UnescapeDataString(reference.StartsWith("Ink/", StringComparison.Ordinal) ? reference[4..] : reference);
            if (name.StartsWith("$ID/Process ", StringComparison.Ordinal))
            {
                if (ColorInk.ProcessInks.FirstOrDefault(ink => ink.Name == name["$ID/Process ".Length..]) is not { } process)
                {
                    return null;
                }
                inks.Add(process);
                continue;
            }
            var spot = document.GraphicRoot.Elements("Color").FirstOrDefault(color => color.Attribute("Model")?.Value == "Spot" && color.Attribute("Name")?.Value == name);
            if (spot is null || ProcessValue(spot) is not { } alternate)
            {
                return null;
            }
            inks.Add(new ColorInk(name, alternate));
        }
        return ResolvedColor.Mix(inks, percentages.Select(value => Math.Clamp(value / 100, 0, 1)).ToArray());
    }

    /// <summary>
    /// Whether the Ink Manager prints the spot ink <paramref name="name"/> as process (<c>Ink@ConvertToProcess</c>):
    /// its colours are then written by their process values (from memory: no sample converts an ink).
    /// </summary>
    private bool InkConvertedToProcess(string name) =>
        document.GraphicRoot.Elements("Ink").Any(ink => ink.Attribute("Name")?.Value == name && ink.Attribute("ConvertToProcess")?.Value == "true");

    /// <summary>A colour's value in its own space (CMYK, RGB or Lab), ignoring its model.</summary>
    private static ResolvedColor? ProcessValue(XElement color)
    {
        var values = IdmlXml.ParseList(color.Attribute("ColorValue")?.Value);
        return color.Attribute("Space")?.Value switch
        {
            "CMYK" when values.Length == 4 => new ResolvedColor(ColorSpaceKind.Cmyk, values.Select(v => Math.Clamp(v / 100, 0, 1)).ToArray()),
            "RGB" when values.Length == 3 => new ResolvedColor(ColorSpaceKind.Rgb, values.Select(v => Math.Clamp(v / 255, 0, 1)).ToArray()),
            // InDesign writes Lab colours in a /Lab colour space (03-color-swatches p1); the sRGB equivalent is for
            // everything that needs a device colour.
            "LAB" when values.Length == 3 => LabColor.ToRgb(values[0], values[1], values[2]),
            _ => null,
        };
    }
}

/// <summary>A document layer.</summary>
public sealed class Layer : IdmlNode
{
    internal Layer(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    public string Name => GetAttribute("Name") ?? string.Empty;

    public bool Visible
    {
        get => GetAttribute("Visible") != "false";
        set => SetAttribute("Visible", value ? "true" : "false");
    }

    public bool Locked
    {
        get => GetAttribute("Locked") == "true";
        set => SetAttribute("Locked", value ? "true" : "false");
    }

    public bool Printable
    {
        get => GetAttribute("Printable") != "false";
        set => SetAttribute("Printable", value ? "true" : "false");
    }
}

/// <summary>Layers of the document (in designmap.xml).</summary>
public sealed partial class LayerCatalog
{
    private readonly IdmlDocument document;

    internal LayerCatalog(IdmlDocument document)
    {
        this.document = document;
    }

    public IReadOnlyList<Layer> All => document.DesignMap.Elements("Layer").Select(element => new Layer(document, element)).ToList();

    public Layer? Find(string name) => All.FirstOrDefault(layer => layer.Name == name);

    /// <summary>The layer new page items go to.</summary>
    public Layer? Active => All.FirstOrDefault(layer => layer.Id == document.DesignMap.Attribute("ActiveLayer")?.Value) ?? (All is [var first, ..] ? first : null);

    public void Activate(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        document.DesignMap.SetAttributeValue("ActiveLayer", layer.Id);
    }

    /// <summary>Adds a layer (or returns the existing one with that name).</summary>
    public Layer Add(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Find(name) is { } existing)
        {
            return existing;
        }
        var element = new XElement("Layer",
            new XAttribute("Self", document.NewId()),
            new XAttribute("Name", name),
            new XAttribute("Visible", "true"),
            new XAttribute("Locked", "false"),
            new XAttribute("IgnoreWrap", "false"),
            new XAttribute("ShowGuides", "true"),
            new XAttribute("LockGuides", "false"),
            new XAttribute("UI", "true"),
            new XAttribute("Expendable", "true"),
            new XAttribute("Printable", "true"),
            new XElement("Properties", new XElement("LayerColor", new XAttribute("type", "enumeration"), "LightBlue")));
        var anchor = document.DesignMap.Elements("Layer").LastOrDefault()
            ?? document.DesignMap.Elements(IdmlNames.PackagingNamespace + "Tags").LastOrDefault();
        if (anchor is null)
        {
            document.DesignMap.Add(element);
        }
        else
        {
            anchor.AddAfterSelf(element);
        }
        if (document.DesignMap.Attribute("ActiveLayer") is null)
        {
            document.DesignMap.SetAttributeValue("ActiveLayer", element.Attribute("Self")!.Value);
        }
        return new Layer(document, element);
    }
}
