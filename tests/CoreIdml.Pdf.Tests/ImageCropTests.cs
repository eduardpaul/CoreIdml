using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;

namespace CoreIdml.Pdf.Tests;

/// <summary>Images turned and cropped inside their frame print as the frame shows them, the rest hidden.</summary>
public sealed class ImageCropTests
{
    private static readonly byte[] Red = [255, 0, 0];
    private static readonly byte[] Green = [0, 255, 0];
    private static readonly byte[] Blue = [0, 0, 255];
    private static readonly byte[] Yellow = [255, 255, 0];

    /// <summary>200×100 px (72 ppi, so points): red, green on top; blue, yellow below.</summary>
    private static string Quadrants()
    {
        var pixels = new byte[200 * 100 * 3];
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                var color = (x < 100, y < 50) switch
                {
                    (true, true) => Red,
                    (false, true) => Green,
                    (true, false) => Blue,
                    _ => Yellow,
                };
                color.CopyTo(pixels, ((y * 200) + x) * 3);
            }
        }
        var path = Path.Combine(TestSupport.OutputDirectory(nameof(ImageCropTests)), "cuadrantes.png");
        File.WriteAllBytes(path, PngCodec.Encode(new RasterImage(200, 100, 3, pixels)));
        return path;
    }

    private static void AssertColor(RasterImage page, int x, int y, byte[] expected, string what)
    {
        var i = ((y * page.Width) + x) * page.Channels;
        var actual = new[] { page.Pixels[i], page.Pixels[i + 1], page.Pixels[i + 2] };
        Assert.True(
            actual.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) < 40),
            $"{what} at {x},{y}: expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    [Fact]
    public void A_turned_and_cropped_image_prints_only_the_part_shown()
    {
        var image = Quadrants();
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        // Turned a quarter counter-clockwise, 100×200: green, yellow on top; red, blue below. Its top half, filling
        // a 200×200 frame at twice the size.
        doc.Pages[0].AddImage(new Rect(100, 100, 200, 200), image, ImageFit.Fill, new ImageCrop(90, new Rect(0, 0, 1, 0.5)));
        // Its left half (red over blue), fitted into a wide frame: the frame shrinks to 100×100.
        doc.Pages[0].AddImage(new Rect(100, 400, 300, 100), image, ImageFit.Fit, new ImageCrop(0, new Rect(0, 0, 0.5, 1)));

        var result = TestSupport.Export(doc);
        var page = Rasterizer.Render(result, 0, 72);

        AssertColor(page, 150, 200, Green, "the turned image's top left");
        AssertColor(page, 250, 200, Yellow, "the turned image's top right");
        AssertColor(page, 150, 320, [255, 255, 255], "below the frame, where the hidden half would be");
        AssertColor(page, 250, 425, Red, "the fitted crop's top");
        AssertColor(page, 250, 475, Blue, "the fitted crop's bottom");
        AssertColor(page, 350, 425, [255, 255, 255], "beside the fitted crop, where the image's right half would be");
        AssertColor(page, 150, 425, [255, 255, 255], "the other side of the fitted crop");
    }
}
