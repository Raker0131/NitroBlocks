namespace NitroBlocks.Nds.Emu;

/// <summary>
/// One of the DS's two 2D graphics engines (A = main, B = sub). Draws one scanline at a time:
/// 4 backgrounds (text, affine, extended, bitmaps), 128 sprites, windows, blending and master brightness.
/// </summary>
public sealed class Gpu2D
{
    public readonly bool IsA;
    readonly Vram _vram;
    readonly byte[] _pal, _oam;
    readonly int _palBase, _oamBase;
    public readonly ushort[] Reg = new ushort[0x38];
    // Affine reference points as they move down the screen.
    readonly int[] _refX = new int[2], _refY = new int[2];
    readonly int[] _latchX = new int[2], _latchY = new int[2];

    // Per-line work buffers.
    readonly int[][] _bg = { new int[256], new int[256], new int[256], new int[256] };
    readonly int[] _obj = new int[256];
    readonly byte[] _objPrio = new byte[256];
    readonly byte[] _objFlags = new byte[256]; // 1 semi-transparent, 2 bitmap alpha (alpha in high bits), 4 window
    readonly byte[] _objAlpha = new byte[256];
    /// <summary>The 3D chip, whose picture can take the place of BG0 (engine A only).</summary>
    public Gpu3D? Chip3D;

    public Gpu2D(bool isA, Vram vram, byte[] palette, byte[] oam)
    {
        IsA = isA;
        _vram = vram;
        _pal = palette;
        _oam = oam;
        _palBase = isA ? 0 : 0x400;
        _oamBase = isA ? 0 : 0x400;
    }

    public uint DispCnt => (uint)(Reg[0] | (Reg[1] << 16));

    public void Write16(int off, ushort v)
    {
        if (off >= 0x70) return;
        if (off == 0x6C) { Reg[0x36] = v; return; }
        if (off >= 0x58 && off < 0x6C) return;
        Reg[off >> 1] = v;
        if (off >= 0x28 && off < 0x30) LatchRef(0, off);
        if (off >= 0x38 && off < 0x40) LatchRef(1, off);
    }

    public ushort Read16(int off)
    {
        if (off == 0x6C) return Reg[0x36];
        // Scroll, affine and window position registers can't be read back.
        if (off >= 0x10 && off < 0x48) return 0;
        if (off == 0x4C || off == 0x54) return 0;
        return off < 0x70 ? Reg[off >> 1] : (ushort)0;
    }

    void LatchRef(int i, int off)
    {
        int bgOff = i == 0 ? 0x28 : 0x38;
        int x = (int)((uint)(Reg[bgOff >> 1] | (Reg[(bgOff >> 1) + 1] << 16)) << 4) >> 4;
        int y = (int)((uint)(Reg[(bgOff >> 1) + 2] | (Reg[(bgOff >> 1) + 3] << 16)) << 4) >> 4;
        _latchX[i] = x; _latchY[i] = y;
        if (off - bgOff < 4) _refX[i] = x; else _refY[i] = y;
    }

    /// <summary>Called at the start of each frame (end of VBlank).</summary>
    public void StartFrame()
    {
        for (int i = 0; i < 2; i++) { _refX[i] = _latchX[i]; _refY[i] = _latchY[i]; }
    }

    ushort Pal(int i) => (ushort)(_pal[_palBase + i * 2] | (_pal[_palBase + i * 2 + 1] << 8));

    byte Bg8(uint off) => IsA ? _vram.BgA8(off) : _vram.BgB8(off);
    ushort Bg16(uint off) => IsA ? _vram.BgA16(off) : _vram.BgB16(off);
    byte Obj8(uint off) => IsA ? _vram.ObjA8(off) : _vram.ObjB8(off);
    ushort Obj16(uint off) => IsA ? _vram.ObjA16(off) : _vram.ObjB16(off);

    static readonly uint[] ArgbTable = MakeArgbTable();

