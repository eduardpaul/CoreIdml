using System.Globalization;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Reads what a PDF's pages paint with, for comparing ours with InDesign's: the colour spaces selected by the content
/// streams (including Form XObjects), each described by its kind and definition, and the ExtGStates set.
/// </summary>
internal static class PdfStructure
{
    public static IToken Resolve(PdfDocument pdf, IToken token) =>
        token is IndirectReferenceToken reference ? Resolve(pdf, pdf.Structure.GetObject(reference.Data).Data) : token;

    public static DictionaryToken? Dictionary(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) ? Resolve(pdf, value) switch
        {
            DictionaryToken d => d,
            StreamToken s => s.StreamDictionary,
            _ => null,
        } : null;

    public static string? NameOf(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) && Resolve(pdf, value) is NameToken name ? name.Data : null;

    public static double? NumberOf(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) && Resolve(pdf, value) is NumericToken number ? number.Double : null;

    public static bool? BoolOf(PdfDocument pdf, DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var value) && Resolve(pdf, value) is BooleanToken flag ? flag.Data : null;

    public static double[] Numbers(PdfDocument pdf, IToken token) =>
        ((ArrayToken)Resolve(pdf, token)).Data.Select(value => ((NumericToken)Resolve(pdf, value)).Double).ToArray();

