using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;
using UglyToad.PdfPig;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Placed Photoshop files: the composite image, transparency and the layer visibility InDesign can override, as
/// InDesign draws them (measured in 05-image-formats p4, a local copy of the sample that is not in the package). No
/// PSD encoder is at hand, so the files are built here (<see cref="PsdBuilder"/>), from the format's specification.
/// </summary>
public sealed class PsdTests
{
    private static RasterImage Pattern() => PngCodec.Decode(File.ReadAllBytes(TestSupport.TestData(Path.Combine("images", "pattern-rgb.png"))));

    private static byte[][] Planes(byte[] interleaved, int channels, int count) =>
        [.. Enumerable.Range(0, channels).Select(c => Enumerable.Range(0, count).Select(i => interleaved[(i * channels) + c]).ToArray())];

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    [InlineData(false, 16)]
    [InlineData(true, 16)]
    public void The_composite_decodes_raw_and_rle_8_and_16_bit(bool rle, int depth)
    {
        var pattern = Pattern();
        var psd = new PsdBuilder(37, 23) { Rle = rle, Depth = depth, Merged = Planes(pattern.Pixels, 3, 37 * 23) }.Build();

        var image = PsdDecoder.Decode(psd);

        Assert.Equal((ImageColor.Rgb, 37, 23), (image.Color, image.Width, image.Height));
        Assert.Null(image.Alpha);
        Assert.Equal(pattern.Pixels, image.Pixels);
    }

    [Fact]
    public void Cmyk_greyscale_bitmap_and_indexed_composites()
    {
        // CMYK: Photoshop stores 255 for no ink (the format's specification); PDF's DeviceCMYK 0.
        var stored = new byte[] { 255, 0, 128, 255 };
        var cmyk = PsdDecoder.Decode(new PsdBuilder(1, 1) { Mode = 4, Merged = [[stored[0]], [stored[1]], [stored[2]], [stored[3]]] }.Build());
        Assert.Equal(ImageColor.Cmyk, cmyk.Color);
        Assert.Equal(new byte[] { 0, 255, 127, 0 }, cmyk.Pixels);

        var gray = PsdDecoder.Decode(new PsdBuilder(3, 1) { Mode = 1, Merged = [[0, 128, 255]] }.Build());
        Assert.Equal(ImageColor.Gray, gray.Color);
        Assert.Equal(new byte[] { 0, 128, 255 }, gray.Pixels);

        // Bitmap: 1 is black in Photoshop; the stencil paints 0, and the row's padding is unpainted.
        var bitmap = PsdDecoder.Decode(new PsdBuilder(10, 1) { Mode = 0, Depth = 1, Merged = [[0b1100_0000, 0b0100_0000]] }.Build());
        Assert.Equal(ImageColor.Bitmap, bitmap.Color);
        Assert.Equal(new byte[] { 0b0011_1111, 0b1011_1111 }, bitmap.Pixels);

        // Indexed: 256 reds, greens, blues; resource 0x0417 names the transparent index.
        var palette = new byte[768];
        (palette[1], palette[256 + 1], palette[512 + 1]) = (10, 20, 30);
        var indexed = PsdDecoder.Decode(new PsdBuilder(2, 1) { Mode = 2, Palette = palette, TransparentIndex = 0, Merged = [[1, 0]] }.Build());
        Assert.Equal(new byte[] { 10, 20, 30, 0, 0, 0 }, indexed.Pixels);
        Assert.Equal(new byte[] { 255, 0 }, indexed.Alpha);
    }

