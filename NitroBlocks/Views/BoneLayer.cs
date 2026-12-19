using System.Numerics;
using System.Windows;
using System.Windows.Media;
using NitroBlocks.Game;
using WPoint = System.Windows.Point;

namespace NitroBlocks.Views;

/// <summary>
/// A character's bones over the model, like in Blender's pose mode: a click picks a bone, and the picked one gets three rings
/// (red X, green Y, blue Z, around the bone's own lines) and a white one (around the line you look along). Dragging a ring turns the bone.
/// </summary>
public sealed class BoneLayer : FrameworkElement, IViewLayer
{
    readonly ModelViewer _view;
    readonly Func<(Rig? Rig, Animation? Anim, double Frame, int Bone)> _state;
    readonly Action<int> _pick;
    readonly Action<Vector3, double> _rotate;
    readonly Action _done;

    // What a drag holds on to: the ring's line (in the model's space) and the angle around the bone where the mouse was.
    Vector3 _axis;
    double _angle, _sign;
    bool _turning;
    public int Hovered { get; private set; } = -1;

    static readonly Color[] RingColors = { Color.FromRgb(0xFF, 0x33, 0x52), Color.FromRgb(0x8B, 0xDC, 0x00), Color.FromRgb(0x28, 0x90, 0xFF), Color.FromRgb(0xF0, 0xF0, 0xF0) };

    public BoneLayer(ModelViewer view, Func<(Rig?, Animation?, double, int)> state, Action<int> pick, Action<Vector3, double> rotate, Action done)
    {
        (_view, _state, _pick, _rotate, _done) = (view, state, pick, rotate, done);
        Width = 256;
        Height = 192;
    }

    // ================================================================ where things are

    sealed record Shape(int Bone, Vector3 Head, Vector3 Tail, WPoint[] Points, double[] Far, double Near);

    Model3D? Model => _view.Shown;

    /// <summary>A point of the model's space in the picture, and how far away it is.</summary>
    (WPoint P, double Far) At(Vector3 v)
    {
        var m = Model!;
        float r = Math.Max(0.0001f, m.Radius);
        var n = (v - m.Middle) / r;
        var (x, y, far) = ModelRenderer.Project(n.X, n.Y, n.Z, _view.Turn, _view.Tilt, _view.Zoom);
        return (new WPoint(x, y), far);
    }

    /// <summary>Every bone as a Blender-like shape: thin at the head, wider a tenth of the way, to a point at the tail.</summary>
    List<Shape> Shapes(Rig rig, Animation? a, double frame, out Matrix4x4[] where)
    {
        var g = rig.Globals(a, frame);
        where = g.Select(x => x * rig.Space).ToArray();
        var heads = where.Select(m => m.Translation).ToArray();
        var list = new List<Shape>();
        float size = Model!.Radius;
        for (int i = 0; i < heads.Length; i++)
        {
            var head = heads[i];
            var kids = Enumerable.Range(0, heads.Length).Where(k => rig.Bones[k].Parent == i && (heads[k] - head).Length() > size * 0.01f).ToList();
            Vector3 tail;
            if (kids.Count > 0) tail = kids.Select(k => heads[k]).Aggregate(Vector3.Zero, (s, h) => s + h) / kids.Count;
            else if (rig.Bones[i].Parent is int p and >= 0 && (head - heads[p]).Length() > size * 0.01f) tail = head + (head - heads[p]) * 0.5f;
            else tail = head + Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, where[i]) + new Vector3(0, 1e-6f, 0)) * size * 0.2f;
            var dir = tail - head;
            float len = dir.Length();
            if (len < 1e-6f) continue;
            dir /= len;
            var side = Vector3.Normalize(Vector3.Cross(dir, Math.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var up = Vector3.Cross(side, dir);
            float w = len * 0.1f;
            var mid = head + dir * len * 0.1f;
            var corners = new[] { head, tail, mid + side * w, mid + up * w, mid - side * w, mid - up * w };
            var proj = corners.Select(At).ToArray();
            list.Add(new Shape(i, head, tail, proj.Select(x => x.P).ToArray(), proj.Select(x => x.Far).ToArray(), proj.Min(x => x.Far)));
        }
        return list;
    }

    /// <summary>The 8 faces of a bone shape: corners 0 (head) and 1 (tail), each with two of the four around the middle.</summary>
    static readonly int[][] Faces = { new[] { 0, 2, 3 }, new[] { 0, 3, 4 }, new[] { 0, 4, 5 }, new[] { 0, 5, 2 }, new[] { 1, 3, 2 }, new[] { 1, 4, 3 }, new[] { 1, 5, 4 }, new[] { 1, 2, 5 } };

