using System.Globalization;
using System.Text;
using CoreIdml.Dom;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Writing;

/// <summary>
/// Colour spaces beyond the device ones, as InDesign 20 writes them (03-color-swatches, 12-pdf-output,
/// 03-color-overprint and 03-color-gradients reference PDFs):
/// <list type="bullet">
/// <item>a spot colour is <c>[/Separation /&lt;ink&gt; &lt;alternate&gt; &lt;tint transform&gt;]</c>, the alternate
/// being the space the swatch is defined in (<c>/DeviceCMYK</c>, <c>/DeviceRGB</c>, or the Lab space below) and the tint
/// transform an exponential function (type 2, <c>/N 1</c>) from paper (<c>/C0</c>: no ink, white, or L* 100) to the
/// swatch's value (<c>/C1</c>); [Registration] is <c>/Separation /All</c> over CMYK 100/100/100/100;</item>
/// <item>a mixed ink is <c>[/DeviceN [/&lt;ink&gt; ...] /DeviceCMYK &lt;type 4 function&gt; &lt;&lt;/Subtype /NChannel
/// ...&gt;&gt;]</c>, its process inks named <c>/Cyan</c>, <c>/Magenta</c>, <c>/Yellow</c>, <c>/Black</c>, the
/// attributes listing the spot inks' Separation spaces (<c>/Colorants</c>) and, when a process ink takes part, the
/// process space (<c>/Process</c>);</item>
/// <item>a Lab colour is in <c>[/Lab &lt;&lt;/WhitePoint [0.964203 1 0.824905] /BlackPoint [0 0 0] /Range [-128 127
/// -128 127]&gt;&gt;]</c> (D50), selected with <c>sc</c>.</item>
/// </list>
/// Each space is written once and named in the shared resource dictionary (<c>/CS1</c>, <c>/CS2</c>, ...).
/// </summary>
internal sealed partial class PdfDocumentBuilder
{
    private readonly Dictionary<string, int> colorSpaceObjects = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> colorSpaceNames = [];
    private int? labSpace;

    /// <summary>
    /// The resource name of the colour space <paramref name="color"/> is drawn in, writing it on first use, or null for a
    /// device colour (DeviceGray, DeviceRGB, DeviceCMYK).
    /// </summary>
    public string? ColorSpace(ResolvedColor color)
    {
        if (color.Inks is { Count: > 0 } inks && color.InkTints?.Count == inks.Count)
        {
            return inks is [{ IsProcess: false } ink] ? Named(SeparationObject(ink)) : Named(DeviceNObject(inks));
        }
        if (color.Lab is { Count: 3 })
        {
            RequireNoLab("a colour");
            return Named(LabObject());
        }
        // PDF/X-4: RGB colour in the ICCBased RGB space (the caller's profile or the built-in sRGB; refused by PDF/X-1a).
        return color.Space == ColorSpaceKind.Rgb && PdfX is not null ? RgbColorSpaceName() : null;
    }

    /// <summary>The resource name of the ICCBased RGB space for vector colours (PDF/X-4).</summary>
    private string RgbColorSpaceName()
    {
        var space = RgbSpace("a colour");
        if (!colorSpaceObjects.TryGetValue(space, out var number))
        {
            number = writer.Reserve();
            writer.WriteObject(number, space);
            colorSpaceObjects[space] = number;
        }
        return Named(number);
    }

    private string Named(int number)
    {
        if (!colorSpaceNames.TryGetValue(number, out var name))
        {
            name = "CS" + (colorSpaceNames.Count + 1).ToString(CultureInfo.InvariantCulture);
            colorSpaceNames[number] = name;
        }
        return name;
    }

    /// <summary>The Lab colour space (D50 white point, as InDesign writes it), written once.</summary>
    private int LabObject()
    {
        if (labSpace is not { } number)
        {
            number = writer.Reserve();
            writer.WriteObject(number, "[/Lab <</WhitePoint [0.964203 1 0.824905] /BlackPoint [0 0 0] /Range [-128 127 -128 127]>>]");
            labSpace = number;
        }
        return number;
    }

    /// <summary>The Separation colour space of a spot ink, written once per ink and alternate.</summary>
    private int SeparationObject(ColorInk ink)
    {
        var alternate = ink.Alternate;
        string space, paper, solid, range;
        if (alternate.Lab is [var l, var a, var b])
        {
            RequireNoLab($"the spot colour {ink.Name}");
            space = Ref(LabObject());
            paper = "[100 0 0]";
            solid = $"[{Number(l)} {Number(a)} {Number(b)}]";
            range = "[0 100 -128 127 -128 127]";
        }
        else
        {
            var components = alternate.Components;
            (space, paper, range) = alternate.Space switch
            {
                ColorSpaceKind.Gray => ("/DeviceGray", "[1]", "[0 1]"),
                ColorSpaceKind.Rgb => (RgbSpace($"the spot colour {ink.Name}"), "[1 1 1]", "[0 1 0 1 0 1]"),
                _ => ("/DeviceCMYK", "[0 0 0 0]", "[0 1 0 1 0 1 0 1]"),
            };
            solid = "[" + string.Join(' ', components.Select(Number)) + "]";
        }
        var definition = $"[/Separation {Name(ink.Name)} {space} <</FunctionType 2 /Domain [0 1] /C0 {paper} /C1 {solid} /N 1 /Range {range}>>]";
        if (!colorSpaceObjects.TryGetValue(definition, out var number))
        {
            number = writer.Reserve();
            writer.WriteObject(number, definition);
            colorSpaceObjects[definition] = number;
        }
        return number;
    }