    /// <summary>
    /// Three full-canvas layers on a transparent background, as 05-image-formats' layered PSDs: "Panel" (left half
    /// red), "Ring" (middle column green) and "Stripe" (bottom row blue), each opaque where it paints.
    /// </summary>
    private static PsdBuilder Layered(Action<List<PsdBuilder.Layer>>? change = null)
    {
        const int w = 8, h = 4;
        PsdBuilder.Layer Layer(string name, Func<int, int, bool> paints, byte r, byte g, byte b)
        {
            var planes = new byte[4][];
            for (var c = 0; c < 4; c++)
            {
                planes[c] = new byte[w * h];
            }
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = (y * w) + x;
                    (planes[0][i], planes[1][i], planes[2][i], planes[3][i]) = paints(x, y) ? ((byte)255, r, g, b) : ((byte)0, (byte)0, (byte)0, (byte)0);
                }
            }
            return new PsdBuilder.Layer(name, 0, 0, h, w, [planes[1], planes[2], planes[3]], planes[0]);
        }
        var layers = new List<PsdBuilder.Layer>
        {
            Layer("Panel", (x, _) => x < 4, 200, 0, 0),
            Layer("Ring", (x, _) => x is 3 or 4, 0, 200, 0),
            Layer("Stripe", (_, y) => y == 3, 0, 0, 200),
        };
        change?.Invoke(layers);
        // The merged image Photoshop saves (all visible), matted with white where transparent.
        var merged = new byte[4][];
        for (var c = 0; c < 4; c++)
        {
            merged[c] = new byte[w * h];
        }
        for (var i = 0; i < w * h; i++)
        {
            (merged[0][i], merged[1][i], merged[2][i], merged[3][i]) = (255, 255, 255, 0);
            foreach (var layer in layers.Where(layer => !layer.Hidden && layer.Alpha is { } alpha && alpha[i] == 255))
            {
                (merged[0][i], merged[1][i], merged[2][i], merged[3][i]) = (layer.Color[0][i], layer.Color[1][i], layer.Color[2][i], 255);
            }
        }
        return new PsdBuilder(w, h) { Merged = merged, MergedTransparency = true, Layers = layers };
    }

    private static (int R, int G, int B, int A) Pixel(DecodedImage image, int x, int y)
    {
        var i = (y * image.Width) + x;
        return (image.Pixels[i * 3], image.Pixels[(i * 3) + 1], image.Pixels[(i * 3) + 2], image.Alpha?[i] ?? 255);
    }

    [Fact]
    public void The_merged_transparency_is_the_alpha_and_transparent_pixels_are_white()
    {
        var image = PsdDecoder.Decode(Layered().Build());

        Assert.Equal((200, 0, 0, 255), Pixel(image, 0, 0));
        Assert.Equal((0, 200, 0, 255), Pixel(image, 4, 0));
        // 05-image-formats p4: InDesign writes white under the transparent background.
        Assert.Equal((255, 255, 255, 0), Pixel(image, 6, 0));
    }

    [Fact]
    public void A_hidden_layer_is_left_out_of_the_composite()
    {
        var psd = Layered().Build();
        var hideRing = new PsdLayerOverride([("Ring", 0)], Visible: false);

        var image = PsdDecoder.Decode(psd, psd.Length, [hideRing], out var unsupported);

        Assert.Null(unsupported);
        Assert.Equal((200, 0, 0, 255), Pixel(image, 3, 0)); // Panel shows where Ring was over it
        Assert.Equal((255, 255, 255, 0), Pixel(image, 4, 0)); // nothing under Ring there
        Assert.Equal((0, 0, 200, 255), Pixel(image, 4, 3)); // Stripe stays

        // The same composite, every layer shown, is the merged image Photoshop saved.
        var all = PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Ring", 0)], Visible: true)], out _);
        Assert.Equal(PsdDecoder.Decode(psd).Pixels, all.Pixels);
    }

    [Fact]
    public void A_layer_hidden_in_the_file_can_be_shown_and_opacity_is_honoured()
    {
        var psd = Layered(layers =>
        {
            layers[1] = layers[1] with { Hidden = true };
            layers[2] = layers[2] with { Opacity = 128 };
        }).Build();

        var image = PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Ring", 0)], Visible: true)], out var unsupported);

        Assert.Null(unsupported);
        Assert.Equal((0, 200, 0, 255), Pixel(image, 4, 0));
        // Stripe at 50% over Panel's red: half and half; over nothing: blue at half coverage.
        var (r, g, b, a) = Pixel(image, 0, 3);
        Assert.Equal(255, a);
        Assert.InRange(r, 98, 102);
        Assert.InRange(b, 98, 102);
        Assert.InRange(Pixel(image, 7, 3).A, 127, 129);
        Assert.Equal((0, 0, 200), (Pixel(image, 7, 3).R, Pixel(image, 7, 3).G, Pixel(image, 7, 3).B));
    }

    [Fact]
    public void Hiding_a_group_hides_its_layers()
    {
        // Ring and Stripe in a group "Top": the divider below them, the folder record above.
        var psd = Layered(layers =>
        {
            layers.Insert(1, new PsdBuilder.Layer("</Layer group>", 0, 0, 0, 0, [], null) { Section = 3 });
            layers.Add(new PsdBuilder.Layer("Top", 0, 0, 0, 0, [], null) { Section = 1 });
        }).Build();

        var image = PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Top", 0)], Visible: false)], out var unsupported);

        Assert.Null(unsupported);
        Assert.Equal((200, 0, 0, 255), Pixel(image, 3, 3));
        Assert.Equal(0, Pixel(image, 6, 3).A);

        var ring = PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Top", 0), ("Ring", 0)], Visible: false)], out unsupported);
        Assert.Null(unsupported);
        Assert.Equal((0, 0, 200, 255), Pixel(ring, 4, 3));
        Assert.Equal(0, Pixel(ring, 4, 0).A);
    }

    [Fact]
    public void Without_a_real_composite_the_layers_are_drawn()
    {
        // Saved without Maximize Compatibility: the composite in the file is blank.
        var blank = Layered() with { NoRealMergedData = true };
        var white = Enumerable.Repeat((byte)255, 32).ToArray();
        var psd = (blank with { Merged = [white, white, white, new byte[32]] }).Build();

        var image = PsdDecoder.Decode(psd);

        Assert.Null(image.Warning);
        Assert.Equal((0, 200, 0, 255), Pixel(image, 4, 0));
        Assert.Equal((0, 0, 200, 255), Pixel(image, 6, 3));
    }

    [Fact]
    public void Layers_it_cannot_draw_exactly_leave_the_composite_with_a_reason()
    {
        var psd = Layered(layers => layers[2] = layers[2] with { Blend = "mul " }).Build();

        var image = PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Ring", 0)], Visible: false)], out var unsupported);

        Assert.Equal("layer 'Stripe' uses blend mode 'mul'", unsupported);
        Assert.Equal((0, 200, 0, 255), Pixel(image, 4, 0)); // the merged image, Ring included

        PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Nope", 0)], Visible: false)], out unsupported);
        Assert.Equal("layer 'Nope' is not in the file", unsupported);
    }

    [Fact]
    public void A_small_file_claiming_a_huge_canvas_is_refused_before_allocating_it()
    {
        // Found by fuzzing: 300 bytes declaring 16000 x 16000 CMYK allocated 2.4 GB before failing on the missing data.
        var psd = new PsdBuilder(9, 7) { Mode = 4, Merged = [new byte[63], new byte[63], new byte[63], new byte[63]] }.Build();
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(14), 16000);
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(18), 16000);

        Assert.InRange(TiffTests.AllocatedRefusing(() => PsdDecoder.Decode(psd)), 0, 16 << 20);
    }

    [Fact]
    public void Layers_of_a_huge_canvas_are_not_composited()
    {
        // Found by fuzzing: a 1 KB layered file enlarged to 16000 x 16000 composited 256M pixels in floats (over 2 s,
        // 4 GB). Compositing stops at 64M pixels; the composite is used, and here it is missing, so the file is refused.
        var psd = Layered().Build();
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(14), 16000);
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(18), 16000);

        Assert.InRange(TiffTests.AllocatedRefusing(() => PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Ring", 0)], Visible: false)], out _)), 0, 16 << 20);
    }

    [Fact]
    public void A_file_without_room_for_its_composite_is_refused_before_its_layers_are_composited()
    {
        // Found by fuzzing: a 1 KB file saved "without Maximize Compatibility", enlarged to 4000 x 4000, composited
        // its tiny layers onto a 16M-pixel canvas (over 100 MB). Its composite, blank or not, cannot be in 1 KB.
        var psd = (Layered() with { NoRealMergedData = true }).Build();
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(14), 4000);
        BinaryPrimitives.WriteUInt32BigEndian(psd.AsSpan(18), 4000);

        Assert.InRange(TiffTests.AllocatedRefusing(() => PsdDecoder.Decode(psd)), 0, 16 << 20);
    }

    [Fact]
    public void A_layer_whose_channel_cannot_fill_its_rectangle_is_refused()
    {
        // A layer record may claim a rectangle of up to 2^28 pixels over a few bytes of channel data.
        var psd = Layered(layers => layers[1] = layers[1] with { Bottom = 16000, Right = 16000 }).Build();

        Assert.InRange(TiffTests.AllocatedRefusing(() => PsdDecoder.Decode(psd, psd.Length, [new PsdLayerOverride([("Panel", 0)], Visible: false)], out _)), 0, 16 << 20);
    }

    [Fact]
    public void Damaged_and_hostile_files_fail_cleanly()
    {
        var good = Layered().Build();
        Assert.Throws<InvalidDataException>(() => PsdDecoder.Decode(good.AsSpan(0, 40)));
        Assert.Throws<InvalidDataException>(() => PsdDecoder.Decode(good.AsSpan(0, good.Length - 10)));
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(14), 100_000);
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(18), 100_000);
        Assert.Throws<InvalidDataException>(() => PsdDecoder.Decode(huge));
        var random = new Random(5);
        for (var round = 0; round < 300; round++)
        {
            var damaged = (byte[])good.Clone();
            for (var k = 0; k < 6; k++)
            {
                damaged[random.Next(26, damaged.Length)] = (byte)random.Next(256);
            }
            try
            {
                PsdDecoder.Decode(damaged, damaged.Length, [new PsdLayerOverride([("Ring", 0)], Visible: false)], out _);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    // ---- through the document ------------------------------------------------------------------------------------

    private static (IdmlDocument Document, GraphicFrame Frame) Placed(string path)
    {
        var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        // 8 x 4 pixels at 72 ppi in an 80 x 40 frame: 10 points per pixel.
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 80, 40), path, ImageFit.Stretch);
        return (doc, frame);
    }

    private static void HideInIndesign(GraphicFrame frame, string layer) =>
        frame.Graphic!.Add(new XElement("GraphicLayerOption", new XAttribute("UpdateLinkOption", "KeepOverrides"),
            new XElement("GraphicLayer", new XAttribute("Name", "Stripe"), new XAttribute("OriginalVisibility", "true"), new XAttribute("CurrentVisibility", "true"), new XAttribute("Id", "2")),
            new XElement("GraphicLayer", new XAttribute("Name", layer), new XAttribute("OriginalVisibility", "true"), new XAttribute("CurrentVisibility", "false"), new XAttribute("Id", "1")),
            new XElement("GraphicLayer", new XAttribute("Name", "Panel"), new XAttribute("OriginalVisibility", "true"), new XAttribute("CurrentVisibility", "true"), new XAttribute("Id", "0"))));

    [Fact]
    public void Object_layer_options_hide_a_layer_in_the_pdf()
    {
        var directory = TestSupport.OutputDirectory(nameof(Object_layer_options_hide_a_layer_in_the_pdf));
        var path = Path.Combine(directory, "layered.psd");
        File.WriteAllBytes(path, Layered().Build());
        var (doc, frame) = Placed(path);
        using var _ = doc;
        HideInIndesign(frame, "Ring");

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());
        var page = Rasterizer.Render(stream.ToArray(), 0, 72);

        Assert.Empty(result.MissingImages);
        Assert.Empty(result.Warnings);
        // The page is a transparency group in DeviceCMYK (as InDesign's are), so colours shift a little in the rasterizer.
        Assert.Equal((200, 0, 0), Rgb(page, 135, 105), Close); // pixel (3, 0): Panel, Ring hidden
        Assert.Equal((255, 255, 255), Rgb(page, 145, 105), Close); // pixel (4, 0): transparent, the white page shows
        using var reader = PdfDocument.Open(stream.ToArray());
        var image = Assert.Single(reader.GetPage(1).GetImages());
        Assert.True(image.ImageDictionary.ContainsKey(UglyToad.PdfPig.Tokens.NameToken.Create("SMask")));
    }

    [Fact]
    public void An_override_it_cannot_apply_is_reported_and_the_composite_drawn()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_override_it_cannot_apply_is_reported_and_the_composite_drawn));
        var path = Path.Combine(directory, "multiply.psd");
        File.WriteAllBytes(path, Layered(layers => layers[2] = layers[2] with { Blend = "mul " }).Build());
        var (doc, frame) = Placed(path);
        using var _ = doc;
        HideInIndesign(frame, "Ring");

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());

        Assert.Contains("Placed image multiply.psd: the layer visibility set in InDesign is not applied (layer 'Stripe' uses blend mode 'mul'); the file's composite image is drawn.", result.Warnings);
        Assert.Equal((0, 200, 0), Rgb(Rasterizer.Render(stream.ToArray(), 0, 72), 145, 105), Close); // Ring, from the composite
    }

    // ---- against InDesign's own PDF (a local copy of 05-image-formats) ------------------------------------------------

    /// <summary>
    /// With <c>COREIDML_IMAGE_FORMATS_SAMPLE</c> set (see <see cref="TiffTests"/>): p4's three PSDs have InDesign's
    /// colours pixel for pixel (it writes the layered ones through an /Indexed space) and the same soft masks, and the
    /// one with "Ring" hidden is drawn without it.
    /// </summary>
    [Fact]
    public void Page_4_images_match_the_reference_pixel_for_pixel()
    {
        if (Environment.GetEnvironmentVariable("COREIDML_IMAGE_FORMATS_SAMPLE") is not { Length: > 0 } folder || !File.Exists(Path.Combine(folder, "reference.pdf")))
        {
            return;
        }
        var options = TestSupport.ExportOptions();
        options.LinkDirectories.Add(Path.Combine(folder, "links"));
        using var document = IdmlDocument.Open(Path.Combine(folder, "source.idml"));
        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(document, stream, options);
        using var ours = PdfDocument.Open(stream.ToArray());
        using var theirs = PdfDocument.Open(File.ReadAllBytes(Path.Combine(folder, "reference.pdf")));

        Assert.DoesNotContain(result.MissingImages, link => link.EndsWith(".psd", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains(".psd", StringComparison.Ordinal));
        var expected = theirs.GetPage(4).GetImages().ToList();
        var actual = ours.GetPage(4).GetImages().ToList();
        Assert.Equal(3, actual.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(expected[i].TryGetPng(out var want) & actual[i].TryGetPng(out var got));
            var (a, b) = (PngCodec.Decode(want), PngCodec.Decode(got));
            Assert.Equal(a.Pixels, b.Pixels);
            Assert.Equal(expected[i].BoundingBox.Left, actual[i].BoundingBox.Left, 0.01);
            Assert.Equal(expected[i].BoundingBox.Top, actual[i].BoundingBox.Top, 0.01);
        }
    }

    private static bool Close((int R, int G, int B) a, (int R, int G, int B) b) =>
        Math.Abs(a.R - b.R) <= 25 && Math.Abs(a.G - b.G) <= 25 && Math.Abs(a.B - b.B) <= 25;

    private static (int R, int G, int B) Rgb(RasterImage page, int x, int y)
    {
        var i = ((y * page.Width) + x) * page.Channels;
        return (page.Pixels[i], page.Pixels[i + 1], page.Pixels[i + 2]);
    }
}