    static uint[] MakeArgbTable()
    {
        var t = new uint[32768];
        for (int c = 0; c < t.Length; c++)
        {
            uint r = (uint)(c & 31), g = (uint)((c >> 5) & 31), b = (uint)((c >> 10) & 31);
            r = (r << 3) | (r >> 2); g = (g << 3) | (g >> 2); b = (b << 3) | (b >> 2);
            t[c] = 0xFF000000 | (r << 16) | (g << 8) | b;
        }
        return t;
    }

    static uint ToArgb(int c) => ArgbTable[c & 0x7FFF];

    // ------------------------------------------------------------------ one line

    /// <summary>Draws one line into <paramref name="dst"/> (ARGB). <paramref name="lcdc"/> reads the plain VRAM view (display mode 2).</summary>
    public void RenderLine(int line, uint[] dst, int dstOffset, bool powered)
    {
        uint disp = DispCnt;
        int displayMode = (int)((disp >> 16) & 3);
        if (!IsA) displayMode &= 1;
        if (!powered) { for (int x = 0; x < 256; x++) dst[dstOffset + x] = 0xFF000000; return; }

        if (displayMode == 0) { for (int x = 0; x < 256; x++) dst[dstOffset + x] = 0xFFFFFFFF; AdvanceAffine(); return; }
        if (displayMode == 2)
        {
            uint bankBase = ((disp >> 18) & 3) * 0x20000u;
            for (int x = 0; x < 256; x++) dst[dstOffset + x] = ToArgb(Bright(_vram.Lcdc16(bankBase + (uint)(line * 256 + x) * 2) & 0x7FFF));
            AdvanceAffine();
            return;
        }
        if ((disp & 0x80) != 0) { for (int x = 0; x < 256; x++) dst[dstOffset + x] = 0xFFFFFFFF; AdvanceAffine(); return; }

        int mode = (int)(disp & 7);
        for (int i = 0; i < 4; i++)
        {
            Array.Fill(_bg[i], -1);
            if ((disp & (0x100u << i)) == 0) continue;
            if (i == 0 && IsA && (disp & 8) != 0) { Chip3D?.CopyLine(line, Reg[8] & 511, _bg[0]); continue; }
            int kind = BgKind(mode, i);
            switch (kind)
            {
                case 0: TextBg(i, line); break;
                case 1: AffineBg(i, line); break;
                case 2: ExtendedBg(i, line); break;
                case 3: LargeBitmap(i); break;
            }
        }
        Mosaic(line, disp);
        Array.Fill(_obj, -1);
        Array.Clear(_objFlags);
        if ((disp & 0x1000) != 0 || (disp & 0x8000) != 0) Sprites(line, disp);
        Compose(line, disp, dst, dstOffset);
        AdvanceAffine();
    }

    // Mosaic: backgrounds that ask for it are made of big squares. Each one takes the pixel in its top left corner.
    readonly int[][] _held = Enumerable.Range(0, 4).Select(_ => new int[256]).ToArray();

    void Mosaic(int line, uint disp)
    {
        int m = Reg[0x4C >> 1], w = (m & 15) + 1, h = ((m >> 4) & 15) + 1;
        if (w == 1 && h == 1) return;
        for (int i = 0; i < 4; i++)
        {
            if ((disp & (0x100u << i)) == 0 || (Reg[4 + i] & 0x40) == 0 || (i == 0 && IsA && (disp & 8) != 0)) continue;
            if (line % h == 0) _bg[i].CopyTo(_held[i], 0); else _held[i].CopyTo(_bg[i], 0);
            if (w > 1) for (int x = 0; x < 256; x++) _bg[i][x] = _bg[i][x - x % w];
        }
    }

    void AdvanceAffine()
    {
        for (int i = 0; i < 2; i++)
        {
            int b = i == 0 ? 0x20 : 0x30;
            _refX[i] += (short)Reg[(b + 2) >> 1]; // PB
            _refY[i] += (short)Reg[(b + 6) >> 1]; // PD
        }
    }

    /// <summary>0 text, 1 affine, 2 extended, 3 large bitmap, -1 off.</summary>
    static int BgKind(int mode, int bg) => (mode, bg) switch
    {
        (_, 0) => 0,
        (_, 1) => 0,
        (0, _) => 0,
        (1, 2) => 0,
        (1, 3) => 1,
        (2, _) => 1,
        (3, 2) => 0,
        (3, 3) => 2,
        (4, 2) => 1,
        (4, 3) => 2,
        (5, _) => 2,
        (6, 2) => 3,
        _ => -1,
    };

