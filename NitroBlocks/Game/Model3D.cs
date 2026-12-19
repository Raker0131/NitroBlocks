using System.Numerics;
using NitroBlocks.Converters;
using NitroBlocks.Nds;

namespace NitroBlocks.Game;

/// <summary>How things bump into a model: as a box, something round, a ramp, or with its exact shape.</summary>
public enum SolidShape { Box = 0, Round = 1, Ramp = 2, Exact = 3 }

/// <summary>
/// A 3D model: flat polygons with 3 or 4 corners. y is up, the front looks towards -z, and 20 units are one "cube".
/// <see cref="DrawingList"/> turns it into commands for the DS's 3D chip.
/// </summary>
public sealed class Model3D
{
    /// <summary>One polygon. Color null = the model's main color, which blocks can change.</summary>
    /// <summary>One polygon. Color null = the model's main color, which blocks can change. B: the bone each corner follows (characters only).</summary>
    public sealed record Face(Vector3[] P, Vector3[] N, Vector2[] T, uint? Color, int Tex = -1, int[]? B = null);

    /// <summary>Pictures on the model; faces point to them with <see cref="Face.Tex"/>.</summary>
    public List<Img> Textures { get; } = new();

    public required string Name { get; init; }
    /// <summary>The main color, 0xRRGGBB.</summary>
    public uint Color { get; init; } = 0xFFFFFF;
    public SolidShape Solid { get; init; }
    public bool BothSides { get; init; }
    /// <summary>The skeleton and animations of a character, or null.</summary>
    public Rig? Rig { get; set; }
    /// <summary>The bones corners use, in the order of their places in the 3D chip.</summary>
    public int[] UsedBones => Rig == null ? Array.Empty<int>() : Rig.Used(Faces);
    public List<Face> Faces { get; } = new();

    public int PolygonCount => Faces.Count;
    public int VertexCount => Faces.Sum(f => f.P.Length);

    (Vector3 Min, Vector3 Max) Bounds => (Faces.SelectMany(f => f.P).Aggregate(Vector3.Min), Faces.SelectMany(f => f.P).Aggregate(Vector3.Max));
    internal Vector3 Center { get { var (a, b) = Bounds; return (a + b) / 2; } }
    Vector3 Half { get { var (a, b) = Bounds; return (b - a) / 2; } }
    // Measured once; models don't change after they're made.
    Vector3? _half, _middle;
    float _radius;
    public float HalfX => (_half ??= Half).X;
    public float HalfY => (_half ??= Half).Y;
    public float HalfZ => (_half ??= Half).Z;
    public Vector3 Middle => _middle ??= Center;
    public float Radius { get { if (_radius == 0) { var c = Center; _radius = Faces.SelectMany(f => f.P).Max(p => (p - c).Length()); } return _radius; } }

    // ================================================================ DS drawing list

