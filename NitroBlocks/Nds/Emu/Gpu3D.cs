namespace NitroBlocks.Nds.Emu;

/// <summary>
/// The DS's 3D chip, first half: takes drawing commands (matrices, lights, vertices) and turns them into
/// a list of polygons on the screen. The second half (Gpu3D.Raster.cs) fills them in.
/// </summary>
public sealed partial class Gpu3D
{
    public const int MaxPolygons = 2048, MaxVertices = 6144;

    readonly Vram _vram;
    public Gpu3D(Vram vram)
    {
        _vram = vram;
        foreach (var m in new[] { _proj, _pos, _vec, _tex, _projStack, _texStack }) Identity(m);
        for (int i = 0; i < 32; i++) { _posStack[i] = new int[16]; _vecStack[i] = new int[16]; Identity(_posStack[i]); Identity(_vecStack[i]); }
    }

    // ================================================================ commands

    static readonly sbyte[] ParamCount = MakeCounts();

    static sbyte[] MakeCounts()
    {
        var t = new sbyte[256];
        Array.Fill(t, (sbyte)-1);
        t[0] = 0;
        void Set(int first, params int[] n) { for (int i = 0; i < n.Length; i++) t[first + i] = (sbyte)n[i]; }
        Set(0x10, 1, 0, 1, 1, 1, 0, 16, 12, 16, 12, 9, 3, 3);
        Set(0x20, 1, 1, 1, 2, 1, 1, 1, 1, 1, 1, 1, 1);
        Set(0x30, 1, 1, 1, 1, 32);
        Set(0x40, 1, 0);
        Set(0x50, 1);
        Set(0x60, 1);
        Set(0x70, 3, 2, 1);
        return t;
    }

    readonly uint[] _p = new uint[32];
    int _have, _command = -1;
    uint _packed;       // commands waiting in the current packed word
    bool _packedOpen;
    readonly Queue<(int Cmd, uint Param)> _waiting = new(); // sent while waiting for the picture to change

    /// <summary>A word written to the packed command port (0x04000400).</summary>
    public void WriteFifo(uint v)
    {
        if (!_packedOpen) { _packed = v; _packedOpen = true; SkipNoParams(); return; }
        int cmd = (int)(_packed & 0xFF);
        Send(cmd, v);
        if (++_sent >= ParamCount[cmd]) { _sent = 0; _packed >>= 8; SkipNoParams(); }
    }
    int _sent;

    /// <summary>Runs packed commands that need no parameters, up to one that does.</summary>
    void SkipNoParams()
    {
        while (_packed != 0)
        {
            int cmd = (int)(_packed & 0xFF);
            if (ParamCount[cmd] > 0) return;
            if (cmd != 0 && ParamCount[cmd] == 0) Send(cmd, 0);
            _packed >>= 8;
        }
        _packedOpen = false;
    }

    /// <summary>A word written to a command's own port (0x04000440 + command × 4).</summary>
    public void WritePort(uint off, uint v)
    {
        int cmd = (int)((off - 0x400) >> 2);
        if (cmd < 256 && ParamCount[cmd] >= 0 && cmd != 0) Send(cmd, v);
    }

    void Send(int cmd, uint v)
    {
        if (SwapPending) { _waiting.Enqueue((cmd, v)); return; }
        Take(cmd, v);
    }

    void Take(int cmd, uint v)
    {
        int need = ParamCount[cmd];
        if (cmd != _command) { _command = cmd; _have = 0; }
        if (need > 0) _p[_have++] = v;
        if (_have < need) return;
        _have = 0;
        _command = -1;
        Run(cmd);
    }

    public bool SwapPending { get; private set; }
    uint _swapMode;
    public bool Busy => SwapPending;

    /// <summary>At the start of VBlank: if the game said "done", show what it drew and start a new picture.</summary>
    public void VBlank()
    {
        if (!SwapPending) return;
        SwapPending = false;
        (_drawPolys, _polys) = (_polys, _drawPolys);
        DrawnVertices = _vertexCount;
        _polys.Clear();
        _vertexCount = 0;
        _drawMode = _swapMode;
        NeedsDrawing = true;
        while (_waiting.Count > 0 && !SwapPending) { var (c, v) = _waiting.Dequeue(); Take(c, v); }
    }