    /// <summary>The rings of the picked bone: 0 X, 1 Y, 2 Z (its own lines), 3 the line you look along. Each is its line and its points in the picture.</summary>
    List<(Vector3 Axis, WPoint[] Points, double[] Far)> Rings(Matrix4x4 bone, out WPoint middle, out double middleFar)
    {
        var head = bone.Translation;
        (middle, middleFar) = At(head);
        float radius = Model!.Radius * 0.3f / (float)_view.Zoom;
        var rings = new List<(Vector3, WPoint[], double[])>();
        double a = _view.Turn * Math.PI / 180, t = _view.Tilt * Math.PI / 180;
        var toYou = Vector3.Normalize(new Vector3((float)(-Math.Cos(t) * Math.Sin(a)), (float)Math.Sin(t), (float)(Math.Cos(t) * Math.Cos(a))));
        for (int k = 0; k < 4; k++)
        {
            var axis = k == 3 ? toYou : Vector3.Normalize(Vector3.TransformNormal(k == 0 ? Vector3.UnitX : k == 1 ? Vector3.UnitY : Vector3.UnitZ, bone));
            var u = Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var v = Vector3.Cross(axis, u);
            float rr = k == 3 ? radius * 1.25f : radius;
            var pts = Enumerable.Range(0, 49).Select(i => { double q = i * Math.PI * 2 / 48; return At(head + (u * (float)Math.Cos(q) + v * (float)Math.Sin(q)) * rr); }).ToArray();
            rings.Add((axis, pts.Select(x => x.P).ToArray(), pts.Select(x => x.Far).ToArray()));
        }
        return rings;
    }

    // ================================================================ drawing

