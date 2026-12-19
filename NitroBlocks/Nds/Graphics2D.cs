using System.IO;
using System.Text;

namespace NitroBlocks.Nds;

/// <summary>Helpers for Nintendo's "Nitro" file layout: a 16-byte header followed by sections.</summary>
public static class Nitro
{
    public static int FindSection(byte[] d, string magic)
    {
        if (d.Length < 0x10) return -1;
        int pos = Bin.U16(d, 12);
        int count = Bin.U16(d, 14);
        for (int i = 0; i < Math.Max(count, 1) && pos + 8 <= d.Length; i++)
        {
            if (Bin.Magic(d.AsSpan(pos), magic)) return pos;
            uint size = Bin.U32(d, pos + 4);
            if (size < 8) break;
            pos += (int)size;
        }
        return -1;
    }

    public static int RequireSection(byte[] d, string magic) =>
        FindSection(d, magic) is var s && s >= 0 ? s : throw new InvalidDataException($"The file is damaged (no {magic} section).");

    /// <summary>Builds a complete Nitro file from a reversed file magic (e.g. "RLCN") and its sections.</summary>
    public static byte[] Wrap(string fileMagic, ushort version, params byte[][] sections)
    {
        int total = 0x10 + sections.Sum(s => s.Length);
        var o = new byte[total];
        Encoding.ASCII.GetBytes(fileMagic).CopyTo(o, 0);
        o[4] = 0xFF; o[5] = 0xFE;
        Bin.SetU16(o, 6, version);
        Bin.SetU32(o, 8, (uint)total);
        Bin.SetU16(o, 12, 0x10);
        Bin.SetU16(o, 14, (ushort)sections.Length);
        int p = 0x10;
        foreach (var s in sections) { s.CopyTo(o, p); p += s.Length; }
        return o;
    }

    /// <summary>Returns a copy of a Nitro file with one section swapped for a new one (other sections kept).</summary>
    public static byte[] ReplaceSection(byte[] d, string magic, byte[] newSection)
    {
        int headerSize = Bin.U16(d, 12), count = Bin.U16(d, 14);
        var parts = new List<byte[]>();
        int pos = headerSize;
        bool done = false;
        for (int i = 0; i < count && pos + 8 <= d.Length; i++)
        {
            int size = (int)Bin.U32(d, pos + 4);
            if (size < 8 || pos + size > d.Length) size = d.Length - pos;
            bool hit = !done && Bin.Magic(d.AsSpan(pos), magic);
            parts.Add(hit ? newSection : d.AsSpan(pos, size).ToArray());
            done |= hit;
            pos += size;
        }
        if (!done) throw new InvalidDataException($"The file has no {magic} section.");
        var o = new byte[headerSize + parts.Sum(x => x.Length)];
        Array.Copy(d, o, headerSize);
        int p = headerSize;
        foreach (var x in parts) { x.CopyTo(o, p); p += x.Length; }
        Bin.SetU32(o, 8, (uint)o.Length);
        return o;
    }

    public static byte[] Section(string magic, int headerBytes, byte[] payload)
    {
        int size = (int)Bin.Align((uint)(8 + headerBytes + payload.Length), 4);
        var s = new byte[size];
        Encoding.ASCII.GetBytes(magic).CopyTo(s, 0);
        Bin.SetU32(s, 4, (uint)size);
        payload.CopyTo(s, 8 + headerBytes);
        return s;
    }
}

/// <summary>A DS color palette (NCLR).</summary>
public sealed class NPalette
{
    public uint[] Colors { get; init; } = Array.Empty<uint>();
    public bool Is8bpp { get; init; }
    public int RowCount => Math.Max(1, (Colors.Length + 15) / 16);

    /// <summary>Converts a DS color (5 bits each of red, green, blue) to BGRA.</summary>
    public static uint FromBgr555(ushort c)
    {
        int r = (c & 0x1F) << 3, g = ((c >> 5) & 0x1F) << 3, b = ((c >> 10) & 0x1F) << 3;
        r |= r >> 5; g |= g >> 5; b |= b >> 5;
        return 0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b;
    }

