using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using CoreIdml.Dom;
using CoreIdml.Pdf.Imaging;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Writing;

/// <summary>
/// Placed images that are decoded before they are written: TIFF and PSD, greyscale images a swatch colours, and PSDs
/// with layer visibility overrides.
/// </summary>
internal sealed partial class PdfDocumentBuilder
{
    private readonly Dictionary<string, string> imageWarnings = new(StringComparer.Ordinal);

    /// <summary>Whether the bytes are a format decoded here (TIFF, PSD) rather than copied (JPEG) or read by <see cref="PngCodec"/>.</summary>
    private static bool IsDecodedFormat(ReadOnlySpan<byte> data) => TiffDecoder.IsTiff(data) || PsdDecoder.IsPsd(data) || EpsPreview.IsDosEps(data);

    private static DecodedImage DecodeFormat(ReadOnlySpan<byte> data) =>
        TiffDecoder.IsTiff(data) ? TiffDecoder.Decode(data)
        : PsdDecoder.IsPsd(data) ? PsdDecoder.Decode(data)
        : EpsPreview.IsDosEps(data) ? EpsPreview.Decode(data)
        : throw new InvalidDataException("Not a TIFF or PSD file.");

    /// <summary>What was drawn differently from the document for <paramref name="path"/> (a layer override not applied), if anything.</summary>
    public string? ImageWarning(string path) => imageWarnings.GetValueOrDefault(path);

    /// <summary>
    /// Compresses a decoded image as InDesign writes it (05-image-formats p3): 8-bit samples in their own colour space,
    /// CMYK kept as <c>/DeviceCMYK</c>; a 1-bit image as a stencil mask; alpha as a soft mask unless fully opaque.
    /// </summary>
    private static EncodedRaster EncodeDecoded(DecodedImage image, string? colorSpace = null)
    {
        var mask = image.Alpha is { } alpha && alpha.AsSpan().ContainsAnyExcept((byte)255) ? Compress(alpha) : null;
        var space = image.Color == ImageColor.Bitmap ? null : colorSpace ?? image.PdfColorSpace;
        return new EncodedRaster(image.Width, image.Height, space, Compress(image.Pixels), mask) { Warning = image.Warning };
    }

    /// <summary>A TIFF or PSD decoded (downsampled to <paramref name="limit"/> when more than 10% larger, except 1-bit images) and compressed, or the error.</summary>
    private static PreparedImage PrepareDecoded(ReadOnlySpan<byte> data, (int Width, int Height)? limit)
    {
        try
        {
            var image = DecodeFormat(data);
            var (width, height) = (image.Width, image.Height);
            if (limit is { } size && image.Color != ImageColor.Bitmap && DownscaleFactor(width, height, size) is var factor and < 0.9)
            {
                var (smallWidth, smallHeight) = ((int)Math.Round(width * factor), (int)Math.Round(height * factor));
                var pixels = ImageScaler.Downscale(new RasterImage(width, height, image.Channels, image.Pixels), smallWidth, smallHeight);
                var alpha = image.Alpha is { } plane ? ImageScaler.Downscale(new RasterImage(width, height, 1, plane), smallWidth, smallHeight).Pixels : null;
                image = image with { Width = pixels.Width, Height = pixels.Height, Pixels = pixels.Pixels, Alpha = alpha };
            }
            return new PreparedImage(EncodeDecoded(image), null, width, height, null);
        }
        catch (Exception exception)
        {
            // Not swallowed: Image() rethrows it where the image is written, as without prefetching.
            return new PreparedImage(null, null, 0, 0, ExceptionDispatchInfo.Capture(exception));
        }
    }

