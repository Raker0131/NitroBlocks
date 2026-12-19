using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Serialization;
using NitroBlocks.Converters;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Game;

/// <summary>A 3D model someone uploaded, as it's kept in the project (already small enough for the DS).</summary>
public sealed class GameModel
{
    public string Name { get; set; } = "";
    public byte[] Data { get; set; } = Array.Empty<byte>();
    /// <summary>How big it was before converting, for showing.</summary>
    public int SourceTriangles { get; set; }
    /// <summary>The section it's in, like <see cref="Backdrop.Section"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Section { get; set; }
    public GameModel InSection(string? section) => new() { Name = Name, Data = Data, SourceTriangles = SourceTriangles, Section = section, _model = _model, _bytes = _bytes };

    Model3D? _model;
    [JsonIgnore] public Model3D Model => _model ??= ModelFile.Read(Data, Name);
    int _bytes;
    /// <summary>What it takes in the game: its polygons, its pictures and the shape others bump into.</summary>
    [JsonIgnore] public int GameBytes => _bytes > 0 ? _bytes : _bytes = BytesOf(Model);

    public static int BytesOf(Model3D m)
    {
        var pack = new TexturePack();
        return m.DrawingList(out _, i => pack.Add(m.Textures[i]), out _).Length + pack.Pixels.Count + pack.Colors.Count + (m.Solid == SolidShape.Exact ? CollisionMesh.Build(m).Length * 4 : 0) +
            (m.Rig?.Animations.Sum(a => a.Length * m.UsedBones.Length * 24) ?? 0);
    }

    public static GameModel From(Model3D m, string name, int triangles) => new() { Name = name, Data = ModelFile.Write(m), SourceTriangles = triangles };
}

static class ModelFile
{
    const int Version = 2; // 2: characters, with bones and animations

    public static byte[] Write(Model3D m)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(new DeflateStream(ms, CompressionLevel.Optimal)))
        {
            w.Write(Version);
            w.Write(m.Color); w.Write((int)m.Solid); w.Write(m.BothSides);
            w.Write(m.Textures.Count);
            foreach (var t in m.Textures) { var png = GameProject.ToPng(t); w.Write(png.Length); w.Write(png); }
            w.Write(m.Faces.Count);
            foreach (var f in m.Faces)
            {
                w.Write((byte)f.P.Length);
                w.Write(f.Tex);
                w.Write(f.Color.HasValue); w.Write(f.Color ?? 0);
                for (int i = 0; i < f.P.Length; i++)
                {
                    w.Write(f.P[i].X); w.Write(f.P[i].Y); w.Write(f.P[i].Z);
                    w.Write(f.N[i].X); w.Write(f.N[i].Y); w.Write(f.N[i].Z);
                    w.Write(f.T[i].X); w.Write(f.T[i].Y);
                }
            }
            w.Write(m.Rig != null);
            if (m.Rig != null)
            {
                m.Rig.Write(w);
                foreach (var f in m.Faces) for (int i = 0; i < f.P.Length; i++) w.Write((short)(f.B?[i] ?? -1));
            }
        }
        return ms.ToArray();
    }

    public static Model3D Read(byte[] data, string name)
    {
        try
        {
            using var r = new BinaryReader(new DeflateStream(new MemoryStream(data), CompressionMode.Decompress));
            int version = r.ReadInt32();
            if (version is < 1 or > Version) throw new InvalidDataException("newer version");
            var m = new Model3D { Name = name, Color = r.ReadUInt32(), Solid = (SolidShape)Math.Clamp(r.ReadInt32(), 0, 3), BothSides = r.ReadBoolean() };
            int textures = r.ReadInt32();
            if (textures is < 0 or > 1000) throw new InvalidDataException("textures");
            for (int i = 0; i < textures; i++) m.Textures.Add(ModelConverter.Small(ImageLoader.Load(r.ReadBytes(r.ReadInt32()))[0].Image, 128));
            int faces = r.ReadInt32();
            if (faces is < 1 or > 4000) throw new InvalidDataException("polygons");
            for (int i = 0; i < faces; i++)
            {
                int n = r.ReadByte(), tex = r.ReadInt32();
                bool has = r.ReadBoolean();
                uint color = r.ReadUInt32();
                if (n is < 3 or > 4 || tex >= textures) throw new InvalidDataException("polygon");
                var p = new Vector3[n]; var nn = new Vector3[n]; var t = new Vector2[n];
                for (int k = 0; k < n; k++)
                {
                    p[k] = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    nn[k] = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    t[k] = new(r.ReadSingle(), r.ReadSingle());
                    if (!float.IsFinite(p[k].LengthSquared())) throw new InvalidDataException("position");
                }
                m.Faces.Add(new(p, nn, t, has ? color : null, tex));
            }
            if (version >= 2 && r.ReadBoolean())
            {
                m.Rig = Rig.Read(r);
                for (int i = 0; i < m.Faces.Count; i++)
                {
                    var f = m.Faces[i];
                    var b = new int[f.P.Length];
                    for (int k = 0; k < b.Length; k++) { b[k] = r.ReadInt16(); if (b[k] >= m.Rig.Bones.Count) throw new InvalidDataException("bone"); }
                    m.Faces[i] = f with { B = b };
                }
            }
            return m;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException or NotSupportedException)
        { throw new InvalidDataException($"The 3D model \"{name}\" in this game is damaged ({e.Message})."); }
    }
}

