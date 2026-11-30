using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Rendering;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Optical Margin Alignment (<c>StoryPreference@OpticalMarginAlignment</c>, <c>OpticalMarginSize</c>), measured in
/// 08-para-optical-margin: Liberation Serif 14/18, hyphenation off, glyph origins in reference.pdf relative to the
/// column's inner edge.
/// </summary>
public sealed class OpticalMarginTests
{
    private const string Text =
        "“My dear Mr. Bennet,” said his lady to him one day, “have you heard that Netherfield Park is let at last?” "
        + "“You want to tell me, and I have no objection to hearing it.” “Why, my dear, you must know, Mrs. Long says that "
        + "Netherfield is taken by a young man of large fortune from the north of England; that he came down on Monday in a "
        + "chaise and four to see the place.” “What is his name?” “Bingley.” “Is he married or single?” “Oh! Single, my dear, "
        + "to be sure! A single man of large fortune.”";

    /// <summary>The sample's paragraph in a column <paramref name="width"/> wide, with Optical Margin Alignment at <paramref name="size"/> (null: off).</summary>
    private static List<LineInfo> Lines(double width, Justification justification, double? size, Action<ParagraphStyle>? change = null)
    {
        using var document = IdmlDocument.Create(new DocumentOptions { PageSize = PageSizes.A4 });
        var style = document.Styles.AddParagraphStyle("Om", new ParagraphFormat
        {
            FontFamily = "Liberation Serif", PointSize = 14, Leading = 18, Justification = justification, Hyphenation = false, Language = Languages.EnglishUs,
        });
        change?.Invoke(style);
        var frame = document.Pages[0].AddText(new Rect(100, 100, width, 600), Text, style);
        var preference = frame.Story.Element.Element("StoryPreference");
        if (preference is null)
        {
            preference = new System.Xml.Linq.XElement("StoryPreference");
            frame.Story.Element.AddFirst(preference);
        }
        preference.SetAttributeValue("OpticalMarginAlignment", size is null ? "false" : "true");
        preference.SetAttributeValue("OpticalMarginSize", (size ?? 12).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new IdmlRenderer(document, TestSupport.ExportOptions()).LayoutStory(frame.Story).Lines;
    }

    // p2's right frame (justified, size 14, a 229.75 pt column): InDesign's lines, and where each starts and its last
    // glyph ends relative to the column's edges (reference.pdf; the ends of lines whose last character was measured).
    private static readonly (string Text, double Start, double? End)[] Justified =
    [
        ("“My dear Mr. Bennet,” said his lady to him", -3.706, -0.557),
        ("one day, “have you heard that Netherfield", 0.550, -0.599),
        ("Park is let at last?” “You want to tell", 0.032, -0.149),
        ("me, and I have no objection to hearing", 0.473, -0.156),
        ("it.” “Why, my dear, you must know, Mrs.", 0.312, 2.159),
        ("Long says that Netherfield is taken by", 0.032, 0.312),
        ("a young man of large fortune from the", 0.424, -0.457),
        ("north of England; that he came down on", 0.445, -0.562),
        ("Monday in a chaise and four to see the", 0.032, -0.457),
        ("place.” “What is his name?” “Bingley.”", 0.536, 3.711),
        ("“Is he married or single?” “Oh! Single,", -3.706, 2.440),
        ("my dear, to be sure! A single man of large", 0.473, -0.457),
        ("fortune.”", 0.172, null),
    ];

    [Fact]
    public void Justified_lines_hang_their_punctuation_and_break_as_InDesign_breaks_them()
    {
        var lines = Lines(229.75, Justification.LeftJustified, 14);

        Assert.Equal(Justified.Select(line => line.Text), lines.Select(line => line.Text.TrimEnd()));
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            // InDesign writes positions to 0.001 em (0.014 pt).
            Assert.True(Math.Abs(line.TextLeft - line.ColumnLeft - Justified[i].Start) < 0.02, $"line {i + 1} starts at {line.TextLeft - line.ColumnLeft:F3}");
            if (Justified[i].End is { } end)
            {
                var right = line.TextLeft + line.Width - (line.ColumnLeft + line.ColumnWidth);
                Assert.True(Math.Abs(right - end) < 0.02, $"line {i + 1} ends at {right:F3}, InDesign {end}");
            }
        }
    }

