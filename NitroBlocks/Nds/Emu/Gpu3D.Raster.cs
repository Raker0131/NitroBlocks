namespace NitroBlocks.Nds.Emu;

/// <summary>The DS's 3D chip, second half: fills the polygons in with textures, depth, see-through surfaces, outlines and fog.</summary>
public sealed partial class Gpu3D
{
    // Registers 0x04000330–0x040003BF, and DISP3DCNT (0x060).
    public ushort Control;
    readonly ushort[] _reg = new ushort[0x48];

    public void WriteReg(uint off, ushort v) => _reg[(off - 0x330) / 2] = v;
    public ushort RawReg(uint off) => _reg[(off - 0x330) / 2];
    ushort Reg(uint off) => _reg[(off - 0x330) / 2];

    // The picture: 6-bit red, green, blue and a 5-bit alpha, plus what's needed to combine polygons.
    readonly int[] _color = new int[256 * 192];         // r | g << 6 | b << 12 | alpha << 18
    readonly int[] _depth = new int[256 * 192];
    readonly byte[] _solidId = new byte[256 * 192], _clearId = new byte[256 * 192];
    readonly byte[] _marks = new byte[256 * 192];       // 1 gets fog, 2 stencil for shadows, 4 can have an outline

    /// <summary>One line for the 2D engine: 15-bit color | alpha (0-31) &lt;&lt; 16, or -1 where there's nothing.</summary>
    public void CopyLine(int line, int scrollX, int[] dst)
    {
        for (int x = 0; x < 256; x++)
        {
            int sx = (x + scrollX) & 511;
            if (sx >= 256) { dst[x] = -1; continue; }
            int c = _color[line * 256 + sx], a = c >> 18;
            dst[x] = a == 0 ? -1 : ((c >> 1) & 31) | (((c >> 7) & 31) << 5) | (((c >> 13) & 31) << 10) | (a << 16);
        }
    }

    sealed class Job
    {
        public Poly P = null!;
        public int[]? Texels;
        public int TexW, TexH;
    }

    /// <summary>Draws the finished list of polygons.</summary>
    public void Draw()
    {
        NeedsDrawing = false;
        bool textures = (Control & 1) != 0;
        var list = new List<Job>(_drawPolys.Count);
        IEnumerable<Poly> order = _drawPolys.Where(p => !p.SeeThrough);
        var through = _drawPolys.Where(p => p.SeeThrough);
        if ((_drawMode & 1) == 0) { order = order.OrderBy(p => p.Bottom).ThenBy(p => p.Top); through = through.OrderBy(p => p.Bottom).ThenBy(p => p.Top); }
        foreach (var p in order.Concat(through))
        {
            var s = new Job { P = p };
            if (textures && ((p.Tex >> 26) & 7) != 0) { s.Texels = Texture(p.Tex, p.Pal, out s.TexW, out s.TexH); }
            list.Add(s);
        }
        Clear();
        // Lines don't depend on each other, so use several processor cores when there's enough to do.
        if (list.Count > 40) Parallel.For(0, 12, part => { for (int y = part * 16; y < part * 16 + 16; y++) DrawLine(y, list); });
        else for (int y = 0; y < 192; y++) DrawLine(y, list);
        if ((Control & 0x20) != 0) Outlines();
        if ((Control & 0x80) != 0) Fog();
    }

