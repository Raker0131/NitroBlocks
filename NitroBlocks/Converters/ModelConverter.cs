using System.Numerics;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public sealed record ModelOptions
{
    /// <summary>At most this many DS polygons (with 3 or 4 corners).</summary>
    public int Polygons { get; init; } = 300;
    /// <summary>How big the longest side is, in steps. A cube is 20.</summary>
    public double Size { get; init; } = 40;
    /// <summary>Quarter turns around the standing line, and forwards (to stand up a model that's lying down).</summary>
    public int Turn { get; init; }
    public int Tip { get; init; }
    /// <summary>Any mix of quarter turns in the three directions, made one after the other.</summary>
    public Matrix4x4 Stand { get; init; } = Matrix4x4.Identity;
    public bool Flat { get; init; }
    public bool BothSides { get; init; }
    public int TextureSize { get; init; } = 64;
    public SolidShape Solid { get; init; }
    /// <summary>Keep every polygon, to show how it was.</summary>
    public bool Everything { get; init; }
}

/// <summary>Makes a model small enough for the DS: fewer polygons, small textures, the right size.</summary>
public static class ModelConverter
{
    public static Model3D Convert(SourceModel src, ModelOptions o, string name = "model")
    {
        // ---- turn and size
        var turn = Matrix4x4.CreateRotationX(-o.Tip * MathF.PI / 2) * o.Stand * Matrix4x4.CreateRotationY(MathF.PI - o.Turn * MathF.PI / 2);
        var used = new HashSet<int>(src.Tris.SelectMany(t => new[] { t.A, t.B, t.C }));
        var pos = src.Positions.Select(p => Vector3.Transform(p, turn)).ToArray();
        var min = used.Select(i => pos[i]).Aggregate(Vector3.Min);
        var max = used.Select(i => pos[i]).Aggregate(Vector3.Max);
        var ext = max - min;
        float k = (float)o.Size / Math.Max(ext.X, Math.Max(ext.Y, ext.Z));
        var mid = (min + max) / 2;
        for (int i = 0; i < pos.Length; i++) pos[i] = (pos[i] - mid) * k;
        var bones = src.Rig != null && src.Bones != null ? Fewer(src.Rig, src.Bones.ToArray(), used) : null;

        // ---- fewer polygons: pairs of triangles become squares, so a few more triangles may stay than polygons are asked for
        int want = o.Everything ? int.MaxValue / 4 : Math.Clamp(o.Polygons, 4, 2000);
        List<SourceModel.Tri> tris = src.Tris;
        List<Model3D.Face> faces = new();
        int goal = want;
        for (int round = 0; round < 4; round++)
        {
            tris = src.Tris.Count <= goal ? src.Tris : Simplifier.Reduce(pos, src.Tris, src.Materials, goal);
            faces = Squares(pos, tris, src.Materials, o.Flat, bones);
            if (tris.Count == src.Tris.Count && faces.Count <= want) break;
            if (faces.Count <= want && (faces.Count > want * 0.93 || round == 3)) break;
            int next = faces.Count > want ? (int)(goal * (double)want / faces.Count * 0.97) : (int)Math.Min(want * 2.0, goal * (double)want / Math.Max(1, faces.Count));
            if (next == goal) break;
            goal = Math.Max(4, next);
        }

        // ---- colors and pictures
        var groups = tris.GroupBy(t => t.Material).Select(g => (Mat: g.Key, Area: g.Sum(t => Vector3.Cross(pos[t.B] - pos[t.A], pos[t.C] - pos[t.A]).Length()))).ToList();
        uint main = src.Materials[groups.MaxBy(g => g.Area).Mat].Color;
        var model = new Model3D { Name = name, Color = main, Solid = o.Solid, BothSides = o.BothSides };
        if (bones != null)
        {
            // The bones move with the model: turned, moved to the middle and made the right size.
            model.Rig = src.Rig!.Copy();
            model.Rig.Space = src.Rig.Space * turn * Matrix4x4.CreateTranslation(-mid) * Matrix4x4.CreateScale(k);
        }
        var slot = new Dictionary<Img, int>();
        foreach (var f in faces)
        {
            var mat = src.Materials[f.Tex]; // the builder below keeps the material's number here
            int tex = -1;
            if (mat.Image is { } img && !slot.TryGetValue(img, out tex))
            {
                slot[img] = tex = model.Textures.Count;
                model.Textures.Add(Small(img, o.TextureSize));
            }
            model.Faces.Add(f with { Tex = mat.Image == null ? -1 : tex, Color = mat.Color == main ? null : mat.Color });
        }
        return model;
    }

