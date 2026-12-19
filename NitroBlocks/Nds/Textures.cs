using System.IO;
using System.Text;

namespace NitroBlocks.Nds;

public sealed record TexInfo(string Name, int Format, int Width, int Height, int Offset, bool Color0Transparent);
public sealed record PalInfo(string Name, int Offset);

/// <summary>3D textures (the TEX0 block inside .nsbtx / .nsbmd files).</summary>
public sealed class Tex0
{
    public static readonly string[] FormatNames =
        { "none", "translucent A3I5", "4-color", "16-color", "256-color", "4×4 compressed", "translucent A5I3", "direct color" };

    readonly byte[] _d;
    readonly int _texData, _compData, _compInfo, _palData, _palSize;

    public List<TexInfo> Textures { get; } = new();
    public List<PalInfo> Palettes { get; } = new();

    Tex0(byte[] d, int t)
    {
        _d = d;
        int texInfo = t + Bin.U16(d, t + 0x0E);
        _texData = t + (int)Bin.U32(d, t + 0x14);
        _compData = t + (int)Bin.U32(d, t + 0x24);
        _compInfo = t + (int)Bin.U32(d, t + 0x28);
        _palSize = (int)Bin.U32(d, t + 0x30) << 3;
        int palInfo = t + (int)Bin.U32(d, t + 0x34);
        _palData = t + (int)Bin.U32(d, t + 0x38);

        foreach (var (name, e) in ReadDictionary(d, texInfo))
        {
            uint p = Bin.U32(d, e);
            Textures.Add(new TexInfo(name, (int)((p >> 26) & 7), 8 << (int)((p >> 20) & 7), 8 << (int)((p >> 23) & 7),
                (int)(p & 0xFFFF) << 3, ((p >> 29) & 1) != 0));
        }
        foreach (var (name, e) in ReadDictionary(d, palInfo))
            Palettes.Add(new PalInfo(name, (Bin.U16(d, e) & 0x1FFF) << 3));
    }

    /// <summary>Finds the TEX0 block in a BTX0 (.nsbtx) or BMD0 (.nsbmd) file. Null if it has no textures.</summary>
    public static Tex0? Find(byte[] d)
    {
        if (d.Length < 0x14 || !(Bin.Magic(d, "BTX0") || Bin.Magic(d, "BMD0"))) return null;
        int n = Bin.U16(d, 14);
        for (int i = 0; i < n && 0x10 + i * 4 + 4 <= d.Length; i++)
        {
            int off = (int)Bin.U32(d, 0x10 + i * 4);
            if (off + 0x3C <= d.Length && Bin.Magic(d.AsSpan(off), "TEX0")) return new Tex0(d, off);
        }
        return null;
    }

    /// <summary>Reads a Nitro 3D "dictionary": a list of (name, address of its data entry).</summary>
    static List<(string Name, int Entry)> ReadDictionary(byte[] d, int off)
    {
        var list = new List<(string, int)>();
        if (off + 8 > d.Length) return list;
        int count = d[off + 1];
        int dataBlock = off + 4 + Bin.U16(d, off + 6);
        if (dataBlock + 4 > d.Length) return list;
        int entrySize = Bin.U16(d, dataBlock);
        int entries = dataBlock + 4;
        int names = entries + count * entrySize;
        for (int i = 0; i < count && names + i * 16 + 16 <= d.Length; i++)
        {
            string name = Encoding.ASCII.GetString(d, names + i * 16, 16).Split('\0')[0];
            list.Add((name, entries + i * entrySize));
        }
        return list;
    }

    /// <summary>Where a texture's pixels (and, for 4×4 textures, its block info) live in the file.</summary>
    public (int Start, int Length, int InfoStart, int InfoLength) TexelSpan(int texIndex)
    {
        var t = Textures[texIndex];
        int n = t.Width * t.Height;
        return t.Format switch
        {
            5 => (_compData + t.Offset, n / 4, _compInfo + t.Offset / 2, n / 8),
            7 => (_texData + t.Offset, n * 2, 0, 0),
            2 => (_texData + t.Offset, n / 4, 0, 0),
            3 => (_texData + t.Offset, n / 2, 0, 0),
            _ => (_texData + t.Offset, n, 0, 0),
        };
    }