    public bool NeedsDrawing;
    /// <summary>Polygons in the last finished picture.</summary>
    public int PolygonCount => _drawPolys.Count;
    public int DrawnVertices { get; private set; }

    static int S(uint v, int bits, int at = 0) => (int)(v << (32 - bits - at)) >> (32 - bits);

    void Run(int cmd)
    {
        var p = _p;
        switch (cmd)
        {
            case 0x10: _mode = (int)(p[0] & 3); break;
            case 0x11: Push(); break;
            case 0x12: Pop(S(p[0], 6)); break;
            case 0x13:
                if (_mode == 0) Array.Copy(_proj, _projStack, 16);
                else if (_mode == 3) Array.Copy(_tex, _texStack, 16);
                else StoreAt((int)(p[0] & 31));
                break;
            case 0x14:
                if (_mode == 0) Array.Copy(_projStack, _proj, 16);
                else if (_mode == 3) Array.Copy(_texStack, _tex, 16);
                else LoadFrom((int)(p[0] & 31));
                _clipDirty = true;
                break;
            case 0x15: Identity(_work); LoadWork(); break;
            case 0x16: for (int i = 0; i < 16; i++) _work[i] = (int)p[i]; LoadWork(); break;
            case 0x17: From4x3(p); LoadWork(); break;
            case 0x18: for (int i = 0; i < 16; i++) _work[i] = (int)p[i]; MulWork(true); break;
            case 0x19: From4x3(p); MulWork(true); break;
            case 0x1A:
                Identity(_work);
                for (int i = 0; i < 9; i++) _work[i / 3 * 4 + i % 3] = (int)p[i];
                MulWork(true);
                break;
            case 0x1B:
                Identity(_work);
                _work[0] = (int)p[0]; _work[5] = (int)p[1]; _work[10] = (int)p[2];
                MulWork(false);
                break;
            case 0x1C:
                Identity(_work);
                _work[12] = (int)p[0]; _work[13] = (int)p[1]; _work[14] = (int)p[2];
                MulWork(true);
                break;

            case 0x20: SetColor((int)(p[0] & 0x7FFF)); break;
            case 0x21: Normal(p[0]); break;
            case 0x22:
                _s = S(p[0], 16); _t = S(p[0], 16, 16);
                _fs = _s; _ft = _t;
                if (TexMode == 1)
                {
                    _fs = (int)(((long)_s * _tex[0] + (long)_t * _tex[4] + _tex[8] + _tex[12]) >> 12);
                    _ft = (int)(((long)_s * _tex[1] + (long)_t * _tex[5] + _tex[9] + _tex[13]) >> 12);
                }
                break;
            case 0x23: Vertex(S(p[0], 16), S(p[0], 16, 16), S(p[1], 16)); break;
            case 0x24: Vertex(S(p[0], 10) << 6, S(p[0], 10, 10) << 6, S(p[0], 10, 20) << 6); break;
            case 0x25: Vertex(S(p[0], 16), S(p[0], 16, 16), _vz); break;
            case 0x26: Vertex(S(p[0], 16), _vy, S(p[0], 16, 16)); break;
            case 0x27: Vertex(_vx, S(p[0], 16), S(p[0], 16, 16)); break;
            case 0x28: Vertex((short)(_vx + S(p[0], 10)), (short)(_vy + S(p[0], 10, 10)), (short)(_vz + S(p[0], 10, 20))); break;
            case 0x29: _nextAttr = p[0]; break;
            case 0x2A: _texParam = p[0]; break;
            case 0x2B: _texPal = p[0] & 0x1FFF; break;

            case 0x30:
                _dif = (int)(p[0] & 0x7FFF); _amb = (int)((p[0] >> 16) & 0x7FFF);
                if ((p[0] & 0x8000) != 0) SetColor(_dif);
                break;
            case 0x31: _spe = (int)(p[0] & 0x7FFF); _emi = (int)((p[0] >> 16) & 0x7FFF); _useShine = (p[0] & 0x8000) != 0; break;
            case 0x32:
            {
                int i = (int)(p[0] >> 30);
                Turn(S(p[0], 10) << 3, S(p[0], 10, 10) << 3, S(p[0], 10, 20) << 3, out _lightX[i], out _lightY[i], out _lightZ[i]);
                break;
            }
            case 0x33: _lightColor[p[0] >> 30] = (int)(p[0] & 0x7FFF); break;
            case 0x34: for (int i = 0; i < 128; i++) _shine[i] = (byte)(p[i / 4] >> (i % 4 * 8)); break;

            case 0x40: _prim = (int)(p[0] & 3); _attr = _nextAttr; _n = 0; _strip = 0; break;
            case 0x41: break;
            case 0x50: _swapMode = p[0] & 3; SwapPending = true; break;
            case 0x60:
                _vpX = (int)(p[0] & 255); _vpBottom = (int)((p[0] >> 8) & 255);
                _vpW = (int)((p[0] >> 16) & 255) - _vpX + 1; _vpH = (int)(p[0] >> 24) - _vpBottom + 1;
                break;
            case 0x70: BoxTest(p); break;
            case 0x71:
                _vx = S(p[0], 16); _vy = S(p[0], 16, 16); _vz = S(p[1], 16);
                ToClip(_vx, _vy, _vz, _result);
                break;
            case 0x72:
                Turn(S(p[0], 10) << 3, S(p[0], 10, 10) << 3, S(p[0], 10, 20) << 3, out _vecResult[0], out _vecResult[1], out _vecResult[2]);
                break;
        }
    }

