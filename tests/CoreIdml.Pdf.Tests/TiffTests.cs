using System.Buffers.Binary;
using System.IO.Compression;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Placed TIFF images: the decoder against files written by independent encoders, and the PDF written as InDesign
/// writes each kind (measured in 05-image-formats p3, a local copy of the sample that is not in the package).
/// </summary>
/// <remarks>
/// tests/fixtures/images was made from three pattern PNGs (37x23 RGB and RGBA, a 2700x6 bilevel image with runs of
/// every CCITT code length) by ffmpeg 8 (<c>-compression_algo raw|lzw|deflate|packbits</c>, pixel formats rgb24, rgba,
/// gray, gray16le, rgb48le, pal8, monob, monow; <c>gray-ffmpeg.png</c> and <c>pal8-ffmpeg.png</c> are ffmpeg's own
/// conversions, to compare with; <c>strip-*.jpg</c> are the pattern's rows 0-15 and 16-22 as JPEG) and by Windows
/// Imaging Component (<c>TiffBitmapEncoder</c>: CCITT Group 3 and 4, Zip, CMYK LZW with the samples it encoded in
/// <c>cmyk-lzw.samples</c>).
/// </remarks>
public sealed class TiffTests
{
    private static string Fixture(string name) => TestSupport.TestData(Path.Combine("images", name));

    private static RasterImage Png(string name) => PngCodec.Decode(File.ReadAllBytes(Fixture(name)));

    private static DecodedImage Tiff(string name) => TiffDecoder.Decode(File.ReadAllBytes(Fixture(name)));

    // ---- the decoder against independent encoders ----------------------------------------------------------------

    [Theory]
    [InlineData("rgb-raw.tif")]
    [InlineData("rgb-lzw.tif")]
    [InlineData("rgb-deflate.tif")]
    [InlineData("rgb-packbits.tif")]
    [InlineData("rgb-zip-wic.tif")]
    public void Rgb_tiffs_decode_to_the_pattern(string name)
    {
        var expected = Png("pattern-rgb.png");
        var image = Tiff(name);

        Assert.Equal((ImageColor.Rgb, 37, 23), (image.Color, image.Width, image.Height));
        Assert.Null(image.Alpha);
        Assert.Equal(expected.Pixels, image.Pixels);
    }

    [Fact]
    public void Rgb_16_bit_reduces_to_8_bit()
    {
        var expected = Png("pattern-rgb.png");
        var image = Tiff("rgb48-lzw.tif");

        // ffmpeg widens 8-bit values by its own scaling (7 becomes 1792, not 7 * 257), so allow one level.
        Assert.Equal(ImageColor.Rgb, image.Color);
        Assert.All(expected.Pixels.Zip(image.Pixels), pair => Assert.InRange(pair.First - pair.Second, -1, 1));
    }

    [Fact]
    public void Unassociated_alpha_becomes_the_alpha_plane()
    {
        var expected = Png("pattern-rgba.png");
        var image = Tiff("rgba-lzw.tif");

        Assert.Equal(ImageColor.Rgb, image.Color);
        Assert.NotNull(image.Alpha);
        Assert.Equal(expected.Pixels, image.ToRaster()!.Pixels);
    }

    [Fact]
    public void Greyscale_8_and_16_bit_decode_as_ffmpeg_converted_them()
    {
        var expected = Png("gray-ffmpeg.png");

        Assert.Equal(expected.Pixels, Tiff("gray-lzw.tif").Pixels);
        var sixteen = Tiff("gray16-deflate.tif");
        Assert.Equal(ImageColor.Gray, sixteen.Color);
        // ffmpeg converts to 16 bits from the RGB source itself, so its rounding may differ by one level.
        Assert.All(expected.Pixels.Zip(sixteen.Pixels), pair => Assert.InRange(pair.First - pair.Second, -1, 1));
    }

    [Fact]
    public void Palette_tiff_expands_to_its_colours()
    {
        var expected = Png("pal8-ffmpeg.png");
        var image = Tiff("pal8-packbits.tif");

        Assert.Equal(ImageColor.Rgb, image.Color);
        Assert.Equal(expected.Pixels, image.Pixels);
    }