/// <summary>Writes a Photoshop file from its specification: header, colour data, resources, layers, composite.</summary>
internal sealed record PsdBuilder(int Width, int Height)
{
    /// <summary>A layer record: rectangle, colour planes, transparency (channel -1), blend key, opacity, visibility, section (lsct).</summary>
    public sealed record Layer(string Name, int Top, int Left, int Bottom, int Right, byte[][] Color, byte[]? Alpha)
    {
        public string Blend { get; init; } = "norm";

        public int Opacity { get; init; } = 255;

        public bool Hidden { get; init; }

        public int Section { get; init; }
    }

    public int Depth { get; init; } = 8;

    /// <summary>0 bitmap, 1 grey, 2 indexed, 3 RGB, 4 CMYK.</summary>
    public int Mode { get; init; } = 3;

    public bool Rle { get; init; }

    /// <summary>The composite's planes (8-bit samples; 16-bit files store v * 257; packed rows for a bitmap).</summary>
    public byte[][] Merged { get; init; } = [];

    public bool MergedTransparency { get; init; }

    public byte[]? Palette { get; init; }

    public int TransparentIndex { get; init; } = -1;

    /// <summary>Writes VersionInfo (0x0421) saying the composite is not real (saved without Maximize Compatibility).</summary>
    public bool NoRealMergedData { get; init; }

