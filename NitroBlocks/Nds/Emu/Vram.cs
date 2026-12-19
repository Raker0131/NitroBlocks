namespace NitroBlocks.Nds.Emu;

/// <summary>
/// The DS's 9 VRAM banks (A–I, 656 KB) and where each one is mapped: 2D backgrounds and sprites for both
/// engines, the plain "LCDC" view, ARM7 memory, 3D textures, and extended palettes.
/// </summary>
public sealed class Vram
{
    public static readonly int[] Sizes = { 128, 128, 128, 128, 64, 16, 16, 32, 16 };
    static readonly int[] LcdcAt = { 0x00000, 0x20000, 0x40000, 0x60000, 0x80000, 0x90000, 0x94000, 0x98000, 0xA0000 };

    public readonly byte[][] Banks = Sizes.Select(k => new byte[k * 1024]).ToArray();
    public readonly byte[] Cnt = new byte[9];

    // Regions, in 16 KB pages.
    public readonly List<(byte[], int)>[] BgA = New(32), ObjA = New(16), BgB = New(8), ObjB = New(8), Lcdc = New(41), Arm7 = New(16);
    public readonly List<(byte[], int)>[] Texture = New(32), TexPal = New(6);
    // Extended palettes: BG slots 0-3 (8 KB each), OBJ (8 KB).
    public readonly List<(byte[], int)>[] BgExtA = New(4), ObjExtA = New(1), BgExtB = New(4), ObjExtB = New(1);

    static List<(byte[], int)>[] New(int n) => Enumerable.Range(0, n).Select(_ => new List<(byte[], int)>()).ToArray();

    public void SetCnt(int bank, byte v)
    {
        if (Cnt[bank] == v) return;
        Cnt[bank] = v;
        Remap();
    }

    public byte Arm7Stat => (byte)(((Cnt[2] & 0x87) == 0x82 ? 1 : 0) | ((Cnt[3] & 0x87) == 0x82 ? 2 : 0));

    /// <summary>Goes up whenever textures may have changed.</summary>
    public int Version { get; private set; }

