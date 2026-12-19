using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NitroBlocks.Nds;
using NitroBlocks.Game;

namespace NitroBlocks.Converters;

/// <summary>What a surface looks like: a color (0xRRGGBB), maybe with a picture on it.</summary>
public sealed class SourceMaterial
{
    public string Name = "";
    public uint Color = 0xFFFFFF;
    public Img? Image;
}

/// <summary>A 3D model as it comes out of a file: triangles only, not yet made small enough for the DS.</summary>
public sealed class SourceModel
{
    public struct Tri
    {
        public int A, B, C;             // corners: numbers in Positions
        public Vector2 Ta, Tb, Tc;      // places in the picture; v goes down
        public int Material;
    }

    public List<Vector3> Positions = new();
    /// <summary>Characters: the bone each position follows (-1: none), and the skeleton with its animations.</summary>
    public List<int>? Bones;
    public Rig? Rig;
    public List<Tri> Tris = new();
    public List<SourceMaterial> Materials = new();
    public List<string> Warnings = new();
    /// <summary>The file's "up" is z (usual for STL) instead of y.</summary>
    public bool ZUp;

    /// <summary>Joins corners that are at the same place, and drops triangles without any area.</summary>
    public SourceModel Clean()
    {
        var bad = Positions.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z));
        if (bad) throw new InvalidDataException("This model has positions that aren't numbers, so it's damaged.");
        if (Tris.Count == 0) throw new InvalidDataException("There are no polygons in this file.");
        var min = Tris.SelectMany(t => new[] { t.A, t.B, t.C }).Select(i => Positions[i]).Aggregate(Vector3.Min);
        var max = Tris.SelectMany(t => new[] { t.A, t.B, t.C }).Select(i => Positions[i]).Aggregate(Vector3.Max);
        float size = Math.Max(max.X - min.X, Math.Max(max.Y - min.Y, max.Z - min.Z));
        if (size <= 0) throw new InvalidDataException("This model has no size.");
        float grid = size / 50000;
        var at = new Dictionary<(int, int, int), int>();
        var places = new List<Vector3>();
        var bones = Bones == null ? null : new List<int>();
        var to = new int[Positions.Count];
        Array.Fill(to, -1);
        int Join(int i)
        {
            if (to[i] >= 0) return to[i];
            var p = (Positions[i] - min) / grid;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (Bones != null) key = (key.Item1, key.Item2, key.Item3 * 1031 + Bones[i]); // the same place on two bones stays two corners
            if (!at.TryGetValue(key, out int n)) { at[key] = n = places.Count; places.Add(Positions[i]); bones?.Add(Bones![i]); }
            return to[i] = n;
        }
        var tris = new List<Tri>(Tris.Count);
        foreach (var t in Tris)
        {
            var n = t;
            n.A = Join(t.A); n.B = Join(t.B); n.C = Join(t.C);
            // Places in a picture that isn't there would only be in the way when the model gets smaller.
            if (Materials[t.Material].Image == null) n.Ta = n.Tb = n.Tc = default;
            if (n.A != n.B && n.B != n.C && n.A != n.C) tris.Add(n);
        }
        if (tris.Count == 0) throw new InvalidDataException("There are no polygons in this file.");
        Positions = places;
        Bones = bones;
        Tris = tris;
        if (Rig != null && Bones != null && Bones.All(b => b < 0)) { Rig = null; Bones = null; }
        return this;
    }
}

/// <summary>Reads 3D model files: FBX, OBJ (with its MTL and pictures), glTF/GLB and STL.</summary>
public static partial class ModelLoader
{
    public const string Filter = "3D models (*.fbx;*.glb;*.gltf;*.obj;*.stl)|*.fbx;*.glb;*.gltf;*.obj;*.stl|All files (*.*)|*.*";
    public static readonly string[] Extensions = { ".fbx", ".obj", ".glb", ".gltf", ".stl" };
    const int MaxTriangles = 1_000_000;

