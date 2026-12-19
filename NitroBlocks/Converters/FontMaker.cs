using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>Draws letters from a Windows / .ttf / .otf font into a DS font (NFTR). Must run on the UI thread.</summary>
public static class FontMaker
{
    public static readonly string[] CharacterSets =
    {
        "Basic English (A–Z, 0–9, punctuation)",
        "Western languages (adds é, ñ, ü, ¿ …)",
        "Japanese kana (adds ひらがな and カタカナ)",
        "Only the letters in my sample text",
    };

    public static List<int> Codes(int set, string sample)
    {
        var codes = new SortedSet<int>();
        void Range(int a, int b) { for (int c = a; c <= b; c++) codes.Add(c); }
        Range(0x20, 0x7E);
        if (set == 1 || set == 2) Range(0xA0, 0xFF);
        if (set == 2) { Range(0x3000, 0x3003); Range(0x3008, 0x3011); Range(0x3041, 0x3096); Range(0x309B, 0x309C); Range(0x30A1, 0x30FA); Range(0x30FB, 0x30FC); }
        if (set == 3)
        {
            codes.Clear();
            codes.Add(' '); codes.Add('?');
            foreach (var r in sample.EnumerateRunes()) if (r.Value >= 0x20 && r.Value <= 0xFFFF) codes.Add(r.Value);
        }
        return codes.ToList();
    }