/// <summary>Collects pictures for 3D models in the DS's texture memory: 128 KB of pixels and 32 KB of colors.</summary>
public sealed class TexturePack
{
    public const int PixelLimit = 128 * 1024, ColorLimit = 32 * 1024;

    /// <summary>What the 3D chip needs to know about a picture.</summary>
    public readonly record struct Texture(uint Param, uint Palette, int Width, int Height);

    public readonly List<byte> Pixels = new();
    public readonly List<byte> Colors = new();
    readonly Dictionary<Img, Texture> _done = new();

    public TexturePack(ushort[]? first = null) { if (first != null) AddColors(first); }

    uint AddColors(IEnumerable<ushort> colors)
    {
        while (Colors.Count % 16 != 0) Colors.Add(0);
        uint at = (uint)Colors.Count / 16;
        foreach (var c in colors) { Colors.Add((byte)c); Colors.Add((byte)(c >> 8)); }
        return at;
    }

    static uint Log(int n) => (uint)BitOperations.Log2((uint)n) - 3;

    /// <summary>Adds pixels that use a palette that's already there (one byte each).</summary>
    public Texture AddPixels(byte[] pixels, int w, int h, uint palette)
    {
        uint at = (uint)Pixels.Count / 8;
        Pixels.AddRange(pixels);
        return new(at | 0x30000u | Log(w) << 20 | Log(h) << 23 | 4u << 26 | 1u << 29 | 1u << 30, palette, w, h);
    }

    /// <summary>Adds a picture with its own colors: 16 if that's enough (half the memory), otherwise up to 256.</summary>
    public Texture Add(Img img)
    {
        if (_done.TryGetValue(img, out var t)) return t;
        int colors = img.Pixels.Where(Quantizer.Opaque).Select(Quantizer.To555).Distinct().Count();
        bool few = colors <= 15;
        var pal = new ushort[] { 0 }.Concat(Quantizer.BuildPalette(new[] { img }, few ? 15 : 255)).ToArray();
        var map = pal.Length > 1 ? Quantizer.Map(img, pal, colors > 255, true, 1) : new byte[img.Pixels.Length];
        uint p = AddColors(pal.Concat(new ushort[256]).Take(few ? 16 : Math.Max(16, (pal.Length + 15) / 16 * 16)));
        if (!few) return _done[img] = AddPixels(map, img.Width, img.Height, p);
        uint at = (uint)Pixels.Count / 8;
        for (int i = 0; i < map.Length; i += 2) Pixels.Add((byte)(map[i] | map[i + 1] << 4));
        return _done[img] = new(at | 0x30000u | Log(img.Width) << 20 | Log(img.Height) << 23 | 3u << 26 | 1u << 29 | 1u << 30, p, img.Width, img.Height);
    }
}