    public static SourceModel Load(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (new FileInfo(path).Length > 400L << 20) throw new InvalidDataException("This file is bigger than 400 MB. Make the model simpler in a 3D program first.");
        byte[]? Near(string name) => ReadNear(path, name);
        var data = File.ReadAllBytes(path);
        var m = ext switch
        {
            ".obj" => Obj(Encoding.UTF8.GetString(data), Near),
            ".glb" or ".gltf" => Gltf(data, Near),
            ".stl" => Stl(data),
            ".fbx" => Fbx(data, Near),
            ".blend" or ".dae" or ".3ds" or ".ply" or ".max" => throw new InvalidDataException($"NitroBlocks can't read {ext} files. Open it in a 3D program (Blender is free) and export it as .glb, .fbx or .obj."),
            _ => throw new InvalidDataException("NitroBlocks reads .fbx, .glb, .gltf, .obj and .stl models."),
        };
        return m.Clean();
    }

    /// <summary>A picture or other part that belongs to the model: next to it, or in a folder below that one.</summary>
    static byte[]? ReadNear(string model, string name)
    {
        var folder = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(model))!);
        name = name.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        var file = Path.GetFileName(name);
        // Programs like to put pictures in these folders. Downloads from Sketchfab have "source" with the model, and "textures" beside it.
        var beside = Path.GetFileName(folder).Equals("source", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(folder) is { } above ? Path.Combine(above, "textures") : null;
        foreach (var n in new[] { name, file, Path.Combine("textures", file), Path.Combine(Path.GetFileNameWithoutExtension(model) + ".fbm", file), beside == null ? file : Path.Combine(beside, file) })
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(folder, n));
                // Only files that came with the model, never ones from elsewhere on the computer.
                if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(full) != folder && Path.GetDirectoryName(full) != beside) continue;
                if (File.Exists(full)) return File.ReadAllBytes(full);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    static Img? Picture(byte[]? data, string name, SourceModel m)
    {
        if (data == null) { m.Warnings.Add($"The picture \"{name}\" wasn't found next to the model, so that part has a plain color."); return null; }
        try { return (Tga(data, name) ?? ImageLoader.Load(data)[0].Image); }
        catch (Exception) { m.Warnings.Add($"The picture \"{name}\" couldn't be read, so that part has a plain color."); return null; }
    }

    /// <summary>TGA pictures, which many games use. Null if it isn't one.</summary>
    static Img? Tga(byte[] d, string name)
    {
        if (!name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) || d.Length < 18) return null;
        int kind = d[2], w = d[12] | d[13] << 8, h = d[14] | d[15] << 8, bits = d[16], per = (bits + 7) / 8;
        bool packed = kind >= 8;
        if (kind is not (1 or 2 or 3 or 9 or 10 or 11) || w == 0 || h == 0 || bits is not (8 or 15 or 16 or 24 or 32)) return null;
        int mapFirst = d[3] | d[4] << 8, mapCount = d[1] == 1 ? d[5] | d[6] << 8 : 0, mapPer = (d[7] + 7) / 8, at = 18 + d[0], map = at;
        at += mapCount * mapPer;
        uint Color(int p, int n) => n switch
        {
            1 => 0xFF000000 | d[p] * 0x010101u,
            2 => 0xFF000000 | (uint)((d[p + 1] >> 2 & 31) * 255 / 31) << 16 | (uint)(((d[p + 1] & 3) << 3 | d[p] >> 5) * 255 / 31) << 8 | (uint)((d[p] & 31) * 255 / 31),
            3 => 0xFF000000 | (uint)(d[p + 2] << 16 | d[p + 1] << 8 | d[p]),
            _ => BitConverter.ToUInt32(d, p),
        };
        uint Dot(int p) => (kind & 7) == 1 ? Color(map + (d[p] - mapFirst) * mapPer, mapPer) : Color(p, per);
        var px = new uint[w * h];
        for (int i = 0; i < px.Length;)
        {
            int run = px.Length - i; bool same = false;
            if (packed) { same = d[at] >= 128; run = Math.Min(run, (d[at++] & 127) + 1); }
            for (int k = 0; k < run; k++, i++)
            {
                int x = i % w, y = i / w;
                if ((d[17] & 0x20) == 0) y = h - 1 - y; // most of them begin at the bottom
                if ((d[17] & 0x10) != 0) x = w - 1 - x;
                px[y * w + x] = Dot(at);
                if (!same) at += per;
            }
            if (same) at += per;
        }
        if (per == 4 && px.All(p => p >> 24 == 0)) for (int i = 0; i < px.Length; i++) px[i] |= 0xFF000000; // nobody filled in how see-through it is
        return new Img(w, h, px);
    }

    static void Limit(SourceModel m) { if (m.Tris.Count > MaxTriangles) throw new InvalidDataException("This model has more than a million triangles. Make it simpler in a 3D program first."); }

    static uint Rgb(double r, double g, double b)
    {
        static uint C(double v) => (uint)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return C(r) << 16 | C(g) << 8 | C(b);
    }

    /// <summary>For colors painted on corners: a material for each color, rounded to what the DS can show.</summary>
    sealed class Painted
    {
        readonly SourceModel _m;
        readonly Dictionary<(int, uint), int> _made = new();
        public Painted(SourceModel m) => _m = m;
        public int Of(int material, Vector3 color)
        {
            static int Step(float v) => (int)MathF.Round(Math.Clamp(v, 0, 1) * 15);
            uint c = Rgb(Step(color.X) / 15.0, Step(color.Y) / 15.0, Step(color.Z) / 15.0);
            if (_made.TryGetValue((material, c), out int i)) return i;
            var old = _m.Materials[material];
            static uint Mul(uint a, uint b, int s) => ((a >> s) & 255) * ((b >> s) & 255) / 255 << s;
            _m.Materials.Add(new SourceMaterial { Name = old.Name, Image = old.Image, Color = Mul(old.Color, c, 16) | Mul(old.Color, c, 8) | Mul(old.Color, c, 0) });
            return _made[(material, c)] = _m.Materials.Count - 1;
        }
    }

    // ================================================================ OBJ

    public static SourceModel Obj(string text, Func<string, byte[]?> near)
    {
        var m = new SourceModel();
        var uv = new List<Vector2>();
        var colors = new Dictionary<int, Vector3>();
        var named = new Dictionary<string, int>();
        var painted = new Painted(m);
        m.Materials.Add(new SourceMaterial { Name = "plain", Color = 0xC8C8C8 });
        int now = 0;
        static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        foreach (var raw in text.Replace("\\\r\n", " ").Replace("\\\n", " ").Split('\n'))
        {
            var p = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            switch (p[0])
            {
                case "v" when p.Length >= 4:
                    if (p.Length >= 7) colors[m.Positions.Count] = new Vector3(F(p[4]), F(p[5]), F(p[6]));
                    m.Positions.Add(new Vector3(F(p[1]), F(p[2]), F(p[3])));
                    break;
                case "vt" when p.Length >= 2:
                    uv.Add(new Vector2(F(p[1]), p.Length > 2 ? 1 - F(p[2]) : 0));
                    break;
                case "usemtl":
                    if (!named.TryGetValue(raw.Trim()[6..].Trim(), out now)) now = 0;
                    break;
                case "mtllib":
                {
                    var name = raw.Trim()[6..].Trim();
                    if (near(name) is { } mtl) Mtl(Encoding.UTF8.GetString(mtl), near, m, named);
                    else m.Warnings.Add($"The colors file \"{name}\" wasn't found next to the model, so it's gray.");
                    break;
                }
                case "f" when p.Length >= 4:
                {
                    var c = new (int V, Vector2 T)[p.Length - 1];
                    for (int i = 1; i < p.Length; i++)
                    {
                        var k = p[i].Split('/');
                        int.TryParse(k[0], out int v);
                        int t = 0;
                        if (k.Length > 1) int.TryParse(k[1], out t);
                        v = v < 0 ? m.Positions.Count + v : v - 1;
                        t = t < 0 ? uv.Count + t : t - 1;
                        if (v < 0 || v >= m.Positions.Count) throw new InvalidDataException("This OBJ file uses a corner that isn't in it, so it's damaged.");
                        c[i - 1] = (v, t >= 0 && t < uv.Count ? uv[t] : default);
                    }
                    int mat = now;
                    if (colors.Count > 0 && c.All(x => colors.ContainsKey(x.V)))
                    {
                        if (now == 0) m.Materials[0].Color = 0xFFFFFF;
                        mat = painted.Of(now, c.Aggregate(Vector3.Zero, (s, x) => s + colors[x.V]) / c.Length);
                    }
                    Fan(m, c, mat);
                    Limit(m);
                    break;
                }
            }
        }
        return m;
    }

    /// <summary>Cuts a polygon with any number of corners into triangles, also when it isn't convex.</summary>
    static void Fan(SourceModel m, (int V, Vector2 T)[] c, int mat)
    {
        void Out(int a, int b, int d) => m.Tris.Add(new SourceModel.Tri { A = c[a].V, B = c[b].V, C = c[d].V, Ta = c[a].T, Tb = c[b].T, Tc = c[d].T, Material = mat });
        if (c.Length == 3) { Out(0, 1, 2); return; }
        var n = Vector3.Zero;
        Vector3 P(int i) => m.Positions[c[i].V];
        for (int i = 1; i + 1 < c.Length; i++) n += Vector3.Cross(P(i) - P(0), P(i + 1) - P(0));
        var left = Enumerable.Range(0, c.Length).ToList();
        while (left.Count > 3)
        {
            int ear = -1;
            for (int i = 0; i < left.Count && ear < 0; i++)
            {
                int a = left[(i + left.Count - 1) % left.Count], b = left[i], d = left[(i + 1) % left.Count];
                if (Vector3.Dot(Vector3.Cross(P(b) - P(a), P(d) - P(b)), n) <= 0) continue;
                bool Inside(Vector3 q) => Vector3.Dot(Vector3.Cross(P(b) - P(a), q - P(a)), n) > 0 && Vector3.Dot(Vector3.Cross(P(d) - P(b), q - P(b)), n) > 0 && Vector3.Dot(Vector3.Cross(P(a) - P(d), q - P(d)), n) > 0;
                if (left.All(x => x == a || x == b || x == d || !Inside(P(x)))) ear = i;
            }
            if (ear < 0) ear = 1;
            Out(left[(ear + left.Count - 1) % left.Count], left[ear], left[(ear + 1) % left.Count]);
            left.RemoveAt(ear);
        }
        Out(left[0], left[1], left[2]);
    }

    static void Mtl(string text, Func<string, byte[]?> near, SourceModel m, Dictionary<string, int> named)
    {
        SourceMaterial? now = null;
        static double F(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) continue;
            switch (p[0].ToLowerInvariant())
            {
                case "newmtl":
                    now = new SourceMaterial { Name = line[6..].Trim(), Color = 0xC8C8C8 };
                    named[now.Name] = m.Materials.Count;
                    m.Materials.Add(now);
                    break;
                case "kd" when now != null && p.Length >= 4:
                    if (now.Image == null) now.Color = Rgb(F(p[1]), F(p[2]), F(p[3]));
                    break;
                case "map_kd" when now != null:
                {
                    // Options like "-s 1 1 1" come before the name; the name itself may have spaces.
                    var name = line[6..].Trim();
                    while (name.StartsWith('-'))
                    {
                        var q = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
                        while (q.Count > 1 && (double.TryParse(q[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _) || q[0] is "on" or "off")) q.RemoveAt(0);
                        name = string.Join(' ', q);
                    }
                    now.Image = Picture(near(name), name, m);
                    // Many programs write black or gray here when there's a picture.
                    if (now.Image != null) now.Color = 0xFFFFFF;
                    break;
                }
            }
        }
    }

    // ================================================================ STL

    public static SourceModel Stl(byte[] d)
    {
        var m = new SourceModel { ZUp = true };
        m.Materials.Add(new SourceMaterial { Name = "plain", Color = 0xC8C8C8 });
        uint count = d.Length >= 84 ? BitConverter.ToUInt32(d, 80) : 0;
        if (d.Length >= 84 && d.Length >= 84 + count * 50L && count > 0)
        {
            if (count > MaxTriangles) throw new InvalidDataException("This model has more than a million triangles. Make it simpler in a 3D program first.");
            for (int i = 0; i < count; i++)
            {
                int at = 84 + i * 50 + 12, v = m.Positions.Count;
                for (int k = 0; k < 3; k++) m.Positions.Add(new Vector3(BitConverter.ToSingle(d, at + k * 12), BitConverter.ToSingle(d, at + k * 12 + 4), BitConverter.ToSingle(d, at + k * 12 + 8)));
                m.Tris.Add(new SourceModel.Tri { A = v, B = v + 1, C = v + 2 });
            }
            return m;
        }
        foreach (var raw in Encoding.ASCII.GetString(d).Split('\n'))
        {
            var p = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 4 || p[0] != "vertex") continue;
            float F(int i) => float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            m.Positions.Add(new Vector3(F(1), F(2), F(3)));
            int n = m.Positions.Count;
            if (n % 3 == 0) { m.Tris.Add(new SourceModel.Tri { A = n - 3, B = n - 2, C = n - 1 }); Limit(m); }
        }
        return m;
    }

    // ================================================================ glTF / GLB

    public static SourceModel Gltf(byte[] d, Func<string, byte[]?> near)
    {
        byte[]? body = null;
        ReadOnlyMemory<byte> json = d;
        if (d.Length >= 20 && BitConverter.ToUInt32(d, 0) == 0x46546C67)
        {
            for (long at = 12; at + 8 <= d.Length;)
            {
                uint len = BitConverter.ToUInt32(d, (int)at), type = BitConverter.ToUInt32(d, (int)at + 4);
                if (at + 8 + len > d.Length) throw new InvalidDataException("This GLB file is cut off.");
                if (type == 0x4E4F534A) json = d.AsMemory((int)at + 8, (int)len);
                else if (type == 0x004E4942 && body == null) body = d.AsSpan((int)at + 8, (int)len).ToArray();
                at += 8 + len;
            }
        }
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new InvalidDataException("This isn't a working glTF file: " + e.Message); }
        using (doc)
        {
            try { return new GltfReader(doc.RootElement, body, near).Read(); }
            catch (Exception e) when (e is KeyNotFoundException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
            { throw new InvalidDataException("This glTF file is damaged: " + e.Message); }
        }
    }

    sealed class GltfReader
    {
        readonly JsonElement _j;
        readonly byte[]? _body;
        readonly Func<string, byte[]?> _near;
        readonly SourceModel _m = new();
        readonly Painted _painted;
        readonly Dictionary<int, byte[]> _buffers = new();

        public GltfReader(JsonElement j, byte[]? body, Func<string, byte[]?> near) { _j = j; _body = body; _near = near; _painted = new Painted(_m); }

        static JsonElement? Get(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : null;
        static int Int(JsonElement e, string name, int otherwise) => Get(e, name)?.GetInt32() ?? otherwise;
        JsonElement Item(string list, int i) => _j.GetProperty(list)[i];

        byte[] Buffer(int i)
        {
            if (_buffers.TryGetValue(i, out var b)) return b;
            var uri = Get(Item("buffers", i), "uri")?.GetString();
            b = uri == null ? _body : Uri(uri);
            return _buffers[i] = b ?? throw new InvalidDataException($"The file \"{uri}\" that belongs to this model wasn't found next to it. (A .glb file has everything inside.)");
        }

        byte[]? Uri(string uri)
        {
            if (!uri.StartsWith("data:", StringComparison.Ordinal)) return _near(System.Uri.UnescapeDataString(uri));
            return Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
        }

        /// <summary>Reads a list of numbers: <paramref name="want"/> values per item.</summary>
        float[] Numbers(int accessor, out int per)
        {
            var a = Item("accessors", accessor);
            per = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => throw new InvalidDataException("This glTF file has a kind of data NitroBlocks doesn't know.") };
            int count = a.GetProperty("count").GetInt32(), type = a.GetProperty("componentType").GetInt32();
            if (count > 3 * MaxTriangles) throw new InvalidDataException("This model has more than a million triangles. Make it simpler in a 3D program first.");
            var o = new float[checked(count * per)];
            if (Get(a, "bufferView") is not { } view) return o;
            bool norm = Get(a, "normalized")?.GetBoolean() ?? false;
            var v = Item("bufferViews", view.GetInt32());
            var buf = Buffer(v.GetProperty("buffer").GetInt32());
            int size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
            int at = Int(v, "byteOffset", 0) + Int(a, "byteOffset", 0), stride = Int(v, "byteStride", 0);
            if (stride == 0) stride = size * per;
            for (int i = 0; i < count; i++)
                for (int k = 0; k < per; k++)
                {
                    int p = at + i * stride + k * size;
                    o[i * per + k] = type switch
                    {
                        5120 => norm ? Math.Max(-1, (sbyte)buf[p] / 127f) : (sbyte)buf[p],
                        5121 => norm ? buf[p] / 255f : buf[p],
                        5122 => norm ? Math.Max(-1, BitConverter.ToInt16(buf, p) / 32767f) : BitConverter.ToInt16(buf, p),
                        5123 => norm ? BitConverter.ToUInt16(buf, p) / 65535f : BitConverter.ToUInt16(buf, p),
                        5125 => BitConverter.ToUInt32(buf, p),
                        _ => BitConverter.ToSingle(buf, p),
                    };
                }
            return o;
        }

        public SourceModel Read()
        {
            if (Get(_j, "extensionsRequired") is { } need)
                foreach (var e in need.EnumerateArray())
                    if (e.GetString() is "KHR_draco_mesh_compression" or "EXT_meshopt_compression")
                        throw new InvalidDataException("This model is squeezed with a method NitroBlocks can't open. Export it again without compression (in Blender: turn off Compression).");
            static double Light(double v) => v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            _m.Materials.Add(new SourceMaterial { Name = "plain", Color = 0xC8C8C8 });
            if (Get(_j, "materials") is { } mats)
                foreach (var e in mats.EnumerateArray())
                {
                    var mat = new SourceMaterial { Name = Get(e, "name")?.GetString() ?? "" };
                    if (Get(e, "pbrMetallicRoughness") is { } pbr)
                    {
                        if (Get(pbr, "baseColorFactor") is { } f) mat.Color = Rgb(Light(f[0].GetDouble()), Light(f[1].GetDouble()), Light(f[2].GetDouble()));
                        if (Get(pbr, "baseColorTexture") is { } t && Get(Item("textures", t.GetProperty("index").GetInt32()), "source") is { } src)
                        {
                            var im = Item("images", src.GetInt32());
                            var name = Get(im, "uri")?.GetString();
                            byte[]? data = null;
                            if (name != null) data = Uri(name);
                            else if (Get(im, "bufferView") is { } bv)
                            {
                                var v = Item("bufferViews", bv.GetInt32());
                                data = Buffer(v.GetProperty("buffer").GetInt32()).AsSpan(Int(v, "byteOffset", 0), v.GetProperty("byteLength").GetInt32()).ToArray();
                            }
                            mat.Image = Picture(data, name is { Length: < 100 } ? name : Get(im, "name")?.GetString() ?? "picture", _m);
                        }
                    }
                    _m.Materials.Add(mat);
                }

            if (Get(_j, "nodes") is { } nodes)
            {
                IEnumerable<int> roots;
                if (Get(_j, "scenes") is { } scenes && scenes.GetArrayLength() > 0)
                    roots = Get(scenes[Int(_j, "scene", 0)], "nodes")?.EnumerateArray().Select(x => x.GetInt32()).ToArray() ?? Array.Empty<int>();
                else roots = Enumerable.Range(0, nodes.GetArrayLength());
                foreach (int r in roots) Node(r, Matrix4x4.Identity, 0);
            }
            else if (Get(_j, "meshes") is { } meshes) for (int i = 0; i < meshes.GetArrayLength(); i++) Mesh(i, Matrix4x4.Identity);
            return _m;
        }

        void Node(int i, Matrix4x4 parent, int depth)
        {
            if (depth > 200) throw new InvalidDataException("This glTF file goes around in circles.");
            var n = Item("nodes", i);
            var m = Matrix4x4.Identity;
            float[]? F(string name) => Get(n, name)?.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            if (F("matrix") is { Length: 16 } a) m = new Matrix4x4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
            else
            {
                if (F("scale") is { Length: 3 } s) m *= Matrix4x4.CreateScale(s[0], s[1], s[2]);
                if (F("rotation") is { Length: 4 } q) m *= Matrix4x4.CreateFromQuaternion(new Quaternion(q[0], q[1], q[2], q[3]));
                if (F("translation") is { Length: 3 } t) m *= Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
            }
            m *= parent;
            if (Get(n, "mesh") is { } mesh) Mesh(mesh.GetInt32(), Get(n, "skin") != null ? Matrix4x4.Identity : m);
            if (Get(n, "children") is { } kids) foreach (var k in kids.EnumerateArray()) Node(k.GetInt32(), m, depth + 1);
        }

        void Mesh(int i, Matrix4x4 place)
        {
            bool flip = place.GetDeterminant() < 0;
            foreach (var p in Item("meshes", i).GetProperty("primitives").EnumerateArray())
            {
                int mode = Int(p, "mode", 4);
                if (mode is < 4 or > 6) continue; // points and lines
                var at = p.GetProperty("attributes");
                if (Get(at, "POSITION") is not { } posAt) continue;
                var pos = Numbers(posAt.GetInt32(), out _);
                var uv = Get(at, "TEXCOORD_0") is { } u ? Numbers(u.GetInt32(), out _) : null;
                int cs = 0;
                var col = Get(at, "COLOR_0") is { } c ? Numbers(c.GetInt32(), out cs) : null;
                var index = Get(p, "indices") is { } ix ? Numbers(ix.GetInt32(), out _).Select(x => (int)x).ToArray() : Enumerable.Range(0, pos.Length / 3).ToArray();
                int mat = Int(p, "material", -1) + 1, first = _m.Positions.Count;
                for (int v = 0; v < pos.Length / 3; v++) _m.Positions.Add(Vector3.Transform(new Vector3(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]), place));
                int n = mode == 4 ? index.Length / 3 : index.Length - 2;
                for (int t = 0; t < n; t++)
                {
                    int a, b, d;
                    if (mode == 4) (a, b, d) = (index[t * 3], index[t * 3 + 1], index[t * 3 + 2]);
                    else if (mode == 5) (a, b, d) = (t & 1) == 0 ? (index[t], index[t + 1], index[t + 2]) : (index[t + 1], index[t], index[t + 2]);
                    else (a, b, d) = (index[0], index[t + 1], index[t + 2]);
                    if (flip) (b, d) = (d, b);
                    if (Math.Max(a, Math.Max(b, d)) >= pos.Length / 3) throw new InvalidDataException("This glTF file uses a corner that isn't in it.");
                    Vector2 T(int v) => uv == null ? default : new Vector2(uv[v * 2], uv[v * 2 + 1]);
                    Vector3 C(int v) => new Vector3(col![v * cs], col[v * cs + 1], col[v * cs + 2]);
                    int use = mat;
                    if (col != null)
                    {
                        var avg = (C(a) + C(b) + C(d)) / 3;
                        if (mat == 0) _m.Materials[0].Color = 0xFFFFFF;
                        use = _painted.Of(mat, new Vector3((float)Light3(avg.X), (float)Light3(avg.Y), (float)Light3(avg.Z)));
                    }
                    _m.Tris.Add(new SourceModel.Tri { A = first + a, B = first + b, C = first + d, Ta = T(a), Tb = T(b), Tc = T(d), Material = use });
                }
                Limit(_m);
            }
            static double Light3(double v) => v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(Math.Min(1, v), 1 / 2.4) - 0.055;
        }
    }
}