    int CharBase(int cnt) => ((cnt >> 2) & 15) * 0x4000 + (IsA ? (int)((DispCnt >> 24) & 7) * 0x10000 : 0);
    int ScreenBase(int cnt) => ((cnt >> 8) & 31) * 0x800 + (IsA ? (int)((DispCnt >> 27) & 7) * 0x10000 : 0);

    ushort ExtPalBg(int slot, int index)
    {
        var slots = IsA ? _vram.BgExtA : _vram.BgExtB;
        return _vram.ExtPal(slots, slot, index);
    }

    void TextBg(int i, int line)
    {
        int cnt = Reg[4 + i];
        int hofs = Reg[8 + i * 2] & 0x1FF, vofs = Reg[9 + i * 2] & 0x1FF;
        int size = cnt >> 14;
        int w = (size & 1) != 0 ? 512 : 256, h = (size & 2) != 0 ? 512 : 256;
        uint charBase = (uint)CharBase(cnt), screenBase = (uint)ScreenBase(cnt);
        bool c256 = (cnt & 0x80) != 0;
        bool ext = c256 && (DispCnt & (1u << 30)) != 0;
        int slot = i < 2 && (cnt & 0x2000) != 0 ? i + 2 : i;
        int y = (line + vofs) & (h - 1);
        var outLine = _bg[i];
        Span<byte> row = stackalloc byte[8];
        int x = 0;
        while (x < 256)
        {
            int sx = (x + hofs) & (w - 1);
            int block = (sx >> 8) + ((y >> 8) * (w >> 8));
            int ea = (int)screenBase + block * 0x800 + ((y & 255) >> 3) * 64 + ((sx & 255) >> 3) * 2;
            ushort entry = Bg16((uint)ea);
            int tile = entry & 0x3FF;
            int py = (entry & 0x800) != 0 ? 7 - (y & 7) : y & 7;
            bool hflip = (entry & 0x400) != 0;
            int pal = entry >> 12;
            // The tile's 8 pixels on this line.
            if (c256)
            {
                uint at = charBase + (uint)(tile * 64 + py * 8);
                for (int k = 0; k < 8; k += 2) { ushort v = Bg16(at + (uint)k); row[k] = (byte)v; row[k + 1] = (byte)(v >> 8); }
            }
            else
            {
                uint at = charBase + (uint)(tile * 32 + py * 4);
                for (int k = 0; k < 4; k += 2)
                {
                    ushort v = Bg16(at + (uint)k);
                    row[k * 2] = (byte)(v & 15); row[k * 2 + 1] = (byte)((v >> 4) & 15);
                    row[k * 2 + 2] = (byte)((v >> 8) & 15); row[k * 2 + 3] = (byte)(v >> 12);
                }
            }
            for (int px0 = sx & 7; px0 < 8 && x < 256; px0++, x++)
            {
                int idx = row[hflip ? 7 - px0 : px0];
                if (idx == 0) continue;
                outLine[x] = c256 ? (ext ? ExtPalBg(slot, pal * 256 + idx) : Pal(idx)) & 0x7FFF : Pal(pal * 16 + idx) & 0x7FFF;
            }
        }
    }

    (int X, int Y, int Pa, int Pc) AffineStart(int i)
    {
        int b = i == 2 ? 0x20 : 0x30;
        return (_refX[i - 2], _refY[i - 2], (short)Reg[b >> 1], (short)Reg[(b + 4) >> 1]);
    }

