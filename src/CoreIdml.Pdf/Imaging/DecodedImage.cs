namespace CoreIdml.Pdf.Imaging;

/// <summary>The colour model of a <see cref="DecodedImage"/>, as it is written to the PDF.</summary>
internal enum ImageColor
{
    /// <summary>One sample per pixel, 0 = black.</summary>
    Gray,

    /// <summary>Three samples per pixel.</summary>
    Rgb,

    /// <summary>Four samples per pixel, 0 = no ink (as TIFF, PSD and PDF's DeviceCMYK store it).</summary>
    Cmyk,

    /// <summary>
    /// One bit per pixel, rows padded to whole bytes, 0 = black (the ink). InDesign draws such an image as a stencil
    /// (<c>/ImageMask</c>) filled with the swatch applied to it: white pixels are transparent.
    /// </summary>
    Bitmap,
}

/// <summary>
/// A decoded TIFF or PSD: 8-bit samples, interleaved, top row first (or packed bits for <see cref="ImageColor.Bitmap"/>),
/// with an optional alpha plane (one byte per pixel, not premultiplied) that becomes the PDF soft mask.
/// </summary>
internal sealed record DecodedImage(int Width, int Height, ImageColor Color, byte[] Pixels, byte[]? Alpha = null)
{
    /// <summary>Largest image the decoders accept (pixels): as PNGs, 2^28.</summary>
    public const long MaxPixels = 1L << 28;

    /// <summary>Something the export should report about this image (drawn, but not as the document asks), if any.</summary>
    public string? Warning { get; init; }

    public int Channels => Color switch
    {
        ImageColor.Rgb => 3,
        ImageColor.Cmyk => 4,
        _ => 1,
    };

    /// <summary>Bytes per row of <see cref="Pixels"/>.</summary>
    public int RowBytes => Color == ImageColor.Bitmap ? (Width + 7) / 8 : Width * Channels;

    /// <summary>The PDF colour space of the samples (a bitmap is a stencil mask and has none).</summary>
    public string PdfColorSpace => Color switch
    {
        ImageColor.Rgb => "/DeviceRGB",
        ImageColor.Cmyk => "/DeviceCMYK",
        _ => "/DeviceGray",
    };

    /// <summary>The image as a <see cref="RasterImage"/> (gray, gray+alpha, RGB or RGBA) for code that reads only those, or null (CMYK, bitmap).</summary>
    public RasterImage? ToRaster()
    {
        if (Color is ImageColor.Cmyk or ImageColor.Bitmap)
        {
            return null;
        }
        if (Alpha is null)
        {
            return new RasterImage(Width, Height, Channels, Pixels);
        }
        var channels = Channels + 1;
        var pixels = new byte[Width * Height * channels];
        for (var i = 0; i < Width * Height; i++)
        {
            Pixels.AsSpan(i * Channels, Channels).CopyTo(pixels.AsSpan(i * channels));
            pixels[(i * channels) + Channels] = Alpha[i];
        }
        return new RasterImage(Width, Height, channels, pixels);
    }

    /// <summary>Checks a size read from a file header before anything is allocated for it.</summary>
    public static void CheckSize(long width, long height, string format)
    {
        if (width <= 0 || height <= 0 || width * height > MaxPixels)
        {
            throw new InvalidDataException($"{format} size {width}x{height} is not supported (at most {MaxPixels} pixels).");
        }
    }
}
