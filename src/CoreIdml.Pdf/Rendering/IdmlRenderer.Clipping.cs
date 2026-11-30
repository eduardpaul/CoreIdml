using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Writing;

namespace CoreIdml.Pdf.Rendering;

/// <summary>
/// Clipping paths of placed images (<c>ClippingPathSettings</c>): Detect Edges, Alpha Channel, Photoshop Path and a
/// user-modified path. The image is drawn clipped to its frame and, inside that, to its clipping path.
/// </summary>
/// <remarks>
/// <para>
/// InDesign stores the path it computed in the image's <c>Properties/ClippingPathGeometry</c> (one
/// <c>GeometryPathType</c> per sub-path, in the image's inner coordinates, those of its <c>GraphicBounds</c>), with
/// Threshold, Tolerance, Inset Frame, Invert and Include Inside Edges already applied, and exports exactly that path:
/// 05-image-clipping writes it for every type it uses, and reference.pdf clips each image with the same points mapped
/// through the image's and its frame's transforms (<c>W n</c>, nonzero, after the frame's own clip; the inverted path
/// is stored as the image's bounds plus the contours reversed, which nonzero then cuts out). That stored path is
/// drawn as it is.
/// </para>
/// <para>
/// Without one (an IDML written by another tool, or an image relinked here), the path is computed from the file,
/// which only approximates InDesign (see <see cref="TracedClip"/>) and is drawn with the even-odd rule.
/// </para>
/// </remarks>
internal sealed partial class IdmlRenderer
{
    // The clipping path of each placed graphic (null: clipped to its frame only), by graphic element.
    private readonly Dictionary<XElement, ImageClip?> imageClips = new(ReferenceEqualityComparer.Instance);

    // The edges a Detect Edges text wrap follows, and the Photoshop path a wrap names, by graphic element.
    private readonly Dictionary<XElement, ImageClip?> wrapContours = new(ReferenceEqualityComparer.Instance);

    // The size of the cells Detect Edges and Alpha Channel trace, in the image's points: every anchor InDesign stores
    // for a detect-edges path in 05-image-clipping lies on this grid (the image is 216 by 144 pt, so 288 by 192 cells).
    private const double TraceCell = 0.75;

    // The most cells traced along a side (768 pt in 0.75 pt cells): a larger image is traced in larger cells, which
    // bounds the trace at a few megabytes whatever the bounds an IDML gives.
    private const int MaxTraceCells = 1024;

    /// <summary>A clipping path in the image's inner coordinates, and the rule that fills it.</summary>
    internal sealed record ImageClip(IReadOnlyList<PathContour> Contours, bool EvenOdd);

    /// <summary>Clips to the graphic's clipping path, if it has one; the content stream is in the graphic's inner coordinates.</summary>
    private void ClipToImagePath(XElement graphic, ContentBuilder content)
    {
        if (ImageClipOf(graphic) is not { Contours.Count: > 0 } clip)
        {
            return;
        }
        AppendContours(clip.Contours, content);
        content.Clip(clip.EvenOdd);
    }

    private static void AppendContours(IReadOnlyList<PathContour> contours, ContentBuilder content)
    {
        foreach (var contour in contours)
        {
            var points = contour.Points;
            content.MoveTo(points[0].Anchor.X, points[0].Anchor.Y);
            for (var i = 0; i < points.Count; i++)
            {
                var (from, to) = (points[i], points[(i + 1) % points.Count]);
                if (i == points.Count - 1 && contour.IsOpen)
                {
                    break;
                }
                if (from.RightDirection == from.Anchor && to.LeftDirection == to.Anchor)
                {
                    content.LineTo(to.Anchor.X, to.Anchor.Y);
                }
                else
                {
                    content.CurveTo(from.RightDirection.X, from.RightDirection.Y, to.LeftDirection.X, to.LeftDirection.Y, to.Anchor.X, to.Anchor.Y);
                }
            }
            content.ClosePath();
        }
    }