    // ================================================================ matrices (20.12, rows of 4)

    readonly int[] _proj = new int[16], _pos = new int[16], _vec = new int[16], _tex = new int[16], _clip = new int[16], _work = new int[16], _tmp = new int[16];
    readonly int[] _projStack = new int[16], _texStack = new int[16];
    readonly int[][] _posStack = new int[32][], _vecStack = new int[32][];
    int _mode, _sp, _projSp;
    bool _clipDirty = true, _stackError, _boxResult;
    readonly int[] _result = new int[4], _vecResult = new int[3];

    static void Identity(int[] m) { Array.Clear(m); m[0] = m[5] = m[10] = m[15] = 4096; }

    void From4x3(uint[] p)
    {
        Identity(_work);
        for (int i = 0; i < 12; i++) _work[i / 3 * 4 + i % 3] = (int)p[i];
    }

    /// <summary>to = a × b.</summary>
    void Multiply(int[] a, int[] b, int[] to)
    {
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                _tmp[r * 4 + c] = (int)(((long)a[r * 4] * b[c] + (long)a[r * 4 + 1] * b[4 + c] + (long)a[r * 4 + 2] * b[8 + c] + (long)a[r * 4 + 3] * b[12 + c]) >> 12);
        Array.Copy(_tmp, to, 16);
    }

    void LoadWork()
    {
        switch (_mode)
        {
            case 0: Array.Copy(_work, _proj, 16); break;
            case 3: Array.Copy(_work, _tex, 16); return;
            default: Array.Copy(_work, _pos, 16); if (_mode == 2) Array.Copy(_work, _vec, 16); break;
        }
        _clipDirty = true;
    }

    void MulWork(bool alsoVector)
    {
        switch (_mode)
        {
            case 0: Multiply(_work, _proj, _proj); break;
            case 3: Multiply(_work, _tex, _tex); return;
            default: Multiply(_work, _pos, _pos); if (_mode == 2 && alsoVector) Multiply(_work, _vec, _vec); break;
        }
        _clipDirty = true;
    }

    void StoreAt(int i)
    {
        if (i > 30) { _stackError = true; return; }
        Array.Copy(_pos, _posStack[i], 16); Array.Copy(_vec, _vecStack[i], 16);
    }

    void LoadFrom(int i)
    {
        if (i > 30) { _stackError = true; return; }
        Array.Copy(_posStack[i], _pos, 16); Array.Copy(_vecStack[i], _vec, 16);
    }

    void Push()
    {
        if (_mode == 0) { Array.Copy(_proj, _projStack, 16); _projSp = 1; }
        else if (_mode == 3) Array.Copy(_tex, _texStack, 16);
        else { StoreAt(_sp); _sp = (_sp + 1) & 63; }
    }

