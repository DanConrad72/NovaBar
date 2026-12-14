/*
 * The QR code encoder below follows the design of Project Nayuki's QR Code generator library,
 * https://www.nayuki.io/page/qr-code-generator-library, which is under this license:
 *
 * Copyright (c) Project Nayuki. (MIT License)
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of
 * this software and associated documentation files (the "Software"), to deal in
 * the Software without restriction, including without limitation the rights to
 * use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
 * the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 * - The above copyright notice and this permission notice shall be included in
 *   all copies or substantial portions of the Software.
 * - The Software is provided "as is", without warranty of any kind, express or
 *   implied, including but not limited to the warranties of merchantability,
 *   fitness for a particular purpose and noninfringement. In no event shall the
 *   authors or copyright holders be liable for any claim, damages or other
 *   liability, whether in an action of contract, tort or otherwise, arising from,
 *   out of or in connection with the Software or the use or other dealings in the
 *   Software.
 */

using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>
/// A small QR code encoder (ISO/IEC 18004): byte mode, error correction level M (about 15% of the code can be
/// damaged and it still scans), versions 1–10 (up to 213 bytes). Enough for the screen-mirroring link, with no
/// extra library. Follows the structure of Project Nayuki's reference generator.
/// </summary>
internal static class QrCode
{
    // Error correction level M, versions 1–10 (index 0 unused).
    static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    static readonly int[] Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
    const int FormatEccM = 0; // the format bits for level M are 00

    /// <summary>The dark (true) and light modules, [y, x], without the quiet zone.</summary>
    public static bool[,] Encode(string text)
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(text);
        int ver = 1;
        for (; ver <= 10; ver++)
            if (4 + (ver < 10 ? 8 : 16) + data.Length * 8 <= DataCodewords(ver) * 8) break;
        if (ver > 10) throw new ArgumentException("Too long for a QR code here.", nameof(text));