    /// <summary>
    /// The outline an object-shape text wrap of a placed image follows for <paramref name="type"/>, mapped into the
    /// wrapped frame by <paramref name="transform"/>, or null when there is none (from memory: no sample wraps such a
    /// contour, and InDesign does not store it). Same as Clipping follows the image's clipping path when it has one;
    /// Detect Edges traces the image with its clipping settings' Threshold and Tolerance (InDesign's defaults, 25 and
    /// 2, written on every image) and the wrap's own Include Inside Edges; Photoshop Path reads <c>ContourPathName</c>
    /// from the file. Alpha Channel is measured and handled by <see cref="AlphaShape"/>.
    /// </summary>
    private List<Outline>? WrapContour(XElement graphic, string type, XElement? option, CoreIdml.Matrix transform)
    {
        ImageClip? clip;
        if (type == "SameAsClipping")
        {
            clip = ImageClipOf(graphic);
        }
        else if (!wrapContours.TryGetValue(graphic, out clip))
        {
            var clipping = graphic.Element("ClippingPathSettings");
            var settings = new XElement("ClippingPathSettings",
                new XAttribute("Threshold", clipping?.Attribute("Threshold")?.Value ?? "25"),
                new XAttribute("Tolerance", clipping?.Attribute("Tolerance")?.Value ?? "2"),
                new XAttribute("IncludeInsideEdges", option?.Attribute("IncludeInsideEdges")?.Value ?? "false"));
            clip = type == "DetectEdges"
                ? TracedClip(graphic, settings, alpha: false)
                : PhotoshopClip(graphic, settings, option?.Attribute("ContourPathName")?.Value, wrap: true);
            wrapContours[graphic] = clip;
        }
        if (clip is not { Contours.Count: > 0 })
        {
            return null;
        }
        var outlines = TextArea.Flatten(clip.Contours, CoreIdml.Matrix.Parse(graphic.Attribute("ItemTransform")?.Value).Then(transform));
        return outlines.Count == 0 ? null : outlines;
    }

    /// <summary>The graphic's clipping path, or null when it has none (<c>ClippingType="None"</c>) or it cannot be made.</summary>
    private ImageClip? ImageClipOf(XElement graphic)
    {
        if (imageClips.TryGetValue(graphic, out var cached))
        {
            return cached;
        }
        var clip = ReadImageClip(graphic);
        imageClips[graphic] = clip;
        return clip;
    }

    private ImageClip? ReadImageClip(XElement graphic)
    {
        if (graphic.Element("ClippingPathSettings") is not { } settings
            || settings.Attribute("ClippingType")?.Value is not { Length: > 0 } type || type == "None")
        {
            return null;
        }
        var stored = StoredClippingPath(graphic);
        if (stored.Count > 0)
        {
            return new ImageClip(stored, EvenOdd: false);
        }
        return type switch
        {
            "PhotoshopPath" => PhotoshopClip(graphic, settings, settings.Attribute("AppliedPathName")?.Value),
            "DetectEdges" => TracedClip(graphic, settings, alpha: false),
            "AlphaChannel" => TracedClip(graphic, settings, alpha: true),
            // A user-modified path is only ever the stored one.
            _ => null,
        };
    }

    /// <summary>The clipping path InDesign stored for the graphic (<c>Properties/ClippingPathGeometry</c>), in its inner coordinates.</summary>
    internal static IReadOnlyList<PathContour> StoredClippingPath(XElement graphic) =>
        PathGeometry.ReadContours(graphic.Element("Properties")?.Element("ClippingPathGeometry"));

