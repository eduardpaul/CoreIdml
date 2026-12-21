using CoreIdml.Dom;
using CoreIdml.Json;

namespace CoreIdml.Tests;

/// <summary>
/// Images turned and cropped inside their frame: the whole image stays placed, the frame masks the rest, so the crop
/// can be changed in InDesign.
/// </summary>
public sealed class ImageCropTests
{
    /// <summary>A JPEG header (no pixels) of <paramref name="width"/> × <paramref name="height"/> at 72 ppi.</summary>
    private static ImageSource Jpeg(int width, int height)
    {
        byte[] bytes =
        [
            0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03,
            .. new byte[9], 0xFF, 0xD9,
        ];
        return ImageSource.FromBytes(bytes, "file:/x.jpg");
    }

    /// <summary>Where the stored image's corners land, in page coordinates.</summary>
    private static Rect Placed(GraphicFrame frame, double width, double height)
    {
        var image = frame.Element.Element("Image")!;
        var transform = Matrix.Parse(image.Attribute("ItemTransform")!.Value).Then(frame.SpreadTransform);
        var corners = new[] { new Point(0, 0), new Point(width, 0), new Point(0, height), new Point(width, height) }.Select(transform.Apply).ToList();
        var spread = Rect.FromEdges(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
        return frame.Page!.FromSpread(spread);
    }

    private static Point Landing(GraphicFrame frame, Point stored)
    {
        var spread = Matrix.Parse(frame.Element.Element("Image")!.Attribute("ItemTransform")!.Value).Then(frame.SpreadTransform).Apply(stored);
        var page = frame.Page!.FromSpread(new Rect(spread.X, spread.Y, 0, 0));
        return new Point(page.X, page.Y);
    }

    private static void Near(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    [Fact]
    public void No_crop_places_the_image_exactly_as_before()
    {
        using var doc = IdmlDocument.Create();
        var plain = doc.Pages[0].AddImage(new Rect(100, 100, 150, 200), Jpeg(400, 300));
        var none = doc.Pages[0].AddImage(new Rect(100, 100, 150, 200), Jpeg(400, 300), ImageFit.Fill, new ImageCrop());

        Assert.Equal(
            plain.Element.Element("Image")!.Attribute("ItemTransform")!.Value,
            none.Element.Element("Image")!.Attribute("ItemTransform")!.Value);
        Assert.Equal(plain.Bounds, none.Bounds);
    }

    [Fact]
    public void A_quarter_turn_counter_clockwise_puts_the_top_left_corner_bottom_left()
    {
        using var doc = IdmlDocument.Create();
        // 400×300 turned is 300×400: filling a 150×200 frame halves it, exactly.
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 150, 200), Jpeg(400, 300), ImageFit.Fill, new ImageCrop(90));

        Assert.Equal(new Rect(100, 100, 150, 200), Placed(frame, 400, 300));
        Near(new Point(100, 300), Landing(frame, new Point(0, 0)));
        Near(new Point(100, 100), Landing(frame, new Point(400, 0)));
        Assert.Equal(new Rect(100, 100, 150, 200), frame.Bounds);
    }