    void Pop(int n)
    {
        if (_mode == 0) { Array.Copy(_projStack, _proj, 16); _projSp = 0; }
        else if (_mode == 3) Array.Copy(_texStack, _tex, 16);
        else { _sp = (_sp - n) & 63; LoadFrom(_sp); }
        _clipDirty = true;
    }

    int[] Clip
    {
        get
        {
            if (_clipDirty) { Multiply(_pos, _proj, _clip); _clipDirty = false; }
            return _clip;
        }
    }

    void ToClip(int x, int y, int z, int[] o)
    {
        var m = Clip;
        for (int c = 0; c < 4; c++) o[c] = (int)(((long)x * m[c] + (long)y * m[4 + c] + (long)z * m[8 + c] + ((long)m[12 + c] << 12)) >> 12);
    }

    void Turn(int x, int y, int z, out int ox, out int oy, out int oz)
    {
        var m = _vec;
        ox = (int)(((long)x * m[0] + (long)y * m[4] + (long)z * m[8]) >> 12);
        oy = (int)(((long)x * m[1] + (long)y * m[5] + (long)z * m[9]) >> 12);
        oz = (int)(((long)x * m[2] + (long)y * m[6] + (long)z * m[10]) >> 12);
    }

    // ================================================================ colors and lights

    int _r = 31, _g = 31, _b = 31;
    int _dif, _amb, _spe, _emi;
    bool _useShine;
    readonly int[] _lightX = new int[4], _lightY = new int[4], _lightZ = new int[4], _lightColor = new int[4];
    readonly byte[] _shine = new byte[128];
    int _s, _t, _fs, _ft;
    uint _texParam, _texPal, _attr, _nextAttr;
    int TexMode => (int)(_texParam >> 30);

    void SetColor(int c) { _r = c & 31; _g = (c >> 5) & 31; _b = (c >> 10) & 31; }

    void Normal(uint v)
    {
        int nx = S(v, 10) << 3, ny = S(v, 10, 10) << 3, nz = S(v, 10, 20) << 3;
        if (TexMode == 2)
        {
            _fs = _s + (int)(((long)nx * _tex[0] + (long)ny * _tex[4] + (long)nz * _tex[8]) >> 20);
            _ft = _t + (int)(((long)nx * _tex[1] + (long)ny * _tex[5] + (long)nz * _tex[9]) >> 20);
        }
        Turn(nx, ny, nz, out nx, out ny, out nz);
        int r = _emi & 31, g = (_emi >> 5) & 31, b = (_emi >> 10) & 31;
        for (int i = 0; i < 4; i++)
        {
            if ((_attr & (1u << i)) == 0) continue;
            int lc = _lightColor[i];
            int dif = Math.Clamp((int)(-((long)_lightX[i] * nx + (long)_lightY[i] * ny + (long)_lightZ[i] * nz) >> 12), 0, 4095);
            // The half-way vector between the light and the viewer (who looks along -z).
            int half = Math.Clamp((int)(-((long)_lightX[i] * nx + (long)_lightY[i] * ny + (long)(_lightZ[i] - 4096) * nz) >> 13), 0, 4095);
            int spec = Math.Max(0, (int)(((long)half * half) >> 11) - 4096);
            if (_useShine) spec = _shine[Math.Min(127, spec >> 5)] << 4;
            int Part(int shift, int sum)
            {
                int l = (lc >> shift) & 31;
                return Math.Min(31, sum + ((((_spe >> shift) & 31) * l * spec) >> 17) + ((((_dif >> shift) & 31) * l * dif) >> 17) + ((((_amb >> shift) & 31) * l) >> 5));
            }
            r = Part(0, r); g = Part(5, g); b = Part(10, b);
        }
        _r = r; _g = g; _b = b;
    }

    // ================================================================ vertices and polygons

    struct Vtx
    {
        public long X, Y, Z, W;         // clip space, 20.12
        public float R, G, B, S, T;
        public int Sx, Sy;
    }

    sealed class Poly
    {
        public Vtx[] V = Array.Empty<Vtx>();
        public uint Attr, Tex, Pal;
        public int Top, Bottom;
        public bool SeeThrough;
        public int Order;
    }

