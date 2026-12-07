using System.Text;

namespace UniversalConverterX.Core.Utilities;

/// <summary>
/// A QR Code symbol (ISO/IEC 18004, Model 2) for a short piece of text such as
/// a download link. Data is stored in byte mode at error correction level M,
/// in the smallest version that holds it.
/// </summary>
public sealed class QrCode
{
    /// <summary>Largest payload a version 40 symbol holds at level M.</summary>
    public const int MaxByteLength = 2331;

    /// <summary>Light border, in modules, a scanner needs around the symbol.</summary>
    public const int QuietZone = 4;

    private const int FormatBitsLevelM = 0;

    // Indexed by version, level M. Index 0 is unused.
    private static readonly byte[] EccCodewordsPerBlock =
    [
        0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26,
        26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28,
    ];

    private static readonly byte[] ErrorCorrectionBlocks =
    [
        0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
        17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49,
    ];

    private readonly bool[] _modules;

    private QrCode(int version, int mask, bool[] modules)
    {
        Version = version;
        Size = SizeOf(version);
        Mask = mask;
        _modules = modules;
    }

    /// <summary>Symbol version, 1 to 40.</summary>
    public int Version { get; }

    /// <summary>Modules per side, without the quiet zone.</summary>
    public int Size { get; }

    /// <summary>Mask pattern in use, 0 to 7.</summary>
    public int Mask { get; }

    /// <summary>True when the module at column <paramref name="x"/>, row <paramref name="y"/> is dark.</summary>
    public bool IsDark(int x, int y) =>
        x >= 0 && x < Size && y >= 0 && y < Size && _modules[y * Size + x];

    /// <summary>
    /// Horizontal runs of dark modules, so a renderer can draw one rectangle
    /// per run instead of one per module.
    /// </summary>
    public IEnumerable<(int X, int Y, int Length)> DarkRuns()
    {
        for (var y = 0; y < Size; y++)
        {
            var start = -1;
            for (var x = 0; x <= Size; x++)
            {
                var dark = x < Size && _modules[y * Size + x];
                if (dark && start < 0)
                {
                    start = x;
                }
                else if (!dark && start >= 0)
                {
                    yield return (start, y, x - start);
                    start = -1;
                }
            }
        }
    }

    /// <summary>Encodes text as UTF-8 bytes.</summary>
    public static QrCode EncodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return EncodeBytes(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Encodes raw bytes. <paramref name="mask"/> is 0 to 7, or -1 to pick the
    /// pattern with the lowest penalty score.
    /// </summary>
    public static QrCode EncodeBytes(ReadOnlySpan<byte> data, int mask = -1)
    {
        if (mask is < -1 or > 7)
            throw new ArgumentOutOfRangeException(nameof(mask), "Mask must be -1 or 0 to 7.");

        var version = SmallestVersionFor(data.Length);
        if (version < 0)
            throw new ArgumentException(
                $"A QR code holds at most {MaxByteLength} bytes; got {data.Length}.", nameof(data));

        var codewords = AddErrorCorrection(BuildDataCodewords(data, version), version);
        var size = SizeOf(version);
        var modules = new bool[size * size];
        var function = new bool[size * size];
        DrawFunctionPatterns(modules, function, version);
        DrawCodewords(modules, function, size, codewords);

        if (mask < 0)
        {
            var lowest = int.MaxValue;
            for (var candidate = 0; candidate < 8; candidate++)
            {
                ApplyMask(modules, function, size, candidate);
                DrawFormatBits(modules, function, size, candidate);
                var penalty = PenaltyScore(modules, size);
                if (penalty < lowest)
                {
                    lowest = penalty;
                    mask = candidate;
                }

                // XOR masking undoes itself.
                ApplyMask(modules, function, size, candidate);
            }
        }

        ApplyMask(modules, function, size, mask);
        DrawFormatBits(modules, function, size, mask);
        return new QrCode(version, mask, modules);
    }

    internal int Penalty() => PenaltyScore(_modules, Size);

    internal static int SizeOf(int version) => version * 4 + 17;

    internal static int SmallestVersionFor(int byteLength)
    {
        for (var version = 1; version <= 40; version++)
        {
            var needed = 4 + CharacterCountBits(version) + byteLength * 8L;
            if (needed <= DataCodewordCount(version) * 8L)
                return version;
        }

        return -1;
    }

    private static int CharacterCountBits(int version) => version < 10 ? 8 : 16;

    // Modules left for data and error correction once every function pattern
    // is placed, including remainder bits.
    private static int RawDataModuleCount(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var alignments = version / 7 + 2;
            result -= (25 * alignments - 10) * alignments - 55;
            if (version >= 7)
                result -= 36;
        }

        return result;
    }