    /// <summary>
    /// The DeviceN colour space of a mixed ink's inks, written once per ink list: alternate DeviceCMYK through
    /// <see cref="InkMixFunction"/>, with NChannel attributes.
    /// </summary>
    private int DeviceNObject(IReadOnlyList<ColorInk> inks)
    {
        var key = "N|" + string.Join('|', inks.Select(ink => ink.IsProcess ? "process:" + ink.Name : ink.Name + "=" + string.Join(',', ink.Cmyk().Select(Number))));
        if (colorSpaceObjects.TryGetValue(key, out var existing))
        {
            return existing;
        }
        var function = writer.Reserve();
        var domain = string.Join(' ', inks.Select(_ => "0 1"));
        writer.WriteStream(function, $"/FunctionType 4 /Domain [{domain}] /Range [0 1 0 1 0 1 0 1]", Encoding.ASCII.GetBytes(InkMixFunction(inks)), compress);
        var attributes = new StringBuilder("<</Subtype /NChannel");
        var spots = inks.Where(ink => !ink.IsProcess).ToList();
        if (spots.Count > 0)
        {
            attributes.Append(" /Colorants <<");
            foreach (var spot in spots)
            {
                attributes.Append(' ').Append(Name(spot.Name)).Append(' ').Append(Ref(SeparationObject(spot)));
            }
            attributes.Append(">>");
        }
        if (inks.Any(ink => ink.IsProcess))
        {
            attributes.Append(" /Process <</ColorSpace /DeviceCMYK /Components [/Cyan /Magenta /Yellow /Black]>>");
        }
        attributes.Append(">>");
        var number = writer.Reserve();
        writer.WriteObject(number, $"[/DeviceN [{string.Join(' ', inks.Select(ink => Name(ink.Name)))}] /DeviceCMYK {Ref(function)} {attributes}]");
        colorSpaceObjects[key] = number;
        return number;
    }

    /// <summary>
    /// The tint transform InDesign writes for a DeviceN space (a PostScript calculator function, type 4): each CMYK
    /// channel is 1 − (1 − p) ∏ (1 − tᵢ aᵢ), where tᵢ are the spot inks' tints, aᵢ their alternates' value in that
    /// channel, and p the tint of the process ink of that channel if it takes part (0 otherwise). Written with
    /// InDesign's own sequence of operators (03-color-swatches p4: two spots plus Black, and two spots): the four
    /// accumulators go under the inputs, starting at 1 or 1 − p; each in turn is rolled to the top, multiplied by
    /// the spot factors, complemented and rolled back; the inputs are popped at the end.
    /// </summary>
    internal static string InkMixFunction(IReadOnlyList<ColorInk> inks)
    {
        static string F(double value) => value.ToString("0.000000", CultureInfo.InvariantCulture);
        string[] process = ["Cyan", "Magenta", "Yellow", "Black"];
        var n = inks.Count;
        var code = new StringBuilder("{");
        for (var channel = 0; channel < 4; channel++)
        {
            var own = -1;
            for (var i = 0; i < n; i++)
            {
                if (inks[i].IsProcess && inks[i].Name == process[channel])
                {
                    own = i;
                }
            }
            code.Append(own >= 0 ? $"{n - 1 - own} index {F(1)} cvr exch sub " : $"{F(1)} ").Append(CultureInfo.InvariantCulture, $"{n + 1} 1 roll ");
        }
        var alternates = inks.Select(ink => ink.IsProcess ? null : ink.Cmyk()).ToList();
        for (var channel = 0; channel < 4; channel++)
        {
            var depth = n + 4 - channel;
            code.Append(CultureInfo.InvariantCulture, $"{depth} -1 roll ");
            for (var i = 0; i < n; i++)
            {
                if (alternates[i] is { } alternate)
                {
                    code.Append(CultureInfo.InvariantCulture, $"{n - i} index {F(alternate[channel])} mul {F(1)} cvr exch sub mul ");
                }
            }
            code.Append(CultureInfo.InvariantCulture, $"{F(1)} cvr exch sub {depth} 1 roll ");
        }
        for (var i = 0; i < n; i++)
        {
            code.Append("pop ");
        }
        return code.Append('}').ToString();
    }

    /// <summary>The <c>/ColorSpace</c> entries of the shared resource dictionary.</summary>
    private string ColorSpaceResources()
    {
        if (colorSpaceNames.Count == 0)
        {
            return string.Empty;
        }
        var builder = new StringBuilder(" /ColorSpace <<");
        foreach (var (number, name) in colorSpaceNames)
        {
            builder.Append(CultureInfo.InvariantCulture, $" /{name} {Ref(number)}");
        }
        return builder.Append(">>").ToString();
    }
}