    public int PaletteStart(int palIndex) => _palData + Palettes[palIndex].Offset;

    /// <summary>How many colors fit in a palette's space (up to the next palette or the end of palette data).</summary>
    public int PaletteCapacity(int palIndex)
    {
        int start = Palettes[palIndex].Offset;
        int end = Palettes.Select(p => p.Offset).Where(o => o > start).DefaultIfEmpty(_palSize > 0 ? _palSize : _d.Length - _palData).Min();
        return Math.Max(0, Math.Min(end, _d.Length - _palData) - start) / 2;
    }

    public ushort[] PaletteColors(int palIndex, int count)
    {
        int at = PaletteStart(palIndex);
        var c = new ushort[Math.Min(count, PaletteCapacity(palIndex))];
        for (int i = 0; i < c.Length; i++) c[i] = Bin.U16(_d, at + i * 2);
        return c;
    }

    /// <summary>Picks the palette that most likely belongs to a texture.</summary>
    public int DefaultPalette(int texIndex)
    {
        if (Palettes.Count == 0) return -1;
        string n = Textures[texIndex].Name;
        int byName = Palettes.FindIndex(p => p.Name == n + "_pl" || p.Name == n || p.Name == n + "_pal");
        if (byName >= 0) return byName;
        return Textures.Count == Palettes.Count ? texIndex : 0;
    }

    uint PalColor(int palBase, int i, bool transparent)
    {
        int at = palBase + i * 2;
        if (at + 2 > _d.Length || (_palSize > 0 && at + 2 > _palData + _palSize)) return 0xFFFF00FFu;
        return transparent ? 0u : NPalette.FromBgr555(Bin.U16(_d, at));
    }

    static uint WithAlpha(uint c, int alpha255) => (c & 0x00FFFFFFu) | ((uint)alpha255 << 24);

    public Img Decode(int texIndex, int palIndex)
    {
        var t = Textures[texIndex];
        int w = t.Width, h = t.Height;
        var px = new uint[w * h];
        int palBase = _palData + (palIndex >= 0 && palIndex < Palettes.Count ? Palettes[palIndex].Offset : 0);
        int src = _texData + t.Offset;
        byte B(int i) => src + i < _d.Length ? _d[src + i] : (byte)0;

        switch (t.Format)
        {
            case 1: // A3I5
                for (int i = 0; i < w * h; i++)
                {
                    byte b = B(i);
                    px[i] = WithAlpha(PalColor(palBase, b & 0x1F, false), (b >> 5) * 255 / 7);
                }
                break;
            case 6: // A5I3
                for (int i = 0; i < w * h; i++)
                {
                    byte b = B(i);
                    px[i] = WithAlpha(PalColor(palBase, b & 7, false), (b >> 3) * 255 / 31);
                }
                break;
            case 2: // 4 colors, 2 bits per pixel
                for (int i = 0; i < w * h; i++)
                {
                    int idx = (B(i / 4) >> ((i % 4) * 2)) & 3;
                    px[i] = PalColor(palBase, idx, idx == 0 && t.Color0Transparent);
                }
                break;
            case 3: // 16 colors, 4 bits per pixel
                for (int i = 0; i < w * h; i++)
                {
                    int idx = (B(i / 2) >> ((i % 2) * 4)) & 0xF;
                    px[i] = PalColor(palBase, idx, idx == 0 && t.Color0Transparent);
                }
                break;
            case 4: // 256 colors
                for (int i = 0; i < w * h; i++)
                {
                    int idx = B(i);
                    px[i] = PalColor(palBase, idx, idx == 0 && t.Color0Transparent);
                }
                break;
            case 7: // direct color
                for (int i = 0; i < w * h; i++)
                {
                    int at = src + i * 2;
                    ushort c = at + 2 <= _d.Length ? Bin.U16(_d, at) : (ushort)0;
                    px[i] = (c & 0x8000) != 0 ? NPalette.FromBgr555(c) : 0u;
                }
                break;
            case 5: // 4×4 compressed blocks
                DecodeCompressed(t, palBase, px);
                break;
        }
        return new Img(w, h, px);
    }

