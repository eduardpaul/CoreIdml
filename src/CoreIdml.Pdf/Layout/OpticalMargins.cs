namespace CoreIdml.Pdf.Layout;

/// <summary>
/// Optical Margin Alignment (<c>StoryPreference@OpticalMarginAlignment</c>, <c>OpticalMarginSize</c>): how far the
/// first glyph of a line moves out past the column's left edge, and the last one past its right edge, in points.
/// </summary>
/// <remarks>
/// <para>
/// Measured in 08-para-optical-margin (Liberation Serif 14 pt, sizes 8, 14 and 24), as glyph origins relative to the
/// column's inner edge in reference.pdf: with the option on, every line moves by an amount that depends only on its
/// first character and on the size (within InDesign's 0.001 em rounding, 0.014 pt), and a justified line spreads from
/// there to the right edge moved by its last character. Punctuation hangs: “ by 3.706 pt at size 14, ” 3.711, the
/// period 2.159, the comma 2.440 (about 60 to 70% of the glyph). Letters do not stay on the edge either: most move
/// <em>in</em> a little (s 0.662 pt, t 0.627, o 0.550 at the left; m 0.557, n 0.562 at the right), w and y hang 0.28
/// and 0.31 pt, straight capitals (L, M, N, P) move in 0.032. The amounts are not a fixed share of the size: “ hangs
/// 2.943, 3.706 and 5.232 pt at sizes 8, 14 and 24, and the letters' ink lands on steps of about 0.155 pt, as if
/// InDesign measured each glyph's outline; the table holds what was measured, as shares of the size, at each size
/// measured, and is interpolated between them (the end values hold beyond).
/// </para>
/// <para>
/// From memory, unmeasured: characters the sample does not show at an edge (single quotes, hyphens, dashes, colons,
/// guillemets, brackets, the other letters: lowercase letters take the measured median, capitals and digits stay
/// on the edge or move as L, M, N, P), the right edge of letters other than those listed, other fonts (the amounts come
/// from Liberation Serif's shapes), other font sizes (the amount follows the size setting, not the type).
/// </para>
/// </remarks>
internal static class OpticalMargins
{
    // The sizes the table was measured at.
    private static readonly double[] Sizes = [8, 14, 24];

    // Outward movement as a share of the size: left edge (at sizes 8, 14, 24; NaN where not measured) and right edge
    // (at size 14). Positive hangs out, negative moves in. Origins measured to 0.014 pt; shares rounded to 0.0001.
    private static readonly Dictionary<int, (double[] Left, double Right)> Measured = new()
    {
        ['“'] = ([-2.943 / -8, -3.706 / -14, -5.232 / -24], double.NaN),
        ['”'] = ([double.NaN, double.NaN, double.NaN], 3.711 / 14),
        ['.'] = ([double.NaN, double.NaN, double.NaN], 2.159 / 14),
        [','] = ([double.NaN, double.NaN, double.NaN], 2.440 / 14),
        ['w'] = ([double.NaN, 0.276 / 14, double.NaN], double.NaN),
        ['y'] = ([double.NaN, double.NaN, double.NaN], 0.312 / 14),
        ['L'] = ([double.NaN, -0.032 / 14, double.NaN], double.NaN),
        ['M'] = ([double.NaN, -0.032 / 14, double.NaN], double.NaN),
        ['N'] = ([double.NaN, -0.032 / 14, double.NaN], double.NaN),
        ['P'] = ([double.NaN, -0.032 / 14, double.NaN], double.NaN),
        ['S'] = ([double.NaN, -0.144 / 14, -0.928 / 24], double.NaN),
        ['a'] = ([-0.235 / 8, -0.424 / 14, -0.802 / 24], double.NaN),
        ['b'] = ([-0.137 / 8, double.NaN, double.NaN], double.NaN),
        ['c'] = ([-0.333 / 8, -0.550 / 14, -0.480 / 24], double.NaN),
        ['d'] = ([-0.361 / 8, -0.578 / 14, -0.802 / 24], -0.599 / 14),
        ['e'] = ([double.NaN, double.NaN, double.NaN], -0.457 / 14),
        ['f'] = ([double.NaN, -0.172 / 14, double.NaN], double.NaN),
        ['g'] = ([double.NaN, double.NaN, double.NaN], -0.156 / 14),
        ['h'] = ([-0.165 / 8, double.NaN, double.NaN], double.NaN),
        ['i'] = ([0.129 / 8, -0.312 / 14, -1.306 / 24], double.NaN),
        ['k'] = ([double.NaN, -0.326 / 14, double.NaN], double.NaN),
        ['l'] = ([0.143 / 8, -0.137 / 14, -1.299 / 24], -0.149 / 14),
        ['m'] = ([-0.165 / 8, -0.473 / 14, -1.019 / 24], -0.557 / 14),
        ['n'] = ([-0.137 / 8, -0.445 / 14, -0.991 / 24], -0.562 / 14),
        ['o'] = ([-0.333 / 8, -0.550 / 14, -0.480 / 24], double.NaN),
        ['p'] = ([double.NaN, -0.536 / 14, double.NaN], double.NaN),
        ['s'] = ([-0.291 / 8, -0.662 / 14, -0.725 / 24], double.NaN),
        ['t'] = ([-0.165 / 8, -0.627 / 14, -1.173 / 24], double.NaN),
    };