    void Clear()
    {
        uint cc = (uint)(Reg(0x350) | (Reg(0x352) << 16));
        int d = Reg(0x354) & 0x7FFF;
        int depth = d * 0x200 + (d == 0x7FFF ? 0x1FF : 0);
        static int Wide(int c) => c == 0 ? 0 : c * 2 + 1;
        int color = Wide((int)(cc & 31)) | (Wide((int)((cc >> 5) & 31)) << 6) | (Wide((int)((cc >> 10) & 31)) << 12) | ((int)((cc >> 16) & 31) << 18);
        byte id = (byte)((cc >> 24) & 63);
        Array.Fill(_color, color);
        Array.Fill(_depth, depth);
        Array.Fill(_solidId, id);
        Array.Fill(_clearId, (byte)255);
        Array.Fill(_marks, (byte)((cc & 0x8000) != 0 ? 1 : 0));
        if ((Control & 0x4000) == 0) return;
        // A picture (with its own depths) instead of one color.
        int ox = Reg(0x356) & 255, oy = Reg(0x356) >> 8;
        for (int y = 0; y < 192; y++)
            for (int x = 0; x < 256; x++)
            {
                uint at = (uint)((((y + oy) & 255) * 256 + ((x + ox) & 255)) * 2);
                int c = _vram.Tex16(0x40000 + at), z = _vram.Tex16(0x60000 + at), i = y * 256 + x;
                _color[i] = Wide(c & 31) | (Wide((c >> 5) & 31) << 6) | (Wide((c >> 10) & 31) << 12) | ((c & 0x8000) != 0 ? 31 << 18 : 0);
                int zd = z & 0x7FFF;
                _depth[i] = zd * 0x200 + (zd == 0x7FFF ? 0x1FF : 0);
                _marks[i] = (byte)(z >> 15);
            }
    }

    static int Depth(in Vtx v, bool useW) => useW ? (int)Math.Clamp(v.W, 0, 0xFFFFFF) : (int)Math.Clamp((v.Z * 0x4000 / v.W + 0x3FFF) * 0x200, 0, 0xFFFFFF);

    void DrawLine(int y, List<Job> list)
    {
        foreach (var s in list)
        {
            var p = s.P;
            // A flat polygon still covers one line.
            if (y < p.Top || (y >= p.Bottom && !(p.Top == p.Bottom && y == p.Top))) continue;
            Fill(y, s);
        }
    }

    struct Edge { public double X, Iw, Z, R, G, B, S, T; }

