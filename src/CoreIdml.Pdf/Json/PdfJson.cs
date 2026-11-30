using System.Text.Json;
using System.Text.Json.Serialization;
using CoreIdml.Pdf.Fonts;

namespace CoreIdml.Pdf.Json;

/// <summary>Export options as JSON (C ABI, Dart, CLI). Lengths in points.</summary>
public sealed class PdfExportOptionsSpec
{
    public List<int>? Pages { get; set; }

    public List<string>? FontDirectories { get; set; }

    public bool? UseSystemFonts { get; set; }

    /// <summary>Family replacements, e.g. {"Minion Pro": "Liberation Serif"}.</summary>
    public Dictionary<string, string>? Substitutions { get; set; }

    public List<string>? FallbackFamilies { get; set; }

    public List<string>? LinkDirectories { get; set; }

    /// <summary>File name (or link URI) → local file.</summary>
    public Dictionary<string, string>? LinkRemap { get; set; }

    public string? DocumentPath { get; set; }

    public bool? MarkMissingImages { get; set; }

    public bool? IncludeMasterItems { get; set; }

    /// <summary>Pages with the document's bleed around the trim (TrimBox); default false, trim-size pages.</summary>
    public bool? IncludeBleed { get; set; }

    /// <summary>
    /// Printer's marks: any of "crop", "bleed", "registration", "colorBars", "pageInformation", or "all"; default none.
    /// </summary>
    public List<string>? PrinterMarks { get; set; }

    /// <summary>Weight of the printer's marks in points; default 0.25.</summary>
    public double? MarkWeight { get; set; }

    /// <summary>Distance of the crop marks from the trim in points; default 6.</summary>
    public double? MarkOffset { get; set; }

    /// <summary>PDF/X: "X-4" or "X-1a" (PDF/X-1a:2001); default none. Needs outputProfile.</summary>
    public string? PdfX { get; set; }

    /// <summary>Path of the CMYK ICC profile of the printing condition (the PDF/X output intent).</summary>
    public string? OutputProfile { get; set; }

    /// <summary>The output profile's bytes in base64, instead of a path (WebAssembly, apps without files).</summary>
    public string? OutputProfileBase64 { get; set; }

    /// <summary>The printing condition's name (output intent /Info); default the profile's description.</summary>
    public string? OutputCondition { get; set; }

    /// <summary>The printing condition's registered identifier ("CGATS TR 001", "FOGRA39"); default outputCondition.</summary>
    public string? OutputConditionIdentifier { get; set; }

    /// <summary>PDF/X-4: path of the RGB ICC profile RGB colours and images are tagged with; default the built-in sRGB.</summary>
    public string? RgbProfile { get; set; }

    /// <summary>The RGB profile's bytes in base64, instead of a path.</summary>
    public string? RgbProfileBase64 { get; set; }

    /// <summary>Link annotations for hyperlinks and cross-references; default true.</summary>
    public bool? IncludeHyperlinks { get; set; }

    /// <summary>The document's bookmarks as the PDF outline; default true.</summary>
    public bool? IncludeBookmarks { get; set; }

    public string? Title { get; set; }

    /// <summary>Downsample placed images above this resolution (pixels per inch at their placed size); null keeps them.</summary>
    public double? MaxImageDpi { get; set; }

    /// <summary>Quality (1-100) of JPEGs re-encoded by maxImageDpi; default 85.</summary>
    public int? JpegQuality { get; set; }
}

/// <summary>Import options as JSON.</summary>
public sealed class PdfImportOptionsSpec
{
    public List<int>? Pages { get; set; }

    public string? ImageDirectory { get; set; }

    public bool? PreserveLineBreaks { get; set; }

    public bool? ImportShapes { get; set; }

    /// <summary>Font folders to check the rebuilt document's fonts against (reported as available or missing).</summary>
    public List<string>? FontDirectories { get; set; }

    public bool? UseSystemFonts { get; set; }
}

public sealed class FontSubstitutionSpec
{
    public string RequestedFamily { get; set; } = string.Empty;

    public string RequestedStyle { get; set; } = string.Empty;

    public string UsedFont { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public bool EmbeddingRestricted { get; set; }

    public List<string> Stories { get; set; } = [];

    public List<string> Pages { get; set; } = [];
}

/// <summary>Export report as JSON: what an app shows as "missing fonts / missing links".</summary>
public sealed class PdfExportReportSpec
{
    public int PageCount { get; set; }

