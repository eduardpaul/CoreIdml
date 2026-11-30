namespace CoreIdml.Pdf;

/// <summary>Where fonts come from and what replaces a font that is not installed.</summary>
public sealed class PdfFontOptions
{
    /// <summary>Directories searched (recursively) for .ttf, .otf, .ttc and .otc files, before the system fonts.</summary>
    public IList<string> FontDirectories { get; } = [];

    /// <summary>
    /// Font sources searched first, in order: user fonts in app storage, fonts loaded from streams or bytes
    /// (<see cref="MemoryFontSource"/>), an optional free-font set. See <see cref="AddFont(string, byte[])"/>.
    /// </summary>
    public IList<IFontSource> Sources { get; } = [];

    /// <summary>Adds one font file held in memory.</summary>
    public PdfFontOptions AddFont(string name, byte[] data)
    {
        var memory = Sources.OfType<MemoryFontSource>().FirstOrDefault();
        if (memory is null)
        {
            memory = new MemoryFontSource();
            Sources.Add(memory);
        }
        memory.Add(name, data);
        return this;
    }

    /// <summary>Adds a folder of font files (also usable at runtime for app storage on Android and iOS).</summary>
    public PdfFontOptions AddDirectory(string directory)
    {
        Sources.Add(new DirectoryFontSource(directory));
        return this;
    }

    /// <summary>Also search the platform's font folders (Linux, Android, macOS, iOS, Windows). Turn off for reproducible output.</summary>
    public bool UseSystemFonts { get; set; } = true;

    /// <summary>
    /// Family replacements tried when a family is not found, e.g. <c>["Minion Pro"] = "Liberation Serif"</c>.
    /// Keys are compared ignoring case and spaces.
    /// </summary>
    public IDictionary<string, string> Substitutions { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Families tried, in order, for a missing family (after <see cref="Substitutions"/>) and for characters the
    /// chosen font lacks. When empty, a built-in list of common serif/sans/mono families is used, chosen by the
    /// requested family's name. The last resort is the PDF standard fonts (Times, Helvetica, Courier; not embedded).
    /// </summary>
    public IList<string> FallbackFamilies { get; } = [];
}

/// <summary>Options for <see cref="IdmlPdf.Export(IdmlDocument, Stream, PdfExportOptions?)"/>.</summary>
public sealed class PdfExportOptions
{
    /// <summary>1-based page numbers to export (document order); null exports every page.</summary>
    public IReadOnlyList<int>? Pages { get; set; }

    public PdfFontOptions Fonts { get; set; } = new();

    /// <summary>
    /// Folders searched for linked images whose link path does not exist (by file name), e.g. the IDML's
    /// <c>Links</c> folder. The folder of <see cref="DocumentPath"/> and its <c>Links</c> subfolder are always searched.
    /// </summary>
    public IList<string> LinkDirectories { get; } = [];