    void Fill(int y, Job span)
    {
        var p = span.P;
        var v = p.V;
        bool useW = (_drawMode & 2) != 0;
        Edge l = default, r = default;
        l.X = double.MaxValue; r.X = double.MinValue;
        bool flat = p.Top == p.Bottom;
        for (int i = 0; i < v.Length; i++)
        {
            ref var a = ref v[i];
            ref var b = ref v[i + 1 == v.Length ? 0 : i + 1];
            double t;
            if (a.Sy == b.Sy) { if (!flat) continue; t = 0; }
            else
            {
                if (y < Math.Min(a.Sy, b.Sy) || y >= Math.Max(a.Sy, b.Sy)) continue;
                t = (double)(y - a.Sy) / (b.Sy - a.Sy);
            }
            double ia = 4096.0 / a.W, ib = 4096.0 / b.W;
            Edge e;
            e.X = a.Sx + (b.Sx - a.Sx) * t;
            e.Iw = ia + (ib - ia) * t;
            double za = Depth(a, false), zb = Depth(b, false);
            e.Z = za + (zb - za) * t;
            e.R = a.R * ia + (b.R * ib - a.R * ia) * t;
            e.G = a.G * ia + (b.G * ib - a.G * ia) * t;
            e.B = a.B * ia + (b.B * ib - a.B * ia) * t;
            e.S = a.S * ia + (b.S * ib - a.S * ia) * t;
            e.T = a.T * ia + (b.T * ib - a.T * ia) * t;
            if (e.X < l.X) l = e;
            if (e.X > r.X) r = e;
        }
        if (l.X > r.X) return;
        int x0 = (int)Math.Ceiling(l.X), x1 = (int)Math.Ceiling(r.X);
        if (x1 == x0) x1++; // thin polygons stay visible
        double width = r.X - l.X;
        double k = width < 0.001 ? 0 : 1 / width;
        int from = Math.Max(0, x0), to = Math.Min(256, x1);
        if (from >= to) return;

        uint attr = p.Attr;
        int mode = (int)((attr >> 4) & 3), polyAlpha = (int)((attr >> 16) & 31);
        byte id = (byte)((attr >> 24) & 63);
        bool wire = polyAlpha == 0, equal = (attr & 0x4000) != 0, fog = (attr & 0x8000) != 0, keepDepth = (attr & 0x800) == 0;
        bool shadow = mode == 3, shadowMask = shadow && id == 0;
        bool blend = (Control & 8) != 0;
        int alphaRef = (Control & 4) != 0 ? Reg(0x340) & 31 : 0;
        bool highlight = (Control & 2) != 0;
        var texels = span.Texels;
        bool edgeLine = wire && (y == p.Top || y == p.Bottom - 1);

        for (int x = from; x < to; x++)
        {
            if (wire && !edgeLine && x != x0 && x != x1 - 1) continue;
            double t = Math.Clamp((x - l.X) * k, 0, 1);
            double iw = l.Iw + (r.Iw - l.Iw) * t, w = 1 / iw;
            int z = useW ? (int)Math.Min(0xFFFFFF, w * 4096) : (int)(l.Z + (r.Z - l.Z) * t);
            int i = y * 256 + x;
            int old = _depth[i];
            bool pass = equal ? Math.Abs(z - old) <= 0x200 : z < old;
            if (shadowMask) { if (pass) _marks[i] &= 0xFD; else _marks[i] |= 2; continue; }
            if (!pass) continue;
            if (shadow && ((_marks[i] & 2) == 0 || _solidId[i] == id)) continue;

            int vr = (int)((l.R + (r.R - l.R) * t) * w), vg = (int)((l.G + (r.G - l.G) * t) * w), vb = (int)((l.B + (r.B - l.B) * t) * w);
            vr = Math.Clamp(vr, 0, 63); vg = Math.Clamp(vg, 0, 63); vb = Math.Clamp(vb, 0, 63);
            int alpha = wire ? 31 : polyAlpha;
            int addR = 0, addG = 0, addB = 0;
            if (mode == 2)
            {
                int tone = Reg(0x380 + (uint)(vr >> 1) * 2);
                int tr = Six(tone), tg = Six(tone >> 5), tb = Six(tone >> 10);
                if (highlight) { vg = vb = vr; addR = tr; addG = tg; addB = tb; } else { vr = tr; vg = tg; vb = tb; }
            }
            int cr = vr, cg = vg, cb = vb;
            if (texels != null)
            {
                int c = Sample(span, (int)Math.Floor((l.S + (r.S - l.S) * t) * w / 16), (int)Math.Floor((l.T + (r.T - l.T) * t) * w / 16));
                int tr = Six(c), tg = Six(c >> 5), tb = Six(c >> 10), ta = c >> 15;
                if (mode is 1 or 3)
                {
                    if (ta == 31) { cr = tr; cg = tg; cb = tb; }
                    else if (ta > 0) { cr = (tr * ta + vr * (31 - ta)) / 32; cg = (tg * ta + vg * (31 - ta)) / 32; cb = (tb * ta + vb * (31 - ta)) / 32; }
                }
                else
                {
                    cr = ((tr + 1) * (vr + 1) - 1) >> 6; cg = ((tg + 1) * (vg + 1) - 1) >> 6; cb = ((tb + 1) * (vb + 1) - 1) >> 6;
                    alpha = ((ta + 1) * (alpha + 1) - 1) >> 5;
                }
            }
            if (alpha <= alphaRef && alpha < 31) { if (alpha == 0 || (Control & 4) != 0) continue; }
            if (addR + addG + addB > 0) { cr = Math.Min(63, cr + addR); cg = Math.Min(63, cg + addG); cb = Math.Min(63, cb + addB); }

            if (alpha == 31)
            {
                _color[i] = cr | (cg << 6) | (cb << 12) | (31 << 18);
                _depth[i] = z;
                _solidId[i] = id;
                _clearId[i] = 255;
                _marks[i] = (byte)((fog ? 1 : 0) | 4);
                continue;
            }
            // Two see-through polygons with the same number don't add up.
            if (_clearId[i] == id) continue;
            int under = _color[i], ua = under >> 18;
            if (blend && ua > 0)
            {
                cr = (cr * (alpha + 1) + (under & 63) * (31 - alpha)) >> 5;
                cg = (cg * (alpha + 1) + ((under >> 6) & 63) * (31 - alpha)) >> 5;
                cb = (cb * (alpha + 1) + ((under >> 12) & 63) * (31 - alpha)) >> 5;
            }
            _color[i] = cr | (cg << 6) | (cb << 12) | (Math.Max(alpha, ua) << 18);
            if (!keepDepth) _depth[i] = z;
            _clearId[i] = id;
            if (!fog) _marks[i] &= 0xFE;
        }
    }