    private static int DataCodewordCount(int version) =>
        RawDataModuleCount(version) / 8 - EccCodewordsPerBlock[version] * ErrorCorrectionBlocks[version];

    private static byte[] BuildDataCodewords(ReadOnlySpan<byte> data, int version)
    {
        var codewords = new byte[DataCodewordCount(version)];
        var capacityBits = codewords.Length * 8;
        var bitLength = 0;

        void Append(int value, int count)
        {
            for (var bit = count - 1; bit >= 0; bit--, bitLength++)
            {
                if (((value >> bit) & 1) != 0)
                    codewords[bitLength >> 3] |= (byte)(0x80 >> (bitLength & 7));
            }
        }

        Append(0b0100, 4);
        Append(data.Length, CharacterCountBits(version));
        foreach (var value in data)
            Append(value, 8);

        Append(0, Math.Min(4, capacityBits - bitLength));
        Append(0, (8 - bitLength % 8) % 8);
        for (var pad = 0xEC; bitLength < capacityBits; pad ^= 0xEC ^ 0x11)
            Append(pad, 8);

        return codewords;
    }

    private static byte[] AddErrorCorrection(byte[] data, int version)
    {
        int blockCount = ErrorCorrectionBlocks[version];
        int eccLength = EccCodewordsPerBlock[version];
        var rawCodewords = RawDataModuleCount(version) / 8;
        var shortBlocks = blockCount - rawCodewords % blockCount;
        var shortBlockLength = rawCodewords / blockCount;
        var shortDataLength = shortBlockLength - eccLength;

        // Every block is stored at the long length; a short block leaves the
        // last data slot unused and the interleave below skips it.
        var blocks = new byte[blockCount][];
        var divisor = ReedSolomonDivisor(eccLength);
        var offset = 0;
        for (var index = 0; index < blockCount; index++)
        {
            var dataLength = shortDataLength + (index < shortBlocks ? 0 : 1);
            var block = new byte[shortBlockLength + 1];
            data.AsSpan(offset, dataLength).CopyTo(block);
            ReedSolomonRemainder(data.AsSpan(offset, dataLength), divisor)
                .CopyTo(block.AsSpan(block.Length - eccLength));
            blocks[index] = block;
            offset += dataLength;
        }

        var result = new byte[rawCodewords];
        var written = 0;
        for (var column = 0; column <= shortBlockLength; column++)
        {
            for (var index = 0; index < blockCount; index++)
            {
                if (column != shortDataLength || index >= shortBlocks)
                    result[written++] = blocks[index][column];
            }
        }

        return result;
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var step = 0; step < degree; step++)
        {
            for (var index = 0; index < degree; index++)
            {
                result[index] = Multiply(result[index], root);
                if (index + 1 < degree)
                    result[index] ^= result[index + 1];
            }

            root = Multiply(root, 2);
        }