    /// <summary>
    /// The commands that draw this model, ready to send to the 3D chip. Corners use the whole range the chip has (10 bits per axis,
    /// or 16 for big models); <paramref name="scale"/> is how many units one stored unit stands for. <paramref name="texture"/> says where a picture is.
    /// </summary>
    public byte[] DrawingList(out double scale, Func<int, TexturePack.Texture>? texture, out int polygons)
    {
        polygons = 0;
        bool fine = Math.Max(HalfX, Math.Max(HalfY, HalfZ)) > 45 && Faces.Count > 16;
        int texNow = -1;
        var c = Center;
        float reach = Math.Max(0.01f, Math.Max(HalfX, Math.Max(HalfY, HalfZ)));
        float to = 7.9f / reach;
        scale = reach / 7.9f;
        var list = new GxList();
        uint lastNormal = uint.MaxValue;
        // Characters: each corner uses the matrix its bone has in the 3D chip's memory, put there just before the list runs.
        var slots = UsedBones.Select((b, i) => (b, i)).ToDictionary(x => x.b, x => Rig.FirstSlot + x.i);
        int slotNow = -1;
        // Main color first: the engine sets it just before the list runs.
        foreach (var group in Faces.GroupBy(f => (f.Color, Tex: texture == null ? -1 : f.Tex, f.P.Length)).OrderBy(g => g.Key.Color.HasValue).ThenBy(g => g.Key.Tex).ThenBy(g => g.Key.Color))
        {
            if (group.Key.Color is { } color)
            {
                int d = Quantizer.To555(0xFF000000 | color);
                int Shade(int shift) => ((((d >> shift) & 31) * 13) >> 5) << shift;
                list.Add(0x30, (uint)(d | (Shade(0) | Shade(5) | Shade(10)) << 16));
                lastNormal = uint.MaxValue; // the light is worked out when a normal arrives
            }
            if (group.Key.Tex != texNow)
            {
                texNow = group.Key.Tex;
                if (texNow < 0) list.Add(0x2A, 0);
                else
                {
                    var t = texture!(texNow);
                    list.Add(0x10, 3); list.Add(0x15); list.Add(0x1B, (uint)t.Width * 64, (uint)t.Height * 64, 4096); list.Add(0x10, 2);
                    list.Add(0x2A, t.Param); list.Add(0x2B, t.Palette);
                }
            }
            list.Add(0x40, group.Key.Length == 3 ? 0u : 1u);
            foreach (var f in group)
            {
                // Some tiny polygons have nothing left after rounding.
                var place = f.P.Select(v => Place((v - c) * to)).ToArray();
                if (Enumerable.Range(0, place.Length).Any(i => place[i] == place[(i + 1) % place.Length]) && place.Distinct().Count() < 3) continue;
                polygons++;
                for (int i = 0; i < f.P.Length; i++)
                {
                    if (slots.Count > 0)
                    {
                        int s = f.B != null && f.B[i] >= 0 && slots.TryGetValue(f.B[i], out int k) ? k : Rig.PlainSlot;
                        if (s != slotNow) { list.Add(0x14, (uint)(slotNow = s)); lastNormal = uint.MaxValue; }
                    }
                    uint n = Ten(f.N[i].X * 511) | Ten(f.N[i].Y * 511) << 10 | Ten(f.N[i].Z * 511) << 20;
                    if (n != lastNormal) list.Add(0x21, lastNormal = n);
                    list.Add(0x22, (uint)(ushort)(short)Math.Round(f.T[i].X * 1024) | (uint)(ushort)(short)Math.Round(f.T[i].Y * 1024) << 16);
                    var (x, y, z) = place[i];
                    if (fine) list.Add(0x23, (uint)(ushort)x | (uint)(ushort)y << 16, (uint)(ushort)z);
                    else list.Add(0x24, (uint)(x & 1023) | (uint)(y & 1023) << 10 | (uint)(z & 1023) << 20);
                }
            }
        }
        return list.Finish();

        (int X, int Y, int Z) Place(Vector3 p)
        {
            float one = fine ? 4096 : 64;
            return ((int)MathF.Round(p.X * one), (int)MathF.Round(p.Y * one), (int)MathF.Round(p.Z * one));
        }
    }

    public byte[] DrawingList(out double scale) => DrawingList(out scale, null, out _);

    /// <summary>From the model's space to its drawing list's (see <see cref="DrawingList"/>): moved to the middle and made bigger.</summary>
    public Matrix4x4 ListSpace
    {
        get
        {
            float reach = Math.Max(0.01f, Math.Max(HalfX, Math.Max(HalfY, HalfZ)));
            return Matrix4x4.CreateTranslation(-Center) * Matrix4x4.CreateScale(7.9f / reach);
        }
    }

    static uint Ten(float v) => (uint)Math.Clamp((int)MathF.Round(v), -512, 511) & 1023;

    /// <summary>Packs commands the way the 3D chip's queue wants them: four command numbers in a word, then their values.</summary>
    sealed class GxList
    {
        readonly List<uint> _words = new(), _values = new();
        uint _commands;
        int _n;
        public void Add(int command, params uint[] values)
        {
            _commands |= (uint)command << (_n * 8);
            _values.AddRange(values);
            if (++_n == 4) Flush();
        }
        void Flush()
        {
            if (_n == 0) return;
            _words.Add(_commands);
            _words.AddRange(_values);
            _values.Clear();
            _commands = 0;
            _n = 0;
        }
        public byte[] Finish() { Flush(); var o = new byte[_words.Count * 4]; Buffer.BlockCopy(_words.ToArray(), 0, o, 0, o.Length); return o; }
    }

