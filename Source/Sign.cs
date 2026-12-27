// The "V's" sign on the about page: lettering made of the old DOS block characters, shaded and with a drop shadow,
// the way people signed their programs back then. C# 5 (built-in Windows compiler).

using System;
using System.Drawing;

namespace ITunesScrobbler
{
    static class Sign
    {
        public const int Cols = 48, RowH = PixelFont.H;   // the rows touch each other, so the blocks join up

        public static readonly string[] Rows =
        {
            "                                                ",
            "              ·              ▄▄▄▄     +         ",
            "   ▄█████████     ▄████▄▄   ██████░             ",
            "    ██████████░  ▄███████▄ ████████░      ♫     ",
            "     ████████▀░░ █████████░ ▀█████▀░░           ",
            "     ████████░░ ▀█████████░░  ███▀░░ ·      ·   ",
            " ·   ████████░░   ░▀█████░░░ ███▀░░             ",
            "     ████████░░     ▄███▀░░ ▀▀█░░░ ▄▄▄▄▄▄▄      ",
            "     ███████▓░░     ███▓░░     ░░█████▓▀▀▀█▓    ",
            "     ██████▓░░░    ▄██▓░░░ +    ██████▓░░ █▓░░  ",
            "    ▄██████▓░░    ▄██▓░░░       ▀██████▓▄█▓░░░  ",
            "    ██████▓▓░░   ██▓▓░░░         ▀██████▓▓▄░░   ",
            "    ██████▓▓░░ ▄█▓▓▀░░░     ·      ▀█████▓▓▄  ♪ ",
            " +  ██████▓▓▄▄██▓▓░░░          ▄▓▓▄ ▀█████▓▓░   ",
            "    ██████████▓▒▀░░░          ███▓▒▄  ███▓▒░░░  ",
            "     ▀█████▓▒▀░░░░            ▀▀███████▓▒▀░░░   ",
            "       ░░░░░░░░                  ░░░░░░░░░░     ",
            " ·∙──══════════════════ ♥ ══════════════════──∙·",
        };

        // the colour of each character. Bright at the top, deeper towards the bottom, as if lit from above.
        // light = where a beam of light is on its way across (0..1), or less than 0 for none.
        public static Color[] Colors(int row, double light)
        {
            string s = Rows[row];
            var c = new Color[s.Length];
            double k = Math.Min(1, row / 15.0);
            for (int i = 0; i < c.Length; i++)
            {
                char ch = s[i];
                Color b = ch == '\u2591' ? Color.FromArgb(14, 66, 38)                                      // the shadow
                    : ch == '\u2665' ? Crt.Red                                                            // the heart
                    : ch == '\u266A' || ch == '\u266B' ? Crt.Hi
                    : ch == '+' || ch == '\u00B7' || ch == '\u2219' || ch == '\u2500' || ch == '\u2550' ? Crt.Dim
                    : Color.FromArgb((int)(176 - 130 * k), (int)(250 - 55 * k), (int)(204 - 104 * k));
                if (light >= 0 && ch != '\u2591')
                {
                    double d = i + row * 1.1 - (light * (Cols + 34) - 8), near = Math.Max(0, 1 - Math.Abs(d) / 6);   // slanted, 12 letters wide
                    b = Color.FromArgb((int)(b.R + (235 - b.R) * near), (int)(b.G + (255 - b.G) * near), (int)(b.B + (242 - b.B) * near));
                }
                c[i] = b;
            }
            return c;
        }
    }
}
