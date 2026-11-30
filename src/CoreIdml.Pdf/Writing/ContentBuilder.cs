using System.Globalization;
using System.Text;
using CoreIdml.Dom;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Writing;

/// <summary>
/// Builds a page content stream (PDF operators) with invariant number formatting, and tracks the current
/// transformation matrix through <see cref="Save"/>, <see cref="Restore"/> and <see cref="Transform"/>, and whether
/// painting overprints (<see cref="Overprint"/>).
/// </summary>
internal sealed class ContentBuilder
{
    private readonly StringBuilder builder = new();
    private readonly Stack<(CoreIdml.Matrix Matrix, bool Overprint)> saved = new();

    // Whether the overprint parameters in effect overprint. A page starts knocking out (the PDF default), and so does a
    // form: it inherits its caller's state, and XObject() knocks out before drawing one.
    private bool overprint;

    /// <summary>
    /// Creates a content stream. With <paramref name="document"/>, a colour that is not a device colour (a spot colour,
    /// a mixed ink, a Lab colour: see <see cref="PdfDocumentBuilder.ColorSpace"/>) is selected in its own space and
    /// overprinting paints set the overprint parameters; without it such colours are drawn by their process
    /// equivalent and nothing overprints.
    /// </summary>
    public ContentBuilder(PdfDocumentBuilder? document = null)
    {
        Document = document;
    }

    /// <summary>The document this stream's resources belong to, for the streams of forms drawn into it.</summary>
    public PdfDocumentBuilder? Document { get; }

    public int Length => builder.Length;

    /// <summary>
    /// The current transformation matrix: user space to the page's default space. Pattern matrices are given in the
    /// default space, so a pattern that follows the user space is its own matrix followed by this one.
    /// </summary>
    public CoreIdml.Matrix CurrentMatrix { get; private set; } = CoreIdml.Matrix.Identity;

    public byte[] ToBytes() => Encoding.Latin1.GetBytes(builder.ToString());

    public ContentBuilder Raw(string operators)
    {
        builder.Append(operators).Append('\n');
        return this;
    }

    public ContentBuilder Save()
    {
        saved.Push((CurrentMatrix, overprint));
        return Raw("q");
    }

    public ContentBuilder Restore()
    {
        if (saved.Count > 0)
        {
            (CurrentMatrix, overprint) = saved.Pop();
        }
        return Raw("Q");
    }

    /// <summary>
    /// Makes the next paints overprint or knock out, setting the overprint parameters only when they change, as
    /// InDesign does: one ExtGState with <c>/OP true /op true /OPM 1</c> before an overprinting fill, stroke or text and
    /// one with <c>/OP false /op false /OPM 1</c> before the next paint that knocks out (03-color-overprint, every page).
    /// A no-op without a document.
    /// </summary>
    public ContentBuilder Overprint(bool on)
    {
        if (Document is null || overprint == on)
        {
            return this;
        }
        overprint = on;
        return GraphicsState(Document.OverprintState(on));
    }

    public ContentBuilder Transform(CoreIdml.Matrix m)
    {
        CurrentMatrix = m.Then(CurrentMatrix);
        return Raw($"{Number(m.A)} {Number(m.B)} {Number(m.C)} {Number(m.D)} {Number(m.Tx)} {Number(m.Ty)} cm");
    }

    /// <summary>Paints a shading resource over the current clip (<c>sh</c>), overprinting or not.</summary>
    public ContentBuilder PaintShading(string name, bool overprint = false) => Overprint(overprint).Raw(Name(name) + " sh");

    /// <summary>Selects a pattern resource as the fill or stroke colour, for a paint that overprints or not.</summary>
    public ContentBuilder PatternColor(string name, bool stroke, bool overprint = false) =>
        Overprint(overprint).Raw(stroke ? $"/Pattern CS {Name(name)} SCN" : $"/Pattern cs {Name(name)} scn");

    public ContentBuilder MoveTo(double x, double y) => Raw($"{Number(x)} {Number(y)} m");

    public ContentBuilder LineTo(double x, double y) => Raw($"{Number(x)} {Number(y)} l");