    // ================================================================ building shapes

    /// <summary>Adds a polygon. <paramref name="outside"/> is any direction pointing out of the model there; the corners are put in the right order for it.</summary>
    public void Add(Vector3[] p, Vector3 outside, uint? color = null, Vector2[]? uv = null, Vector3[]? normals = null)
    {
        // Corners at the same spot (the tip of a cone) turn a square into a triangle.
        var keep = Enumerable.Range(0, p.Length).Where(i => (p[i] - p[(i + 1) % p.Length]).Length() > 0.001f).ToArray();
        if (keep.Length < 3) return;
        uv ??= p.Length == 4 ? new Vector2[] { new(0, 1), new(1, 1), new(1, 0), new(0, 0) } : new Vector2[] { new(0, 1), new(1, 1), new(0.5f, 0) };
        var q = keep.Select(i => p[i]).ToArray();
        var t = keep.Select(i => uv[i]).ToArray();
        var n = Vector3.Normalize(Vector3.Cross(q[1] - q[0], q[2] - q[0]));
        var ns = normals == null ? null : keep.Select(i => Vector3.Normalize(normals[i])).ToArray();
        if (Vector3.Dot(n, outside) < 0) { n = -n; Array.Reverse(q); Array.Reverse(t); if (ns != null) Array.Reverse(ns); }
        Faces.Add(new Face(q, ns ?? Enumerable.Repeat(n, q.Length).ToArray(), t, color));
    }

    public Model3D Box(Vector3 at, Vector3 size, uint? color = null)
    {
        var h = size / 2;
        foreach (var n in new Vector3[] { new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0) })
        {
            var up = n.Y != 0 ? new Vector3(0, 0, -1) : Vector3.UnitY;
            var right = Vector3.Cross(up, n);
            Add(new[] { at + (n - right - up) * h, at + (n + right - up) * h, at + (n + right + up) * h, at + (n - right + up) * h }, n, color);
        }
        return this;
    }

    /// <summary>Spins an outline (radius, height, from bottom to top) around a standing line.</summary>
    public Model3D Spin(Vector3 at, (float R, float Y)[] outline, int sides, bool smooth, uint? color = null, Vector3? squash = null)
    {
        var sq = squash ?? Vector3.One;
        Vector3 P(int i, int s) { double a = s * 2 * Math.PI / sides; return at + new Vector3((float)Math.Sin(a) * outline[i].R, outline[i].Y, (float)Math.Cos(a) * outline[i].R) * sq; }
        Vector3 N(int i, int s)
        {
            double a = s * 2 * Math.PI / sides;
            var (r0, y0) = outline[Math.Max(0, i - 1)]; var (r1, y1) = outline[Math.Min(outline.Length - 1, i + 1)];
            var v = new Vector3((float)Math.Sin(a) * (y1 - y0), r0 - r1, (float)Math.Cos(a) * (y1 - y0)) / sq;
            if (outline[i].R < 0.001f) v = new Vector3(0, i == 0 ? -1 : 1, 0);
            return Vector3.Normalize(v);
        }
        for (int i = 0; i + 1 < outline.Length; i++)
            for (int s = 0; s < sides; s++)
            {
                var p = new[] { P(i, s), P(i, s + 1), P(i + 1, s + 1), P(i + 1, s) };
                double mid = (s + 0.5) * 2 * Math.PI / sides;
                var outside = new Vector3((float)Math.Sin(mid) * (outline[i + 1].Y - outline[i].Y), outline[i].R - outline[i + 1].R, (float)Math.Cos(mid) * (outline[i + 1].Y - outline[i].Y));
                float v0 = 1 - (float)i / (outline.Length - 1), v1 = 1 - (float)(i + 1) / (outline.Length - 1);
                Add(p, outside, color, new Vector2[] { new((float)s / sides, v0), new((s + 1f) / sides, v0), new((s + 1f) / sides, v1), new((float)s / sides, v1) },
                    smooth ? new[] { N(i, s), N(i, s + 1), N(i + 1, s + 1), N(i + 1, s) } : null);
            }
        return this;
    }

    /// <summary>Closes the end of a round shape with a flat disc.</summary>
    public Model3D Disc(Vector3 at, float r, int sides, bool up, uint? color = null)
    {
        Vector2 U(int s) { double a = s * 2 * Math.PI / sides; return new((float)(0.5 + Math.Sin(a) / 2), (float)(0.5 + Math.Cos(a) / 2)); }
        Vector3 P(int s) { double a = s * 2 * Math.PI / sides; return at + new Vector3((float)Math.Sin(a) * r, 0, (float)Math.Cos(a) * r); }
        // Squares in a fan use half as many polygons as triangles.
        for (int s = 1; s + 1 < sides; s += 2)
        {
            bool last = s + 2 > sides - 1 && sides % 2 == 1;
            var corners = last ? new[] { 0, s, s + 1 } : new[] { 0, s, s + 1, s + 2 };
            if (corners[^1] == sides) corners = corners[..^1];
            Add(corners.Select(P).ToArray(), up ? Vector3.UnitY : -Vector3.UnitY, color, corners.Select(U).ToArray());
        }
        return this;
    }

    /// <summary>A flat shape (like a star) with some thickness, standing up and facing -z. The outline goes around its middle.</summary>
    public Model3D Slab(Vector3 at, Vector2[] outline, float thick, uint? color = null, uint? edge = null, float bulge = 0)
    {
        float r = outline.Max(o => Math.Max(Math.Abs(o.X), Math.Abs(o.Y)));
        Vector2 U(Vector2 o) => new(0.5f + o.X / r / 2, 0.5f - o.Y / r / 2);
        for (int i = 0; i < outline.Length; i++)
        {
            var a = outline[i]; var b = outline[(i + 1) % outline.Length];
            foreach (int z in new[] { -1, 1 })
                Add(new[] { at + new Vector3(0, 0, z * (thick / 2 + bulge)), at + new Vector3(a, z * thick / 2), at + new Vector3(b, z * thick / 2) }, new(0, 0, z), color,
                    new[] { new Vector2(0.5f, 0.5f), U(a), U(b) });
            if (thick > 0)
                Add(new[] { at + new Vector3(a, -thick / 2), at + new Vector3(b, -thick / 2), at + new Vector3(b, thick / 2), at + new Vector3(a, thick / 2) }, Outward(a, b), edge ?? color);
        }
        return this;
    }

    static Vector3 Outward(Vector2 a, Vector2 b)
    {
        var d = b - a;
        // Outlines go clockwise as seen from the front, starting at the top.
        return new Vector3(-d.Y, d.X, 0);
    }
}

