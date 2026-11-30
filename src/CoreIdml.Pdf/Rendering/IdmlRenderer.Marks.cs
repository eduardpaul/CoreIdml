using System.Globalization;
using CoreIdml.Dom;
using CoreIdml.Pdf.Fonts;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Writing;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Rendering;

/// <summary>
/// Printer's marks (<see cref="PdfExportOptions.PrinterMarks"/>), as InDesign 20 draws All Printer's Marks with the
/// default type, 0.25 pt weight and 6 pt offset. Measured in two local exports that are not in the sample package
/// (they embed Minion Pro): 12-pdf-output <c>reference-marks.pdf</c> (Letter, 9 pt bleed, no slug) and 01-doc-bleed-slug
/// <c>reference-bleed-marks.pdf</c> (Letter, 9 pt bleed, slug 36 pt top and bottom, 18 pt at the sides):
/// <list type="bullet">
/// <item>the page grows by 30 pt at each side (bleed + 21: the bleed marks' reach), or by the slug where it is larger
/// (36 pt top and bottom in the second file): MediaBox and CropBox [0 0 672 852] and [0 0 672 864], TrimBox and
/// ArtBox the trim, BleedBox the bleed; page items are not clipped;</item>
/// <item>every mark is in <c>[/Separation /All /DeviceGray]</c> (Registration), drawn twice: first at tint 0 (white)
/// and 1.25 pt, a halo, then at tint 1 and 0.25 pt, knocking out;</item>
/// <item>crop marks on the trim lines from 6 to 21 pt outside the trim; bleed marks on the bleed lines from 3 to 21 pt
/// outside the bleed, clipped to the page;</item>
/// <item>registration targets centred 13.5 pt outside the middle of each trim edge: a circle of radius 5, a cross 12
/// long, a disc of radius 3 filled in Registration with a white cross 6 long;</item>
/// <item>colour bars above the trim, 14 pt squares stroked 1 pt in a 65% Registration tint, outer edge 6 pt from the
/// trim: a Registration ramp 100% to 0% in 10% steps from 6 pt inside the left trim edge, and yellow, magenta, cyan,
/// blue (C+M), green (C+Y), red (M+Y), black, and yellow, magenta, cyan, black at 50%, ending 6 pt inside the right
/// edge;</item>
/// <item>the page information line, 6 pt on a baseline 15 pt below the trim: the document's file name and the page
/// name ("source.indd   1") from 10 pt inside the left trim edge, the date and time ("20/11/2026   11:02:50") ending
/// 12 pt inside the right edge, each with a 0.4 pt white outline under the Registration fill. InDesign sets it in
/// Minion Pro, a commercial font; this uses an embeddable serif (<see cref="FontLibrary.SerifFallback"/>).</item>
/// </list>
/// Only the defaults were measured: how a different weight or offset moves the bleed marks, targets and page
/// information, and how the page grows without a bleed, are from memory (the marks keep their measured distances
/// from the trim plus the offset's change; the halo is the weight plus 1 pt).
/// </summary>
internal sealed partial class IdmlRenderer
{
    private const double CropLength = 15;
    private const double BleedMarkGap = 3;
    private const double BleedMarkLength = 18;
    private const double TargetDistance = 7.5;
    private const double BarSize = 14;

    private static readonly ColorInk AllInks = new("All", new ResolvedColor(ColorSpaceKind.Gray, [0]));

    /// <summary>Registration (every separation) at <paramref name="tint"/>, the colour of every mark.</summary>
    private static ResolvedColor Registration(double tint) => ResolvedColor.Mix([AllInks], [tint]);

    /// <summary>
    /// How far the page reaches beyond the trim on each side with printer's marks: enough for the bleed marks (the bleed
    /// plus 21 pt), the crop marks, targets and colour bars (the offset plus 15 pt), or the document's slug when that is
    /// larger (measured: 30 pt with a 9 pt bleed; 36 pt where the slug is 36).
    /// </summary>
    private Spacing MarksMargin(Page page, Spacing bleed)
    {
        var preference = document.DocumentPreference;
        double Slug(string name) => Math.Max(0, Values.Number(preference?.Attribute(name)?.Value, 0));
        var (inside, outside) = (Slug("SlugInsideOrLeftOffset"), Slug("SlugRightOrOutsideOffset"));
        var slug = new Spacing(Slug("SlugTopOffset"), page.IsLeftPage ? inside : outside, Slug("SlugBottomOffset"), page.IsLeftPage ? outside : inside);
        var marks = options.MarkOffset + CropLength;
        double Side(double bleedSide, double slugSide) => Math.Max(Math.Max(marks, bleedSide + BleedMarkGap + BleedMarkLength), slugSide);
        return new Spacing(Side(bleed.Top, slug.Top), Side(bleed.Right, slug.Right), Side(bleed.Bottom, slug.Bottom), Side(bleed.Left, slug.Left));
    }