    [Fact]
    public void Cmyk_tiff_keeps_its_ink_values()
    {
        var image = Tiff("cmyk-lzw.tif");

        Assert.Equal(ImageColor.Cmyk, image.Color);
        Assert.Equal(File.ReadAllBytes(Fixture("cmyk-lzw.samples")), image.Pixels);
    }

    [Theory]
    [InlineData("monob-packbits.tif")] // BlackIsZero
    [InlineData("monow-raw.tif")] // WhiteIsZero
    [InlineData("bilevel-g4.tif")] // CCITT Group 4 (T.6)
    [InlineData("bilevel-g3.tif")] // CCITT Group 3 (T.4) one-dimensional, with EOLs
    public void Bilevel_tiffs_decode_to_the_pattern(string name)
    {
        var expected = Png("pattern-bilevel.png"); // 0 = black
        var image = Tiff(name);

        Assert.Equal((ImageColor.Bitmap, 2700, 6), (image.Color, image.Width, image.Height));
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var bit = (image.Pixels[(y * image.RowBytes) + (x >> 3)] >> (7 - (x & 7))) & 1;
                Assert.True(expected.Pixels[(y * 2700) + x] == (bit == 0 ? 0 : 255), $"pixel {x},{y}");
            }
        }
    }

    [Fact]
    public void Jpeg_strips_are_decoded_and_stacked()
    {
        var top = File.ReadAllBytes(Fixture("strip-top.jpg"));
        var bottom = File.ReadAllBytes(Fixture("strip-bottom.jpg"));
        var tiff = new TiffBuilder(37, 23) { Compression = 7, Photometric = 6, Samples = 3, RowsPerStrip = 16 }.Build([top, bottom]);

        var image = TiffDecoder.Decode(tiff);

        Assert.Equal(ImageColor.Rgb, image.Color);
        var expected = JpegDecoder.Decode(top).Pixels.Concat(JpegDecoder.Decode(bottom).Pixels).ToArray();
        Assert.Equal(expected, image.Pixels);
        // YCbCr converted to RGB, not left as it is: close to the lossless pattern.
        var pattern = Png("pattern-rgb.png").Pixels;
        Assert.True(pattern.Zip(image.Pixels).Average(pair => Math.Abs(pair.First - pair.Second)) < 4);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Byte_order_tiles_planes_and_predictor(bool bigEndian, bool tiled, bool planar)
    {
        // 16-bit samples (v * 257, so they reduce to v exactly), Deflate with horizontal differencing.
        var pattern = Png("pattern-rgb.png").Pixels;
        var builder = new TiffBuilder(37, 23) { BigEndian = bigEndian, Bits = 16, Samples = 3, Compression = 8, Predictor = 2, Planar = planar, Tile = tiled ? 16 : 0, RowsPerStrip = 5 };

        var image = TiffDecoder.Decode(builder.Build(builder.Chunks(pattern)));

        Assert.Equal(pattern, image.Pixels);
    }

    [Fact]
    public void Associated_alpha_is_unpremultiplied_and_other_extra_samples_ignored()
    {
        var pattern = Png("pattern-rgba.png").Pixels;
        var premultiplied = new byte[pattern.Length];
        for (var i = 0; i < pattern.Length; i += 4)
        {
            for (var c = 0; c < 3; c++)
            {
                premultiplied[i + c] = (byte)(((pattern[i + c] * pattern[i + 3]) + 127) / 255);
            }
            premultiplied[i + 3] = pattern[i + 3];
        }
        var associated = new TiffBuilder(37, 23) { Samples = 4, ExtraSample = 1, Compression = 32773, RowsPerStrip = 4 };
        var image = TiffDecoder.Decode(associated.Build(associated.Chunks(premultiplied))).ToRaster()!;
        for (var i = 0; i < pattern.Length; i += 4)
        {
            Assert.Equal(pattern[i + 3], image.Pixels[i + 3]);
            var tolerance = pattern[i + 3] >= 64 ? 2 : 255;
            for (var c = 0; c < 3; c++)
            {
                Assert.InRange(image.Pixels[i + c] - pattern[i + c], -tolerance, tolerance);
            }
        }

        // ExtraSamples 0 (an alpha channel saved for clipping, not transparency): no alpha.
        var unspecified = new TiffBuilder(37, 23) { Samples = 4, ExtraSample = 0 };
        Assert.Null(TiffDecoder.Decode(unspecified.Build(unspecified.Chunks(pattern))).Alpha);
    }

    /// <summary>Bytes allocated on this thread by <paramref name="action"/> (which must throw <see cref="InvalidDataException"/>).</summary>
    internal static long AllocatedRefusing(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(action);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Theory]
    [InlineData(1)] // uncompressed
    [InlineData(8)] // Deflate
    [InlineData(32773)] // PackBits
    public void A_small_file_claiming_a_huge_image_is_refused_before_allocating_it(int compression)
    {
        // Found by fuzzing: a 37x23 strip's data under a header enlarged to 16000x16000 RGB (768 MB) decoded to a
        // blank image after allocating for all of it. The data cannot hold that image under any compression.
        var pattern = Png("pattern-rgb.png").Pixels;
        var small = new TiffBuilder(37, 23) { Samples = 3, Compression = compression };
        var chunks = small.Chunks(pattern);
        var huge = new TiffBuilder(16000, 16000) { Samples = 3, Compression = compression, RowsPerStrip = 16000 };

        Assert.InRange(AllocatedRefusing(() => TiffDecoder.Decode(huge.Build(chunks))), 0, 16 << 20);
    }

    [Fact]
    public void A_jpeg_strip_whose_frame_is_larger_than_its_strip_is_refused()
    {
        // The JPEG decoder allocates for the frame size the strip's own header declares (here 20000 x 20000: 1.2 GB).
        var top = File.ReadAllBytes(Fixture("strip-top.jpg"));
        var frame = top.AsSpan().IndexOf(new byte[] { 0xFF, 0xC0 });
        BinaryPrimitives.WriteUInt16BigEndian(top.AsSpan(frame + 5), 20000); // height
        BinaryPrimitives.WriteUInt16BigEndian(top.AsSpan(frame + 7), 20000); // width
        var tiff = new TiffBuilder(37, 16) { Compression = 7, Photometric = 6, Samples = 3, RowsPerStrip = 16 }.Build([top]);

        Assert.InRange(AllocatedRefusing(() => TiffDecoder.Decode(tiff)), 0, 16 << 20);
    }

    [Fact]
    public void Damaged_and_hostile_files_fail_cleanly()
    {
        var good = File.ReadAllBytes(Fixture("rgb-lzw.tif"));
        Assert.Throws<InvalidDataException>(() => TiffDecoder.Decode(good.AsSpan(0, 60)));
        Assert.Throws<InvalidDataException>(() => TiffDecoder.Decode("II*\0garbage-garbage"u8));
        // A header promising 4 billion pixels is refused before anything is allocated.
        var huge = new TiffBuilder(65535, 65535) { RowsPerStrip = 1 };
        Assert.Throws<InvalidDataException>(() => TiffDecoder.Decode(huge.Build([[0]])));
        // So is one tile of 64M pixels (it would be allocated whole).
        var hugeTile = new TiffBuilder(100, 100) { Tile = 8192 };
        Assert.Throws<InvalidDataException>(() => TiffDecoder.Decode(hugeTile.Build([[0]])));
        // Strips pointing past the end of the file.
        var builder = new TiffBuilder(37, 23) { Samples = 3 };
        var bytes = builder.Build(builder.Chunks(Png("pattern-rgb.png").Pixels));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(builder.StripOffsetPosition), 0x7FFF_0000);
        Assert.Throws<InvalidDataException>(() => TiffDecoder.Decode(bytes));
        // Random corruption of the compressed data never escapes as another exception type.
        var random = new Random(3);
        for (var round = 0; round < 200; round++)
        {
            var damaged = (byte[])good.Clone();
            for (var k = 0; k < 8; k++)
            {
                damaged[random.Next(8, 3300)] = (byte)random.Next(256);
            }
            try
            {
                TiffDecoder.Decode(damaged);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    // ---- the PDF, as InDesign writes it (05-image-formats p3) ------------------------------------------------------

    [Fact]
    public void A_1_bit_tiff_is_a_stencil_painted_in_its_swatch()
    {
        // 05-image-formats p3: the 1-bit TIFF with Magenta applied is "/ImageMask true /Decode [0 1]" drawn after
        // "0 1 0 0 k": black pixels in the swatch, white ones transparent.
        var directory = TestSupport.OutputDirectory(nameof(A_1_bit_tiff_is_a_stencil_painted_in_its_swatch));
        var path = Path.Combine(directory, "half.tif");
        var bits = new byte[5 * 20];
        for (var y = 0; y < 20; y++)
        {
            bits[y * 5] = bits[(y * 5) + 1] = 0xFF; // x 0-15 black (WhiteIsZero: 1 = black)
            bits[(y * 5) + 2] = 0xF0; // x 16-19 black
        }
        File.WriteAllBytes(path, new TiffBuilder(40, 20) { Bits = 1, Photometric = 0 }.Build([bits]));

        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var magenta = doc.Swatches.AddCmyk("M", 0, 100, 0, 0);
        var yellow = doc.Swatches.AddCmyk("Y", 0, 0, 100, 0);
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 40, 20), path, ImageFit.Fill);
        frame.ApplyStyle(new ShapeStyle { Fill = yellow });
        frame.Graphic!.SetAttributeValue("FillColor", magenta.Reference);
        var pdf = TestSupport.Export(doc);

        using (var reader = PdfDocument.Open(pdf))
        {
            var image = Assert.Single(reader.GetPage(1).GetImages());
            Assert.True(image.IsImageMask);
            Assert.Equal(1, image.BitsPerComponent);
        }
        var page = Rasterizer.Render(pdf, 0, 72);
        Assert.Equal((236, 0, 140), Rgb(page, 105, 110), ColorClose); // black pixels: magenta
        Assert.Equal((255, 242, 0), Rgb(page, 130, 110), ColorClose); // white pixels: the frame's yellow shows
    }

    [Fact]
    public void Cmyk_greyscale_and_rgb_tiffs_keep_their_colour_space()
    {
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var cmyk = doc.Pages[0].AddImage(new Rect(50, 50, 100, 60), Fixture("cmyk-lzw.tif"), ImageFit.Fill);
        var gray = doc.Pages[0].AddImage(new Rect(50, 150, 100, 60), Fixture("gray-lzw.tif"), ImageFit.Fill);
        // InDesign records greyscale images with Black applied; they stay DeviceGray (05-image-formats p1 and p3).
        gray.Graphic!.SetAttributeValue("FillColor", Swatch.Black.Reference);
        doc.Pages[0].AddImage(new Rect(50, 250, 100, 60), Fixture("rgb-lzw.tif"), ImageFit.Fill);
        using var reader = PdfDocument.Open(TestSupport.Export(doc));

        var images = reader.GetPage(1).GetImages().OrderByDescending(image => image.BoundingBox.Top).ToList();
        Assert.Equal(["DeviceCMYK", "DeviceGray", "DeviceRGB"], images.Select(image => image.ColorSpaceDetails!.Type.ToString()));
        Assert.All(images, image => Assert.Equal(8, image.BitsPerComponent));
        Assert.True(images[0].TryGetBytesAsMemory(out var cmykBytes));
        Assert.Equal(File.ReadAllBytes(Fixture("cmyk-lzw.samples")), cmykBytes.ToArray());
        Assert.True(images[1].TryGetBytesAsMemory(out var grayBytes));
        Assert.Equal(Png("gray-ffmpeg.png").Pixels, grayBytes.ToArray());
    }

    [Fact]
    public void A_greyscale_tiff_in_a_colour_is_drawn_in_tints_of_it()
    {
        // From memory (no sample shows it): InDesign colours a greyscale image with the swatch applied to it.
        var directory = TestSupport.OutputDirectory(nameof(A_greyscale_tiff_in_a_colour_is_drawn_in_tints_of_it));
        var path = Path.Combine(directory, "ramp.tif");
        var ramp = new byte[64 * 8];
        for (var i = 0; i < ramp.Length; i++)
        {
            ramp[i] = (byte)((i % 64) * 4); // black on the left, white on the right
        }
        File.WriteAllBytes(path, new TiffBuilder(64, 8) { Photometric = 1 }.Build([ramp]));
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var cyan = doc.Swatches.AddCmyk("C", 100, 0, 0, 0);
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 64, 8), path, ImageFit.Fill);
        frame.Graphic!.SetAttributeValue("FillColor", cyan.Reference);

        var page = Rasterizer.Render(TestSupport.Export(doc), 0, 72);

        var dark = Rgb(page, 101, 104);
        var light = Rgb(page, 162, 104);
        Assert.True(dark.R < 40 && dark.G > 130 && dark.B > 200, $"black is full cyan: {dark}");
        Assert.True(light.R > 230 && light.G > 230 && light.B > 230, $"white stays white: {light}");
    }

    [Fact]
    public void An_undecodable_image_is_reported_with_the_reason()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_undecodable_image_is_reported_with_the_reason));
        var path = Path.Combine(directory, "broken.tif");
        var good = File.ReadAllBytes(Fixture("rgb-lzw.tif"));
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        File.WriteAllBytes(path, good);
        doc.Pages[0].AddImage(new Rect(50, 50, 100, 60), path, ImageFit.Fill);
        File.WriteAllBytes(path, good.AsSpan(0, 40).ToArray());

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());

        Assert.Single(result.MissingImages);
        Assert.Contains(result.Warnings, warning => warning.StartsWith("Placed image broken.tif could not be drawn: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Max_image_dpi_downsamples_a_tiff()
    {
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        // 37 pixels in 37 points (72 ppi); at most 36 ppi leaves about 19 pixels.
        doc.Pages[0].AddImage(new Rect(50, 50, 37, 23), Fixture("rgb-lzw.tif"), ImageFit.Fill);
        var options = TestSupport.ExportOptions();
        options.MaxImageDpi = 36;
        using var reader = PdfDocument.Open(TestSupport.Export(doc, options));

        var image = Assert.Single(reader.GetPage(1).GetImages());
        Assert.Equal(19, image.WidthInSamples);
    }

    // ---- against InDesign's own PDF (a local copy of 05-image-formats; never in the package) --------------------------

    /// <summary>
    /// Set <c>COREIDML_IMAGE_FORMATS_SAMPLE</c> to the folder of 05-image-formats (source.idml, reference.pdf, links/)
    /// to compare p3's images sample by sample with InDesign's: same colour space, bits and samples (the JPEG TIFF
    /// within one level, from IDCT rounding).
    /// </summary>
    [Fact]
    public void Page_3_images_match_the_reference_sample_for_sample()
    {
        if (Environment.GetEnvironmentVariable("COREIDML_IMAGE_FORMATS_SAMPLE") is not { Length: > 0 } folder || !File.Exists(Path.Combine(folder, "reference.pdf")))
        {
            return;
        }
        var options = TestSupport.ExportOptions();
        options.LinkDirectories.Add(Path.Combine(folder, "links"));
        using var document = IdmlDocument.Open(Path.Combine(folder, "source.idml"));
        using var ours = PdfDocument.Open(TestSupport.Export(document, options));
        using var theirs = PdfDocument.Open(File.ReadAllBytes(Path.Combine(folder, "reference.pdf")));

        var expected = theirs.GetPage(3).GetImages().ToList();
        var actual = ours.GetPage(3).GetImages().ToList();
        Assert.Equal(7, expected.Count);
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].IsImageMask, actual[i].IsImageMask);
            Assert.Equal(expected[i].BitsPerComponent, actual[i].BitsPerComponent);
            Assert.Equal(expected[i].ColorSpaceDetails?.Type, actual[i].ColorSpaceDetails?.Type);
            Assert.True(expected[i].TryGetBytesAsMemory(out var want) & actual[i].TryGetBytesAsMemory(out var got));
            Assert.Equal(want.Length, got.Length);
            var tolerance = i == 3 ? 1 : 0; // fmt-jpg.tif
            var (wanted, gotten) = (want.ToArray(), got.ToArray());
            for (var k = 0; k < wanted.Length; k++)
            {
                // The 1-bit image's rows end in padding bits, which InDesign sets (as we do).
                Assert.InRange(gotten[k] - wanted[k], -tolerance, tolerance);
            }
            Assert.Equal(expected[i].BoundingBox.Left, actual[i].BoundingBox.Left, 0.01);
            Assert.Equal(expected[i].BoundingBox.Top, actual[i].BoundingBox.Top, 0.01);
            Assert.Equal(expected[i].BoundingBox.Width, actual[i].BoundingBox.Width, 0.01);
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static (int R, int G, int B) Rgb(RasterImage page, int x, int y)
    {
        var i = ((y * page.Width) + x) * page.Channels;
        return (page.Pixels[i], page.Pixels[i + 1], page.Pixels[i + 2]);
    }

    private static bool ColorClose((int R, int G, int B) a, (int R, int G, int B) b) =>
        Math.Abs(a.R - b.R) <= 12 && Math.Abs(a.G - b.G) <= 12 && Math.Abs(a.B - b.B) <= 12;
}