    /// <summary>One more quarter turn: 0 around the standing line, 1 forwards, 2 sideways. It goes by how the model stands now, not by how it was in its file.</summary>
    public static Matrix4x4 Quarter(Matrix4x4 stand, int way)
    {
        const float q = -MathF.PI / 2;
        var m = stand * (way == 0 ? Matrix4x4.CreateRotationY(q) : way == 1 ? Matrix4x4.CreateRotationX(q) : Matrix4x4.CreateRotationZ(q));
        // Only 0, 1 and -1 belong in here, so many turns don't add up to a crooked model.
        static float R(float v) => MathF.Round(v);
        return new(R(m.M11), R(m.M12), R(m.M13), 0, R(m.M21), R(m.M22), R(m.M23), 0, R(m.M31), R(m.M32), R(m.M33), 0, 0, 0, 0, 1);
    }

    /// <summary>Finds the options that give the best model that takes at most this many bytes: smaller pictures if they take too much of it, then fewer polygons.</summary>
    public static (Model3D Model, ModelOptions Options) FitInto(SourceModel src, ModelOptions o, int bytes)
    {
        const int Least = 20, Most = 1500;
        // Pictures get up to half of the room, or all that's left when the model is simple.
        int[] sizes = { 128, 64, 32, 16 };
        var pictures = new Dictionary<int, int>();
        int Pictures(int size)
        {
            if (pictures.TryGetValue(size, out int b)) return b;
            var pack = new TexturePack();
            foreach (var i in src.Tris.Select(t => src.Materials[t.Material].Image).OfType<Img>().Distinct()) pack.Add(Small(i, size));
            return pictures[size] = pack.Pixels.Count + pack.Colors.Count;
        }
        int texture = sizes.FirstOrDefault(s => Pictures(s) <= bytes / 2, 16);
        (Model3D Model, ModelOptions Options, int Bytes) Try(int polygons, int size)
        {
            var with = o with { Polygons = polygons, TextureSize = size };
            var m = Convert(src, with);
            return (m, with, GameModel.BytesOf(m));
        }
        (Model3D Model, ModelOptions Options, int Bytes)? best = null;
        int lo = Least, hi = Most, at = Math.Clamp((bytes - Pictures(texture)) / 60, Least, Most);
        for (int round = 0; round < 7 && lo <= hi; round++)
        {
            at = Math.Clamp(at, lo, hi);
            var t = Try(at, texture);
            if (t.Bytes <= bytes) { if (best == null || t.Bytes >= best.Value.Bytes) best = t; lo = at + 1; if (t.Bytes > bytes * 0.97 || t.Model.Faces.Count < at * 0.8) break; }
            else hi = at - 1;
            // About as many polygons as the room says, going by what this many took.
            int fixedPart = Pictures(texture);
            double each = Math.Max(1, (t.Bytes - fixedPart) / (double)Math.Max(1, at));
            at = (int)((bytes * 0.985 - fixedPart) / each);
            if (round >= 4) at = (lo + hi) / 2;
        }
        if (best is not { } b) return Try(Least, 16) is var least ? (least.Model, least.Options) : default;
        // Room left over goes to the pictures.
        foreach (int s in sizes.Where(s => s > texture).OrderByDescending(s => s))
            if (b.Bytes - Pictures(texture) + Pictures(s) <= bytes) { var t = Try(b.Options.Polygons, s); if (t.Bytes <= bytes) { b = t; break; } }
        return (b.Model, b.Options);
    }