    /// <summary>
    /// Draws the printer's marks of <paramref name="page"/> around <paramref name="trim"/> and <paramref name="bleed"/>
    /// (PDF page space: y up), on a page <paramref name="width"/> by <paramref name="height"/>.
    /// </summary>
    private void DrawMarks(Page page, ContentBuilder content, Rect trim, Rect bleed, double width, double height)
    {
        var marks = options.PrinterMarks;
        var weight = Math.Max(0.01, options.MarkWeight);
        var halo = weight + 1;
        var offset = Math.Max(0, options.MarkOffset);
        content.Save();
        // Back to the page's default space (the content is drawn in IDML spread space).
        content.Transform(Invert(content.CurrentMatrix));

        void Lines(IEnumerable<(double X1, double Y1, double X2, double Y2)> lines)
        {
            foreach (var (x1, y1, x2, y2) in lines)
            {
                content.MoveTo(x1, y1).LineTo(x2, y2);
            }
            content.Stroke();
        }
        void Twice(Action draw)
        {
            content.StrokeColor(Registration(0)).LineWidth(halo);
            draw();
            content.StrokeColor(Registration(1)).LineWidth(weight);
            draw();
        }

        if (marks.HasFlag(PrinterMarks.Crop))
        {
            var (near, far) = (offset, offset + CropLength);
            Twice(() => Lines(CornerMarks(trim, near, far)));
        }
        if (marks.HasFlag(PrinterMarks.Bleed))
        {
            content.Save().Rectangle(0, 0, width, height).Clip();
            Twice(() => Lines(CornerMarks(bleed, BleedMarkGap, BleedMarkGap + BleedMarkLength)));
            content.Restore();
        }
        if (marks.HasFlag(PrinterMarks.Registration))
        {
            var distance = offset + TargetDistance;
            var centres = new[]
            {
                (trim.X + (trim.Width / 2), trim.Bottom + distance),
                (trim.X + (trim.Width / 2), trim.Y - distance),
                (trim.X - distance, trim.Y + (trim.Height / 2)),
                (trim.Right + distance, trim.Y + (trim.Height / 2)),
            };
            foreach (var (x, y) in centres)
            {
                DrawTarget(content, x, y, weight, halo);
            }
        }
        if (marks.HasFlag(PrinterMarks.ColorBars))
        {
            DrawColorBars(content, trim, offset);
        }
        if (marks.HasFlag(PrinterMarks.PageInformation))
        {
            DrawPageInformation(page, content, trim);
        }
        content.Restore();
    }

    /// <summary>
    /// The eight short lines on the extensions of <paramref name="box"/>'s edges, from <paramref name="near"/> to
    /// <paramref name="far"/> outside each corner.
    /// </summary>
    private static IEnumerable<(double, double, double, double)> CornerMarks(Rect box, double near, double far)
    {
        var (left, right, bottom, top) = (box.X, box.Right, box.Y, box.Bottom);
        yield return (left - near, top, left - far, top);
        yield return (right + near, top, right + far, top);
        yield return (left - near, bottom, left - far, bottom);
        yield return (right + near, bottom, right + far, bottom);
        yield return (left, top + near, left, top + far);
        yield return (left, bottom - near, left, bottom - far);
        yield return (right, top + near, right, top + far);
        yield return (right, bottom - near, right, bottom - far);
    }

    /// <summary>A registration target: circle, cross and a filled disc with a white cross, halo first.</summary>
    private static void DrawTarget(ContentBuilder content, double x, double y, double weight, double halo)
    {
        void Outline()
        {
            Circle(content, x, y, 5).Stroke();
            content.MoveTo(x - 6, y).LineTo(x + 6, y).Stroke();
            content.MoveTo(x, y + 6).LineTo(x, y - 6).Stroke();
        }
        content.StrokeColor(Registration(0)).LineWidth(halo);
        Outline();
        Circle(content, x, y, 3).Stroke();
        content.StrokeColor(Registration(1)).LineWidth(weight);
        Outline();
        content.FillColor(Registration(1));
        Circle(content, x, y, 3).Fill();
        content.StrokeColor(Registration(0));
        content.MoveTo(x - 3, y).LineTo(x + 3, y).Stroke();
        content.MoveTo(x, y + 3).LineTo(x, y - 3).Stroke();
    }