    public static ushort ToBgr555(uint bgra)
    {
        int r = (int)((bgra >> 16) & 0xFF), g = (int)((bgra >> 8) & 0xFF), b = (int)(bgra & 0xFF);
        return (ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));
    }

    public static NPalette Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "TTLP");
        uint depth = Bin.U32(d, s + 8);
        long size = Bin.U32(d, s + 0x10);
        long start = s + 8 + Bin.U32(d, s + 0x14);
        if (start < 0 || start >= d.Length) start = s + 0x18;
        size = Math.Min(size, d.Length - start);
        var colors = new uint[size / 2];
        for (int i = 0; i < colors.Length; i++) colors[i] = FromBgr555(Bin.U16(d, start + i * 2));
        return new NPalette { Colors = colors, Is8bpp = depth == 4 };
    }

    public static NPalette Grayscale(bool bpp8)
    {
        int n = bpp8 ? 256 : 16;
        var c = new uint[n];
        for (int i = 0; i < n; i++)
        {
            uint v = (uint)(i * 255 / (n - 1));
            c[i] = 0xFF000000u | (v << 16) | (v << 8) | v;
        }
        return new NPalette { Colors = c, Is8bpp = bpp8 };
    }

    public uint Get(int row, int index, bool bpp8)
    {
        int i = bpp8 ? index : row * 16 + index;
        return i < Colors.Length ? Colors[i] : 0xFFFF00FFu; // magenta = missing color
    }

    public static byte[] Build(IReadOnlyList<ushort> colors, bool bpp8)
    {
        var payload = new byte[colors.Count * 2];
        for (int i = 0; i < colors.Count; i++) Bin.SetU16(payload, i * 2, colors[i]);
        var sec = Nitro.Section("TTLP", 0x10, payload);
        Bin.SetU32(sec, 8, bpp8 ? 4u : 3u);
        Bin.SetU32(sec, 0x10, (uint)payload.Length);
        Bin.SetU32(sec, 0x14, 0x10);
        return Nitro.Wrap("RLCN", 0x0100, sec);
    }
}

/// <summary>Tile graphics (NCGR): pixels stored as 8×8 tiles of palette indexes.</summary>
public sealed class NTiles
{
    /// <summary>One palette index per pixel, tile after tile (64 per tile), or row by row if <see cref="Linear"/>.</summary>
    public byte[] Indices { get; init; } = Array.Empty<byte>();
    public bool Bpp8 { get; init; }
    public bool Linear { get; init; }
    public int HeaderWidthTiles { get; init; }
    public int HeaderHeightTiles { get; init; }
    public int TileCount => Indices.Length / 64;

    public int DefaultWidthTiles =>
        HeaderWidthTiles is > 0 and < 0x1000 && HeaderWidthTiles <= Math.Max(1, TileCount) ? HeaderWidthTiles : Math.Clamp(TileCount, 1, 16);