    [Theory]
    [InlineData(-90)]
    [InlineData(270)]
    public void A_quarter_turn_clockwise_puts_the_top_left_corner_top_right(double rotation)
    {
        using var doc = IdmlDocument.Create();
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 150, 200), Jpeg(400, 300), ImageFit.Fill, new ImageCrop(rotation));

        Near(new Point(250, 100), Landing(frame, new Point(0, 0)));
    }

    [Fact]
    public void A_cropped_image_fills_its_frame_with_the_part_shown_and_keeps_the_rest_placed()
    {
        using var doc = IdmlDocument.Create();
        // The right half (200×300 of 400×300) shown in a 100×150 frame: scale ½.
        var frame = doc.Pages[0].AddImage(
            new Rect(100, 100, 100, 150), Jpeg(400, 300), ImageFit.Fill, new ImageCrop(0, new Rect(0.5, 0, 0.5, 1)));

        Assert.Equal(new Rect(100, 100, 100, 150), frame.Bounds);
        // The whole image is still there, its left half outside the frame.
        Assert.Equal(new Rect(0, 100, 200, 150), Placed(frame, 400, 300));
        var graphicBounds = frame.Element.Element("Image")!.Element("Properties")!.Element("GraphicBounds")!;
        Assert.Equal("400", graphicBounds.Attribute("Right")!.Value);
        Assert.Equal("144 144", frame.Element.Element("Image")!.Attribute("EffectivePpi")!.Value);
    }

    [Fact]
    public void A_fitted_crop_shrinks_its_frame_so_the_rest_of_the_image_stays_hidden()
    {
        using var doc = IdmlDocument.Create();
        // The left quarter (100×300) fitted into 300×150: half size, 50×150, centred.
        var frame = doc.Pages[0].AddImage(
            new Rect(100, 100, 300, 150), Jpeg(400, 300), ImageFit.Fit, new ImageCrop(0, new Rect(0, 0, 0.25, 1)));

        Assert.Equal(new Rect(225, 100, 50, 150), frame.Bounds);
        Assert.Equal(new Rect(225, 100, 200, 150), Placed(frame, 400, 300));
    }

    [Fact]
    public void Turning_and_cropping_combine_in_that_order()
    {
        using var doc = IdmlDocument.Create();
        // Turned 180°, the top-left tenth by tenth is the stored image's bottom-right corner.
        var frame = doc.Pages[0].AddImage(
            new Rect(0, 0, 40, 30), Jpeg(400, 300), ImageFit.Fill, new ImageCrop(180, new Rect(0, 0, 0.1, 0.1)));

        Near(new Point(0, 0), Landing(frame, new Point(400, 300)));
        Near(new Point(40, 30), Landing(frame, new Point(360, 270)));
    }

    [Fact]
    public void A_turned_image_reports_its_effective_resolution_along_its_own_axes()
    {
        using var doc = IdmlDocument.Create();
        // 400×300 turned to 300×400 and stretched into 150×400: its width (now height) at 100%, its height halved.
        var frame = doc.Pages[0].AddImage(new Rect(0, 0, 150, 400), Jpeg(400, 300), ImageFit.Stretch, new ImageCrop(90));

        Assert.Equal("72 144", frame.Element.Element("Image")!.Attribute("EffectivePpi")!.Value);
    }

    [Theory]
    [InlineData(45, null)]
    [InlineData(0, new[] { 0.5, 0, 0.6, 1d })]
    [InlineData(0, new[] { 0d, 0, 0, 1 })]
    [InlineData(0, new[] { -0.1, 0, 0.5, 1d })]
    public void Turns_other_than_quarter_turns_and_crops_outside_the_image_are_refused(double rotation, double[]? area)
    {
        using var doc = IdmlDocument.Create();
        var crop = new ImageCrop(rotation, area is null ? null : new Rect(area[0], area[1], area[2], area[3]));

        var before = doc.Pages[0].PageItems.Count;
        Assert.Throws<IdmlException>(() => doc.Pages[0].AddImage(new Rect(0, 0, 10, 10), Jpeg(40, 30), ImageFit.Fill, crop));
        // Refused before anything changed: no empty frame is left behind...
        Assert.Equal(before, doc.Pages[0].PageItems.Count);

        // ...and a frame keeps the image it had.
        var frame = doc.Pages[0].AddImage(new Rect(0, 0, 10, 10), Jpeg(40, 30));
        var placed = frame.Element.Element("Image")!.ToString();
        Assert.Throws<IdmlException>(() => frame.PlaceImage(Jpeg(40, 30), ImageFit.Fill, crop));
        Assert.Equal(placed, frame.Element.Element("Image")!.ToString());
    }

    [Fact]
    public void The_spec_turns_and_crops_images()
    {
        var directory = Path.Combine(Path.GetTempPath(), "coreidml-crop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "photo.jpg");
            byte[] header =
            [
                0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0x2C, 0x01, 0x90, 0x03, .. new byte[9], 0xFF, 0xD9,
            ];
            File.WriteAllBytes(path, header); // 400×300
            var json = $$"""
            { "unit": "pt", "pages": [ { "items": [
              { "type": "image", "name": "foto", "x": 100, "y": 100, "width": 300, "height": 150, "fit": "fit", "path": {{System.Text.Json.JsonSerializer.Serialize(path)}},
                "imageRotation": 90, "crop": { "x": 0, "y": 0.5, "width": 1, "height": 0.5 } }
            ] } ] }
            """;
            Assert.Empty(IdmlJson.CheckSpec(json));
            using var document = IdmlJson.CreateDocument(json);

            // Turned, 300×400; its bottom half, 300×200, fitted into 300×150: ¾ size, 225×150, centred.
            var frame = (GraphicFrame)document.FindPageItem("foto")!;
            Assert.Equal(137.5, frame.Bounds.X, 6);
            Assert.Equal(new Size(225, 150), new Size(Math.Round(frame.Bounds.Width, 6), Math.Round(frame.Bounds.Height, 6)));
            Assert.True(IdmlValidator.Validate(document).IsValid);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "type": "image", "path": "a.png", "imageRotation": 30 }""", "not 30.")]
    [InlineData("""{ "type": "image", "path": "a.png", "crop": { "x": 0.8, "width": 0.5 } }""", "with a width and height above 0, not")]
    public void Wrong_turns_and_crops_are_spec_errors(string item, string message)
    {
        var exception = Assert.Throws<IdmlException>(() => IdmlJson.CreateDocument($$"""{ "pages": [ { "items": [ {{item}} ] } ] }"""));

        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_spec_check_knows_the_crop_fields()
    {
        Assert.Equal(
            [
                "pages[0].items[0].crop: unknown field 'w', ignored (did you mean 'width'?).",
                "pages[0].items[1]: 'crop' does not apply to a text item; it is ignored.",
            ],
            IdmlJson.CheckSpec("""
            { "pages": [ { "items": [
              { "type": "image", "path": "a.png", "imageRotation": 90, "crop": { "x": 0, "y": 0, "w": 1, "height": 1 } },
              { "type": "text", "crop": { "x": 0 } }
            ] } ] }
            """));
    }
}