/// <summary>The exact shape of a model for things to walk on, sorted into 16 × 16 squares so the game only looks nearby.</summary>
public static class CollisionMesh
{
    public const int Cells = 16, TriWords = 16;
    const float Margin = 10;

    /// <summary>
    /// Words: least x, least z, square width, square length, where the triangles start, then 257 starts, the triangle numbers, and 16 words per triangle.
    /// Positions are measured from the model's middle.
    /// </summary>
    public static int[] Build(Model3D m)
    {
        static int F(double v) => (int)Math.Clamp(Math.Round(v * 4096), int.MinValue, int.MaxValue);
        var mid = m.Middle;
        float hx = Math.Max(1, m.HalfX), hz = Math.Max(1, m.HalfZ);
        var tris = new List<int>();
        var cells = Enumerable.Range(0, Cells * Cells).Select(_ => new List<int>()).ToArray();
        void Tri(Vector3 a, Vector3 b, Vector3 c)
        {
            // The game sees z the other way round (away from you), and everything from the middle.
            a -= mid; b -= mid; c -= mid;
            a.Z = -a.Z; b.Z = -b.Z; c.Z = -c.Z;
            (b, c) = (c, b);
            var n = Vector3.Cross(b - a, c - a);
            if (n.Length() < 0.01f) return;
            n = Vector3.Normalize(n);
            int kind = n.Y > 0.5f ? 0 : n.Y < -0.5f ? 2 : 1;
            var w = new int[TriWords];
            w[13] = kind;
            // Flat coordinates to check "is this inside the triangle": x and z for floors, sideways and up for walls.
            Vector2 side = kind == 1 ? Vector2.Normalize(new Vector2(-n.Z, n.X)) : default;
            Vector2 P(Vector3 p) => kind == 1 ? new(p.X * side.X + p.Z * side.Y, p.Y) : new(p.X, p.Z);
            var q = new[] { P(a), P(b), P(c) };
            float area = (q[1].X - q[0].X) * (q[2].Y - q[0].Y) - (q[1].Y - q[0].Y) * (q[2].X - q[0].X);
            if (Math.Abs(area) < 0.01f) return;
            for (int i = 0; i < 3; i++)
            {
                var e = q[(i + 1) % 3] - q[i];
                if (e.Length() < 1e-4f) return;
                var inward = Vector2.Normalize(new Vector2(-e.Y, e.X)) * Math.Sign(area);
                w[4 + i * 3] = F(inward.X); w[5 + i * 3] = F(inward.Y); w[6 + i * 3] = F(-Vector2.Dot(inward, q[i]));
            }
            if (kind == 1)
            {
                w[0] = F(n.X); w[1] = F(n.Y); w[2] = F(n.Z); w[3] = F(-Vector3.Dot(n, a));
                w[14] = F(side.X); w[15] = F(side.Y);
            }
            else
            {
                // Height at (x, z) = w0·x + w1·z + w2
                w[0] = F(-n.X / n.Y); w[1] = F(-n.Z / n.Y); w[2] = F(Vector3.Dot(n, a) / n.Y);
            }
            int number = tris.Count / TriWords;
            tris.AddRange(w);
            var lo = Vector3.Min(a, Vector3.Min(b, c)); var hi = Vector3.Max(a, Vector3.Max(b, c));
            float margin = kind == 0 ? 0.5f : Margin;
            int C(float v, float half) => Math.Clamp((int)Math.Floor((v + half) / (2 * half) * Cells), 0, Cells - 1);
            for (int z = C(lo.Z - margin, hz); z <= C(hi.Z + margin, hz); z++)
                for (int x = C(lo.X - margin, hx); x <= C(hi.X + margin, hx); x++) cells[z * Cells + x].Add(number);
        }
        foreach (var f in m.Faces)
        {
            void Both(int a, int b, int c)
            {
                Tri(f.P[a], f.P[b], f.P[c]);
                if (m.BothSides) Tri(f.P[a], f.P[c], f.P[b]);
            }
            Both(0, 1, 2);
            if (f.P.Length == 4) Both(0, 2, 3);
        }
        var o = new List<int> { F(-hx), F(-hz), F(2 * hx / Cells), F(2 * hz / Cells), 0 };
        int at = 0;
        foreach (var c in cells) { o.Add(at); at += c.Count; }
        o.Add(at);
        foreach (var c in cells) o.AddRange(c);
        o[4] = o.Count;
        o.AddRange(tris);
        return o.ToArray();
    }
}