    /// <summary>The image's inner bounds (<c>GraphicBounds</c>), or null when it has none.</summary>
    private static Rect? GraphicBoundsOf(XElement graphic)
    {
        var bounds = graphic.Element("Properties")?.Element("GraphicBounds");
        var left = Values.Number(bounds?.Attribute("Left")?.Value, 0);
        var top = Values.Number(bounds?.Attribute("Top")?.Value, 0);
        var right = Values.Number(bounds?.Attribute("Right")?.Value, 0);
        var bottom = Values.Number(bounds?.Attribute("Bottom")?.Value, 0);
        return right > left && bottom > top ? Rect.FromEdges(left, top, right, bottom) : null;
    }

    private string? GraphicPath(XElement graphic) =>
        ResolveLink(graphic.Element("Link")?.Attribute("LinkResourceURI")?.Value) is { } path && File.Exists(path) ? path : null;

    private static bool Flag(XElement settings, string name) => settings.Attribute(name)?.Value == "true";

    /// <summary>
    /// A Photoshop path read from the image file (<see cref="PhotoshopPaths"/>) by its name (<c>AppliedPathName</c>,
    /// else by <c>Index</c> in the file), mapped onto the image's bounds. Invert adds the bounds around it, and Inset
    /// Frame traces the path's cells as Detect Edges does (from memory: no sample has a Photoshop path). Even-odd, as
    /// Photoshop combines sub-paths drawn to cut holes (from memory).
    /// </summary>
    private ImageClip? PhotoshopClip(XElement graphic, XElement settings, string? name, bool wrap = false)
    {
        if (GraphicPath(graphic) is not { } path || GraphicBoundsOf(graphic) is not { } bounds)
        {
            return null;
        }
        IReadOnlyList<PhotoshopPath> paths;
        try
        {
            paths = PhotoshopPaths.Read(File.ReadAllBytes(path), out _);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var index = (int)Values.Number(settings.Attribute("Index")?.Value, -1);
        if (PhotoshopPaths.Find(paths, name is "$ID/" ? null : name, index) is not { } found)
        {
            warnings.Add($"Placed image {Path.GetFileName(path)} has no Photoshop path \"{name}\": "
                + (wrap ? "its text wrap is ignored." : "it is clipped to its frame only."));
            return null;
        }
        var contours = PhotoshopContours(found, bounds);
        var inset = Values.Number(settings.Attribute("InsetFrame")?.Value, 0);
        if (inset != 0 && contours.Count > 0)
        {
            var (columns, rows) = TraceGrid(bounds);
            var mask = Rasterize(contours, bounds, columns, rows);
            contours = Traced(mask, columns, rows, bounds, insideEdges: true, inset, tolerance: 0.5);
        }
        return Finish(contours, bounds, Flag(settings, "InvertPath"));
    }

    internal static List<PathContour> PhotoshopContours(PhotoshopPath path, Rect bounds)
    {
        Point Map(double x, double y) => new(bounds.Left + (x * bounds.Width), bounds.Top + (y * bounds.Height));
        return path.Subpaths
            .Select(subpath => new PathContour(!subpath.Closed, subpath.Knots
                .Select(knot => new PathPoint(Map(knot.X, knot.Y), Map(knot.InX, knot.InY), Map(knot.OutX, knot.OutY)))
                .ToList()))
            .ToList();
    }

    /// <summary>
    /// A clipping path traced from the image's pixels, when the IDML does not hold InDesign's (an approximation: the
    /// exact algorithm is Adobe's, and it fits curves where this keeps the cells' corners). The image is read in cells
    /// of <see cref="TraceCell"/> pt, the grid of every anchor InDesign stores; a cell is inside when its mean darkness
    /// (255 less its luminance) is above <c>Threshold</c> for Detect Edges (Threshold counts from white: 10, 40 and
    /// 100 in 05-image-clipping p1 keep less and less of the caption's anti-aliased edges), or when its mean alpha
    /// reaches 255 less <c>Threshold</c> for Alpha Channel (02-item-text-wrap p8's alpha contour ends at 230 with
    /// Threshold 25; the ring of 05-image-clipping p3 is too sharp to tell). The outline of those cells, holes filled
    /// unless Include Inside Edges, shrunk by Inset Frame and simplified within <c>Tolerance</c>, is the path.
    /// Against the paths InDesign stored in 05-image-clipping, the traced ones cover the same area to 0.89 to 0.93
    /// (intersection over union) for Detect Edges and 0.98 for the alpha ring (ClippingPathTests).
    /// </summary>
    private ImageClip? TracedClip(XElement graphic, XElement settings, bool alpha) =>
        GraphicPath(graphic) is { } path && GraphicBoundsOf(graphic) is { } bounds ? TraceClip(path, bounds, settings, alpha) : null;

    /// <summary>The traced clipping path of the image file at <paramref name="path"/> placed with <paramref name="bounds"/> (see <see cref="TracedClip"/>).</summary>
    internal static ImageClip? TraceClip(string path, Rect bounds, XElement settings, bool alpha)
    {
        var (columns, rows) = TraceGrid(bounds);
        var cells = alpha ? CellAlpha(path, columns, rows) : CellDarkness(path, columns, rows);
        if (cells is null)
        {
            return null;
        }
        var threshold = Values.Number(settings.Attribute("Threshold")?.Value, 25);
        var mask = new bool[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            mask[i] = alpha ? cells[i] >= 255 - threshold : cells[i] > threshold;
        }
        var tolerance = Values.Number(settings.Attribute("Tolerance")?.Value, 2);
        var inset = Values.Number(settings.Attribute("InsetFrame")?.Value, 0);
        var contours = Traced(mask, columns, rows, bounds, Flag(settings, "IncludeInsideEdges"), inset, tolerance);
        return Finish(contours, bounds, Flag(settings, "InvertPath"));
    }

    private static ImageClip? Finish(List<PathContour> contours, Rect bounds, bool invert)
    {
        if (invert)
        {
            // Inverted: the image's bounds less the path (even-odd cuts the contours out whatever their direction).
            var corners = (Point[])[new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Top), new(bounds.Right, bounds.Bottom), new(bounds.Left, bounds.Bottom)];
            contours.Insert(0, new PathContour(false, [.. corners.Select(corner => new PathPoint(corner, corner, corner))]));
        }
        return contours.Count == 0 ? null : new ImageClip(contours, EvenOdd: true);
    }