    public ContentBuilder CurveTo(double x1, double y1, double x2, double y2, double x3, double y3) =>
        Raw($"{Number(x1)} {Number(y1)} {Number(x2)} {Number(y2)} {Number(x3)} {Number(y3)} c");

    public ContentBuilder ClosePath() => Raw("h");

    public ContentBuilder Rectangle(double x, double y, double width, double height) =>
        Raw($"{Number(x)} {Number(y)} {Number(width)} {Number(height)} re");

    public ContentBuilder LineWidth(double width) => Raw($"{Number(width)} w");

    public ContentBuilder LineCap(int cap) => Raw(cap.ToString(CultureInfo.InvariantCulture) + " J");

    public ContentBuilder LineJoin(int join) => Raw(join.ToString(CultureInfo.InvariantCulture) + " j");

    public ContentBuilder MiterLimit(double limit) => Raw($"{Number(limit)} M");

    public ContentBuilder Dash(IReadOnlyList<double> pattern, double phase = 0) =>
        Raw("[" + string.Join(' ', pattern.Select(Number)) + "] " + Number(phase) + " d");

    /// <summary>Selects the fill colour, and whether the paints that use it overprint (<see cref="Overprints"/>).</summary>
    public ContentBuilder FillColor(ResolvedColor color) => Overprint(Overprints(color)).Raw(ColorOperator(color, stroke: false));

    /// <summary>Selects the stroke colour, and whether the paints that use it overprint (<see cref="Overprints"/>).</summary>
    public ContentBuilder StrokeColor(ResolvedColor color) => Overprint(Overprints(color)).Raw(ColorOperator(color, stroke: true));

    /// <summary>
    /// Whether a paint in <paramref name="color"/> overprints: its own overprint attribute
    /// (<see cref="ResolvedColor.Overprint"/>), or the [Black] swatch at 100% when the document overprints black
    /// (<see cref="PdfDocumentBuilder.OverprintBlack"/>).
    /// </summary>
    private bool Overprints(ResolvedColor color) => color.Overprint || (color.IsBlackSwatch && Document?.OverprintBlack == true);

    public ContentBuilder Fill(bool evenOdd = false) => Raw(evenOdd ? "f*" : "f");

    public ContentBuilder Stroke() => Raw("S");

    public ContentBuilder FillStroke(bool evenOdd = false) => Raw(evenOdd ? "B*" : "B");

    public ContentBuilder Clip(bool evenOdd = false) => Raw(evenOdd ? "W* n" : "W n");

    public ContentBuilder EndPath() => Raw("n");

    public ContentBuilder GraphicsState(string name) => Raw(Name(name) + " gs");

    /// <summary>Draws an image or form; it does not overprint (a form sets its own overprint parameters).</summary>
    public ContentBuilder XObject(string name) => Overprint(false).Raw(Name(name) + " Do");

    /// <summary>
    /// The operators that select <paramref name="color"/>: a device colour by <c>g</c>, <c>rg</c> or <c>k</c>; a spot
    /// colour or mixed ink as its tints in its Separation or DeviceN space (<c>/CS0 cs 0.4 scn</c>), a Lab colour as its
    /// L*a*b* values in the Lab space (<c>/CS0 cs 50 70 50 sc</c>), as InDesign writes them (03-color-swatches p1, p3,
    /// p4).
    /// </summary>
    public string ColorOperator(ResolvedColor color, bool stroke)
    {
        if (Document?.ColorSpace(color) is { } space)
        {
            var tints = color.Inks is not null ? color.InkTints! : color.Lab ?? color.Components;
            var select = color.Inks is not null ? "scn" : "sc";
            return $"{Name(space)} {(stroke ? "CS" : "cs")} {string.Join(' ', tints.Select(Number))} {(stroke ? select.ToUpperInvariant() : select)}";
        }
        var values = string.Join(' ', color.Components.Select(Number));
        var op = color.Space switch
        {
            ColorSpaceKind.Gray => "g",
            ColorSpaceKind.Rgb => "rg",
            _ => "k",
        };
        return values + " " + (stroke ? op.ToUpperInvariant() : op);
    }
}
