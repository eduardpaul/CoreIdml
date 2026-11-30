namespace CoreIdml.Pdf.Imaging;

/// <summary>
/// Decodes CCITT bilevel data as TIFF stores it (one strip or tile): modified Huffman (TIFF compression 2, each row
/// byte-aligned), T.4 / Group 3 one- or two-dimensional with EOLs (compression 3) and T.6 / Group 4 (compression 4).
/// Output rows are packed MSB first, padded to whole bytes, 1 = a black run, as libtiff returns them; the caller maps
/// them through the TIFF's Photometric tag. Uncompressed mode is refused.
/// </summary>
internal sealed class CcittDecoder
{
    // ITU-T T.4 code tables: "code bits" → run length. Terminating codes (0-63), make-up codes (64-1728) and the
    // extended make-up codes shared by both colours (1792-2560).
    private static readonly string[] WhiteCodes =
    [
        "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111", "10011", "10100", "00111", "01000",
        "001000", "000011", "110100", "110101", "101010", "101011", "0100111", "0001100", "0001000", "0010111",
        "0000011", "0000100", "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011",
        "00011010", "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
        "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010", "00001011",
        "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000", "01011001", "01011010",
        "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
    ];

    private static readonly string[] WhiteMakeUp =
    [
        "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101", "01101000", "01100111",
        "011001100", "011001101", "011010010", "011010011", "011010100", "011010101", "011010110", "011010111",
        "011011000", "011011001", "011011010", "011011011", "010011000", "010011001", "010011010", "011000",
        "010011011",
    ];

    private static readonly string[] BlackCodes =
    [
        "0000110111", "010", "11", "10", "011", "0011", "0010", "00011", "000101", "000100", "0000100", "0000101",
        "0000111", "00000100", "00000111", "000011000", "0000010111", "0000011000", "0000001000", "00001100111",
        "00001101000", "00001101100", "00000110111", "00000101000", "00000010111", "00000011000", "000011001010",
        "000011001011", "000011001100", "000011001101", "000001101000", "000001101001", "000001101010",
        "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110",
        "000011010111", "000001101100", "000001101101", "000011011010", "000011011011", "000001010100",
        "000001010101", "000001010110", "000001010111", "000001100100", "000001100101", "000001010010",
        "000001010011", "000000100100", "000000110111", "000000111000", "000000100111", "000000101000",
        "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110",
        "000001100111",
    ];

    private static readonly string[] BlackMakeUp =
    [
        "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100", "000000110101",
        "0000001101100", "0000001101101", "0000001001010", "0000001001011", "0000001001100", "0000001001101",
        "0000001110010", "0000001110011", "0000001110100", "0000001110101", "0000001110110", "0000001110111",
        "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010", "0000001011011",
        "0000001100100", "0000001100101",
    ];

    private static readonly string[] ExtendedMakeUp =
    [
        "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100", "000000010101",
        "000000010110", "000000010111", "000000011100", "000000011101", "000000011110", "000000011111",
    ];

    private const int TableBits = 13;
    private static readonly int[] WhiteTable = Build(WhiteCodes, WhiteMakeUp);
    private static readonly int[] BlackTable = Build(BlackCodes, BlackMakeUp);

    /// <summary>A lookup of every 13-bit prefix: (code length &lt;&lt; 16) | run length, or 0 for no code.</summary>
    private static int[] Build(string[] terminating, string[] makeUp)
    {
        var table = new int[1 << TableBits];
        void Add(string code, int run)
        {
            var bits = Convert.ToInt32(code, 2);
            var free = TableBits - code.Length;
            for (var tail = 0; tail < 1 << free; tail++)
            {
                table[(bits << free) | tail] = (code.Length << 16) | run;
            }
        }
        for (var i = 0; i < terminating.Length; i++)
        {
            Add(terminating[i], i);
        }
        for (var i = 0; i < makeUp.Length; i++)
        {
            Add(makeUp[i], (i + 1) * 64);
        }
        for (var i = 0; i < ExtendedMakeUp.Length; i++)
        {
            Add(ExtendedMakeUp[i], 1792 + (i * 64));
        }
        return table;
    }