    public static NTiles Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "RAHC");
        int h = Bin.U16(d, s + 8), w = Bin.U16(d, s + 0x0A);
        bool bpp8 = Bin.U32(d, s + 0x0C) == 4;
        bool linear = (Bin.U32(d, s + 0x14) & 0xFF) == 1;
        long size = Bin.U32(d, s + 0x18);
        long start = s + 8 + Bin.U32(d, s + 0x1C);
        if (start < 0 || start >= d.Length) start = s + 0x20;
        size = Math.Min(size, d.Length - start);
        return new NTiles
        {
            Indices = Unpack(d.AsSpan((int)start, (int)size), bpp8),
            Bpp8 = bpp8, Linear = linear,
            HeaderWidthTiles = w == 0xFFFF ? -1 : w, HeaderHeightTiles = h == 0xFFFF ? -1 : h,
        };
    }

    /// <summary>Where the pixel data starts in an NCGR file, and how many bytes it has.</summary>
    public static (int Start, int Length) DataSpan(byte[] d)
    {
        int s = Nitro.RequireSection(d, "RAHC");
        long size = Bin.U32(d, s + 0x18);
        long start = s + 8 + Bin.U32(d, s + 0x1C);
        if (start < 0 || start >= d.Length) start = s + 0x20;
        return ((int)start, (int)Math.Min(size, d.Length - start));
    }

    /// <summary>Copy of an NCGR file with the same layout but new pixels (same number of tiles).</summary>
    public static byte[] WithPixels(byte[] d, byte[] indices, bool bpp8)
    {
        var (start, length) = DataSpan(d);
        var packed = Pack(indices, bpp8);
        var o = (byte[])d.Clone();
        Array.Copy(packed, 0, o, start, Math.Min(length, packed.Length));
        return o;
    }

    /// <summary>Copy of an NCGR file with a different set of tiles (other sections and settings kept).</summary>
    public static byte[] WithTiles(byte[] d, byte[] tileIndices, bool bpp8)
    {
        int s = Nitro.RequireSection(d, "RAHC");
        var payload = Pack(tileIndices, bpp8);
        var sec = Nitro.Section("RAHC", 0x18, payload);
        Array.Copy(d, s + 8, sec, 8, 0x18);
        int tiles = tileIndices.Length / 64;
        int w = Bin.U16(sec, 0x0A);
        if (w != 0xFFFF && w > 0) Bin.SetU16(sec, 8, (ushort)((tiles + w - 1) / w));
        Bin.SetU32(sec, 0x18, (uint)payload.Length);
        Bin.SetU32(sec, 0x1C, 0x18);
        return Nitro.ReplaceSection(d, "RAHC", sec);
    }

    public static byte[] Unpack(ReadOnlySpan<byte> raw, bool bpp8)
    {
        if (bpp8) return raw.ToArray();
        var o = new byte[raw.Length * 2];
        for (int i = 0; i < raw.Length; i++) { o[i * 2] = (byte)(raw[i] & 0xF); o[i * 2 + 1] = (byte)(raw[i] >> 4); }
        return o;
    }

    public static byte[] Pack(byte[] indices, bool bpp8)
    {
        if (bpp8) return (byte[])indices.Clone();
        var o = new byte[indices.Length / 2];
        for (int i = 0; i < o.Length; i++) o[i] = (byte)((indices[i * 2] & 0xF) | ((indices[i * 2 + 1] & 0xF) << 4));
        return o;
    }

    /// <summary>Palette index of pixel (x, y) in tile number <paramref name="tile"/>; -1 if outside the data.</summary>
    public int Pixel(int tile, int x, int y, int sheetWidthTiles)
    {
        int i;
        if (Linear)
        {
            int tx = tile % sheetWidthTiles, ty = tile / sheetWidthTiles;
            i = (ty * 8 + y) * sheetWidthTiles * 8 + tx * 8 + x;
        }
        else i = tile * 64 + y * 8 + x;
        return i >= 0 && i < Indices.Length ? Indices[i] : -1;
    }

    /// <summary>Position in <see cref="Indices"/> of pixel (x, y) of a tile (same rules as <see cref="Pixel"/>).</summary>
    public int IndexOf(int tile, int x, int y, int sheetWidthTiles)
    {
        if (!Linear) return tile * 64 + y * 8 + x;
        int tx = tile % sheetWidthTiles, ty = tile / sheetWidthTiles;
        return (ty * 8 + y) * sheetWidthTiles * 8 + tx * 8 + x;
    }

    /// <summary>Builds an NCGR from tile-ordered palette indexes.</summary>
    public static byte[] Build(byte[] tileIndices, bool bpp8, int widthTiles, int heightTiles, bool oneDimensional)
    {
        var payload = Pack(tileIndices, bpp8);
        var sec = Nitro.Section("RAHC", 0x18, payload);
        Bin.SetU16(sec, 8, (ushort)heightTiles);
        Bin.SetU16(sec, 0x0A, (ushort)widthTiles);
        Bin.SetU32(sec, 0x0C, bpp8 ? 4u : 3u);
        Bin.SetU32(sec, 0x10, oneDimensional ? 0x10u : 0u);
        Bin.SetU32(sec, 0x14, 0);
        Bin.SetU32(sec, 0x18, (uint)payload.Length);
        Bin.SetU32(sec, 0x1C, 0x18);
        return Nitro.Wrap("RGCN", 0x0101, sec);
    }
}

