using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Writing;

namespace CoreIdml.Pdf.Rendering;

internal sealed partial class IdmlRenderer
{
    private const double Kappa = 0.5522847498307936;

    // Half-angles of the narrow (simple, triangle, barbed, curved) and wide (simple wide, triangle wide) heads.
    private static readonly double Tan20 = Math.Tan(20 * Math.PI / 180);
    private static readonly double Sin20 = Math.Sin(20 * Math.PI / 180);
    private const double TanWide = 0.92980;
    private static readonly double SinWide = Math.Sin(Math.Atan(TanWide));

    /// <summary>
    /// An arrowhead of a line or open path (Stroke panel Start and End: <c>LeftLineEnd</c> at the path's first point,
    /// <c>RightLineEnd</c> at its last). <see cref="Tip"/> is the head's outer end, <see cref="Direction"/> points out
    /// of the path along the head, and <see cref="Size"/> is the stroke weight times <c>LeftArrowHeadScale</c> /
    /// <c>RightArrowHeadScale</c> (percent, default 100).
    /// </summary>
    /// <remarks>
    /// Measured in InDesign's own PDF of <c>tests/doc-samples/02-item-arrowheads</c> (weights 1 to 12 pt, scales 50 to
    /// 400 %, every shape, both alignments). By default (<c>ArrowHeadAlignment</c> absent or <c>InsidePath</c>) the tip
    /// is on the end of the path and the stroke stops inside the head: the end anchor moves back along the head, with
    /// its direction handle, by <see cref="Attach"/>. <c>OutsidePath</c> keeps the path whole and moves the head out
    /// by the same distance. Triangles do not grow in proportion to the weight (see <see cref="TriangleLength"/>);
    /// circles, squares and bars do. Heads are solid on a dashed stroke.
    /// </remarks>
    private sealed record LineEnd(string Shape, Point Tip, Point Direction, double Size);

    /// <summary>The ends to draw on <paramref name="contours"/>, and the contours the stroke is drawn with (shortened for the default alignment).</summary>
    private (List<LineEnd> Ends, IReadOnlyList<PathContour> Contours) LineEnds(PageItem item, IReadOnlyList<PathContour> contours, double weight)
    {
        var element = item.Element;
        var start = resolver.Item(element, "LeftLineEnd") is { } left && left != "None" ? left : null;
        var end = resolver.Item(element, "RightLineEnd") is { } right && right != "None" ? right : null;
        var ends = new List<LineEnd>();
        if (start is null && end is null || !contours.Any(contour => contour.IsOpen && contour.Points.Count >= 2))
        {
            return (ends, contours);
        }
        var outside = resolver.Item(element, "ArrowHeadAlignment") == "OutsidePath";
        var shortened = new List<PathContour>(contours.Count);
        foreach (var contour in contours)
        {
            if (!contour.IsOpen || contour.Points.Count < 2)
            {
                shortened.Add(contour);
                continue;
            }
            var points = contour.Points.ToList();
            foreach (var (shape, scaleName, first) in (ReadOnlySpan<(string?, string, bool)>)[(start, "LeftArrowHeadScale", true), (end, "RightArrowHeadScale", false)])
            {
                var size = weight * Values.Number(resolver.Item(element, scaleName), 100) / 100;
                if (shape is null || size <= 0 || Attach(shape, size) is not { } attach)
                {
                    continue;
                }
                var (index, neighbour) = first ? (0, 1) : (points.Count - 1, points.Count - 2);
                var anchor = points[index];
                var other = points[neighbour];
                // The direction the path leaves its end in: the end's handle, else the neighbour's, else the neighbour.
                var toward = first ? anchor.RightDirection : anchor.LeftDirection;
                var from = toward != anchor.Anchor ? toward
                    : (first ? other.LeftDirection : other.RightDirection) is var handle && handle != other.Anchor ? handle
                    : other.Anchor;
                var length = Distance(from, anchor.Anchor);
                if (length < 1e-9)
                {
                    continue;
                }
                var direction = new Point((anchor.Anchor.X - from.X) / length, (anchor.Anchor.Y - from.Y) / length);
                if (outside)
                {
                    ends.Add(new LineEnd(shape, Move(anchor.Anchor, direction, attach), direction, size));
                    continue;
                }
                ends.Add(new LineEnd(shape, anchor.Anchor, direction, size));
                // The stroke stops where the head is attached: the end point and its handles move back together, as
                // InDesign moves them (a curved last segment keeps the other control point).
                var back = -Math.Min(attach, Distance(other.Anchor, anchor.Anchor) * 0.999);
                points[index] = new PathPoint(Move(anchor.Anchor, direction, back), Move(anchor.LeftDirection, direction, back), Move(anchor.RightDirection, direction, back));
            }
            shortened.Add(new PathContour(true, points));
        }
        return (ends, shortened);
    }

