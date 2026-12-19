using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using NitroBlocks.Nds;
using NitroBlocks.Game;

namespace NitroBlocks.Converters;

/// <summary>One entry of an FBX file: a name, some values, and more entries inside.</summary>
sealed class FbxNode
{
    public string Name = "";
    /// <summary>long, double, string, byte[] or double[]. Text files keep only the first ones here; Numbers has them all.</summary>
    public readonly List<object> Values = new();
    public readonly List<FbxNode> Kids = new();
    public List<double>? Written;

    public FbxNode? this[string name] => Kids.Find(k => k.Name == name);
    public IEnumerable<FbxNode> All(string name) => Kids.Where(k => k.Name == name);
    public string Text(int i) => i < Values.Count ? Values[i] as string ?? "" : "";
    public double Number(int i) => i < Values.Count ? Values[i] switch { long l => l, double d => d, _ => 0 } : 0;

    /// <summary>A long list of numbers, whichever way this file writes them.</summary>
    public double[] Numbers()
    {
        if (this["a"] is { } a) return a.Numbers();
        if (Values.Count > 0 && Values[0] is double[] d) return d;
        return Written?.ToArray() ?? Values.Where(v => v is long or double).Select(v => v is long l ? l : (double)v).ToArray();
    }
}

/// <summary>Reads the entries of an FBX file. There are two kinds of files: binary and text.</summary>
static class FbxFile
{
    const int Deepest = 64;
    const long MostNumbers = 60_000_000; // in the whole file
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0");

    public static (FbxNode Root, int Version) Read(byte[] d)
    {
        if (d.AsSpan().StartsWith(Magic) && d.Length > 27) return Binary(d);
        var start = Encoding.ASCII.GetString(d, 0, Math.Min(d.Length, 4000));
        if (!start.Contains("FBX", StringComparison.Ordinal)) throw new InvalidDataException("This isn't an FBX file, even though its name says so.");
        var root = new Writing(Encoding.UTF8.GetString(d)).Read();
        int version = (int)(root["FBXHeaderExtension"]?["FBXVersion"]?.Number(0) ?? 0);
        return (root, version);
    }

    static (FbxNode, int) Binary(byte[] d)
    {
        int version = BitConverter.ToInt32(d, 23);
        bool wide = version >= 7500;
        int head = wide ? 25 : 13;
        long numbers = 0;
        var root = new FbxNode();
        for (long at = 27; at < d.Length;)
        {
            var (n, next) = Node(at, d.Length, 0);
            if (n == null) break;
            root.Kids.Add(n);
            at = next;
        }
        return (root, version);

        (FbxNode? Node, long Next) Node(long at, long limit, int depth)
        {
            if (at + head > limit) throw new InvalidDataException("This FBX file is cut off.");
            int p = (int)at;
            long end = wide ? BitConverter.ToInt64(d, p) : BitConverter.ToUInt32(d, p);
            long count = wide ? BitConverter.ToInt64(d, p + 8) : BitConverter.ToUInt32(d, p + 4);
            long size = wide ? BitConverter.ToInt64(d, p + 16) : BitConverter.ToUInt32(d, p + 8);
            if (end == 0) return (null, at + head);
            int name = d[p + head - 1];
            long values = at + head + name;
            if (end > limit || end <= at || size < 0 || count < 0 || values > end || size > end - values) throw new InvalidDataException("This FBX file is damaged or cut off.");
            if (depth > Deepest) throw new InvalidDataException("This FBX file is damaged.");
            var n = new FbxNode { Name = Encoding.ASCII.GetString(d, p + head, name) };
            int v = (int)values, last = (int)(values + size);
            for (long i = 0; i < count; i++) n.Values.Add(Value(ref v, last));
            for (long k = last; k < end;)
            {
                var (kid, next) = Node(k, end, depth + 1);
                if (kid == null) break;
                n.Kids.Add(kid);
                k = next;
            }
            return (n, end);
        }

        object Value(ref int p, int last)
        {
            void Room(long n) { if (n < 0 || n > last) throw new InvalidDataException("This FBX file is damaged or cut off."); }
            Room(p + 1L);
            char type = (char)d[p++];
            int at = p;
            switch (type)
            {
                case 'C' or 'B': Room(at + 1L); p += 1; return (long)d[at];
                case 'Y': Room(at + 2L); p += 2; return (long)BitConverter.ToInt16(d, at);
                case 'I': Room(at + 4L); p += 4; return (long)BitConverter.ToInt32(d, at);
                case 'F': Room(at + 4L); p += 4; return (double)BitConverter.ToSingle(d, at);
                case 'L': Room(at + 8L); p += 8; return BitConverter.ToInt64(d, at);
                case 'D': Room(at + 8L); p += 8; return BitConverter.ToDouble(d, at);
                case 'S' or 'R':
                {
                    Room(at + 4L);
                    long len = BitConverter.ToUInt32(d, at);
                    Room(at + 4 + len);
                    p = at + 4 + (int)len;
                    if (type == 'R') return d.AsSpan(at + 4, (int)len).ToArray();
                    return Encoding.UTF8.GetString(d, at + 4, (int)len);
                }
                case 'f' or 'd' or 'l' or 'i' or 'b' or 'c':
                {
                    Room(at + 12L);
                    long count = BitConverter.ToUInt32(d, at), squeezed = BitConverter.ToUInt32(d, at + 4), len = BitConverter.ToUInt32(d, at + 8);
                    int each = type is 'd' or 'l' ? 8 : type is 'f' or 'i' ? 4 : 1;
                    if ((numbers += count) > MostNumbers) throw new InvalidDataException("This FBX file has too much in it. Make the model simpler in a 3D program first.");
                    if (squeezed == 0) len = count * each;
                    Room(at + 12 + len);
                    p = at + 12 + (int)len;
                    var raw = d; int from = at + 12;
                    if (squeezed != 0)
                    {
                        raw = new byte[count * each]; from = 0;
                        using var z = new ZLibStream(new MemoryStream(d, at + 12, (int)len), CompressionMode.Decompress);
                        z.ReadExactly(raw);
                    }
                    var o = new double[count];
                    for (int i = 0; i < o.Length; i++)
                    {
                        int q = from + i * each;
                        o[i] = type switch { 'd' => BitConverter.ToDouble(raw, q), 'f' => BitConverter.ToSingle(raw, q), 'l' => BitConverter.ToInt64(raw, q), 'i' => BitConverter.ToInt32(raw, q), _ => raw[q] };
                    }
                    return o;
                }
                default: throw new InvalidDataException("This FBX file is damaged.");
            }
        }
    }

