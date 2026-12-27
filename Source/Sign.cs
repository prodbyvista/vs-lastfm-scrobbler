// The "V's" sign on the about page: letters like blades, drawn with ordinary keyboard symbols the way people signed their
// programs back then. The same sign is at the top of the readmes. C# 5 (built-in Windows compiler).

using System;
using System.Drawing;

namespace ITunesScrobbler
{
    static class Sign
    {
        public const int Cols = 57, RowH = PixelFont.H;

        public static readonly string[] Rows =
        {
            "      :'' __` '              ' _/   @_                   ",
            "-L_____d88@@                :d@@'' d8@_                  ",
            " `@888888@@@             . d88@  _808@L                  ",
            "   V888888@@'          , _00@@L J888@@L .                ",
            "   :J88888@8`           d008@P   `88@@                   ",
            "     J008888          .0%088@ ', .J8@L'                  ",
            "     '000088L        :%%0088P   ':J0P:                 , ",
            "    ' `%0008L`       d%%0088  `  .J\"               '.__L:",
            "       %%%000' : `  _#%%0080   .     :       :  ___%%0P  ",
            ";______##%%00L ,    ##%%%0%%_            _d########%00 ` ",
            ".`A%%####%%%%%_    d##%%%%%%#%%_  ` , ._###%%000%%%00L   ",
            "  ' \"%%%%%%%%%%    ####%%%%%%%%%\" ` ' d##%%00\"\"\"\"P%%%    ",
            " '      \"####%%L  d$###%%P,  '      ' ####%%_,`    `Y:`. ",
            "       :`#$#####_:$$$##%%`            J######$b__.  `    ",
            "       ' ,$$$####_*$$#%%^ `           ``######$$$$$_  `  ",
            "          J$$$$$$**$$##P,.'              :~\"V###$$$$$    ",
            "           J*$$$$$$$##P              __ `  ,   **$$$#    ",
            "           ,*****$$$#P:.             d**__,`  _++*$#$,   ",
            "             *****$$P                ++**++++++**$#$     ",
            "          .   +***$P               :++****$**$$$$P\"      ",
            "               A**P                d+**PP\"\"\"~`   ,       ",
            "                VP                `~`                    ",
        };

        // how bright each symbol is: 1 (in the shade) to 9 (in the light), 0 = the dust around the letters
        static readonly string[] Tone =
        {
            "      000 660 0              0 67   36                   ",
            "666666663335                063500 6359                  ",
            " 64333333476             0 6346  633368                  ",
            "   6444445760          0 633579 6333679 0                ",
            "   0633445660           633579   63477                   ",
            "     6334566          0333477 00 064790                  ",
            "     03334669        03334679   006590                 0 ",
            "    0 63345680       6334577  0  068               006670",
            "       3334560 0 0  63334576   0     0       0  6663348  ",
            "66666663334568 0    333445546            6633333333367 0 ",
            "066333333444559    6334444443336  0 0 0633345666665679   ",
            "  0 85666544565    33345787777768 0 0 633468799998566    ",
            " 0      73344558  633446890  0      0 333466700    87000 ",
            "       0033344558033346770            634444336660  0    ",
            "       0 0334455563345779 0           07556654333336  0  ",
            "          63344443335789000              098865544455    ",
            "           633444334789              66 0  0   333466    ",
            "           0333444478900             6336600  63336870   ",
            "             33444789                333333333335787     ",
            "          0   434689               0334666777778799      ",
            "               6479                64679999990   0       ",
            "                78                780                    ",
        };

        // the colour of each symbol. light = where a beam of light is on its way across (0..1), or less than 0 for none.
        public static Color[] Colors(int row, double light)
        {
            string tones = Tone[row];
            var c = new Color[tones.Length];
            for (int i = 0; i < c.Length; i++)
            {
                int t = tones[i] == ' ' ? 0 : tones[i] - '0';
                if (t == 0) { c[i] = Color.FromArgb(16, 74, 42); continue; }
                double k = (t - 1) / 8.0;
                var b = Color.FromArgb((int)(18 + 180 * k * k), (int)(120 + 135 * k), (int)(66 + 146 * k));
                if (light >= 0)
                {
                    double d = i + row * 1.1 - (light * (Cols + 34) - 8), near = Math.Max(0, 1 - Math.Abs(d) / 6);   // slanted, 12 symbols wide
                    b = Color.FromArgb((int)(b.R + (235 - b.R) * near), (int)(b.G + (255 - b.G) * near), (int)(b.B + (242 - b.B) * near));
                }
                c[i] = b;
            }
            return c;
        }
    }
}