    /// <summary>A model that's in a game already, ready to be converted again. It keeps standing the way it does.</summary>
    public static SourceModel Back(Model3D m)
    {
        var s = new SourceModel();
        if (m.Rig != null)
        {
            s.Bones = new();
            s.Rig = m.Rig.Copy();
            s.Rig.Space = m.Rig.Space * Matrix4x4.CreateScale(-1, 1, -1);
        }
        var corners = new Dictionary<(int, int, int, int), int>();
        var mats = new Dictionary<(uint, int), int>();
        int Corner(Vector3 p, int bone)
        {
            var key = ((int)MathF.Round(p.X * 1000), (int)MathF.Round(p.Y * 1000), (int)MathF.Round(p.Z * 1000), bone);
            if (!corners.TryGetValue(key, out int i)) { corners[key] = i = s.Positions.Count; s.Positions.Add(new(-p.X, p.Y, -p.Z)); s.Bones?.Add(bone); } // converting turns it half around
            return i;
        }
        foreach (var f in m.Faces)
        {
            var key = (f.Color ?? m.Color, f.Tex);
            if (!mats.TryGetValue(key, out int mat)) { mats[key] = mat = s.Materials.Count; s.Materials.Add(new SourceMaterial { Name = $"m{mat}", Color = key.Item1, Image = f.Tex >= 0 ? m.Textures[f.Tex] : null }); }
            for (int k = 2; k < f.P.Length; k++)
            {
                int B(int i) => f.B?[i] ?? -1;
                var t = new SourceModel.Tri { A = Corner(f.P[0], B(0)), B = Corner(f.P[k - 1], B(k - 1)), C = Corner(f.P[k], B(k)), Ta = f.T[0], Tb = f.T[k - 1], Tc = f.T[k], Material = mat };
                if (t.A != t.B && t.B != t.C && t.C != t.A) s.Tris.Add(t);
            }
        }
        return s;
    }

    /// <summary>A quick first pass for huge models.</summary>
    public static SourceModel Lighter(SourceModel src, int triangles)
    {
        if (src.Tris.Count <= triangles) return src;
        var pos = src.Positions.ToArray();
        var max = pos.Aggregate(Vector3.Max); var min = pos.Aggregate(Vector3.Min);
        var mid = (min + max) / 2;
        float k = 100 / Math.Max(max.X - min.X, Math.Max(max.Y - min.Y, max.Z - min.Z));
        var even = pos.Select(p => (p - mid) * k).ToArray(); // the same size for every file, so rounding works out the same
        return new SourceModel { Positions = src.Positions, Bones = src.Bones, Rig = src.Rig, Materials = src.Materials, Warnings = src.Warnings, ZUp = src.ZUp, Tris = Simplifier.Reduce(even, src.Tris, src.Materials, triangles) };
    }