    /// <summary>
    /// The image at <paramref name="path"/> with the swatch <paramref name="fill"/> applied, as InDesign colours
    /// greyscale and 1-bit images. A 1-bit image is a stencil mask whatever the swatch (the caller fills it). A
    /// greyscale image in process Black, InDesign's default for them, stays <c>/DeviceGray</c> (05-image-formats p1 and
    /// p3: <c>FillColor="Color/Black"</c>, written as DeviceGray). In another colour its grey levels become tints of
    /// that colour, written as an <c>/Indexed</c> colour space over the swatch's own (from memory: no sample shows a
    /// greyscale image in a colour). With <paramref name="layers"/> (a PSD's Object Layer Options), the layers are
    /// composited with those visibilities when <see cref="PsdDecoder"/> can do it exactly; otherwise the file's
    /// composite is drawn and <see cref="ImageWarning"/> says why.
    /// </summary>
    public ImageResource? Image(string path, ResolvedColor? fill, IReadOnlyList<PsdLayerOverride>? layers = null)
    {
        var colorize = fill is not null && !IsProcessBlack(fill);
        var layered = layers is { Count: > 0 };
        ImageResource? plain = null;
        if (!layered)
        {
            plain = Image(path);
            if (plain is not { IsGray: true } || !colorize)
            {
                return plain;
            }
        }
        var key = string.Join('\n', path, colorize ? ColorKey(fill!) : string.Empty, layered ? LayersKey(layers!) : string.Empty);
        if (images.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var name = "Im" + (images.Count + 1).ToString(CultureInfo.InvariantCulture);
        ImageResource? resource;
        try
        {
            resource = ReadFile(path, (buffer, length) =>
            {
                DecodedImage image;
                if (layered)
                {
                    if (!PsdDecoder.IsPsd(buffer.AsSpan(0, length)))
                    {
                        return null; // layer options of another format (a placed PDF's layers are not read)
                    }
                    image = PsdDecoder.Decode(buffer, length, layers, out var unsupported);
                    if (unsupported is not null)
                    {
                        imageWarnings[path] = LayerWarning(path, unsupported);
                        return null;
                    }
                }
                else
                {
                    image = DecodeAny(buffer, length);
                }
                var space = colorize && image.Color == ImageColor.Gray ? Colorized(fill!) : null;
                return !layered && space is null ? null : WritePng(writer.Reserve(), EncodeDecoded(image, space), name);
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (layered)
            {
                imageWarnings[path] = LayerWarning(path, exception.Message);
            }
            resource = null;
        }
        // Not colourable or composited after all (or unreadable the second time): the image without that.
        resource ??= layered ? Image(path, fill) : plain;
        images[key] = resource;
        return resource;
    }

    private static string LayerWarning(string path, string reason) =>
        $"Placed image {Path.GetFileName(path)}: the layer visibility set in InDesign is not applied ({reason}); the file's composite image is drawn.";

    private static string LayersKey(IReadOnlyList<PsdLayerOverride> layers) =>
        string.Join('|', layers.Select(layer =>
            string.Join('/', layer.Path.Select(step => step.Name + "#" + step.Occurrence.ToString(CultureInfo.InvariantCulture))) + "=" + (layer.Visible ? "1" : "0")));

    private static bool IsProcessBlack(ResolvedColor color) => color.Space switch
    {
        ColorSpaceKind.Cmyk => color.Components is [var c, var m, var y, var k] && c < 1e-6 && m < 1e-6 && y < 1e-6 && k > 1 - 1e-6,
        ColorSpaceKind.Gray => color.Components is [var g] && g < 1e-6,
        _ => color.Components.All(value => value < 1e-6),
    };

    private static string ColorKey(ResolvedColor color) =>
        color.Space + ":" + string.Join(',', color.Components.Select(value => value.ToString("R", CultureInfo.InvariantCulture)));

    /// <summary>
    /// <c>[/Indexed base 255 &lt;table&gt;]</c> mapping grey level g (0 = black) to the colour at (255 - g) / 255 of its
    /// strength: ink scaled in CMYK, a mix with white in RGB and grey.
    /// </summary>
    private static string Colorized(ResolvedColor color)
    {
        var (space, components) = color.Space switch
        {
            ColorSpaceKind.Cmyk => ("/DeviceCMYK", 4),
            ColorSpaceKind.Rgb => ("/DeviceRGB", 3),
            _ => ("/DeviceGray", 1),
        };
        var table = new StringBuilder("<");
        for (var level = 0; level < 256; level++)
        {
            var strength = (255 - level) / 255.0;
            for (var c = 0; c < components; c++)
            {
                var value = c < color.Components.Count ? color.Components[c] : 0;
                var mixed = color.Space == ColorSpaceKind.Cmyk ? value * strength : 1 - (strength * (1 - value));
                table.Append(((int)Math.Round(Math.Clamp(mixed, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return $"[/Indexed {space} 255 {table.Append('>')}]";
    }

    /// <summary>Any supported image decoded (for colouring a greyscale JPEG or PNG, which are otherwise not decoded).</summary>
    private static DecodedImage DecodeAny(byte[] buffer, int length)
    {
        var data = buffer.AsSpan(0, length);
        if (IsDecodedFormat(data))
        {
            return DecodeFormat(data);
        }
        RasterImage raster;
        if (PngCodec.IsPng(data))
        {
            raster = PngCodec.Decode(data);
        }
        else if (length > 3 && data[0] == 0xFF && data[1] == 0xD8)
        {
            raster = JpegDecoder.Decode(buffer, length, 8);
        }
        else
        {
            throw new InvalidDataException("Unsupported image.");
        }
        if (raster.Channels is not (1 or 2))
        {
            return new DecodedImage(raster.Width, raster.Height, ImageColor.Rgb, []);
        }
        if (raster.Channels == 1)
        {
            return new DecodedImage(raster.Width, raster.Height, ImageColor.Gray, raster.Pixels);
        }
        var count = raster.Width * raster.Height;
        var (gray, alpha) = (new byte[count], new byte[count]);
        for (var i = 0; i < count; i++)
        {
            gray[i] = raster.Pixels[2 * i];
            alpha[i] = raster.Pixels[(2 * i) + 1];
        }
        return new DecodedImage(raster.Width, raster.Height, ImageColor.Gray, gray, alpha);
    }
}
