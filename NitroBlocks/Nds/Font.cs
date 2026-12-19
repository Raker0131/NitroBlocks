using System.Text;

namespace NitroBlocks.Nds;

/// <summary>One letter: its pixels (0 = empty … max = full ink), where it starts, how wide it is, and how far to move after it.</summary>
public sealed record NGlyph(byte[] Levels, int Left, int Width, int Advance);

/// <summary>A DS font (NFTR).</summary>
public sealed class NFont
{
    public int CellWidth { get; init; }
    public int CellHeight { get; init; }
    public int Bpp { get; init; } = 1;
    public int LineHeight { get; init; }
    public int Baseline { get; init; }
    /// <summary>0 = UTF-8, 1 = UTF-16, 2 = Shift-JIS, 3 = Windows-1252.</summary>
    public int Encoding { get; init; } = 1;
    public int MissingGlyph { get; set; }
    public List<NGlyph> Glyphs { get; } = new();
    public SortedDictionary<int, int> Map { get; } = new();

    public int MaxLevel => (1 << Bpp) - 1;

    public NGlyph? GlyphFor(int code) =>
        Map.TryGetValue(code, out var i) && i < Glyphs.Count ? Glyphs[i] : MissingGlyph < Glyphs.Count ? Glyphs[MissingGlyph] : null;

    // ---------------------------------------------------------------- reading

    public static NFont Parse(byte[] d)
    {
        int finf = Nitro.RequireSection(d, "FNIF");
        int lineHeight = d[finf + 9];
        int missing = Bin.U16(d, finf + 0x0A);
        int encoding = d[finf + 0x0F];
        int pGlyph = (int)Bin.U32(d, finf + 0x10), pWidth = (int)Bin.U32(d, finf + 0x14), pMap = (int)Bin.U32(d, finf + 0x18);

        int cg = pGlyph - 8;
        if (cg < 0 || cg + 0x10 > d.Length || !Bin.Magic(d.AsSpan(cg), "PLGC")) cg = Nitro.RequireSection(d, "PLGC");
        int cw = d[cg + 8], ch = d[cg + 9], cellSize = Bin.U16(d, cg + 0x0A), baseline = (sbyte)d[cg + 0x0C], bpp = d[cg + 0x0E];
        if (bpp is not (1 or 2 or 4 or 8)) bpp = 1;
        if (cellSize == 0) cellSize = (cw * ch * bpp + 7) / 8;
        int glyphCount = (int)((Bin.U32(d, cg + 4) - 0x10) / (uint)Math.Max(1, cellSize));

        var f = new NFont { CellWidth = cw, CellHeight = ch, Bpp = bpp, LineHeight = lineHeight == 0 ? ch : lineHeight, Baseline = baseline, Encoding = encoding, MissingGlyph = missing };

        // widths (may be split in several blocks)
        var widths = new Dictionary<int, (int L, int W, int A)>();
        int wsec = pWidth - 8;
        for (int guard = 0; wsec >= 0 && wsec + 0x10 <= d.Length && guard < 64; guard++)
        {
            int first = Bin.U16(d, wsec + 8), last = Bin.U16(d, wsec + 0x0A);
            for (int i = first; i <= last && wsec + 0x10 + (i - first) * 3 + 3 <= d.Length; i++)
            {
                int e = wsec + 0x10 + (i - first) * 3;
                widths[i] = ((sbyte)d[e], d[e + 1], d[e + 2]);
            }
            uint next = Bin.U32(d, wsec + 0x0C);
            wsec = next == 0 ? -1 : (int)next - 8;
        }

        if (widths.Count > 0) glyphCount = Math.Min(glyphCount, widths.Keys.Max() + 1);
        for (int g = 0; g < glyphCount; g++)
        {
            var levels = new byte[cw * ch];
            int start = cg + 0x10 + g * cellSize;
            for (int p = 0; p < levels.Length; p++)
            {
                int bit = p * bpp;
                int at = start + bit / 8;
                if (at >= d.Length) break;
                levels[p] = (byte)((d[at] >> (8 - bpp - bit % 8)) & ((1 << bpp) - 1));
            }
            var (l, w, a) = widths.TryGetValue(g, out var x) ? x : (0, cw, cw);
            f.Glyphs.Add(new NGlyph(levels, l, w, a));
        }

        // character map blocks
        int cm = pMap - 8;
        for (int guard = 0; cm >= 0 && cm + 0x14 <= d.Length && guard < 4096; guard++)
        {
            int first = Bin.U16(d, cm + 8), last = Bin.U16(d, cm + 0x0A), method = Bin.U16(d, cm + 0x0C);
            int info = cm + 0x14;
            switch (method)
            {
                case 0:
                    int baseIndex = Bin.U16(d, info);
                    for (int c = first; c <= last; c++) f.Map[c] = baseIndex + c - first;
                    break;
                case 1:
                    for (int c = first; c <= last && info + (c - first) * 2 + 2 <= d.Length; c++)
                    {
                        int gi = Bin.U16(d, info + (c - first) * 2);
                        if (gi != 0xFFFF) f.Map[c] = gi;
                    }
                    break;
                case 2:
                    int n = Bin.U16(d, info);
                    for (int i = 0; i < n && info + 2 + i * 4 + 4 <= d.Length; i++)
                        f.Map[Bin.U16(d, info + 2 + i * 4)] = Bin.U16(d, info + 4 + i * 4);
                    break;
            }
            uint next = Bin.U32(d, cm + 0x10);
            cm = next == 0 ? -1 : (int)next - 8;
        }
        return f;
    }