/// <summary>
/// Writes a TIFF around given chunks (strips or tiles), for the structures no encoder at hand writes: Motorola byte
/// order, tiles, planar samples, predictor, associated alpha, JPEG strips.
/// </summary>
internal sealed class TiffBuilder(int width, int height)
{
    public bool BigEndian { get; init; }

    public int Bits { get; init; } = 8;

    public int Samples { get; init; } = 1;

    public int Compression { get; init; } = 1;

    public int Photometric { get; init; } = -1;

    public int Predictor { get; init; } = 1;

    public bool Planar { get; init; }

    /// <summary>Tile size (square); 0 for strips.</summary>
    public int Tile { get; init; }

    public int RowsPerStrip { get; init; }

    /// <summary>ExtraSamples value for the last sample, or -1 for none.</summary>
    public int ExtraSample { get; init; } = -1;

    /// <summary>File offset of the first strip offset value (after <see cref="Build"/>).</summary>
    public int StripOffsetPosition { get; private set; }

    /// <summary>Splits interleaved 8-bit samples into compressed chunks laid out as configured.</summary>
    public List<byte[]> Chunks(byte[] pixels)
    {
        var chunks = new List<byte[]>();
        var (chunkWidth, chunkHeight) = Tile > 0 ? (Tile, Tile) : (width, RowsPerStrip > 0 ? RowsPerStrip : height);
        var across = (width + chunkWidth - 1) / chunkWidth;
        var down = (height + chunkHeight - 1) / chunkHeight;
        var planes = Planar ? Samples : 1;
        var perPixel = Planar ? 1 : Samples;
        for (var plane = 0; plane < planes; plane++)
        {
            for (var row = 0; row < down; row++)
            {
                for (var column = 0; column < across; column++)
                {
                    var rows = Tile > 0 ? chunkHeight : Math.Min(chunkHeight, height - (row * chunkHeight));
                    var bytesPerSample = Bits / 8;
                    var rowBytes = chunkWidth * perPixel * bytesPerSample;
                    var chunk = new byte[rowBytes * rows];
                    for (var y = 0; y < rows; y++)
                    {
                        var sourceY = Math.Min((row * chunkHeight) + y, height - 1);
                        var values = new int[chunkWidth * perPixel];
                        for (var x = 0; x < chunkWidth; x++)
                        {
                            var sourceX = Math.Min((column * chunkWidth) + x, width - 1);
                            for (var s = 0; s < perPixel; s++)
                            {
                                var value = pixels[(((sourceY * width) + sourceX) * Samples) + plane + s];
                                values[(x * perPixel) + s] = Bits == 16 ? value * 257 : value;
                            }
                        }
                        if (Predictor == 2)
                        {
                            for (var i = values.Length - 1; i >= perPixel; i--)
                            {
                                values[i] = (values[i] - values[i - perPixel]) & (Bits == 16 ? 0xFFFF : 0xFF);
                            }
                        }
                        for (var i = 0; i < values.Length; i++)
                        {
                            var at = (y * rowBytes) + (i * bytesPerSample);
                            if (Bits == 16)
                            {
                                if (BigEndian)
                                {
                                    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(at), (ushort)values[i]);
                                }
                                else
                                {
                                    BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(at), (ushort)values[i]);
                                }
                            }
                            else
                            {
                                chunk[at] = (byte)values[i];
                            }
                        }
                    }
                    chunks.Add(Compress(chunk));
                }
            }
        }
        return chunks;
    }

    private byte[] Compress(byte[] chunk)
    {
        switch (Compression)
        {
            case 8:
                using (var buffer = new MemoryStream())
                {
                    using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        zlib.Write(chunk);
                    }
                    return buffer.ToArray();
                }
            case 32773:
                // Literal runs of at most 128 bytes: valid PackBits, if not a small one.
                var packed = new List<byte>();
                for (var i = 0; i < chunk.Length; i += 128)
                {
                    var count = Math.Min(128, chunk.Length - i);
                    packed.Add((byte)(count - 1));
                    packed.AddRange(chunk.AsSpan(i, count).ToArray());
                }
                return [.. packed];
            default:
                return chunk;
        }
    }

    public byte[] Build(IReadOnlyList<byte[]> chunks)
    {
        var output = new List<byte>();
        output.AddRange(BigEndian ? "MM\0*"u8.ToArray() : "II*\0"u8.ToArray());
        output.AddRange(new byte[4]);
        var offsets = new List<uint>();
        foreach (var chunk in chunks)
        {
            offsets.Add((uint)output.Count);
            output.AddRange(chunk);
            if (output.Count % 2 == 1)
            {
                output.Add(0);
            }
        }
        var photometric = Photometric >= 0 ? Photometric : Samples >= 3 ? 2 : 1;
        var tags = new SortedDictionary<int, (int Type, uint[] Values)>
        {
            [256] = (4, [(uint)width]),
            [257] = (4, [(uint)height]),
            [258] = (3, Enumerable.Repeat((uint)Bits, Samples).ToArray()),
            [259] = (3, [(uint)Compression]),
            [262] = (3, [(uint)photometric]),
            [277] = (3, [(uint)Samples]),
            [284] = (3, [Planar ? 2u : 1u]),
            [317] = (3, [(uint)Predictor]),
        };
        if (photometric == 5 || (Samples == 4 && ExtraSample < 0))
        {
            tags[262] = (3, [5]);
        }
        if (ExtraSample >= 0)
        {
            tags[338] = (3, [(uint)ExtraSample]);
        }
        var counts = chunks.Select(chunk => (uint)chunk.Length).ToArray();
        if (Tile > 0)
        {
            tags[322] = (3, [(uint)Tile]);
            tags[323] = (3, [(uint)Tile]);
            tags[324] = (4, [.. offsets]);
            tags[325] = (4, counts);
        }
        else
        {
            tags[273] = (4, [.. offsets]);
            tags[278] = (4, [(uint)(RowsPerStrip > 0 ? RowsPerStrip : height)]);
            tags[279] = (4, counts);
        }
        // Out-of-line values first, then the directory.
        var placed = new Dictionary<int, uint>();
        foreach (var (tag, (type, values)) in tags)
        {
            var size = (type == 3 ? 2 : 4) * values.Length;
            if (size > 4)
            {
                placed[tag] = (uint)output.Count;
                foreach (var value in values)
                {
                    output.AddRange(type == 3 ? U16((ushort)value) : U32(value));
                }
            }
        }
        if (output.Count % 2 == 1)
        {
            output.Add(0);
        }
        var directory = (uint)output.Count;
        output.AddRange(U16((ushort)tags.Count));
        foreach (var (tag, (type, values)) in tags)
        {
            output.AddRange(U16((ushort)tag));
            output.AddRange(U16((ushort)type));
            output.AddRange(U32((uint)values.Length));
            if (placed.TryGetValue(tag, out var at))
            {
                output.AddRange(U32(at));
            }
            else
            {
                if (tag == 273)
                {
                    StripOffsetPosition = output.Count;
                }
                var inline = new List<byte>();
                foreach (var value in values)
                {
                    inline.AddRange(type == 3 ? U16((ushort)value) : U32(value));
                }
                while (inline.Count < 4)
                {
                    inline.Add(0);
                }
                output.AddRange(inline);
            }
        }
        output.AddRange(U32(0));
        var bytes = output.ToArray();
        (BigEndian ? (Action)(() => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), directory)) : () => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), directory))();
        return bytes;
    }

    private byte[] U16(ushort value)
    {
        var bytes = new byte[2];
        if (BigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        }
        return bytes;
    }

    private byte[] U32(uint value)
    {
        var bytes = new byte[4];
        if (BigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        }
        return bytes;
    }
}