/// <summary>Background map (NSCR): which tile goes where, with flips and palette rows.</summary>
public sealed class NScreen
{
    public int Width { get; init; }
    public int Height { get; init; }
    public ushort[] Map { get; init; } = Array.Empty<ushort>();

    public static NScreen Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "NRCS");
        int w = Bin.U16(d, s + 8), h = Bin.U16(d, s + 0x0A);
        long size = Math.Min(Bin.U32(d, s + 0x10), d.Length - (s + 0x14));
        var map = new ushort[size / 2];
        for (int i = 0; i < map.Length; i++) map[i] = Bin.U16(d, s + 0x14 + i * 2);
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096) { w = 256; h = Math.Max(8, map.Length / 32 * 8); }
        return new NScreen { Width = w, Height = h, Map = map };
    }

    /// <summary>Copy of an NSCR file with a new map of the same size.</summary>
    public static byte[] WithMap(byte[] d, ushort[] map)
    {
        int s = Nitro.RequireSection(d, "NRCS");
        var o = (byte[])d.Clone();
        for (int i = 0; i < map.Length && s + 0x14 + i * 2 + 2 <= o.Length; i++) Bin.SetU16(o, s + 0x14 + i * 2, map[i]);
        return o;
    }

    public static byte[] Build(ushort[] map, int width, int height)
    {
        var payload = new byte[map.Length * 2];
        for (int i = 0; i < map.Length; i++) Bin.SetU16(payload, i * 2, map[i]);
        var sec = Nitro.Section("NRCS", 0x0C, payload);
        Bin.SetU16(sec, 8, (ushort)width);
        Bin.SetU16(sec, 0x0A, (ushort)height);
        Bin.SetU32(sec, 0x0C, 0);
        Bin.SetU32(sec, 0x10, (uint)payload.Length);
        return Nitro.Wrap("RCSN", 0x0100, sec);
    }
}

public sealed record NOam(int X, int Y, int Width, int Height, int Tile, int Palette, bool HFlip, bool VFlip, bool Bpp8);

public sealed class NCell
{
    public List<NOam> Oams { get; } = new();
}

/// <summary>Sprite cells (NCER): each cell is one sprite frame built from several hardware sprites (OAMs).</summary>
public sealed class NCells
{
    static readonly int[,] SizeW = { { 8, 16, 32, 64 }, { 16, 32, 32, 64 }, { 8, 8, 16, 32 } };
    static readonly int[,] SizeH = { { 8, 16, 32, 64 }, { 8, 8, 16, 32 }, { 16, 32, 32, 64 } };

    public List<NCell> Cells { get; } = new();
    /// <summary>0..3 = 1D mapping with 32/64/128/256 KB boundary; 4 = 2D mapping.</summary>
    public int Mapping { get; init; }

