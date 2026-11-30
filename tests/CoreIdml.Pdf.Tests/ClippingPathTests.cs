using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Clipping paths of placed images (<c>ClippingPathSettings</c>). InDesign stores the path it computed in
/// <c>ClippingPathGeometry</c> and exports exactly that (05-image-clipping: every Detect Edges and Alpha Channel image,
/// the inverted one as the image's bounds plus the contours reversed, clipped nonzero); a Photoshop path is read from
/// the file when no path is stored (from memory: no sample has one).
/// </summary>
public sealed class ClippingPathTests
{
    // A 100 x 50 pt frame at (100, 100): at 72 dpi one pixel per point.
    private static readonly Rect FrameBounds = new(100, 100, 100, 50);

    private static byte[] Black(int width, int height, int channels = 3) => new byte[width * height * channels];

    private static string WritePng(string directory, string name = "black.png")
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, PngCodec.Encode(new RasterImage(100, 50, 3, Black(100, 50))));
        return path;
    }

    private static (IdmlDocument Document, GraphicFrame Frame) Placed(string path)
    {
        var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var frame = doc.Pages[0].AddImage(FrameBounds, path, ImageFit.Stretch);
        return (doc, frame);
    }

    /// <summary>Sets the image's clipping as InDesign writes it; <paramref name="stored"/> contours are fractions of the image's bounds.</summary>
    private static void Clip(GraphicFrame frame, string type, string pathName = "$ID/", bool invert = false, double inset = 0, params (double X, double Y)[][] stored)
    {
        var graphic = frame.Graphic!;
        var bounds = graphic.Element("Properties")!.Element("GraphicBounds")!;
        var (width, height) = (double.Parse(bounds.Attribute("Right")!.Value, CultureInfo.InvariantCulture), double.Parse(bounds.Attribute("Bottom")!.Value, CultureInfo.InvariantCulture));
        if (stored.Length > 0)
        {
            graphic.Element("Properties")!.AddFirst(new XElement("ClippingPathGeometry",
                stored.Select(contour => new XElement("GeometryPathType", new XAttribute("PathOpen", "false"),
                    new XElement("PathPointArray", contour.Select(point =>
                    {
                        var anchor = string.Create(CultureInfo.InvariantCulture, $"{point.X * width} {point.Y * height}");
                        return new XElement("PathPointType", new XAttribute("Anchor", anchor), new XAttribute("LeftDirection", anchor), new XAttribute("RightDirection", anchor));
                    }))))));
        }
        graphic.Add(new XElement("ClippingPathSettings",
            new XAttribute("ClippingType", type), new XAttribute("InvertPath", invert ? "true" : "false"),
            new XAttribute("IncludeInsideEdges", "false"), new XAttribute("RestrictToFrame", "false"),
            new XAttribute("UseHighResolutionImage", "true"), new XAttribute("Threshold", "25"), new XAttribute("Tolerance", "2"),
            new XAttribute("InsetFrame", inset.ToString(CultureInfo.InvariantCulture)), new XAttribute("AppliedPathName", pathName), new XAttribute("Index", "-1")));
    }

    /// <summary>Whether the page pixel at a fraction of the frame is dark (the black image shows there).</summary>
    private static bool Dark(RasterImage page, double fx, double fy)
    {
        var (x, y) = ((int)(FrameBounds.X + (fx * FrameBounds.Width)), (int)(FrameBounds.Y + (fy * FrameBounds.Height)));
        var i = ((y * page.Width) + x) * page.Channels;
        return page.Pixels[i] < 128 && page.Pixels[i + 1] < 128 && page.Pixels[i + 2] < 128;
    }

    private static (RasterImage Page, PdfExportResult Result) Render(IdmlDocument document)
    {
        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(document, stream, TestSupport.ExportOptions());
        return (Rasterizer.Render(stream.ToArray(), 0, 72), result);
    }

    [Fact]
    public void The_path_InDesign_stored_clips_the_image()
    {
        var directory = TestSupport.OutputDirectory(nameof(The_path_InDesign_stored_clips_the_image));
        var (doc, frame) = Placed(WritePng(directory));
        using var owned = doc;
        // The stored path wins over the pixels: the image is all black, so detect edges would keep all of it.
        Clip(frame, "DetectEdges", stored: [[(0.1, 0.1), (0.9, 0.1), (0.1, 0.9)]]);

        var (page, _) = Render(doc);

        Assert.True(Dark(page, 0.25, 0.25), "inside the stored triangle");
        Assert.False(Dark(page, 0.75, 0.75), "outside the triangle, inside the frame");
        Assert.False(Dark(page, 0.95, 0.05), "outside the triangle, inside the frame");
    }

    [Fact]
    public void An_inverted_path_is_stored_as_the_bounds_less_the_contour()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_inverted_path_is_stored_as_the_bounds_less_the_contour));
        var (doc, frame) = Placed(WritePng(directory));
        using var owned = doc;
        // As 05-image-clipping p2 stores Invert: the image's bounds clockwise, then the contour counter-clockwise.
        Clip(frame, "DetectEdges", invert: true, stored:
        [
            [(0, 0), (1, 0), (1, 1), (0, 1)],
            [(0.3, 0.3), (0.3, 0.7), (0.7, 0.7), (0.7, 0.3)],
        ]);

        var (page, _) = Render(doc);

        Assert.False(Dark(page, 0.5, 0.5), "the hole");
        Assert.True(Dark(page, 0.1, 0.1), "around the hole");
        Assert.True(Dark(page, 0.9, 0.85), "around the hole");
    }

    [Fact]
    public void No_clipping_type_draws_the_whole_frame()
    {
        var directory = TestSupport.OutputDirectory(nameof(No_clipping_type_draws_the_whole_frame));
        var (doc, frame) = Placed(WritePng(directory));
        using var owned = doc;
        Clip(frame, "None");

        var (page, _) = Render(doc);

        Assert.True(Dark(page, 0.05, 0.05));
        Assert.True(Dark(page, 0.95, 0.95));
    }

    // ---- Photoshop paths (from memory of the Photoshop File Formats specification) ---------------------------------

    /// <summary>A path resource (8BIM, id 2000+): closed sub-paths of corner knots given as (x, y) fractions.</summary>
    internal static byte[] PathResource(int id, string name, params (double X, double Y)[][] subpaths)
    {
        var data = new List<byte>();
        void Record(int selector, Action<List<byte>> body)
        {
            var record = new List<byte>();
            record.AddRange([(byte)(selector >> 8), (byte)selector]);
            body(record);
            while (record.Count < 26)
            {
                record.Add(0);
            }
            data.AddRange(record);
        }
        void Fixed(List<byte> output, double value)
        {
            var raw = (int)Math.Round(value * 16777216);
            output.AddRange([(byte)(raw >> 24), (byte)(raw >> 16), (byte)(raw >> 8), (byte)raw]);
        }
        Record(6, _ => { }); // path fill rule record
        foreach (var subpath in subpaths)
        {
            Record(0, record => record.AddRange([(byte)(subpath.Length >> 8), (byte)subpath.Length]));
            foreach (var (x, y) in subpath)
            {
                // Handle before, anchor, handle after: each vertical then horizontal (corner knots: all three equal).
                Record(2, record =>
                {
                    for (var i = 0; i < 3; i++)
                    {
                        Fixed(record, y);
                        Fixed(record, x);
                    }
                });
            }
        }
        return Block(id, name, [.. data]);
    }

    internal static byte[] Block(int id, string name, byte[] data)
    {
        var block = new List<byte>();
        block.AddRange("8BIM"u8.ToArray());
        block.AddRange([(byte)(id >> 8), (byte)id]);
        var nameBytes = Encoding.Latin1.GetBytes(name);
        block.Add((byte)nameBytes.Length);
        block.AddRange(nameBytes);
        if ((nameBytes.Length + 1) % 2 == 1)
        {
            block.Add(0);
        }
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)data.Length);
        block.AddRange(size);
        block.AddRange(data);
        if (data.Length % 2 == 1)
        {
            block.Add(0);
        }
        return [.. block];
    }

    private static byte[] ClippingPathName(string name) =>
        Block(2999, string.Empty, [(byte)name.Length, .. Encoding.Latin1.GetBytes(name), 0, 0, 0, 0]);

    // Two paths: "Left" (the left half, a hole cut in it) and "Right" (a triangle on the right).
    private static byte[] TwoPaths() =>
    [
        .. PathResource(2000, "Left", [(0.05, 0.1), (0.45, 0.1), (0.45, 0.9), (0.05, 0.9)], [(0.2, 0.4), (0.3, 0.4), (0.3, 0.6), (0.2, 0.6)]),
        .. PathResource(2001, "Right", [(0.55, 0.1), (0.95, 0.1), (0.95, 0.9)]),
        .. ClippingPathName("Right"),
    ];

    internal static byte[] PsdWith(byte[] resources) => new PsdBuilder(100, 50)
    {
        Merged = [new byte[5000], new byte[5000], new byte[5000]],
        ExtraResources = resources,
    }.Build();

    /// <summary>An 8-bit greyscale, uncompressed, one-strip TIFF (all black) with the Photoshop resources in tag 34377.</summary>
    internal static byte[] TiffWith(byte[] resources, int width = 100, int height = 50)
    {
        var output = new List<byte>();
        output.AddRange("II*\0"u8.ToArray());
        output.AddRange(BitConverter.GetBytes(8u));
        (int Tag, int Type, uint Count, uint Value)[] entries =
        [
            (256, 4, 1, (uint)width), (257, 4, 1, (uint)height), (258, 3, 1, 8), (259, 3, 1, 1), (262, 3, 1, 1),
            (273, 4, 1, 0), (277, 3, 1, 1), (278, 4, 1, (uint)height), (279, 4, 1, (uint)(width * height)), (34377, 7, (uint)resources.Length, 0),
        ];
        var directorySize = 2 + (entries.Length * 12) + 4;
        var stripAt = (uint)(8 + directorySize);
        var resourcesAt = stripAt + (uint)(width * height);
        output.AddRange(BitConverter.GetBytes((ushort)entries.Length));
        foreach (var (tag, type, count, value) in entries)
        {
            output.AddRange(BitConverter.GetBytes((ushort)tag));
            output.AddRange(BitConverter.GetBytes((ushort)type));
            output.AddRange(BitConverter.GetBytes(count));
            var v = tag switch { 273 => stripAt, 34377 => resourcesAt, _ => value };
            output.AddRange(type == 3 ? [.. BitConverter.GetBytes((ushort)v), 0, 0] : BitConverter.GetBytes(v));
        }
        output.AddRange(new byte[4]);
        output.AddRange(new byte[width * height]);
        output.AddRange(resources);
        return [.. output];
    }

    /// <summary>A black JPEG with the Photoshop resources in an APP13 segment after the SOI marker.</summary>
    internal static byte[] JpegWith(byte[] resources)
    {
        var jpeg = JpegEncoder.Encode(new RasterImage(100, 50, 3, Black(100, 50)), 90);
        byte[] payload = [.. "Photoshop 3.0\0"u8.ToArray(), .. resources];
        var length = payload.Length + 2;
        return [.. jpeg.AsSpan(0, 2), 0xFF, 0xED, (byte)(length >> 8), (byte)length, .. payload, .. jpeg.AsSpan(2)];
    }

    [Fact]
    public void Photoshop_paths_are_read_by_name_with_their_knots()
    {
        var paths = PhotoshopPaths.Read(PsdWith(TwoPaths()), out var clipping);

        Assert.Equal(["Left", "Right"], paths.Select(path => path.Name));
        Assert.Equal("Right", clipping);
        var left = paths[0];
        Assert.Equal(2, left.Subpaths.Count);
        Assert.True(left.Subpaths.All(subpath => subpath.Closed));
        var knot = left.Subpaths[0].Knots[1];
        Assert.Equal((0.45, 0.1), (Math.Round(knot.X, 6), Math.Round(knot.Y, 6)));
        Assert.Equal((knot.X, knot.Y), (knot.InX, knot.InY));
        Assert.Same(paths[1], PhotoshopPaths.Find(paths, "Right", -1));
        Assert.Same(paths[1], PhotoshopPaths.Find(paths, null, 1));
        Assert.Null(PhotoshopPaths.Find(paths, "Missing", 0));
    }

    [Theory]
    [InlineData("psd")]
    [InlineData("tif")]
    [InlineData("jpg")]
    public void A_photoshop_path_saved_in_the_file_clips_the_image(string format)
    {
        var directory = TestSupport.OutputDirectory(nameof(A_photoshop_path_saved_in_the_file_clips_the_image) + format);
        var resources = TwoPaths();
        var path = Path.Combine(directory, "product." + format);
        File.WriteAllBytes(path, format switch
        {
            "psd" => PsdWith(resources),
            "tif" => TiffWith(resources),
            _ => JpegWith(resources),
        });
        Assert.Equal(2, PhotoshopPaths.Read(File.ReadAllBytes(path), out _).Count);
        var (doc, frame) = Placed(path);
        using var owned = doc;
        Clip(frame, "PhotoshopPath", pathName: "Left");

        var (page, result) = Render(doc);

        Assert.Empty(result.MissingImages);
        Assert.True(Dark(page, 0.1, 0.2), "inside Left");
        Assert.True(Dark(page, 0.4, 0.8), "inside Left");
        Assert.False(Dark(page, 0.25, 0.5), "the hole in Left (even-odd)");
        Assert.False(Dark(page, 0.75, 0.5), "Right is not applied");
        Assert.False(Dark(page, 0.5, 0.5), "between the paths");
    }

    [Fact]
    public void A_missing_photoshop_path_leaves_the_frame_clip_with_a_warning()
    {
        var directory = TestSupport.OutputDirectory(nameof(A_missing_photoshop_path_leaves_the_frame_clip_with_a_warning));
        var path = Path.Combine(directory, "product.psd");
        File.WriteAllBytes(path, PsdWith(TwoPaths()));
        var (doc, frame) = Placed(path);
        using var owned = doc;
        Clip(frame, "PhotoshopPath", pathName: "Outline");

        var (page, result) = Render(doc);

        Assert.True(Dark(page, 0.5, 0.5));
        Assert.Contains("Placed image product.psd has no Photoshop path \"Outline\": it is clipped to its frame only.", result.Warnings);
    }

    [Fact]
    public void An_inverted_photoshop_path_with_an_inset_cuts_a_smaller_hole()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_inverted_photoshop_path_with_an_inset_cuts_a_smaller_hole));
        var path = Path.Combine(directory, "product.tif");
        File.WriteAllBytes(path, TiffWith(PathResource(2000, "Box", [(0.2, 0.2), (0.8, 0.2), (0.8, 0.8), (0.2, 0.8)])));
        var (doc, frame) = Placed(path);
        using var owned = doc;
        // The box spans 20..80 pt across and 10..40 pt down; inset 5 pt shrinks it to 25..75 and 15..35.
        Clip(frame, "PhotoshopPath", pathName: "Box", invert: true, inset: 5);

        var (page, _) = Render(doc);

        Assert.False(Dark(page, 0.5, 0.5), "the hole");
        Assert.True(Dark(page, 0.05, 0.5), "outside the box");
        Assert.True(Dark(page, 0.22, 0.5), "inside the box, within the inset");
        Assert.True(Dark(page, 0.5, 0.25), "inside the box, within the inset");
    }

    [Fact]
    public void Damaged_photoshop_resources_give_no_paths_and_no_exception()
    {
        var good = PsdWith(TwoPaths());
        // Truncated anywhere, and a path resource claiming more knots than it holds.
        for (var length = 0; length < good.Length; length += 7)
        {
            _ = PhotoshopPaths.Read(good.AsSpan(0, length), out _);
        }
        var resource = PathResource(2000, "Big", [(0.1, 0.1), (0.9, 0.1), (0.5, 0.9)]);
        // The length record follows the fill rule record: claim 65535 knots.
        var countAt = resource.Length - (4 * 26) + 2;
        resource[countAt] = 0xFF;
        resource[countAt + 1] = 0xFF;
        var paths = PhotoshopPaths.Read(TiffWith(resource), out _);
        Assert.Equal(3, Assert.Single(Assert.Single(paths).Subpaths).Knots.Count);
    }

    // ---- Detect Edges and Alpha Channel traced from the pixels (no stored path) ------------------------------------

    /// <summary>The share of the area two clipping paths cover that both cover (intersection over union), on a 0.25 pt grid.</summary>
    private static double Overlap(IReadOnlyList<PathContour> theirs, bool theirsEvenOdd, Rendering.IdmlRenderer.ImageClip? ours, Rect bounds)
    {
        var (columns, rows) = ((int)(bounds.Width * 4), (int)(bounds.Height * 4));
        var a = Rendering.IdmlRenderer.Rasterize(theirs, bounds, columns, rows, theirsEvenOdd);
        var b = ours is null ? new bool[a.Length] : Rendering.IdmlRenderer.Rasterize(ours.Contours, bounds, columns, rows, ours.EvenOdd);
        var (both, either) = (0, 0);
        for (var i = 0; i < a.Length; i++)
        {
            both += a[i] && b[i] ? 1 : 0;
            either += a[i] || b[i] ? 1 : 0;
        }
        return either == 0 ? 1 : (double)both / either;
    }

    private static XElement Settings(string type, double inset = 0, bool invert = false, bool insideEdges = false) =>
        new("ClippingPathSettings", new XAttribute("ClippingType", type), new XAttribute("InvertPath", invert ? "true" : "false"),
            new XAttribute("IncludeInsideEdges", insideEdges ? "true" : "false"), new XAttribute("Threshold", "25"),
            new XAttribute("Tolerance", "2"), new XAttribute("InsetFrame", inset.ToString(CultureInfo.InvariantCulture)));

    [Fact]
    public void Traced_paths_cover_the_area_of_the_paths_InDesign_stored()
    {
        // 05-image-clipping, when present: every Detect Edges and Alpha Channel image, traced as if no path were stored.
        if (VisualSample.Discover().FirstOrDefault(sample => sample.Name == "05-image-clipping") is not { Idml: { } idml })
        {
            return;
        }
        using var document = IdmlDocument.Open(idml);
        var graphics = document.AllPageItems.OfType<GraphicFrame>().Select(frame => frame.Graphic)
            .Where(graphic => graphic?.Element("ClippingPathSettings")?.Attribute("ClippingType")?.Value is "DetectEdges" or "AlphaChannel").ToList();
        Assert.Equal(9, graphics.Count);
        foreach (var graphic in graphics)
        {
            var settings = graphic!.Element("ClippingPathSettings")!;
            var graphicBounds = graphic.Element("Properties")!.Element("GraphicBounds")!;
            var bounds = Rect.FromEdges(0, 0, double.Parse(graphicBounds.Attribute("Right")!.Value, CultureInfo.InvariantCulture), double.Parse(graphicBounds.Attribute("Bottom")!.Value, CultureInfo.InvariantCulture));
            var file = Path.Combine(Path.GetDirectoryName(idml)!, "links", Path.GetFileName(graphic.Element("Link")!.Attribute("LinkResourceURI")!.Value));

            var ours = Rendering.IdmlRenderer.TraceClip(file, bounds, settings, alpha: settings.Attribute("ClippingType")!.Value == "AlphaChannel");

            // Measured: 0.89 (tolerance 8) to 0.93 for Detect Edges, 0.98 for the inverted one and for the alpha ring.
            var overlap = Overlap(Rendering.IdmlRenderer.StoredClippingPath(graphic), theirsEvenOdd: false, ours, bounds);
            Assert.True(overlap >= 0.88, $"{graphic.Attribute("Self")!.Value}: {overlap:F3}");
            if (settings.Attribute("Tolerance")!.Value == "8")
            {
                // InDesign keeps only the star at tolerance 8, not the caption.
                Assert.Single(ours!.Contours);
            }
        }
    }

    /// <summary>A white 100 x 50 image with a black disc (radius 20, centre 50, 25) and a white hole (radius 8) in it when asked; or the disc opaque on transparency.</summary>
    private static string WriteDisc(string directory, bool hole, bool asAlpha = false)
    {
        var channels = asAlpha ? 4 : 3;
        var pixels = new byte[100 * 50 * channels];
        for (var y = 0; y < 50; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                var r = Math.Sqrt(Math.Pow(x + 0.5 - 50, 2) + Math.Pow(y + 0.5 - 25, 2));
                var ink = r <= 20 && !(hole && r <= 8);
                var i = ((y * 100) + x) * channels;
                if (asAlpha)
                {
                    (pixels[i], pixels[i + 3]) = (200, (byte)(ink ? 255 : 0));
                }
                else
                {
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(ink ? 0 : 255);
                }
            }
        }
        var path = Path.Combine(directory, (hole ? "ring" : "disc") + (asAlpha ? "-alpha" : string.Empty) + ".png");
        File.WriteAllBytes(path, PngCodec.Encode(new RasterImage(100, 50, channels, pixels)));
        return path;
    }

    private static List<PathContour> Circle(double radius) =>
    [
        new PathContour(false, [.. Enumerable.Range(0, 72)
            .Select(i => new Point(50 + (radius * Math.Cos(i * Math.PI / 36)), 25 + (radius * Math.Sin(i * Math.PI / 36))))
            .Select(p => new PathPoint(p, p, p))]),
    ];

    private static readonly Rect ImageBounds = Rect.FromEdges(0, 0, 100, 50);

    [Fact]
    public void Detect_edges_without_a_stored_path_follows_the_dark_pixels()
    {
        var directory = TestSupport.OutputDirectory(nameof(Detect_edges_without_a_stored_path_follows_the_dark_pixels));
        var disc = WriteDisc(directory, hole: false);
        Point[] corners = [new(0, 0), new(100, 0), new(100, 50), new(0, 50)];
        List<PathContour> outside = [new(false, [.. corners.Select(p => new PathPoint(p, p, p))]), .. Circle(20)];

        var traced = Rendering.IdmlRenderer.TraceClip(disc, ImageBounds, Settings("DetectEdges"), alpha: false);
        var inset = Rendering.IdmlRenderer.TraceClip(disc, ImageBounds, Settings("DetectEdges", inset: 5), alpha: false);
        var inverted = Rendering.IdmlRenderer.TraceClip(disc, ImageBounds, Settings("DetectEdges", invert: true), alpha: false);

        Assert.True(Overlap(Circle(20), false, traced, ImageBounds) > 0.95);
        Assert.True(Overlap(Circle(15), false, inset, ImageBounds) > 0.93, "inset 5 pt");
        Assert.True(Overlap(outside, true, inverted, ImageBounds) > 0.95, "inverted: the bounds less the disc");
    }

    [Fact]
    public void Inside_edges_keep_the_holes_of_the_shape()
    {
        var directory = TestSupport.OutputDirectory(nameof(Inside_edges_keep_the_holes_of_the_shape));
        var ring = WriteDisc(directory, hole: true);
        var ringAlpha = WriteDisc(directory, hole: true, asAlpha: true);
        List<PathContour> withHole = [.. Circle(20), .. Circle(8)];

        Assert.True(Overlap(Circle(20), false, Rendering.IdmlRenderer.TraceClip(ring, ImageBounds, Settings("DetectEdges"), alpha: false), ImageBounds) is var o0 && o0 > 0.95, $"case 0: {o0:F3}");
        Assert.True(Overlap(withHole, true, Rendering.IdmlRenderer.TraceClip(ring, ImageBounds, Settings("DetectEdges", insideEdges: true), alpha: false), ImageBounds) is var o1 && o1 > 0.9, $"case 1: {o1:F3}");
        Assert.True(Overlap(Circle(20), false, Rendering.IdmlRenderer.TraceClip(ringAlpha, ImageBounds, Settings("AlphaChannel"), alpha: true), ImageBounds) is var o2 && o2 > 0.95, $"case 2: {o2:F3}");
        Assert.True(Overlap(withHole, true, Rendering.IdmlRenderer.TraceClip(ringAlpha, ImageBounds, Settings("AlphaChannel", insideEdges: true), alpha: true), ImageBounds) is var o3 && o3 > 0.9, $"case 3: {o3:F3}");
    }

    [Fact]
    public void Detect_edges_without_a_stored_path_clips_the_drawn_image()
    {
        var directory = TestSupport.OutputDirectory(nameof(Detect_edges_without_a_stored_path_clips_the_drawn_image));
        var (doc, frame) = Placed(WriteDisc(directory, hole: false));
        using var owned = doc;
        Clip(frame, "DetectEdges", invert: true);

        var (page, _) = Render(doc);

        // Inverted: the white surround is drawn, the black disc cut away.
        Assert.False(Dark(page, 0.5, 0.5), "the disc is clipped away");
        Assert.False(Dark(page, 0.5, 0.2), "the disc is clipped away");
    }
}