    /// <summary>Saves a converted model as OBJ, with its colors and pictures next to it.</summary>
    public static void SaveObj(Model3D m, string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        var s = new System.Text.StringBuilder($"# made by NitroBlocks Studio\nmtllib {name}.mtl\n");
        var mtl = new System.Text.StringBuilder();
        for (int i = 0; i < m.Textures.Count; i++) System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, $"{name}_{i}.png"), GameProject.ToPng(m.Textures[i]));
        int n = 0;
        foreach (var g in m.Faces.GroupBy(f => (Color: f.Color ?? m.Color, f.Tex)))
        {
            var mat = $"m{g.Key.Color:X6}_{g.Key.Tex + 1}";
            var c = g.Key.Color;
            mtl.Append(FormattableString.Invariant($"newmtl {mat}\nKd {(c >> 16 & 255) / 255.0:0.####} {(c >> 8 & 255) / 255.0:0.####} {(c & 255) / 255.0:0.####}\n"));
            if (g.Key.Tex >= 0) mtl.Append($"map_Kd {name}_{g.Key.Tex}.png\n");
            s.Append($"usemtl {mat}\n");
            foreach (var f in g)
            {
                // Files have the front towards +z; games have it the other way.
                for (int i = 0; i < f.P.Length; i++) s.Append(FormattableString.Invariant($"v {-f.P[i].X:0.#####} {f.P[i].Y:0.#####} {-f.P[i].Z:0.#####}\nvt {f.T[i].X:0.#####} {1 - f.T[i].Y:0.#####}\n"));
                s.Append('f');
                for (int i = 1; i <= f.P.Length; i++) s.Append($" {n + i}/{n + i}");
                s.Append('\n');
                n += f.P.Length;
            }
        }
        System.IO.File.WriteAllText(path, s.ToString());
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, name + ".mtl"), mtl.ToString());
    }

    /// <summary>The nearest size the DS can use (8, 16, 32, 64 or 128), not bigger than asked.</summary>
    public static Img Small(Img i, int max)
    {
        int Side(int n) { int s = 8; while (s * 2 <= max && s * 1.5 <= n) s *= 2; return s; }
        // Keep the picture's shape: shrink both sides the same way.
        double k = Math.Min(1, (double)max / Math.Max(i.Width, i.Height));
        int w = Side(Math.Max(1, (int)Math.Round(i.Width * k))), h = Side(Math.Max(1, (int)Math.Round(i.Height * k)));
        return w == i.Width && h == i.Height ? i : ImageLoader.Resize(i, w, h, false);
    }

    // ================================================================ normals, and triangles → squares

    /// <summary>
    /// The DS has room for <see cref="Rig.MostBones"/> bones in a model. With more, corners of the bones with the fewest corners
    /// follow the bone those hang on instead (fingers follow the hand).
    /// </summary>
    static int[] Fewer(Rig rig, int[] bones, HashSet<int> used)
    {
        var b = (int[])bones.Clone();
        for (int round = 0; round < 1000; round++)
        {
            var count = used.Where(i => b[i] >= 0).GroupBy(i => b[i]).ToDictionary(g => g.Key, g => g.Count());
            if (count.Count <= Rig.MostBones) break;
            var (least, _) = count.Where(x => rig.Bones[x.Key].Parent >= 0).OrderBy(x => x.Value).ThenByDescending(x => x.Key).Select(x => (x.Key, x.Value)).FirstOrDefault((-1, 0));
            if (least < 0) break;
            int up = rig.Bones[least].Parent;
            for (int i = 0; i < b.Length; i++) if (b[i] == least) b[i] = up;
        }
        return b;
    }

    static List<Model3D.Face> Squares(Vector3[] pos, List<SourceModel.Tri> tris, List<SourceMaterial> mats, bool flat, int[]? bones = null)
    {
        int n = tris.Count;
        var area = new Vector3[n];
        var dir = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            var t = tris[i];
            area[i] = Vector3.Cross(pos[t.B] - pos[t.A], pos[t.C] - pos[t.A]);
            float l = area[i].Length();
            dir[i] = l > 0 ? area[i] / l : Vector3.UnitY;
        }
        var around = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
            foreach (int v in new[] { tris[i].A, tris[i].B, tris[i].C })
            {
                if (!around.TryGetValue(v, out var l)) around[v] = l = new();
                l.Add(i);
            }
        // Corners are smooth where surfaces meet gently, and stay sharp past about 45 degrees.
        Vector3 Corner(int tri, int v)
        {
            if (flat) return dir[tri];
            var s = Vector3.Zero;
            foreach (int o in around[v]) if (Vector3.Dot(dir[o], dir[tri]) > 0.7f) s += area[o];
            return s.LengthSquared() > 0 ? Vector3.Normalize(s) : dir[tri];
        }
        var corners = new (int V, Vector3 N, Vector2 T)[n * 3];
        for (int i = 0; i < n; i++)
        {
            var t = tris[i];
            corners[i * 3] = (t.A, Corner(i, t.A), t.Ta);
            corners[i * 3 + 1] = (t.B, Corner(i, t.B), t.Tb);
            corners[i * 3 + 2] = (t.C, Corner(i, t.C), t.Tc);
        }

        // Which two triangles make the nicest square?
        var edges = new Dictionary<(int, int), (int Tri, int Edge)>();
        var pairs = new List<(double Score, int A, int Ea, int B, int Eb)>();
        for (int i = 0; i < n; i++)
            for (int e = 0; e < 3; e++)
            {
                var a = corners[i * 3 + e]; var b = corners[i * 3 + (e + 1) % 3];
                if (edges.TryGetValue((b.V, a.V), out var other))
                {
                    int j = other.Tri;
                    var c = corners[j * 3 + other.Edge]; var d = corners[j * 3 + (other.Edge + 1) % 3]; // c is at b, d is at a
                    bool textured = mats[tris[i].Material].Image != null;
                    if (tris[i].Material != tris[j].Material || Vector3.Dot(dir[i], dir[j]) < 0.9995f) continue;
                    if (Vector3.Dot(a.N, d.N) < 0.98f || Vector3.Dot(b.N, c.N) < 0.98f) continue;
                    if (textured && ((a.T - d.T).Length() > 0.002f || (b.T - c.T).Length() > 0.002f)) continue;
                    Vector3 p0 = pos[corners[i * 3 + (e + 2) % 3].V], p1 = pos[a.V], p2 = pos[corners[j * 3 + (other.Edge + 2) % 3].V], p3 = pos[b.V];
                    // Every corner has to point outwards, and the picture must not get bent.
                    Vector3 q = dir[i];
                    float s0 = Turn(p3, p0, p1, q), s1 = Turn(p0, p1, p2, q), s2 = Turn(p1, p2, p3, q), s3 = Turn(p2, p3, p0, q);
                    float worst = Math.Min(Math.Min(s0, s1), Math.Min(s2, s3));
                    if (worst < 0.05f) continue;
                    pairs.Add((worst, i, e, j, other.Edge));
                }
                else edges[(a.V, b.V)] = (i, e);
            }
        var gone = new bool[n];
        var faces = new List<Model3D.Face>();
        Model3D.Face Make(int mat, params int[] c)
        {
            var t = c.Select(x => corners[x].T).ToArray();
            // Pictures repeat, so the numbers can start near 0. The DS has room for about 30 repeats.
            var floor = new Vector2(MathF.Floor(t.Min(x => x.X)), MathF.Floor(t.Min(x => x.Y)));
            for (int i = 0; i < t.Length; i++) t[i] = Vector2.Min(t[i] - floor, new Vector2(30));
            return new(c.Select(x => pos[corners[x].V]).ToArray(), c.Select(x => corners[x].N).ToArray(), t, null, mat, bones == null ? null : c.Select(x => bones[corners[x].V]).ToArray());
        }
        foreach (var (_, i, e, j, f) in pairs.OrderByDescending(p => p.Score))
        {
            if (gone[i] || gone[j]) continue;
            gone[i] = gone[j] = true;
            faces.Add(Make(tris[i].Material, i * 3 + (e + 2) % 3, i * 3 + e, j * 3 + (f + 2) % 3, i * 3 + (e + 1) % 3));
        }
        for (int i = 0; i < n; i++) if (!gone[i] && area[i].LengthSquared() > 1e-12) faces.Add(Make(tris[i].Material, i * 3, i * 3 + 1, i * 3 + 2));
        return faces;
    }

    /// <summary>How much the outline turns at b (1 = a right angle, below 0 = the wrong way).</summary>
    static float Turn(Vector3 a, Vector3 b, Vector3 c, Vector3 up)
    {
        var x = b - a; var y = c - b;
        float l = x.Length() * y.Length();
        return l <= 0 ? 0 : Vector3.Dot(Vector3.Cross(x, y), up) / l;
    }
}

