using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public sealed record OutFile(string Name, byte[] Data);

/// <summary>What a conversion made: the DS files, a preview decoded back from those files, and facts/warnings.</summary>
public sealed class ConvertResult
{
    public List<OutFile> Files { get; } = new();
    public List<Img> Preview { get; } = new();
    /// <summary>How long each preview frame shows, in 1/60 s.</summary>
    public List<int> Durations { get; } = new();
    public List<string> Facts { get; } = new();
    public List<string> Warnings { get; } = new();
    public int TotalBytes => Files.Sum(f => f.Data.Length);
    /// <summary>For sounds: what it will sound like (decoded back from the DS files).</summary>
    public Audio? Audio { get; set; }
    /// <summary>For text: the messages read back from the DS file.</summary>
    public string? Text { get; set; }
}

public static class DsConverter
{
    public const int MaxBgTiles = 1024;
    public const int SpriteVramUnits = 1024; // 32 KB of 32-byte units with 1D 32 KB mapping

    static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    static ushort[] PaletteWithClear(IEnumerable<Img> imgs, bool bpp8, out int used)
    {
        var pal = Quantizer.BuildPalette(imgs, bpp8 ? 255 : 15);
        used = pal.Length;
        var full = new ushort[bpp8 ? 256 : 16];
        pal.CopyTo(full, 1);
        return full;
    }

