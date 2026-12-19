using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public sealed record EncodedTexture(int Format, int Width, int Height, byte[] Texels, byte[]? Info, ushort[] Palette, bool Color0Transparent);

/// <summary>Turns a picture into a DS 3D texture in any of the 7 formats.</summary>
public static class TextureEncoder
{
    public static readonly int[] Sizes = { 8, 16, 32, 64, 128, 256, 512, 1024 };

    public static int PaletteSize(int format) => format switch { 1 => 32, 2 => 4, 3 => 16, 4 => 256, 6 => 8, _ => 0 };

    /// <summary>Bytes the texture uses in video memory (texels + 4×4 info) and in palette memory.</summary>
    public static (int Texels, int Palette) Cost(EncodedTexture t) => (t.Texels.Length + (t.Info?.Length ?? 0), t.Palette.Length * 2);

    public static bool IsValidSize(int v) => Sizes.Contains(v);

    public static EncodedTexture Encode(Img img, int format, bool dither, int? maxPalette = null)
    {
        if (!IsValidSize(img.Width) || !IsValidSize(img.Height)) throw new ArgumentException("Texture sides must be 8, 16, 32 … 1024 pixels.");
        int w = img.Width, h = img.Height, n = w * h;
        switch (format)
        {
            case 7:
            {
                var t = new byte[n * 2];
                for (int i = 0; i < n; i++)
                {
                    uint p = img.Pixels[i];
                    Bin.SetU16(t, i * 2, Quantizer.Opaque(p) ? (ushort)(Quantizer.To555(p) | 0x8000) : (ushort)0);
                }
                return new(7, w, h, t, null, Array.Empty<ushort>(), false);
            }
            case 2:
            case 3:
            case 4:
            {
                int size = PaletteSize(format);
                bool clear = Quantizer.HasTransparency(new[] { img });
                var pal = Quantizer.BuildPalette(new[] { img }, size - (clear ? 1 : 0));
                var full = (clear ? new ushort[] { 0 }.Concat(pal) : pal).ToArray();
                if (full.Length == 0) full = new ushort[] { 0 };
                var idx = Quantizer.Map(img, full, dither, clear, clear ? 1 : 0);
                int bits = format == 2 ? 2 : format == 3 ? 4 : 8;
                var t = new byte[n * bits / 8];
                for (int i = 0; i < n; i++) t[i * bits / 8] |= (byte)(idx[i] << ((i * bits) % 8));
                return new(format, w, h, t, null, Pad(full, size), clear);
            }
            case 1:
            case 6:
            {
                int colors = format == 1 ? 32 : 8, alphaMax = format == 1 ? 7 : 31, shift = format == 1 ? 5 : 3;
                var pal = Quantizer.BuildPalette(new[] { img }, colors, minAlpha: 1);
                if (pal.Length == 0) pal = new ushort[] { 0 };
                var opaque = new Img(w, h, img.Pixels.Select(p => p | 0xFF000000u).ToArray());
                var idx = Quantizer.Map(opaque, pal, dither, false);
                var t = new byte[n];
                for (int i = 0; i < n; i++)
                {
                    int a = (int)Math.Round((img.Pixels[i] >> 24) * alphaMax / 255.0);
                    t[i] = (byte)(idx[i] | (a << shift));
                }
                return new(format, w, h, t, null, Pad(pal, colors), false);
            }
            case 5:
                return Encode4x4(img, maxPalette);
            default:
                throw new ArgumentException("Unknown texture format.");
        }
    }

    static ushort[] Pad(ushort[] p, int size) => p.Length >= size ? p.Take(size).ToArray() : p.Concat(new ushort[size - p.Length]).ToArray();

    // ---------------------------------------------------------------- 4×4 compressed

