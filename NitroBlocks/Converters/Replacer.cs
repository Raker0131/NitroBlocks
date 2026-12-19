using System.IO;
using System.Windows.Media.Imaging;
using NitroBlocks.Images;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public sealed class ReplaceReport
{
    public List<string> Notes { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>Puts the user's picture into the game in place of an existing picture, matching the game's own format.</summary>
public static class Replacer
{
    public static bool CanReplace(ImageItem it) =>
        it.Kind is ImageKind.TileSheet or ImageKind.Background or ImageKind.Sprite or ImageKind.Texture or ImageKind.Icon or ImageKind.Picture;

    /// <summary>Makes the picture exactly w×h: same size → unchanged; otherwise stretched or cropped to fill.</summary>
    public static Img Prepare(Img pic, int w, int h, ReplaceReport report)
    {
        if (pic.Width == w && pic.Height == h) return pic;
        report.Notes.Add($"Your picture was resized from {pic.Width}×{pic.Height} to {w}×{h}.");
        bool sharp = w % pic.Width == 0 && h % pic.Height == 0;   // whole-number enlargements stay crisp
        double ratio = (double)pic.Width / pic.Height / ((double)w / h);
        return ImageLoader.Fit(pic, w, h, ratio is > 0.95 and < 1.05 ? FitMode.Stretch : FitMode.FillCrop, sharp);
    }

    static byte[] ReadPlain(IFileSource s)
    {
        var d = s.Read();
        return Lz.Detect(d) != LzType.None ? Lz.Decompress(d) : d;
    }

    static void WritePlain(IFileSource s, byte[] data)
    {
        // Sources from the scanner already hide compression; a raw source holding LZ data gets re-packed the same way.
        var raw = s.Read();
        var lz = Lz.Detect(raw);
        s.Write(lz != LzType.None ? Lz.Compress(data, lz) : data);
    }

    static ushort[] Row(NPalette p, int row, bool bpp8)
    {
        var c = new ushort[bpp8 ? 256 : 16];
        for (int i = 0; i < c.Length; i++) c[i] = NPalette.ToBgr555(p.Get(row, i, bpp8));
        return c;
    }

    public static ReplaceReport Replace(ImageItem it, ImageRenderer renderer, Img picture, bool dither, IReadOnlyList<ImageItem> all)
    {
        var report = new ReplaceReport();
        switch (it.Kind)
        {
            case ImageKind.TileSheet: TileSheet(it, renderer, picture, dither, report); break;
            case ImageKind.Background: Background(it, renderer, picture, dither, all, report); break;
            case ImageKind.Sprite: SpriteFrame(it, renderer, picture, dither, report); break;
            case ImageKind.Texture: Texture(it, renderer, picture, dither, report); break;
            case ImageKind.Icon: Icon(renderer.Rom, picture, dither, report); break;
            case ImageKind.Picture: Png(it, picture, report); break;
            default: throw new InvalidOperationException("This kind of picture can't be replaced.");
        }
        return report;
    }

    // ---------------------------------------------------------------- tile sheet: same tiles, the game's colors

    static void TileSheet(ImageItem it, ImageRenderer renderer, Img pic, bool dither, ReplaceReport report)
    {
        var file = ReadPlain(it.Source);
        var t = NTiles.Parse(file);
        int wt = it.WidthTiles > 0 ? it.WidthTiles : t.DefaultWidthTiles;
        int ht = (t.TileCount + wt - 1) / wt;
        var img = Prepare(pic, wt * 8, ht * 8, report);
        var pal = Row(renderer.PaletteFor(it, t.Bpp8), it.PaletteRow, t.Bpp8);
        var idx = Quantizer.Map(img, pal, dither, it.Transparent, it.Transparent ? 1 : 0);
        for (int tile = 0; tile < t.TileCount; tile++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    int at = t.IndexOf(tile, x, y, wt);
                    if (at < t.Indices.Length) t.Indices[at] = idx[((tile / wt) * 8 + y) * img.Width + (tile % wt) * 8 + x];
                }
        WritePlain(it.Source, NTiles.WithPixels(file, t.Indices, t.Bpp8));
        report.Notes.Add("The picture now uses the colors already in the game's palette, so other pictures sharing it don't change.");
    }

    // ---------------------------------------------------------------- background: new tiles + map

    static void Background(ImageItem it, ImageRenderer renderer, Img pic, bool dither, IReadOnlyList<ImageItem> all, ReplaceReport report)
    {
        var tilesSrc = it.TilesSource ?? throw new InvalidDataException("No tile graphics found for this background.");
        var screenFile = ReadPlain(it.Source);
        var tileFile = ReadPlain(tilesSrc);
        var s = NScreen.Parse(screenFile);
        var t = NTiles.Parse(tileFile);
        if (t.Linear) throw new NotSupportedException("This background stores its tiles in an unusual way that can't be replaced yet.");
        var img = Prepare(pic, s.Width, s.Height, report);
        var p = renderer.PaletteFor(it, t.Bpp8);

        // Colors: 256-color backgrounds use the whole palette; 16-color ones pick the best palette row per tile
        // from the rows the background already uses.
        var rows = t.Bpp8 ? new List<int> { 0 } : s.Map.Select(e => e >> 12).Distinct().OrderBy(r => r).ToList();
        if (rows.Count == 0) rows.Add(0);
        var rowColors = rows.ToDictionary(r => r, r => Row(p, r, t.Bpp8));

        bool shared = all.Any(o => o != it && o.Kind == ImageKind.Background && o.TilesSource?.Key == tilesSrc.Key);
        var tiles = new List<byte[]>();
        var seen = new Dictionary<string, int>();
        int originalCount = t.TileCount;
        if (shared)
            for (int i = 0; i < t.TileCount; i++) tiles.Add(t.Indices.AsSpan(i * 64, 64).ToArray());
        else if (t.TileCount > 0 && t.Indices.AsSpan(0, 64).IndexOfAnyExcept((byte)0) < 0)
            tiles.Add(new byte[64]);   // the game keeps tile 0 empty; keep it that way
        for (int i = 0; i < tiles.Count; i++) seen.TryAdd(System.Convert.ToBase64String(tiles[i]), i);

        int wt = s.Width / 8;
        var map = new ushort[s.Map.Length];
        for (int ty = 0; ty < s.Height / 8; ty++)
            for (int tx = 0; tx < wt; tx++)
            {
                var block = ImageLoader.Crop(img, tx * 8, ty * 8, 8, 8);
                int bestRow = rows[0]; byte[]? bestIdx = null; long bestErr = long.MaxValue;
                foreach (var r in rows)
                {
                    var idx = Quantizer.Map(block, rowColors[r], dither, it.Transparent, it.Transparent ? 1 : 0);
                    long err = 0;
                    for (int i = 0; i < 64; i++)
                        if (Quantizer.Opaque(block.Pixels[i])) err += Quantizer.Distance(rowColors[r][idx[i]], Quantizer.To555(block.Pixels[i]));
                    if (err < bestErr) { bestErr = err; bestRow = r; bestIdx = idx; }
                }
                var tileBytes = bestIdx!;
                ushort entry = 0;
                bool found = false;
                for (int f = 0; f < 4 && !found; f++)
                {
                    var probe = f == 0 ? tileBytes : Flip(tileBytes, (f & 1) != 0, (f & 2) != 0);
                    if (seen.TryGetValue(System.Convert.ToBase64String(probe), out var hit)) { entry = (ushort)(hit | (f << 10)); found = true; }
                }
                if (!found)
                {
                    entry = (ushort)tiles.Count;
                    seen[System.Convert.ToBase64String(tileBytes)] = tiles.Count;
                    tiles.Add(tileBytes);
                }
                if (ty * wt + tx < map.Length) map[ty * wt + tx] = (ushort)((entry & 0xFFF) | (bestRow << 12));
            }

        if (tiles.Count > 1024)
            throw new InvalidOperationException($"This picture needs {tiles.Count:N0} different tiles, but a DS background can only use 1,024. Try a simpler picture, or one with bigger areas of the same color.");

        WritePlain(tilesSrc, NTiles.WithTiles(tileFile, tiles.SelectMany(x => x).ToArray(), t.Bpp8));
        WritePlain(it.Source, NScreen.WithMap(screenFile, map));
        report.Notes.Add($"Uses {tiles.Count:N0} tiles (was {originalCount:N0}) and the colors already in the game's palette.");
        if (shared) report.Notes.Add("Other backgrounds use the same tile file, so its old tiles were kept and new ones added after them.");
        if (tiles.Count > originalCount)
            report.Warnings.Add($"The tile file got bigger ({originalCount:N0} → {tiles.Count:N0} tiles). Some games only make room for the original amount; if this background looks broken in the game, try a simpler picture.");
    }

    static byte[] Flip(byte[] t, bool h, bool v)
    {
        var o = new byte[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                o[y * 8 + x] = t[(v ? 7 - y : y) * 8 + (h ? 7 - x : x)];
        return o;
    }

    // ---------------------------------------------------------------- sprite: repaint the current frame's tiles

    static void SpriteFrame(ImageItem it, ImageRenderer renderer, Img pic, bool dither, ReplaceReport report)
    {
        var tilesSrc = it.TilesSource ?? throw new InvalidDataException("No tile graphics found for this sprite.");
        var bank = NCells.Parse(ReadPlain(it.Source));
        if (bank.Cells.Count == 0) throw new InvalidDataException("This sprite file has no frames.");
        int frame = Math.Clamp(it.Frame, 0, bank.Cells.Count - 1);
        var cell = bank.Cells[frame];
        if (cell.Oams.Count == 0) throw new InvalidDataException("This frame is empty, so there's nothing to repaint.");
        var tileFile = ReadPlain(tilesSrc);
        var t = NTiles.Parse(tileFile);
        var p = renderer.PaletteFor(it, t.Bpp8);

        int minX = cell.Oams.Min(o => o.X), minY = cell.Oams.Min(o => o.Y);
        int w = cell.Oams.Max(o => o.X + o.Width) - minX, h = cell.Oams.Max(o => o.Y + o.Height) - minY;
        var img = Prepare(pic, w, h, report);
        bool twoD = bank.Mapping >= 4;
        int shift = twoD ? 0 : bank.Mapping;
        int sheetW = Math.Max(1, t.DefaultWidthTiles);

        var usedTiles = new HashSet<int>();
        foreach (var o in cell.Oams.AsEnumerable().Reverse())
        {
            var pal = Row(p, o.Palette, t.Bpp8);
            var part = ImageLoader.Crop(img, o.X - minX, o.Y - minY, o.Width, o.Height);
            var idx = Quantizer.Map(part, pal, dither, true, 1);
            int baseUnits = o.Tile << shift, baseTile = t.Bpp8 ? baseUnits / 2 : baseUnits;
            int rowStride = twoD ? (t.Bpp8 ? 16 : 32) : o.Width / 8;
            for (int y = 0; y < o.Height; y++)
                for (int x = 0; x < o.Width; x++)
                {
                    int sx = o.HFlip ? o.Width - 1 - x : x, sy = o.VFlip ? o.Height - 1 - y : y;
                    int tile = baseTile + (sy / 8) * rowStride + sx / 8;
                    usedTiles.Add(tile);
                    int at = t.IndexOf(tile, sx % 8, sy % 8, sheetW);
                    if (at >= 0 && at < t.Indices.Length) t.Indices[at] = idx[y * o.Width + x];
                }
        }
        WritePlain(tilesSrc, NTiles.WithPixels(tileFile, t.Indices, t.Bpp8));
        report.Notes.Add($"Frame {frame + 1} was repainted using the game's colors. Its shape and size stay the same.");

        // Tiles shared with other frames change there too.
        int sharedFrames = 0;
        for (int c = 0; c < bank.Cells.Count; c++)
        {
            if (c == frame) continue;
            foreach (var o in bank.Cells[c].Oams)
            {
                int baseUnits = o.Tile << shift, baseTile = t.Bpp8 ? baseUnits / 2 : baseUnits;
                int rowStride = twoD ? (t.Bpp8 ? 16 : 32) : o.Width / 8;
                bool hit = false;
                for (int ty = 0; ty < o.Height / 8 && !hit; ty++)
                    for (int tx = 0; tx < o.Width / 8 && !hit; tx++)
                        hit = usedTiles.Contains(baseTile + ty * rowStride + tx);
                if (hit) { sharedFrames++; break; }
            }
        }
        if (sharedFrames > 0)
            report.Warnings.Add($"{sharedFrames} other frame{(sharedFrames == 1 ? "" : "s")} share{(sharedFrames == 1 ? "s" : "")} tiles with this one, so {(sharedFrames == 1 ? "it" : "they")} changed too.");
    }

    // ---------------------------------------------------------------- 3D texture

    static void Texture(ImageItem it, ImageRenderer renderer, Img pic, bool dither, ReplaceReport report)
    {
        var file = ReadPlain(it.Source);
        var tex = Tex0.Find(file) ?? throw new InvalidDataException("No textures in this file.");
        var info = tex.Textures[it.TextureIndex];
        var img = Prepare(pic, info.Width, info.Height, report);
        int palIndex = it.TexturePalette == -2 ? tex.DefaultPalette(it.TextureIndex) : it.TexturePalette;
        var (start, length, infoStart, infoLength) = tex.TexelSpan(it.TextureIndex);
        var o = (byte[])file.Clone();
        int need = TextureEncoder.PaletteSize(info.Format);

        if (info.Format == 7)
        {
            var enc = TextureEncoder.Encode(img, 7, dither);
            Array.Copy(enc.Texels, 0, o, start, Math.Min(length, enc.Texels.Length));
        }
        else
        {
            if (palIndex < 0) throw new InvalidDataException("This texture has no palette to go with it.");
            int capacity = tex.PaletteCapacity(palIndex);
            string texName = info.Name;
            string palName = tex.Palettes[palIndex].Name;
            bool ownPalette = palName == texName + "_pl" || palName == texName || tex.Textures.Count == tex.Palettes.Count;

            if (info.Format == 5)
            {
                var enc = TextureEncoder.Encode(img, 5, dither, capacity);
                Array.Copy(enc.Texels, 0, o, start, Math.Min(length, enc.Texels.Length));
                Array.Copy(enc.Info!, 0, o, infoStart, Math.Min(infoLength, enc.Info!.Length));
                WriteColors(o, tex.PaletteStart(palIndex), enc.Palette);
                report.Notes.Add($"Uses {enc.Palette.Length} of the {capacity} colors this texture has room for.");
                if (!ownPalette) report.Warnings.Add("Other textures may share this palette and could look different now.");
            }
            else if (ownPalette && capacity >= need)
            {
                var enc = TextureEncoder.Encode(img, info.Format, dither);
                if (info.Color0Transparent != enc.Color0Transparent && info.Format is 2 or 3 or 4)
                {
                    // Keep the game's see-through setting: re-map with the texture's own rule.
                    var pal = enc.Palette;
                    var idx = Quantizer.Map(img, pal, dither, info.Color0Transparent, info.Color0Transparent ? 1 : 0);
                    enc = enc with { Texels = PackIndices(idx, info.Format) };
                }
                Array.Copy(enc.Texels, 0, o, start, Math.Min(length, enc.Texels.Length));
                WriteColors(o, tex.PaletteStart(palIndex), enc.Palette.Take(need).ToArray());
                report.Notes.Add("The texture got new colors picked for your picture.");
            }
            else
            {
                // Shared palette: keep the game's colors.
                var pal = tex.PaletteColors(palIndex, need);
                byte[] texels;
                if (info.Format is 1 or 6)
                {
                    int alphaMax = info.Format == 1 ? 7 : 31, sh = info.Format == 1 ? 5 : 3;
                    var opaque = new Img(img.Width, img.Height, img.Pixels.Select(px => px | 0xFF000000u).ToArray());
                    var idx = Quantizer.Map(opaque, pal, dither, false);
                    texels = new byte[idx.Length];
                    for (int i = 0; i < idx.Length; i++) texels[i] = (byte)(idx[i] | ((int)Math.Round((img.Pixels[i] >> 24) * alphaMax / 255.0) << sh));
                }
                else
                {
                    var idx = Quantizer.Map(img, pal, dither, info.Color0Transparent, info.Color0Transparent ? 1 : 0);
                    texels = PackIndices(idx, info.Format);
                }
                Array.Copy(texels, 0, o, start, Math.Min(length, texels.Length));
                report.Notes.Add("This texture shares its palette with others, so your picture uses the colors already there.");
            }
        }
        WritePlain(it.Source, o);
    }

    static void WriteColors(byte[] o, int at, ushort[] colors)
    {
        for (int i = 0; i < colors.Length && at + i * 2 + 2 <= o.Length; i++) Bin.SetU16(o, at + i * 2, colors[i]);
    }

    static byte[] PackIndices(byte[] idx, int format)
    {
        int bits = format == 2 ? 2 : format == 3 ? 4 : 8;
        var t = new byte[idx.Length * bits / 8];
        for (int i = 0; i < idx.Length; i++) t[i * bits / 8] |= (byte)(idx[i] << ((i * bits) % 8));
        return t;
    }

    // ---------------------------------------------------------------- game icon (banner)

    static readonly (int CrcAt, int Start, int End, ushort MinVersion)[] BannerCrcs =
    {
        (0x02, 0x20, 0x840, 1), (0x04, 0x20, 0x940, 2), (0x06, 0x20, 0xA40, 3), (0x08, 0x1240, 0x23C0, 0x103),
    };

    static void Icon(NdsRom rom, Img pic, bool dither, ReplaceReport report)
    {
        var src = new RomRegionSource(rom, RegionKind.Banner, "banner.bin");
        var b = src.Read();
        var img = Prepare(pic, 32, 32, report);
        var pal = Quantizer.BuildPalette(new[] { img }, 15);
        var full = new ushort[16];
        pal.CopyTo(full, 1);
        var idx = Quantizer.Map(img, full, dither, true, 1);
        for (int tile = 0; tile < 16; tile++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x += 2)
                {
                    int px = (tile % 4) * 8 + x, py = (tile / 4) * 8 + y;
                    b[0x20 + tile * 32 + y * 4 + x / 2] = (byte)(idx[py * 32 + px] | (idx[py * 32 + px + 1] << 4));
                }
        for (int i = 0; i < 16; i++) Bin.SetU16(b, 0x220 + i * 2, full[i]);
        FixBannerCrcs(b);
        src.Write(b);
        report.Notes.Add("The game icon was changed. It shows on the DS menu and in emulators.");
        if (rom.IsDsi) report.Warnings.Add("DSi games can also have an animated icon; only the normal icon was changed.");
    }

    public static void FixBannerCrcs(byte[] b)
    {
        ushort version = Bin.U16(b, 0);
        foreach (var (at, start, end, min) in BannerCrcs)
            if (version >= min && end <= b.Length && (min != 0x103 || version == 0x103))
                Bin.SetU16(b, at, Crc16.Compute(b, start, end - start));
    }

    // ---------------------------------------------------------------- plain PNG inside the game

    static void Png(ImageItem it, Img pic, ReplaceReport report)
    {
        var old = ImageLoader.Load(it.Source.Read())[0].Image;
        var img = Prepare(pic, old.Width, old.Height, report);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(ImageRenderer.ToBitmap(img)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        it.Source.Write(ms.ToArray());
    }
}
