using System.Buffers.Binary;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Illustrator files and EPS. A PDF-compatible <c>.ai</c> is a PDF: InDesign places it as one (05-image-formats p5:
/// a <c>PDF</c> element, <c>PDFCrop="CropMedia"</c>, drawn as vectors), and so does CoreIdml. PostScript is not
/// interpreted: an EPS is drawn only from the TIFF preview a DOS EPS header points at, with a warning.
/// </summary>
public sealed class EpsAndIllustratorTests
{
    /// <summary>A one-page PDF (a red box on white) written by CoreIdml itself, saved under <paramref name="name"/>.</summary>
    private static string VectorFile(string directory, string name)
    {
        using var source = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(200, 100) });
        var red = source.Swatches.AddCmyk("Red", 0, 100, 100, 0);
        source.Pages[0].AddRectangle(new Rect(0, 0, 100, 100), new ShapeStyle { Fill = red, Stroke = Swatch.None });
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, TestSupport.Export(source));
        return path;
    }

    [Fact]
    public void A_pdf_compatible_illustrator_file_is_placed_and_drawn_as_a_pdf()
    {
        var directory = TestSupport.OutputDirectory(nameof(A_pdf_compatible_illustrator_file_is_placed_and_drawn_as_a_pdf));
        var ai = VectorFile(directory, "logo.ai");
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });

        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 200, 100), ai, ImageFit.Fit);

        Assert.Equal("PDF", frame.Graphic!.Name.LocalName);
        Assert.Equal("CropMedia", frame.Graphic.Element("PDFAttribute")!.Attribute("PDFCrop")!.Value);
        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());
        Assert.Empty(result.Warnings);
        Assert.Empty(result.MissingImages);
        var page = Rasterizer.Render(stream.ToArray(), 0, 72);
        var left = Pixel(page, 150, 150);
        var right = Pixel(page, 250, 150);
        Assert.True(left.R > 200 && left.G < 80 && left.B < 80, $"the red half: {left}");
        Assert.True(right.R > 240 && right.G > 240 && right.B > 240, $"the white half: {right}");
    }

    [Fact]
    public void An_illustrator_file_without_pdf_content_is_reported()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_illustrator_file_without_pdf_content_is_reported));
        var ai = VectorFile(directory, "logo.ai");
        using var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        doc.Pages[0].AddImage(new Rect(100, 100, 200, 100), ai, ImageFit.Fit);
        File.WriteAllText(ai, "%!PS-Adobe-3.0\n%%Creator: Adobe Illustrator(R) 8.0\n");

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());

        Assert.Contains(result.Warnings, warning => warning.StartsWith("Placed PDF logo.ai page 1 could not be read: ", StringComparison.Ordinal)
            && warning.EndsWith("(an Illustrator file is drawn only when saved with Create PDF Compatible File)", StringComparison.Ordinal));
    }

    /// <summary>A DOS EPS: the 30-byte header, a little PostScript, then <paramref name="tiff"/> as its preview (or none).</summary>
    private static byte[] DosEps(byte[]? tiff)
    {
        var postScript = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 37 23\nshowpage\n"u8.ToArray();
        var output = new byte[30 + postScript.Length + (tiff?.Length ?? 0)];
        output[0] = 0xC5;
        output[1] = 0xD0;
        output[2] = 0xD3;
        output[3] = 0xC6;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), 30);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)postScript.Length);
        if (tiff is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20), (uint)(30 + postScript.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24), (uint)tiff.Length);
            tiff.CopyTo(output, 30 + postScript.Length);
        }
        output[28] = output[29] = 0xFF; // no checksum
        postScript.CopyTo(output, 30);
        return output;
    }

    /// <summary>A frame holding an <c>EPS</c> element linked to <paramref name="eps"/>, as InDesign writes a placed EPS.</summary>
    private static IdmlDocument PlacedEps(string directory, string eps)
    {
        var doc = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        // Place the preview's TIFF to get the geometry, then make it the EPS InDesign would have written.
        var frame = doc.Pages[0].AddImage(new Rect(100, 100, 74, 46), TestSupport.TestData(Path.Combine("images", "rgb-lzw.tif")), ImageFit.Stretch);
        var graphic = frame.Graphic!;
        graphic.Name = "EPS";
        graphic.SetAttributeValue("ImageTypeName", "$ID/EPS");
        graphic.Element("Link")!.SetAttributeValue("LinkResourceURI", ImageSource.ToLinkUri(eps));
        return doc;
    }

    [Fact]
    public void An_eps_with_a_tiff_preview_is_drawn_from_it_with_a_warning()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_eps_with_a_tiff_preview_is_drawn_from_it_with_a_warning));
        var eps = Path.Combine(directory, "preview.eps");
        File.WriteAllBytes(eps, DosEps(File.ReadAllBytes(TestSupport.TestData(Path.Combine("images", "rgb-lzw.tif")))));
        using var doc = PlacedEps(directory, eps);

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());

        Assert.Empty(result.MissingImages);
        Assert.Contains("Placed image preview.eps: drawn from the low-resolution TIFF preview saved in it; its PostScript is not rendered.", result.Warnings);
        // The pattern's magenta block (pixels 10-15, 5-10) at 2 points per pixel.
        var block = Pixel(Rasterizer.Render(stream.ToArray(), 0, 72), 100 + 26, 100 + 16);
        Assert.True(block.R > 180 && block.G < 60 && block.B > 70, $"magenta block: {block}");
    }

    [Fact]
    public void An_eps_without_a_preview_is_still_not_rendered()
    {
        var directory = TestSupport.OutputDirectory(nameof(An_eps_without_a_preview_is_still_not_rendered));
        var eps = Path.Combine(directory, "plain.eps");
        File.WriteAllBytes(eps, DosEps(null));
        using var doc = PlacedEps(directory, eps);

        using var stream = new MemoryStream();
        var result = IdmlPdf.Export(doc, stream, TestSupport.ExportOptions());

        Assert.Contains(result.Warnings, warning => warning.StartsWith("Placed EPS graphics are not rendered", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => EpsPreview.Decode(File.ReadAllBytes(eps)));
    }

    private static (int R, int G, int B) Pixel(RasterImage page, int x, int y)
    {
        var i = ((y * page.Width) + x) * page.Channels;
        return (page.Pixels[i], page.Pixels[i + 1], page.Pixels[i + 2]);
    }
}