    // ---------------------------------------------------------------- writing

    public byte[] Build()
    {
        int cellSize = (CellWidth * CellHeight * Bpp + 7) / 8;
        var glyphData = new byte[Glyphs.Count * cellSize];
        for (int g = 0; g < Glyphs.Count; g++)
        {
            var lv = Glyphs[g].Levels;
            for (int p = 0; p < CellWidth * CellHeight && p < lv.Length; p++)
            {
                int bit = p * Bpp;
                glyphData[g * cellSize + bit / 8] |= (byte)((lv[p] & MaxLevel) << (8 - Bpp - bit % 8));
            }
        }
        var widthData = new byte[Glyphs.Count * 3];
        for (int g = 0; g < Glyphs.Count; g++)
        {
            widthData[g * 3] = (byte)(sbyte)Math.Clamp(Glyphs[g].Left, -128, 127);
            widthData[g * 3 + 1] = (byte)Math.Clamp(Glyphs[g].Width, 0, 255);
            widthData[g * 3 + 2] = (byte)Math.Clamp(Glyphs[g].Advance, 0, 255);
        }
        var pairs = Map.Where(k => k.Key <= 0xFFFF).ToList();
        var mapData = new byte[2 + pairs.Count * 4];
        Bin.SetU16(mapData, 0, (ushort)pairs.Count);
        for (int i = 0; i < pairs.Count; i++)
        {
            Bin.SetU16(mapData, 2 + i * 4, (ushort)pairs[i].Key);
            Bin.SetU16(mapData, 4 + i * 4, (ushort)pairs[i].Value);
        }

        var finf = Nitro.Section("FNIF", 0x14, Array.Empty<byte>());
        var cglp = Nitro.Section("PLGC", 0x08, glyphData);
        var cwdh = Nitro.Section("HDWC", 0x08, widthData);
        var cmap = Nitro.Section("PAMC", 0x0C, mapData);
        int finfAt = 0x10, cglpAt = finfAt + finf.Length, cwdhAt = cglpAt + cglp.Length, cmapAt = cwdhAt + cwdh.Length;

        var def = Glyphs.Count > 0 ? Glyphs[Math.Clamp(MissingGlyph, 0, Glyphs.Count - 1)] : new NGlyph(Array.Empty<byte>(), 0, CellWidth, CellWidth);
        finf[8] = 0;
        finf[9] = (byte)LineHeight;
        Bin.SetU16(finf, 0x0A, (ushort)MissingGlyph);
        finf[0x0C] = (byte)(sbyte)def.Left; finf[0x0D] = (byte)def.Width; finf[0x0E] = (byte)def.Advance;
        finf[0x0F] = (byte)Encoding;
        Bin.SetU32(finf, 0x10, (uint)(cglpAt + 8));
        Bin.SetU32(finf, 0x14, (uint)(cwdhAt + 8));
        Bin.SetU32(finf, 0x18, (uint)(cmapAt + 8));

        cglp[8] = (byte)CellWidth; cglp[9] = (byte)CellHeight;
        Bin.SetU16(cglp, 0x0A, (ushort)cellSize);
        cglp[0x0C] = (byte)(sbyte)Baseline;
        cglp[0x0D] = (byte)Math.Clamp(Glyphs.Count == 0 ? CellWidth : Glyphs.Max(g => g.Advance), 0, 255);
        cglp[0x0E] = (byte)Bpp;

        Bin.SetU16(cwdh, 8, 0);
        Bin.SetU16(cwdh, 0x0A, (ushort)Math.Max(0, Glyphs.Count - 1));

        Bin.SetU16(cmap, 8, (ushort)(pairs.Count > 0 ? pairs[0].Key : 0));
        Bin.SetU16(cmap, 0x0A, (ushort)(pairs.Count > 0 ? pairs[^1].Key : 0));
        Bin.SetU16(cmap, 0x0C, 2);

        return Nitro.Wrap("RTFN", 0x0100, finf, cglp, cwdh, cmap);
    }

