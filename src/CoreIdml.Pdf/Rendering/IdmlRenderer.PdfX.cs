using System.Text;
using CoreIdml.Pdf.Writing;

namespace CoreIdml.Pdf.Rendering;

/// <summary>Checks the PDF/X options before anything is written (<see cref="PdfExportOptions.PdfX"/>).</summary>
internal sealed partial class IdmlRenderer
{
    /// <summary>
    /// The PDF/X setup of this export, or null for an ordinary PDF. Throws <see cref="ArgumentException"/> when the
    /// output profile is missing or not a CMYK ICC profile, or the RGB profile given is not an RGB one (without one,
    /// PDF/X-4 tags RGB content with the built-in sRGB profile).
    /// </summary>
    private PdfXSetup? PdfXSetup()
    {
        if (options.PdfX == PdfXStandard.None)
        {
            return null;
        }
        var name = options.PdfX == PdfXStandard.PdfX4 ? "PDF/X-4" : "PDF/X-1a:2001";
        var output = Profile(options.OutputProfile, options.OutputProfilePath, "outputProfile")
            ?? throw new ArgumentException($"{name} needs the output intent's ICC profile (OutputProfile or OutputProfilePath; JSON outputProfile): the CMYK profile of the printing condition, from the printer or the ICC registry. CoreIdml bundles none.");
        if (IccSpace(output) != "CMYK")
        {
            throw new ArgumentException($"{name}: the output profile must be a CMYK ICC profile; this one is {IccSpace(output) ?? "not an ICC profile"}.");
        }
        var rgb = Profile(options.RgbProfile, options.RgbProfilePath, "rgbProfile");
        if (rgb is not null && IccSpace(rgb) != "RGB")
        {
            throw new ArgumentException($"{name}: the RGB profile must be an RGB ICC profile; this one is {IccSpace(rgb) ?? "not an ICC profile"}.");
        }
        var condition = options.OutputCondition is { Length: > 0 } given ? given : IccDescription(output) ?? "Custom";
        var identifier = options.OutputConditionIdentifier is { Length: > 0 } id ? id : condition;
        var title = options.Title is { Length: > 0 } t ? t
            : options.DocumentPath is { Length: > 0 } path ? Path.GetFileName(path)
            : "Untitled";
        return new PdfXSetup(options.PdfX, output, condition, identifier, rgb, title, DateTimeOffset.Now);
    }

    private static byte[]? Profile(byte[]? data, string? path, string option)
    {
        if (data is { Length: > 0 })
        {
            return data;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"The {option} ICC profile {path} cannot be read: {exception.Message}", exception);
        }
    }

    /// <summary>The data colour space of an ICC profile ("CMYK", "RGB", "GRAY", ...), or null when it is not one.</summary>
    internal static string? IccSpace(byte[] profile) =>
        profile.Length >= 132 && profile.AsSpan(36, 4).SequenceEqual("acsp"u8)
            ? Encoding.ASCII.GetString(profile, 16, 4).Trim()
            : null;

    /// <summary>The profile's description ('desc' tag: ICC v2 text description or v4 multi-localized), or null.</summary>
    internal static string? IccDescription(byte[] profile)
    {
        if (IccSpace(profile) is null)
        {
            return null;
        }
        static int Int(byte[] data, int at) => at + 4 <= data.Length ? (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3] : -1;
        var count = Int(profile, 128);
        for (var i = 0; i < count && 144 + (12 * i) <= profile.Length; i++)
        {
            var entry = 132 + (12 * i);
            if (!profile.AsSpan(entry, 4).SequenceEqual("desc"u8))
            {
                continue;
            }
            var offset = Int(profile, entry + 4);
            var length = Int(profile, entry + 8);
            if (offset < 0 || length < 12 || offset + length > profile.Length)
            {
                return null;
            }
            var type = profile.AsSpan(offset, 4);
            if (type.SequenceEqual("desc"u8))
            {
                var size = Int(profile, offset + 8);
                return size > 1 && offset + 12 + size <= profile.Length ? Encoding.ASCII.GetString(profile, offset + 12, size).TrimEnd('\0') : null;
            }
            if (type.SequenceEqual("mluc"u8) && Int(profile, offset + 8) > 0)
            {
                var size = Int(profile, offset + 20);
                var at = offset + Int(profile, offset + 24);
                return size > 0 && at >= offset && at + size <= profile.Length ? Encoding.BigEndianUnicode.GetString(profile, at, size).TrimEnd('\0') : null;
            }
        }
        return null;
    }
}