    static int Six(int c) { c &= 31; return c == 0 ? 0 : c * 2 + 1; }

    static int Sample(Job s, int u, int v)
    {
        uint tex = s.P.Tex;
        static int Wrap(int c, int size, bool repeat, bool flip)
        {
            if (!repeat) return Math.Clamp(c, 0, size - 1);
            if (flip && (c & size) != 0) return size - 1 - (c & (size - 1));
            return c & (size - 1);
        }
        u = Wrap(u, s.TexW, (tex & 0x10000) != 0, (tex & 0x40000) != 0);
        v = Wrap(v, s.TexH, (tex & 0x20000) != 0, (tex & 0x80000) != 0);
        return s.Texels![v * s.TexW + u];
    }

    // ================================================================ outlines and fog

    void Outlines()
    {
        var was = (int[])_color.Clone();
        for (int y = 0; y < 192; y++)
            for (int x = 0; x < 256; x++)
            {
                int i = y * 256 + x;
                if ((_marks[i] & 4) == 0 || was[i] >> 18 == 0) continue;
                byte id = _solidId[i];
                int z = _depth[i];
                bool Differs(int dx, int dy)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx > 255 || ny > 191) return false;
                    int j = ny * 256 + nx;
                    return _solidId[j] != id && _depth[j] > z;
                }
                if (!Differs(-1, 0) && !Differs(1, 0) && !Differs(0, -1) && !Differs(0, 1)) continue;
                int c = Reg(0x330 + (uint)(id >> 3) * 2);
                _color[i] = Six(c) | (Six(c >> 5) << 6) | (Six(c >> 10) << 12) | (was[i] & (31 << 18));
            }
    }

    void Fog()
    {
        uint fc = (uint)(Reg(0x358) | (Reg(0x35A) << 16));
        int fr = Six((int)fc), fg = Six((int)(fc >> 5)), fb = Six((int)(fc >> 10)), fa = (int)((fc >> 16) & 31);
        int start = (Reg(0x35C) & 0x7FFF) * 0x200, step = 0x80000 >> ((Control >> 8) & 15);
        bool alphaOnly = (Control & 0x40) != 0;
        var dens = new int[34];
        for (int i = 0; i < 32; i++) dens[i + 1] = (Reg(0x360 + ((uint)i & ~1u)) >> ((i & 1) * 8)) & 127;
        dens[0] = dens[1]; dens[33] = dens[32];
        for (int i = 0; i < _color.Length; i++)
        {
            if ((_marks[i] & 1) == 0) continue;
            int d, z = _depth[i] - start;
            if (z < 0 || step == 0) d = dens[0];
            else
            {
                int n = z / step;
                d = n >= 32 ? dens[33] : dens[n] + (int)((long)(dens[n + 1] - dens[n]) * (z - n * step) / step);
            }
            if (d >= 127) d = 128;
            int c = _color[i];
            int Mix(int a, int b) => (a * d + b * (128 - d)) >> 7;
            int a2 = Mix(fa, c >> 18);
            _color[i] = alphaOnly ? (c & 0x3FFFF) | (a2 << 18) : Mix(fr, c & 63) | (Mix(fg, (c >> 6) & 63) << 6) | (Mix(fb, (c >> 12) & 63) << 12) | (a2 << 18);
        }
    }

    // ================================================================ textures

    readonly Dictionary<(uint, uint), int[]> _textures = new();
    int _texVersion = -1;

    /// <summary>A texture's pixels as 15-bit color | alpha &lt;&lt; 15.</summary>
    int[] Texture(uint param, uint pal, out int w, out int h)
    {
        if (_texVersion != _vram.Version) { _textures.Clear(); _texVersion = _vram.Version; }
        w = 8 << (int)((param >> 20) & 7);
        h = 8 << (int)((param >> 23) & 7);
        var key = (param & 0x3FF0FFFF, pal);
        if (_textures.TryGetValue(key, out var done)) return done;
        var o = new int[w * h];
        uint at = (param & 0xFFFF) << 3;
        int format = (int)((param >> 26) & 7);
        bool clear0 = (param & 0x20000000) != 0;
        uint pb = format == 2 ? pal << 3 : pal << 4;
        int Pal(int i) => _vram.TexPal16(pb + (uint)i * 2) & 0x7FFF;
        for (int i = 0; i < o.Length; i++)
        {
            switch (format)
            {
                case 1: { int b = _vram.Tex8(at + (uint)i), a = b >> 5; o[i] = Pal(b & 31) | ((a * 4 + a / 2) << 15); break; }
                case 2: { int c = (_vram.Tex8(at + (uint)(i >> 2)) >> ((i & 3) * 2)) & 3; o[i] = Pal(c) | (c == 0 && clear0 ? 0 : 31 << 15); break; }
                case 3: { int c = (_vram.Tex8(at + (uint)(i >> 1)) >> ((i & 1) * 4)) & 15; o[i] = Pal(c) | (c == 0 && clear0 ? 0 : 31 << 15); break; }
                case 4: { int c = _vram.Tex8(at + (uint)i); o[i] = Pal(c) | (c == 0 && clear0 ? 0 : 31 << 15); break; }
                case 6: { int b = _vram.Tex8(at + (uint)i); o[i] = Pal(b & 7) | ((b >> 3) << 15); break; }
                case 7: { int c = _vram.Tex16(at + (uint)i * 2); o[i] = (c & 0x7FFF) | ((c & 0x8000) != 0 ? 31 << 15 : 0); break; }
            }
        }
        if (format == 5) Squares(o, at, pb, w, h);
        return _textures[key] = o;
    }

    /// <summary>The 4×4-block compressed format.</summary>
    void Squares(int[] o, uint at, uint pb, int w, int h)
    {
        uint info = 0x20000 + ((at & 0x1FFFF) >> 1) + (at >= 0x40000 ? 0x10000u : 0);
        var c = new int[4];
        for (int by = 0; by < h / 4; by++)
            for (int bx = 0; bx < w / 4; bx++)
            {
                uint n = (uint)(by * (w / 4) + bx);
                int pi = _vram.Tex16(info + n * 2);
                uint pa = pb + (uint)(pi & 0x3FFF) * 4;
                int P(int i) => _vram.TexPal16(pa + (uint)i * 2) & 0x7FFF;
                static int Mix(int a, int b, int x, int y, int s)
                {
                    int r = ((a & 31) * x + (b & 31) * y) >> s, g = (((a >> 5) & 31) * x + ((b >> 5) & 31) * y) >> s, l = (((a >> 10) & 31) * x + ((b >> 10) & 31) * y) >> s;
                    return r | (g << 5) | (l << 10);
                }
                const int full = 31 << 15;
                c[0] = P(0) | full; c[1] = P(1) | full;
                switch (pi >> 14)
                {
                    case 0: c[2] = P(2) | full; c[3] = 0; break;
                    case 1: c[2] = Mix(P(0), P(1), 1, 1, 1) | full; c[3] = 0; break;
                    case 2: c[2] = P(2) | full; c[3] = P(3) | full; break;
                    default: c[2] = Mix(P(0), P(1), 5, 3, 3) | full; c[3] = Mix(P(0), P(1), 3, 5, 3) | full; break;
                }
                for (int y = 0; y < 4; y++)
                {
                    int row = _vram.Tex8(at + n * 4 + (uint)y);
                    for (int x = 0; x < 4; x++) o[(by * 4 + y) * w + bx * 4 + x] = c[(row >> (x * 2)) & 3];
                }
            }
    }
}
