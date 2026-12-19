using System.IO;
using System.Numerics;

namespace NitroBlocks.Game;

/// <summary>A bone of a character: where it is compared to the bone it hangs on, when it's standing still.</summary>
public sealed class Bone
{
    public string Name { get; set; } = "";
    /// <summary>The bone it hangs on, or -1. Always earlier in the list.</summary>
    public int Parent { get; set; } = -1;
    public Vector3 T { get; set; }
    public Quaternion R { get; set; } = Quaternion.Identity;
    public Vector3 S { get; set; } = Vector3.One;
    public Bone Copy() => (Bone)MemberwiseClone();
}

/// <summary>How a bone is at one picture of an animation. Between keys it turns and moves smoothly.</summary>
public readonly record struct BoneKey(int Frame, Quaternion R, Vector3 T);

/// <summary>An animation: for some bones, keys at some of its pictures. 30 pictures are a second.</summary>
public sealed class Animation
{
    public const int PerSecond = 30;
    public string Name { get; set; } = "";
    /// <summary>How many pictures long, at least 1.</summary>
    public int Length { get; set; } = 30;
    public bool Loop { get; set; } = true;
    public Dictionary<int, List<BoneKey>> Tracks { get; } = new();

    public Animation Copy()
    {
        var a = new Animation { Name = Name, Length = Length, Loop = Loop };
        foreach (var (b, keys) in Tracks) a.Tracks[b] = keys.ToList();
        return a;
    }

    /// <summary>Puts a key in (or replaces the one at that picture).</summary>
    public void SetKey(int bone, BoneKey k)
    {
        if (!Tracks.TryGetValue(bone, out var keys)) Tracks[bone] = keys = new();
        keys.RemoveAll(x => x.Frame == k.Frame);
        keys.Add(k);
        keys.Sort((a, b) => a.Frame.CompareTo(b.Frame));
    }

    public bool RemoveKey(int bone, int frame)
    {
        if (!Tracks.TryGetValue(bone, out var keys) || keys.RemoveAll(x => x.Frame == frame) == 0) return false;
        if (keys.Count == 0) Tracks.Remove(bone);
        return true;
    }

    /// <summary>The pictures that have a key for any bone.</summary>
    public IEnumerable<int> KeyFrames => Tracks.Values.SelectMany(k => k.Select(x => x.Frame)).Distinct().Order();
}

/// <summary>
/// The skeleton of a character, and its animations. Every corner of the model follows one bone (<see cref="Model3D.Face.B"/>),
/// the way DS games do it: the 3D chip keeps a place for each bone in its matrix memory, and the drawing list says which one each corner uses.
/// </summary>
public sealed class Rig
{
    /// <summary>The 3D chip has 31 places for matrices. Pushing takes the first two, the model itself is in the third.</summary>
    public const int MostBones = 28, FirstSlot = 3, PlainSlot = 2;

    public List<Bone> Bones { get; } = new();
    public List<Animation> Animations { get; } = new();
    /// <summary>From where the bones are (the file's world) to where the model's corners are.</summary>
    public Matrix4x4 Space { get; set; } = Matrix4x4.Identity;

    public Rig Copy()
    {
        var r = new Rig { Space = Space };
        r.Bones.AddRange(Bones.Select(b => b.Copy()));
        r.Animations.AddRange(Animations.Select(a => a.Copy()));
        return r;
    }

    public int Find(string name) => Bones.FindIndex(b => b.Name == name);
    public Animation? FindAnimation(string name) => Animations.Find(a => a.Name == name);