    List<Poly> _polys = new(MaxPolygons), _drawPolys = new(MaxPolygons);
    int _vertexCount;
    uint _drawMode;
    int _vx, _vy, _vz, _prim, _n, _strip;
    int _vpX, _vpBottom, _vpW = 256, _vpH = 192;
    readonly Vtx[] _in = new Vtx[4];
    readonly int[] _c4 = new int[4];

    void Vertex(int x, int y, int z)
    {
        _vx = x; _vy = y; _vz = z;
        ToClip(x, y, z, _c4);
        if (TexMode == 3)
        {
            _fs = _s + (int)(((long)x * _tex[0] + (long)y * _tex[4] + (long)z * _tex[8]) >> 20);
            _ft = _t + (int)(((long)x * _tex[1] + (long)y * _tex[5] + (long)z * _tex[9]) >> 20);
        }
        var v = new Vtx { X = _c4[0], Y = _c4[1], Z = _c4[2], W = _c4[3], R = _r * 2 + (_r > 0 ? 1 : 0), G = _g * 2 + (_g > 0 ? 1 : 0), B = _b * 2 + (_b > 0 ? 1 : 0), S = _fs, T = _ft };
        _in[_n++] = v;
        switch (_prim)
        {
            case 0: if (_n == 3) { Add(_in[0], _in[1], _in[2]); _n = 0; } break;
            case 1: if (_n == 4) { Add(_in[0], _in[1], _in[2], _in[3]); _n = 0; } break;
            case 2:
                if (_n < 3) break;
                if ((_strip++ & 1) == 0) Add(_in[0], _in[1], _in[2]); else Add(_in[1], _in[0], _in[2]);
                _in[0] = _in[1]; _in[1] = _in[2]; _n = 2;
                break;
            default:
                if (_n < 4) break;
                Add(_in[0], _in[1], _in[3], _in[2]);
                _in[0] = _in[2]; _in[1] = _in[3]; _n = 2;
                break;
        }
    }

    Vtx[] _ca = new Vtx[16], _cb = new Vtx[16];

