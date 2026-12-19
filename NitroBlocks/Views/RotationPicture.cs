using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NitroBlocks.Game;
using NitroBlocks.Images;

namespace NitroBlocks.Views;

/// <summary>A 3D character rotating around X, Y or Z, with the line it rotates around and an arrow that shows which way. It's worked out like in the game.</summary>
public sealed class RotationPicture : FrameworkElement
{
    internal const double Turn = 35, Tilt = 24, Zoom = 0.86;
    public static readonly uint[] Colors = { 0xE5483D, 0x2FA84F, 0x3D7DEB }; // X, Y, Z
    const double Long = 1.12; // how far the lines go
    static readonly (double X, double Y, double Z)[] Axes = { (1, 0, 0), (0, 1, 0), (0, 0, -1) }; // right, up, front
    readonly ModelRenderer _renderer;
    readonly int _axis; // -1 shows all three
    readonly double[] _angles = new double[3];

    /// <param name="axis">0 = X, 1 = Y, 2 = Z, -1 = all.</param>
    public RotationPicture(string model, int axis)
    {
        _renderer = new ModelRenderer(Models3D.Find(model)!);
        _axis = axis;
        Width = 256;
        Height = 192;
        LayoutTransform = new ScaleTransform(1.125, 1.125);
    }

    public int Axis => _axis;
    public double this[int axis] { get => _angles[axis]; set { if (_angles[axis] == value) return; _angles[axis] = value; InvalidateVisual(); } }

    static Point At(double x, double y, double z, double[]? pose, out double far)
    {
        var p = ModelRenderer.Project(x, y, z, Turn, Tilt, Zoom, pose);
        far = p.Far;
        return new(p.X, p.Y);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(0, 0, Width, Height);
        dc.PushClip(new RectangleGeometry(all, 8, 8));
        dc.DrawRectangle(BlockArt.Tone(0x46566E), null, all);
        var pose = ModelRenderer.Pose(_angles[0], _angles[1], _angles[2]);
        var shown = _axis < 0 ? new[] { 0, 1, 2 } : new[] { _axis };
        At(0, 0, 0, null, out double middle);
        // With one axis the line stays where it is. With all three they turn along with the model.
        var turned = _axis < 0 ? pose : null;
        // The half of the line behind the model is drawn before it, the other half after it.
        void Half(int i, int way, bool front)
        {
            var (x, y, z) = Axes[i];
            var end = At(x * Long * way, y * Long * way, z * Long * way, turned, out double far);
            if (far < middle != front) return;
            dc.DrawLine(new Pen(new SolidColorBrush(Of(i)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(x * 0.4 * way, y * 0.4 * way, z * 0.4 * way, turned, out _), end);
        }
        foreach (int i in shown) { Half(i, 1, false); Half(i, -1, false); }
        dc.DrawImage(ImageRenderer.ToBitmap(_renderer.Draw(Turn, Tilt, Zoom, pose)), all);
        foreach (int i in shown) { Half(i, 1, true); Half(i, -1, true); }
        if (_axis < 0) foreach (int i in shown) Letter(dc, i, At(Axes[i].X * Long, Axes[i].Y * Long, Axes[i].Z * Long, turned, out _));
        else
        {
            Arrow(dc, _axis);
            Letter(dc, _axis, new Point(22, 22));
            var t = new FormattedText($"{Math.Round(_angles[_axis]):0}°", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 15, Brushes.White, 1.25);
            dc.DrawText(t, new Point(38, 22 - t.Height / 2));
        }
        dc.Pop();
    }

    static Color Of(int i) => Color.FromRgb((byte)(Colors[i] >> 16), (byte)(Colors[i] >> 8), (byte)Colors[i]);

    static void Letter(DrawingContext dc, int i, Point at)
    {
        at = new(Math.Clamp(at.X, 12, 244), Math.Clamp(at.Y, 12, 180));
        dc.DrawEllipse(new SolidColorBrush(Of(i)), new Pen(Brushes.White, 1.5), at, 10, 10);
        var t = new FormattedText("XYZ"[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 13, Brushes.White, 1.25);
        dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
    }

    /// <summary>Where the arrow around an axis is after some degrees. It starts beside the axis and goes where the game would move it.</summary>
    static Point Ring(int axis, double degrees)
    {
        double r = 0.36, along = axis == 1 ? 0.98 : 0.86;
        var (x, y, z) = Axes[axis];
        return At(x * along, y * along + (axis == 1 ? 0 : r), z * along + (axis == 1 ? r : 0), ModelRenderer.Pose(axis == 0 ? degrees : 0, axis == 1 ? degrees : 0, axis == 2 ? degrees : 0), out _);
    }

    static void Arrow(DrawingContext dc, int axis)
    {
        const double from = 20, to = 290;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(Ring(axis, from), false, false);
            for (double d = from + 6; d <= to; d += 6) c.LineTo(Ring(axis, d), true, true);
        }
        var end = Ring(axis, to);
        var way = end - Ring(axis, to - 12);
        way.Normalize();
        var across = new Vector(-way.Y, way.X);
        var head = new StreamGeometry();
        using (var c = head.Open())
        {
            c.BeginFigure(end + way * 11, true, true);
            c.LineTo(end + across * 7, true, false);
            c.LineTo(end - across * 7, true, false);
        }
        var color = new SolidColorBrush(Of(axis));
        dc.DrawGeometry(null, new Pen(Brushes.White, 6.5), g);
        dc.DrawGeometry(Brushes.White, new Pen(Brushes.White, 3), head);
        dc.DrawGeometry(null, new Pen(color, 4), g);
        dc.DrawGeometry(color, null, head);
    }
}