/// <summary>The models that come with NitroBlocks.</summary>
public static class Models3D
{
    static readonly List<Model3D> All = Make();
    public static IReadOnlyList<string> Names { get; } = All.Select(m => m.Name).ToList();
    public static Model3D? Find(string name) => All.FirstOrDefault(m => m.Name == name);

    /// <summary>The round shadow under things with gravity.</summary>
    public static readonly Model3D Shadow = MakeShadow();

    static Model3D MakeShadow()
    {
        var m = new Model3D { Name = "shadow", Color = 0 };
        m.Disc(Vector3.Zero, 1, 10, true, 0x000000);
        return m;
    }

    static (float, float)[] Arc(float r, int steps) => Enumerable.Range(0, steps + 1).Select(i =>
    {
        double a = i * Math.PI / steps;
        return (i == 0 || i == steps ? 0f : (float)Math.Sin(a) * r, -(float)Math.Cos(a) * r);
    }).ToArray();

    static Vector2[] Around(int n, Func<double, double> radius) => Enumerable.Range(0, n).Select(i =>
    {
        double a = i * 2 * Math.PI / n, r = radius(a);
        return new Vector2((float)(Math.Sin(a) * r), (float)(Math.Cos(a) * r));
    }).ToArray();

    static List<Model3D> Make()
    {
        Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);
        var all = new List<Model3D>();
        Model3D New(string name, uint color, SolidShape solid = SolidShape.Box)
        {
            var m = new Model3D { Name = name, Color = color, Solid = solid };
            all.Add(m);
            return m;
        }