    private static Point Move(Point point, Point direction, double distance) =>
        new(point.X + (direction.X * distance), point.Y + (direction.Y * distance));

    private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    /// <summary>
    /// Length of a triangle, barbed or curved head of <paramref name="size"/>: as wide as the stroke at
    /// <c>size / (2 tan 20°)</c> from the tip, then 5.639 √size longer (within 0.001 pt of InDesign at 1 to 12 pt).
    /// </summary>
    private static double TriangleLength(double size) => (size / (2 * Tan20)) + (5.639 * Math.Sqrt(size));

    /// <summary>Length of a wide triangle head, measured at 2 pt and scaled as the triangle.</summary>
    private static double WideTriangleLength(double size) => (size / (2 * TanWide)) + (3.6618 * Math.Sqrt(size));

    /// <summary>
    /// How far back from the tip the stroke is attached to the head (where it stops, or, outside the path, how far the
    /// head is moved out); null for an unknown shape, which is not drawn.
    /// </summary>
    private static double? Attach(string shape, double size) => shape switch
    {
        // The vertex of the open V: its mitred outline reaches the tip.
        "SimpleArrowHead" => size / (2 * Sin20),
        "SimpleWideArrowHead" => size / (2 * SinWide),
        "TriangleArrowHead" or "BarbedArrowHead" or "CurvedArrowHead" => Math.Min(4 + (size / (2 * Sin20)), TriangleLength(size)),
        "TriangleWideArrowHead" => Math.Min(3 + (size / (2 * SinWide)), WideTriangleLength(size)),
        // The far side of the outline, the centre of the solid shapes, the middle of the bar.
        "CircleArrowHead" or "SquareArrowHead" => 4.5 * size,
        "CircleSolidArrowHead" or "SquareSolidArrowHead" => 2 * size,
        "BarArrowHead" => size / 2,
        _ => null,
    };