    /// <summary>
    /// Explicit link replacements: key = a link URI or just its file name ("photo.jpg", compared ignoring case after
    /// URL-decoding), value = local file to use. Checked before the link's own path and <see cref="LinkDirectories"/>.
    /// </summary>
    public IDictionary<string, string> LinkRemap { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Path of the IDML file, used to resolve relative links. Optional.</summary>
    public string? DocumentPath { get; set; }

    /// <summary>Draw a grey crossed box where a linked image cannot be found (InDesign would use its stored preview).</summary>
    public bool MarkMissingImages { get; set; }

    /// <summary>Paint master page items.</summary>
    public bool IncludeMasterItems { get; set; } = true;

    /// <summary>
    /// Include the document's bleed (InDesign's Use Document Bleed Settings): each page is the trim size plus the bleed
    /// on every side (MediaBox and BleedBox), the trim size is the TrimBox, and items running off the page are drawn
    /// into the bleed. Off (the default), pages are the trim size and items are cut at the trim.
    /// </summary>
    public bool IncludeBleed { get; set; }

    /// <summary>
    /// Printer's marks (InDesign's Marks and Bleed: All Printer's Marks is <see cref="PrinterMarks.All"/>), drawn outside
    /// the trim in Registration (every separation) on a page enlarged to hold them, as InDesign writes them: crop marks,
    /// bleed marks at the edge of the bleed (<see cref="IncludeBleed"/>), registration targets, colour bars (a tint ramp
    /// and process colours) and the page information line (document name, page, date and time). InDesign sets that line
    /// in Minion Pro; this sets it in an embeddable serif font: the font substituted for Minion Pro, the fallback
    /// families, else Liberation Serif or another font of the built-in serif list. Default none.
    /// </summary>
    public PrinterMarks PrinterMarks { get; set; }

    /// <summary>Weight of the printer's marks in points (InDesign's Weight; default 0.25).</summary>
    public double MarkWeight { get; set; } = 0.25;

    /// <summary>Distance of the crop marks and colour bars from the trim, in points (InDesign's Offset; default 6).</summary>
    public double MarkOffset { get; set; } = 6;

    /// <summary>
    /// Export as PDF/X (InDesign's [PDF/X-4:2008] or [PDF/X-1a:2001] preset): an output intent with
    /// <see cref="OutputProfile"/>, the PDF/X version in the Info dictionary and XMP metadata, a file identifier, TrimBox
    /// and BleedBox on every page, every font embedded, no link annotations. Needs a CMYK output profile from the caller
    /// (none is bundled). PDF/X-4 keeps transparency, spot, Lab and CMYK colour, and tags RGB colour and images with
    /// <see cref="RgbProfile"/>, or with an sRGB profile CoreIdml builds from the published standard when none is given. PDF/X-1a:2001 refuses (with the reason) documents that need
    /// transparency flattening or RGB or Lab conversion, which InDesign does and CoreIdml does not. Default none.
    /// </summary>
    public PdfXStandard PdfX { get; set; }

    /// <summary>
    /// The CMYK ICC profile of the printing condition, embedded as the PDF/X output intent (for example the printer's,
    /// or a characterization from the ICC registry). Or <see cref="OutputProfilePath"/>.
    /// </summary>
    public byte[]? OutputProfile { get; set; }

    /// <summary>Path of the output intent's ICC profile (see <see cref="OutputProfile"/>).</summary>
    public string? OutputProfilePath { get; set; }

    /// <summary>
    /// The printing condition's name, written as the output intent's <c>/Info</c> ("U.S. Web Coated (SWOP) v2"); default
    /// the profile's description.
    /// </summary>
    public string? OutputCondition { get; set; }

    /// <summary>
    /// The printing condition's identifier, registered at the ICC when it is a standard one ("CGATS TR 001", "FOGRA39");
    /// default <see cref="OutputCondition"/>.
    /// </summary>
    public string? OutputConditionIdentifier { get; set; }

    /// <summary>
    /// For PDF/X-4: the RGB ICC profile RGB colours and images are tagged with (InDesign tags them with the document's
    /// RGB profile, usually sRGB). Default: a built-in sRGB profile (IEC 61966-2-1, generated by CoreIdml). Or
    /// <see cref="RgbProfilePath"/>.
    /// </summary>
    public byte[]? RgbProfile { get; set; }

    /// <summary>Path of the RGB ICC profile (see <see cref="RgbProfile"/>).</summary>
    public string? RgbProfilePath { get; set; }

    /// <summary>
    /// Write the document's hyperlinks and cross-references as link annotations (InDesign's Include Hyperlinks), going
    /// to URLs, pages and text anchors. On by default, as in InDesign's presets for print and interactive PDFs.
    /// </summary>
    public bool IncludeHyperlinks { get; set; } = true;

    /// <summary>Write the document's bookmarks as the PDF outline (InDesign's Include Bookmarks). On by default.</summary>
    public bool IncludeBookmarks { get; set; } = true;

    /// <summary>Compress page content streams (turn off to inspect the PDF by hand).</summary>
    public bool CompressContent { get; set; } = true;

    /// <summary>Document title written to the PDF metadata.</summary>
    public string? Title { get; set; }

    /// <summary>
    /// Called after each page with (pages done, pages in total); return false to cancel. A cancelled export throws
    /// <see cref="OperationCanceledException"/> and the output is incomplete.
    /// </summary>
    public Func<int, int, bool>? Progress { get; set; }

    /// <summary>Cancels the export between pages (<see cref="OperationCanceledException"/>).</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>
    /// Opt-in size cap for placed images: an image whose resolution at its largest placement is more than 10% above
    /// this many pixels per inch is downsampled to it (JPEGs re-encoded at <see cref="JpegQuality"/>, PNGs kept
    /// lossless). Null (the default) embeds every image as it is. CMYK JPEGs are always kept as they are.
    /// </summary>
    public double? MaxImageDpi { get; set; }

    /// <summary>JPEG quality (1-100) for images re-encoded by <see cref="MaxImageDpi"/>. Default 85.</summary>
    public int JpegQuality { get; set; } = 85;
}

/// <summary>The PDF/X standard of an export (<see cref="PdfExportOptions.PdfX"/>).</summary>
public enum PdfXStandard
{
    None,