    /// <summary>The cells an image of <paramref name="bounds"/> is traced in: <see cref="TraceCell"/> pt, at most <see cref="MaxTraceCells"/> a side.</summary>
    private static (int Columns, int Rows) TraceGrid(Rect bounds) =>
        (Math.Clamp((int)Math.Round(bounds.Width / TraceCell), 1, MaxTraceCells), Math.Clamp((int)Math.Round(bounds.Height / TraceCell), 1, MaxTraceCells));

    /// <summary>The outlines of the mask's inside cells as contours in the image's coordinates.</summary>
    private static List<PathContour> Traced(bool[] mask, int columns, int rows, Rect bounds, bool insideEdges, double inset, double tolerance)
    {
        var (cellWidth, cellHeight) = (bounds.Width / columns, bounds.Height / rows);
        var cellSize = (cellWidth + cellHeight) / 2;
        var loops = EdgeTracer.Trace(mask, columns, rows, insideEdges, inset / cellSize, TraceTolerance(tolerance), MinTraceArea(tolerance));
        return loops
            .Select(loop => new PathContour(false, [.. loop.Select(p => new Point(bounds.Left + (p.X * cellWidth), bounds.Top + (p.Y * cellHeight))).Select(point => new PathPoint(point, point, point))]))
            .ToList();
    }

    // How far (cells) the simplified outline may stray for a Tolerance: half a cell per unit gives about as many
    // points as InDesign stores in 05-image-clipping (tolerance 2: 200, 178, 192 points where it has 162, 200, 183;
    // tolerance 8: 10 where it has 11).
    private static double TraceTolerance(double tolerance) => Math.Max(0, tolerance) * 0.5;