    void AffineBg(int i, int line)
    {
        int cnt = Reg[4 + i];
        int size = 128 << (cnt >> 14);
        bool wrap = (cnt & 0x2000) != 0;
        uint charBase = (uint)CharBase(cnt), screenBase = (uint)ScreenBase(cnt);
        var (rx, ry, pa, pc) = AffineStart(i);
        var outLine = _bg[i];
        for (int x = 0; x < 256; x++, rx += pa, ry += pc)
        {
            int tx = rx >> 8, ty = ry >> 8;
            if (wrap) { tx &= size - 1; ty &= size - 1; }
            else if (tx < 0 || ty < 0 || tx >= size || ty >= size) continue;
            int tile = Bg8(screenBase + (uint)((ty >> 3) * (size >> 3) + (tx >> 3)));
            int idx = Bg8(charBase + (uint)(tile * 64 + (ty & 7) * 8 + (tx & 7)));
            if (idx != 0) outLine[x] = Pal(idx) & 0x7FFF;
        }
    }

    void ExtendedBg(int i, int line)
    {
        int cnt = Reg[4 + i];
        int sz = cnt >> 14;
        bool wrap = (cnt & 0x2000) != 0;
        var (rx, ry, pa, pc) = AffineStart(i);
        var outLine = _bg[i];
        if ((cnt & 0x80) == 0)
        {
            // Rotating tile map with 16-bit entries (flips, palettes).
            int size = 128 << sz;
            uint charBase = (uint)CharBase(cnt), screenBase = (uint)ScreenBase(cnt);
            bool ext = (DispCnt & (1u << 30)) != 0;
            for (int x = 0; x < 256; x++, rx += pa, ry += pc)
            {
                int tx = rx >> 8, ty = ry >> 8;
                if (wrap) { tx &= size - 1; ty &= size - 1; }
                else if (tx < 0 || ty < 0 || tx >= size || ty >= size) continue;
                ushort entry = Bg16(screenBase + (uint)(((ty >> 3) * (size >> 3) + (tx >> 3)) * 2));
                int px = tx & 7, py = ty & 7;
                if ((entry & 0x400) != 0) px = 7 - px;
                if ((entry & 0x800) != 0) py = 7 - py;
                int idx = Bg8(charBase + (uint)((entry & 0x3FF) * 64 + py * 8 + px));
                if (idx == 0) continue;
                outLine[x] = (ext ? ExtPalBg(i, (entry >> 12) * 256 + idx) : Pal(idx)) & 0x7FFF;
            }
            return;
        }
        int w = sz switch { 0 => 128, 1 => 256, _ => 512 }, h = sz switch { 0 => 128, 1 => 256, 2 => 256, _ => 512 };
        uint baseAddr = (uint)(((cnt >> 8) & 31) * 0x4000);
        bool direct = (cnt & 4) != 0;
        for (int x = 0; x < 256; x++, rx += pa, ry += pc)
        {
            int tx = rx >> 8, ty = ry >> 8;
            if (wrap) { tx &= w - 1; ty &= h - 1; }
            else if (tx < 0 || ty < 0 || tx >= w || ty >= h) continue;
            if (direct)
            {
                ushort c = Bg16(baseAddr + (uint)((ty * w + tx) * 2));
                if ((c & 0x8000) != 0) outLine[x] = c & 0x7FFF;
            }
            else
            {
                int idx = Bg8(baseAddr + (uint)(ty * w + tx));
                if (idx != 0) outLine[x] = Pal(idx) & 0x7FFF;
            }
        }
    }

    void LargeBitmap(int i)
    {
        int cnt = Reg[4 + i];
        bool wide = (cnt >> 14) == 0;
        int w = wide ? 1024 : 512, h = wide ? 512 : 1024;
        bool wrap = (cnt & 0x2000) != 0;
        var (rx, ry, pa, pc) = AffineStart(i);
        var outLine = _bg[i];
        for (int x = 0; x < 256; x++, rx += pa, ry += pc)
        {
            int tx = rx >> 8, ty = ry >> 8;
            if (wrap) { tx &= w - 1; ty &= h - 1; }
            else if (tx < 0 || ty < 0 || tx >= w || ty >= h) continue;
            int idx = Bg8((uint)(ty * w + tx));
            if (idx != 0) outLine[x] = Pal(idx) & 0x7FFF;
        }
    }

    // ------------------------------------------------------------------ sprites

