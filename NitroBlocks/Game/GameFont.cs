namespace NitroBlocks.Game;

/// <summary>The engine's 8×8 letters and speech-bubble pieces, drawn here so games don't need any font file.</summary>
public static class GameFont
{
    // 5×7 letters from ' ' to '~', one byte per column, bit 0 at the top.
    const string Glyphs =
        "0000000000 00005F0000 0007000700 147F147F14 242A7F2A12 2313086462 3649552250 0005030000 001C224100 0041221C00 14083E0814 08083E0808 " +
        "0050300000 0808080808 0060600000 2010080402 3E5149453E 00427F4000 4261514946 2141454B31 1814127F10 2745454539 3C4A494930 0171090503 " +
        "3649494936 064949291E 0036360000 0056360000 0814224100 1414141414 0041221408 0201510906 324979413E 7E1111117E 7F49494936 3E41414122 " +
        "7F4141221C 7F49494941 7F09090901 3E4149497A 7F0808087F 00417F4100 2040413F01 7F08142241 7F40404040 7F020C027F 7F0408107F 3E4141413E " +
        "7F09090906 3E4151215E 7F09192946 4649494931 01017F0101 3F4040403F 1F2040201F 3F4038403F 6314081463 0708700807 6151494543 007F414100 " +
        "0204081020 0041417F00 0402010204 4040404040 0001020400 2054545478 7F48444438 3844444420 384444487F 3854545418 087E090102 0C5252523E " +
        "7F08040478 00447D4000 2040443D00 7F10284400 00417F4000 7C04180478 7C08040478 3844444438 7C14141408 081414187C 7C08040408 4854545420 " +
        "043F444020 3C4040207C 1C2040201C 3C4030403C 4428102844 0C5050503C 4464544C44 0008364100 00007F0000 0041360800 1008081008";

    /// <summary>A letter's 8 × 8 dots (x, y), for drawing big lettering into pictures.</summary>
    internal static bool[,] Dots(char ch) => Letter(ch < 32 || ch > 126 ? '?' : ch);

    static bool[,] Letter(int ch)
    {
        var p = new bool[8, 8];
        var hex = Glyphs.Split(' ')[ch - 32];
        for (int x = 0; x < 5; x++)
        {
            int col = Convert.ToInt32(hex.Substring(x * 2, 2), 16);
            for (int y = 0; y < 7; y++) if ((col & (1 << y)) != 0) p[x + 1, y] = true;
        }
        return p;
    }

    // Colors inside each palette row: 1 letter, 2 paper, 3 border or shadow.
    static readonly string[] Pieces =
    {
        // 192 top left, 193 top, 194 top right, 195 left, 196 right, 197 bottom left, 198 bottom, 199 bottom right, 200 bottom with tail, 201 tail
        "........|........|........|........|.....333|....3222|...32222|...32222",
        "........|........|........|........|33333333|22222222|22222222|22222222",
        "........|........|........|........|333.....|2223....|22223...|22223...",
        "...32222|...32222|...32222|...32222|...32222|...32222|...32222|...32222",
        "22223...|22223...|22223...|22223...|22223...|22223...|22223...|22223...",
        "...32222|...32222|....3222|.....333|........|........|........|........",
        "22222222|22222222|22222222|33333333|........|........|........|........",
        "22223...|22223...|2223....|333.....|........|........|........|........",
        "22222222|22222222|22222222|32222233|3222223.|3222223.|322223..|322223..",
        "32223...|32223...|3223....|3223....|323.....|33......|3.......|........",
    };

    /// <summary>202 tiles: blank, letters with a shadow and no paper, letters on paper, bubble pieces.</summary>
    public static byte[] Tiles()
    {
        var o = new byte[202 * 32];
        void Dot(int tile, int x, int y, int c) => o[tile * 32 + y * 4 + x / 2] |= (byte)(c << ((x & 1) * 4));
        for (int ch = 32; ch < 127; ch++)
        {
            var g = Letter(ch);
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    bool shadow = x > 0 && y > 0 && g[x - 1, y - 1];
                    Dot(ch - 31, x, y, g[x, y] ? 1 : shadow ? 3 : 0);
                    Dot(ch + 64, x, y, y > 0 && g[x, y - 1] ? 1 : 2);
                }
        }
        for (int i = 0; i < Pieces.Length; i++)
        {
            var rows = Pieces[i].Split('|');
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) if (rows[y][x] != '.') Dot(192 + i, x, y, rows[y][x] - '0');
        }
        return o;
    }

    /// <summary>Palette rows 12-15: variable name, variable value, speech bubble, plain text.</summary>
    public static ushort[] Palette()
    {
        static ushort C(int r, int g, int b) => (ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));
        var p = new ushort[64];
        (ushort, ushort, ushort)[] rows =
        {
            (C(60, 70, 90), C(230, 238, 248), 0), (C(255, 255, 255), C(240, 128, 28), 0),
            (C(40, 44, 56), C(255, 255, 255), C(120, 130, 150)), (0x7FFF, 0, C(16, 16, 32)),
        };
        for (int i = 0; i < 4; i++) (p[i * 16 + 1], p[i * 16 + 2], p[i * 16 + 3]) = rows[i];
        return p;
    }
}
