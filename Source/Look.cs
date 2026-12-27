// The app's look: grey-green menu windows in the style of early-2000s games, with the information on small
// glowing monitor screens set into them.
//   Theme            colours and fonts of the windows, raised / sunken edges
//   Crt              the screens: draws light on black, works out the real bloom from it, adds scanlines and dark edges
//   CrtBox           a control showing such a screen. It's drawn once and kept until its content changes; its text
//                    can be selected and copied.
//   VButton, VCheck, VRadio, VSlider, VScroll, LcdInput, VWindow   the window parts
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ITunesScrobbler
{
    // ================================================================ window colours and fonts
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(74, 87, 68);        // window
        public static readonly Color Well = Color.FromArgb(56, 66, 52);      // slider track, scrollbar track
        public static readonly Color TabBg = Color.FromArgb(65, 77, 60);     // tabs in the back
        public static readonly Color Light = Color.FromArgb(138, 151, 131);  // lit edge
        public static readonly Color Shade = Color.FromArgb(34, 41, 31);     // shaded edge
        public static readonly Color Text = Color.FromArgb(220, 227, 214);
        public static readonly Color Muted = Color.FromArgb(198, 208, 190);
        public static readonly Color Off = Color.FromArgb(146, 158, 138);    // disabled
        public static readonly Color Sel = Color.FromArgb(214, 196, 95);     // selected tab
        public static readonly Color SelBg = Color.FromArgb(140, 125, 46);   // selected menu item
        public static readonly Color SelText = Color.FromArgb(255, 248, 216);
        public static readonly Color Warn = Color.FromArgb(255, 200, 104);
        public static readonly Color Screen = Color.FromArgb(6, 24, 14);     // an unlit screen

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        // Tahoma, like the old menus (Windows has it); sizes in pixels. Shared: never dispose these.
        public static Font Ui(int px = 13, bool bold = false)
        {
            string k = px + (bold ? "b" : "");
            lock (fonts)
            {
                Font f;
                if (!fonts.TryGetValue(k, out f)) fonts[k] = f = new Font("Tahoma", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                return f;
            }
        }

        const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        public static int Width(string text, Font f) { return TextRenderer.MeasureText(text ?? "", f, Size.Empty, Flags | TextFormatFlags.SingleLine).Width; }

        public static void Draw(Graphics g, string text, Font f, Rectangle r, Color c, TextFormatFlags more = TextFormatFlags.Left)
        {
            TextRenderer.DrawText(g, text ?? "", f, r, c, Flags | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | more);
        }

        // a 1 px edge: raised (lit from the top left) or sunken
        public static void Edge(Graphics g, Rectangle r, bool raised)
        {
            using (var a = new Pen(raised ? Light : Shade)) using (var b = new Pen(raised ? Shade : Light))
            {
                g.DrawLine(a, r.X, r.Y, r.Right - 2, r.Y); g.DrawLine(a, r.X, r.Y, r.X, r.Bottom - 2);
                g.DrawLine(b, r.X, r.Bottom - 1, r.Right - 1, r.Bottom - 1); g.DrawLine(b, r.Right - 1, r.Y, r.Right - 1, r.Bottom - 1);
            }
        }

        public static void Box(Graphics g, Rectangle r, Color c, bool raised)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
            Edge(g, r, raised);
        }

        // an etched line across
        public static void Groove(Graphics g, int x1, int x2, int y)
        {
            using (var a = new Pen(Shade)) g.DrawLine(a, x1, y, x2, y);
            using (var b = new Pen(Light)) g.DrawLine(b, x1, y + 1, x2, y + 1);
        }

        // a small lit square with a soft glow around it
        public static void Led(Graphics g, int x, int y, int size, Color c)
        {
            for (int i = 4; i >= 1; i--)
                using (var b = new SolidBrush(Color.FromArgb(18, c))) g.FillRectangle(b, x - i, y - i, size + i * 2, size + i * 2);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y, size, size);
            using (var p = new Pen(Shade)) g.DrawRectangle(p, x, y, size - 1, size - 1);
        }

        // draws a tick mark by hand: no symbol font needed
        public static void Tick(Graphics g, Rectangle r, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pts = new[] { new PointF(r.X + 3.5f, r.Y + 7f), new PointF(r.X + 6f, r.Y + 10f), new PointF(r.X + 11f, r.Y + 4f) };
            using (var p = new Pen(Color.FromArgb(70, c), 5f)) g.DrawLines(p, pts);
            using (var p = new Pen(c, 2f)) g.DrawLines(p, pts);
            g.SmoothingMode = old;
        }
    }

    // ================================================================ the glowing screens
    static class Crt
    {
        public static readonly Color Hi = Color.FromArgb(180, 255, 208);     // brightest: titles, numbers
        public static readonly Color Ph = Color.FromArgb(77, 240, 143);      // normal text
        public static readonly Color Dim = Color.FromArgb(52, 172, 101);     // labels
        public static readonly Color Unlit = Color.FromArgb(5, 17, 10);      // blocks that are off
        public static readonly Color Line = Color.FromArgb(20, 66, 40);
        public static readonly Color Amber = Color.FromArgb(255, 192, 86);
        public static readonly Color Red = Color.FromArgb(255, 126, 108);

        public const int LineH = 22;   // normal text: 16 pixels high, with some room

        // ---- the pixel font, built into the .exe. All sizes are whole multiples of its 8 x 16 pixels.
        static PixelFont pixels;
        static PrivateFontCollection forTextBoxes;
        static Font boxFont;
        static readonly Dictionary<int, Font> others = new Dictionary<int, Font>();
        static readonly object gate = new object();

        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(IntPtr data, int length, IntPtr reserved, ref int count);

        static Stream FontFile() { return typeof(Crt).Assembly.GetManifestResourceStream("screen.ttf"); }

        public static PixelFont Letters
        {
            get { lock (gate) { if (pixels == null) using (var s = FontFile()) pixels = new PixelFont(s); return pixels; } }
        }

        // the same font for the text fields, which Windows draws itself
        public static Font BoxFont()
        {
            lock (gate)
            {
                if (boxFont != null) return boxFont;
                try
                {
                    using (var s = FontFile())
                    {
                        var data = new byte[s.Length];
                        int got = 0, n;
                        while (got < data.Length && (n = s.Read(data, got, data.Length - got)) > 0) got += n;
                        IntPtr mem = Marshal.AllocCoTaskMem(data.Length);   // has to stay for as long as the font is used
                        Marshal.Copy(data, 0, mem, data.Length);
                        forTextBoxes = new PrivateFontCollection();
                        forTextBoxes.AddMemoryFont(mem, data.Length);
                        int c = 0;
                        AddFontMemResourceEx(mem, data.Length, IntPtr.Zero, ref c);
                        boxFont = new Font(forTextBoxes.Families[0], 16, FontStyle.Regular, GraphicsUnit.Pixel);
                    }
                }
                catch (Exception ex) { Log.Write("The screen font isn't available for text fields: " + ex.Message); boxFont = new Font("Consolas", 15, FontStyle.Regular, GraphicsUnit.Pixel); }
                return boxFont;
            }
        }

        // letters the pixel font doesn't have (Japanese, emoji...) come from a Windows font
        static Font Other(int scale)
        {
            lock (gate)
            {
                Font f;
                if (!others.TryGetValue(scale, out f)) others[scale] = f = new Font("Segoe UI", 13 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                return f;
            }
        }

        static readonly StringFormat Tight = MakeTight();
        static StringFormat MakeTight()
        {
            var f = new StringFormat(StringFormat.GenericTypographic);
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
            return f;
        }
        static readonly Graphics ruler = Graphics.FromImage(new Bitmap(1, 1));

        static int OtherWidth(string s, int scale) { lock (ruler) return (int)Math.Ceiling(ruler.MeasureString(s, Other(scale), 10000, Tight).Width); }

        // where each letter starts (and, last, where the text ends)
        public static int[] Stops(string s, int scale = 1)
        {
            var x = new int[s.Length + 1];
            for (int i = 0; i < s.Length; )
            {
                if (Letters.Has(s[i])) { x[i + 1] = x[i] + PixelFont.W * scale; i++; continue; }
                int j = i;
                while (j < s.Length && !Letters.Has(s[j])) j++;
                for (int k = i + 1; k <= j; k++) x[k] = x[i] + (k < j && char.IsLowSurrogate(s[k]) ? x[k - 1] - x[i] : OtherWidth(s.Substring(i, k - i), scale));
                i = j;
            }
            return x;
        }

        // where the lit part of a text starts, and how wide it is (letters have some empty space around them)
        public static Rectangle Lit(string s, int scale)
        {
            int l = 0, r = 0;
            if (s != "" && Letters.Has(s[0])) { int bits = 0; foreach (var b in Letters.Letter(s[0])) bits |= b; while (l < 8 && bits != 0 && (bits & (0x80 >> l)) == 0) l++; }
            if (s != "" && Letters.Has(s[s.Length - 1])) { int bits = 0; foreach (var b in Letters.Letter(s[s.Length - 1])) bits |= b; while (r < 8 && bits != 0 && (bits & (1 << r)) == 0) r++; }
            return new Rectangle(l * scale, 0, Width(s, scale) - (l + r) * scale, PixelFont.H * scale);
        }

        public static int Width(string s, int scale = 1)
        {
            int w = 0;
            for (int i = 0; s != null && i < s.Length; )
            {
                if (Letters.Has(s[i])) { w += PixelFont.W * scale; i++; continue; }
                int j = i;
                while (j < s.Length && !Letters.Has(s[j])) j++;
                w += OtherWidth(s.Substring(i, j - i), scale);
                i = j;
            }
            return w;
        }

        // shortened with ".." when it's wider than max
        public static string Fit(string s, int max, int scale = 1)
        {
            s = s ?? "";
            if (Width(s, scale) <= max) return s;
            int n = s.Length;
            while (n > 0 && Width(s.Substring(0, n), scale) + 2 * PixelFont.W * scale > max) n--;
            if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n).TrimEnd() + "..";
        }

        // Split into lines no wider than max; words that are too long are cut. 'glue' gets what was between each
        // line and the one before it: a line break, a space, or nothing (in the middle of a word).
        public static List<string> Wrap(string s, int max, int scale = 1, List<string> glue = null)
        {
            var lines = new List<string>();
            foreach (var part in (s ?? "").Replace("\r", "").Split('\n'))
            {
                string rest = part, join = "\n";
                while (Width(rest, scale) > max)
                {
                    int n = Math.Min(rest.Length, max / (PixelFont.W * scale) + 1);   // no letter is narrower... except in the Windows font
                    while (n < rest.Length && Width(rest.Substring(0, n), scale) <= max) n++;
                    while (n > 1 && Width(rest.Substring(0, n), scale) > max) n--;
                    int cut = rest.LastIndexOf(' ', Math.Min(n, rest.Length - 1));
                    bool word = cut >= n / 3 && cut > 0;
                    if (!word) cut = !Texts.InPair(rest, n) ? n : n > 1 ? n - 1 : 2;   // never in the middle of an emoji
                    lines.Add(rest.Substring(0, cut).TrimEnd());
                    if (glue != null) glue.Add(join);
                    rest = word ? rest.Substring(cut).TrimStart() : rest.Substring(cut);
                    join = word ? " " : "";
                }
                lines.Add(rest);
                if (glue != null) glue.Add(join);
            }
            return lines;
        }

        // a piece of text waiting to be put on the screen, pixel by pixel
        internal class Piece { public string S; public int X, Y, Scale; public Color C; public Color[] Each; public Rectangle Clip; }

        // the colour of selected letters: pixels that stay dark, whatever glows around them (see Compose)
        public static readonly Color Hole = Color.FromArgb(1, 0, 0, 0);
        const int HoleBit = 1 << 24;

        internal static void DrawOther(Graphics g, string s, int x, int y, Color c, int scale)
        {
            using (var b = new SolidBrush(c == Hole ? Color.Black : c)) g.DrawString(s, Other(scale), b, x, y - scale, Tight);
        }

        // e = the part of the screen that 'src' holds
        static void Put(Piece p, Rectangle e, int w)
        {
            var clip = Rectangle.Intersect(p.Clip, e);
            int x = p.X, k = p.Scale;
            for (int i = 0; i < p.S.Length; i++, x += PixelFont.W * k)
            {
                if (x >= clip.Right) break;
                if (x + PixelFont.W * k <= clip.X) continue;
                var rows = Letters.Letter(p.S[i]);
                int color = p.C == Hole ? HoleBit : (p.Each != null ? p.Each[i] : p.C).ToArgb() & 0xFFFFFF;
                for (int y = Math.Max(p.Y, clip.Y), y2 = Math.Min(p.Y + PixelFont.H * k, clip.Bottom); y < y2; y++)
                {
                    int bits = rows[(y - p.Y) / k];
                    if (bits == 0) continue;
                    int o = (y - e.Y) * w - e.X;
                    for (int px = Math.Max(x, clip.X), px2 = Math.Min(x + PixelFont.W * k, clip.Right); px < px2; px++)
                        if ((bits & (0x80 >> (px - x) / k)) != 0) src[o + px] = color;
                }
            }
        }

        // ---- an unlit screen of a given size: a little brighter in the middle, dark towards the edges
        public class Backdrop
        {
            public readonly int W, H;
            public readonly int[] Px;       // background colour
            public readonly int[] Fx, Fy;   // how dark the edges are (0..256)
            public Backdrop(int w, int h, bool glass)
            {
                W = w; H = h; Px = new int[w * h]; Fx = Edge(w); Fy = Edge(h);
                float cx = w * .5f, cy = h * .45f, rx = w * .707f, ry = h * .778f;
                for (int y = 0; y < h; y++)
                {
                    // a faint reflection on the upper part of the glass
                    float gl = glass && y < h * .42f ? .05f - .038f * y / (h * .42f) : 0;
                    for (int x = 0; x < w; x++)
                    {
                        float dx = (x - cx) / rx, dy = (y - cy) / ry, t = Math.Min(1f, (float)Math.Sqrt(dx * dx + dy * dy));
                        float r, g, b;
                        if (t < .55f) { t /= .55f; r = 12 - 6 * t; g = 42 - 18 * t; b = 25 - 11 * t; }
                        else { t = (t - .55f) / .45f; r = 6 - 4 * t; g = 24 - 15 * t; b = 14 - 9 * t; }
                        r += (210 - r) * gl; g += (255 - g) * gl; b += (225 - b) * gl;
                        Px[y * w + x] = ((int)(r + .5f) << 16) | ((int)(g + .5f) << 8) | (int)(b + .5f);
                    }
                }
            }
            static int[] Edge(int n)
            {
                var f = new int[n];
                for (int i = 0; i < n; i++)
                {
                    float d = Math.Min(i, n - 1 - i) + .5f;
                    double soft = 1 - .30 * Math.Exp(-d * d / 200.0), near = 1 - .38 * Math.Exp(-d * d / 7.0);
                    f[i] = (int)(256 * soft * near);
                }
                return f;
            }
        }

        // ---- light -> screen
        static int[] src = new int[0], hr = new int[0], hg = new int[0], hb = new int[0], qr = new int[0], qg = new int[0], qb = new int[0], tmp = new int[0];
        const int Reach = 26;   // how far the bloom spreads

        static void Need(ref int[] a, int n) { if (a.Length < n) a = new int[n]; }

        // gives the working memory back when the windows close
        public static void Free() { lock (gate) { src = hr = hg = hb = qr = qg = qb = tmp = new int[0]; } }

        // Draws the part r of a screen into dst. 'draw' paints light on black; images it adds go on top without glowing.
        public static void Render(Bitmap dst, Backdrop bd, Rectangle r, Action<CrtG> draw, CrtPick picked = null)
        {
            r.Intersect(new Rectangle(0, 0, bd.W, bd.H));
            if (r.Width <= 0 || r.Height <= 0) return;
            var e = r; e.Inflate(Reach, Reach); e.Intersect(new Rectangle(0, 0, bd.W, bd.H));
            int w = e.Width, h = e.Height;
            var images = new List<KeyValuePair<Rectangle, Image>>();
            var pieces = new List<Piece>();
            lock (gate)
            {
                using (var lit = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    using (var g = Graphics.FromImage(lit))
                    {
                        g.Clear(Color.Black);
                        g.TranslateTransform(-e.X, -e.Y);
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        draw(new CrtG(g, e, images, pieces, null, picked));
                    }
                    Need(ref src, w * h);
                    var d = lit.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), src, y * w, w);
                    lit.UnlockBits(d);
                    for (int i = w * h - 1; i >= 0; i--) src[i] &= 0xFFFFFF;
                }
                foreach (var p in pieces) Put(p, e, w);
                Bloom(w, h);
                Compose(dst, bd, r, e);
            }
            if (images.Count == 0) return;
            using (var g = Graphics.FromImage(dst))
            {
                g.SetClip(r);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                foreach (var im in images) g.DrawImage(im.Value, im.Key);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                // the pictures are behind the same glass: scanlines go over them too, just lighter
                using (var b = new SolidBrush(Color.FromArgb(34, 0, 0, 0)))
                    foreach (var im in images)
                        for (int y = im.Key.Y + (3 - im.Key.Y % 3) % 3; y < im.Key.Bottom; y += 3) g.FillRectangle(b, im.Key.X, y, im.Key.Width, 1);
            }
        }

        // two blurs of the light, a tight one and a wide one, worked out at half and quarter size
        static void Bloom(int w, int h)
        {
            int hw = (w + 1) / 2, hh = (h + 1) / 2, qw = (hw + 1) / 2, qh = (hh + 1) / 2;
            Need(ref hr, hw * hh); Need(ref hg, hw * hh); Need(ref hb, hw * hh); Need(ref tmp, hw * hh);
            Need(ref qr, qw * qh); Need(ref qg, qw * qh); Need(ref qb, qw * qh);
            for (int y = 0; y < hh; y++)
            {
                int a = y * 2 * w, b = Math.Min(y * 2 + 1, h - 1) * w;
                for (int x = 0; x < hw; x++)
                {
                    int x0 = x * 2, x1 = Math.Min(x0 + 1, w - 1);
                    int p = src[a + x0], q = src[a + x1], s = src[b + x0], t = src[b + x1], i = y * hw + x;
                    // 4x the value: keeps some precision through the blurs
                    hr[i] = ((p >> 16) & 255) + ((q >> 16) & 255) + ((s >> 16) & 255) + ((t >> 16) & 255);
                    hg[i] = ((p >> 8) & 255) + ((q >> 8) & 255) + ((s >> 8) & 255) + ((t >> 8) & 255);
                    hb[i] = (p & 255) + (q & 255) + (s & 255) + (t & 255);
                }
            }
            One(hr, qr, hw, hh, qw, qh); One(hg, qg, hw, hh, qw, qh); One(hb, qb, hw, hh, qw, qh);
        }

        static void One(int[] half, int[] quarter, int hw, int hh, int qw, int qh)
        {
            for (int y = 0; y < qh; y++)
            {
                int a = y * 2 * hw, b = Math.Min(y * 2 + 1, hh - 1) * hw;
                for (int x = 0; x < qw; x++) { int x0 = x * 2, x1 = Math.Min(x0 + 1, hw - 1); quarter[y * qw + x] = (half[a + x0] + half[a + x1] + half[b + x0] + half[b + x1]) >> 2; }
            }
            Blur(half, hw, hh, 2); Blur(half, hw, hh, 1);
            Blur(quarter, qw, qh, 2); Blur(quarter, qw, qh, 2); Blur(quarter, qw, qh, 2);
            // both together, still at half size (tight x 0.62, wide x 0.62)
            for (int y = 0; y < hh; y++)
            {
                int qy = y >> 1, qy2 = Math.Max(0, Math.Min(qh - 1, qy + ((y & 1) == 0 ? -1 : 1)));
                for (int x = 0; x < hw; x++)
                {
                    int qx = x >> 1, qx2 = Math.Max(0, Math.Min(qw - 1, qx + ((x & 1) == 0 ? -1 : 1)));
                    int wide = (9 * quarter[qy * qw + qx] + 3 * quarter[qy * qw + qx2] + 3 * quarter[qy2 * qw + qx] + quarter[qy2 * qw + qx2]) >> 4;
                    int i = y * hw + x;
                    half[i] = (half[i] * 158 + wide * 158) >> 8;
                }
            }
        }

        // box blur, sideways and then down
        static void Blur(int[] a, int w, int h, int r)
        {
            int n = r * 2 + 1, mul = 65536 / n;
            for (int y = 0; y < h; y++)
            {
                int o = y * w, sum = a[o] * (r + 1);
                for (int i = 1; i <= r; i++) sum += a[o + Math.Min(i, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[o + x] = (int)(((long)sum * mul) >> 16);
                    sum += a[o + Math.Min(x + r + 1, w - 1)] - a[o + Math.Max(x - r, 0)];
                }
            }
            for (int x = 0; x < w; x++)
            {
                int sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    a[y * w + x] = (int)(((long)sum * mul) >> 16);
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            }
        }

        static void Compose(Bitmap dst, Backdrop bd, Rectangle r, Rectangle e)
        {
            int w = e.Width, h = e.Height, hw = (w + 1) / 2, hh = (h + 1) / 2;
            var row = new int[r.Width];
            var d = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
            for (int yy = 0; yy < r.Height; yy++)
            {
                int sy = r.Y + yy, y = sy - e.Y;
                int h0 = (y >> 1) * hw, h1 = Math.Max(0, Math.Min(hh - 1, (y >> 1) + ((y & 1) == 0 ? -1 : 1))) * hw;
                int fy = bd.Fy[sy] * (sy % 3 == 0 ? 205 : 256) >> 8;   // every third line is darker: scanlines
                for (int xx = 0; xx < r.Width; xx++)
                {
                    int sx = r.X + xx, x = sx - e.X;
                    int a = x >> 1, b = Math.Max(0, Math.Min(hw - 1, a + ((x & 1) == 0 ? -1 : 1)));
                    int p = src[y * w + x], q = bd.Px[sy * bd.W + sx];
                    if ((p & HoleBit) != 0) { row[xx] = unchecked((int)0xFF000000) | 0x020C06; continue; }
                    // the bloom, smoothly enlarged (sums of 16, values are 4x: >> 6)
                    int br = (9 * hr[h0 + a] + 3 * hr[h0 + b] + 3 * hr[h1 + a] + hr[h1 + b]) >> 6;
                    int bg = (9 * hg[h0 + a] + 3 * hg[h0 + b] + 3 * hg[h1 + a] + hg[h1 + b]) >> 6;
                    int bb = (9 * hb[h0 + a] + 3 * hb[h0 + b] + 3 * hb[h1 + a] + hb[h1 + b]) >> 6;
                    int cr = ((p >> 16) & 255) + ((q >> 16) & 255) + br, cg = ((p >> 8) & 255) + ((q >> 8) & 255) + bg, cb = (p & 255) + (q & 255) + bb;
                    int top = cr > cg ? cr : cg; if (cb > top) top = cb;
                    if (top > 255) { cr = cr * 255 / top; cg = cg * 255 / top; cb = cb * 255 / top; }   // too bright: keep the hue
                    int f = bd.Fx[sx] * fy >> 8;
                    row[xx] = unchecked((int)0xFF000000) | (cr * f >> 8) << 16 | (cg * f >> 8) << 8 | (cb * f >> 8);
                }
                Marshal.Copy(row, 0, new IntPtr(d.Scan0.ToInt64() + (long)sy * d.Stride + r.X * 4), r.Width);
            }
            dst.UnlockBits(d);
        }
    }

    // a piece of text on a screen that can be selected. Glue = what comes before it when it continues the line above
    // (null: it's a line of its own).
    class CrtRun
    {
        public string S, Glue; public int X, Y, H, Scale;
        int[] stops;
        public int[] Stops { get { return stops ?? (stops = Crt.Stops(S, Scale)); } }
        public int Right { get { return X + Stops[S.Length]; } }
    }

    // which letters are selected, by where their text stands: (x, y) -> first and last
    class CrtPick : Dictionary<Point, Point> { }

    // what a screen's content is drawn with
    class CrtG
    {
        public readonly Graphics G;
        public Rectangle Clip;            // only this part is needed right now
        readonly List<KeyValuePair<Rectangle, Image>> images;
        readonly List<Crt.Piece> pieces;
        readonly List<CrtRun> runs;       // set when only the texts are wanted, nothing is drawn then
        readonly CrtPick picked;
        static readonly Color PickBg = Color.FromArgb(44, 158, 92);

        public CrtG(Graphics g, Rectangle clip, List<KeyValuePair<Rectangle, Image>> list, List<Crt.Piece> text, List<CrtRun> collect, CrtPick pick)
        { G = g; Clip = clip; images = list; pieces = text; runs = collect; picked = pick; }

        public bool Collecting { get { return runs != null; } }

        // y = the top of the line; the letters stand in the middle of it. Without 'copy' the text can't be selected.
        public void Text(string s, int x, int y, Color c, int scale = 1, int lineH = Crt.LineH, string glue = null, bool copy = true, Color[] each = null)
        {
            if (string.IsNullOrEmpty(s) || y > Clip.Bottom || y + lineH < Clip.Top) return;
            if (runs != null) { if (copy) runs.Add(new CrtRun { S = s, X = x, Y = y, H = lineH, Scale = scale, Glue = glue }); return; }
            int top = y + (lineH - PixelFont.H * scale) / 2;
            Point p;
            if (picked == null || !copy || !picked.TryGetValue(new Point(x, y), out p)) { Part(s, x, top, c, scale, each); return; }

            // the selected part: dark letters on a lit background, like on an old terminal
            var at = Crt.Stops(s, scale);
            int a = Math.Max(0, Math.Min(p.X, s.Length)), b = Math.Max(a, Math.Min(p.Y, s.Length));
            Fill(new Rectangle(x + at[a], Math.Max(y, top - 2), at[b] - at[a], Math.Min(lineH, PixelFont.H * scale + 4)), PickBg);
            Part(s.Substring(0, a), x, top, c, scale, Cut(each, 0, a));
            Part(s.Substring(a, b - a), x + at[a], top, Crt.Hole, scale, null);
            Part(s.Substring(b), x + at[b], top, c, scale, Cut(each, b, s.Length));
        }

        static Color[] Cut(Color[] c, int a, int b) { if (c == null) return null; var r = new Color[b - a]; Array.Copy(c, a, r, 0, b - a); return r; }

        void Part(string s, int x, int top, Color c, int scale, Color[] each)
        {
            for (int i = 0; i < s.Length; )
            {
                bool own = Crt.Letters.Has(s[i]);
                int j = i;
                while (j < s.Length && Crt.Letters.Has(s[j]) == own) j++;
                string run = s.Substring(i, j - i);
                if (own) pieces.Add(new Crt.Piece { S = run, X = x, Y = top, Scale = scale, C = c, Each = Cut(each, i, j), Clip = Clip });
                else Crt.DrawOther(G, run, x, top, c, scale);
                x += Crt.Width(run, scale);
                i = j;
            }
        }

        public void Right(string s, int right, int y, Color c, int scale = 1, int lineH = Crt.LineH) { Text(s, right - Crt.Width(s, scale), y, c, scale, lineH); }

        // draws something that mustn't show outside of r
        public void Within(Rectangle r, Action what)
        {
            if (runs != null) { what(); return; }
            var old = Clip;
            var state = G.Save();
            G.SetClip(r, CombineMode.Intersect);
            Clip = Rectangle.Intersect(Clip, r);
            if (Clip.Width > 0 && Clip.Height > 0) what();
            G.Restore(state);
            Clip = old;
        }

        public void Fill(Rectangle r, Color c) { if (runs == null && r.IntersectsWith(Clip)) using (var b = new SolidBrush(c)) G.FillRectangle(b, r); }
        public void Frame(Rectangle r, Color c) { if (runs == null && r.IntersectsWith(Clip)) using (var p = new Pen(c)) G.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1); }
        public void Image(Image img, Rectangle r) { if (runs == null && r.IntersectsWith(Clip)) images.Add(new KeyValuePair<Rectangle, Image>(r, img)); }

        // "....." between a name and its number, or "- - -" across a list
        public void Dots(int x1, int x2, int y, int size = 2, int step = 5)
        {
            if (runs != null || x2 <= x1 || y > Clip.Bottom || y + size < Clip.Top) return;
            using (var b = new SolidBrush(Crt.Line)) for (int x = x2 - size; x >= x1; x -= step) G.FillRectangle(b, x, y, size, 2);
        }

        // the cover, or the first letter in a frame while it loads / when there is none
        public void Cover(Image img, string letter, Rectangle r, int scale)
        {
            if (img != null) { Image(img, r); return; }
            Frame(r, Crt.Line);
            string s = string.IsNullOrEmpty(letter) ? "?" : letter.Substring(0, 1).ToUpperInvariant();
            Text(s, r.X + (r.Width - Crt.Width(s, scale)) / 2, r.Y, Crt.Dim, scale, r.Height, null, false);
        }

        // the row of blocks used for progress
        public void Blocks(Rectangle r, int count, double part)
        {
            for (int i = 0; i < count; i++)
            {
                int x0 = r.X + (r.Width + 2) * i / count, x1 = r.X + (r.Width + 2) * (i + 1) / count - 2;
                Fill(new Rectangle(x0, r.Y, x1 - x0, r.Height), i < part * count - .001 ? Crt.Ph : Crt.Unlit);
            }
        }
    }

    // A screen set into a window. Its text can be selected with the mouse (double-click: a word, triple-click: a line)
    // and copied with Ctrl+C or the right-click menu.
    class CrtBox : Control
    {
        readonly bool canSelect;
        Crt.Backdrop back;
        Bitmap shown;
        bool stale = true;
        public Action<CrtG> Content;

        // for content that is longer than the screen: its scrollbar, and how many pixels one step of it is
        public VScroll Bar;
        public int BarUnit = 1;
        int ScrollY { get { return Bar == null ? 0 : Bar.Pos * BarUnit; } }

        public CrtBox(bool select = true)
        {
            canSelect = select;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, select);
            SetStyle(ControlStyles.StandardDoubleClick, false);   // clicks are counted here
            BackColor = Theme.Screen; TabStop = false;
            drag.Tick += (s, e) => DragOn();
        }

        protected virtual void DrawScreen(CrtG g) { if (Content != null) Content(g); }

        public void Redraw()
        {
            stale = true; lines = null;
            // other text where the selection was: it's no longer what was picked
            if (HasSelection && TextOf(from, to) != pickedText) ClearSelection(); else if (HasSelection) MarkPicked();
            Invalidate();
        }

        // only this part changed: much less work than the whole screen
        public void Redraw(Rectangle part)
        {
            if (stale || shown == null) { Redraw(); return; }
            Crt.Render(shown, back, part, DrawScreen, picked);
            Invalidate(part);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            if (shown == null || shown.Width != Width || shown.Height != Height)
            {
                if (shown != null) shown.Dispose();
                shown = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
                back = new Crt.Backdrop(Width, Height, true);
                stale = true;
            }
            if (stale) { stale = false; Crt.Render(shown, back, new Rectangle(0, 0, Width, Height), DrawScreen, picked); }
            e.Graphics.DrawImage(shown, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            Theme.Edge(e.Graphics, new Rectangle(0, 0, Width, Height), false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                drag.Dispose();
                if (active == this) active = null;
                if (shown != null) { shown.Dispose(); shown = null; }
            }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- selecting text
        // Places are kept relative to the content, not the screen, so scrolling doesn't disturb them:
        // Y = the top of a line of text, X = pixels from the left.
        struct Spot : IComparable<Spot>
        {
            public int X, Y;
            public Spot(int x, int y) { X = x; Y = y; }
            public int CompareTo(Spot o) { return Y != o.Y ? Y.CompareTo(o.Y) : X.CompareTo(o.X); }
        }
        class TextLine { public int Y, Bottom; public List<CrtRun> Runs = new List<CrtRun>(); }

        static CrtBox active;        // only one screen at a time has a selection
        static ContextMenuStrip menu;
        List<TextLine> lines;        // all the text of the content; worked out when it's needed
        Spot from, to, anchor, anchorEnd;
        string pickedText = "";
        CrtPick picked;
        readonly Timer drag = new Timer { Interval = 40 };   // runs only while the mouse button is down
        int clicks, clickAt;
        Point clickPos;

        public bool HasSelection { get { return picked != null; } }
        public string SelectedText { get { return pickedText; } }

        List<TextLine> Lines()
        {
            if (lines != null) return lines;
            var runs = new List<CrtRun>();
            int sy = ScrollY, all = Bar == null ? Height : (Bar.Max + 2) * BarUnit + Height;
            using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b)) DrawScreen(new CrtG(g, new Rectangle(0, -sy, Width, all), null, null, runs, null));
            lines = new List<TextLine>();
            TextLine l = null;
            foreach (var r in runs.OrderBy(q => q.Y + q.H / 2).ThenBy(q => q.X))
            {
                r.Y += sy;
                if (l == null || r.Y + r.H / 2 >= l.Bottom) lines.Add(l = new TextLine { Y = r.Y, Bottom = r.Y + r.H });
                l.Runs.Add(r);
            }
            foreach (var x in lines) x.Runs.Sort((m, n) => m.X.CompareTo(n.X));
            return lines;
        }

        TextLine LineAt(int y)
        {
            TextLine best = null; int dist = int.MaxValue;
            foreach (var l in Lines())
            {
                int d = y < l.Y ? l.Y - y : y >= l.Bottom ? y - l.Bottom + 1 : 0;
                if (d < dist) { best = l; dist = d; }
            }
            return best;
        }

        // the gap between two letters that is closest to the mouse
        Spot SpotAt(Point p)
        {
            var l = LineAt(p.Y + ScrollY);
            if (l == null) return new Spot(0, 0);
            foreach (var r in l.Runs)
                if (p.X >= r.X && p.X < r.Right)
                {
                    int best = 0;
                    for (int i = 1; i < r.Stops.Length; i++) if (!Texts.InPair(r.S, i) && Math.Abs(r.X + r.Stops[i] - p.X) < Math.Abs(r.X + r.Stops[best] - p.X)) best = i;
                    return new Spot(r.X + r.Stops[best], l.Y);
                }
            return new Spot(Math.Max(0, p.X), l.Y);
        }

        bool OverText(Point p)
        {
            int y = p.Y + ScrollY;
            foreach (var l in Lines()) if (y >= l.Y && y < l.Bottom) foreach (var r in l.Runs) if (y >= r.Y && y < r.Y + r.H && p.X >= r.X - 2 && p.X < r.Right + 2) return true;
            return false;
        }

        // which letters of a run are between two places
        static bool Within(TextLine l, CrtRun r, Spot a, Spot b, out int i, out int j)
        {
            i = 0; j = r.S.Length;
            if (l.Y < a.Y || l.Y > b.Y) { j = 0; return false; }
            if (l.Y == a.Y) while (i < r.S.Length && r.X + r.Stops[i] < a.X) i++;
            if (l.Y == b.Y) while (j > i && r.X + r.Stops[j] > b.X) j--;
            if (Texts.InPair(r.S, i)) i++;
            if (Texts.InPair(r.S, j)) j--;
            return j > i;
        }

        string TextOf(Spot a, Spot b)
        {
            var t = new StringBuilder();
            foreach (var l in Lines())
            {
                int end = -1, i, j;
                foreach (var r in l.Runs)
                {
                    if (!Within(l, r, a, b, out i, out j)) continue;
                    if (end >= 0) { int gap = r.X + r.Stops[i] - end; t.Append(gap <= 1 ? "" : gap < PixelFont.W * 3 ? " " : "\t"); }   // columns: a tab between them
                    else if (t.Length > 0) t.Append(r.Glue == null || r.Glue == "\n" ? "\r\n" : r.Glue);                          // a wrapped line goes back together
                    t.Append(r.S, i, j - i);
                    end = r.X + r.Stops[j];
                }
                if (end >= 0) while (t.Length > 0 && t[t.Length - 1] == ' ') t.Length--;   // no spaces at the end of a line
            }
            return t.ToString();
        }

        void MarkPicked()
        {
            var now = new CrtPick();
            int i, j, sy = ScrollY;
            foreach (var l in Lines()) foreach (var r in l.Runs) if (Within(l, r, from, to, out i, out j)) now[new Point(r.X, r.Y - sy)] = new Point(i, j);
            picked = now.Count > 0 ? now : null;
        }

        void Select(Spot a, Spot b)
        {
            if (a.CompareTo(b) > 0) { var x = a; a = b; b = x; }
            if (HasSelection && a.CompareTo(from) == 0 && b.CompareTo(to) == 0) return;
            if (active != this) { if (active != null) active.ClearSelection(); active = this; }
            // redraw just the lines where something changes
            int y1 = a.Y, y2 = b.Y;
            if (HasSelection)
            {
                bool sameA = a.CompareTo(from) == 0, sameB = b.CompareTo(to) == 0;
                y1 = sameA ? Math.Min(b.Y, to.Y) : Math.Min(a.Y, from.Y); y2 = sameB ? Math.Max(a.Y, from.Y) : Math.Max(b.Y, to.Y);
            }
            from = a; to = b;
            MarkPicked();
            pickedText = HasSelection ? TextOf(from, to) : "";
            RedrawLines(y1, y2);
        }

        void RedrawLines(int y1, int y2)
        {
            int bottom = y2 + 24;
            foreach (var l in Lines()) if (l.Y == y2) bottom = l.Bottom;
            var r = Rectangle.Intersect(new Rectangle(0, y1 - ScrollY - 20, Width, bottom - y1 + 40), new Rectangle(0, 0, Width, Height));   // with the glow around it
            if (r.Height > 0 && !stale) Redraw(r); else Invalidate();
        }

        public void ClearSelection()
        {
            if (picked == null) return;
            picked = null; pickedText = "";
            if (active == this) active = null;
            RedrawLines(from.Y, to.Y);
        }

        public void SelectAll() { var l = Lines(); if (l.Count > 0) Select(new Spot(0, l[0].Y), new Spot(int.MaxValue, l[l.Count - 1].Y)); }

        public void CopySelection() { if (pickedText != "") try { Clipboard.SetText(pickedText); } catch { } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!canSelect) return;
            Focus();
            if (e.Button == MouseButtons.Right) { ShowMenu(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;

            bool again = Environment.TickCount - clickAt < SystemInformation.DoubleClickTime && Math.Abs(e.X - clickPos.X) < 5 && Math.Abs(e.Y - clickPos.Y) < 5;
            clicks = again ? clicks % 3 + 1 : 1; clickAt = Environment.TickCount; clickPos = e.Location;
            var s = SpotAt(e.Location);
            if (clicks == 1)
            {
                if ((ModifierKeys & Keys.Shift) != 0 && HasSelection) { Select(anchor, s); }
                else { ClearSelection(); anchor = anchorEnd = s; }
            }
            else { Around(e.Location, clicks == 3, out anchor, out anchorEnd); Select(anchor, anchorEnd); }
            drag.Start();
        }

        // the word or the whole line under the mouse
        void Around(Point p, bool line, out Spot a, out Spot b)
        {
            a = b = SpotAt(p);
            var l = LineAt(p.Y + ScrollY);
            if (l == null) return;
            if (line) { a = new Spot(0, l.Y); b = new Spot(int.MaxValue, l.Y); return; }
            foreach (var r in l.Runs)
            {
                if (p.X < r.X || p.X >= r.Right) continue;
                int i = 0;
                while (i < r.S.Length - 1 && r.X + r.Stops[i + 1] <= p.X) i++;
                int x = i, y = i + 1;
                if (r.S[i] != ' ') { while (x > 0 && r.S[x - 1] != ' ') x--; while (y < r.S.Length && r.S[y] != ' ') y++; }
                a = new Spot(r.X + r.Stops[x], l.Y); b = new Spot(r.X + r.Stops[y], l.Y);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!canSelect) return;
            if (drag.Enabled) DragTo(e.Location);
            else Cursor = OverText(e.Location) ? Cursors.IBeam : Cursors.Default;
        }

        void DragTo(Point p)
        {
            Spot a = SpotAt(p), b = a;
            if (clicks > 1) Around(p, clicks == 3, out a, out b);   // goes on by whole words or lines
            Select(a.CompareTo(anchor) < 0 ? a : anchor, b.CompareTo(anchorEnd) > 0 ? b : anchorEnd);
        }

        // held above or below the screen: scroll on
        void DragOn()
        {
            if ((MouseButtons & MouseButtons.Left) == 0) { drag.Stop(); return; }
            var p = PointToClient(MousePosition);
            if (Bar == null || (p.Y >= 0 && p.Y < Height)) return;
            int far = p.Y < 0 ? p.Y : p.Y - Height + 1;
            Bar.Go(Bar.Pos + Math.Sign(far) * Math.Max(1, (6 + Math.Min(40, Math.Abs(far))) / BarUnit));
            DragTo(new Point(p.X, Math.Max(2, Math.Min(Height - 3, p.Y))));
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag.Stop(); }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (canSelect)
            {
                if (k == (Keys.Control | Keys.C) || k == (Keys.Control | Keys.Insert)) { CopySelection(); return true; }
                if (k == (Keys.Control | Keys.A)) { SelectAll(); return true; }
                if (k == Keys.Escape && HasSelection) { ClearSelection(); return true; }
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        static CrtBox menuFor;
        void ShowMenu(Point p)
        {
            menuFor = this;
            if (menu == null)
            {
                menu = new ContextMenuStrip { Renderer = new VMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = false, Font = Theme.Ui() };
                var copy = new ToolStripMenuItem("Copy") { Padding = new Padding(0, 4, 0, 4) };
                var all = new ToolStripMenuItem("Select all") { Padding = new Padding(0, 4, 0, 4) };
                copy.Click += (s, e) => menuFor.CopySelection();
                all.Click += (s, e) => menuFor.SelectAll();
                menu.Items.Add(copy); menu.Items.Add(all);
            }
            menu.Items[0].Enabled = HasSelection;
            menu.Show(this, p);
        }
    }

    // ================================================================ window parts
    class VButton : Button
    {
        bool over, down;
        Color accent = Theme.Text;
        public Color Accent { set { accent = value; Invalidate(); } }

        public VButton(string text, int width = 0)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand;
            Caption(text, width);
        }

        public void Caption(string text, int width = 0) { Text = text; Size = new Size(width > 0 ? width : Theme.Width(text, Font) + 28, 26); Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool press = down && over;
            var r = ClientRectangle;
            Theme.Box(e.Graphics, r, press ? Theme.TabBg : Theme.Bg, !press);
            int o = press ? 1 : 0;
            Theme.Draw(e.Graphics, Text, Font, new Rectangle(14 + o, o, r.Width - 16, r.Height - 1), !Enabled ? Theme.Off : over ? Color.White : accent);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) e.Graphics.DrawRectangle(p, 3, 3, r.Width - 7, r.Height - 7);
        }
    }

    // a checkbox with an optional explanation under it
    class VCheck : CheckBox
    {
        string sub = "";
        bool over;
        Color subColor = Theme.Muted;
        public Color SubColor { set { subColor = value; Invalidate(); } }
        public string Sub { set { sub = value ?? ""; Fit(); Invalidate(); } }

        public VCheck(string text, bool on, string explain = "")
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand; AutoSize = false;
            Text = text; Checked = on; Sub = explain;
        }

        void Fit() { Size = new Size(25 + Math.Max(Theme.Width(Text, Font), Theme.Width(sub, Font)) + 4, sub == "" ? 18 : 37); }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var box = new Rectangle(0, 1, 15, 15);
            Theme.Box(g, box, Theme.Screen, false);
            if (Checked) Theme.Tick(g, box, Color.FromArgb(92, 255, 157));
            Theme.Draw(g, Text, Font, new Rectangle(25, 0, Width - 25, 17), over ? Color.White : Theme.Text);
            if (sub != "") Theme.Draw(g, sub, Font, new Rectangle(25, 19, Width - 25, 17), subColor);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 22, 0, Width - 23, 17);
        }
    }

    class VRadio : RadioButton
    {
        bool over;
        public VRadio(string text, bool on)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand; AutoSize = false; Checked = on;
            Caption(text);
        }
        public void Caption(string text) { if (Text == text) return; Text = text; Size = new Size(20 + Theme.Width(text, Font) + 4, 18); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Screen)) g.FillEllipse(b, 1, 2, 12, 12);
            using (var p = new Pen(Theme.Shade)) g.DrawArc(p, 1, 2, 12, 12, 135, 180);
            using (var p = new Pen(Theme.Light)) g.DrawArc(p, 1, 2, 12, 12, -45, 180);
            if (Checked)
            {
                using (var b = new SolidBrush(Color.FromArgb(70, 92, 255, 157))) g.FillEllipse(b, 3, 4, 8, 8);
                using (var b = new SolidBrush(Color.FromArgb(92, 255, 157))) g.FillEllipse(b, 4.5f, 5.5f, 5, 5);
            }
            g.SmoothingMode = SmoothingMode.Default;
            Theme.Draw(g, Text, Font, new Rectangle(20, 0, Width - 20, 17), over ? Color.White : Checked ? Theme.Text : Theme.Muted);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 17, 0, Width - 18, 17);
        }
    }

    // a slider with a mark for each of its steps
    class VSlider : Control
    {
        readonly long[] steps;
        long value;
        bool drag;
        public event Action Moved;

        public VSlider(long[] values, long start)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.Selectable, true);
            steps = values; value = start; Cursor = Cursors.Hand; TabStop = true; Height = 24;
        }

        public long Value { get { return value; } set { if (this.value == value) return; this.value = value; Invalidate(); } }

        int X(double pos) { return 4 + (int)Math.Round((Width - 9) * pos / (steps.Length - 1)); }

        // typed values can sit between two marks
        double Pos()
        {
            if (value <= steps[0]) return 0;
            for (int i = 1; i < steps.Length; i++) if (value <= steps[i]) return i - 1 + (value - steps[i - 1]) / (double)(steps[i] - steps[i - 1]);
            return steps.Length - 1;
        }

        void Set(int i)
        {
            i = Math.Max(0, Math.Min(steps.Length - 1, i));
            if (steps[i] == value) return;
            Value = steps[i];
            if (Moved != null) Moved();
        }

        int At(int x) { return (int)Math.Round((x - 4) * (steps.Length - 1) / (double)Math.Max(1, Width - 9)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); drag = true; Set(At(e.X)); } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) Set(At(e.X)); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double p = Pos();
            if (e.KeyCode == Keys.Left) Set((int)Math.Ceiling(p) - 1);
            else if (e.KeyCode == Keys.Right) Set((int)Math.Floor(p) + 1);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            Theme.Box(g, new Rectangle(0, 6, Width, 4), Theme.Well, false);
            using (var p = new Pen(Theme.Muted)) for (int i = 0; i < steps.Length; i++) g.DrawLine(p, X(i), 18, X(i), 22);
            Theme.Box(g, new Rectangle(X(Pos()) - 4, 0, 9, 16), Focused && ShowFocusCues ? Theme.Off : Theme.Bg, true);
        }
    }

    // the scrollbar next to a screen, with arrow buttons
    class VScroll : Control
    {
        int max, page, pos, dragY, dragPos, held;   // held: -1 / 1 while an arrow is pressed
        bool drag;
        readonly Timer repeat = new Timer { Interval = 60 };
        int wait;
        public int Step = 3;
        public event Action Moved;
        const int B = 17;

        public VScroll()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            Width = B; TabStop = false;
            repeat.Tick += (s, e) => { if (wait > 0) wait--; else Go(pos + held * Step); };
        }

        public int Pos { get { return pos; } }
        public int Max { get { return max; } }
        public bool AtEnd { get { return pos >= max - page; } }

        public void Set(int content, int visible, int at)
        {
            max = content; page = visible; pos = Math.Max(0, Math.Min(at, Math.Max(0, max - page)));
            Invalidate();
        }

        public void Go(int p)
        {
            p = Math.Max(0, Math.Min(p, Math.Max(0, max - page)));
            if (p == pos) return;
            pos = p; Invalidate();
            if (Moved != null) Moved();
        }

        public void Wheel(int delta) { Go(pos - Math.Sign(delta) * Step * 3); }

        Rectangle Thumb()
        {
            if (page <= 0 || max <= page) return Rectangle.Empty;
            int track = Height - B * 2, th = Math.Max(Math.Min(24, track), (int)((long)track * page / max));
            return new Rectangle(0, B + (int)((long)(track - th) * pos / (max - page)), Width, th);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var t = Thumb();
            if (e.Button != MouseButtons.Left || t.IsEmpty) return;
            if (e.Y < B || e.Y >= Height - B) { held = e.Y < B ? -1 : 1; wait = 5; Go(pos + held * Step); repeat.Start(); Invalidate(); }
            else if (t.Contains(e.Location)) { drag = true; dragY = e.Y; dragPos = pos; }
            else Go(pos + (e.Y < t.Y ? -page : page) * 9 / 10);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag) Go(dragPos + (int)((long)(e.Y - dragY) * (max - page) / Math.Max(1, Height - B * 2 - Thumb().Height)));
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; held = 0; repeat.Stop(); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Well);
            for (int i = -1; i <= 1; i += 2)
            {
                var r = new Rectangle(0, i < 0 ? 0 : Height - B, Width, B);
                Theme.Box(g, r, Theme.Bg, held != i);
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                using (var p = new Pen(Theme.Text)) for (int k = 0; k < 4; k++) g.DrawLine(p, cx - k, cy + i * (2 - k), cx + k + (k == 0 ? .01f : 0), cy + i * (2 - k));
            }
            var t = Thumb();
            if (!t.IsEmpty) Theme.Box(g, t, Theme.Bg, true);
        }

        protected override void Dispose(bool disposing) { if (disposing) repeat.Dispose(); base.Dispose(disposing); }
    }

    // a text field that looks like a small screen
    class LcdInput : Panel
    {
        public readonly TextBox Box = new TextBox();
        public LcdInput(string text, bool secret = false)
        {
            BackColor = Theme.Screen; Height = 26; Cursor = Cursors.IBeam;
            Box.BorderStyle = BorderStyle.None; Box.BackColor = Theme.Screen; Box.ForeColor = Crt.Hi;
            try { Box.Font = Crt.BoxFont(); } catch { Box.Font = Theme.Ui(15); }
            Box.Text = text ?? "";
            if (secret) Box.PasswordChar = '*';
            Controls.Add(Box);
            Click += (s, e) => Box.Focus();
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            // the same space left and right. Up and down it's the digits and capitals that are centered: they are 11 pixels
            // high and start 1 below the top of the line.
            if (Box != null) Box.SetBounds(8, Math.Max(1, (Height - 11) / 2 - 1), Math.Max(10, Width - 16), Box.Height);
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Theme.Edge(e.Graphics, ClientRectangle, false); }
    }

    // ================================================================ the window itself: frame, title bar, buttons
    class VWindow : Form
    {
        protected const int TitleH = 29;
        readonly bool canMinimize;
        int hot, down;   // 1 = close, 2 = minimize

        public VWindow(bool minimize)
        {
            canMinimize = minimize;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Ui();
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        // a shadow, and minimizing from the taskbar, for a window without Windows' own frame
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; cp.Style |= 0x80000 | (canMinimize ? 0x20000 : 0); return cp; }
        }

        Rectangle Btn(int i) { return new Rectangle(Width - 9 - 19 * i - 7 * (i - 1), 7, 19, 17); }
        int ButtonAt(Point p) { return Btn(1).Contains(p) ? 1 : canMinimize && Btn(2).Contains(p) ? 2 : 0; }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || (int)m.Result != 1) return;   // WM_NCHITTEST: the title bar moves the window
            long l = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
            if (p.Y >= 0 && p.Y < TitleH && ButtonAt(p) == 0) m.Result = (IntPtr)2;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHot(ButtonAt(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(0); }
        void SetHot(int h) { if (h == hot) return; hot = h; Cursor = h != 0 ? Cursors.Hand : Cursors.Default; Invalidate(new Rectangle(0, 0, Width, TitleH)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = ButtonAt(e.Location); if (down != 0) Invalidate(new Rectangle(0, 0, Width, TitleH)); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int b = down; down = 0;
            if (b == 0) return;
            Invalidate(new Rectangle(0, 0, Width, TitleH));
            if (ButtonAt(e.Location) != b) return;
            if (b == 1) Close(); else WindowState = FormWindowState.Minimized;
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(new Rectangle(0, 0, Width, TitleH)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            Theme.Edge(g, ClientRectangle, true);
            int x = 11;
            if (Icon != null) try { using (var small = new Icon(Icon, 16, 16)) g.DrawIcon(small, new Rectangle(x, 7, 16, 16)); x += 24; } catch { }
            Theme.Draw(g, Text, Font, new Rectangle(x, 1, Width - x - 70, TitleH), Theme.Text);
            for (int i = 1; i <= (canMinimize ? 2 : 1); i++)
            {
                var r = Btn(i);
                Theme.Box(g, r, Theme.Bg, down != i);
                using (var p = new Pen(hot == i ? Color.White : Theme.Text))
                    if (i == 2) g.DrawLine(p, r.X + 6, r.Bottom - 6, r.Right - 7, r.Bottom - 6);
                    else for (int k = 0; k < 2; k++) { g.DrawLine(p, r.X + 6 + k, r.Y + 5, r.X + 11 + k, r.Y + 11); g.DrawLine(p, r.X + 11 + k, r.Y + 5, r.X + 6 + k, r.Y + 11); }
            }
        }
    }
}