    public static NCells Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "KBEC");
        int count = Bin.U16(d, s + 8);
        int attr = Bin.U16(d, s + 0x0A);
        long cellStart = s + 8 + Bin.U32(d, s + 0x0C);
        uint mapping = Bin.U32(d, s + 0x10);
        int entrySize = (attr & 1) != 0 ? 16 : 8;
        long oamBase = cellStart + (long)count * entrySize;
        var bank = new NCells { Mapping = (int)Math.Min(mapping, 4) };

        for (int c = 0; c < count && c < 4096; c++)
        {
            long e = cellStart + c * entrySize;
            if (e + 8 > d.Length) break;
            int n = Bin.U16(d, e);
            long oamAt = oamBase + Bin.U32(d, e + 4);
            var cell = new NCell();
            for (int i = 0; i < n && i < 128; i++)
            {
                long o = oamAt + i * 6;
                if (o + 6 > d.Length) break;
                ushort a0 = Bin.U16(d, o), a1 = Bin.U16(d, o + 2), a2 = Bin.U16(d, o + 4);
                int shape = (a0 >> 14) & 3, size = (a1 >> 14) & 3;
                if (shape == 3) shape = 0;
                int y = (sbyte)(a0 & 0xFF);
                int x = a1 & 0x1FF; if (x >= 256) x -= 512;
                bool affine = (a0 & 0x100) != 0;
                cell.Oams.Add(new NOam(x, y, SizeW[shape, size], SizeH[shape, size], a2 & 0x3FF, a2 >> 12,
                    !affine && (a1 & 0x1000) != 0, !affine && (a1 & 0x2000) != 0, (a0 & 0x2000) != 0));
            }
            bank.Cells.Add(cell);
        }
        return bank;
    }

    /// <summary>Builds an NCER (1D, 32 KB mapping) from cells.</summary>
    public static byte[] Build(IReadOnlyList<NCell> cells)
    {
        var cellBytes = new List<byte>();
        var oamBytes = new List<byte>();
        foreach (var cell in cells)
        {
            cellBytes.AddRange(BitConverter.GetBytes((ushort)cell.Oams.Count));
            cellBytes.AddRange(BitConverter.GetBytes((ushort)0));
            cellBytes.AddRange(BitConverter.GetBytes((uint)oamBytes.Count));
            foreach (var o in cell.Oams)
            {
                int shape = 0, size = 0;
                for (int sh = 0; sh < 3; sh++)
                    for (int sz = 0; sz < 4; sz++)
                        if (SizeW[sh, sz] == o.Width && SizeH[sh, sz] == o.Height) { shape = sh; size = sz; }
                ushort a0 = (ushort)((o.Y & 0xFF) | (o.Bpp8 ? 0x2000 : 0) | (shape << 14));
                ushort a1 = (ushort)((o.X & 0x1FF) | (o.HFlip ? 0x1000 : 0) | (o.VFlip ? 0x2000 : 0) | (size << 14));
                ushort a2 = (ushort)((o.Tile & 0x3FF) | (o.Palette << 12));
                oamBytes.AddRange(BitConverter.GetBytes(a0));
                oamBytes.AddRange(BitConverter.GetBytes(a1));
                oamBytes.AddRange(BitConverter.GetBytes(a2));
            }
        }
        var payload = cellBytes.Concat(oamBytes).ToArray();
        var sec = Nitro.Section("KBEC", 0x18, payload);
        Bin.SetU16(sec, 8, (ushort)cells.Count);
        Bin.SetU16(sec, 0x0A, 0);
        Bin.SetU32(sec, 0x0C, 0x18);
        Bin.SetU32(sec, 0x10, 0);
        return Nitro.Wrap("RECN", 0x0100, sec);
    }
}

/// <summary>An image as BGRA pixels.</summary>
public sealed record Img(int Width, int Height, uint[] Pixels);