    static byte[] Tile(byte[] idx, int w, int tx, int ty)
    {
        var t = new byte[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                t[y * 8 + x] = idx[(ty * 8 + y) * w + tx * 8 + x];
        return t;
    }

    static byte[] Flip(byte[] t, bool h, bool v)
    {
        var o = new byte[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                o[y * 8 + x] = t[(v ? 7 - y : y) * 8 + (h ? 7 - x : x)];
        return o;
    }

    static string Key(byte[] t) => System.Convert.ToBase64String(t);

    static Img PadTo8(Img img) =>
        img.Width % 8 == 0 && img.Height % 8 == 0 ? img : ImageLoader.Crop(img, 0, 0, ImageLoader.RoundUp8(img.Width), ImageLoader.RoundUp8(img.Height));

    // ================================================================ background

    public static ConvertResult Background(Img img, string name, bool bpp8, bool dither, bool reuseFlipped)
    {
        img = PadTo8(img);
        int w = img.Width, h = img.Height;
        var r = new ConvertResult();
        var pal = PaletteWithClear(new[] { img }, bpp8, out int used);
        var idx = Quantizer.Map(img, pal, dither, true, 1);

        var tiles = new List<byte[]> { new byte[64] };
        var seen = new Dictionary<string, ushort> { [Key(tiles[0])] = 0 };
        var map = new ushort[(w / 8) * (h / 8)];
        for (int ty = 0; ty < h / 8; ty++)
            for (int tx = 0; tx < w / 8; tx++)
            {
                var t = Tile(idx, w, tx, ty);
                ushort entry;
                if (seen.TryGetValue(Key(t), out var hit)) entry = hit;
                else if (reuseFlipped && seen.TryGetValue(Key(Flip(t, true, false)), out hit)) entry = (ushort)(hit | 0x400);
                else if (reuseFlipped && seen.TryGetValue(Key(Flip(t, false, true)), out hit)) entry = (ushort)(hit | 0x800);
                else if (reuseFlipped && seen.TryGetValue(Key(Flip(t, true, true)), out hit)) entry = (ushort)(hit | 0xC00);
                else
                {
                    entry = (ushort)Math.Min(tiles.Count, 0x3FF);
                    seen[Key(t)] = entry;
                    tiles.Add(t);
                }
                map[ty * (w / 8) + tx] = entry;
            }

        var ncgr = NTiles.Build(tiles.SelectMany(t => t).ToArray(), bpp8, Math.Min(tiles.Count, 32), (tiles.Count + 31) / 32, false);
        var nclr = NPalette.Build(pal, bpp8);
        var nscr = NScreen.Build(map, w, h);
        r.Files.Add(new(name + ".ncgr", ncgr));
        r.Files.Add(new(name + ".nclr", nclr));
        r.Files.Add(new(name + ".nscr", nscr));
        r.Preview.Add(GfxRender.Screen(NScreen.Parse(nscr), NTiles.Parse(ncgr), NPalette.Parse(nclr), true));

        r.Facts.Add($"{w}×{h} pixels ({w / 8}×{h / 8} tiles on screen)");
        r.Facts.Add($"{Plural(used, "color")} of {(bpp8 ? 255 : 15)} (+ see-through)");
        r.Facts.Add($"{Plural(tiles.Count, "different tile")} of {MaxBgTiles:N0}");
        r.Facts.Add($"Tile memory: {tiles.Count * (bpp8 ? 64 : 32) / 1024.0:0.0} KB");
        if (tiles.Count > MaxBgTiles)
            r.Warnings.Add($"Too detailed: {tiles.Count:N0} different tiles, but a DS background can only use {MaxBgTiles:N0}. Try a smaller size, fewer colors, or a simpler picture.");
        if (w > 512 || h > 512)
            r.Warnings.Add("DS backgrounds can be at most 512×512 pixels.");
        return r;
    }

    // ================================================================ tile sheet

    public static ConvertResult TileSheet(Img img, string name, bool bpp8, bool dither)
    {
        img = PadTo8(img);
        int w = img.Width, h = img.Height;
        var r = new ConvertResult();
        var pal = PaletteWithClear(new[] { img }, bpp8, out int used);
        var idx = Quantizer.Map(img, pal, dither, true, 1);
        var all = new List<byte>();
        for (int ty = 0; ty < h / 8; ty++)
            for (int tx = 0; tx < w / 8; tx++)
                all.AddRange(Tile(idx, w, tx, ty));
        var ncgr = NTiles.Build(all.ToArray(), bpp8, w / 8, h / 8, false);
        var nclr = NPalette.Build(pal, bpp8);
        r.Files.Add(new(name + ".ncgr", ncgr));
        r.Files.Add(new(name + ".nclr", nclr));
        r.Preview.Add(GfxRender.Tiles(NTiles.Parse(ncgr), NPalette.Parse(nclr), 0, w / 8, true));
        r.Facts.Add($"{w}×{h} pixels = {Plural(w / 8 * (h / 8), "tile")}");
        r.Facts.Add($"{Plural(used, "color")} of {(bpp8 ? 255 : 15)} (+ see-through)");
        return r;
    }

    // ================================================================ sprites and animation

    static readonly (int W, int H)[] OamSizes =
    {
        (64, 64), (64, 32), (32, 64), (32, 32), (32, 16), (16, 32), (32, 8), (8, 32), (16, 16), (16, 8), (8, 16), (8, 8),
    };

    /// <summary>Covers a w×h area (multiples of 8) with as few hardware sprite pieces as possible.</summary>
    public static List<(int X, int Y, int W, int H)> CoverWithOams(int w, int h)
    {
        var list = new List<(int, int, int, int)>();
        void Cover(int x, int y, int cw, int ch)
        {
            if (cw <= 0 || ch <= 0) return;
            var (sw, sh) = OamSizes.First(s => s.W <= cw && s.H <= ch);
            list.Add((x, y, sw, sh));
            Cover(x + sw, y, cw - sw, sh);
            Cover(x, y + sh, cw, ch - sh);
        }
        Cover(0, 0, w, h);
        return list;
    }

    public static ConvertResult Sprite(IReadOnlyList<Frame> frames, string name, bool bpp8, bool dither)
    {
        var r = new ConvertResult();
        if (frames.Count == 0) throw new ArgumentException("No frames to convert.");
        int w = ImageLoader.RoundUp8(frames.Max(f => f.Image.Width)), h = ImageLoader.RoundUp8(frames.Max(f => f.Image.Height));
        if (w > 512 || h > 256) throw new InvalidOperationException($"Sprite frames are {w}×{h}; keep them at most 512×256 (try cutting the picture into frames).");
        var imgs = frames.Select(f => ImageLoader.Crop(f.Image, 0, 0, w, h)).ToList();
        var pal = PaletteWithClear(imgs, bpp8, out int used);
        var pieces = CoverWithOams(w, h);

        var tiles = new List<byte[]>();
        var blocks = new Dictionary<string, int>();
        var cells = new List<NCell>();
        int unitsPerTile = bpp8 ? 2 : 1;
        int oamCount = 0;
        foreach (var img in imgs)
        {
            var idx = Quantizer.Map(img, pal, dither, true, 1);
            var cell = new NCell();
            foreach (var (px, py, pw, ph) in pieces)
            {
                var blockTiles = new List<byte[]>();
                for (int ty = 0; ty < ph / 8; ty++)
                    for (int tx = 0; tx < pw / 8; tx++)
                        blockTiles.Add(Tile(idx, w, px / 8 + tx, py / 8 + ty));
                if (blockTiles.All(t => t.All(b => b == 0))) continue; // nothing visible: no piece needed
                string key = $"{pw}x{ph}:" + string.Concat(blockTiles.Select(Key));
                if (!blocks.TryGetValue(key, out int first))
                {
                    first = tiles.Count;
                    tiles.AddRange(blockTiles);
                    blocks[key] = first;
                }
                cell.Oams.Add(new NOam(px - w / 2, py - h / 2, pw, ph, first * unitsPerTile, 0, false, false, bpp8));
                oamCount++;
            }
            cells.Add(cell);
        }

        var ncgr = NTiles.Build(tiles.Count == 0 ? new byte[64] : tiles.SelectMany(t => t).ToArray(), bpp8, Math.Max(1, Math.Min(tiles.Count, 32)), Math.Max(1, (tiles.Count + 31) / 32), true);
        var nclr = NPalette.Build(pal, bpp8);
        var ncer = NCells.Build(cells);
        r.Files.Add(new(name + ".ncgr", ncgr));
        r.Files.Add(new(name + ".nclr", nclr));
        r.Files.Add(new(name + ".ncer", ncer));
        if (frames.Count > 1)
        {
            var seq = new NSequence { PlayMode = 2 };
            for (int i = 0; i < frames.Count; i++) seq.Frames.Add(new NAnimFrame(i, ToTicks(frames[i].DelayMs)));
            r.Files.Add(new(name + ".nanr", NAnim.Build(new[] { seq })));
        }

        var bank = NCells.Parse(ncer);
        var t2 = NTiles.Parse(ncgr);
        var p2 = NPalette.Parse(nclr);
        foreach (var c in bank.Cells)
        {
            r.Preview.Add(FrameOnCanvas(c, bank, t2, p2, w, h));
        }
        r.Durations.AddRange(frames.Select(f => ToTicks(f.DelayMs)));

        int units = tiles.Count * unitsPerTile;
        r.Facts.Add($"{Plural(frames.Count, "frame")} of {w}×{h}");
        r.Facts.Add($"{Plural(used, "color")} of {(bpp8 ? 255 : 15)} (+ see-through)");
        r.Facts.Add($"{Plural(oamCount, "sprite piece")} ({Plural(pieces.Count, "piece")} per frame at most; the DS shows 128 at once)");
        r.Facts.Add($"Sprite memory: {units * 32 / 1024.0:0.0} KB of {SpriteVramUnits * 32 / 1024} KB ({Plural(tiles.Count, "tile")}, repeats shared)");
        if (units > SpriteVramUnits)
            r.Warnings.Add($"Too big for sprite memory: needs {units * 32 / 1024.0:0.0} KB, but there are only {SpriteVramUnits * 32 / 1024} KB. Use fewer or smaller frames, or 16 colors.");
        if (pieces.Count > 128)
            r.Warnings.Add("Each frame needs more than 128 sprite pieces, which is more than the DS can show.");
        if (frames.Count > 1)
            r.Facts.Add($"Animation: {frames.Sum(f => ToTicks(f.DelayMs)) / 60.0:0.00} s per loop");
        return r;
    }

    /// <summary>Draws a sprite frame on a w×h canvas centered on the sprite's origin (so frames line up).</summary>
    public static Img FrameOnCanvas(NCell c, NCells bank, NTiles t, NPalette p, int w, int h)
    {
        var px = new uint[w * h];
        if (c.Oams.Count == 0) return new Img(w, h, px);
        var img = GfxRender.Cell(c, bank, t, p);
        int ox = c.Oams.Min(o => o.X) + w / 2, oy = c.Oams.Min(o => o.Y) + h / 2;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int dx = ox + x, dy = oy + y;
                if (dx >= 0 && dy >= 0 && dx < w && dy < h) px[dy * w + dx] = img.Pixels[y * img.Width + x];
            }
        return new Img(w, h, px);
    }

    public static int ToTicks(int ms) => Math.Max(1, (int)Math.Round(ms * 60 / 1000.0));

    // ================================================================ 3D texture

    public static ConvertResult Texture(Img img, string name, int format, bool dither)
    {
        var r = new ConvertResult();
        var tex = TextureEncoder.Encode(img, format, dither);
        string texName = name.Length > 16 ? name[..16] : name;
        string palName = (texName.Length > 13 ? texName[..13] : texName) + "_pl";
        var file = Tex0.BuildBtx0(
            new[] { new Tex0.TexInput(texName, format, tex.Width, tex.Height, tex.Texels, tex.Color0Transparent, tex.Info) },
            tex.Palette.Length > 0 ? new[] { new Tex0.PalInput(palName, tex.Palette) } : Array.Empty<Tex0.PalInput>());
        r.Files.Add(new(name + ".nsbtx", file));
        var back = Tex0.Find(file)!;
        r.Preview.Add(back.Decode(0, back.Palettes.Count > 0 ? 0 : -1));
        var (texBytes, palBytes) = TextureEncoder.Cost(tex);
        r.Facts.Add($"{tex.Width}×{tex.Height} · {Tex0.FormatNames[format]}");
        r.Facts.Add($"Texture memory: {texBytes / 1024.0:0.0} KB of 512 KB");
        if (palBytes > 0) r.Facts.Add($"Palette memory: {palBytes:N0} bytes ({Plural(tex.Palette.Length, "color")})");
        if (format == 5 && palBytes > 0x4000 * 4)
            r.Warnings.Add("This 4×4 texture needs too many colors. Try a smaller picture.");
        return r;
    }
}