    static readonly (int W, int H)[,] ObjSizes =
    {
        { (8, 8), (16, 16), (32, 32), (64, 64) },
        { (16, 8), (32, 8), (32, 16), (64, 32) },
        { (8, 16), (8, 32), (16, 32), (32, 64) },
        { (8, 8), (8, 8), (8, 8), (8, 8) },
    };

    ushort Oam16(int off) => (ushort)(_oam[_oamBase + off] | (_oam[_oamBase + off + 1] << 8));

    void Sprites(int line, uint disp)
    {
        bool oneD = (disp & 0x10) != 0;
        int boundary = (int)((disp >> 20) & 3);
        bool extPal = (disp & (1u << 31)) != 0;
        for (int n = 0; n < 128; n++)
        {
            ushort a0 = Oam16(n * 8), a1 = Oam16(n * 8 + 2), a2 = Oam16(n * 8 + 4);
            bool affine = (a0 & 0x100) != 0;
            if (!affine && (a0 & 0x200) != 0) continue; // hidden
            int objMode = (a0 >> 10) & 3;
            int shape = a0 >> 14, size = a1 >> 14;
            var (w, h) = ObjSizes[shape, size];
            int boxW = w, boxH = h;
            if (affine && (a0 & 0x200) != 0) { boxW *= 2; boxH *= 2; }
            int y = a0 & 0xFF;
            int dy = (line - y) & 0xFF;
            if (dy >= boxH) continue;
            bool mosaic = (a0 & 0x1000) != 0;
            int mw = mosaic ? ((Reg[0x4C >> 1] >> 8) & 15) + 1 : 1, mh = mosaic ? (Reg[0x4C >> 1] >> 12) + 1 : 1;
            if (mh > 1) dy = Math.Max(0, dy - line % mh);
            int x0 = a1 & 0x1FF;
            if (x0 >= 256) x0 -= 512;
            int prio = (a2 >> 10) & 3;
            bool c256 = (a0 & 0x2000) != 0;
            int tile = a2 & 0x3FF, pal = a2 >> 12;
            int pa = 0x100, pb = 0, pc = 0, pd = 0x100;
            if (affine)
            {
                int g = (a1 >> 9) & 31;
                pa = (short)Oam16(g * 32 + 6); pb = (short)Oam16(g * 32 + 14);
                pc = (short)Oam16(g * 32 + 22); pd = (short)Oam16(g * 32 + 30);
            }
            bool hflip = !affine && (a1 & 0x1000) != 0, vflip = !affine && (a1 & 0x2000) != 0;

            for (int at = 0; at < boxW; at++)
            {
                int sx = x0 + at, i = at;
                if (sx < 0 || sx >= 256) continue;
                if (mw > 1) i = Math.Max(0, at - sx % mw);
                int tx, ty;
                if (affine)
                {
                    int cx = i - boxW / 2, cy = dy - boxH / 2;
                    tx = ((pa * cx + pb * cy) >> 8) + w / 2;
                    ty = ((pc * cx + pd * cy) >> 8) + h / 2;
                    if (tx < 0 || ty < 0 || tx >= w || ty >= h) continue;
                }
                else
                {
                    tx = hflip ? w - 1 - i : i;
                    ty = vflip ? h - 1 - dy : dy;
                }

                int color;
                byte alpha = 0;
                if (objMode == 3)
                {
                    uint addr;
                    if ((disp & 0x40) != 0) addr = (uint)(tile * (128 << (int)((disp >> 22) & 1))) + (uint)((ty * w + tx) * 2);
                    else if ((disp & 0x20) != 0) addr = (uint)((tile & 0x1F) * 0x10 + (tile & 0x3E0) * 0x80) + (uint)((ty * 256 + tx) * 2);
                    else addr = (uint)((tile & 0x0F) * 0x10 + (tile & 0x3F0) * 0x80) + (uint)((ty * 128 + tx) * 2);
                    ushort c = Obj16(addr);
                    if ((c & 0x8000) == 0 || pal == 0) continue;
                    color = c & 0x7FFF;
                    alpha = (byte)(pal + 1);
                }
                else
                {
                    uint addr;
                    if (oneD)
                    {
                        uint baseAddr = (uint)(tile * (32 << boundary));
                        int tileIdx = (ty >> 3) * (w >> 3) + (tx >> 3);
                        addr = c256 ? baseAddr + (uint)(tileIdx * 64 + (ty & 7) * 8 + (tx & 7)) : baseAddr + (uint)(tileIdx * 32 + (ty & 7) * 4 + (tx & 7) / 2);
                    }
                    else
                    {
                        addr = c256 ? (uint)((tile & ~1) * 32 + (ty >> 3) * 1024 + (tx >> 3) * 64 + (ty & 7) * 8 + (tx & 7))
                                    : (uint)(tile * 32 + (ty >> 3) * 1024 + (tx >> 3) * 32 + (ty & 7) * 4 + (tx & 7) / 2);
                    }
                    int idx;
                    if (c256) idx = Obj8(addr);
                    else { int b = Obj8(addr); idx = (tx & 1) != 0 ? b >> 4 : b & 15; }
                    if (idx == 0) continue;
                    if (c256) color = (extPal ? _vram.ExtPal(IsA ? _vram.ObjExtA : _vram.ObjExtB, 0, pal * 256 + idx) : Pal(256 + idx)) & 0x7FFF;
                    else color = Pal(256 + pal * 16 + idx) & 0x7FFF;
                }

                if (objMode == 2) { _objFlags[sx] |= 4; continue; }
                if (_obj[sx] >= 0 && _objPrio[sx] <= prio) continue;
                _obj[sx] = color;
                _objPrio[sx] = (byte)prio;
                _objFlags[sx] = (byte)((_objFlags[sx] & 4) | (objMode == 1 ? 1 : 0) | (alpha > 0 ? 2 : 0));
                _objAlpha[sx] = alpha;
            }
        }
    }