    // ---------------------------------------------------------------- drawing

    public Img RenderText(string text, uint ink = 0xFF000000u, int maxWidth = 1024)
    {
        var lines = text.Replace("\r", "").Split('\n');
        int width = Math.Max(1, Math.Min(maxWidth, lines.Max(MeasureLine)));
        int height = Math.Max(CellHeight, (lines.Length - 1) * LineHeight + CellHeight);
        var px = new uint[width * height];
        for (int li = 0; li < lines.Length; li++)
        {
            int x = 0, y0 = li * LineHeight;
            foreach (var rune in lines[li].EnumerateRunes())
            {
                var g = GlyphFor(rune.Value);
                if (g == null) continue;
                DrawGlyph(px, width, height, g, x + g.Left, y0, ink);
                x += g.Advance;
            }
        }
        return new Img(width, height, px);
    }

    int MeasureLine(string line) => line.EnumerateRunes().Sum(r => GlyphFor(r.Value)?.Advance ?? 0) + 2;

    void DrawGlyph(uint[] px, int w, int h, NGlyph g, int x0, int y0, uint ink)
    {
        for (int y = 0; y < CellHeight; y++)
            for (int x = 0; x < CellWidth; x++)
            {
                int lv = g.Levels[y * CellWidth + x];
                if (lv == 0) continue;
                int dx = x0 + x, dy = y0 + y;
                if (dx < 0 || dy < 0 || dx >= w || dy >= h) continue;
                uint a = (uint)(lv * 255 / MaxLevel);
                px[dy * w + dx] = (a << 24) | (ink & 0x00FFFFFFu);
            }
    }

    /// <summary>All letters in a grid (16 per row) on white, for the Images tab.</summary>
    public Img RenderSheet()
    {
        const int Cols = 16;
        int cw = Math.Max(CellWidth, 1) + 2, ch = Math.Max(CellHeight, 1) + 2;
        var codes = Map.Keys.ToList();
        int count = Math.Max(1, codes.Count);
        int rows = (count + Cols - 1) / Cols;
        int w = Cols * cw + 1, h = rows * ch + 1;
        var px = new uint[w * h];
        Array.Fill(px, 0xFFFFFFFFu);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (x % cw == 0 || y % ch == 0) px[y * w + x] = 0xFFDDDDDDu;
        for (int i = 0; i < codes.Count; i++)
        {
            var g = Glyphs[Math.Min(Map[codes[i]], Glyphs.Count - 1)];
            int ox = (i % Cols) * cw + 1, oy = (i / Cols) * ch + 1;
            for (int y = 0; y < CellHeight; y++)
                for (int x = 0; x < CellWidth; x++)
                {
                    int lv = g.Levels[y * CellWidth + x];
                    if (lv == 0) continue;
                    uint v = (uint)(255 - lv * 255 / MaxLevel);
                    px[(oy + y) * w + ox + x] = 0xFF000000u | (v << 16) | (v << 8) | v;
                }
        }
        return new Img(w, h, px);
    }

    public string Describe() =>
        $"{Map.Count:N0} letters · {CellHeight}px tall · {(Bpp == 1 ? "2 shades" : $"{1 << Bpp} shades")}";

    public static string EncodingName(int e) => e switch { 0 => "UTF-8", 1 => "UTF-16", 2 => "Shift-JIS", 3 => "Windows-1252", _ => "unknown" };
}