    public List<Layer> Layers { get; init; } = [];

    /// <summary>Image resource blocks written as they are after the others (8BIM signature included).</summary>
    public byte[] ExtraResources { get; init; } = [];

    public byte[] Build()
    {
        var output = new List<byte>();
        output.AddRange("8BPS"u8.ToArray());
        U16(output, 1);
        output.AddRange(new byte[6]);
        U16(output, Merged.Length);
        U32(output, (uint)Height);
        U32(output, (uint)Width);
        U16(output, Depth);
        U16(output, Mode);
        U32(output, (uint)(Palette?.Length ?? 0));
        output.AddRange(Palette ?? []);
        var resources = new List<byte>();
        if (TransparentIndex >= 0)
        {
            resources.AddRange("8BIM"u8.ToArray());
            U16(resources, 0x0417);
            resources.AddRange(new byte[2]);
            U32(resources, 2);
            U16(resources, TransparentIndex);
        }
        if (NoRealMergedData)
        {
            resources.AddRange("8BIM"u8.ToArray());
            U16(resources, 0x0421);
            resources.AddRange(new byte[2]);
            U32(resources, 6);
            resources.AddRange([0, 0, 0, 1, 0, 0]); // version 1, hasRealMergedData false, padding
        }
        resources.AddRange(ExtraResources);
        U32(output, (uint)resources.Count);
        output.AddRange(resources);
        var layerInfo = new List<byte>();
        if (Layers.Count > 0)
        {
            U16(layerInfo, MergedTransparency ? -Layers.Count : Layers.Count);
            var channelData = new List<byte>();
            foreach (var layer in Layers)
            {
                I32(layerInfo, layer.Top);
                I32(layerInfo, layer.Left);
                I32(layerInfo, layer.Bottom);
                I32(layerInfo, layer.Right);
                var channels = new List<(int Id, byte[] Data)>();
                if (layer.Alpha is not null)
                {
                    channels.Add((-1, layer.Alpha));
                }
                channels.AddRange(layer.Color.Select((plane, index) => (index, plane)));
                U16(layerInfo, channels.Count);
                foreach (var (id, plane) in channels)
                {
                    U16(layerInfo, id);
                    U32(layerInfo, (uint)(2 + plane.Length));
                    U16(channelData, 0); // raw
                    channelData.AddRange(plane);
                }
                layerInfo.AddRange("8BIM"u8.ToArray());
                layerInfo.AddRange(Encoding.ASCII.GetBytes(layer.Blend));
                layerInfo.Add((byte)layer.Opacity);
                layerInfo.Add(0);
                layerInfo.Add((byte)(layer.Hidden ? 2 : 0));
                layerInfo.Add(0);
                var extra = new List<byte>();
                U32(extra, 0); // no mask
                U32(extra, 0); // no blending ranges
                var name = Encoding.ASCII.GetBytes(layer.Name);
                extra.Add((byte)name.Length);
                extra.AddRange(name);
                while ((name.Length + 1 + (extra.Count - 8 - name.Length - 1)) % 4 != 0)
                {
                    extra.Add(0);
                }
                if (layer.Section != 0)
                {
                    extra.AddRange("8BIM"u8.ToArray());
                    extra.AddRange("lsct"u8.ToArray());
                    U32(extra, 12);
                    U32(extra, (uint)layer.Section);
                    extra.AddRange("8BIM"u8.ToArray());
                    extra.AddRange("pass"u8.ToArray());
                }
                U32(layerInfo, (uint)extra.Count);
                layerInfo.AddRange(extra);
            }
            layerInfo.AddRange(channelData);
            if (layerInfo.Count % 2 == 1)
            {
                layerInfo.Add(0);
            }
        }
        var section = new List<byte>();
        U32(section, (uint)layerInfo.Count);
        section.AddRange(layerInfo);
        U32(section, 0); // global layer mask info
        U32(output, (uint)section.Count);
        output.AddRange(section);

        var rowBytes = Depth == 1 ? (Width + 7) / 8 : Width * (Depth / 8);
        var planes = Merged.Select(plane => Depth == 16 ? plane.SelectMany(value => new[] { value, value }).ToArray() : plane).ToList();
        U16(output, Rle ? 1 : 0);
        if (!Rle)
        {
            planes.ForEach(output.AddRange);
            return [.. output];
        }
        var rows = planes.SelectMany(plane => Enumerable.Range(0, Height).Select(y => PackBits(plane.AsSpan(y * rowBytes, rowBytes)))).ToList();
        rows.ForEach(row => U16(output, row.Length));
        rows.ForEach(output.AddRange);
        return [.. output];
    }

    /// <summary>PackBits with repeat runs of 3 or more and literal runs between.</summary>
    private static byte[] PackBits(ReadOnlySpan<byte> row)
    {
        var packed = new List<byte>();
        var i = 0;
        while (i < row.Length)
        {
            var run = 1;
            while (i + run < row.Length && run < 128 && row[i + run] == row[i])
            {
                run++;
            }
            if (run >= 3)
            {
                packed.Add((byte)(sbyte)(1 - run));
                packed.Add(row[i]);
                i += run;
                continue;
            }
            var start = i;
            while (i < row.Length && i - start < 128 && !(i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2]))
            {
                i++;
            }
            packed.Add((byte)(i - start - 1));
            packed.AddRange(row[start..i].ToArray());
        }
        return [.. packed];
    }

    private static void U16(List<byte> output, int value) => output.AddRange([(byte)(value >> 8), (byte)value]);

    private static void U32(List<byte> output, uint value) => output.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    private static void I32(List<byte> output, int value) => U32(output, (uint)value);
}