    // ------------------------------------------------------------------ putting it together

    int WindowMask(int x, int line, uint disp)
    {
        if ((disp & 0xE000) == 0) return 0x3F;
        if ((disp & 0x2000) != 0 && InWindow(0, x, line)) return Reg[0x48 >> 1] & 0x3F;
        if ((disp & 0x4000) != 0 && InWindow(1, x, line)) return (Reg[0x48 >> 1] >> 8) & 0x3F;
        if ((disp & 0x8000) != 0 && (_objFlags[x] & 4) != 0) return (Reg[0x4A >> 1] >> 8) & 0x3F;
        return Reg[0x4A >> 1] & 0x3F;
    }

    bool InWindow(int w, int x, int line)
    {
        ushort hr = Reg[(0x40 >> 1) + w], vr = Reg[(0x44 >> 1) + w];
        int x1 = hr >> 8, x2 = hr & 0xFF, y1 = vr >> 8, y2 = vr & 0xFF;
        bool inX = x1 <= x2 ? x >= x1 && x < x2 : x >= x1 || x < x2;
        bool inY = y1 <= y2 ? line >= y1 && line < y2 : line >= y1 || line < y2;
        return inX && inY;
    }

    static int Blend(int a, int b, int eva, int evb)
    {
        int r = Math.Min(31, ((a & 31) * eva + (b & 31) * evb) >> 4);
        int g = Math.Min(31, (((a >> 5) & 31) * eva + ((b >> 5) & 31) * evb) >> 4);
        int bl = Math.Min(31, (((a >> 10) & 31) * eva + ((b >> 10) & 31) * evb) >> 4);
        return r | (g << 5) | (bl << 10);
    }

    static int Blend3D(int a, int b, int part)
    {
        int rest = 32 - part;
        int r = ((a & 31) * part + (b & 31) * rest) >> 5, g = (((a >> 5) & 31) * part + ((b >> 5) & 31) * rest) >> 5, l = (((a >> 10) & 31) * part + ((b >> 10) & 31) * rest) >> 5;
        return r | (g << 5) | (l << 10);
    }

    static int Brighten(int c, int y)
    {
        int r = c & 31, g = (c >> 5) & 31, b = (c >> 10) & 31;
        r += (31 - r) * y >> 4; g += (31 - g) * y >> 4; b += (31 - b) * y >> 4;
        return r | (g << 5) | (b << 10);
    }