    public List<FontSubstitutionSpec> MissingFonts { get; set; } = [];

    public List<string> MissingImages { get; set; } = [];

    public List<string> OversetStories { get; set; } = [];

    public List<string> Warnings { get; set; } = [];
}

public sealed class ImportedFontSpec
{
    public string Family { get; set; } = string.Empty;

    public string Style { get; set; } = string.Empty;

    public string PdfFontName { get; set; } = string.Empty;

    public List<int> Pages { get; set; } = [];

    public bool? Available { get; set; }
}

public sealed class PdfImportReportSpec
{
    public int TextFrames { get; set; }

    public int ImageFrames { get; set; }

    public int Shapes { get; set; }

    public List<string> Images { get; set; } = [];

    public List<ImportedFontSpec> Fonts { get; set; } = [];

    public List<string> Warnings { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(PdfExportOptionsSpec))]
[JsonSerializable(typeof(PdfImportOptionsSpec))]
[JsonSerializable(typeof(PdfExportReportSpec))]
[JsonSerializable(typeof(PdfImportReportSpec))]
internal sealed partial class PdfJsonContext : JsonSerializerContext;

/// <summary>JSON bridge for the C ABI, Dart and the CLI (source-generated, Native AOT safe).</summary>
public static class PdfJson
{
    private static readonly PdfJsonContext Output = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static PdfExportOptions ParseExportOptions(string? json)
    {
        var spec = string.IsNullOrWhiteSpace(json) ? new PdfExportOptionsSpec() : JsonSerializer.Deserialize(json, PdfJsonContext.Default.PdfExportOptionsSpec) ?? new PdfExportOptionsSpec();
        var options = new PdfExportOptions
        {
            Pages = spec.Pages,
            DocumentPath = spec.DocumentPath,
            MarkMissingImages = spec.MarkMissingImages ?? false,
            IncludeMasterItems = spec.IncludeMasterItems ?? true,
            IncludeBleed = spec.IncludeBleed ?? false,
            IncludeHyperlinks = spec.IncludeHyperlinks ?? true,
            IncludeBookmarks = spec.IncludeBookmarks ?? true,
            Title = spec.Title,
            MaxImageDpi = spec.MaxImageDpi is > 0 ? spec.MaxImageDpi : null,
            JpegQuality = Math.Clamp(spec.JpegQuality ?? 85, 1, 100),
            PrinterMarks = ParsePrinterMarks(spec.PrinterMarks),
            MarkWeight = spec.MarkWeight is > 0 ? spec.MarkWeight.Value : 0.25,
            MarkOffset = spec.MarkOffset is >= 0 ? spec.MarkOffset.Value : 6,
            PdfX = ParsePdfX(spec.PdfX),
            OutputProfilePath = spec.OutputProfile,
            OutputProfile = spec.OutputProfileBase64 is { Length: > 0 } outputProfile ? Convert.FromBase64String(outputProfile) : null,
            OutputCondition = spec.OutputCondition,
            OutputConditionIdentifier = spec.OutputConditionIdentifier,
            RgbProfilePath = spec.RgbProfile,
            RgbProfile = spec.RgbProfileBase64 is { Length: > 0 } rgbProfile ? Convert.FromBase64String(rgbProfile) : null,
        };
        options.Fonts.UseSystemFonts = spec.UseSystemFonts ?? true;
        foreach (var directory in spec.FontDirectories ?? [])
        {
            options.Fonts.FontDirectories.Add(directory);
        }
        foreach (var (from, to) in spec.Substitutions ?? [])
        {
            options.Fonts.Substitutions[from] = to;
        }
        foreach (var family in spec.FallbackFamilies ?? [])
        {
            options.Fonts.FallbackFamilies.Add(family);
        }
        foreach (var directory in spec.LinkDirectories ?? [])
        {
            options.LinkDirectories.Add(directory);
        }
        foreach (var (from, to) in spec.LinkRemap ?? [])
        {
            options.LinkRemap[from] = to;
        }
        return options;
    }