/// <summary>
/// Removes the edges that matter least, again and again, until few enough triangles are left. How much an edge matters is
/// measured by how far its corner would move away from all the surfaces that used to meet there (quadric error).
/// </summary>
static class Simplifier
{
    struct Q
    {
        public double A, B, C, D, E, F, G, H, I, J;
        public void Plane(double a, double b, double c, double d, double w)
        {
            A += w * a * a; B += w * a * b; C += w * a * c; D += w * a * d; E += w * b * b; F += w * b * c; G += w * b * d; H += w * c * c; I += w * c * d; J += w * d * d;
        }
        public void Add(in Q o) { A += o.A; B += o.B; C += o.C; D += o.D; E += o.E; F += o.F; G += o.G; H += o.H; I += o.I; J += o.J; }
        public readonly double At(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return A * x * x + 2 * B * x * y + 2 * C * x * z + 2 * D * x + E * y * y + 2 * F * y * z + 2 * G * y + H * z * z + 2 * I * z + J;
        }
    }

    public static List<SourceModel.Tri> Reduce(Vector3[] pos, List<SourceModel.Tri> input, List<SourceMaterial> mats, int target)
    {
        var tris = input.ToArray();
        var alive = new bool[tris.Length];
        Array.Fill(alive, true);
        int count = tris.Length, nv = pos.Length;
        var q = new Q[nv];
        var at = new List<int>[nv];
        for (int i = 0; i < nv; i++) at[i] = new List<int>(6);
        var edge = new Dictionary<(int, int), (int Tri, bool Seam, int Uses)>();
        double size = 0;

        Vector3 Cross(in SourceModel.Tri t) => Vector3.Cross(pos[t.B] - pos[t.A], pos[t.C] - pos[t.A]);
        for (int i = 0; i < tris.Length; i++)
        {
            ref var t = ref tris[i];
            at[t.A].Add(i); at[t.B].Add(i); at[t.C].Add(i);
            var n = Cross(t);
            double l = n.Length();
            if (l > 0)
            {
                var u = n / (float)l;
                double d = -Vector3.Dot(u, pos[t.A]);
                foreach (int v in new[] { t.A, t.B, t.C }) q[v].Plane(u.X, u.Y, u.Z, d, l);
            }
            foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                var key = a < b ? (a, b) : (b, a);
                if (!edge.TryGetValue(key, out var e)) edge[key] = (i, false, 1);
                else edge[key] = (e.Tri, e.Seam || Seam(tris[e.Tri], t, a, b, mats), e.Uses + 1);
            }
            size = Math.Max(size, pos[t.A].Length());
        }
        // Open edges, and edges between two colors or pictures, get a wall so they stay where they are.
        var border = new bool[nv];
        foreach (var ((a, b), e) in edge)
        {
            if (e.Uses == 2 && !e.Seam) continue;
            if (e.Uses == 1) border[a] = border[b] = true;
            var along = pos[b] - pos[a];
            var w = Vector3.Cross(along, Cross(tris[e.Tri]));
            if (w.LengthSquared() <= 0) continue;
            w = Vector3.Normalize(w);
            double d = -Vector3.Dot(w, pos[a]), weight = along.LengthSquared() * (e.Uses == 1 ? 20 : 6);
            q[a].Plane(w.X, w.Y, w.Z, d, weight);
            q[b].Plane(w.X, w.Y, w.Z, d, weight);
        }