    /// <summary>A circle as four Bézier arcs (control points at 0.5523 of the radius, as InDesign's).</summary>
    private static ContentBuilder Circle(ContentBuilder content, double x, double y, double r)
    {
        var k = 0.5523 * r;
        return content.MoveTo(x + r, y)
            .CurveTo(x + r, y - k, x + k, y - r, x, y - r)
            .CurveTo(x - k, y - r, x - r, y - k, x - r, y)
            .CurveTo(x - r, y + k, x - k, y + r, x, y + r)
            .CurveTo(x + k, y + r, x + r, y + k, x + r, y)
            .ClosePath();
    }

    /// <summary>The colour bars: the Registration ramp from the left, the process colours ending at the right.</summary>
    private static void DrawColorBars(ContentBuilder content, Rect trim, double offset)
    {
        var bottom = trim.Bottom + offset + 0.5;
        content.StrokeColor(Registration(0.65)).LineWidth(1);
        void Square(double x, ResolvedColor color)
        {
            content.FillColor(color).Rectangle(x, bottom, BarSize, BarSize).Fill();
            content.Rectangle(x, bottom, BarSize, BarSize).Stroke();
        }
        for (var step = 0; step <= 10; step++)
        {
            Square(trim.X + offset + 0.5 + (step * BarSize), Registration((10 - step) / 10.0));
        }
        double[][] process =
        [
            [0, 0, 1, 0], [0, 1, 0, 0], [1, 0, 0, 0], [1, 1, 0, 0], [1, 0, 1, 0], [0, 1, 1, 0], [0, 0, 0, 1],
            [0, 0, 0.5, 0], [0, 0.5, 0, 0], [0.5, 0, 0, 0], [0, 0, 0, 0.5],
        ];
        var start = trim.Right - offset - 0.5 - (process.Length * BarSize);
        for (var i = 0; i < process.Length; i++)
        {
            Square(start + (i * BarSize), new ResolvedColor(ColorSpaceKind.Cmyk, process[i]));
        }
    }

    /// <summary>
    /// The page information line: file name and page name at the left, date and time at the right, 6 pt, each outlined
    /// in white (0.4 pt) under the Registration fill.
    /// </summary>
    private void DrawPageInformation(Page page, ContentBuilder content, Rect trim)
    {
        const double Size = 6;
        var face = fonts.SerifFallback();
        if (face.IsStandard)
        {
            warnings.Add($"Printer's marks: no embeddable serif font found for the page information; it uses the standard {face.DisplayName} (not embedded).");
        }
        var font = Pdf.Font(face);
        var name = options.DocumentPath is { Length: > 0 } path ? Path.GetFileName(path) : options.Title ?? "document";
        var now = DateTime.Now;
        var left = $"{name}   {page.Name}";
        var right = now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + "   " + now.ToString("H:mm:ss", CultureInfo.InvariantCulture);
        var baseline = trim.Y - 15;
        Line(left, trim.X + 10, alignRight: false);
        Line(right, trim.Right - 12, alignRight: true);

        void Line(string text, double x, bool alignRight)
        {
            var glyphs = new List<ushort>();
            var width = 0.0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (face.TryMap(rune.Value, out var glyph))
                {
                    font.Use(glyph, rune.ToString());
                    glyphs.Add(glyph);
                    width += face.Advance(glyph) * Size;
                }
            }
            if (alignRight)
            {
                x -= width;
            }
            var show = $"BT\n/{font.Name} {Number(Size)} Tf\n{{0}}1 0 0 1 {Number(x)} {Number(baseline)} Tm\n{font.Hex(glyphs)} Tj\nET";
            content.Save().StrokeColor(Registration(0)).LineWidth(0.4);
            content.Raw(string.Format(CultureInfo.InvariantCulture, show, "1 Tr\n"));
            content.Restore();
            content.FillColor(Registration(1));
            content.Raw(string.Format(CultureInfo.InvariantCulture, show, string.Empty));
        }
    }
}