    /// <summary>
    /// Printer's marks from their names ("crop", "bleed", "registration", "colorBars", "pageInformation", "all"; case
    /// and dashes ignored).
    /// </summary>
    public static PrinterMarks ParsePrinterMarks(IEnumerable<string>? names)
    {
        var marks = PrinterMarks.None;
        foreach (var name in names ?? [])
        {
            marks |= name.Replace("-", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant() switch
            {
                "crop" or "cropmarks" => PrinterMarks.Crop,
                "bleed" or "bleedmarks" => PrinterMarks.Bleed,
                "registration" or "registrationmarks" => PrinterMarks.Registration,
                "colorbars" or "colourbars" => PrinterMarks.ColorBars,
                "pageinformation" or "pageinfo" => PrinterMarks.PageInformation,
                "all" => PrinterMarks.All,
                "none" or "" => PrinterMarks.None,
                _ => throw new ArgumentException($"Unknown printer's mark '{name}'. Use crop, bleed, registration, colorBars, pageInformation or all."),
            };
        }
        return marks;
    }

    /// <summary>A PDF/X standard from its name: "X-4" (or "PDF/X-4"), "X-1a" (or "PDF/X-1a:2001"), "none".</summary>
    public static PdfXStandard ParsePdfX(string? name) =>
        (name ?? string.Empty).Replace("PDF/", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(":2001", string.Empty, StringComparison.Ordinal).Replace(":2008", string.Empty, StringComparison.Ordinal).Replace(":2010", string.Empty, StringComparison.Ordinal)
            .Trim().ToLowerInvariant() switch
        {
            "" or "none" => PdfXStandard.None,
            "x4" or "pdfx4" => PdfXStandard.PdfX4,
            "x1a" or "pdfx1a" => PdfXStandard.PdfX1a2001,
            _ => throw new ArgumentException($"Unknown PDF/X standard '{name}'. Use X-4 or X-1a."),
        };

    public static PdfImportOptions ParseImportOptions(string? json)
    {
        var spec = string.IsNullOrWhiteSpace(json) ? new PdfImportOptionsSpec() : JsonSerializer.Deserialize(json, PdfJsonContext.Default.PdfImportOptionsSpec) ?? new PdfImportOptionsSpec();
        var options = new PdfImportOptions
        {
            Pages = spec.Pages,
            ImageDirectory = spec.ImageDirectory,
            PreserveLineBreaks = spec.PreserveLineBreaks ?? false,
            ImportShapes = spec.ImportShapes ?? true,
        };
        if (spec.FontDirectories is { Count: > 0 } || spec.UseSystemFonts == true)
        {
            options.Fonts = new PdfFontOptions { UseSystemFonts = spec.UseSystemFonts ?? false };
            foreach (var directory in spec.FontDirectories ?? [])
            {
                options.Fonts.FontDirectories.Add(directory);
            }
        }
        return options;
    }

    public static string ToJson(PdfExportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var spec = new PdfExportReportSpec
        {
            PageCount = result.PageCount,
            MissingFonts = result.FontSubstitutions.Select(Spec).ToList(),
            MissingImages = result.MissingImages.ToList(),
            OversetStories = result.OversetStories.ToList(),
            Warnings = result.Warnings.ToList(),
        };
        return JsonSerializer.Serialize(spec, Output.PdfExportReportSpec);
    }

    public static string ToJson(PdfImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var spec = new PdfImportReportSpec
        {
            TextFrames = result.TextFrames,
            ImageFrames = result.ImageFrames,
            Shapes = result.Shapes,
            Images = result.Images.ToList(),
            Fonts = result.Fonts.Select(f => new ImportedFontSpec { Family = f.Family, Style = f.Style, PdfFontName = f.PdfFontName, Pages = f.Pages.ToList(), Available = f.Available }).ToList(),
            Warnings = result.Warnings.ToList(),
        };
        return JsonSerializer.Serialize(spec, Output.PdfImportReportSpec);
    }

    private static FontSubstitutionSpec Spec(FontSubstitution s) => new()
    {
        RequestedFamily = s.RequestedFamily,
        RequestedStyle = s.RequestedStyle,
        UsedFont = s.UsedFont,
        Reason = s.Reason,
        EmbeddingRestricted = s.EmbeddingRestricted,
        Stories = s.Stories.ToList(),
        Pages = s.Pages.ToList(),
    };
}
