using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// A minimal QR Code encoder (ISO/IEC 18004): byte mode, error correction level M, versions 1-10
/// (up to 213 bytes) -- enough for the public lookup link printed on a certificate. The structure
/// follows Project Nayuki's reference QR Code generator (MIT License). Bước 6.
/// </summary>
public sealed class QrCode
{
    private const int MaxVersion = 10;

    // Level M, versions 1..10 (index 0 unused).
    private static readonly int[] EccPerBlock = [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26];
    private static readonly int[] NumBlocks = [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5];

    public int Size { get; }
    private readonly bool[,] modules;
    private readonly bool[,] isFunction;

    public bool this[int x, int y] => modules[y, x];

    private QrCode(int version, byte[] dataCodewords, int mask)
    {
        Version = version;
        Size = version * 4 + 17;
        modules = new bool[Size, Size];
        isFunction = new bool[Size, Size];
        DrawFunctionPatterns(mask);
        DrawCodewords(AddEccAndInterleave(dataCodewords));
        ApplyMask(mask);
        DrawFormatBits(mask);
    }

    public int Version { get; }

    public static QrCode Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version <= MaxVersion; version++)
        {
            var capacityBits = DataCodewords(version) * 8;
            var countBits = version <= 9 ? 8 : 16;
            var needed = 4 + countBits + bytes.Length * 8;
            if (needed > capacityBits)
            {
                continue;
            }

            var bits = new List<bool>(capacityBits);
            Append(bits, 0b0100, 4);
            Append(bits, bytes.Length, countBits);
            foreach (var b in bytes) Append(bits, b, 8);
            Append(bits, 0, Math.Min(4, capacityBits - bits.Count));
            Append(bits, 0, (8 - bits.Count % 8) % 8);
            for (var pad = 0xEC; bits.Count < capacityBits; pad ^= 0xEC ^ 0x11)
            {
                Append(bits, pad, 8);
            }

            var data = new byte[bits.Count / 8];
            for (var i = 0; i < bits.Count; i++)
            {
                if (bits[i]) data[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }

            // Pick the mask with the lowest penalty, as a reader expects.
            QrCode? best = null;
            var bestPenalty = int.MaxValue;
            for (var mask = 0; mask < 8; mask++)
            {
                var candidate = new QrCode(version, data, mask);
                var penalty = candidate.Penalty();
                if (penalty < bestPenalty)
                {
                    best = candidate;
                    bestPenalty = penalty;
                }
            }
            return best!;
        }
        throw new ArgumentException("Text too long for a version 1-10 QR code.", nameof(text));
    }

    /// <summary>A PNG, black on white, with the 4-module quiet zone.</summary>
    public byte[] ToPng(int scale = 8)
    {
        var border = 4;
        var dimension = (Size + border * 2) * scale;
        using var image = new Image<L8>(dimension, dimension, new L8(255));
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            if (!modules[y, x]) continue;
            for (var dy = 0; dy < scale; dy++)
            for (var dx = 0; dx < scale; dx++)
            {
                image[(x + border) * scale + dx, (y + border) * scale + dy] = new L8(0);
            }
        }
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static void Append(List<bool> bits, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
    }

    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var numAlign = version / 7 + 2;
            result -= (25 * numAlign - 10) * numAlign - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int version) =>
        RawDataModules(version) / 8 - EccPerBlock[version] * NumBlocks[version];

    private static int[] AlignmentPositions(int version)
    {
        if (version == 1) return [];
        var numAlign = version / 7 + 2;
        var step = (version * 4 + numAlign * 2 + 1) / (numAlign * 2 - 2) * 2;
        var result = new int[numAlign];
        result[0] = 6;
        for (int i = numAlign - 1, pos = version * 4 + 10; i >= 1; i--, pos -= step)
        {
            result[i] = pos;
        }
        return result;
    }

    private void Set(int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private void DrawFunctionPatterns(int mask)
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var positions = AlignmentPositions(Version);
        var last = positions.Length - 1;
        for (var i = 0; i < positions.Length; i++)
        for (var j = 0; j < positions.Length; j++)
        {
            if ((i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0)) continue;
            for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
            {
                Set(positions[i] + dx, positions[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }

        DrawFormatBits(mask); // reserves the area; redrawn after masking
        if (Version >= 7)
        {
            var rem = Version;
            for (var i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            var bits = (Version << 12) | rem;
            for (var i = 0; i < 18; i++)
            {
                var bit = ((bits >> i) & 1) != 0;
                var a = Size - 11 + i % 3;
                var b = i / 3;
                Set(a, b, bit);
                Set(b, a, bit);
            }
        }
    }

    private void DrawFinder(int x, int y)
    {
        for (var dy = -4; dy <= 4; dy++)
        for (var dx = -4; dx <= 4; dx++)
        {
            var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
            int xx = x + dx, yy = y + dy;
            if (xx >= 0 && xx < Size && yy >= 0 && yy < Size)
            {
                Set(xx, yy, dist != 2 && dist != 4);
            }
        }
    }

    private void DrawFormatBits(int mask)
    {
        var data = (0 << 3) | mask; // level M = 00
        var rem = data;
        for (var i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (var i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));

        for (var i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private byte[] AddEccAndInterleave(byte[] data)
    {
        var numBlocks = NumBlocks[Version];
        var eccLen = EccPerBlock[Version];
        var rawCodewords = RawDataModules(Version) / 8;
        var numShortBlocks = numBlocks - rawCodewords % numBlocks;
        var shortBlockLen = rawCodewords / numBlocks;
        var divisor = ReedSolomonDivisor(eccLen);

        var blocks = new List<byte[]>();
        for (int i = 0, k = 0; i < numBlocks; i++)
        {
            var len = shortBlockLen - eccLen + (i < numShortBlocks ? 0 : 1);
            var dat = data.Skip(k).Take(len).ToArray();
            k += len;
            var ecc = ReedSolomonRemainder(dat, divisor);
            var block = new List<byte>(dat);
            if (i < numShortBlocks) block.Add(0);
            block.AddRange(ecc);
            blocks.Add(block.ToArray());
        }

        var result = new List<byte>(rawCodewords);
        for (var i = 0; i < blocks[0].Length; i++)
        for (var j = 0; j < blocks.Count; j++)
        {
            if (i != shortBlockLen - eccLen || j >= numShortBlocks)
            {
                result.Add(blocks[j][i]);
            }
        }
        return result.ToArray();
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = (byte)Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= (byte)Multiply(divisor[i], factor);
            }
        }
        return result;
    }

    private static int Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z & 0xFF;
    }

    private void DrawCodewords(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < Size; vert++)
            for (var j = 0; j < 2; j++)
            {
                var x = right - j;
                var upward = ((right + 1) & 2) == 0;
                var y = upward ? Size - 1 - vert : vert;
                if (!isFunction[y, x] && i < data.Length * 8)
                {
                    modules[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                    i++;
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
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
            if (!isFunction[y, x] && invert) modules[y, x] = !modules[y, x];
        }
    }

    /// <summary>Penalty rules 1 (runs), 2 (2x2 blocks) and 4 (balance); rule 3 is left out (any mask is valid).</summary>
    private int Penalty()
    {
        var penalty = 0;
        for (var y = 0; y < Size; y++)
        {
            penalty += RunPenalty(x => modules[y, x]);
        }
        for (var x = 0; x < Size; x++)
        {
            penalty += RunPenalty(y => modules[y, x]);
        }
        for (var y = 0; y < Size - 1; y++)
        for (var x = 0; x < Size - 1; x++)
        {
            var c = modules[y, x];
            if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1]) penalty += 3;
        }
        var dark = 0;
        foreach (var m in modules) if (m) dark++;
        var total = Size * Size;
        var k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return penalty + k * 10;
    }

    private int RunPenalty(Func<int, bool> at)
    {
        var penalty = 0;
        var run = 1;
        for (var i = 1; i < Size; i++)
        {
            if (at(i) == at(i - 1))
            {
                run++;
                if (run == 5) penalty += 3;
                else if (run > 5) penalty++;
            }
            else
            {
                run = 1;
            }
        }
        return penalty;
    }
}