    /// <summary>The text kind: Name: value, value { more entries }.</summary>
    sealed class Writing
    {
        readonly string _s;
        int _at;
        long _numbers;
        public Writing(string s) => _s = s;

        /// <summary>Goes past spaces and notes. Says if a new line began.</summary>
        bool Skip()
        {
            bool line = false;
            while (_at < _s.Length)
            {
                char c = _s[_at];
                if (c == ';') { while (_at < _s.Length && _s[_at] != '\n') _at++; }
                else if (char.IsWhiteSpace(c) || c == '﻿') { line |= c == '\n'; _at++; }
                else break;
            }
            return line;
        }

        static bool Wordy(char c) => !char.IsWhiteSpace(c) && c is not (',' or '{' or '}' or ':' or '"' or ';');

        public FbxNode Read()
        {
            var root = new FbxNode();
            Inside(root, 0);
            return root;
        }

        void Inside(FbxNode into, int depth)
        {
            if (depth > Deepest) throw new InvalidDataException("This FBX file is damaged.");
            while (true)
            {
                Skip();
                if (_at >= _s.Length) { if (depth > 0) throw new InvalidDataException("This FBX file is cut off."); return; }
                if (_s[_at] == '}') { _at++; if (depth == 0) throw new InvalidDataException("This FBX file is damaged."); return; }
                int from = _at;
                while (_at < _s.Length && Wordy(_s[_at])) _at++;
                var n = new FbxNode { Name = _s[from.._at] };
                Skip();
                if (_at == from || _at >= _s.Length || _s[_at] != ':') throw new InvalidDataException("This FBX file is damaged.");
                _at++;
                Values(n, depth);
                into.Kids.Add(n);
            }
        }

        void Values(FbxNode n, int depth)
        {
            bool more = true; // after the colon and after a comma, values may go on in the next line
            while (true)
            {
                bool line = Skip();
                if (_at >= _s.Length) return;
                char c = _s[_at];
                if (c == '{') { _at++; Inside(n, depth + 1); return; }
                if (c == '}') return;
                if (c == ',') { _at++; more = true; continue; }
                if (line && (!more || Named())) return;
                more = false;
                if (c == '"')
                {
                    int end = _s.IndexOf('"', _at + 1);
                    if (end < 0) throw new InvalidDataException("This FBX file is cut off.");
                    n.Values.Add(_s[(_at + 1)..end].Replace("&quot;", "\""));
                    _at = end + 1;
                    continue;
                }
                int from = _at;
                while (_at < _s.Length && Wordy(_s[_at])) _at++;
                if (_at == from) throw new InvalidDataException("This FBX file is damaged.");
                var word = _s.AsSpan(from, _at - from);
                if (word[0] == '*') continue; // how many numbers come
                if (long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) { Number(n, l); if (n.Values.Count < 64) n.Values.Add(l); }
                else if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) { Number(n, v); if (n.Values.Count < 64) n.Values.Add(v); }
                else n.Values.Add(word.ToString());
            }
        }

        /// <summary>An entry without any values, and the next one's name follows.</summary>
        bool Named()
        {
            int i = _at;
            while (i < _s.Length && Wordy(_s[i])) i++;
            return i > _at && i < _s.Length && _s[i] == ':';
        }

        void Number(FbxNode n, double v)
        {
            if (++_numbers > MostNumbers) throw new InvalidDataException("This FBX file has too much in it. Make the model simpler in a 3D program first.");
            (n.Written ??= new()).Add(v);
        }
    }
}