        var version = new int[nv];
        var dead = new bool[nv];
        // What spoils the shape has to wait, until it matters less than everything that doesn't: then tiny parts that are in
        // the way (teeth, buttons, fingers) go before the big shape does.
        const int Nice = 0, Rough = 1, Any = 2;
        var queue = new PriorityQueue<(int U, int V, int Vu, int Vv, int How), double>();
        void Offer(int u, int v)
        {
            if (dead[u] || dead[v] || u == v) return;
            queue.Enqueue((u, v, version[u], version[v], Nice), Cost(u, v));
        }
        double Cost(int u, int v)
        {
            var s = q[u];
            s.Add(q[v]);
            double len = (pos[u] - pos[v]).LengthSquared() * 1e-4;
            return Math.Max(0, s.At(pos[v])) + len * len;
        }
        void Around(int v)
        {
            foreach (int i in at[v])
                if (alive[i]) { ref var t = ref tris[i]; foreach (int o in new[] { t.A, t.B, t.C }) if (o != v) { Offer(v, o); Offer(o, v); } }
        }
        for (int i = 0; i < tris.Length; i++)
            if (alive[i]) { var t = tris[i]; Offer(t.A, t.B); Offer(t.B, t.A); Offer(t.B, t.C); Offer(t.C, t.B); Offer(t.C, t.A); Offer(t.A, t.C); }