    static int Darken(int c, int y)
    {
        int r = c & 31, g = (c >> 5) & 31, b = (c >> 10) & 31;
        r -= r * y >> 4; g -= g * y >> 4; b -= b * y >> 4;
        return r | (g << 5) | (b << 10);
    }

    int Bright(int c)
    {
        ushort mb = Reg[0x36];
        int f = Math.Min(16, mb & 0x1F);
        return (mb >> 14) switch { 1 => Brighten(c, f), 2 => Darken(c, f), _ => c };
    }

    void Compose(int line, uint disp, uint[] dst, int dstOffset)
    {
        int backdrop = Pal(0) & 0x7FFF;
        ushort bldcnt = Reg[0x50 >> 1], bldalpha = Reg[0x52 >> 1];
        int effect = (bldcnt >> 6) & 3;
        int eva = Math.Min(16, bldalpha & 0x1F), evb = Math.Min(16, (bldalpha >> 8) & 0x1F), evy = Math.Min(16, Reg[0x54 >> 1] & 0x1F);
        Span<int> prio = stackalloc int[4];
        for (int i = 0; i < 4; i++) prio[i] = Reg[4 + i] & 3;
        bool objOn = (disp & 0x1000) != 0;
        // Shown backgrounds, front to back.
        Span<int> order = stackalloc int[4];
        int layers = 0;
        for (int p = 0; p < 4; p++)
            for (int i = 0; i < 4; i++)
                if (prio[i] == p && (disp & (0x100u << i)) != 0) order[layers++] = i;
        bool has3D = IsA && (disp & 0x108) == 0x108;
        bool blendAll = has3D || effect == 1 || (disp & 0xE000) != 0;
        ushort mbr = Reg[0x36];
        bool plainBright = (mbr >> 14) is 0 or 3 || (mbr & 0x1F) == 0;

        for (int x = 0; x < 256; x++)
        {
            int mask = WindowMask(x, line, disp);
            int top = backdrop, topLayer = 5, second = backdrop, secondLayer = 5;
            int found = 0, want = blendAll || _objFlags[x] != 0 ? 2 : 1;
            int objC = objOn && (mask & 0x10) != 0 ? _obj[x] : -1;
            int objP = objC >= 0 ? _objPrio[x] : 9;
            int j = 0;
            for (int p = 0; p < 4 && found < want; p++)
            {
                if (objP == p)
                {
                    if (found == 0) { top = objC; topLayer = 4; } else { second = objC; secondLayer = 4; }
                    found++;
                }
                for (; j < layers && found < want && prio[order[j]] == p; j++)
                {
                    int i = order[j];
                    if ((mask & (1 << i)) == 0) continue;
                    int c = _bg[i][x];
                    if (c < 0) continue;
                    if (found == 0) { top = c; topLayer = i; } else { second = c; secondLayer = i; }
                    found++;
                }
                if (found >= want) break;
                while (j < layers && prio[order[j]] == p) j++;
            }

            int outC = top;
            bool effects = (mask & 0x20) != 0;
            bool secondOk = (bldcnt & (0x100 << secondLayer)) != 0;
            if (topLayer == 4 && (_objFlags[x] & 3) != 0 && secondOk)
            {
                if ((_objFlags[x] & 2) != 0) { int a = _objAlpha[x]; outC = Blend(top, second, a, 16 - a); }
                else outC = Blend(top, second, eva, evb);
            }
            else if (topLayer == 0 && has3D && top >> 16 < 31 && secondOk)
            {
                // See-through 3D lets the layer behind it show, whatever the blend setting.
                int a = (top >> 16) + 1;
                outC = Blend3D(top, second, a);
            }
            else if (effects && (bldcnt & (1 << topLayer)) != 0)
            {
                switch (effect)
                {
                    case 1: if (secondOk) outC = Blend(top, second, eva, evb); break;
                    case 2: outC = Brighten(top, evy); break;
                    case 3: outC = Darken(top, evy); break;
                }
            }
            dst[dstOffset + x] = ToArgb(plainBright ? outC : Bright(outC));
        }
    }
}