/// <summary>Draws one model with the emulator's own 3D chip, so previews look exactly like the DS.</summary>
public sealed class ModelRenderer
{
    readonly Vram _vram = new();
    readonly Gpu3D _gpu;
    readonly uint[] _list;
    readonly double _scale;
    readonly Model3D _m;

    public ModelRenderer(Model3D m, bool unlimited = false)
    {
        _m = m;
        _gpu = new Gpu3D(_vram) { Control = 0x19 };
        if (unlimited) _gpu.NoLimits = true;
        var pack = new TexturePack();
        var bytes = m.DrawingList(out _scale, i => pack.Add(m.Textures[i]), out _);
        // A preview may have more pictures than fit; the rest shows garbage-free black.
        for (int i = 0; i < Math.Min(pack.Pixels.Count, TexturePack.PixelLimit * 4); i++) _vram.Banks[i >> 17][i & 0x1FFFF] = pack.Pixels[i];
        for (int i = 0; i < Math.Min(pack.Colors.Count, 0x10000); i++) _vram.Banks[4][i] = pack.Colors[i];
        for (int b = 0; b < 4; b++) _vram.SetCnt(b, (byte)(0x83 | b << 3));
        _vram.SetCnt(4, 0x83);
        _list = new uint[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, _list, 0, bytes.Length);
        _gpu.WriteReg(0x354, 0x7FFF);
    }