    static ushort Mix(ushort a, ushort b, int wa, int wb)
    {
        // Matches how the DS blends: per 8-bit channel, then shown in 5 bits.
        uint ca = NPalette.FromBgr555(a), cb = NPalette.FromBgr555(b);
        uint Ch(int sh) => (uint)((((ca >> sh) & 0xFF) * wa + ((cb >> sh) & 0xFF) * wb) / (wa + wb));
        return Quantizer.To555(0xFF000000u | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0));
    }

    static EncodedTexture Encode4x4(Img img, int? maxPalette)
    {
        int w = img.Width, h = img.Height, bw = w / 4, bh = h / 4;
        var texels = new byte[bw * bh * 4];
        var info = new byte[bw * bh * 2];
        var pal = new List<ushort>();
        var known = new Dictionary<ulong, int>();

        int AddColors(params ushort[] cs)
        {
            ulong key = (ulong)cs.Length << 60;
            for (int i = 0; i < cs.Length; i++) key |= (ulong)cs[i] << (i * 15);
            if (known.TryGetValue(key, out var at)) return at;
            if (pal.Count % 2 != 0) pal.Add(0);
            at = pal.Count / 2;
            pal.AddRange(cs);
            if (pal.Count % 2 != 0) pal.Add(0);
            known[key] = at;
            return at;
        }

        var block = new ushort[16];
        var clear = new bool[16];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                bool anyClear = false;
                for (int i = 0; i < 16; i++)
                {
                    uint p = img.Pixels[(by * 4 + i / 4) * w + bx * 4 + i % 4];
                    clear[i] = !Quantizer.Opaque(p);
                    anyClear |= clear[i];
                    block[i] = Quantizer.To555(p);
                }
                var unique = Enumerable.Range(0, 16).Where(i => !clear[i]).Select(i => block[i]).Distinct().ToList();

                ushort[] colors;    // the 4 colors the block can use (index 3 may be see-through)
                int mode, unit;
                if (anyClear && unique.Count <= 3)
                {
                    while (unique.Count < 3) unique.Add(unique.Count > 0 ? unique[0] : (ushort)0);
                    mode = 0; unit = AddColors(unique[0], unique[1], unique[2]);
                    colors = new[] { unique[0], unique[1], unique[2], (ushort)0 };
                }
                else if (!anyClear && unique.Count <= 2)
                {
                    if (unique.Count == 1) unique.Add(unique[0]);
                    // Two exact colors: mode 2 with just two entries used would waste space, so use mode 3's ends.
                    mode = 3; unit = AddColors(unique[0], unique[1]);
                    colors = new[] { unique[0], unique[1], Mix(unique[0], unique[1], 5, 3), Mix(unique[0], unique[1], 3, 5) };
                }
                else if (!anyClear && unique.Count <= 4)
                {
                    mode = 2; unit = AddColors(unique[0], unique[1], unique[2], unique[3]);
                    colors = unique.ToArray();
                }
                else
                {
                    // Pick the two colors furthest apart and blend between them.
                    ushort a = unique[0], b = unique[0]; int far = -1;
                    for (int i = 0; i < unique.Count; i++)
                        for (int j = i + 1; j < unique.Count; j++)
                        {
                            int d = Quantizer.Distance(unique[i], unique[j]);
                            if (d > far) { far = d; a = unique[i]; b = unique[j]; }
                        }
                    if (anyClear)
                    {
                        mode = 1; colors = new[] { a, b, Mix(a, b, 1, 1), (ushort)0 };
                    }
                    else
                    {
                        mode = 3; colors = new[] { a, b, Mix(a, b, 5, 3), Mix(a, b, 3, 5) };
                    }
                    unit = AddColors(a, b);
                }

                int bi = by * bw + bx;
                for (int y = 0; y < 4; y++)
                {
                    byte row = 0;
                    for (int x = 0; x < 4; x++)
                    {
                        int i = y * 4 + x, k;
                        if (clear[i]) k = 3;
                        else
                        {
                            int usable = mode is 0 or 1 ? 3 : 4;
                            k = 0; int bd = int.MaxValue;
                            for (int c = 0; c < usable; c++)
                            {
                                int d = Quantizer.Distance(colors[c], block[i]);
                                if (d < bd) { bd = d; k = c; }
                            }
                        }
                        row |= (byte)(k << (x * 2));
                    }
                    texels[bi * 4 + y] = row;
                }
                Bin.SetU16(info, bi * 2, (ushort)((unit & 0x3FFF) | (mode << 14)));
            }
        if (maxPalette is int max && pal.Count > max)
            throw new InvalidOperationException($"This picture needs {pal.Count} colors in 4×4 compressed format, but there is only room for {max}.");
        return new(5, w, h, texels, info, pal.ToArray(), false);
    }
}