        double tiny = size * size * size * size * 1e-9;
        while (count > target && queue.TryDequeue(out var c, out double cost))
        {
            var (u, v, vu, vv, how) = c;
            if (dead[u] || dead[v] || version[u] != vu || version[v] != vv) continue;
            if (Collapse(u, v, how)) { Around(v); continue; }
            if (how == Any) continue;
            // How far it moves counts too now: a flat or thin part costs nothing by its surfaces alone.
            double far = (pos[u] - pos[v]).LengthSquared();
            queue.Enqueue((u, v, vu, vv, how + 1), (cost + far * far * 0.02 + tiny * 0.001) * (how == Nice ? 4 : 16));
        }
        return Enumerable.Range(0, tris.Length).Where(i => alive[i]).Select(i => tris[i]).ToList();

        // Moves corner u onto corner v. Returns false if that would spoil the shape.
        bool Collapse(int u, int v, int how)
        {
            bool strict = how == Nice;
            at[u].RemoveAll(i => !alive[i]);
            at[v].RemoveAll(i => !alive[i]);
            var shared = at[u].Where(i => Has(tris[i], v)).ToArray();
            if (shared.Length == 0) return false;
            if (strict)
            {
                if (border[u] && (shared.Length != 1 || !border[v])) return false;
                if (shared.Length > 2) return false;
                // The two corners may only have the neighbors of their shared triangles in common.
                var mine = new HashSet<int>(at[u].SelectMany(i => new[] { tris[i].A, tris[i].B, tris[i].C }));
                mine.Remove(u); mine.Remove(v);
                var theirs = new HashSet<int>(at[v].SelectMany(i => new[] { tris[i].A, tris[i].B, tris[i].C }));
                mine.IntersectWith(theirs);
                if (mine.Count > shared.Length) return false;
            }
            var moved = new List<(int Tri, SourceModel.Tri T)>();
            foreach (int i in at[u])
            {
                var t = tris[i];
                if (Has(t, v)) continue;
                var before = Cross(t);
                var uv = Uv(t, u);
                // Which part of the picture does this triangle use at v? The same as the disappearing triangle next to it.
                int match = -1;
                foreach (int s in shared)
                    if (tris[s].Material == t.Material && (Uv(tris[s], u) - uv).LengthSquared() < 1e-6f) { match = s; break; }
                if (match < 0)
                {
                    if (strict) return false;
                    foreach (int s in shared) if (match < 0 || tris[s].Material == t.Material) match = s;
                    if (tris[match].Material != t.Material) match = -1;
                }
                var to = match >= 0 ? Uv(tris[match], v) : uv;
                if (t.A == u) { t.A = v; t.Ta = to; } else if (t.B == u) { t.B = v; t.Tb = to; } else { t.C = v; t.Tc = to; }
                var after = Cross(t);
                // No triangle may flip over or become a needle.
                float l = before.Length() * after.Length();
                if (how != Any && (l <= 0 || Vector3.Dot(before, after) < (strict ? 0.35f : 0.1f) * l)) return false;
                moved.Add((i, t));
            }
            foreach (int s in shared) { alive[s] = false; count--; }
            foreach (var (i, t) in moved) { tris[i] = t; at[v].Add(i); }
            q[v].Add(q[u]);
            border[v] |= border[u];
            dead[u] = true;
            version[v]++;
            at[u].Clear();
            return true;
        }
    }

    static bool Has(in SourceModel.Tri t, int v) => t.A == v || t.B == v || t.C == v;
    static Vector2 Uv(in SourceModel.Tri t, int v) => t.A == v ? t.Ta : t.B == v ? t.Tb : t.Tc;

    static bool Seam(in SourceModel.Tri x, in SourceModel.Tri y, int a, int b, List<SourceMaterial> mats)
    {
        if (x.Material != y.Material) return true;
        return mats[x.Material].Image != null && ((Uv(x, a) - Uv(y, a)).LengthSquared() > 1e-6f || (Uv(x, b) - Uv(y, b)).LengthSquared() > 1e-6f);
    }
}