    // The smallest region (cells) kept: a square two tolerances wide. 05-image-clipping p2's tolerance 8 keeps only
    // the star, as InDesign does; tolerance 2 keeps the caption's words.
    private static double MinTraceArea(double tolerance) => Math.Max(1, 4 * tolerance * tolerance);

    /// <summary>The cells inside <paramref name="contours"/> (even-odd or nonzero, sampled at each cell's centre).</summary>
    internal static bool[] Rasterize(IReadOnlyList<PathContour> contours, Rect bounds, int columns, int rows, bool evenOdd = true)
    {
        var mask = new bool[columns * rows];
        var edges = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var outline in TextArea.Flatten(contours, CoreIdml.Matrix.Identity))
        {
            var points = outline.Points;
            for (var i = 0; i < points.Length; i++)
            {
                var (a, b) = (points[i], points[(i + 1) % points.Length]);
                // In cell units.
                edges.Add(((a.X - bounds.Left) * columns / bounds.Width, (a.Y - bounds.Top) * rows / bounds.Height,
                    (b.X - bounds.Left) * columns / bounds.Width, (b.Y - bounds.Top) * rows / bounds.Height));
            }
        }
        var crossings = new List<(double X, int Winding)>();
        for (var row = 0; row < rows; row++)
        {
            var y = row + 0.5;
            crossings.Clear();
            foreach (var (x1, y1, x2, y2) in edges)
            {
                if ((y1 <= y) != (y2 <= y))
                {
                    crossings.Add((x1 + ((y - y1) * (x2 - x1) / (y2 - y1)), y2 > y1 ? 1 : -1));
                }
            }
            crossings.Sort((a, b) => a.X.CompareTo(b.X));
            var winding = 0;
            for (var i = 0; i + 1 < crossings.Count; i++)
            {
                winding += crossings[i].Winding;
                if (evenOdd ? (i % 2) == 1 : winding == 0)
                {
                    continue;
                }
                var from = Math.Max(0, (int)Math.Ceiling(crossings[i].X - 0.5));
                var to = Math.Min(columns - 1, (int)Math.Floor(crossings[i + 1].X - 0.5));
                for (var column = from; column <= to; column++)
                {
                    mask[(row * columns) + column] = true;
                }
            }
        }
        return mask;
    }

    /// <summary>The mean darkness (0 white to 255 black) of the image's pixels in each cell, or null when it cannot be read.</summary>
    private static byte[]? CellDarkness(string path, int columns, int rows) =>
        CellMeans(path, columns, rows, alpha: false);

    /// <summary>The mean alpha (0 transparent to 255 opaque) of the image's pixels in each cell, or null without an alpha channel.</summary>
    private static byte[]? CellAlpha(string path, int columns, int rows) =>
        CellMeans(path, columns, rows, alpha: true);

    private static byte[]? CellMeans(string path, int columns, int rows, bool alpha)
    {
        if (ReadPlane(path, alpha, columns, rows) is not { } plane)
        {
            return null;
        }
        var (width, height, values) = plane;
        var sums = new long[columns * rows];
        var counts = new int[columns * rows];
        for (var y = 0; y < height; y++)
        {
            var row = (int)((long)y * rows / height);
            for (var x = 0; x < width; x++)
            {
                var cell = (row * columns) + (int)((long)x * columns / width);
                sums[cell] += values[(y * width) + x];
                counts[cell]++;
            }
        }
        var means = new byte[columns * rows];
        for (var i = 0; i < means.Length; i++)
        {
            if (counts[i] == 0)
            {
                // A cell between pixels (the image has fewer pixels than cells): the pixel under its centre.
                var (x, y) = ((int)(((i % columns) + 0.5) * width / columns), (int)(((i / columns) + 0.5) * height / rows));
                means[i] = values[(Math.Min(y, height - 1) * width) + Math.Min(x, width - 1)];
            }
            else
            {
                means[i] = (byte)(sums[i] / counts[i]);
            }
        }
        return means;
    }

    /// <summary>
    /// One byte per pixel of the image: its darkness (255 less the luminance; ink for CMYK) or its alpha. A JPEG is
    /// decoded at the smallest DCT scale that still has a pixel per cell. Null when the file cannot be decoded, or has
    /// no alpha when that is asked for.
    /// </summary>
    private static (int Width, int Height, byte[] Values)? ReadPlane(string path, bool alpha, int columns, int rows)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            if (PngCodec.IsPng(data))
            {
                return FromRaster(PngCodec.Decode(data), alpha, cmyk: false);
            }
            if (TiffDecoder.IsTiff(data))
            {
                return FromDecoded(TiffDecoder.Decode(data), alpha);
            }
            if (PsdDecoder.IsPsd(data))
            {
                return FromDecoded(PsdDecoder.Decode(data), alpha);
            }
            if (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && !alpha && Writing.JpegInfo.Read(data) is { } info)
            {
                var raster = JpegDecoder.Decode(data, data.Length, JpegDecoder.ScaleFor(info.Width, info.Height, columns, rows));
                // Adobe CMYK JPEGs decode inverted, as stored (255 is no ink).
                return FromRaster(raster, alpha: false, cmyk: raster.Channels == 4, invertedCmyk: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
        }
        return null;
    }

    private static (int, int, byte[])? FromDecoded(DecodedImage image, bool alpha)
    {
        if (alpha)
        {
            return image.Alpha is { } plane ? (image.Width, image.Height, plane) : null;
        }
        if (image.Color == ImageColor.Bitmap)
        {
            var values = new byte[image.Width * image.Height];
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    // 0 is black, the ink.
                    var bit = (image.Pixels[(y * image.RowBytes) + (x >> 3)] >> (7 - (x & 7))) & 1;
                    values[(y * image.Width) + x] = (byte)(bit == 0 ? 255 : 0);
                }
            }
            return (image.Width, image.Height, values);
        }
        return FromRaster(new RasterImage(image.Width, image.Height, image.Channels, image.Pixels), alpha: false, cmyk: image.Color == ImageColor.Cmyk);
    }

    private static (int, int, byte[])? FromRaster(RasterImage raster, bool alpha, bool cmyk, bool invertedCmyk = false)
    {
        var (width, height, channels, pixels) = (raster.Width, raster.Height, raster.Channels, raster.Pixels);
        var values = new byte[width * height];
        if (alpha)
        {
            if (channels is not (2 or 4) || cmyk)
            {
                return null;
            }
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = pixels[(i * channels) + channels - 1];
            }
            return (width, height, values);
        }
        for (var i = 0; i < values.Length; i++)
        {
            var p = i * channels;
            double luminance;
            if (cmyk)
            {
                int Ink(int k) => invertedCmyk ? 255 - pixels[p + k] : pixels[p + k];
                var black = Ink(3);
                double Channel(int k) => (255 - Ink(k)) * (255 - black) / 255.0;
                luminance = (0.299 * Channel(0)) + (0.587 * Channel(1)) + (0.114 * Channel(2));
            }
            else if (channels >= 3)
            {
                luminance = (0.299 * pixels[p]) + (0.587 * pixels[p + 1]) + (0.114 * pixels[p + 2]);
                if (channels == 4)
                {
                    // Transparent pixels are paper: composited on white.
                    var a = pixels[p + 3] / 255.0;
                    luminance = (luminance * a) + (255 * (1 - a));
                }
            }
            else
            {
                luminance = pixels[p];
                if (channels == 2)
                {
                    var a = pixels[p + 1] / 255.0;
                    luminance = (luminance * a) + (255 * (1 - a));
                }
            }
            values[i] = (byte)Math.Clamp(255 - (int)Math.Round(luminance), 0, 255);
        }
        return (width, height, values);
    }
}