    /// <summary>A 256 × 192 picture. <paramref name="turn"/> and <paramref name="tilt"/> are in degrees; what's not covered is see-through.</summary>
    /// <param name="pose">How the model itself is rotated, see <see cref="Pose"/>.</param>
    /// <param name="skin">For characters: how each bone moves its corners (see <see cref="Rig.Skin"/>); null stands still.</param>
    public Img Draw(double turn, double tilt, double zoom = 1, double[]? pose = null, System.Numerics.Matrix4x4[]? skin = null)
    {
        void P(int cmd, params double[] v) { if (v.Length == 0) _gpu.WritePort((uint)(0x400 + cmd * 4), 0); foreach (var x in v) _gpu.WritePort((uint)(0x400 + cmd * 4), (uint)(int)Math.Round(x * 4096)); }
        void Raw(int cmd, uint v) => _gpu.WritePort((uint)(0x400 + cmd * 4), v);
        double r = Math.Max(0.01, _m.Radius), cot = 1 / Math.Tan(20 * Math.PI / 180), dist = 1 / Math.Sin(20 * Math.PI / 180) * 1.02 / zoom, near = 0.2, far = 20;
        double a = turn * Math.PI / 180, t = tilt * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a), ct = Math.Cos(t), st = Math.Sin(t);
        Raw(0x60, 0xBFFF0000);
        Raw(0x10, 0);
        P(0x16, cot * 0.75, 0, 0, 0, 0, cot, 0, 0, 0, 0, -(far + near) / (far - near), -1, 0, 0, -2 * far * near / (far - near), 0);
        Raw(0x10, 2);
        P(0x15);
        static uint Ten(double v) => (uint)((int)(v * 511) & 1023);
        Raw(0x32, Ten(-0.45) | Ten(-0.65) << 10 | Ten(-0.6) << 20);
        Raw(0x33, 0x7FFF);
        P(0x1C, 0, 0, -dist);
        P(0x1A, 1, 0, 0, 0, ct, st, 0, -st, ct);
        P(0x1A, ca, 0, -sa, 0, 1, 0, sa, 0, ca);
        if (pose != null) P(0x1A, pose);
        double k = _scale / r;
        P(0x1B, k, k, k);
        // Characters: a matrix for every bone in the 3D chip's memory, the same way the game does it (engine3d.nc, bones3).
        var used = _m.UsedBones;
        if (used.Length > 0)
        {
            Raw(0x13, Rig.PlainSlot);
            var list = _m.ListSpace;
            System.Numerics.Matrix4x4.Invert(list, out var back);
            for (int b = 0; b < used.Length; b++)
            {
                Raw(0x11, 0);
                if (skin != null && used[b] < skin.Length)
                {
                    var m = back * skin[used[b]] * list;
                    P(0x19, m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43);
                }
                Raw(0x13, (uint)(Rig.FirstSlot + b));
                Raw(0x12, 1);
            }
        }
        int c = Quantizer.To555(0xFF000000 | _m.Color);
        int Shade(int s) => ((((c >> s) & 31) * 13) >> 5) << s;
        Raw(0x2A, 0);
        Raw(0x30, (uint)(c | (Shade(0) | Shade(5) | Shade(10)) << 16));
        Raw(0x31, 0);
        Raw(0x29, (_m.BothSides ? 0xC0u : 0x80u) | 0x1F1001);
        foreach (var w in _list) _gpu.WriteFifo(w);
        Raw(0x50, 2);
        _gpu.VBlank();
        _gpu.Draw();
        var line = new int[256];
        var o = new uint[256 * 192];
        for (int y = 0; y < 192; y++)
        {
            _gpu.CopyLine(y, 0, line);
            for (int x = 0; x < 256; x++) if (line[x] >= 0) o[y * 256 + x] = NPalette.FromBgr555((ushort)(line[x] & 0x7FFF));
        }
        return new Img(256, 192, o);
    }

    /// <summary>A rotation around X, Y and Z in degrees, worked out like in the game (the same as in engine3d.nc): three rows, for the model's right, up and back.</summary>
    public static double[] Pose(double x, double y, double z)
    {
        (double S, double C) At(double d) => (Math.Sin(d * Math.PI / 180), Math.Cos(d * Math.PI / 180));
        var (sd, cd) = At(y); var (st, ct) = At(x); var (sr, cr) = At(z);
        double y0 = -sd * st, y2 = cd * st;
        return new[] { cd * cr - y0 * sr, -ct * sr, sd * cr - y2 * sr, cd * sr + y0 * cr, ct * cr, sd * sr + y2 * cr, -sd * ct, -st, cd * ct };
    }

    /// <summary>Where a point is in the picture <see cref="Draw"/> makes, and how far it is from the camera. 1 is as far as the model's furthest corner is from its middle.</summary>
    public static (double X, double Y, double Far) Project(double x, double y, double z, double turn, double tilt, double zoom, double[]? pose = null)
    {
        if (pose != null) (x, y, z) = (x * pose[0] + y * pose[3] + z * pose[6], x * pose[1] + y * pose[4] + z * pose[7], x * pose[2] + y * pose[5] + z * pose[8]);
        double a = turn * Math.PI / 180, t = tilt * Math.PI / 180, ca = Math.Cos(a), sa = Math.Sin(a), ct = Math.Cos(t), st = Math.Sin(t);
        (x, z) = (x * ca + z * sa, z * ca - x * sa);
        (y, z) = (y * ct - z * st, y * st + z * ct);
        double far = 1 / Math.Sin(20 * Math.PI / 180) * 1.02 / zoom - z, cot = 1 / Math.Tan(20 * Math.PI / 180);
        return (128 + 96 * cot * x / far, 96 - 96 * cot * y / far, far);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model3D, Img> Icons = new();

    /// <summary>A small picture of a model for lists.</summary>
    public static Img Icon(Model3D m) => Icons.GetValue(m, x => ImageLoader.Crop(new ModelRenderer(x).Draw(150, 20), 32, 0, 192, 192));
}