        // mode, length, bytes, terminator, then pad to the capacity
        var bits = new List<bool>();
        void Add(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Add(0b0100, 4);
        Add(data.Length, ver < 10 ? 8 : 16);
        foreach (byte b in data) Add(b, 8);
        int capacity = DataCodewords(ver) * 8;
        Add(0, Math.Min(4, capacity - bits.Count));
        Add(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Add(pad, 8);

        var codewords = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++)
            if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var q = new Matrix(ver);
        q.DrawFunctionPatterns();
        q.DrawCodewords(AddEccAndInterleave(codewords, ver));

        // Pick the mask with the lowest penalty: any mask scans, the best one scans most easily.
        int best = 0, bestScore = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            q.ApplyMask(mask);
            q.DrawFormatBits(mask);
            int score = q.Penalty();
            if (score < bestScore) { best = mask; bestScore = score; }
            q.ApplyMask(mask); // masking is its own inverse
        }
        q.ApplyMask(best);
        q.DrawFormatBits(best);
        return q.Modules;
    }

    /// <summary>The code as a crisp black-on-white image, one pixel per module, with the 4-module quiet zone.
    /// Show it with nearest-neighbour scaling.</summary>
    public static BitmapSource ToBitmap(bool[,] modules)
    {
        int n = modules.GetLength(0), size = n + 8;
        var px = new byte[size * size];
        Array.Fill(px, (byte)0xFF);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (modules[y, x]) px[(y + 4) * size + x + 4] = 0;
        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
        bmp.Freeze();
        return bmp;
    }

    static int RawDataModules(int ver)
    {
        int result = (16 * ver + 128) * ver + 64;
        if (ver >= 2)
        {
            int align = ver / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (ver >= 7) result -= 36;
        }
        return result;
    }

    static int DataCodewords(int ver) => RawDataModules(ver) / 8 - EccPerBlock[ver] * Blocks[ver];

    static byte[] AddEccAndInterleave(byte[] data, int ver)
    {
        int numBlocks = Blocks[ver], eccLen = EccPerBlock[ver];
        int raw = RawDataModules(ver) / 8;
        int numShort = numBlocks - raw % numBlocks;
        int shortLen = raw / numBlocks;
        byte[] divisor = RsDivisor(eccLen);

        var blocks = new byte[numBlocks][];
        for (int i = 0, k = 0; i < numBlocks; i++)
        {
            int len = shortLen - eccLen + (i < numShort ? 0 : 1);
            var dat = data.AsSpan(k, len).ToArray();
            k += len;
            var block = new byte[shortLen + 1];
            dat.CopyTo(block, 0);
            RsRemainder(dat, divisor).CopyTo(block, block.Length - eccLen);
            blocks[i] = block;
        }

        var result = new byte[raw];
        for (int i = 0, k = 0; i < blocks[0].Length; i++)
            for (int j = 0; j < numBlocks; j++)
                if (i != shortLen - eccLen || j >= numShort) // short blocks have no byte at that spot
                    result[k++] = blocks[j][i];
        return result;
    }

    static byte[] RsDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = (byte)GfMul(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = GfMul(root, 0x02);
        }
        return result;
    }

    static byte[] RsRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++) result[i] ^= (byte)GfMul(divisor[i], factor);
        }
        return result;
    }

    static int GfMul(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z;
    }

    sealed class Matrix
    {
        readonly int _ver, _n;
        public readonly bool[,] Modules;
        readonly bool[,] _fn; // function patterns: never masked, never hold data

        public Matrix(int ver)
        {
            _ver = ver;
            _n = ver * 4 + 17;
            Modules = new bool[_n, _n];
            _fn = new bool[_n, _n];
        }

        void Set(int x, int y, bool dark) { Modules[y, x] = dark; _fn[y, x] = true; }

        public void DrawFunctionPatterns()
        {
            for (int i = 0; i < _n; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); } // timing
            Finder(3, 3); Finder(_n - 4, 3); Finder(3, _n - 4);
            var pos = AlignmentPositions();
            int c = pos.Length;
            for (int i = 0; i < c; i++)
                for (int j = 0; j < c; j++)
                    if (!(i == 0 && j == 0 || i == 0 && j == c - 1 || i == c - 1 && j == 0)) // not on a finder
                        for (int dy = -2; dy <= 2; dy++)
                            for (int dx = -2; dx <= 2; dx++)
                                Set(pos[i] + dx, pos[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            DrawFormatBits(0); // reserve the area; redrawn once the mask is chosen
            if (_ver >= 7)
            {
                int rem = _ver;
                for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
                int bits = _ver << 12 | rem;
                for (int i = 0; i < 18; i++)
                {
                    bool bit = ((bits >> i) & 1) != 0;
                    int a = _n - 11 + i % 3, b = i / 3;
                    Set(a, b, bit);
                    Set(b, a, bit);
                }
            }
        }

        void Finder(int cx, int cy)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < _n && y >= 0 && y < _n) Set(x, y, d != 2 && d != 4);
                }
        }

        int[] AlignmentPositions()
        {
            if (_ver == 1) return Array.Empty<int>();
            int count = _ver / 7 + 2;
            int step = (_ver * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
            var result = new int[count];
            result[0] = 6;
            for (int i = count - 1, p = _n - 7; i >= 1; i--, p -= step) result[i] = p;
            return result;
        }

        public void DrawFormatBits(int mask)
        {
            int data = FormatEccM << 3 | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412;
            bool Bit(int i) => ((bits >> i) & 1) != 0;

            for (int i = 0; i <= 5; i++) Set(8, i, Bit(i));
            Set(8, 7, Bit(6));
            Set(8, 8, Bit(7));
            Set(7, 8, Bit(8));
            for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));

            for (int i = 0; i < 8; i++) Set(_n - 1 - i, 8, Bit(i));
            for (int i = 8; i < 15; i++) Set(8, _n - 15 + i, Bit(i));
            Set(8, _n - 8, true); // the always-dark module
        }

        public void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = _n - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5; // skip the vertical timing column
                for (int vert = 0; vert < _n; vert++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? _n - 1 - vert : vert;
                        if (!_fn[y, x] && i < data.Length * 8)
                        {
                            Modules[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                            i++;
                        }
                    }
            }
        }

        public void ApplyMask(int mask)
        {
            for (int y = 0; y < _n; y++)
                for (int x = 0; x < _n; x++)
                {
                    if (_fn[y, x]) continue;
                    bool flip = mask switch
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
                    if (flip) Modules[y, x] = !Modules[y, x];
                }
        }

        /// <summary>The standard penalty: long runs, 2×2 blocks, finder look-alikes and dark/light imbalance.</summary>
        public int Penalty()
        {
            int score = 0, dark = 0;
            for (int pass = 0; pass < 2; pass++) // rows, then columns
                for (int a = 0; a < _n; a++)
                {
                    int run = 0;
                    bool prev = false;
                    int window = 0; // last 11 modules as bits, for the 1:1:3:1:1 finder look-alike
                    for (int b = 0; b < _n; b++)
                    {
                        bool m = pass == 0 ? Modules[a, b] : Modules[b, a];
                        if (b > 0 && m == prev) run++;
                        else { if (run >= 5) score += run - 2; run = 1; }
                        prev = m;
                        window = ((window << 1) | (m ? 1 : 0)) & 0x7FF;
                        if (b >= 10 && (window == 0b10111010000 || window == 0b00001011101)) score += 40;
                    }
                    if (run >= 5) score += run - 2;
                }
            for (int y = 0; y < _n; y++)
                for (int x = 0; x < _n; x++)
                {
                    if (Modules[y, x]) dark++;
                    if (x + 1 < _n && y + 1 < _n)
                    {
                        bool m = Modules[y, x];
                        if (m == Modules[y, x + 1] && m == Modules[y + 1, x] && m == Modules[y + 1, x + 1]) score += 3;
                    }
                }
            int total = _n * _n;
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            return score + k * 10;
        }
    }
}
