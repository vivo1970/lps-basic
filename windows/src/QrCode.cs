using System;
using System.Collections.Generic;
using System.Text;

namespace LpsBasic
{
    /// <summary>
    /// QR code generator (ISO/IEC 18004), only what the start screen needs: byte mode, error correction level M,
    /// versions 1 to 10 (up to 213 bytes). Same algorithm as linux/lpsbasic/qr.py: both choose the mask with the
    /// standard penalty rules, so they draw the same symbol for the same text.
    /// </summary>
    public static class QrCode
    {
        private static readonly int[] EccPerBlock = { 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        private static readonly int[] Blocks = { 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
        private static readonly int[][] Align =
        {
            new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
            new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 }
        };
        public const int MaxVersion = 10;

        private static int RawModules(int ver)
        {
            int result = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int n = ver / 7 + 2;
                result -= (25 * n - 10) * n - 55;
                if (ver >= 7) result -= 36;
            }
            return result;
        }

        private static int DataCodewords(int ver) { return RawModules(ver) / 8 - EccPerBlock[ver - 1] * Blocks[ver - 1]; }

        private static int GfMul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return z;
        }

        private static int[] RsDivisor(int degree)
        {
            int[] result = new int[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int k = 0; k < degree; k++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = GfMul(result[j], root);
                    if (j + 1 < degree) result[j] ^= result[j + 1];
                }
                root = GfMul(root, 0x02);
            }
            return result;
        }

        private static int[] RsRemainder(List<int> data, int[] divisor)
        {
            int[] result = new int[divisor.Length];
            foreach (int b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int i = 0; i < divisor.Length; i++) result[i] ^= GfMul(divisor[i], factor);
            }
            return result;
        }

        private static List<int> Codewords(byte[] data, int ver)
        {
            int cap = DataCodewords(ver);
            List<int> bits = new List<int>();
            Action<int, int> put = delegate(int value, int n) { for (int i = n - 1; i >= 0; i--) bits.Add((value >> i) & 1); };
            put(4, 4);
            put(data.Length, ver <= 9 ? 8 : 16);
            foreach (byte b in data) put(b, 8);
            put(0, Math.Min(4, cap * 8 - bits.Count));
            put(0, (8 - bits.Count % 8) % 8);
            List<int> words = new List<int>();
            for (int i = 0; i < bits.Count; i += 8)
            {
                int w = 0;
                for (int j = 0; j < 8; j++) w = (w << 1) | bits[i + j];
                words.Add(w);
            }
            for (int pad = 0xEC; words.Count < cap; pad ^= 0xEC ^ 0x11) words.Add(pad);

            int nblocks = Blocks[ver - 1], eccLen = EccPerBlock[ver - 1];
            int raw = RawModules(ver) / 8;
            int nshort = nblocks - raw % nblocks;
            int shortLen = raw / nblocks;
            int[] divisor = RsDivisor(eccLen);
            List<List<int>> blocks = new List<List<int>>();
            int k = 0;
            for (int i = 0; i < nblocks; i++)
            {
                int len = shortLen - eccLen + (i < nshort ? 0 : 1);
                List<int> dat = words.GetRange(k, len);
                k += len;
                int[] ecc = RsRemainder(dat, divisor);
                if (i < nshort) dat.Add(0);
                dat.AddRange(ecc);
                blocks.Add(dat);
            }
            List<int> result = new List<int>();
            for (int i = 0; i < blocks[0].Count; i++)
                for (int j = 0; j < blocks.Count; j++)
                    if (i != shortLen - eccLen || j >= nshort) result.Add(blocks[j][i]);
            return result;
        }

        private sealed class Symbol
        {
            public readonly int Size, Ver;
            public readonly bool[,] M, Fn;   // [y, x]

            public Symbol(int ver)
            {
                Ver = ver;
                Size = ver * 4 + 17;
                M = new bool[Size, Size];
                Fn = new bool[Size, Size];
            }

            private void SetFn(int x, int y, bool dark) { M[y, x] = dark; Fn[y, x] = true; }

            public void FunctionPatterns()
            {
                int n = Size;
                for (int i = 0; i < n; i++) { SetFn(6, i, i % 2 == 0); SetFn(i, 6, i % 2 == 0); }
                int[,] centres = { { 3, 3 }, { n - 4, 3 }, { 3, n - 4 } };
                for (int c = 0; c < 3; c++)
                    for (int dy = -4; dy <= 4; dy++)
                        for (int dx = -4; dx <= 4; dx++)
                        {
                            int x = centres[c, 0] + dx, y = centres[c, 1] + dy;
                            int d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                            if (x >= 0 && x < n && y >= 0 && y < n) SetFn(x, y, d != 2 && d != 4);
                        }
                int[] pos = Align[Ver - 1];
                int last = pos.Length - 1;
                for (int i = 0; i < pos.Length; i++)
                    for (int j = 0; j < pos.Length; j++)
                    {
                        if ((i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0)) continue;
                        for (int dy = -2; dy <= 2; dy++)
                            for (int dx = -2; dx <= 2; dx++)
                                SetFn(pos[i] + dx, pos[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                    }
                FormatBits(0);
                if (Ver >= 7)
                {
                    int rem = Ver;
                    for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
                    int bits = Ver << 12 | rem;
                    for (int i = 0; i < 18; i++)
                    {
                        bool bit = ((bits >> i) & 1) == 1;
                        int a = n - 11 + i % 3, b = i / 3;
                        SetFn(a, b, bit);
                        SetFn(b, a, bit);
                    }
                }
            }

            public void FormatBits(int mask)
            {
                int data = 0 << 3 | mask;   // level M = 00
                int rem = data;
                for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
                int bits = (data << 10 | rem) ^ 0x5412;
                int n = Size;
                Func<int, bool> bit = delegate(int i) { return ((bits >> i) & 1) == 1; };
                for (int i = 0; i < 6; i++) SetFn(8, i, bit(i));
                SetFn(8, 7, bit(6));
                SetFn(8, 8, bit(7));
                SetFn(7, 8, bit(8));
                for (int i = 9; i < 15; i++) SetFn(14 - i, 8, bit(i));
                for (int i = 0; i < 8; i++) SetFn(n - 1 - i, 8, bit(i));
                for (int i = 8; i < 15; i++) SetFn(8, n - 15 + i, bit(i));
                SetFn(8, n - 8, true);
            }

            public void Place(List<int> words)
            {
                int n = Size, i = 0, total = words.Count * 8;
                for (int right = n - 1; right >= 1; right -= 2)
                {
                    if (right == 6) right = 5;
                    for (int vert = 0; vert < n; vert++)
                        for (int j = 0; j < 2; j++)
                        {
                            int x = right - j;
                            bool upward = ((right + 1) & 2) == 0;
                            int y = upward ? n - 1 - vert : vert;
                            if (!Fn[y, x] && i < total)
                            {
                                M[y, x] = ((words[i >> 3] >> (7 - (i & 7))) & 1) == 1;
                                i++;
                            }
                        }
                }
            }

            public void ApplyMask(int mask)
            {
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                    {
                        if (Fn[y, x]) continue;
                        bool inv;
                        switch (mask)
                        {
                            case 0: inv = (x + y) % 2 == 0; break;
                            case 1: inv = y % 2 == 0; break;
                            case 2: inv = x % 3 == 0; break;
                            case 3: inv = (x + y) % 3 == 0; break;
                            case 4: inv = (x / 3 + y / 2) % 2 == 0; break;
                            case 5: inv = x * y % 2 + x * y % 3 == 0; break;
                            case 6: inv = (x * y % 2 + x * y % 3) % 2 == 0; break;
                            default: inv = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                        }
                        if (inv) M[y, x] = !M[y, x];
                    }
            }

            public int Penalty()
            {
                int n = Size, score = 0;
                bool[] a = { true, false, true, true, true, false, true, false, false, false, false };
                for (int pass = 0; pass < 2; pass++)
                    for (int k = 0; k < n; k++)
                    {
                        Func<int, bool> at = pass == 0 ? (Func<int, bool>)delegate(int i) { return M[k, i]; } : delegate(int i) { return M[i, k]; };
                        int run = 1;
                        for (int i = 1; i <= n; i++)
                        {
                            if (i < n && at(i) == at(i - 1)) run++;
                            else
                            {
                                if (run >= 5) score += 3 + run - 5;
                                run = 1;
                            }
                        }
                        for (int i = 0; i < n - 10; i++)
                        {
                            bool fwd = true, back = true;
                            for (int j = 0; j < 11; j++)
                            {
                                bool v = at(i + j);
                                if (v != a[j]) fwd = false;
                                if (v != a[10 - j]) back = false;
                            }
                            if (fwd) score += 40;
                            if (back) score += 40;
                        }
                    }
                for (int y = 0; y < n - 1; y++)
                    for (int x = 0; x < n - 1; x++)
                    {
                        bool c = M[y, x];
                        if (c == M[y, x + 1] && c == M[y + 1, x] && c == M[y + 1, x + 1]) score += 3;
                    }
                int dark = 0;
                foreach (bool v in M) if (v) dark++;
                score += Math.Abs(dark * 20 - n * n * 10) / (n * n) * 10;
                return score;
            }
        }

        /// <summary>The symbol of the text ([y, x], true = dark), without the quiet zone. mask -1 = the best of the 8.</summary>
        public static bool[,] Encode(string text, int mask = -1)
        {
            byte[] data = new UTF8Encoding(false).GetBytes(text);
            int ver = 1;
            while (4 + (ver <= 9 ? 8 : 16) + 8 * data.Length > DataCodewords(ver) * 8)
            {
                if (++ver > MaxVersion) throw new ArgumentException("text too long for a QR code up to version " + MaxVersion);
            }
            List<int> words = Codewords(data, ver);
            Symbol best = null;
            int bestScore = 0;
            for (int mk = mask < 0 ? 0 : mask; mk <= (mask < 0 ? 7 : mask); mk++)
            {
                Symbol s = new Symbol(ver);
                s.FunctionPatterns();
                s.Place(words);
                s.ApplyMask(mk);
                s.FormatBits(mk);
                int score = s.Penalty();
                if (best == null || score < bestScore) { best = s; bestScore = score; }
            }
            return best.M;
        }
    }
}
