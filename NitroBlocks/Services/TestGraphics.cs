using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Real, hand-drawn DS graphics for the test ROM (so the Images tab can be tested without commercial games).</summary>
public static class TestGraphics
{
    static ushort C(int r, int g, int b) => (ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));

    // ------------------------------------------------------------------ hero sprite (32×32, 2 frames)

    public static readonly ushort[] HeroColors =
    {
        C(255, 0, 255), C(40, 24, 16), C(245, 158, 42), C(255, 210, 122), C(255, 255, 255), C(16, 16, 32), C(120, 64, 24), C(220, 40, 40),
        0, 0, 0, 0, 0, 0, 0, 0,
        // row 1: a blue version of the hero
        C(255, 0, 255), C(16, 24, 48), C(60, 120, 230), C(150, 200, 255), C(255, 255, 255), C(16, 16, 32), C(30, 50, 110), C(220, 40, 40),
        0, 0, 0, 0, 0, 0, 0, 0,
    };

    /// <summary>Palette index of hero pixel (x, y) in animation frame <paramref name="f"/>.</summary>
    public static int Hero(int x, int y, int f)
    {
        bool InBody(int px, int py) => px >= 6 && px <= 25 && py >= 4 && py <= 23 &&
                                       !((px == 6 || px == 25) && (py == 4 || py == 23));
        // feet
        int fy0 = 24, fy1 = f == 0 ? 28 : 27;
        (int A, int B) left = f == 0 ? (8, 13) : (6, 11), right = f == 0 ? (18, 23) : (20, 25);
        if (y >= fy0 && y <= (f == 0 ? fy1 : 28) && ((x >= left.A && x <= left.B && y <= fy1) || (x >= right.A && x <= right.B)))
            return 6;
        if (!InBody(x, y)) return 0;
        if (!InBody(x - 1, y) || !InBody(x + 1, y) || !InBody(x, y - 1) || !InBody(x, y + 1)) return 1;
        if ((x >= 11 && x <= 14 || x >= 17 && x <= 20) && y >= 9 && y <= 13)
        {
            int pupilX = f == 0 ? 13 : 12;
            int ex = x >= 17 ? x - 6 : x;
            return ex >= pupilX && ex <= pupilX + 1 && y >= 11 && y <= 12 ? 5 : 4;
        }
        if (y == 18 && x >= 13 && x <= 18) return 7;
        if (x <= 9 && y <= 8) return 3;
        return 2;
    }

    static byte[] HeroTiles()
    {
        var idx = new byte[2 * 16 * 64];
        for (int f = 0; f < 2; f++)
            for (int t = 0; t < 16; t++)
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                        idx[(f * 16 + t) * 64 + y * 8 + x] = (byte)Hero((t % 4) * 8 + x, (t / 4) * 8 + y, f);
        return idx;
    }

    public static byte[] HeroNcgr() => NTiles.Build(HeroTiles(), false, 4, 8, oneDimensional: true);
    public static byte[] HeroNclr() => NPalette.Build(HeroColors, false);

    public static byte[] HeroNcer()
    {
        var walk1 = new NCell(); walk1.Oams.Add(new NOam(-16, -16, 32, 32, 0, 0, false, false, false));
        var walk2 = new NCell(); walk2.Oams.Add(new NOam(-16, -16, 32, 32, 16, 0, false, false, false));
        // Frame 3: the blue hero (palette row 1) facing the orange one, which is flipped.
        var pair = new NCell();
        pair.Oams.Add(new NOam(-32, -16, 32, 32, 0, 0, false, false, false));
        pair.Oams.Add(new NOam(0, -16, 32, 32, 0, 1, true, false, false));
        return NCells.Build(new[] { walk1, walk2, pair });
    }

    public static byte[] HeroNanr()
    {
        var walk = new NSequence { PlayMode = 2 };
        walk.Frames.Add(new NAnimFrame(0, 10));
        walk.Frames.Add(new NAnimFrame(1, 10));
        var meet = new NSequence { PlayMode = 1 };
        meet.Frames.Add(new NAnimFrame(2, 30));
        return NAnim.Build(new[] { walk, meet });
    }

    // ------------------------------------------------------------------ tiny 3×5 pixel font (digits)

    static readonly string[] Digits =
    {
        "###|#.#|#.#|#.#|###", ".#.|##.|.#.|.#.|###", "###|..#|###|#..|###", "###|..#|###|..#|###", "#.#|#.#|###|..#|..#",
        "###|#..|###|..#|###", "###|#..|###|#.#|###", "###|..#|.#.|.#.|.#.", "###|#.#|###|#.#|###", "###|#.#|###|..#|###",
    };

    public static NFont DigitFont()
    {
        var f = new NFont { CellWidth = 3, CellHeight = 5, Bpp = 1, LineHeight = 6, Baseline = 5, Encoding = 1 };
        for (int d = 0; d < 10; d++)
        {
            var rows = Digits[d].Split('|');
            var lv = new byte[15];
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 3; x++)
                    lv[y * 3 + x] = (byte)(rows[y][x] == '#' ? 1 : 0);
            f.Glyphs.Add(new NGlyph(lv, 0, 3, 4));
            f.Map['0' + d] = d;
        }
        f.Glyphs.Add(new NGlyph(new byte[15], 0, 0, 2));
        f.Map[' '] = 10;
        f.MissingGlyph = 10;
        return f;
    }

    // ------------------------------------------------------------------ field background (256×192)

    public static readonly ushort[] FieldColors =
    {
        C(0, 0, 0), C(110, 180, 255), C(255, 255, 255), C(70, 190, 60), C(30, 120, 30), C(150, 95, 50), C(100, 60, 30), C(200, 80, 50),
        C(235, 200, 170), C(255, 220, 40), C(210, 235, 255), 0, 0, 0, 0, 0,
    };

    public const int SunTile = 5;

    static int FieldPixel(int tile, int x, int y) => tile switch
    {
        0 => 1,
        1 => (x - 3.5) * (x - 3.5) + (y - 5) * (y - 5) * 2 < 14 ? 2 : (y >= 6 ? 10 : 1),
        2 => y < 3 ? ((x + y) % 3 == 0 ? 3 : 1) : (y == 3 || (x * 7 + y * 3) % 5 == 0 ? 4 : 3),
        3 => (x * 5 + y * 3) % 7 == 0 ? 6 : 5,
        4 => y % 4 == 3 || (x == (y / 4 % 2 == 0 ? 0 : 4)) ? 8 : 7,
        SunTile => (x + 0.5 - 8) * (x + 0.5 - 8) + (y + 0.5 - 8) * (y + 0.5 - 8) <= 49 ? 9 : 1,
        _ => 0,
    };

    public static byte[] FieldNcgr()
    {
        var idx = new byte[6 * 64];
        for (int t = 0; t < 6; t++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    idx[t * 64 + y * 8 + x] = (byte)FieldPixel(t, x, y);
        return NTiles.Build(idx, false, 6, 1, oneDimensional: false);
    }

    public static byte[] FieldNclr() => NPalette.Build(FieldColors, false);

    public static ushort[] FieldMap()
    {
        var map = new ushort[32 * 24];
        for (int ty = 0; ty < 24; ty++)
            for (int tx = 0; tx < 32; tx++)
            {
                int tile = ty < 16 ? 0 : ty == 16 ? 2 : 3;
                if (ty == 11 && tx >= 6 && tx <= 12) tile = 4;
                if ((ty == 4 && tx is >= 4 and <= 7) || (ty == 6 && tx is >= 14 and <= 16)) tile = 1;
                map[ty * 32 + tx] = (ushort)tile;
            }
        // The sun: one quarter-circle tile, flipped 4 ways.
        map[2 * 32 + 26] = SunTile;
        map[2 * 32 + 27] = SunTile | 0x400;
        map[3 * 32 + 26] = SunTile | 0x800;
        map[3 * 32 + 27] = SunTile | 0xC00;
        return map;
    }

    public static byte[] FieldNscr() => NScreen.Build(FieldMap(), 256, 192);

    // ------------------------------------------------------------------ rainbow tile sheet

    public static byte[] RainbowNcgr()
    {
        var idx = new byte[8 * 64];
        for (int t = 0; t < 8; t++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    idx[t * 64 + y * 8 + x] = (byte)(x == y ? 0 : t + 1);
        return NTiles.Build(idx, false, 8, 1, oneDimensional: false);
    }

    public static byte[] RainbowNclr() => NPalette.Build(new ushort[]
    {
        C(0, 0, 0), C(230, 40, 40), C(245, 140, 30), C(250, 220, 40), C(60, 190, 70), C(40, 170, 220), C(50, 80, 220), C(140, 60, 200),
        C(230, 90, 170), 0, 0, 0, 0, 0, 0, 0,
    }, false);

    // ------------------------------------------------------------------ 3D textures (every DS format)

    public static readonly string[] TextureNames = { "checker", "glass", "rainbow", "stripes", "plasma", "smoke", "stone" };

    public static byte[] TexturePack()
    {
        var tex = new List<Tex0.TexInput>();
        var pals = new List<Tex0.PalInput>();

        // 16-color checker, 32×32
        var t3 = new byte[32 * 32 / 2];
        for (int i = 0; i < 32 * 32; i++)
        {
            int x = i % 32, y = i / 32;
            int v = ((x / 8 + y / 8) % 2 == 0 ? 1 : 2) + (x % 8 == 0 || y % 8 == 0 ? 2 : 0);
            t3[i / 2] |= (byte)(v << ((i % 2) * 4));
        }
        tex.Add(new("checker", 3, 32, 32, t3, false));
        pals.Add(new("checker_pl", new ushort[] { C(0, 0, 0), C(240, 240, 240), C(60, 60, 200), C(160, 160, 160), C(20, 20, 100), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));

        // A3I5: color goes left→right, see-through goes top→bottom
        var t1 = new byte[32 * 32];
        for (int i = 0; i < t1.Length; i++) t1[i] = (byte)((i % 32) | ((7 - (i / 32) / 4) << 5));
        tex.Add(new("glass", 1, 32, 32, t1, false));
        pals.Add(new("glass_pl", Enumerable.Range(0, 32).Select(k => C(40, 120 + k * 4, 255 - k * 4)).ToArray()));

        // direct color, 32×16, top-left corner see-through
        var t7 = new byte[32 * 16 * 2];
        for (int i = 0; i < 32 * 16; i++)
        {
            int x = i % 32, y = i / 32;
            ushort c = (ushort)(C(x * 8, y * 16, 255 - x * 8) | (x < 4 && y < 4 ? 0 : 0x8000));
            Bin.SetU16(t7, i * 2, c);
        }
        tex.Add(new("rainbow", 7, 32, 16, t7, false));

        // 4-color stripes, color 0 see-through
        var t2 = new byte[16 * 16 / 4];
        for (int i = 0; i < 16 * 16; i++) t2[i / 4] |= (byte)((((i % 16) + (i / 16)) / 4 % 4) << ((i % 4) * 2));
        tex.Add(new("stripes", 2, 16, 16, t2, true));
        pals.Add(new("stripes_pl", new[] { C(0, 0, 0), C(250, 60, 60), C(250, 250, 250), C(60, 60, 250) }));

        // 256-color plasma
        var t4 = new byte[32 * 32];
        for (int i = 0; i < t4.Length; i++) t4[i] = (byte)((i % 32) * 8 ^ (i / 32) * 8);
        tex.Add(new("plasma", 4, 32, 32, t4, false));
        pals.Add(new("plasma_pl", Enumerable.Range(0, 256).Select(k => C(k, (k * 3) & 255, 255 - k)).ToArray()));

        // A5I3 smoke
        var t6 = new byte[16 * 16];
        for (int i = 0; i < t6.Length; i++)
        {
            int x = i % 16 - 8, y = i / 16 - 8;
            int a = Math.Clamp(31 - (x * x + y * y) / 2, 0, 31);
            t6[i] = (byte)((i % 8) | (a << 3));
        }
        tex.Add(new("smoke", 6, 16, 16, t6, false));
        pals.Add(new("smoke_pl", Enumerable.Range(0, 8).Select(k => C(120 + k * 16, 120 + k * 16, 130 + k * 16)).ToArray()));

        // 4×4 compressed stone, 16×16 = 16 blocks, each block uses one of the 4 modes
        var t5 = new byte[16 * 4];
        var info = new byte[16 * 2];
        for (int b = 0; b < 16; b++)
        {
            for (int y = 0; y < 4; y++) t5[b * 4 + y] = (byte)(0 | (1 << 2) | (2 << 4) | (3 << 6)); // indexes 0,1,2,3 across each row
            int mode = b % 4;
            ushort word = (ushort)((mode >= 2 ? 2 : 0) | (mode << 14)); // modes 2/3 use colors 4..7
            Bin.SetU16(info, b * 2, word);
        }
        tex.Add(new("stone", 5, 16, 16, t5, false, info));
        pals.Add(new("stone_pl", new[] { C(80, 80, 80), C(200, 200, 200), C(140, 110, 90), C(0, 0, 0), C(200, 60, 60), C(60, 200, 60), C(60, 60, 200), C(240, 240, 60) }));

        return Tex0.BuildBtx0(tex, pals);
    }
}