    // From memory, as shares of the size (both edges unless two are given): punctuation a little over half its width
    // at size = type size, as the measured marks hang; diagonal letters as w and y.
    private static readonly Dictionary<int, (double Left, double Right)> Remembered = new()
    {
        ['"'] = (0.2, 0.2), ['\''] = (0.2, 0.2), ['‘'] = (0.2, 0.2), ['’'] = (0.2, 0.2), ['‚'] = (0.2, 0.2), ['„'] = (0.2647, 0.2647),
        ['«'] = (0.2, 0.2), ['»'] = (0.2, 0.2), ['‹'] = (0.15, 0.15), ['›'] = (0.15, 0.15),
        [':'] = (0.1542, 0.1542), [';'] = (0.1743, 0.1743), ['-'] = (0.2, 0.2), ['‐'] = (0.2, 0.2), ['‑'] = (0.2, 0.2), ['–'] = (0.25, 0.25), ['—'] = (0.25, 0.25),
        ['!'] = (0.08, 0.08), ['?'] = (0.08, 0.08), ['('] = (0.05, 0.05), [')'] = (0.05, 0.05), ['['] = (0.05, 0.05), [']'] = (0.05, 0.05), ['*'] = (0.1, 0.1),
        ['A'] = (0.04, 0.04), ['V'] = (0.04, 0.04), ['W'] = (0.04, 0.04), ['Y'] = (0.04, 0.04), ['T'] = (0.03, 0.03),
        ['v'] = (0.02, 0.02), ['w'] = (0.0197, 0.0197), ['x'] = (0.02, 0.02), ['y'] = (0.0223, 0.0223),
    };

    // The measured medians of lowercase letters at size 14 (left edge: 13 letters; right edge: 6), and straight capitals.
    private const double LowercaseLeft = -0.0338, LowercaseRight = -0.0362, Capitals = -0.0023;

    /// <summary>
    /// How far a glyph for <paramref name="codePoint"/> moves out past the left and the right edge (points, negative
    /// in) at an optical margin size of <paramref name="size"/> points: measured, else the other edge of a measured
    /// mark (“ ” . , hang alike on both), else remembered, else the measured median of its kind.
    /// </summary>
    public static (double Left, double Right) Hang(int codePoint, double size)
    {
        if (size <= 0)
        {
            return (0, 0);
        }
        var measured = Measured.TryGetValue(codePoint, out var entry);
        var left = measured ? Interpolate(entry.Left, size) : double.NaN;
        var right = measured ? entry.Right : double.NaN;
        if (double.IsNaN(left))
        {
            left = codePoint switch
            {
                '”' => Interpolate(Measured['“'].Left, size),
                '.' or ',' => Measured[codePoint].Right,
                _ => Remembered.TryGetValue(codePoint, out var remembered) ? remembered.Left : Default(codePoint).Left,
            };
        }
        if (double.IsNaN(right))
        {
            right = codePoint == '“' ? Measured['”'].Right
                : Remembered.TryGetValue(codePoint, out var remembered) ? remembered.Right : Default(codePoint).Right;
        }
        return (left * size, right * size);
    }

    private static (double Left, double Right) Default(int codePoint) =>
        codePoint > 0xFFFF ? (0, 0)
        : char.IsLower((char)codePoint) ? (LowercaseLeft, LowercaseRight)
        : char.IsUpper((char)codePoint) || char.IsDigit((char)codePoint) ? (Capitals, Capitals)
        : (0, 0);

    /// <summary>The share at <paramref name="size"/>, linear between the sizes measured, the nearest one beyond; NaN when none was measured.</summary>
    private static double Interpolate(double[] shares, double size)
    {
        var (lower, upper) = (-1, -1);
        for (var i = 0; i < Sizes.Length; i++)
        {
            if (double.IsNaN(shares[i]))
            {
                continue;
            }
            if (Sizes[i] <= size)
            {
                lower = i;
            }
            if (Sizes[i] >= size && upper < 0)
            {
                upper = i;
            }
        }
        if (lower < 0 || upper < 0)
        {
            return lower >= 0 ? shares[lower] : upper >= 0 ? shares[upper] : double.NaN;
        }
        if (lower == upper)
        {
            return shares[lower];
        }
        var t = (size - Sizes[lower]) / (Sizes[upper] - Sizes[lower]);
        return shares[lower] + (t * (shares[upper] - shares[lower]));
    }
}
