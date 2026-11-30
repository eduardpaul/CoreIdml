using System.Globalization;
using System.Text;
using static CoreIdml.Pdf.Writing.PdfObjectWriter;

namespace CoreIdml.Pdf.Writing;

/// <summary>A link annotation as InDesign writes one (11-long-links-bookmarks).</summary>
/// <param name="Rect">Where it is, in PDF page space.</param>
/// <param name="Uri">The URI it opens (a URL link), or null.</param>
/// <param name="Destination">The named destination it goes to, when <paramref name="Uri"/> is null.</param>
/// <param name="Visible">Visible Rectangle: a border of <paramref name="Width"/> points in <paramref name="Color"/>.</param>
/// <param name="Width">The border width in points (1, 2 or 3).</param>
/// <param name="Color">The border colour, RGB from 0 to 1.</param>
/// <param name="Highlight">The PDF highlight mode: <c>N</c> none, <c>I</c> invert, <c>O</c> outline, <c>P</c> inset.</param>
/// <param name="Dashed">A dashed border rather than a solid one.</param>
internal sealed record PdfLink(Rect Rect, string? Uri, string? Destination, bool Visible, double Width, double[]? Color, string Highlight, bool Dashed);

/// <summary>A bookmark: its title, the named destination it goes to, and the bookmarks nested under it.</summary>
internal sealed record PdfOutlineItem(string Title, string Destination, IReadOnlyList<PdfOutlineItem> Children);

internal sealed partial class PdfDocumentBuilder
{
    // Named destinations: name → (page index, view such as "/XYZ 35 708 null" or "/Fit").
    private readonly Dictionary<string, (int Page, string View)> destinations = new(StringComparer.Ordinal);
    private IReadOnlyList<PdfOutlineItem> outline = [];
    // Links to named destinations, written at the end: their destination may be on a later page, or on a page left out
    // of the export (a page range), which only the last page settles. Object number, dictionary so far, destination.
    private readonly List<(int Number, string Body, string Destination)> pendingLinks = [];

    /// <summary>
    /// Adds a named destination on page <paramref name="pageIndex"/> (0-based, in the order pages are added) with
    /// <paramref name="view"/> (the destination array after the page: <c>/XYZ left top null</c>, <c>/Fit</c>, ...). The
    /// first definition of a name wins.
    /// </summary>
    public void AddDestination(string name, int pageIndex, string view) => destinations.TryAdd(name, (pageIndex, view));

    public bool HasDestination(string name) => destinations.ContainsKey(name);

    /// <summary>The document's bookmarks (the PDF outline), top level first.</summary>
    public void SetOutline(IReadOnlyList<PdfOutlineItem> items) => outline = items;

    /// <summary>
    /// The page's <c>/Annots</c> entry for <paramref name="links"/>, writing an annotation object for each. As InDesign
    /// 20 writes them: an invisible link has a zero-width border (<c>/BS &lt;&lt;/S /S /W 0&gt;&gt; /Border [0 0 0]</c>);
    /// a visible one its colour (<c>/C</c>) and, when not the default 1 pt solid, its width; the highlight unless it is
    /// the default invert. Links to named destinations are written at the end (<see cref="LinkCatalogEntries"/>).
    /// </summary>
    private string Annotations(IReadOnlyList<PdfLink>? links)
    {
        if (links is not { Count: > 0 })
        {
            return string.Empty;
        }
        var numbers = new List<int>();
        foreach (var link in links)
        {
            var number = writer.Reserve();
            var rect = link.Rect;
            var body = new StringBuilder("<</Type /Annot /Subtype /Link /Rect [")
                .Append(CultureInfo.InvariantCulture, $"{Number(rect.Left)} {Number(rect.Top)} {Number(rect.Right)} {Number(rect.Bottom)}]");
            if (!link.Visible)
            {
                body.Append(" /BS <</Type /Border /S /S /W 0>> /Border [0 0 0]");
            }
            else
            {
                if (link.Width != 1 || link.Dashed)
                {
                    body.Append(CultureInfo.InvariantCulture, $" /BS <</Type /Border /S {(link.Dashed ? "/D /D [3]" : "/S")} /W {Number(link.Width)}>> /Border [0 0 {Number(link.Width)}{(link.Dashed ? " [3]" : string.Empty)}]");
                }
                if (link.Color is { Length: 3 } color)
                {
                    body.Append(CultureInfo.InvariantCulture, $" /C [{Number(color[0])} {Number(color[1])} {Number(color[2])}]");
                }
            }
            if (link.Highlight != "I")
            {
                body.Append(" /H /").Append(link.Highlight);
            }
            if (link.Uri is not null)
            {
                body.Append(CultureInfo.InvariantCulture, $" /A <</S /URI /URI {LiteralString(link.Uri)}>>");
                writer.WriteObject(number, body.Append(">>").ToString());
            }
            else
            {
                pendingLinks.Add((number, body.ToString(), link.Destination ?? string.Empty));
            }
            numbers.Add(number);
        }
        return " /Annots [" + string.Join(' ', numbers.Select(Ref)) + "]";
    }

