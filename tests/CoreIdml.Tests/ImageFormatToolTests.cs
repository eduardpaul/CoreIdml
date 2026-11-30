using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreIdml.Tests;

/// <summary>
/// TIFF and PSD images through the MCP tools (which the command line wraps one to one): placed from a spec, measured
/// by <c>idml_summarize</c>, relinked and refitted, filled into a template and exported by <c>idml_to_pdf</c>.
/// </summary>
public sealed class ImageFormatToolTests
{
    private static string Fixture(string name) => TestFiles.Fixture(Path.Combine("images", name));

    /// <summary>
    /// A flattened Photoshop file (no layers, raw composite) of <paramref name="width"/> x <paramref name="height"/>
    /// pixels in colour <paramref name="mode"/> (1 grey, 3 RGB, 4 CMYK), at <paramref name="dpi"/> (ResolutionInfo) or
    /// without a resolution, filled with <paramref name="value"/>.
    /// </summary>
    internal static byte[] Psd(int width, int height, int mode = 3, double? dpi = 300, byte value = 128)
    {
        var channels = mode switch { 4 => 4, 3 => 3, _ => 1 };
        var output = new List<byte>();
        void U16(int v) => output.AddRange([(byte)(v >> 8), (byte)v]);
        void U32(long v) => output.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        output.AddRange("8BPS"u8.ToArray());
        U16(1);
        output.AddRange(new byte[6]);
        U16(channels);
        U32(height);
        U32(width);
        U16(8);
        U16(mode);
        U32(0);
        if (dpi is { } resolution)
        {
            U32(4 + 2 + 2 + 4 + 16);
            output.AddRange("8BIM"u8.ToArray());
            U16(0x03ED);
            U16(0); // empty name, padded
            U32(16);
            var fixedPoint = (long)Math.Round(resolution * 65536);
            U32(fixedPoint);
            U16(1);
            U16(1);
            U32(fixedPoint);
            U16(1);
            U16(1);
        }
        else
        {
            U32(0);
        }
        U32(0); // no layers
        U16(0); // raw composite
        output.AddRange(Enumerable.Repeat(value, width * height * channels));
        return [.. output];
    }