        return result;
    }

    private static byte[] ReedSolomonRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var value in data)
        {
            var factor = value ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var index = 0; index < result.Length; index++)
                result[index] ^= Multiply(divisor[index], factor);
        }

        return result;
    }

    // Product in GF(2^8) modulo x^8 + x^4 + x^3 + x^2 + 1.
    private static byte Multiply(int x, int y)
    {
        var product = 0;
        for (var bit = 7; bit >= 0; bit--)
        {
            product = (product << 1) ^ ((product >> 7) * 0x11D);
            product ^= ((y >> bit) & 1) * x;
        }

        return (byte)product;
    }

    private static void DrawFunctionPatterns(bool[] modules, bool[] function, int version)
    {
        var size = SizeOf(version);

        void Set(int x, int y, bool dark)
        {
            modules[y * size + x] = dark;
            function[y * size + x] = true;
        }

        for (var index = 0; index < size; index++)
        {
            Set(6, index, index % 2 == 0);
            Set(index, 6, index % 2 == 0);
        }

        // Finder patterns with their light separators.
        foreach (var (centerX, centerY) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
        {
            for (var dy = -4; dy <= 4; dy++)
            {
                for (var dx = -4; dx <= 4; dx++)
                {
                    var x = centerX + dx;
                    var y = centerY + dy;
                    if (x < 0 || x >= size || y < 0 || y >= size)
                        continue;

                    var ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    Set(x, y, ring != 2 && ring != 4);
                }
            }
        }

        var positions = AlignmentPositions(version);
        for (var row = 0; row < positions.Length; row++)
        {
            for (var column = 0; column < positions.Length; column++)
            {
                var last = positions.Length - 1;
                var onFinder = (row == 0 && column == 0) || (row == 0 && column == last) || (row == last && column == 0);
                if (onFinder)
                    continue;

                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                        Set(positions[column] + dx, positions[row] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                }
            }
        }

        // Reserve the format area; the real bits are drawn once a mask is chosen.
        DrawFormatBits(modules, function, size, 0);

        if (version >= 7)
        {
            var remainder = version;
            for (var step = 0; step < 12; step++)
                remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
            var bits = (version << 12) | remainder;

            for (var index = 0; index < 18; index++)
            {
                var dark = ((bits >> index) & 1) != 0;
                var a = size - 11 + index % 3;
                var b = index / 3;
                Set(a, b, dark);
                Set(b, a, dark);
            }
        }
    }

    internal static int[] AlignmentPositions(int version)
    {
        if (version == 1)
            return [];

        var count = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int index = count - 1, position = SizeOf(version) - 7; index >= 1; index--, position -= step)
            result[index] = position;
        return result;
    }

    private static void DrawFormatBits(bool[] modules, bool[] function, int size, int mask)
    {
        var data = (FormatBitsLevelM << 3) | mask;
        var remainder = data;
        for (var step = 0; step < 10; step++)
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        var bits = ((data << 10) | remainder) ^ 0x5412;

        void Set(int x, int y, bool dark)
        {
            modules[y * size + x] = dark;
            function[y * size + x] = true;
        }

        bool Bit(int index) => ((bits >> index) & 1) != 0;

        // Copy around the top-left finder.
        for (var index = 0; index <= 5; index++)
            Set(8, index, Bit(index));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var index = 9; index < 15; index++)
            Set(14 - index, 8, Bit(index));

        // Copy split between the other two finders.
        for (var index = 0; index < 8; index++)
            Set(size - 1 - index, 8, Bit(index));
        for (var index = 8; index < 15; index++)
            Set(8, size - 15 + index, Bit(index));
        Set(8, size - 8, true);
    }

    private static void DrawCodewords(bool[] modules, bool[] function, int size, byte[] codewords)
    {
        var bitIndex = 0;
        var bitCount = codewords.Length * 8;

        // Two-module columns, right to left, zigzagging up then down. The
        // vertical timing column is skipped.
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (var vertical = 0; vertical < size; vertical++)
            {
                for (var offset = 0; offset < 2; offset++)
                {
                    var x = right - offset;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vertical : vertical;
                    if (function[y * size + x] || bitIndex >= bitCount)
                        continue;

                    modules[y * size + x] = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                    bitIndex++;
                }
            }
        }
    }

    private static void ApplyMask(bool[] modules, bool[] function, int size, int mask)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (function[y * size + x])
                    continue;

                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                modules[y * size + x] ^= invert;
            }
        }
    }

    private static int PenaltyScore(bool[] modules, int size)
    {
        const int runPenalty = 3;
        const int blockPenalty = 3;
        const int finderPenalty = 40;
        const int balancePenalty = 10;

        var result = 0;
        var history = new int[7];

        // Rows, then columns: long runs of one colour and finder look-alikes.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var outer = 0; outer < size; outer++)
            {
                var runDark = false;
                var runLength = 0;
                Array.Clear(history);
                for (var inner = 0; inner < size; inner++)
                {
                    var dark = pass == 0 ? modules[outer * size + inner] : modules[inner * size + outer];
                    if (dark == runDark)
                    {
                        runLength++;
                        if (runLength == 5)
                            result += runPenalty;
                        else if (runLength > 5)
                            result++;
                    }
                    else
                    {
                        PushRun(history, runLength, size);
                        if (!runDark)
                            result += CountFinderLike(history) * finderPenalty;
                        runDark = dark;
                        runLength = 1;
                    }
                }

                if (runDark)
                {
                    PushRun(history, runLength, size);
                    runLength = 0;
                }

                PushRun(history, runLength + size, size);
                result += CountFinderLike(history) * finderPenalty;
            }
        }

        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var dark = modules[y * size + x];
                if (dark == modules[y * size + x + 1]
                    && dark == modules[(y + 1) * size + x]
                    && dark == modules[(y + 1) * size + x + 1])
                {
                    result += blockPenalty;
                }
            }
        }

        var darkCount = modules.Count(module => module);
        var total = size * size;
        var steps = (Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1;
        return result + steps * balancePenalty;
    }

    private static void PushRun(int[] history, int runLength, int size)
    {
        // The first run of a line also counts the light border before it.
        if (history[0] == 0)
            runLength += size;
        Array.Copy(history, 0, history, 1, history.Length - 1);
        history[0] = runLength;
    }

    // 1:1:3:1:1 dark-light-dark-light-dark with four light modules on a side.
    private static int CountFinderLike(int[] history)
    {
        var unit = history[1];
        var core = unit > 0
            && history[2] == unit
            && history[3] == unit * 3
            && history[4] == unit
            && history[5] == unit;
        return (core && history[0] >= unit * 4 && history[6] >= unit ? 1 : 0)
             + (core && history[6] >= unit * 4 && history[0] >= unit ? 1 : 0);
    }
}