    /// <summary>
    /// The catalog entries for the named destinations (<c>/Names &lt;&lt;/Dests ...&gt;&gt;</c>, one leaf sorted by name, as
    /// InDesign writes it) and the outline, writing their objects.
    /// </summary>
    private string LinkCatalogEntries()
    {
        // A link whose destination was not written (its page left out of the export) keeps its area but goes nowhere,
        // rather than naming a destination the document does not have.
        foreach (var (number, body, name) in pendingLinks)
        {
            var defined = destinations.TryGetValue(name, out var target) && target.Page < pageObjects.Count;
            writer.WriteObject(number, defined ? $"{body} /A <</S /GoTo /D {TextString(name)}>>>>" : body + ">>");
        }
        pendingLinks.Clear();
        var entries = new StringBuilder();
        if (destinations.Count > 0)
        {
            var names = destinations.Select(pair => (Key: TextString(pair.Key), pair.Value))
                .OrderBy(pair => StringBytes(pair.Key), ByteOrder.Instance).ToList();
            var tree = writer.Reserve();
            var array = string.Join(' ', names.Where(pair => pair.Value.Page < pageObjects.Count)
                .Select(pair => $"{pair.Key} [{Ref(pageObjects[pair.Value.Page])} {pair.Value.View}]"));
            writer.WriteObject(tree, $"<</Names [{array}]>>");
            var dictionary = writer.Reserve();
            writer.WriteObject(dictionary, $"<</Dests {Ref(tree)}>>");
            entries.Append(" /Names ").Append(Ref(dictionary));
        }
        if (outline.Count > 0)
        {
            var root = writer.Reserve();
            var (first, last, count) = WriteOutlineItems(outline, root);
            writer.WriteObject(root, $"<</Type /Outlines /First {Ref(first)} /Last {Ref(last)} /Count {count}>>");
            entries.Append(" /Outlines ").Append(Ref(root));
        }
        return entries.ToString();
    }

    /// <summary>
    /// Writes sibling outline items under <paramref name="parent"/>; returns the first and last object and the number of
    /// items shown (every item is open, as in InDesign's PDF: a positive <c>/Count</c>).
    /// </summary>
    private (int First, int Last, int Count) WriteOutlineItems(IReadOnlyList<PdfOutlineItem> items, int parent)
    {
        var numbers = items.Select(_ => writer.Reserve()).ToList();
        var shown = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var body = new StringBuilder($"<</Title {TextString(item.Title)} /Parent {Ref(parent)}");
            if (i > 0)
            {
                body.Append(" /Prev ").Append(Ref(numbers[i - 1]));
            }
            if (i < items.Count - 1)
            {
                body.Append(" /Next ").Append(Ref(numbers[i + 1]));
            }
            if (item.Children.Count > 0)
            {
                var (first, last, count) = WriteOutlineItems(item.Children, numbers[i]);
                body.Append(CultureInfo.InvariantCulture, $" /First {Ref(first)} /Last {Ref(last)} /Count {count}");
                shown += count;
            }
            body.Append(" /A <</S /GoTo /D ").Append(TextString(item.Destination)).Append(">>>>");
            writer.WriteObject(numbers[i], body.ToString());
        }
        return (numbers[0], numbers[^1], shown);
    }

    /// <summary>A literal byte string (a URI is ASCII; other bytes are written as UTF-8 escapes).</summary>
    private static string LiteralString(string value)
    {
        var builder = new StringBuilder("(");
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\')
            {
                builder.Append('\\').Append((char)b);
            }
            else if (b is < 0x20 or > 0x7E)
            {
                builder.Append(CultureInfo.InvariantCulture, $"\\{Convert.ToString(b, 8).PadLeft(3, '0')}");
            }
            else
            {
                builder.Append((char)b);
            }
        }
        return builder.Append(')').ToString();
    }

    /// <summary>The bytes a PDF string written by <see cref="TextString"/> stands for: name trees sort by them.</summary>
    private static byte[] StringBytes(string written)
    {
        if (written.StartsWith('<'))
        {
            return Convert.FromHexString(written[1..^1]);
        }
        var inner = written[1..^1].Replace("\\(", "(", StringComparison.Ordinal).Replace("\\)", ")", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
        return Encoding.Latin1.GetBytes(inner);
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