    [Fact]
    public void Tiffs_and_psds_are_placed_measured_relinked_filled_and_exported()
    {
        var created = TestFiles.TempPath(".idml");
        var relinked = TestFiles.TempPath(".idml");
        var filled = TestFiles.TempPath(".idml");
        var client = new McpTestClient();
        var spec = new JsonObject
        {
            ["pages"] = new JsonArray(new JsonObject
            {
                ["items"] = new JsonArray(
                    new JsonObject { ["type"] = "image", ["name"] = "photo", ["path"] = Fixture("rgb-lzw.tif"), ["x"] = 36, ["y"] = 36, ["width"] = 100, ["height"] = 62 },
                    new JsonObject { ["type"] = "image", ["name"] = "logo", ["path"] = Fixture("rgb-raw.tif"), ["x"] = 36, ["y"] = 200, ["width"] = 100, ["height"] = 62 }),
            }),
        };
        client.CallText("idml_create", new JsonObject { ["spec"] = spec, ["outPath"] = created });

        var links = client.CallJson("idml_summarize", new JsonObject { ["path"] = created }).GetProperty("links").EnumerateArray().ToList();
        Assert.Equal(2, links.Count);
        // The resolution read from the TIFF (ffmpeg wrote 150 ppi), and the TIFF format.
        Assert.Equal("150 150", links[0].GetProperty("actualPpi").GetString());
        Assert.Equal("$ID/TIFF", links[0].GetProperty("format").GetString());

        client.CallText("idml_relink_image", new JsonObject
        {
            ["path"] = created, ["linkId"] = links[0].GetProperty("id").GetString(), ["newUri"] = Fixture("cmyk-lzw.tif"), ["refit"] = true, ["outPath"] = relinked,
        });
        var fill = client.CallJson("idml_fill", new JsonObject { ["path"] = relinked, ["images"] = new JsonObject { ["logo"] = Fixture("gray-lzw.tif") }, ["outPath"] = filled });
        Assert.Equal(1, fill.GetProperty("filled").GetProperty("logo").GetInt32());

        var after = client.CallJson("idml_summarize", new JsonObject { ["path"] = filled }).GetProperty("links").EnumerateArray().ToList();
        Assert.Equal("96 96", after.Single(link => link.GetProperty("uri").GetString()!.EndsWith("cmyk-lzw.tif", StringComparison.Ordinal)).GetProperty("actualPpi").GetString());
        Assert.Equal("72 72", after.Single(link => link.GetProperty("uri").GetString()!.EndsWith("gray-lzw.tif", StringComparison.Ordinal)).GetProperty("actualPpi").GetString());

        // A Photoshop file into the first frame.
        var psd = TestFiles.TempPath(".psd");
        File.WriteAllBytes(psd, Psd(60, 30, mode: 4, dpi: 200));
        var withPsd = TestFiles.TempPath(".idml");
        var firstLink = after.Single(link => link.GetProperty("uri").GetString()!.EndsWith("cmyk-lzw.tif", StringComparison.Ordinal)).GetProperty("id").GetString();
        client.CallText("idml_relink_image", new JsonObject { ["path"] = filled, ["linkId"] = firstLink, ["newUri"] = psd, ["refit"] = true, ["outPath"] = withPsd });
        var psdLink = client.CallJson("idml_summarize", new JsonObject { ["path"] = withPsd }).GetProperty("links").EnumerateArray()
            .Single(link => link.GetProperty("uri").GetString()!.EndsWith(".psd", StringComparison.Ordinal));
        Assert.Equal("200 200", psdLink.GetProperty("actualPpi").GetString());
        Assert.Equal("$ID/Photoshop", psdLink.GetProperty("format").GetString());

        var pdf = TestFiles.TempPath(".pdf");
        var export = client.CallJson("idml_to_pdf", new JsonObject { ["path"] = withPsd, ["outPath"] = pdf, ["fonts"] = new JsonArray(TestFiles.Fonts) });
        Assert.Equal(0, export.TryGetProperty("missingImages", out var missing) ? missing.GetArrayLength() : 0);
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
        Assert.Contains("/DeviceCMYK", text, StringComparison.Ordinal);
        Assert.Contains("/DeviceGray", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pdf_compatible_illustrator_file_is_placed_from_a_spec_as_a_pdf()
    {
        // A one-page PDF saved as .ai, as Illustrator saves a PDF-compatible file (and as 05-image-formats p5 places one).
        var client = new McpTestClient();
        var source = TestFiles.TempPath(".idml");
        client.CallText("idml_create", new JsonObject
        {
            ["spec"] = JsonNode.Parse("""{"page":{"width":200,"height":100},"pages":[{"items":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100,"fill":"Black"}]}]}"""),
            ["outPath"] = source,
        });
        var ai = Path.ChangeExtension(TestFiles.TempPath(".pdf"), ".ai");
        client.CallJson("idml_to_pdf", new JsonObject { ["path"] = source, ["outPath"] = ai, ["fonts"] = new JsonArray(TestFiles.Fonts) });

        var placed = TestFiles.TempPath(".idml");
        client.CallText("idml_create", new JsonObject
        {
            ["spec"] = new JsonObject
            {
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["items"] = new JsonArray(new JsonObject { ["type"] = "image", ["path"] = ai, ["x"] = 36, ["y"] = 36, ["width"] = 200, ["height"] = 100, ["fit"] = "fit" }),
                }),
            },
            ["outPath"] = placed,
        });

        var link = Assert.Single(client.CallJson("idml_summarize", new JsonObject { ["path"] = placed }).GetProperty("links").EnumerateArray());
        Assert.Equal("$ID/Adobe Portable Document Format (PDF)", link.GetProperty("format").GetString());
        var export = client.CallJson("idml_to_pdf", new JsonObject { ["path"] = placed, ["outPath"] = TestFiles.TempPath(".pdf"), ["fonts"] = new JsonArray(TestFiles.Fonts) });
        Assert.Equal(0, export.TryGetProperty("missingImages", out var missing) ? missing.GetArrayLength() : 0);
        Assert.Equal(0, export.TryGetProperty("warnings", out var warnings) ? warnings.GetArrayLength() : 0);
    }
}