    void DecodeCompressed(TexInfo t, int palBase, uint[] px)
    {
        int w = t.Width, h = t.Height, bw = w / 4;
        int texels = _compData + t.Offset;
        int info = _compInfo + t.Offset / 2;
        var c = new uint[4];
        for (int b = 0; b < bw * (h / 4); b++)
        {
            int ta = texels + b * 4, ia = info + b * 2;
            if (ta + 4 > _d.Length || ia + 2 > _d.Length) break;
            ushort bi = Bin.U16(_d, ia);
            int pb = palBase + (bi & 0x3FFF) * 4;
            int mode = bi >> 14;
            uint Col(int i) => PalColor(pb, i, false);
            uint Mix(uint a, uint b2, int wa, int wb)
            {
                uint Ch(int sh) => (uint)((((a >> sh) & 0xFF) * wa + ((b2 >> sh) & 0xFF) * wb) / (wa + wb)) << sh;
                return 0xFF000000u | Ch(16) | Ch(8) | Ch(0);
            }
            c[0] = Col(0); c[1] = Col(1);
            switch (mode)
            {
                case 0: c[2] = Col(2); c[3] = 0; break;
                case 1: c[2] = Mix(c[0], c[1], 1, 1); c[3] = 0; break;
                case 2: c[2] = Col(2); c[3] = Col(3); break;
                default: c[2] = Mix(c[0], c[1], 5, 3); c[3] = Mix(c[0], c[1], 3, 5); break;
            }
            int bx = (b % bw) * 4, by = (b / bw) * 4;
            for (int y = 0; y < 4; y++)
            {
                byte row = _d[ta + y];
                for (int x = 0; x < 4; x++) px[(by + y) * w + bx + x] = c[(row >> (x * 2)) & 3];
            }
        }
    }

    // ------------------------------------------------------------ building (tests and the converter)

    /// <summary>A texture to build. For 4×4 compressed textures, <paramref name="Info"/> holds the per-block palette/mode words.</summary>
    public sealed record TexInput(string Name, int Format, int Width, int Height, byte[] Texels, bool Color0Transparent, byte[]? Info = null);
    public sealed record PalInput(string Name, ushort[] Colors);