    /// <summary>Cuts a polygon at the six sides of the view. Returns how many corners are left in _ca.</summary>
    int Cut(ReadOnlySpan<Vtx> corners, bool farCuts)
    {
        corners.CopyTo(_ca);
        int n = corners.Length;
        for (int plane = 0; plane < 6 && n > 0; plane++)
        {
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                ref var a = ref _ca[i];
                ref var b = ref _ca[(i + 1) % n];
                long da = Side(a, plane), db = Side(b, plane);
                if (da >= 0 && m < 16) _cb[m++] = a;
                if (da >= 0 != db >= 0)
                {
                    if (plane == 4 && !farCuts) return 0; // polygons touching the far side vanish whole
                    double t = (double)da / (da - db);
                    float f = (float)t;
                    if (m < 16)
                        _cb[m++] = new Vtx
                        {
                            X = a.X + (long)Math.Round((b.X - a.X) * t), Y = a.Y + (long)Math.Round((b.Y - a.Y) * t), Z = a.Z + (long)Math.Round((b.Z - a.Z) * t), W = a.W + (long)Math.Round((b.W - a.W) * t),
                            R = a.R + (b.R - a.R) * f, G = a.G + (b.G - a.G) * f, B = a.B + (b.B - a.B) * f, S = a.S + (b.S - a.S) * f, T = a.T + (b.T - a.T) * f,
                        };
                }
            }
            (_ca, _cb) = (_cb, _ca);
            n = m;
        }
        return n;
    }

    static long Side(in Vtx v, int plane) => plane switch
    {
        0 => v.W + v.X, 1 => v.W - v.X, 2 => v.W + v.Y, 3 => v.W - v.Y, 4 => v.W - v.Z, _ => v.W + v.Z,
    };

    void Add(in Vtx a, in Vtx b, in Vtx c) { Span<Vtx> v = stackalloc Vtx[3]; v[0] = a; v[1] = b; v[2] = c; Add(v); }
    void Add(in Vtx a, in Vtx b, in Vtx c, in Vtx d) { Span<Vtx> v = stackalloc Vtx[4]; v[0] = a; v[1] = b; v[2] = c; v[3] = d; Add(v); }

    void Add(ReadOnlySpan<Vtx> corners)
    {
        if (!NoLimits && (_polys.Count >= MaxPolygons || _vertexCount + corners.Length > MaxVertices)) { RamFull = true; return; }
        int n = Cut(corners, (_attr & 0x1000) != 0);
        if (n < 3) return;
        long area = 0;
        int top = int.MaxValue, bottom = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            ref var v = ref _ca[i];
            if (v.W <= 0) v.W = 1;
            v.Sx = (int)((v.X + v.W) * _vpW / (2 * v.W)) + _vpX;
            v.Sy = (int)((v.W - v.Y) * _vpH / (2 * v.W)) + 192 - _vpBottom - _vpH;
            top = Math.Min(top, v.Sy); bottom = Math.Max(bottom, v.Sy);
        }
        for (int i = 0; i < n; i++) { ref var v = ref _ca[i]; ref var w = ref _ca[(i + 1) % n]; area += (long)v.Sx * w.Sy - (long)w.Sx * v.Sy; }
        // On screen y goes down, so a front (counter-clockwise) polygon has a negative area here.
        bool front = area < 0;
        if (area != 0 && (_attr & (front ? 0x80u : 0x40u)) == 0) return;
        if (area == 0 && (_attr & 0xC0) == 0) return;
        _vertexCount += n;
        int alpha = (int)((_attr >> 16) & 31), format = (int)((_texParam >> 26) & 7);
        bool through = alpha is > 0 and < 31 || (format is 1 or 6 && ((_attr >> 4) & 3) != 1);
        _polys.Add(new Poly { V = _ca[..n], Attr = _attr, Tex = _texParam, Pal = _texPal, Top = top, Bottom = bottom, SeeThrough = through, Order = _polys.Count });
    }

    public bool RamFull;
    /// <summary>For previews of models that are still too big.</summary>
    public bool NoLimits;

    void BoxTest(uint[] p)
    {
        int x = S(p[0], 16), y = S(p[0], 16, 16), z = S(p[1], 16), w = S(p[1], 16, 16), h = S(p[2], 16), d = S(p[2], 16, 16);
        var v = new Vtx[8];
        for (int i = 0; i < 8; i++)
        {
            ToClip((short)(x + ((i & 1) != 0 ? w : 0)), (short)(y + ((i & 2) != 0 ? h : 0)), (short)(z + ((i & 4) != 0 ? d : 0)), _c4);
            v[i] = new Vtx { X = _c4[0], Y = _c4[1], Z = _c4[2], W = _c4[3] };
        }
        _boxResult = false;
        foreach (var f in new[] { new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 } })
            if (Cut(f.Select(i => v[i]).ToArray(), true) > 0) { _boxResult = true; return; }
    }

    // ================================================================ registers

    ushort _irqMode;
    /// <summary>True while the "command list is empty" interrupt is switched on (it always is empty here).</summary>
    public bool WantsIrq => _irqMode != 0;

    public uint Status => (uint)((_boxResult ? 2 : 0) | ((_sp & 31) << 8) | (_projSp << 13) | (_stackError ? 0x8000 : 0) | 0x06000000 | (Busy ? 0x08000000 : 0)) | ((uint)_irqMode << 30);

    public void WriteStatus(uint v)
    {
        if ((v & 0x8000) != 0) { _stackError = false; _projSp = 0; }
        _irqMode = (ushort)(v >> 30);
    }

    public uint Read32(uint off)
    {
        switch (off)
        {
            case 0x600: return Status;
            case 0x604: return (uint)(_polys.Count | (_vertexCount << 16));
            case >= 0x620 and < 0x630: return (uint)_result[(off - 0x620) / 4];
            case >= 0x640 and < 0x680: return (uint)Clip[(off - 0x640) / 4];
            case >= 0x680 and < 0x6A4: { int i = (int)(off - 0x680) / 4; return (uint)_vec[i / 3 * 4 + i % 3]; }
            default: return 0;
        }
    }

    public ushort Read16(uint off)
    {
        if (off >= 0x630 && off < 0x636) return (ushort)_vecResult[(off - 0x630) / 2];
        uint v = Read32(off & ~3u);
        return (ushort)((off & 2) != 0 ? v >> 16 : v);
    }
}
