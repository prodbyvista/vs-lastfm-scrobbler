// The font of the screens: Toshiba's 8x16 BIOS font (PxPlus ToshibaSat 8x16 by VileR, int10h.org, CC BY-SA 4.0).
// Its letters are outlines made of whole pixels, so they are read straight from the font file and drawn pixel by
// pixel: always sharp, at 1x, 2x, 3x... the size. C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.IO;

namespace ITunesScrobbler
{
    class PixelFont
    {
        public const int W = 8, H = 16;
        const int Unit = 100, Top = 1300;   // one pixel in the font's own measure, and where its top edge is

        readonly byte[] d;
        readonly int glyf, loca, cmap, segs;
        readonly bool longLoca;
        readonly Dictionary<char, byte[]> letters = new Dictionary<char, byte[]>();

        public PixelFont(Stream s)
        {
            d = new byte[s.Length];
            int got = 0, n;
            while (got < d.Length && (n = s.Read(d, got, d.Length - got)) > 0) got += n;

            int head = 0, map = 0;
            for (int i = 0, tables = U16(4); i < tables; i++)
            {
                int e = 12 + i * 16, at = (int)U32(e + 8);
                switch (System.Text.Encoding.ASCII.GetString(d, e, 4)) { case "glyf": glyf = at; break; case "loca": loca = at; break; case "head": head = at; break; case "cmap": map = at; break; }
            }
            longLoca = U16(head + 50) == 1;
            for (int i = 0, k = U16(map + 2); i < k; i++)
            {
                int sub = map + (int)U32(map + 4 + i * 8 + 4);
                if (U16(map + 4 + i * 8) == 3 && U16(sub) == 4) cmap = sub;   // Windows, Unicode
            }
            if (glyf == 0 || loca == 0 || cmap == 0) throw new InvalidDataException("not a font this app can read");
            segs = U16(cmap + 6) / 2;
        }

        int U16(int i) { return d[i] << 8 | d[i + 1]; }
        int S16(int i) { return (short)U16(i); }
        uint U32(int i) { return (uint)U16(i) << 16 | (uint)U16(i + 2); }

        int GlyphOf(char c)
        {
            int ends = cmap + 14, starts = ends + segs * 2 + 2, deltas = starts + segs * 2, offs = deltas + segs * 2;
            for (int i = 0; i < segs; i++)
            {
                if (c > U16(ends + i * 2)) continue;
                int first = U16(starts + i * 2);
                if (c < first) return 0;
                int off = U16(offs + i * 2), delta = U16(deltas + i * 2);
                if (off == 0) return (c + delta) & 0xFFFF;
                int g = U16(offs + i * 2 + off + (c - first) * 2);
                return g == 0 ? 0 : (g + delta) & 0xFFFF;
            }
            return 0;
        }

        // 16 bytes, one per line, the leftmost pixel in the highest bit; null when the font doesn't have the letter
        public byte[] Letter(char c)
        {
            byte[] rows;
            lock (letters)
            {
                if (letters.TryGetValue(c, out rows)) return rows;
                int g = GlyphOf(c);
                return letters[c] = g == 0 || char.IsControl(c) ? null : Read(g);
            }
        }

        public bool Has(char c) { return Letter(c) != null; }

        byte[] Read(int g)
        {
            var rows = new byte[H];
            int a = longLoca ? (int)U32(loca + g * 4) : U16(loca + g * 2) * 2, b = longLoca ? (int)U32(loca + g * 4 + 4) : U16(loca + g * 2 + 2) * 2;
            if (a == b) return rows;   // a space
            int p = glyf + a, contours = S16(p);
            if (contours <= 0) return rows;
            var ends = new int[contours];
            for (int i = 0; i < contours; i++) ends[i] = U16(p + 10 + i * 2);
            int n = ends[contours - 1] + 1;
            p += 10 + contours * 2;
            p += 2 + U16(p);   // skip the instructions

            var flags = new byte[n];
            for (int i = 0; i < n; )
            {
                byte f = d[p++]; flags[i++] = f;
                if ((f & 8) != 0) for (int k = d[p++]; k > 0; k--) flags[i++] = f;
            }
            int[] xs = Coords(flags, ref p, 2, 16), ys = Coords(flags, ref p, 4, 32);

            // a pixel is on when the outline winds around its middle
            for (int c = 0, from = 0; c < contours; from = ends[c++] + 1)
                for (int i = from; i <= ends[c]; i++)
                {
                    int j = i == ends[c] ? from : i + 1;
                    if (xs[i] != xs[j] || ys[i] == ys[j]) continue;   // only the upright edges matter
                    edges.Add(new Edge { X = xs[i], Lo = Math.Min(ys[i], ys[j]), Hi = Math.Max(ys[i], ys[j]), Dir = ys[j] > ys[i] ? 1 : -1 });
                }
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int wind = 0, my = Top - y * Unit - Unit / 2, mx = x * Unit + Unit / 2;
                    foreach (var e in edges) if (e.X < mx && e.Lo < my && my < e.Hi) wind += e.Dir;
                    if (wind != 0) rows[y] |= (byte)(0x80 >> x);
                }
            edges.Clear();
            return rows;
        }

        struct Edge { public int X, Lo, Hi, Dir; }
        readonly List<Edge> edges = new List<Edge>();

        int[] Coords(byte[] flags, ref int p, int small, int same)
        {
            var v = new int[flags.Length];
            int at = 0;
            for (int i = 0; i < v.Length; i++)
            {
                if ((flags[i] & small) != 0) { int dist = d[p++]; at += (flags[i] & same) != 0 ? dist : -dist; }
                else if ((flags[i] & same) == 0) { at += S16(p); p += 2; }
                v[i] = at;
            }
            return v;
        }
    }
}