public static partial class ModelLoader
{
    public static SourceModel Fbx(byte[] d, Func<string, byte[]?> near)
    {
        try
        {
            var (root, version) = FbxFile.Read(d);
            if (version is > 0 and < 6000) throw new InvalidDataException("This FBX file is from a very old program (before 2006). Open it in a 3D program (Blender is free) and export it again.");
            return new FbxReader(root, near).Read();
        }
        catch (EndOfStreamException) { throw new InvalidDataException("This FBX file is cut off."); }
        catch (Exception e) when (e is KeyNotFoundException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { throw new InvalidDataException("This FBX file is damaged: " + e.Message); }
    }

    /// <summary>The skeleton and animations in an FBX file, for adding its animations to a character that's in the game already.</summary>
    public static Rig FbxAnimations(byte[] d)
    {
        try
        {
            var (root, _) = FbxFile.Read(d);
            var rig = new FbxReader(root, _ => null).ReadAnimations();
            if (rig == null) throw new InvalidDataException("There are no bones in this FBX file.");
            if (rig.Animations.Count == 0) throw new InvalidDataException("There's no animation in this FBX file.");
            return rig;
        }
        catch (EndOfStreamException) { throw new InvalidDataException("This FBX file is cut off."); }
        catch (Exception e) when (e is KeyNotFoundException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { throw new InvalidDataException("This FBX file is damaged: " + e.Message); }
    }

    sealed class FbxReader
    {
        readonly FbxNode _root;
        readonly Func<string, byte[]?> _near;
        readonly SourceModel _m = new();
        readonly Painted _painted;
        readonly Dictionary<object, FbxNode> _things = new();
        readonly Dictionary<object, List<(object Id, string Place)>> _in = new(), _of = new(); // what belongs to a thing, and what it belongs to
        readonly Dictionary<string, FbxNode> _usual = new();
        readonly Dictionary<object, Matrix4x4> _places = new();
        readonly Dictionary<object, int> _materials = new();
        readonly Dictionary<object, Img?> _pictures = new();
        readonly bool _blender;

        public FbxReader(FbxNode root, Func<string, byte[]?> near)
        {
            (_root, _near) = (root, near);
            _painted = new Painted(_m);
            _blender = (root["Creator"]?.Text(0) + root["FBXHeaderExtension"]?["Creator"]?.Text(0)).Contains("Blender", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------ things and how they belong together

        /// <summary>New files number their things, old ones go by name.</summary>
        static object? Id(FbxNode n) => n.Values.Count == 0 ? null : n.Values[0] switch { double d => (long)d, double[] or byte[] => null, var v => v };

        /// <summary>"Name\0\1Model" in binary files, "Model::Name" in text.</summary>
        static string Called(FbxNode n)
        {
            var s = n.Values.OfType<string>().FirstOrDefault() ?? "";
            int cut = s.IndexOf('\0');
            if (cut >= 0) return s[..cut];
            cut = s.IndexOf("::", StringComparison.Ordinal);
            return cut >= 0 ? s[(cut + 2)..] : s;
        }

        static string Kind(FbxNode n) => n.Values.OfType<string>().Skip(1).LastOrDefault() ?? "";

        IEnumerable<(FbxNode Thing, object Id, string Place)> In(object id, string name) =>
            _in.TryGetValue(id, out var l) ? l.Where(c => _things.TryGetValue(c.Id, out var n) && n.Name == name).Select(c => (_things[c.Id], c.Id, c.Place)) : Enumerable.Empty<(FbxNode, object, string)>();

        /// <summary>A setting of a thing, or what's usual for that kind of thing in this file.</summary>
        double[]? Setting(FbxNode n, string name)
        {
            static double[]? Look(FbxNode? n, string name)
            {
                if (n == null) return null;
                foreach (var (list, entry, skip) in new[] { ("Properties70", "P", 4), ("Properties60", "Property", 3) })
                    if (n[list] is { } all)
                        foreach (var p in all.All(entry))
                            if (p.Text(0) == name) return Enumerable.Range(skip, Math.Max(0, p.Values.Count - skip)).Select(p.Number).ToArray();
                return null;
            }
            return Look(n, name) ?? (_usual.TryGetValue(n.Name, out var u) ? Look(u, name) : null);
        }

        Vector3 Three(FbxNode n, string name, float otherwise = 0) => Setting(n, name) is { Length: >= 3 } v ? new((float)v[0], (float)v[1], (float)v[2]) : new(otherwise);

        // ------------------------------------------------ reading

        public SourceModel Read()
        {
            _m.Materials.Add(new SourceMaterial { Name = "plain", Color = 0xC8C8C8 });
            foreach (var n in _root.All("Objects").SelectMany(o => o.Kids)) if (Id(n) is { } id) _things.TryAdd(id, n);
            foreach (var t in _root.All("Definitions").SelectMany(o => o.All("ObjectType"))) if (t["PropertyTemplate"] is { } u) _usual.TryAdd(t.Text(0), u);
            foreach (var c in _root.All("Connections").SelectMany(o => o.Kids))
            {
                if (c.Values.Count < 3) continue;
                object child = c.Values[1] is double a ? (long)a : c.Values[1], parent = c.Values[2] is double b ? (long)b : c.Values[2];
                if (!_in.TryGetValue(parent, out var l)) _in[parent] = l = new();
                l.Add((child, c.Text(3)));
                if (!_of.TryGetValue(child, out l)) _of[child] = l = new();
                l.Add((parent, c.Text(3)));
            }

            var axes = Axes();
            Skeleton(axes, false);
            var models = _things.Where(t => t.Value.Name == "Model").ToList();
            var names = models.Select(t => Called(t.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var shown = models.Where(t => !Extra(t.Key, t.Value, names)).ToList();
            foreach (var only in new[] { shown.Where(t => Setting(t.Value, "Visibility") is not { Length: > 0 } v || v[0] != 0).ToList(), shown })
            {
                foreach (var (id, n) in only)
                {
                    if (n["Vertices"] != null) Mesh(id, n, id, n, axes); // the old way: the shape is in the model itself
                    foreach (var (g, gid, _) in In(id, "Geometry")) if (g["Vertices"] != null) Mesh(gid, g, id, n, axes);
                }
                if (_m.Tris.Count > 0) break; // hidden parts only count when there's nothing else
            }
            // Some files only have a shape, not placed anywhere.
            if (_m.Tris.Count == 0)
                foreach (var (id, g) in _things.Where(t => t.Value.Name == "Geometry" && t.Value["PolygonVertexIndex"] != null && Kind(t.Value) != "Shape").ToList()) Mesh(id, g, id, null, axes);
            if (_m.Tris.Count == 0)
            {
                if (_things.Values.Any(t => Kind(t) is "LimbNode" or "Limb")) throw new InvalidDataException("This FBX file only has an animation or a skeleton in it, without a model. If it's from Mixamo, download it again and pick \"With Skin\".");
                if (_things.Values.Any(t => t.Name == "Geometry" || t.Name.Contains("Nurb"))) throw new InvalidDataException("This FBX file has curved surfaces instead of polygons. Turn them into polygons (a mesh) in a 3D program first.");
                throw new InvalidDataException("There's no 3D model in this FBX file.");
            }
            if (_m.Rig != null) Animations();
            return _m;
        }

        /// <summary>Only the skeleton and its animations, from a file that may have no model in it (Mixamo's "Without Skin").</summary>
        public Rig? ReadAnimations()
        {
            foreach (var n in _root.All("Objects").SelectMany(o => o.Kids)) if (Id(n) is { } id) _things.TryAdd(id, n);
            foreach (var t in _root.All("Definitions").SelectMany(o => o.All("ObjectType"))) if (t["PropertyTemplate"] is { } u) _usual.TryAdd(t.Text(0), u);
            foreach (var c in _root.All("Connections").SelectMany(o => o.Kids))
            {
                if (c.Values.Count < 3) continue;
                object child = c.Values[1] is double a ? (long)a : c.Values[1], parent = c.Values[2] is double b ? (long)b : c.Values[2];
                if (!_in.TryGetValue(parent, out var l)) _in[parent] = l = new();
                l.Add((child, c.Text(3)));
                if (!_of.TryGetValue(child, out l)) _of[child] = l = new();
                l.Add((parent, c.Text(3)));
            }
            Skeleton(Axes(), true);
            if (_m.Rig != null) Animations();
            return _m.Rig;
        }

        // ------------------------------------------------ characters: bones and animations

        readonly Dictionary<object, int> _bone = new();
        readonly List<object> _boneIds = new();
        /// <summary>Where the first bones hang, when that isn't another bone. It doesn't move.</summary>
        readonly Dictionary<object, Matrix4x4> _hangs = new();

        object? ParentModel(object id) => _of.TryGetValue(id, out var up) ? up.Select(p => p.Id).FirstOrDefault(p => _things.TryGetValue(p, out var n) && n.Name == "Model") : null;

        /// <summary>Finds the bones: the ones a skin pulls on, the ones they hang on, and (without a skin) every bone of the file.</summary>
        void Skeleton(Matrix4x4 axes, bool all)
        {
            var pulled = new HashSet<object>();
            foreach (var (cid, c) in _things.Where(t => t.Value.Name == "Deformer" && Kind(t.Value) == "Cluster"))
                if (In(cid, "Model").Select(b => b.Id).FirstOrDefault() is { } b) pulled.Add(b);
            if (pulled.Count == 0 && !all) return;
            if (all) foreach (var (id, n) in _things.Where(t => t.Value.Name == "Model" && Kind(t.Value) is "LimbNode" or "Limb" or "Root")) pulled.Add(id);
            if (pulled.Count == 0) return;
            // And what they hang on, as long as it's a bone or an empty (not the scene, not a mesh).
            var set = new HashSet<object>(pulled);
            foreach (var b in pulled)
                for (var p = ParentModel(b); p != null && set.Add(p); p = ParentModel(p))
                    if (Kind(_things[p]) is not ("LimbNode" or "Limb" or "Root" or "Null" or "")) { set.Remove(p); break; }
            // Parents first.
            var order = new List<object>();
            void Visit(object id, int depth) { if (depth > 500 || _bone.ContainsKey(id)) return; var p = ParentModel(id); if (p != null && set.Contains(p)) Visit(p, depth + 1); _bone[id] = order.Count; order.Add(id); }
            foreach (var b in set.OrderBy(x => x.ToString(), StringComparer.Ordinal)) Visit(b, 0);
            if (order.Count > 1000) return;
            var rig = new Rig { Space = axes };
            foreach (var id in order)
            {
                var p = ParentModel(id);
                int parent = p != null && _bone.TryGetValue(p, out int pi) ? pi : -1;
                if (parent < 0) _hangs[id] = p != null ? Place(p) : Matrix4x4.Identity;
                var (t, r, s) = Parts(Local(id));
                rig.Bones.Add(new Bone { Name = Called(_things[id]), Parent = parent, T = t, R = r, S = s });
            }
            _boneIds.AddRange(order);
            _m.Rig = rig;
        }

        /// <summary>Where a bone is compared to the bone it hangs on, maybe with other numbers than the file's own.</summary>
        Matrix4x4 Local(object id, Vector3? t = null, Vector3? r = null, Vector3? s = null)
        {
            var own = Own(_things[id], t, r, s);
            return _hangs.TryGetValue(id, out var h) ? own * h : own;
        }

        static (Vector3 T, Quaternion R, Vector3 S) Parts(Matrix4x4 m)
        {
            if (Matrix4x4.Decompose(m, out var s, out var r, out var t) && float.IsFinite(r.W)) return (t, Quaternion.Normalize(r), s);
            // Bent (sheared) ones: only the turn and the move.
            var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13)); var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
            var z = Vector3.Normalize(Vector3.Cross(x, y)); y = Vector3.Cross(z, x);
            var q = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
            return (m.Translation, Quaternion.Normalize(q), Vector3.One);
        }

        /// <summary>The bone each corner of a shape follows: the one that pulls hardest, or the bone the shape hangs on.</summary>
        void Follow(object gid, object id, int count)
        {
            if (_m.Rig == null) return;
            _m.Bones ??= new();
            while (_m.Bones.Count < _m.Positions.Count - count) _m.Bones.Add(-1);
            var best = new int[count];
            Array.Fill(best, -1);
            var most = new float[count];
            foreach (var (_, skin, _) in In(gid, "Deformer"))
                foreach (var (c, cid, _) in In(skin, "Deformer"))
                {
                    if (c["Indexes"]?.Numbers() is not { } at || c["Weights"]?.Numbers() is not { } w) continue;
                    if (In(cid, "Model").Select(b => b.Id).FirstOrDefault() is not { } bone || !_bone.TryGetValue(bone, out int bi)) continue;
                    for (int i = 0; i < Math.Min(at.Length, w.Length); i++)
                    {
                        int v = (int)at[i];
                        if (v >= 0 && v < count && w[i] > most[v]) { most[v] = (float)w[i]; best[v] = bi; }
                    }
                }
            if (best.All(b => b < 0))
                for (var p = (object?)id; p != null; p = ParentModel(p))
                    if (_bone.TryGetValue(p, out int bi)) { Array.Fill(best, bi); break; }
            _m.Bones.AddRange(best);
        }

        const double TicksPerSecond = 46186158000;

        /// <summary>Every animation in the file, as keys at 30 pictures a second.</summary>
        void Animations()
        {
            var rig = _m.Rig!;
            float size = Math.Max(0.001f, rig.Bones.Max(b => b.T.Length()));
            foreach (var (sid, stack) in _things.Where(t => t.Value.Name == "AnimationStack").OrderBy(t => t.Key.ToString(), StringComparer.Ordinal))
            {
                // What moves: for each bone, its curves for moving, turning and size.
                var curves = new Dictionary<int, Dictionary<string, (double[] Time, double[] Value)?[]>>();
                double first = double.MaxValue, last = double.MinValue;
                foreach (var (_, lid, _) in In(sid, "AnimationLayer"))
                    foreach (var (node, nid, _) in In(lid, "AnimationCurveNode"))
                    {
                        if (!_of.TryGetValue(nid, out var to)) continue;
                        foreach (var (target, what) in to)
                        {
                            if (!_bone.TryGetValue(target, out int b) || what is not ("Lcl Translation" or "Lcl Rotation" or "Lcl Scaling")) continue;
                            if (!curves.TryGetValue(b, out var props)) curves[b] = props = new();
                            var xyz = new (double[], double[])?[3];
                            foreach (var (curve, _, axis) in In(nid, "AnimationCurve"))
                            {
                                int k = axis.EndsWith("X") ? 0 : axis.EndsWith("Y") ? 1 : axis.EndsWith("Z") ? 2 : -1;
                                if (k < 0 || curve["KeyTime"]?.Numbers() is not { Length: > 0 } time || curve["KeyValueFloat"]?.Numbers() is not { Length: > 0 } value) continue;
                                xyz[k] = (time, value);
                                first = Math.Min(first, time[0]); last = Math.Max(last, time[^1]);
                            }
                            // Without a curve, the number in the curve node itself.
                            for (int k = 0; k < 3; k++)
                                if (xyz[k] == null && Setting(node, "d|" + "XYZ"[k]) is { Length: > 0 } d) xyz[k] = (new[] { 0.0 }, new[] { d[0] });
                            props[what] = xyz;
                        }
                    }
                if (curves.Count == 0) continue;
                if (Setting(stack, "LocalStart") is { Length: > 0 } ls && Setting(stack, "LocalStop") is { Length: > 0 } le && le[0] > ls[0]) (first, last) = (ls[0], le[0]);
                if (first == double.MaxValue) first = last = 0;
                double secs = (last - first) / TicksPerSecond;
                int frames = (int)Math.Clamp(Math.Round(secs * Animation.PerSecond) + 1, 1, 60 * Animation.PerSecond);
                var anim = new Animation { Name = Fresh(Called(stack)), Length = frames, Loop = true };
                foreach (var (b, props) in curves)
                {
                    var n = _things[_boneIds[b]];
                    Vector3? Get(string what, double t, string fallback, float otherwise)
                    {
                        if (!props.TryGetValue(what, out var xyz)) return null;
                        var v = Three(n, fallback, otherwise);
                        return new Vector3(xyz[0] is { } x ? Curve(x, t) : v.X, xyz[1] is { } y ? Curve(y, t) : v.Y, xyz[2] is { } z ? Curve(z, t) : v.Z);
                    }
                    var keys = new List<BoneKey>();
                    for (int f = 0; f < frames; f++)
                    {
                        double t = first + f * TicksPerSecond / Animation.PerSecond;
                        var (pt, pr, _) = Parts(Local(_boneIds[b], Get("Lcl Translation", t, "Lcl Translation", 0), Get("Lcl Rotation", t, "Lcl Rotation", 0), Get("Lcl Scaling", t, "Lcl Scaling", 1)));
                        // The same turn can be written two ways; keep the one next to the last, so it doesn't spin around.
                        if (keys.Count > 0 && Quaternion.Dot(keys[^1].R, pr) < 0) pr = -pr;
                        keys.Add(new(f, pr, pt));
                    }
                    var few = Fewer(keys, size);
                    var rest = rig.Bones[b];
                    if (few.Count == 1 && Same(few[0], new BoneKey(0, rest.R, rest.T), size)) continue;
                    anim.Tracks[b] = few;
                }
                if (anim.Tracks.Count > 0) rig.Animations.Add(anim);
            }

            string Fresh(string name)
            {
                name = name.Trim();
                if (name.Length == 0 || name.Equals("Take 001", StringComparison.OrdinalIgnoreCase) || name.Equals("mixamo.com", StringComparison.OrdinalIgnoreCase)) name = "animation";
                var n = name; int i = 2;
                while (rig.Animations.Any(a => a.Name == n)) n = $"{name} {i++}";
                return n;
            }
        }

        /// <summary>A curve's value at a time: straight lines between its keys.</summary>
        static float Curve((double[] Time, double[] Value) c, double t)
        {
            var (time, v) = c;
            int n = Math.Min(time.Length, v.Length);
            if (n == 0) return 0;
            if (t <= time[0] || n == 1) return (float)v[0];
            if (t >= time[n - 1]) return (float)v[n - 1];
            int i = Array.BinarySearch(time, 0, n, t);
            if (i >= 0) return (float)v[i];
            i = ~i;
            double w = (t - time[i - 1]) / (time[i] - time[i - 1]);
            return (float)(v[i - 1] + (v[i] - v[i - 1]) * w);
        }

        static bool Same(BoneKey a, BoneKey b, float size) => Math.Abs(Quaternion.Dot(a.R, b.R)) > 0.99999f && (a.T - b.T).Length() < size * 0.0005f;

        /// <summary>Leaves out keys that the ones around them make anyway.</summary>
        internal static List<BoneKey> Fewer(List<BoneKey> keys, float size)
        {
            if (keys.Count <= 2) return keys.Count == 2 && Same(keys[0], keys[1], size) ? new() { keys[0] } : keys;
            var o = new List<BoneKey> { keys[0] };
            for (int i = 1; i < keys.Count - 1; i++)
            {
                var (p, n) = (o[^1], keys[i + 1]);
                float w = (float)(keys[i].Frame - p.Frame) / (n.Frame - p.Frame);
                var guess = new BoneKey(keys[i].Frame, Quaternion.Slerp(p.R, n.R, w), Vector3.Lerp(p.T, n.T, w));
                if (!Same(guess, keys[i], size)) o.Add(keys[i]);
            }
            o.Add(keys[^1]);
            if (o.All(k => Same(k, o[0], size))) return new() { o[0] };
            return o;
        }

        /// <summary>Copies with fewer polygons, for far away. They're at the same place as the good one.</summary>
        bool Extra(object id, FbxNode n, HashSet<string> names)
        {
            var lod = Regex.Match(Called(n), @"^(.*_LOD)(\d+)(.*)$", RegexOptions.IgnoreCase);
            if (lod.Success && int.Parse(lod.Groups[2].Value.PadLeft(1, '0')[..Math.Min(4, lod.Groups[2].Length)]) > 0 && names.Contains(lod.Groups[1].Value + new string('0', lod.Groups[2].Length) + lod.Groups[3].Value)) return true;
            if (!_of.TryGetValue(id, out var up)) return false;
            foreach (var (p, _) in up)
                if (_things.TryGetValue(p, out var parent) && parent.Name == "Model" && Kind(parent) == "LodGroup") return !In(p, "Model").First().Id.Equals(id);
            return false;
        }

        /// <summary>Turns the file's directions into ours: y up, the front towards z.</summary>
        Matrix4x4 Axes()
        {
            var g = _root["GlobalSettings"] ?? _root["Objects"]?["GlobalSettings"];
            if (g == null) return Matrix4x4.Identity;
            int I(string name, int otherwise) => Setting(g, name) is { Length: > 0 } v ? (int)v[0] : otherwise;
            int x = I("CoordAxis", 0), y = I("UpAxis", 1), z = I("FrontAxis", 2);
            if (x is < 0 or > 2 || y is < 0 or > 2 || z is < 0 or > 2 || x == y || y == z || x == z) return Matrix4x4.Identity;
            var a = new float[3, 3];
            a[x, 0] = I("CoordAxisSign", 1) < 0 ? -1 : 1;
            a[y, 1] = I("UpAxisSign", 1) < 0 ? -1 : 1;
            a[z, 2] = I("FrontAxisSign", 1) < 0 ? -1 : 1;
            return new(a[0, 0], a[0, 1], a[0, 2], 0, a[1, 0], a[1, 1], a[1, 2], 0, a[2, 0], a[2, 1], a[2, 2], 0, 0, 0, 0, 1);
        }

        // ------------------------------------------------ places

        static Matrix4x4 Turned(Vector3 degrees, int order)
        {
            var r = degrees * (MathF.PI / 180);
            Matrix4x4 x = Matrix4x4.CreateRotationX(r.X), y = Matrix4x4.CreateRotationY(r.Y), z = Matrix4x4.CreateRotationZ(r.Z);
            return order switch { 1 => x * z * y, 2 => y * z * x, 3 => y * x * z, 4 => z * x * y, 5 => z * y * x, _ => x * y * z };
        }

        static Matrix4x4 Undo(Matrix4x4 m) => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity;

        Matrix4x4 Own(FbxNode n, Vector3? t = null, Vector3? r = null, Vector3? s = null)
        {
            static Matrix4x4 Move(Vector3 v) => Matrix4x4.CreateTranslation(v);
            Vector3 turn = Three(n, "RotationPivot"), size = Three(n, "ScalingPivot");
            bool active = Setting(n, "RotationActive") is { Length: > 0 } on && on[0] != 0;
            int order = active && Setting(n, "RotationOrder") is { Length: > 0 } o ? (int)o[0] : 0;
            var before = active ? Turned(Three(n, "PreRotation"), 0) : Matrix4x4.Identity;
            var after = active ? Undo(Turned(Three(n, "PostRotation"), 0)) : Matrix4x4.Identity;
            return Move(-size) * Matrix4x4.CreateScale(s ?? Three(n, "Lcl Scaling", 1)) * Move(size) * Move(Three(n, "ScalingOffset")) * Move(-turn) *
                after * Turned(r ?? Three(n, "Lcl Rotation"), order) * before * Move(turn) * Move(Three(n, "RotationOffset")) * Move(t ?? Three(n, "Lcl Translation"));
        }

        /// <summary>Where a model is, with everything it hangs on.</summary>
        Matrix4x4 Place(object id, int depth = 0)
        {
            if (_places.TryGetValue(id, out var m)) return m;
            if (depth > 500) throw new InvalidDataException("This FBX file goes around in circles.");
            m = Own(_things[id]);
            if (_of.TryGetValue(id, out var up))
                foreach (var (p, _) in up)
                    if (_things.TryGetValue(p, out var parent) && parent.Name == "Model") { m *= Place(p, depth + 1); break; }
            return _places[id] = m;
        }

        // ------------------------------------------------ shapes

        static Matrix4x4? Grid(FbxNode? n)
        {
            if (n?.Numbers() is not { Length: 16 } d) return null;
            var f = d.Select(x => (float)x).ToArray();
            return new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
        }

        /// <summary>Characters: every corner follows its bones, so the character stands the way it was saved.</summary>
        Vector3[]? Bent(object geometry, Vector3[] pos)
        {
            foreach (var (_, skin, _) in In(geometry, "Deformer"))
            {
                var sum = new Vector3[pos.Length];
                var weight = new float[pos.Length];
                foreach (var (c, cid, _) in In(skin, "Deformer"))
                {
                    if (c["Indexes"]?.Numbers() is not { } at || c["Weights"]?.Numbers() is not { } w || Grid(c["Transform"]) is not { } to) continue;
                    var bone = In(cid, "Model").Select(b => b.Id).FirstOrDefault();
                    if (bone == null) continue;
                    var m = to * Place(bone);
                    for (int i = 0; i < Math.Min(at.Length, w.Length); i++)
                    {
                        int v = (int)at[i];
                        if (v < 0 || v >= pos.Length || w[i] <= 0) continue;
                        sum[v] += Vector3.Transform(pos[v], m) * (float)w[i];
                        weight[v] += (float)w[i];
                    }
                }
                if (weight.All(x => x <= 0)) continue;
                for (int i = 0; i < sum.Length; i++) sum[i] = weight[i] > 1e-5f ? sum[i] / weight[i] : new(float.NaN);
                return sum;
            }
            return null;
        }

        /// <summary>A list that says something about corners, points or polygons: places in a picture, colors, materials.</summary>
        sealed class Layer
        {
            readonly double[] _values;
            readonly double[]? _index;
            readonly int _per;
            readonly string _how;
            public Layer(FbxNode n, string values, string index, int per)
            {
                _values = n[values]?.Numbers() ?? Array.Empty<double>();
                _how = n["MappingInformationType"]?.Text(0) ?? "";
                _index = n["ReferenceInformationType"]?.Text(0) is "IndexToDirect" or "Index" ? n[index]?.Numbers() : null;
                _per = per;
            }
            public bool Any => _values.Length >= _per;
            /// <summary>Where the values start, or -1.</summary>
            public int At(int corner, int point, int polygon)
            {
                int i = _how switch { "ByPolygonVertex" => corner, "ByVertice" or "ByVertex" => point, "ByPolygon" => polygon, "AllSame" => 0, _ => -1 };
                if (i < 0) return -1;
                if (_index != null) i = i < _index.Length ? (int)_index[i] : -1;
                return i >= 0 && (i + 1L) * _per <= _values.Length ? i * _per : -1;
            }
            public double this[int i] => _values[i];
            public bool Plain() => _values.Length > 0 && Enumerable.Range(0, _values.Length).All(i => i % _per == 3 || Math.Abs(_values[i] - _values[i % _per]) < 0.004);
        }

        void Mesh(object gid, FbxNode g, object id, FbxNode? model, Matrix4x4 axes)
        {
            if (g["Vertices"]?.Numbers() is not { } v || g["PolygonVertexIndex"]?.Numbers() is not { Length: > 0 } index) return;
            var pos = new Vector3[v.Length / 3];
            for (int i = 0; i < pos.Length; i++) pos[i] = new((float)v[i * 3], (float)v[i * 3 + 1], (float)v[i * 3 + 2]);

            var place = axes;
            if (model != null)
                place = Matrix4x4.CreateScale(Three(model, "GeometricScaling", 1)) * Turned(Three(model, "GeometricRotation"), 0) * Matrix4x4.CreateTranslation(Three(model, "GeometricTranslation")) * Place(id) * axes;
            var bent = Bent(gid, pos);
            int first = _m.Positions.Count;
            for (int i = 0; i < pos.Length; i++) _m.Positions.Add(bent != null && !float.IsNaN(bent[i].X) ? Vector3.Transform(bent[i], axes) : Vector3.Transform(pos[i], place));
            Follow(gid, id, pos.Length);
            bool flip = place.GetDeterminant() < 0;

            // New files connect materials to the model, and the shape has numbers into that list.
            var mats = In(id, "Material").Select(x => Material(x.Id, x.Thing)).ToArray();
            var loose = In(id, "Texture").Select(x => Picture(x.Id, x.Thing)).Where(i => i != null).ToArray();
            if (loose.Length > 0) // the old way: pictures belong to the model
            {
                if (mats.Length == 0) { _m.Materials.Add(new SourceMaterial { Name = "picture" }); mats = new[] { _m.Materials.Count - 1 }; }
                for (int i = 0; i < mats.Length; i++) if (_m.Materials[mats[i]] is { Image: null } mat) { mat.Image = loose[Math.Min(i, loose.Length - 1)]; mat.Color = 0xFFFFFF; }
            }
            var use = g["LayerElementMaterial"] is { } lm ? new Layer(lm, "Materials", "Materials", 1) : null;
            var useNumbers = g["LayerElementMaterial"]?["Materials"]?.Numbers();
            bool useEach = g["LayerElementMaterial"]?["MappingInformationType"]?.Text(0) == "ByPolygon";
            var uv = g["LayerElementUV"] is { } lu ? new Layer(lu, "UV", "UVIndex", 2) : null;
            var col = g["LayerElementColor"] is { } lc ? new Layer(lc, "Colors", "ColorIndex", 4) : null;
            if (use is { Any: false }) useNumbers = null;
            if (col != null && (!col.Any || col.Plain())) col = null; // one color everywhere is only there because the program always writes one
            var bare = new Dictionary<int, int>();

            var c = new List<(int V, Vector2 T)>();
            var paint = Vector3.Zero;
            int painted = 0, polygon = 0;
            for (int i = 0; i < index.Length; i++)
            {
                int p = (int)index[i];
                bool last = p < 0;
                if (last) p = ~p;
                if (p >= pos.Length) throw new InvalidDataException("This FBX file uses a corner that isn't in it, so it's damaged.");
                int t = uv?.At(i, p, polygon) ?? -1;
                c.Add((first + p, t < 0 ? default : new Vector2((float)uv![t], 1 - (float)uv[t + 1])));
                int k = col?.At(i, p, polygon) ?? -1;
                if (k >= 0) { paint += new Vector3((float)col![k], (float)col[k + 1], (float)col[k + 2]); painted++; }
                if (!last) continue;
                if (c.Count >= 3)
                {
                    int n = useNumbers == null ? 0 : (int)(useEach ? polygon < useNumbers.Length ? useNumbers[polygon] : 0 : useNumbers[0]);
                    int mat = mats.Length == 0 ? 0 : mats[n >= 0 && n < mats.Length ? n : 0];
                    if (painted > 0 && _m.Materials[mat].Image == null) mat = _painted.Of(Bare(mat), paint / painted);
                    if (flip) c.Reverse();
                    Fan(_m, c.ToArray(), mat);
                    Limit(_m);
                }
                c.Clear();
                paint = Vector3.Zero;
                painted = 0;
                polygon++;
            }

            // Painted models mostly have a gray material under the paint, which would only make it darker.
            int Bare(int mat)
            {
                if (bare.TryGetValue(mat, out int b)) return b;
                uint x = _m.Materials[mat].Color;
                if ((x & 255) != (x >> 8 & 255) || (x & 255) != x >> 16) return bare[mat] = mat;
                _m.Materials.Add(new SourceMaterial { Name = _m.Materials[mat].Name });
                return bare[mat] = _m.Materials.Count - 1;
            }
        }

        // ------------------------------------------------ colors and pictures

        int Material(object id, FbxNode n)
        {
            if (_materials.TryGetValue(id, out int i)) return i;
            var mat = new SourceMaterial { Name = Called(n), Color = 0xC8C8C8 };
            var c = Setting(n, "DiffuseColor") ?? Setting(n, "Diffuse") ?? Setting(n, "Maya|baseColor") ?? Setting(n, "Maya|base_color") ?? Setting(n, "3dsMax|Parameters|base_color");
            if (c is { Length: >= 3 })
            {
                // Blender writes how strong the light is, others write the color you see.
                double L(double v) => !_blender ? v : v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
                mat.Color = Rgb(L(c[0]), L(c[1]), L(c[2]));
            }
            static bool Colored(string place)
            {
                var p = place.ToLowerInvariant().Replace("_", "").Replace(" ", "");
                return (p.Contains("diffuse") && !p.Contains("rough") && !p.Contains("factor")) || p.Contains("basecolor") || p.Contains("colormap") || p.Contains("albedo");
            }
            var found = In(id, "Texture").Concat(In(id, "LayeredTexture").SelectMany(l => In(l.Id, "Texture").Select(t => (t.Thing, t.Id, l.Place)))).Where(t => Colored(t.Place));
            foreach (var (t, tid, _) in found)
                if (Picture(tid, t) is { } img) { mat.Image = img; mat.Color = 0xFFFFFF; break; }
            // Some programs forget to say which picture it is, but a picture with the material's name is right there.
            if (mat.Image == null && mat.Name.Length > 0 && mat.Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                foreach (var end in new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp" })
                    if (_near(mat.Name + end) is { } data && ModelLoader.Picture(data, mat.Name + end, _m) is { } img) { mat.Image = img; mat.Color = 0xFFFFFF; break; }
            _m.Materials.Add(mat);
            return _materials[id] = _m.Materials.Count - 1;
        }

        Img? Picture(object id, FbxNode n)
        {
            if (_pictures.TryGetValue(id, out var done)) return done;
            byte[]? data = null;
            var names = new List<string>();
            foreach (var t in In(id, "Video").Select(v => v.Thing).Prepend(n))
            {
                if (t["Content"] is { } c)
                {
                    var raw = c.Values.OfType<byte[]>().FirstOrDefault(b => b.Length > 0);
                    var text = string.Concat(c.Values.OfType<string>());
                    if (raw == null && text.Length > 0) try { raw = Convert.FromBase64String(text); } catch (FormatException) { }
                    data ??= raw;
                }
                foreach (var k in new[] { "RelativeFilename", "FileName", "Filename" }) if (t[k]?.Text(0) is { Length: > 0 } s) names.Add(s);
            }
            // The same picture may be in the file more than once.
            var name = names.Count == 0 ? Called(n) : names[0].Replace('\\', '/').Split('/')[^1];
            foreach (var s in names) data ??= _near(s);
            int warnings = _m.Warnings.Count;
            var img = ModelLoader.Picture(data, name, _m);
            for (int i = _m.Warnings.Count - 1; i >= warnings; i--) if (_m.Warnings.IndexOf(_m.Warnings[i]) < i) _m.Warnings.RemoveAt(i);
            return _pictures[id] = img;
        }
    }
}