    void Remap()
    {
        Version++;
        foreach (var r in new[] { BgA, ObjA, BgB, ObjB, Lcdc, Arm7, Texture, TexPal, BgExtA, ObjExtA, BgExtB, ObjExtB })
            foreach (var p in r) p.Clear();

        for (int b = 0; b < 9; b++)
        {
            byte c = Cnt[b];
            if ((c & 0x80) == 0) continue;
            int mst = c & 7, ofs = (c >> 3) & 3;
            var bank = Banks[b];
            int pages = bank.Length / 0x4000;
            void Map(List<(byte[], int)>[] region, int firstPage)
            {
                for (int i = 0; i < pages; i++)
                {
                    int p = firstPage + i;
                    if (p >= 0 && p < region.Length) region[p].Add((bank, i * 0x4000));
                }
            }
            void MapPart(List<(byte[], int)>[] region, int page, int bankOffset) { if (page < region.Length) region[page].Add((bank, bankOffset)); }

            switch (b)
            {
                case 0: case 1: // A, B
                    mst &= 3;
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) Map(BgA, ofs * 8);
                    else if (mst == 2) Map(ObjA, (ofs & 1) * 8);
                    else Map(Texture, ofs * 8);
                    break;
                case 2: case 3: // C, D
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) Map(BgA, ofs * 8);
                    else if (mst == 2) Map(Arm7, (ofs & 1) * 8);
                    else if (mst == 3) Map(Texture, ofs * 8);
                    else if (mst == 4) Map(b == 2 ? BgB : ObjB, 0);
                    break;
                case 4: // E
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) Map(BgA, 0);
                    else if (mst == 2) Map(ObjA, 0);
                    else if (mst == 3) for (int i = 0; i < 4; i++) MapPart(TexPal, i, i * 0x4000);
                    else if (mst == 4) for (int i = 0; i < 4; i++) BgExtA[i].Add((bank, i * 0x2000));
                    break;
                case 5: case 6: // F, G
                {
                    int page = (ofs & 1) + (ofs >> 1) * 4;
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) MapPart(BgA, page, 0);
                    else if (mst == 2) MapPart(ObjA, page, 0);
                    else if (mst == 3) MapPart(TexPal, (ofs & 1) + (ofs >> 1) * 4, 0);
                    else if (mst == 4) { int s = (ofs & 1) * 2; BgExtA[s].Add((bank, 0)); BgExtA[s + 1].Add((bank, 0x2000)); }
                    else if (mst == 5) ObjExtA[0].Add((bank, 0));
                    break;
                }
                case 7: // H
                    mst &= 3;
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) Map(BgB, 0);
                    else if (mst == 2) for (int i = 0; i < 4; i++) BgExtB[i].Add((bank, i * 0x2000));
                    break;
                default: // I
                    mst &= 3;
                    if (mst == 0) Map(Lcdc, LcdcAt[b] / 0x4000);
                    else if (mst == 1) MapPart(BgB, 2, 0);
                    else if (mst == 2) Map(ObjB, 0);
                    else if (mst == 3) ObjExtB[0].Add((bank, 0));
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ access

    static byte Read8(List<(byte[], int)>[] r, uint off)
    {
        var p = r[(off >> 14) % (uint)r.Length];
        if (p.Count == 0) return 0;
        int o = (int)(off & 0x3FFF);
        if (p.Count == 1) return p[0].Item1[p[0].Item2 + o];
        byte v = 0;
        foreach (var (b, at) in p) v |= b[at + o];
        return v;
    }

    static ushort Read16(List<(byte[], int)>[] r, uint off)
    {
        var p = r[(off >> 14) % (uint)r.Length];
        if (p.Count == 0) return 0;
        int o = (int)(off & 0x3FFE);
        if (p.Count == 1) { var (b, at) = p[0]; return (ushort)(b[at + o] | (b[at + o + 1] << 8)); }
        int v = 0;
        foreach (var (b, at) in p) v |= b[at + o] | (b[at + o + 1] << 8);
        return (ushort)v;
    }

    static void Write16(List<(byte[], int)>[] r, uint off, ushort v)
    {
        var p = r[(off >> 14) % (uint)r.Length];
        int o = (int)(off & 0x3FFE);
        foreach (var (b, at) in p) { b[at + o] = (byte)v; b[at + o + 1] = (byte)(v >> 8); }
    }

    static void Write8(List<(byte[], int)>[] r, uint off, byte v)
    {
        var p = r[(off >> 14) % (uint)r.Length];
        int o = (int)(off & 0x3FFF);
        foreach (var (b, at) in p) b[at + o] = v;
    }

    List<(byte[], int)>[]? Region(uint a, out uint off)
    {
        off = a & 0x1FFFFF;
        switch ((a >> 21) & 7)
        {
            case 0: off &= 0x7FFFF; return BgA;
            case 1: off &= 0x1FFFF; return BgB;
            case 2: off &= 0x3FFFF; return ObjA;
            case 3: off &= 0x1FFFF; return ObjB;
            default:
                off = a & 0xFFFFF;
                return off < 0xA4000 ? Lcdc : null;
        }
    }

    /// <summary>ARM9 view of 0x06000000–0x06FFFFFF.</summary>
    public ushort Read16Arm9(uint a) { var r = Region(a, out var o); return r == null ? (ushort)0 : Read16(r, o); }
    public byte Read8Arm9(uint a) { var r = Region(a, out var o); return r == null ? (byte)0 : Read8(r, o); }
    public void Write16Arm9(uint a, ushort v)
    {
        var r = Region(a, out var o);
        if (r == null) return;
        Write16(r, o, v);
        if (r == Lcdc) Version++;
    }

    /// <summary>ARM7 view of 0x06000000 (banks C/D given to the ARM7).</summary>
    public ushort Read16Arm7(uint a) => Read16(Arm7, a & 0x3FFFF);
    public byte Read8Arm7(uint a) => Read8(Arm7, a & 0x3FFFF);
    public void Write16Arm7(uint a, ushort v) => Write16(Arm7, a & 0x3FFFF, v);
    public void Write8Arm7(uint a, byte v) => Write8(Arm7, a & 0x3FFFF, v);

    // Fast reads used by the 2D renderer (offsets inside the engine's region).
    public byte BgA8(uint off) => Read8(BgA, off & 0x7FFFF);
    public ushort BgA16(uint off) => Read16(BgA, off & 0x7FFFF);
    public byte BgB8(uint off) => Read8(BgB, off & 0x1FFFF);
    public ushort BgB16(uint off) => Read16(BgB, off & 0x1FFFF);
    public byte ObjA8(uint off) => Read8(ObjA, off & 0x3FFFF);
    public ushort ObjA16(uint off) => Read16(ObjA, off & 0x3FFFF);
    public byte ObjB8(uint off) => Read8(ObjB, off & 0x1FFFF);
    public ushort ObjB16(uint off) => Read16(ObjB, off & 0x1FFFF);
    public byte Tex8(uint off) => Read8(Texture, off & 0x7FFFF);
    public ushort Tex16(uint off) => Read16(Texture, off & 0x7FFFF);
    public ushort TexPal16(uint off) => off < 0x18000 ? Read16(TexPal, off) : (ushort)0;
    public void LcdcWrite16(uint off, ushort v) { Write16(Lcdc, off % 0xA4000, v); Version++; }
    public ushort Lcdc16(uint off) => Read16(Lcdc, off % 0xA4000);
    public ushort ExtPal(List<(byte[], int)>[] slots, int slot, int index)
    {
        var p = slots[slot];
        if (p.Count == 0) return 0;
        var (b, at) = p[0];
        int o = at + index * 2;
        return (ushort)(b[o] | (b[o + 1] << 8));
    }
}