    /// <summary>
    /// Draws the arrowheads in the stroke's colour, already selected for stroking; <paramref name="fillPattern"/> is
    /// the stroke's gradient pattern, if it has one, to fill the solid heads with.
    /// </summary>
    private static void DrawLineEnds(List<LineEnd> ends, ContentBuilder content, ResolvedColor? color, string? fillPattern)
    {
        if (ends.Count == 0)
        {
            return;
        }
        if (fillPattern is not null)
        {
            content.PatternColor(fillPattern, stroke: false);
        }
        else if (color is not null)
        {
            content.FillColor(color);
        }
        // Solid, whatever the stroke's dashes; sharp corners.
        content.Dash([]).LineCap(0).LineJoin(0).MiterLimit(4);
        foreach (var end in ends)
        {
            var (tip, d, e) = (end.Tip, end.Direction, end.Size);
            // u back from the tip, towards the path; v across it.
            Point P(double u, double v) => new(tip.X - (d.X * u) - (d.Y * v), tip.Y - (d.Y * u) + (d.X * v));
            void MoveTo(double u, double v)
            {
                var p = P(u, v);
                content.MoveTo(p.X, p.Y);
            }
            void LineTo(double u, double v)
            {
                var p = P(u, v);
                content.LineTo(p.X, p.Y);
            }
            void CurveTo(double u1, double v1, double u2, double v2, double u3, double v3)
            {
                var (a, b, c) = (P(u1, v1), P(u2, v2), P(u3, v3));
                content.CurveTo(a.X, a.Y, b.X, b.Y, c.X, c.Y);
            }
            void Circle(double cu, double r)
            {
                var o = r * Kappa;
                MoveTo(cu + r, 0);
                CurveTo(cu + r, o, cu + o, r, cu, r);
                CurveTo(cu - o, r, cu - r, o, cu - r, 0);
                CurveTo(cu - r, -o, cu - o, -r, cu, -r);
                CurveTo(cu + o, -r, cu + r, -o, cu + r, 0);
                content.ClosePath();
            }
            void Polygon(params ReadOnlySpan<(double U, double V)> corners)
            {
                MoveTo(corners[0].U, corners[0].V);
                foreach (var (u, v) in corners[1..])
                {
                    LineTo(u, v);
                }
                content.ClosePath();
            }
            switch (end.Shape)
            {
                case "SimpleArrowHead" or "SimpleWideArrowHead":
                {
                    // An open V stroked at the head's size, its arms measured at 2 pt (10.195 by 3.71, and 5.081 by
                    // 4.724 for the wide one) and scaled as the triangle's head.
                    var wide = end.Shape == "SimpleWideArrowHead";
                    var vertex = Attach(end.Shape, e)!.Value;
                    var arm = (wide ? 3.5928 : 7.2089) * Math.Sqrt(e);
                    var half = arm * (wide ? TanWide : Tan20);
                    content.LineWidth(e);
                    MoveTo(vertex + arm, half);
                    LineTo(vertex, 0);
                    LineTo(vertex + arm, -half);
                    content.Stroke();
                    break;
                }
                case "TriangleArrowHead" or "TriangleWideArrowHead":
                {
                    var wide = end.Shape == "TriangleWideArrowHead";
                    var length = wide ? WideTriangleLength(e) : TriangleLength(e);
                    var half = length * (wide ? TanWide : Tan20);
                    Polygon((0, 0), (length, half), (length, -half));
                    content.Fill();
                    break;
                }
                case "BarbedArrowHead":
                {
                    // The triangle notched back to where the stroke is attached.
                    var length = TriangleLength(e);
                    var half = length * Tan20;
                    Polygon((0, 0), (length, half), (Attach(end.Shape, e)!.Value, 0), (length, -half));
                    content.Fill();
                    break;
                }
                case "CurvedArrowHead":
                {
                    // The triangle with its back curved in towards the attachment point.
                    var length = TriangleLength(e);
                    var half = length * Tan20;
                    MoveTo(0, 0);
                    LineTo(length, -half);
                    CurveTo(length, -half, Attach(end.Shape, e)!.Value, 0, length, half);
                    content.ClosePath();
                    content.Fill();
                    break;
                }
                case "CircleArrowHead":
                    content.LineWidth(e);
                    Circle(2.5 * e, 2 * e);
                    content.Stroke();
                    break;
                case "CircleSolidArrowHead":
                    Circle(2 * e, 2 * e);
                    content.Fill();
                    break;
                case "SquareArrowHead":
                    content.LineWidth(e);
                    Polygon((0.5 * e, 2 * e), (4.5 * e, 2 * e), (4.5 * e, -2 * e), (0.5 * e, -2 * e));
                    content.Stroke();
                    break;
                case "SquareSolidArrowHead":
                    Polygon((0, 2 * e), (4 * e, 2 * e), (4 * e, -2 * e), (0, -2 * e));
                    content.Fill();
                    break;
                case "BarArrowHead":
                    Polygon((0, 2.25 * e), (e, 2.25 * e), (e, -2.25 * e), (0, -2.25 * e));
                    content.Fill();
                    break;
            }
        }
    }
}