    public static Matrix4x4 Make(Vector3 t, Quaternion r, Vector3 s) => Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(r)) * Matrix4x4.CreateTranslation(t);

    /// <summary>How a bone is turned and moved at a picture of an animation (null: standing still).</summary>
    public (Quaternion R, Vector3 T) At(Animation? a, int bone, double frame)
    {
        var b = Bones[bone];
        if (a == null || !a.Tracks.TryGetValue(bone, out var keys) || keys.Count == 0) return (b.R, b.T);
        if (frame <= keys[0].Frame) return (keys[0].R, keys[0].T);
        var last = keys[^1];
        if (frame >= last.Frame)
        {
            // Looping: from the last key back to the first, over the rest of the animation.
            if (!a.Loop || keys.Count < 2 || keys[0].Frame != 0 || last.Frame >= a.Length) return (last.R, last.T);
            double t = (frame - last.Frame) / (a.Length - last.Frame);
            return (Quaternion.Slerp(last.R, keys[0].R, (float)t), Vector3.Lerp(last.T, keys[0].T, (float)t));
        }
        int k = keys.FindLastIndex(x => x.Frame <= frame);
        var (p, n) = (keys[k], keys[k + 1]);
        float w = (float)((frame - p.Frame) / (n.Frame - p.Frame));
        return (Quaternion.Slerp(p.R, n.R, w), Vector3.Lerp(p.T, n.T, w));
    }

    /// <summary>Where every bone is in the file's world.</summary>
    public Matrix4x4[] Globals(Animation? a, double frame)
    {
        var g = new Matrix4x4[Bones.Count];
        for (int i = 0; i < g.Length; i++)
        {
            var (r, t) = At(a, i, frame);
            var own = Make(t, r, Bones[i].S);
            int p = Bones[i].Parent;
            g[i] = p >= 0 && p < i ? own * g[p] : own;
        }
        return g;
    }

    Matrix4x4[]? _restUndone;
    /// <summary>Forget what was worked out, after a bone changed.</summary>
    public void Changed() => _restUndone = null;

    /// <summary>For every bone: how its corners move from standing still to this picture, in the model's own space.</summary>
    public Matrix4x4[] Skin(Animation? a, double frame)
    {
        _restUndone ??= Globals(null, 0).Select(m => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity).ToArray();
        var now = Globals(a, frame);
        Matrix4x4.Invert(Space, out var back);
        var s = new Matrix4x4[now.Length];
        for (int i = 0; i < s.Length; i++) s[i] = back * _restUndone[i] * now[i] * Space;
        return s;
    }

    /// <summary>The bones that corners use, in the order of their places in the 3D chip.</summary>
    public static int[] Used(IEnumerable<Model3D.Face> faces) => faces.Where(f => f.B != null).SelectMany(f => f.B!).Where(b => b >= 0).Distinct().Order().ToArray();

    /// <summary>
    /// An animation for the DS: for every picture and every used bone, a 4×3 matrix as 12 numbers of 16 bits.
    /// The turning part has 12 bits after the point, the moving part 8 (the engine shifts it by 4). <paramref name="list"/> goes from the model's space to its drawing list's.
    /// </summary>
    public short[] DsFrames(Animation a, int[] used, Matrix4x4 list)
    {
        Matrix4x4.Invert(list, out var back);
        var o = new short[a.Length * used.Length * 12];
        int at = 0;
        static short F(float v, float one) => (short)Math.Clamp((int)MathF.Round(v * one), short.MinValue, short.MaxValue);
        for (int f = 0; f < a.Length; f++)
        {
            var skin = Skin(a, f);
            foreach (int b in used)
            {
                var m = back * skin[b] * list;
                foreach (var v in new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33 }) o[at++] = F(v, 4096);
                o[at++] = F(m.M41, 256); o[at++] = F(m.M42, 256); o[at++] = F(m.M43, 256);
            }
        }
        return o;
    }

    // ================================================================ turning by degrees, for the editor

    /// <summary>A turn of X, then Y, then Z degrees around the bone's own lines.</summary>
    public static Quaternion Turn(double x, double y, double z)
    {
        const double d = Math.PI / 180;
        var m = Matrix4x4.CreateRotationX((float)(x * d)) * Matrix4x4.CreateRotationY((float)(y * d)) * Matrix4x4.CreateRotationZ((float)(z * d));
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    /// <summary>The other way round: the X, Y and Z degrees of a turn.</summary>
    public static (double X, double Y, double Z) Degrees(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        double y = Math.Asin(Math.Clamp(-m.M13, -1, 1)), x, z;
        if (Math.Abs(m.M13) < 0.9999) { x = Math.Atan2(m.M23, m.M33); z = Math.Atan2(m.M12, m.M11); }
        else { x = Math.Atan2(-m.M32, m.M22); z = 0; }
        const double r = 180 / Math.PI;
        return (Math.Round(x * r, 1), Math.Round(y * r, 1), Math.Round(z * r, 1));
    }

    /// <summary>The bone's turn at a picture, as degrees away from how it stands still.</summary>
    public (double X, double Y, double Z) Away(Animation? a, int bone, double frame)
    {
        var (r, _) = At(a, bone, frame);
        var rel = Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(Quaternion.Normalize(Bones[bone].R)));
        return Degrees(Quaternion.CreateFromRotationMatrix(rel));
    }

    /// <summary>The bone turned this many degrees away from how it stands still.</summary>
    public Quaternion Turned(int bone, double x, double y, double z) =>
        Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(Turn(x, y, z)) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Bones[bone].R))));

    // ================================================================ saving

    public void Write(BinaryWriter w)
    {
        void M(Matrix4x4 m) { foreach (var v in new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }) w.Write(v); }
        void V(Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        void Q(Quaternion q) { w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W); }
        M(Space);
        w.Write(Bones.Count);
        foreach (var b in Bones) { w.Write(b.Name); w.Write(b.Parent); V(b.T); Q(b.R); V(b.S); }
        w.Write(Animations.Count);
        foreach (var a in Animations)
        {
            w.Write(a.Name); w.Write(a.Length); w.Write(a.Loop);
            w.Write(a.Tracks.Count);
            foreach (var (bone, keys) in a.Tracks)
            {
                w.Write(bone); w.Write(keys.Count);
                foreach (var k in keys) { w.Write(k.Frame); Q(k.R); V(k.T); }
            }
        }
    }

    public static Rig Read(BinaryReader r)
    {
        float F() { var v = r.ReadSingle(); if (!float.IsFinite(v)) throw new InvalidDataException("bone"); return v; }
        Vector3 V() => new(F(), F(), F());
        Quaternion Q() => new(F(), F(), F(), F());
        var rig = new Rig { Space = new(F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F(), F()) };
        int bones = r.ReadInt32();
        if (bones is < 0 or > 1000) throw new InvalidDataException("bones");
        for (int i = 0; i < bones; i++)
        {
            var b = new Bone { Name = r.ReadString(), Parent = r.ReadInt32(), T = V(), R = Q(), S = V() };
            if (b.Parent >= i) throw new InvalidDataException("bones");
            rig.Bones.Add(b);
        }
        int anims = r.ReadInt32();
        if (anims is < 0 or > 1000) throw new InvalidDataException("animations");
        for (int i = 0; i < anims; i++)
        {
            var a = new Animation { Name = r.ReadString(), Length = r.ReadInt32(), Loop = r.ReadBoolean() };
            if (a.Length is < 1 or > 100_000) throw new InvalidDataException("animation");
            int tracks = r.ReadInt32();
            if (tracks < 0 || tracks > bones) throw new InvalidDataException("animation");
            for (int t = 0; t < tracks; t++)
            {
                int bone = r.ReadInt32(), n = r.ReadInt32();
                if (bone < 0 || bone >= bones || n is < 0 or > 100_000) throw new InvalidDataException("animation");
                var keys = new List<BoneKey>(n);
                for (int k = 0; k < n; k++) keys.Add(new(r.ReadInt32(), Q(), V()));
                a.Tracks[bone] = keys;
            }
            rig.Animations.Add(a);
        }
        return rig;
    }
}