    /// <summary>PDF/X-4 (PDF 1.6): transparency and ICC-tagged colour kept.</summary>
    PdfX4,

    /// <summary>PDF/X-1a:2001 (PDF 1.3): CMYK and spot colour only, no transparency.</summary>
    PdfX1a2001,
}

/// <summary>Printer's marks of a PDF export (<see cref="PdfExportOptions.PrinterMarks"/>).</summary>
[Flags]
public enum PrinterMarks
{
    None = 0,

    /// <summary>Crop marks: short lines on the trim lines, outside each corner.</summary>
    Crop = 1,

    /// <summary>Bleed marks: short lines on the bleed's edges, outside each corner.</summary>
    Bleed = 2,

    /// <summary>Registration targets centred on each side of the page.</summary>
    Registration = 4,

    /// <summary>Colour bars above the page: a tint ramp of Registration and the process colours.</summary>
    ColorBars = 8,

    /// <summary>Document name, page, date and time below the page.</summary>
    PageInformation = 16,

    /// <summary>Every mark (InDesign's All Printer's Marks).</summary>
    All = Crop | Bleed | Registration | ColorBars | PageInformation,
}

/// <summary>Options for <see cref="IdmlPdf.Import(Stream, PdfImportOptions?)"/>.</summary>
public sealed class PdfImportOptions
{
    /// <summary>1-based page numbers to import; null imports every page.</summary>
    public IReadOnlyList<int>? Pages { get; set; }

    /// <summary>
    /// Folder where extracted images are written (IDML links images, it cannot embed them). When null, images are
    /// skipped and reported in <see cref="PdfImportResult.Warnings"/>.
    /// </summary>
    public string? ImageDirectory { get; set; }

    /// <summary>Keep the PDF's line breaks as forced line breaks instead of joining lines into flowing paragraphs.</summary>
    public bool PreserveLineBreaks { get; set; }

    /// <summary>Import filled and stroked rectangles and straight lines as shapes.</summary>
    public bool ImportShapes { get; set; } = true;

    /// <summary>Lines whose gap is larger than this many times the line's leading start a new text frame.</summary>
    public double BlockGapFactor { get; set; } = 1.6;

    /// <summary>Optional: font sources to check the rebuilt document's fonts against (see <see cref="ImportedFont.Available"/>).</summary>
    public PdfFontOptions? Fonts { get; set; }

    /// <summary>Extra space added around each text frame (points), so the same text fits again in InDesign.</summary>
    public double FramePadding { get; set; } = 2;

    /// <summary>Called after each page with (pages done, pages in total); return false to cancel (<see cref="OperationCanceledException"/>).</summary>
    public Func<int, int, bool>? Progress { get; set; }

    /// <summary>Cancels the import between pages (<see cref="OperationCanceledException"/>).</summary>
    public CancellationToken CancellationToken { get; set; }
}