    /// <summary>A stream's bytes, inflated when it is FlateDecode.</summary>
    public static byte[] StreamBytes(PdfDocument pdf, StreamToken stream)
    {
        var data = stream.Data.ToArray();
        var filter = stream.StreamDictionary.Data.TryGetValue("Filter", out var value) ? Resolve(pdf, value) : null;
        var flate = filter is NameToken { Data: "FlateDecode" } || (filter is ArrayToken array && array.Data.Any(token => token is NameToken { Data: "FlateDecode" }));
        if (!flate)
        {
            return data;
        }
        using var input = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>
    /// A colour space, described independently of object numbers and resource names: "DeviceCMYK", "Lab",
    /// "Separation Spot Orange DeviceCMYK C0=[0 0 0 0] C1=[0 0.7 1 0]", "DeviceN Spot Orange|Black DeviceCMYK
    /// colorants=Spot Orange process=DeviceCMYK", "Pattern".
    /// </summary>
    public static string Describe(PdfDocument pdf, IToken token)
    {
        var resolved = Resolve(pdf, token);
        if (resolved is NameToken name)
        {
            return name.Data;
        }
        var array = ((ArrayToken)resolved).Data;
        var kind = ((NameToken)Resolve(pdf, array[0])).Data;
        switch (kind)
        {
            case "Separation":
            {
                var function = (DictionaryToken)(Resolve(pdf, array[3]) is StreamToken s ? s.StreamDictionary : Resolve(pdf, array[3]));
                return $"Separation {((NameToken)Resolve(pdf, array[1])).Data} {Describe(pdf, array[2])} C0=[{Format(Numbers(pdf, function.Data["C0"]))}] C1=[{Format(Numbers(pdf, function.Data["C1"]))}]";
            }
            case "DeviceN":
            {
                var names = string.Join('|', ((ArrayToken)Resolve(pdf, array[1])).Data.Select(item => ((NameToken)Resolve(pdf, item)).Data));
                var text = $"DeviceN {names} {Describe(pdf, array[2])}";
                if (array.Count > 4 && Resolve(pdf, array[4]) is DictionaryToken attributes)
                {
                    if (Dictionary(pdf, attributes, "Colorants") is { } colorants)
                    {
                        text += " colorants=" + string.Join('|', colorants.Data.Keys.Order(StringComparer.Ordinal).Select(key => Describe(pdf, colorants.Data[key])));
                    }
                    if (Dictionary(pdf, attributes, "Process") is { } process)
                    {
                        text += " process=" + Describe(pdf, process.Data["ColorSpace"]);
                    }
                }
                return text;
            }
            case "Lab":
            {
                var parameters = (DictionaryToken)Resolve(pdf, array[1]);
                return $"Lab white=[{Format(Numbers(pdf, parameters.Data["WhitePoint"]))}]";
            }
            case "ICCBased":
                return "ICCBased";
            case "Indexed":
                return "Indexed " + Describe(pdf, array[1]);
            default:
                return kind;
        }
    }

    public static string Format(IEnumerable<double> values) =>
        string.Join(' ', values.Select(value => Math.Round(value, 4).ToString(CultureInfo.InvariantCulture)));

    /// <summary>One colour selection: fill or stroke, the space, and the operands of sc/scn (tints, Lab values).</summary>
    public sealed record ColorUse(bool Stroke, string Space, string Values);

    /// <summary>One <c>gs</c>: the ExtGState's entries that matter for print (overprint, alpha, blend mode).</summary>
    public sealed record StateUse(bool? FillOverprint, bool? StrokeOverprint, double? OverprintMode, double? FillAlpha, double? StrokeAlpha, string? Blend);

    /// <summary>
    /// One paint: <paramref name="Kind"/> fill, stroke, text (filled), textStroke, shading or image; the colour it paints
    /// with ("DeviceCMYK 1 0 0 0", "Separation Spot Orange ... 0.4"; empty for shadings and images); whether it
    /// overprints (<c>/op</c> for fills, <c>/OP</c> for strokes, as the ExtGStates in effect set them) and the overprint
    /// mode in effect.
    /// </summary>
    public sealed record Paint(string Kind, string Color, bool Overprint, double OverprintMode);

    /// <summary>A stroked straight segment in the page's default space, with its stroke colour and width.</summary>
    public sealed record Line(double X1, double Y1, double X2, double Y2, string Color, double Width);

    /// <summary>A filled rectangle (<c>re f</c>) in the page's default space (x, y the lower left corner) and its fill.</summary>
    public sealed record Box(double X, double Y, double Width, double Height, string Color);

    /// <summary>What a page's content (and the forms it draws) selects and paints.</summary>
    public sealed record PageUse(List<ColorUse> Colors, List<StateUse> States, List<Paint> Paints, List<Line> Lines, List<Box> Boxes);

    public static PageUse Uses(PdfDocument pdf, int pageNumber)
    {
        var page = pdf.GetPage(pageNumber).Dictionary;
        var use = new PageUse([], [], [], [], []);
        var resources = Dictionary(pdf, page, "Resources")!;
        var state = new GraphicState();
        foreach (var content in ContentStreams(pdf, page))
        {
            Walk(pdf, Encoding.Latin1.GetString(content), resources, use, state, depth: 0);
        }
        return use;
    }

    private static IEnumerable<byte[]> ContentStreams(PdfDocument pdf, DictionaryToken page)
    {
        var contents = Resolve(pdf, page.Data["Contents"]);
        if (contents is StreamToken single)
        {
            yield return StreamBytes(pdf, single);
        }
        else if (contents is ArrayToken many)
        {
            foreach (var item in many.Data)
            {
                yield return StreamBytes(pdf, (StreamToken)Resolve(pdf, item));
            }
        }
    }

    /// <summary>The parts of the graphics state the walk follows (saved and restored by q and Q).</summary>
    private sealed class GraphicState
    {
        public string FillSpace { get; set; } = "DeviceGray";

        public string StrokeSpace { get; set; } = "DeviceGray";

        public string FillColor { get; set; } = "DeviceGray 0";

        public string StrokeColor { get; set; } = "DeviceGray 0";

        public bool FillOverprint { get; set; }

        public bool StrokeOverprint { get; set; }

        public double OverprintMode { get; set; }

        public int TextMode { get; set; }

        /// <summary>The current transformation matrix [a b c d e f].</summary>
        public double[] Matrix { get; set; } = [1, 0, 0, 1, 0, 0];

        public double LineWidth { get; set; } = 1;

        public GraphicState Copy()
        {
            var copy = (GraphicState)MemberwiseClone();
            copy.Matrix = (double[])Matrix.Clone();
            return copy;
        }

        public (double X, double Y) Apply(double x, double y) =>
            (Math.Round((Matrix[0] * x) + (Matrix[2] * y) + Matrix[4], 3), Math.Round((Matrix[1] * x) + (Matrix[3] * y) + Matrix[5], 3));
    }

    private static void Walk(PdfDocument pdf, string content, DictionaryToken resources, PageUse use, GraphicState start, int depth)
    {
        var state = start.Copy();
        var stack = new Stack<GraphicState>();
        var operands = new List<string>();
        // The path under construction: straight segments and rectangles, in default space.
        var segments = new List<(double, double, double, double)>();
        var rectangles = new List<(double, double, double, double)>();
        (double X, double Y) current = default, subpathStart = default;
        double Operand(int index) => double.Parse(operands[index], CultureInfo.InvariantCulture);
        string Values() => Format(operands.Where(value => value[0] != '/').Select(value => double.Parse(value, CultureInfo.InvariantCulture)));
        // Paint colours to 2 decimals: InDesign writes 3 (0.235 for 60/255), CoreIdml 4.
        string Rounded() => string.Join(' ', operands.Where(value => value[0] != '/').Select(value => Math.Round(double.Parse(value, CultureInfo.InvariantCulture), 2).ToString(CultureInfo.InvariantCulture)));
        foreach (var token in Tokens(content))
        {
            if (token[0] is '/' or '-' or '.' or '[' or ']' || char.IsDigit(token[0]) || token[0] is '(' or '<')
            {
                operands.Add(token);
                continue;
            }
            switch (token)
            {
                case "q":
                    stack.Push(state.Copy());
                    break;
                case "Q" when stack.Count > 0:
                    state = stack.Pop();
                    break;
                case "cs" or "CS":
                {
                    var name = operands[^1][1..];
                    var space = name is "DeviceGray" or "DeviceRGB" or "DeviceCMYK" or "Pattern"
                        ? name
                        : Describe(pdf, Dictionary(pdf, resources, "ColorSpace")!.Data[name]);
                    if (token == "cs")
                    {
                        state.FillSpace = space;
                    }
                    else
                    {
                        state.StrokeSpace = space;
                    }
                    break;
                }
                case "sc" or "scn" or "SC" or "SCN":
                {
                    var stroke = token[0] == 'S';
                    var space = stroke ? state.StrokeSpace : state.FillSpace;
                    var color = space == "Pattern" ? "Pattern" : space + " " + Rounded();
                    if (stroke)
                    {
                        state.StrokeColor = color;
                    }
                    else
                    {
                        state.FillColor = color;
                    }
                    if (space is not ("DeviceGray" or "DeviceRGB" or "DeviceCMYK" or "Pattern"))
                    {
                        use.Colors.Add(new ColorUse(stroke, space, Values()));
                    }
                    break;
                }
                case "g" or "rg" or "k":
                    state.FillSpace = token switch { "g" => "DeviceGray", "rg" => "DeviceRGB", _ => "DeviceCMYK" };
                    state.FillColor = state.FillSpace + " " + Rounded();
                    break;
                case "G" or "RG" or "K":
                    state.StrokeSpace = token switch { "G" => "DeviceGray", "RG" => "DeviceRGB", _ => "DeviceCMYK" };
                    state.StrokeColor = state.StrokeSpace + " " + Rounded();
                    break;
                case "cm":
                {
                    var m = Enumerable.Range(0, 6).Select(Operand).ToArray();
                    var t = state.Matrix;
                    state.Matrix =
                    [
                        (m[0] * t[0]) + (m[1] * t[2]), (m[0] * t[1]) + (m[1] * t[3]),
                        (m[2] * t[0]) + (m[3] * t[2]), (m[2] * t[1]) + (m[3] * t[3]),
                        (m[4] * t[0]) + (m[5] * t[2]) + t[4], (m[4] * t[1]) + (m[5] * t[3]) + t[5],
                    ];
                    break;
                }
                case "w":
                    state.LineWidth = Operand(0);
                    break;
                case "m":
                    current = subpathStart = state.Apply(Operand(0), Operand(1));
                    break;
                case "l":
                {
                    var next = state.Apply(Operand(0), Operand(1));
                    segments.Add((current.X, current.Y, next.X, next.Y));
                    current = next;
                    break;
                }
                case "c":
                    current = state.Apply(Operand(4), Operand(5));
                    break;
                case "h":
                    current = subpathStart;
                    break;
                case "re":
                {
                    var (x, y) = state.Apply(Operand(0), Operand(1));
                    var (x2, y2) = state.Apply(Operand(0) + Operand(2), Operand(1) + Operand(3));
                    rectangles.Add((Math.Min(x, x2), Math.Min(y, y2), Math.Round(Math.Abs(x2 - x), 3), Math.Round(Math.Abs(y2 - y), 3)));
                    break;
                }
                case "n":
                    segments.Clear();
                    rectangles.Clear();
                    break;
                case "Tr":
                    state.TextMode = (int)double.Parse(operands[^1], CultureInfo.InvariantCulture);
                    break;
                case "gs":
                {
                    var graphics = Dictionary(pdf, Dictionary(pdf, resources, "ExtGState")!, operands[^1][1..])!;
                    var entry = new StateUse(BoolOf(pdf, graphics, "op"), BoolOf(pdf, graphics, "OP"), NumberOf(pdf, graphics, "OPM"),
                        NumberOf(pdf, graphics, "ca"), NumberOf(pdf, graphics, "CA"), NameOf(pdf, graphics, "BM"));
                    use.States.Add(entry);
                    // /OP sets both when /op is absent (PDF 32000-1 8.4.5).
                    if (entry.StrokeOverprint is { } strokeOverprint)
                    {
                        state.StrokeOverprint = strokeOverprint;
                        state.FillOverprint = entry.FillOverprint ?? strokeOverprint;
                    }
                    else if (entry.FillOverprint is { } fillOverprint)
                    {
                        state.FillOverprint = fillOverprint;
                    }
                    state.OverprintMode = entry.OverprintMode ?? state.OverprintMode;
                    break;
                }
                case "f" or "F" or "f*":
                    use.Paints.Add(new Paint("fill", state.FillColor, state.FillOverprint, state.OverprintMode));
                    use.Boxes.AddRange(rectangles.Select(box => new Box(box.Item1, box.Item2, box.Item3, box.Item4, state.FillColor)));
                    segments.Clear();
                    rectangles.Clear();
                    break;
                case "S" or "s":
                    use.Paints.Add(new Paint("stroke", state.StrokeColor, state.StrokeOverprint, state.OverprintMode));
                    use.Lines.AddRange(segments.Select(segment => new Line(segment.Item1, segment.Item2, segment.Item3, segment.Item4, state.StrokeColor, state.LineWidth)));
                    segments.Clear();
                    rectangles.Clear();
                    break;
                case "B" or "B*" or "b" or "b*":
                    use.Paints.Add(new Paint("fill", state.FillColor, state.FillOverprint, state.OverprintMode));
                    use.Paints.Add(new Paint("stroke", state.StrokeColor, state.StrokeOverprint, state.OverprintMode));
                    break;
                case "Tj" or "TJ":
                    if (state.TextMode is 0 or 2 or 4 or 6)
                    {
                        use.Paints.Add(new Paint("text", state.FillColor, state.FillOverprint, state.OverprintMode));
                    }
                    if (state.TextMode is 1 or 2 or 5 or 6)
                    {
                        use.Paints.Add(new Paint("textStroke", state.StrokeColor, state.StrokeOverprint, state.OverprintMode));
                    }
                    break;
                case "sh":
                    use.Paints.Add(new Paint("shading", string.Empty, state.FillOverprint, state.OverprintMode));
                    break;
                case "Do" when depth < 8:
                {
                    var xobject = Resolve(pdf, Dictionary(pdf, resources, "XObject")!.Data[operands[^1][1..]]);
                    if (xobject is StreamToken form && NameOf(pdf, form.StreamDictionary, "Subtype") == "Form")
                    {
                        var formResources = Dictionary(pdf, form.StreamDictionary, "Resources") ?? resources;
                        Walk(pdf, Encoding.Latin1.GetString(StreamBytes(pdf, form)), formResources, use, state, depth + 1);
                    }
                    else
                    {
                        use.Paints.Add(new Paint("image", string.Empty, state.FillOverprint, state.OverprintMode));
                    }
                    break;
                }
            }
            operands.Clear();
        }
    }

    /// <summary>Content stream tokens: names, numbers, operators; strings and arrays as single opaque tokens.</summary>
    private static IEnumerable<string> Tokens(string content)
    {
        var i = 0;
        while (i < content.Length)
        {
            var c = content[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '%')
            {
                while (i < content.Length && content[i] is not ('\n' or '\r'))
                {
                    i++;
                }
            }
            else if (c == '(')
            {
                var start = i;
                var level = 0;
                for (; i < content.Length; i++)
                {
                    if (content[i] == '\\')
                    {
                        i++;
                    }
                    else if (content[i] == '(')
                    {
                        level++;
                    }
                    else if (content[i] == ')' && --level == 0)
                    {
                        i++;
                        break;
                    }
                }
                yield return content[start..i];
            }
            else if (c == '<' && i + 1 < content.Length && content[i + 1] == '<')
            {
                // An inline dictionary (BDC properties, inline images): skip to its end.
                var end = content.IndexOf(">>", i, StringComparison.Ordinal);
                yield return "<<>>";
                i = end < 0 ? content.Length : end + 2;
            }
            else if (c == '<')
            {
                var end = content.IndexOf('>', i);
                yield return content[i..(end + 1)];
                i = end + 1;
            }
            else if (c is '[' or ']' or '{' or '}')
            {
                yield return c.ToString();
                i++;
            }
            else
            {
                var start = i;
                i++;
                while (i < content.Length && !char.IsWhiteSpace(content[i]) && content[i] is not ('/' or '[' or ']' or '(' or ')' or '<' or '>' or '{' or '}' or '%'))
                {
                    i++;
                }
                var token = content[start..i];
                if (token == "BI")
                {
                    // Inline image data: skip to EI.
                    var end = content.IndexOf("EI", i, StringComparison.Ordinal);
                    i = end < 0 ? content.Length : end + 2;
                    continue;
                }
                yield return token;
            }
        }
    }
}