        New("cube", 0xF2A33A).Box(V(0, 0, 0), V(20, 20, 20));
        New("ball", 0xE8483C, SolidShape.Round).Spin(V(0, 0, 0), Arc(10, 6), 10, true);
        New("cylinder", 0x4C9BE8, SolidShape.Round).Spin(V(0, 0, 0), new[] { (10f, -10f), (10f, 10f) }, 12, true).Disc(V(0, 10, 0), 10, 12, true).Disc(V(0, -10, 0), 10, 12, false);
        New("cone", 0x58B868, SolidShape.Round).Spin(V(0, 0, 0), new[] { (10f, -10f), (0f, 10f) }, 12, false).Disc(V(0, -10, 0), 10, 12, false);
        {
            var m = New("pyramid", 0xE8C860);
            var b = new[] { V(-10, -10, 10), V(10, -10, 10), V(10, -10, -10), V(-10, -10, -10) };
            for (int i = 0; i < 4; i++) m.Add(new[] { b[i], b[(i + 1) % 4], V(0, 10, 0) }, b[i] + b[(i + 1) % 4] + V(0, 30, 0));
            m.Add(b, V(0, -1, 0));
        }
        {
            // Rises towards the front (-z), the way it looks when its direction is 0.
            var m = New("ramp", 0xB8A890, SolidShape.Ramp);
            Vector3 a = V(-10, -10, 10), b = V(10, -10, 10), c = V(10, 10, -10), d = V(-10, 10, -10), e = V(10, -10, -10), f = V(-10, -10, -10);
            m.Add(new[] { a, b, c, d }, V(0, 1, 1));
            m.Add(new[] { e, f, d, c }, V(0, 0, -1));
            m.Add(new[] { f, e, b, a }, V(0, -1, 0));
            m.Add(new[] { b, e, c }, V(1, 0, 0), uv: new Vector2[] { new(0, 1), new(1, 1), new(1, 0) });
            m.Add(new[] { a, f, d }, V(-1, 0, 0), uv: new Vector2[] { new(0, 1), new(1, 1), new(1, 0) });
        }
        {
            // Split in 16, so light and fog change smoothly across it.
            var m = New("ground", 0x6CBF50);
            const int n = 4;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    float x0 = -200 + x * 400f / n, x1 = x0 + 400f / n, z0 = -200 + z * 400f / n, z1 = z0 + 400f / n;
                    float u0 = (float)x / n, u1 = (x + 1f) / n, v0 = (float)z / n, v1 = (z + 1f) / n;
                    m.Add(new[] { V(x0, 0, z1), V(x1, 0, z1), V(x1, 0, z0), V(x0, 0, z0) }, V(0, 1, 0), uv: new Vector2[] { new(u0, v1), new(u1, v1), new(u1, v0), new(u0, v0) });
                }
        }
        {
            var m = New("donut", 0xE88AB8, SolidShape.Round);
            const int big = 12, small = 6;
            (Vector3 P, Vector3 N) At(int i, int j)
            {
                double a = i * 2 * Math.PI / big, b = j * 2 * Math.PI / small;
                var n = V(Math.Sin(a) * Math.Cos(b), Math.Sin(b), Math.Cos(a) * Math.Cos(b));
                return (V(Math.Sin(a) * 8, 0, Math.Cos(a) * 8) + n * 3.5f, n);
            }
            for (int i = 0; i < big; i++)
                for (int j = 0; j < small; j++)
                {
                    var c = new[] { At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j + 1) };
                    m.Add(c.Select(x => x.P).ToArray(), c.Aggregate(Vector3.Zero, (s, x) => s + x.N), uv: new Vector2[] { new(i * 4f / big, j / (float)small), new((i + 1) * 4f / big, j / (float)small), new((i + 1) * 4f / big, (j + 1f) / small), new(i * 4f / big, (j + 1f) / small) },
                        normals: c.Select(x => x.N).ToArray());
                }
        }

        New("coin", 0xFFD030, SolidShape.Round).Slab(V(0, 0, 0), Around(10, _ => 7), 2, null, 0xD89010);
        New("star", 0xFFD93C, SolidShape.Round).Slab(V(0, 0, 0), Around(10, a => (int)Math.Round(a / Math.PI * 5) % 2 == 0 ? 10 : 4.6), 2.5f, bulge: 2);
        New("heart", 0xF04060, SolidShape.Round).Slab(V(0, 0, 0),
            new (double X, double Y)[] { (0, 4.5), (2.5, 7.5), (6, 8), (9, 5), (8.6, 0.5), (5, -4.5), (0, -9), (-5, -4.5), (-8.6, 0.5), (-9, 5), (-6, 8), (-2.5, 7.5) }
                .Select(p => new Vector2((float)p.X, (float)p.Y)).ToArray(), 3, bulge: 2);
        New("gem", 0x48D8E8, SolidShape.Round).Spin(V(0, 0, 0), new[] { (0f, -10f), (7f, 3f), (4f, 7f) }, 6, false).Disc(V(0, 7, 0), 4, 6, true);

        New("tree", 0x3FA04A, SolidShape.Round)
            .Spin(V(0, 8, 0), new[] { (13f, 0f), (0f, 22f) }, 8, false).Disc(V(0, 8, 0), 13, 8, false)
            .Spin(V(0, 20, 0), new[] { (9.5f, 0f), (0f, 20f) }, 8, false)
            .Spin(V(0, 0, 0), new[] { (3f, 0f), (3f, 8f) }, 6, false, 0x8A5A34);
        New("bush", 0x58B048, SolidShape.Round).Spin(V(0, 0, 0), new[] { (8f, 0f), (11f, 5f), (8f, 11f), (0f, 14f) }, 8, false);
        {
            var m = New("rock", 0x9A9AA6, SolidShape.Round);
            m.Spin(V(0, 0, 0), new[] { (9f, 0f), (11f, 5f), (7f, 11f), (0f, 13f) }, 7, false, squash: V(1.15, 1, 0.9));
            // A few bumps make it less perfect. The same corner always moves the same way.
            for (int i = 0; i < m.Faces.Count; i++)
            {
                var f = m.Faces[i];
                var p = f.P.Select(q => { double s = Math.Sin(q.X * 12.9 + q.Y * 78.2 + q.Z * 37.7) * 1.3; return q.Y < 0.01f ? q : q + V(s, s * 0.6, -s); }).ToArray();
                var n = Vector3.Normalize(Vector3.Cross(p[1] - p[0], p[2] - p[0]));
                m.Faces[i] = f with { P = p, N = p.Select(_ => n).ToArray() };
            }
        }
        {
            var m = New("house", 0xF0E0C0);
            m.Box(V(0, 13, 0), V(44, 26, 36));
            Vector3 a = V(-25, 25, 21), b = V(25, 25, 21), c = V(25, 25, -21), d = V(-25, 25, -21), e = V(-25, 43, 0), f = V(25, 43, 0);
            const uint roof = 0xC84838;
            m.Add(new[] { a, b, f, e }, V(0, 1, 1), roof);
            m.Add(new[] { c, d, e, f }, V(0, 1, -1), roof);
            m.Add(new[] { b, c, f }, V(1, 0, 0), 0xE0CCA0);
            m.Add(new[] { d, a, e }, V(-1, 0, 0), 0xE0CCA0);
            m.Add(new[] { a, d, c, b }, V(0, -1, 0), 0xA03828);
            foreach (int z in new[] { -1, 1 })
            {
                var n = V(0, 0, z);
                if (z < 0) m.Add(new[] { V(-5, 0, -18.4), V(5, 0, -18.4), V(5, 15, -18.4), V(-5, 15, -18.4) }, n, 0x8A5030);
                foreach (int x in new[] { -14, 14 }) m.Add(new[] { V(x - 4.5, 10, z * 18.4), V(x + 4.5, 10, z * 18.4), V(x + 4.5, 19, z * 18.4), V(x - 4.5, 19, z * 18.4) }, n, 0x70B8E8);
            }
        }
        {
            var m = New("car", 0xE04838);
            m.Box(V(0, 7, 0), V(18, 7, 38));
            // Cabin, narrower at the top.
            Vector3 P(int x, int y, int z) => V(x * (y > 0 ? 6.5 : 8), y > 0 ? 17 : 10.5, z > 0 ? (y > 0 ? 9 : 13) : (y > 0 ? -5 : -9));
            m.Add(new[] { P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1) }, V(0, 1, 0));
            foreach (int s in new[] { -1, 1 })
            {
                m.Add(new[] { P(-1, 0, s), P(1, 0, s), P(1, 1, s), P(-1, 1, s) }, V(0, 0, s), 0xA8D8F0);
                m.Add(new[] { P(s, 0, 1), P(s, 0, -1), P(s, 1, -1), P(s, 1, 1) }, V(s, 0, 0), 0xA8D8F0);
            }
            foreach (int x in new[] { -1, 1 })
            {
                foreach (int z in new[] { -12, 12 }) m.Box(V(x * 9, 4, z), V(3, 8, 8), 0x282830);
                m.Add(new[] { V(x * 6 - 2, 6, -19.3), V(x * 6 + 2, 6, -19.3), V(x * 6 + 2, 9, -19.3), V(x * 6 - 2, 9, -19.3) }, V(0, 0, -1), 0xFFF4B0);
                m.Add(new[] { V(x * 6 - 2, 6, 19.3), V(x * 6 + 2, 6, 19.3), V(x * 6 + 2, 9, 19.3), V(x * 6 - 2, 9, 19.3) }, V(0, 0, 1), 0x901010);
            }
        }
        {
            var m = New("spaceship", 0xD8DCE8);
            Vector3 nose = V(0, 0, -22), top = V(0, 6, 8), bottom = V(0, -4, 10), l = V(-6, 0, 12), r = V(6, 0, 12);
            m.Add(new[] { nose, l, top }, V(-1, 1, 0));
            m.Add(new[] { nose, top, r }, V(1, 1, 0));
            m.Add(new[] { nose, r, bottom }, V(1, -1, 0));
            m.Add(new[] { nose, bottom, l }, V(-1, -1, 0));
            m.Add(new[] { l, bottom, r, top }, V(0, 0, 1), 0xFF8030);
            foreach (int s in new[] { -1, 1 })
            {
                Vector3 a = V(s * 3, 0, -4), b = V(s * 20, -1, 14), c = V(s * 5, 0, 11);
                m.Add(new[] { a + V(0, 1, 0), b, c + V(0, 1, 0) }, V(0, 1, 0), 0x4868D8);
                m.Add(new[] { a - V(0, 1, 0), b, c - V(0, 1, 0) }, V(0, -1, 0), 0x3850A8);
                m.Add(new[] { c + V(0, 1, 0), b, c - V(0, 1, 0) }, V(0, 0, 1), 0x3850A8);
            }
            m.Add(new[] { V(-1.8, 2.6, -8), V(1.8, 2.6, -8), V(0, 7, 4) }, V(0, 1, -1), 0x50C8F0);
        }
        {
            var m = New("robot", 0x58A8E0);
            m.Box(V(0, 12.5, 0), V(11, 10, 7));                       // body
            m.Box(V(0, 22, 0), V(13, 9, 10), 0xF0F2F8);               // head
            m.Box(V(0, 22, -5.2), V(10, 5.5, 0.8), 0x20283C);         // face
            foreach (int s in new[] { -1, 1 })
            {
                m.Box(V(s * 2.4, 22.3, -5.8), V(1.7, 2.6, 0.6), 0x60F0E0);  // eyes
                m.Box(V(s * 7.2, 12.5, 0), V(3, 9, 4), 0xF0F2F8);           // arms
                m.Box(V(s * 2.9, 4, -0.5), V(4.2, 8, 6), 0x3A4468);         // legs
            }
            m.Box(V(0, 28, 0), V(1.2, 3, 1.2), 0x3A4468);
            m.Box(V(0, 30.2, 0), V(2.8, 2.4, 2.8), 0xF05048);         // light on top
        }
        {
            var m = New("flag", 0xF04848, SolidShape.Round);
            m.Spin(V(0, 0, 0), new[] { (1.2f, 0f), (1.2f, 48f) }, 6, true, 0xE8E8F0);
            m.Spin(V(0, 50, 0), Arc(2.4f, 4), 6, true, 0xFFD040);
            foreach (int z in new[] { -1, 1 }) m.Add(new[] { V(1, 31, z * 0.4), V(1, 47, z * 0.4), V(22, 39, z * 0.4) }, V(0, 0, z));
        }
        return all;
    }
}