    /// <summary>Builds a .nsbtx file with any of the 7 DS texture formats.</summary>
    public static byte[] BuildBtx0(IReadOnlyList<TexInput> textures, IReadOnlyList<PalInput> palettes)
    {
        var texData = new List<byte>();
        var compData = new List<byte>();
        var compInfo = new List<byte>();
        var texEntries = new List<byte[]>();
        foreach (var t in textures)
        {
            int offset;
            if (t.Format == 5)
            {
                if (t.Info == null || t.Info.Length * 2 != t.Texels.Length) throw new ArgumentException("4×4 textures need one info word per block.");
                while (compData.Count % 8 != 0) compData.Add(0);
                offset = compData.Count;
                compData.AddRange(t.Texels);
                compInfo.AddRange(t.Info);
            }
            else
            {
                while (texData.Count % 8 != 0) texData.Add(0);
                offset = texData.Count;
                texData.AddRange(t.Texels);
            }
            int lw = Log2(t.Width / 8), lh = Log2(t.Height / 8);
            uint p = (uint)(offset >> 3) | ((uint)lw << 20) | ((uint)lh << 23) | ((uint)t.Format << 26) | (t.Color0Transparent ? 1u << 29 : 0);
            var e = new byte[8];
            Bin.SetU32(e, 0, p);
            Bin.SetU16(e, 4, (ushort)t.Width); Bin.SetU16(e, 6, (ushort)t.Height);
            texEntries.Add(e);
        }
        while (texData.Count % 8 != 0) texData.Add(0);
        while (compData.Count % 8 != 0) compData.Add(0);
        while (compInfo.Count % 8 != 0) compInfo.Add(0);

        var palData = new List<byte>();
        var palEntries = new List<byte[]>();
        foreach (var p in palettes)
        {
            while (palData.Count % 8 != 0) palData.Add(0);
            var e = new byte[4];
            Bin.SetU16(e, 0, (ushort)(palData.Count >> 3));
            palEntries.Add(e);
            foreach (var c in p.Colors) palData.AddRange(BitConverter.GetBytes(c));
        }
        while (palData.Count % 8 != 0) palData.Add(0);

        var texDict = Dictionary(textures.Select(t => t.Name).ToList(), texEntries);
        var palDict = Dictionary(palettes.Select(p => p.Name).ToList(), palEntries);

        int texInfoOff = 0x3C;
        int palInfoOff = texInfoOff + texDict.Length;
        int texDataOff = (int)Bin.Align((uint)(palInfoOff + palDict.Length), 8);
        int compDataOff = texDataOff + texData.Count;
        int compInfoOff = compDataOff + compData.Count;
        int palDataOff = compInfoOff + compInfo.Count;
        int tex0Size = palDataOff + palData.Count;

        var tex0 = new byte[tex0Size];
        Encoding.ASCII.GetBytes("TEX0").CopyTo(tex0, 0);
        Bin.SetU32(tex0, 4, (uint)tex0Size);
        Bin.SetU16(tex0, 0x0C, (ushort)(texData.Count >> 3));
        Bin.SetU16(tex0, 0x0E, (ushort)texInfoOff);
        Bin.SetU32(tex0, 0x14, (uint)texDataOff);
        Bin.SetU16(tex0, 0x1C, (ushort)(compData.Count >> 3));
        Bin.SetU16(tex0, 0x1E, (ushort)texInfoOff);
        Bin.SetU32(tex0, 0x24, (uint)compDataOff);
        Bin.SetU32(tex0, 0x28, (uint)compInfoOff);
        Bin.SetU32(tex0, 0x30, (uint)(palData.Count >> 3));
        Bin.SetU32(tex0, 0x34, (uint)palInfoOff);
        Bin.SetU32(tex0, 0x38, (uint)palDataOff);
        texDict.CopyTo(tex0, texInfoOff);
        palDict.CopyTo(tex0, palInfoOff);
        texData.ToArray().CopyTo(tex0, texDataOff);
        compData.ToArray().CopyTo(tex0, compDataOff);
        compInfo.ToArray().CopyTo(tex0, compInfoOff);
        palData.ToArray().CopyTo(tex0, palDataOff);

        var file = new byte[0x14 + tex0Size];
        Encoding.ASCII.GetBytes("BTX0").CopyTo(file, 0);
        file[4] = 0xFF; file[5] = 0xFE; file[6] = 0x01; file[7] = 0x00;
        Bin.SetU32(file, 8, (uint)file.Length);
        Bin.SetU16(file, 12, 0x10);
        Bin.SetU16(file, 14, 1);
        Bin.SetU32(file, 0x10, 0x14);
        tex0.CopyTo(file, 0x14);
        return file;
    }

    static int Log2(int v) { int l = 0; while ((1 << l) < v) l++; return l; }

    static byte[] Dictionary(List<string> names, List<byte[]> entries)
    {
        int n = names.Count;
        int entrySize = entries.Count > 0 ? entries[0].Length : 4;
        int treeSize = 0x0C + 4 * n;
        int dataSize = 4 + entrySize * n;
        int total = 4 + treeSize + dataSize + 16 * n;
        var o = new byte[total];
        o[1] = (byte)n;
        Bin.SetU16(o, 2, (ushort)total);
        Bin.SetU16(o, 4, 8);
        Bin.SetU16(o, 6, (ushort)treeSize);
        Bin.SetU32(o, 8, 0x17F);
        int data = 4 + treeSize;
        Bin.SetU16(o, data, (ushort)entrySize);
        Bin.SetU16(o, data + 2, (ushort)dataSize);
        for (int i = 0; i < n; i++) entries[i].CopyTo(o, data + 4 + i * entrySize);
        int nameAt = data + dataSize;
        for (int i = 0; i < n; i++)
        {
            var nb = Encoding.ASCII.GetBytes(names[i]);
            Array.Copy(nb, 0, o, nameAt + i * 16, Math.Min(16, nb.Length));
        }
        return o;
    }
}