    /// <summary>Loads a font family from a .ttf/.otf file.</summary>
    public static FontFamily FromFile(string path)
    {
        var full = Path.GetFullPath(path);
        var gt = new GlyphTypeface(new Uri(full));
        string family = gt.FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var n) ? n : gt.FamilyNames.Values.First();
        var folder = new Uri(Path.GetDirectoryName(full)! + Path.DirectorySeparatorChar);
        return new FontFamily(folder, "./" + Path.GetFileName(full) + "#" + family);
    }

    public static NFont Make(FontFamily family, int pixelHeight, bool bold, int bpp, IReadOnlyList<int> codes)
    {
        pixelHeight = Math.Clamp(pixelHeight, 6, 64);
        var typeface = new Typeface(family, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        double em = pixelHeight / Math.Max(0.5, family.LineSpacing);
        const int Pad = 8, S = 4; // draw 4× bigger, then shrink while lining strokes up with pixels
        int canvasW = (int)Math.Ceiling(em * 2.5) + Pad * 2;
        int threshold = bpp == 1 ? 128 : 255 / ((1 << bpp) * 2);
        int maxLevel = (1 << bpp) - 1;

        // 1. Draw every letter at 4× size (Windows always smooths text, so we do our own pixel snapping).
        var hiRes = new List<(byte[] A, int Advance)>();
        double baseline = 0;
        foreach (var code in codes)
        {
            var ft = new FormattedText(char.ConvertFromUtf32(code), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em * S,
                Brushes.Black, null, TextFormattingMode.Ideal, 1.0);
            baseline = ft.Baseline / S;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(Pad * S, 0));
            var rtb = new RenderTargetBitmap(canvasW * S, pixelHeight * S + S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new uint[canvasW * S * (pixelHeight * S + S)];
            rtb.CopyPixels(px, canvasW * S * 4, 0);
            hiRes.Add((px.Select(p => (byte)(p >> 24)).ToArray(), (int)Math.Round(ft.WidthIncludingTrailingWhitespace / S)));
        }

        // 2. Shrink with a quarter-pixel offset; pick the offsets that give the sharpest letters.
        int hiW = canvasW * S;
        byte[] Shrink(byte[] a, int ox, int oy)
        {
            var o = new byte[canvasW * pixelHeight];
            for (int y = 0; y < pixelHeight; y++)
                for (int x = 0; x < canvasW; x++)
                {
                    int sum = 0;
                    for (int yy = 0; yy < S; yy++)
                    {
                        int hy = y * S + oy + yy;
                        int row = hy * hiW;
                        for (int xx = 0; xx < S; xx++)
                        {
                            int hx = x * S + ox + xx;
                            if (hx < hiW) sum += a[row + hx];
                        }
                    }
                    o[y * canvasW + x] = (byte)(sum / (S * S));
                }
            return o;
        }
        static long Sharpness(byte[] c) { long s = 0; foreach (var v in c) s += v * v; return s; }

        int bestOy = 0; long bestScore = -1;
        var sampleIdx = codes.Select((c, i) => (c, i)).Where(t => "HIElnmo".Contains((char)t.c)).Select(t => t.i).DefaultIfEmpty(0).ToList();
        for (int oy = 0; oy < S; oy++)
        {
            long score = sampleIdx.Sum(i => Enumerable.Range(0, S).Max(ox => Sharpness(Shrink(hiRes[i].A, ox, oy))));
            if (score > bestScore) { bestScore = score; bestOy = oy; }
        }

        var raw = new List<(byte[] Alpha, int MinX, int MaxX, int Advance)>();
        foreach (var (a, adv) in hiRes)
        {
            byte[] best = Shrink(a, 0, bestOy); long bs = Sharpness(best);
            for (int ox = 1; ox < S; ox++)
            {
                var c = Shrink(a, ox, bestOy);
                long sc = Sharpness(c);
                if (sc > bs) { bs = sc; best = c; }
            }
            if (bpp == 1) best = Binarize(best, canvasW, pixelHeight);
            int minX = int.MaxValue, maxX = -1;
            for (int y = 0; y < pixelHeight; y++)
                for (int x = 0; x < canvasW; x++)
                    if (best[y * canvasW + x] >= threshold) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); }
            raw.Add((best, minX, maxX, adv));
        }

        int cellW = Math.Clamp(raw.Where(r => r.MaxX >= 0).Select(r => r.MaxX - r.MinX + 1).DefaultIfEmpty(1).Max(), 1, 255);
        var font = new NFont { CellWidth = cellW, CellHeight = pixelHeight, Bpp = bpp, LineHeight = pixelHeight, Baseline = (int)Math.Round(baseline), Encoding = 1 };
        for (int i = 0; i < codes.Count; i++)
        {
            var (alpha, minX, maxX, adv) = raw[i];
            var levels = new byte[cellW * pixelHeight];
            int width = 0, left = 0;
            if (maxX >= 0)
            {
                width = Math.Min(cellW, maxX - minX + 1);
                left = minX - Pad;
                for (int y = 0; y < pixelHeight; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int a = alpha[y * canvasW + minX + x];
                        int lv = bpp == 1 ? (a >= threshold ? 1 : 0) : (int)Math.Round(a * maxLevel / 255.0);
                        levels[y * cellW + x] = (byte)lv;
                    }
            }
            font.Glyphs.Add(new NGlyph(levels, left, width, Math.Max(adv, left + width)));
            font.Map[codes[i]] = i;
        }
        font.MissingGlyph = font.Map.TryGetValue('?', out var q) ? q : 0;
        return font;
    }

    /// <summary>On/off pixels: solid pixels, plus faint ones that are the middle of a thin line (so thin strokes don't vanish).</summary>
    static byte[] Binarize(byte[] c, int w, int h)
    {
        var o = new byte[c.Length];
        int At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 0 : c[y * w + x];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int v = c[y * w + x];
                bool on = v >= 115;
                if (!on && v >= 48)
                {
                    int u = At(x, y - 1), d = At(x, y + 1), l = At(x - 1, y), r = At(x + 1, y);
                    on = (v >= u && v > d) || (v > u && v >= d) || (v >= l && v > r) || (v > l && v >= r);
                }
                o[y * w + x] = on ? (byte)255 : (byte)0;
            }
        return o;
    }

    public static ConvertResult Convert(FontFamily family, string fileName, int pixelHeight, bool bold, int bpp, IReadOnlyList<int> codes, string sample)
    {
        var font = Make(family, pixelHeight, bold, bpp, codes);
        var data = font.Build();
        var back = NFont.Parse(data);
        var r = new ConvertResult();
        r.Files.Add(new OutFile(fileName + ".nftr", data));
        var text = back.RenderText(string.IsNullOrEmpty(sample) ? "The quick brown fox jumps over the lazy dog." : sample, 0xFF000000u, 512);
        r.Preview.Add(OnWhite(text));
        r.Preview.Add(back.RenderSheet());
        r.Facts.Add(back.Describe());
        r.Facts.Add($"Each letter: up to {back.CellWidth}×{back.CellHeight} pixels");
        r.Facts.Add($"Font file: {data.Length / 1024.0:0.0} KB");
        var missing = codes.Where(c => !family.FamilyTypefaces.Any() || !HasGlyph(family, c)).Take(6).ToList();
        if (missing.Count > 0)
            r.Warnings.Add($"This font doesn't have some letters (like “{string.Concat(missing.Select(char.ConvertFromUtf32))}”); Windows filled them in from another font.");
        return r;
    }

    static bool HasGlyph(FontFamily family, int code)
    {
        foreach (var tf in family.GetTypefaces())
            if (tf.TryGetGlyphTypeface(out var gt) && gt.CharacterToGlyphMap.ContainsKey(code)) return true;
        return false;
    }

    public static Img OnWhite(Img img)
    {
        var px = new uint[img.Pixels.Length];
        for (int i = 0; i < px.Length; i++)
        {
            uint p = img.Pixels[i], a = p >> 24;
            uint Ch(int sh) => (((p >> sh) & 0xFF) * a + 255 * (255 - a)) / 255;
            px[i] = 0xFF000000u | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
        }
        return new Img(img.Width, img.Height, px);
    }
}