    protected override void OnRender(DrawingContext dc)
    {
        var (rig, anim, frame, picked) = _state();
        if (rig == null || Model == null) return;
        var shapes = Shapes(rig, anim, frame, out var where);
        var line = new Pen(new SolidColorBrush(Color.FromArgb(230, 20, 20, 20)), 0.5);
        var lineOn = new Pen(new SolidColorBrush(Color.FromRgb(0x20, 0x70, 0x78)), 0.6);
        Brush Fill(bool on, bool hover, double shade) => new SolidColorBrush(on ? Lerp(Color.FromRgb(0x9C, 0xE8, 0xE8), shade)
            : hover ? Lerp(Color.FromRgb(0xC8, 0xC8, 0xC8), shade) : Lerp(Color.FromRgb(0x96, 0x96, 0x96), shade));
        static Color Lerp(Color c, double s) => Color.FromArgb(235, (byte)(c.R * s), (byte)(c.G * s), (byte)(c.B * s));

        // The far bones first; the picked one last, so it's on top.
        foreach (var s in shapes.OrderBy(s => s.Bone == picked).ThenByDescending(s => s.Near))
        {
            bool on = s.Bone == picked;
            foreach (var f in Faces.OrderByDescending(f => f.Average(i => s.Far[i])))
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(s.Points[f[0]], true, true);
                    c.LineTo(s.Points[f[1]], true, false);
                    c.LineTo(s.Points[f[2]], true, false);
                }
                // Faces that look up get lighter, like in Blender's solid view.
                double shade = 0.78 + 0.22 * Math.Clamp((s.Points[f[0]].Y + s.Points[f[1]].Y + s.Points[f[2]].Y) / 3 < s.Points[0].Y ? 1 : 0.5, 0, 1);
                dc.DrawGeometry(Fill(on, s.Bone == Hovered, shade), on ? lineOn : line, g);
            }
            foreach (int end in new[] { 0, 1 })
                dc.DrawEllipse(new SolidColorBrush(on ? Color.FromRgb(0xB8, 0xF4, 0xF4) : Color.FromRgb(0xB4, 0xB4, 0xB4)), on ? lineOn : line, s.Points[end], 1.6, 1.6);
        }
        if (picked < 0 || picked >= where.Length) return;

        var rings = Rings(where[picked], out var middle, out var middleFar);
        for (int k = 3; k >= 0; k--)
        {
            var (_, pts, far) = rings[k];
            var color = RingColors[k];
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                // The half of a ring that's behind the bone is fainter.
                bool behind = k < 3 && (far[i] + far[i + 1]) / 2 > middleFar;
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(behind ? (byte)90 : (byte)255, color.R, color.G, color.B)), k == 3 ? 1.1 : 1.6), pts[i], pts[i + 1]);
            }
        }
        dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), 0.6), middle, 2.4, 2.4);
    }

    // ================================================================ the mouse

    static double Distance(WPoint p, WPoint a, WPoint b)
    {
        var ab = b - a;
        double t = ab.LengthSquared < 1e-9 ? 0 : Math.Clamp(((p - a) * ab) / ab.LengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    static bool Inside(WPoint p, WPoint a, WPoint b, WPoint c)
    {
        static double S(WPoint p, WPoint a, WPoint b) => (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        double d1 = S(p, a, b), d2 = S(p, b, c), d3 = S(p, c, a);
        return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
    }

    /// <summary>Which ring is under a point (0–3), or -1.</summary>
    int RingAt(WPoint p, out WPoint middle, out Vector3 axis, out WPoint[] ringPoints, out Vector3 head)
    {
        middle = default; axis = default; ringPoints = Array.Empty<WPoint>(); head = default;
        var (rig, anim, frame, picked) = _state();
        if (rig == null || Model == null || picked < 0 || picked >= rig.Bones.Count) return -1;
        Shapes(rig, anim, frame, out var where);
        var rings = Rings(where[picked], out middle, out _);
        head = where[picked].Translation;
        int best = -1;
        double bestD = 3.5;
        for (int k = 0; k < 4; k++)
            for (int i = 0; i + 1 < rings[k].Points.Length; i++)
                if (Distance(p, rings[k].Points[i], rings[k].Points[i + 1]) is var d && d < bestD) { bestD = d; best = k; }
        if (best >= 0) { axis = rings[best].Axis; ringPoints = rings[best].Points; }
        return best;
    }

    /// <summary>The bone under a point (the nearest one), or -1.</summary>
    int BoneAt(WPoint p)
    {
        var (rig, anim, frame, _) = _state();
        if (rig == null || Model == null) return -1;
        foreach (var s in Shapes(rig, anim, frame, out _).OrderBy(s => s.Near))
            if (Faces.Any(f => Inside(p, s.Points[f[0]], s.Points[f[1]], s.Points[f[2]])) || Distance(p, s.Points[0], s.Points[1]) < 2.5) return s.Bone;
        return -1;
    }

    public bool Over(WPoint p)
    {
        int was = Hovered;
        Hovered = RingAt(p, out _, out _, out _, out _) >= 0 ? -1 : BoneAt(p);
        if (Hovered != was) InvalidateVisual();
        return Hovered >= 0 || RingAt(p, out _, out _, out _, out _) >= 0;
    }

    public bool Press(WPoint p)
    {
        if (RingAt(p, out var middle, out var axis, out _, out var head) >= 0)
        {
            _turning = true;
            _axis = axis;
            _angle = Math.Atan2(p.Y - middle.Y, p.X - middle.X);
            // Which way the bone turns when the mouse goes around: try a little turn and see which way a point on the ring goes in the picture.
            var u = Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)) * Model!.Radius * 0.3f;
            var q = Vector3.Transform(u, Matrix4x4.CreateFromAxisAngle(axis, 0.05f));
            var (a0, _) = At(head + u);
            var (a1, _) = At(head + q);
            double d = Math.Atan2(a1.Y - middle.Y, a1.X - middle.X) - Math.Atan2(a0.Y - middle.Y, a0.X - middle.X);
            d = Math.IEEERemainder(d, Math.PI * 2);
            _sign = d >= 0 ? 1 : -1;
            return true;
        }
        int b = BoneAt(p);
        if (b < 0) return false;
        _pick(b);
        InvalidateVisual();
        return true;
    }

    public void Drag(WPoint p)
    {
        if (!_turning) return;
        var (rig, anim, frame, picked) = _state();
        if (rig == null || picked < 0) return;
        Shapes(rig, anim, frame, out var where);
        var (middle, _) = At(where[picked].Translation);
        double now = Math.Atan2(p.Y - middle.Y, p.X - middle.X);
        double d = Math.IEEERemainder(now - _angle, Math.PI * 2);
        _angle = now;
        if (Math.Abs(d) > 1e-6) _rotate(_axis, d * _sign);
    }

    public void Release()
    {
        if (_turning) _done();
        _turning = false;
    }

    // ---- for the tests
    internal WPoint? RingPointForTest(int ring)
    {
        var (rig, anim, frame, picked) = _state();
        if (rig == null || picked < 0) return null;
        Shapes(rig, anim, frame, out var where);
        var pts = Rings(where[picked], out _, out _)[ring].Points;
        // A point of the ring in front, away from the others.
        return pts.Select((x, i) => (x, i)).Where(x => x.i % 6 == 0).Select(x => x.x).FirstOrDefault(x => RingAtTest(x) == ring);
        int RingAtTest(WPoint x) => RingAt(x, out _, out _, out _, out _);
    }
    internal WPoint? BonePointForTest(int bone)
    {
        var (rig, anim, frame, _) = _state();
        if (rig == null) return null;
        var s = Shapes(rig, anim, frame, out _).FirstOrDefault(x => x.Bone == bone);
        if (s == null) return null;
        var mid = new WPoint((s.Points[0].X * 0.6 + s.Points[1].X * 0.4), (s.Points[0].Y * 0.6 + s.Points[1].Y * 0.4));
        return BoneAt(mid) == bone ? mid : null;
    }
    internal WPoint? HeadForTest(int bone)
    {
        var (rig, anim, frame, _) = _state();
        if (rig == null) return null;
        return Shapes(rig, anim, frame, out _).FirstOrDefault(x => x.Bone == bone)?.Points[0];
    }
}
