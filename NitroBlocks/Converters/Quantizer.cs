using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>Reduces pictures to the few colors the DS can show, in its 15-bit color format.</summary>
public static class Quantizer
{
    public static int To5(int v8) => (v8 * 31 + 127) / 255;

    public static ushort To555(uint bgra) =>
        (ushort)(To5((int)((bgra >> 16) & 0xFF)) | (To5((int)((bgra >> 8) & 0xFF)) << 5) | (To5((int)(bgra & 0xFF)) << 10));

    public static bool Opaque(uint bgra) => (bgra >> 24) >= 128;

    static int R(ushort c) => c & 31;
    static int G(ushort c) => (c >> 5) & 31;
    static int B(ushort c) => (c >> 10) & 31;

    public static int Distance(ushort a, ushort b)
    {
        int dr = R(a) - R(b), dg = G(a) - G(b), db = B(a) - B(b);
        return 3 * dr * dr + 4 * dg * dg + 2 * db * db;
    }

    public static Dictionary<ushort, int> Histogram(IEnumerable<Img> images, int minAlpha = 128)
    {
        var h = new Dictionary<ushort, int>();
        foreach (var img in images)
            foreach (var p in img.Pixels)
                if ((p >> 24) >= minAlpha)
                {
                    var c = To555(p);
                    h[c] = h.TryGetValue(c, out var n) ? n + 1 : 1;
                }
        return h;
    }

    public static bool HasTransparency(IEnumerable<Img> images) => images.Any(i => i.Pixels.Any(p => !Opaque(p)));

    /// <summary>Picks at most <paramref name="max"/> colors that best represent the pictures (exact when they already use few colors).</summary>
    public static ushort[] BuildPalette(IEnumerable<Img> images, int max, int minAlpha = 128) => BuildPalette(Histogram(images, minAlpha), max);