/// <summary>Turns DS graphics into pixels.</summary>
public static class GfxRender
{
    public static Img Tiles(NTiles t, NPalette p, int palRow, int widthTiles, bool transparent0)
    {
        int count = Math.Max(1, t.TileCount);
        widthTiles = Math.Clamp(widthTiles, 1, count);
        int heightTiles = (count + widthTiles - 1) / widthTiles;
        int w = widthTiles * 8, h = heightTiles * 8;
        var px = new uint[w * h];
        for (int tile = 0; tile < t.TileCount; tile++)
        {
            int tx = tile % widthTiles, ty = tile / widthTiles;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    int idx = t.Pixel(tile, x, y, widthTiles);
                    if (idx < 0 || (idx == 0 && transparent0)) continue;
                    px[(ty * 8 + y) * w + tx * 8 + x] = p.Get(palRow, idx, t.Bpp8);
                }
        }
        return new Img(w, h, px);
    }

    public static Img Screen(NScreen s, NTiles t, NPalette p, bool transparent0)
    {
        int w = s.Width, h = s.Height, wt = w / 8;
        var px = new uint[w * h];
        int sheetW = Math.Max(1, t.DefaultWidthTiles);
        for (int i = 0; i < s.Map.Length; i++)
        {
            int tx = i % Math.Max(1, wt), ty = i / Math.Max(1, wt);
            if (ty * 8 >= h) break;
            ushort e = s.Map[i];
            int tile = e & 0x3FF, row = e >> 12;
            bool hf = (e & 0x400) != 0, vf = (e & 0x800) != 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    int idx = t.Pixel(tile, hf ? 7 - x : x, vf ? 7 - y : y, sheetW);
                    if (idx < 0 || (idx == 0 && transparent0)) continue;
                    px[(ty * 8 + y) * w + tx * 8 + x] = p.Get(row, idx, t.Bpp8);
                }
        }
        return new Img(w, h, px);
    }

    public static Img Cell(NCell cell, NCells bank, NTiles t, NPalette p)
    {
        if (cell.Oams.Count == 0) return new Img(8, 8, new uint[64]);
        int minX = cell.Oams.Min(o => o.X), minY = cell.Oams.Min(o => o.Y);
        int maxX = cell.Oams.Max(o => o.X + o.Width), maxY = cell.Oams.Max(o => o.Y + o.Height);
        int w = Math.Clamp(maxX - minX, 1, 1024), h = Math.Clamp(maxY - minY, 1, 1024);
        var px = new uint[w * h];
        bool twoD = bank.Mapping >= 4;
        int shift = twoD ? 0 : bank.Mapping;

        // Earlier OAMs are drawn on top, so draw from last to first.
        for (int k = cell.Oams.Count - 1; k >= 0; k--)
        {
            var o = cell.Oams[k];
            bool bpp8 = t.Bpp8;
            int baseUnits = o.Tile << shift;          // 32-byte units
            int baseTile = bpp8 ? baseUnits / 2 : baseUnits;
            int tilesWide = o.Width / 8;
            int rowStride = twoD ? (bpp8 ? 16 : 32) : tilesWide;
            for (int y = 0; y < o.Height; y++)
                for (int x = 0; x < o.Width; x++)
                {
                    int sx = o.HFlip ? o.Width - 1 - x : x, sy = o.VFlip ? o.Height - 1 - y : y;
                    int tile = baseTile + (sy / 8) * rowStride + sx / 8;
                    int idx = t.Pixel(tile, sx % 8, sy % 8, Math.Max(1, t.DefaultWidthTiles));
                    if (idx <= 0) continue;
                    int dx = o.X - minX + x, dy = o.Y - minY + y;
                    if (dx < 0 || dy < 0 || dx >= w || dy >= h) continue;
                    px[dy * w + dx] = p.Get(o.Palette, idx, bpp8);
                }
        }
        return new Img(w, h, px);
    }

    public static Img Swatches(NPalette p)
    {
        const int Cell = 12;
        int n = Math.Max(1, p.Colors.Length);
        int cols = 16, rows = (n + 15) / 16;
        var px = new uint[cols * Cell * rows * Cell];
        for (int i = 0; i < p.Colors.Length; i++)
        {
            int cx = i % cols, cy = i / cols;
            for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                    px[(cy * Cell + y) * cols * Cell + cx * Cell + x] = (x == 0 || y == 0) ? 0xFF303030u : p.Colors[i];
        }
        return new Img(cols * Cell, rows * Cell, px);
    }

    /// <summary>Nearest-neighbor shrink so the longest side is at most <paramref name="max"/>.</summary>
    public static Img Shrink(Img img, int max)
    {
        int longest = Math.Max(img.Width, img.Height);
        if (longest <= max) return img;
        double f = (double)max / longest;
        int w = Math.Max(1, (int)(img.Width * f)), h = Math.Max(1, (int)(img.Height * f));
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = img.Pixels[(int)(y / f) * img.Width + (int)(x / f)];
        return new Img(w, h, px);
    }
}