    private enum Mode
    {
        Pass,
        Horizontal,
        Vertical,
    }

    private readonly byte[] data;
    private readonly int width;
    private long bit;

    private CcittDecoder(byte[] data, int width)
    {
        this.data = data;
        this.width = width;
    }

    /// <summary>
    /// Decodes <paramref name="rows"/> rows of <paramref name="width"/> pixels. <paramref name="compression"/> is the
    /// TIFF code (2, 3 or 4); <paramref name="options"/> its T4Options or T6Options; <paramref name="reverseBits"/> for
    /// FillOrder 2 (least significant bit first).
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> source, int width, int rows, int compression, long options, bool reverseBits)
    {
        if ((options & 2) != 0)
        {
            throw new InvalidDataException("CCITT uncompressed mode is not supported.");
        }
        var bytes = source.ToArray();
        if (reverseBits)
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                var b = bytes[i];
                b = (byte)(((b & 0xF0) >> 4) | ((b & 0x0F) << 4));
                b = (byte)(((b & 0xCC) >> 2) | ((b & 0x33) << 2));
                bytes[i] = (byte)(((b & 0xAA) >> 1) | ((b & 0x55) << 1));
            }
        }
        return new CcittDecoder(bytes, width).Run(rows, compression, (options & 1) != 0);
    }

    private byte[] Run(int rows, int compression, bool twoDimensional)
    {
        var rowBytes = (width + 7) / 8;
        var output = new byte[rowBytes * rows];
        // Changing elements (positions where the colour flips) of the reference and coding lines, plus sentinels.
        var reference = new int[width + 4];
        var coding = new int[width + 4];
        var referenceCount = 0;
        for (var row = 0; row < rows; row++)
        {
            var line = output.AsSpan(row * rowBytes, rowBytes);
            int count;
            switch (compression)
            {
                case 2:
                    // Modified Huffman: one-dimensional rows, each starting on a byte boundary.
                    bit = (bit + 7) & ~7L;
                    count = OneDimensional(line, coding);
                    break;
                case 3:
                    SkipEol();
                    var oneDimensional = !twoDimensional || ReadBits(1) == 1;
                    count = oneDimensional ? OneDimensional(line, coding) : TwoDimensional(line, reference, referenceCount, coding);
                    break;
                default:
                    count = TwoDimensional(line, reference, referenceCount, coding);
                    break;
            }
            (reference, coding) = (coding, reference);
            referenceCount = count;
        }
        return output;
    }

    /// <summary>Skips fill bits and one EOL (000000000001) if present.</summary>
    private void SkipEol()
    {
        var limit = data.Length * 8L;
        while (bit + 12 <= limit && PeekBits(12) == 0)
        {
            bit++;
        }
        if (bit + 12 <= limit && PeekBits(12) == 1)
        {
            bit += 12;
        }
    }

    private int PeekBits(int count)
    {
        var value = 0;
        for (var i = 0; i < count; i++)
        {
            var at = bit + i;
            var index = at >> 3;
            var b = index < data.Length ? (data[index] >> (7 - (int)(at & 7))) & 1 : 0;
            value = (value << 1) | b;
        }
        return value;
    }

    private int ReadBits(int count)
    {
        if (bit + count > (data.Length * 8L) + 64)
        {
            throw new InvalidDataException("CCITT data ends early.");
        }
        var value = PeekBits(count);
        bit += count;
        return value;
    }

    /// <summary>A run length of <paramref name="black"/> or white: make-up codes until a terminating one.</summary>
    private int ReadRun(bool black)
    {
        var table = black ? BlackTable : WhiteTable;
        var total = 0;
        while (true)
        {
            if (bit >= (data.Length * 8L) + 64)
            {
                throw new InvalidDataException("CCITT data ends early.");
            }
            var entry = table[PeekBits(TableBits)];
            if (entry == 0)
            {
                throw new InvalidDataException("Invalid CCITT run code.");
            }
            bit += entry >> 16;
            var run = entry & 0xFFFF;
            total += run;
            if (total > width + 2560)
            {
                throw new InvalidDataException("CCITT run is longer than the row.");
            }
            if (run < 64)
            {
                return total;
            }
        }
    }

    private static void FillBlack(Span<byte> line, int from, int to)
    {
        for (var x = from; x < to; x++)
        {
            line[x >> 3] |= (byte)(0x80 >> (x & 7));
        }
    }

    private int OneDimensional(Span<byte> line, int[] changes)
    {
        var count = 0;
        var position = 0;
        var black = false;
        while (position < width)
        {
            var run = ReadRun(black);
            var end = Math.Min(width, position + run);
            if (black)
            {
                FillBlack(line, position, end);
            }
            position = end;
            changes[count++] = position;
            black = !black;
        }
        return count;
    }

    private Mode ReadMode(out int offset)
    {
        offset = 0;
        if (ReadBits(1) == 1)
        {
            return Mode.Vertical; // V0
        }
        if (ReadBits(1) == 1)
        {
            // 01x: VR1 (011), VL1 (010)
            offset = ReadBits(1) == 1 ? 1 : -1;
            return Mode.Vertical;
        }
        if (ReadBits(1) == 1)
        {
            return Mode.Horizontal; // 001
        }
        if (ReadBits(1) == 1)
        {
            return Mode.Pass; // 0001
        }
        if (ReadBits(1) == 1)
        {
            // 00001x: VR2 (000011), VL2 (000010)
            offset = ReadBits(1) == 1 ? 2 : -2;
            return Mode.Vertical;
        }
        if (ReadBits(1) == 1)
        {
            // 000001x: VR3, VL3
            offset = ReadBits(1) == 1 ? 3 : -3;
            return Mode.Vertical;
        }
        throw new InvalidDataException(PeekBits(1) == 1 ? "CCITT extension (uncompressed) mode is not supported." : "Invalid CCITT mode code.");
    }

    private int TwoDimensional(Span<byte> line, int[] reference, int referenceCount, int[] changes)
    {
        // Sentinels: the row end, with both colours, so b1 and b2 always exist.
        reference[referenceCount] = reference[referenceCount + 1] = reference[referenceCount + 2] = width;
        var count = 0;
        var a0 = 0;
        var start = true; // a0 is the imaginary pixel before the row
        var black = false;
        var b = 0;
        while (a0 < width)
        {
            var mode = ReadMode(out var offset);
            // b1: the first changing element on the reference line right of a0 whose colour is opposite to a0's (an
            // even index changes to black, an odd one back to white); b2 the next one.
            while (b > 0 && reference[b - 1] > a0)
            {
                b--;
            }
            while (!((reference[b] > a0 || (start && reference[b] >= a0)) && (b & 1) == (black ? 1 : 0)))
            {
                b++;
            }
            var b1 = reference[b];
            var b2 = reference[b + 1];
            switch (mode)
            {
                case Mode.Pass:
                    if (black)
                    {
                        FillBlack(line, a0, b2);
                    }
                    a0 = b2;
                    break;
                case Mode.Horizontal:
                    var first = ReadRun(black);
                    var second = ReadRun(!black);
                    var a1 = Math.Min(width, a0 + first);
                    var a2 = Math.Min(width, a1 + second);
                    FillBlack(line, black ? a0 : a1, black ? a1 : a2);
                    changes[count++] = a1;
                    changes[count++] = a2;
                    a0 = a2;
                    break;
                default:
                    var to = b1 + offset;
                    if (to < a0 || to > width)
                    {
                        throw new InvalidDataException("Invalid CCITT vertical code.");
                    }
                    if (black)
                    {
                        FillBlack(line, a0, to);
                    }
                    changes[count++] = to;
                    a0 = to;
                    black = !black;
                    break;
            }
            start = false;
            if (count > width + 1)
            {
                throw new InvalidDataException("Corrupt CCITT data.");
            }
        }
        return count;
    }
}