    public static ushort[] BuildPalette(Dictionary<ushort, int> hist, int max)
    {
        if (max <= 0 || hist.Count == 0) return Array.Empty<ushort>();
        if (hist.Count <= max) return hist.OrderByDescending(k => k.Value).Select(k => k.Key).ToArray();

        // Median cut: keep splitting the box with the most spread along its widest color channel.
        var colors = hist.Select(k => (C: k.Key, N: k.Value)).ToList();
        var boxes = new List<List<(ushort C, int N)>> { colors };
        while (boxes.Count < max)
        {
            List<(ushort C, int N)>? best = null; int bestScore = -1, bestAxis = 0;
            foreach (var box in boxes)
            {
                if (box.Count < 2) continue;
                for (int axis = 0; axis < 3; axis++)
                {
                    int lo = 31, hi = 0;
                    foreach (var (c, _) in box) { int v = Ch(c, axis); lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                    int spread = (hi - lo) * (axis == 1 ? 4 : axis == 0 ? 3 : 2);
                    long weight = box.Sum(x => (long)x.N);
                    int score = (int)Math.Min(int.MaxValue, spread * Math.Sqrt(weight) * 16);
                    if (score > bestScore) { bestScore = score; best = box; bestAxis = axis; }
                }
            }
            if (best == null || bestScore <= 0) break;
            best.Sort((a, b) => Ch(a.C, bestAxis).CompareTo(Ch(b.C, bestAxis)));
            long total = best.Sum(x => (long)x.N), run = 0;
            int cut = 1;
            for (int i = 0; i < best.Count - 1; i++) { run += best[i].N; if (run * 2 >= total) { cut = i + 1; break; } }
            boxes.Remove(best);
            boxes.Add(best.GetRange(0, cut));
            boxes.Add(best.GetRange(cut, best.Count - cut));
        }

        var pal = boxes.Select(Average).ToArray();

        // A few rounds of k-means to tighten the colors.
        for (int round = 0; round < 4; round++)
        {
            var sum = new long[pal.Length, 4];
            foreach (var (c, n) in colors)
            {
                int k = Nearest(pal, c);
                sum[k, 0] += R(c) * (long)n; sum[k, 1] += G(c) * (long)n; sum[k, 2] += B(c) * (long)n; sum[k, 3] += n;
            }
            for (int k = 0; k < pal.Length; k++)
                if (sum[k, 3] > 0)
                    pal[k] = (ushort)((int)Math.Round((double)sum[k, 0] / sum[k, 3]) | ((int)Math.Round((double)sum[k, 1] / sum[k, 3]) << 5) | ((int)Math.Round((double)sum[k, 2] / sum[k, 3]) << 10));
        }
        return pal.Distinct().ToArray();
    }

    static int Ch(ushort c, int axis) => axis == 0 ? R(c) : axis == 1 ? G(c) : B(c);

    static ushort Average(List<(ushort C, int N)> box)
    {
        long r = 0, g = 0, b = 0, n = 0;
        foreach (var (c, k) in box) { r += R(c) * (long)k; g += G(c) * (long)k; b += B(c) * (long)k; n += k; }
        if (n == 0) return 0;
        return (ushort)((int)Math.Round((double)r / n) | ((int)Math.Round((double)g / n) << 5) | ((int)Math.Round((double)b / n) << 10));
    }

    public static int Nearest(IReadOnlyList<ushort> pal, ushort c, int start = 0)
    {
        int best = start, bd = int.MaxValue;
        for (int i = start; i < pal.Count; i++)
        {
            int d = Distance(pal[i], c);
            if (d < bd) { bd = d; best = i; if (d == 0) break; }
        }
        return best;
    }

    /// <summary>Turns a picture into palette indexes. Pixels that are see-through become 0 when <paramref name="transparent0"/>; other pixels only use indexes from <paramref name="first"/> on.</summary>
    public static byte[] Map(Img img, IReadOnlyList<ushort> pal, bool dither, bool transparent0, int first = 0)
    {
        var o = new byte[img.Pixels.Length];
        var cache = new short[32768];
        Array.Fill(cache, (short)-1);
        int Look(ushort c)
        {
            if (cache[c] < 0) cache[c] = (short)Nearest(pal, c, first);
            return cache[c];
        }

        if (!dither)
        {
            for (int i = 0; i < o.Length; i++)
            {
                uint p = img.Pixels[i];
                o[i] = transparent0 && !Opaque(p) ? (byte)0 : (byte)Look(To555(p));
            }
            return o;
        }

        // Floyd–Steinberg error diffusion in 8-bit space.
        int w = img.Width, h = img.Height;
        var err = new float[(w + 2) * 2 * 3];
        for (int y = 0; y < h; y++)
        {
            int cur = (y % 2) * (w + 2) * 3, nxt = ((y + 1) % 2) * (w + 2) * 3;
            Array.Clear(err, nxt, (w + 2) * 3);
            for (int x = 0; x < w; x++)
            {
                uint p = img.Pixels[y * w + x];
                if (transparent0 && !Opaque(p)) { o[y * w + x] = 0; continue; }
                int e = cur + (x + 1) * 3;
                float r = ((p >> 16) & 0xFF) + err[e], g = ((p >> 8) & 0xFF) + err[e + 1], b = (p & 0xFF) + err[e + 2];
                int ri = Math.Clamp((int)Math.Round(r), 0, 255), gi = Math.Clamp((int)Math.Round(g), 0, 255), bi = Math.Clamp((int)Math.Round(b), 0, 255);
                ushort c = (ushort)(To5(ri) | (To5(gi) << 5) | (To5(bi) << 10));
                int k = Look(c);
                o[y * w + x] = (byte)k;
                uint q = NPalette.FromBgr555(pal[k]);
                float er = r - ((q >> 16) & 0xFF), eg = g - ((q >> 8) & 0xFF), eb = b - (q & 0xFF);
                void Add(int at, float f) { err[at] += er * f; err[at + 1] += eg * f; err[at + 2] += eb * f; }
                Add(cur + (x + 2) * 3, 7f / 16);
                Add(nxt + x * 3, 3f / 16);
                Add(nxt + (x + 1) * 3, 5f / 16);
                Add(nxt + (x + 2) * 3, 1f / 16);
            }
        }
        return o;
    }
}