    [Theory]
    // p3: the first line's opening quote at sizes 8, 14 and 24 (3.706 pt at 14 also on p1), and the lines starting
    // "said", "that" and "let" (the same breaks at every size, 149.75 pt column, left aligned).
    [InlineData(8, -2.943, 0.291, 0.165, -0.143)]
    [InlineData(14, -3.706, 0.662, 0.634, 0.144)]
    [InlineData(24, -5.232, 0.732, 1.180, 1.306)]
    public void The_overhang_follows_the_size_setting(double size, double quote, double said, double that, double let)
    {
        var lines = Lines(149.75, Justification.Left, size);

        double Start(string text) => lines.First(line => line.Text.StartsWith(text, StringComparison.Ordinal)) is var line ? line.TextLeft - line.ColumnLeft : double.NaN;
        Assert.Equal("“My dear Mr. Bennet,”", lines[0].Text.TrimEnd());
        Assert.Equal(quote, Start("“My dear"), 2);
        // Letters move by amounts measured to 0.014 pt (one InDesign position step), within 0.05 here.
        Assert.True(Math.Abs(Start("said") - said) < 0.05, $"said: {Start("said"):F3}");
        Assert.True(Math.Abs(Start("that") - that) < 0.05, $"that: {Start("that"):F3}");
        Assert.True(Math.Abs(Start("let ") - let) < 0.05, $"let: {Start("let "):F3}");
    }

    [Fact]
    public void Off_ignored_or_centred_text_stays_on_the_edge()
    {
        var off = Lines(229.75, Justification.Left, null);
        var ignored = Lines(229.75, Justification.Left, 14, style => style.Element.SetAttributeValue("IgnoreOpticalMargin", "true"));
        var centred = Lines(229.75, Justification.Center, 14);
        var centredOff = Lines(229.75, Justification.Center, null);

        Assert.All(off, line => Assert.Equal(line.ColumnLeft, line.TextLeft, 6));
        Assert.All(ignored, line => Assert.Equal(line.ColumnLeft, line.TextLeft, 6));
        // From the sample's p3 label (no centred paragraph was exported): centred text is unaffected.
        Assert.Equal(centredOff.Select(line => (line.Text, line.TextLeft)), centred.Select(line => (line.Text, line.TextLeft)));
    }

    [Fact]
    public void The_table_holds_the_measured_amounts()
    {
        // Size 14 (p1 and p2): the left quote, and the right edge's marks; sizes 8 and 24 (p3).
        Assert.Equal(3.706, OpticalMargins.Hang('“', 14).Left, 3);
        Assert.Equal(3.711, OpticalMargins.Hang('”', 14).Right, 3);
        Assert.Equal(2.159, OpticalMargins.Hang('.', 14).Right, 3);
        Assert.Equal(2.440, OpticalMargins.Hang(',', 14).Right, 3);
        Assert.Equal(2.943, OpticalMargins.Hang('“', 8).Left, 3);
        Assert.Equal(5.232, OpticalMargins.Hang('“', 24).Left, 3);
        Assert.Equal(-0.662, OpticalMargins.Hang('s', 14).Left, 3);
        // The documented rule, not a measurement: shares of the size linear between the sizes measured, the nearest beyond.
        Assert.Equal(((2.943 / 8) + (3.706 / 14)) / 2 * 11, OpticalMargins.Hang('“', 11).Left, 3);
        Assert.Equal(5.232 / 24 * 36, OpticalMargins.Hang('“', 36).Left, 3);
        Assert.Equal((0, 0), OpticalMargins.Hang(' ', 14));
    }
}
