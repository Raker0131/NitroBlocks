using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>
/// The timeline under a character, like Blender's: picture numbers along the top, a blue line where you are, and a diamond for every key.
/// The top row has the keys of all bones, the one under it the picked bone's. Click or drag to go to a picture; drag a diamond to move keys.
/// </summary>
public sealed class DopeSheet : FrameworkElement
{
    public const double Ruler = 22, Row = 22, Label = 96;
    readonly Func<(Animation? Anim, double Frame, int Bone, string BoneName)> _state;
    readonly Action<double> _go;
    readonly Action _live, _moved;

    /// <summary>The picked key: row 0 is all bones, 1 the picked bone.</summary>
    public (int Row, int Frame)? Picked { get; set; }
    bool _scrub;
    int _from = -1;
    Dictionary<int, List<BoneKey>>? _before;

    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public DopeSheet(Func<(Animation?, double, int, string)> state, Action<double> go, Action live, Action moved)
    {
        (_state, _go, _live, _moved) = (state, go, live, moved);
        Height = Ruler + Row * 2 + 6;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Arrow;
        ClipToBounds = true;
    }

    double Left => Label + 10;
    double Wide => Math.Max(10, ActualWidth - Left - 12);
    double X(Animation a, double f) => Left + (f + 0.5) * Wide / a.Length;
    int FrameAt(Animation a, double x) => Math.Clamp((int)Math.Floor((x - Left) / Wide * a.Length), 0, a.Length - 1);
    static double RowY(int row) => Ruler + 3 + row * Row + Row / 2;

    IEnumerable<int> Keys(Animation a, int row, int bone) => row == 0 ? a.KeyFrames : bone >= 0 && a.Tracks.TryGetValue(bone, out var k) ? k.Select(x => x.Frame) : Enumerable.Empty<int>();

    FormattedText Text(string s, double size, Color c, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, new SolidColorBrush(c), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)), null, new Rect(0, 0, w, h));
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23)), null, new Rect(0, 0, w, Ruler));
        var (a, frame, bone, boneName) = _state();
        // The rows, with their names on the left.
        for (int r = 0; r < 2; r++)
        {
            dc.DrawRectangle(new SolidColorBrush(r == 0 ? Color.FromRgb(0x33, 0x33, 0x33) : Color.FromRgb(0x2F, 0x34, 0x38)), null, new Rect(0, RowY(r) - Row / 2, w, Row - 1));
        }
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)), null, new Rect(0, 0, Label, h));
        for (int r = 0; r < 2; r++)
        {
            var name = Text(r == 0 ? "All bones" : bone >= 0 ? boneName : "(pick a bone)", 11.5, r == 0 ? Color.FromRgb(0xD0, 0xD0, 0xD0) : Color.FromRgb(0x9C, 0xE8, 0xE8));
            name.MaxTextWidth = Label - 12;
            name.MaxLineCount = 1;
            name.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(name, new Point(8, RowY(r) - name.Height / 2));
        }
        if (a == null)
        {
            var t = Text("Pick an animation, or press New. Then turn bones to make keys.", 12, Color.FromRgb(0xA0, 0xA0, 0xA0));
            dc.DrawText(t, new Point(Left, Ruler + 10));
            return;
        }
        // Picture numbers, and lines down for every few pictures (like 1, 6, 11… or 1, 11, 21…).
        double per = Wide / a.Length;
        int step = new[] { 1, 2, 5, 10, 20, 50, 100, 200 }.First(s => s * per >= 30 || s == 200);
        var grid = new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), 1);
        for (int f = 0; f < a.Length; f = f == 0 && step > 1 ? step - 1 : f + step)
        {
            double x = Math.Round(X(a, f)) + 0.5;
            dc.DrawLine(grid, new Point(x, Ruler), new Point(x, h));
            var n = Text((f + 1).ToString(CultureInfo.InvariantCulture), 11, Color.FromRgb(0xA8, 0xA8, 0xA8));
            dc.DrawText(n, new Point(x - n.Width / 2, (Ruler - n.Height) / 2));
        }
        // The end of the animation.
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), null, new Rect(Left + Wide, Ruler, Math.Max(0, w - Left - Wide), h - Ruler));
        // Diamonds: white, the picked ones orange.
        var edge = new Pen(new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10)), 1);
        for (int r = 0; r < 2; r++)
            foreach (int f in Keys(a, r, bone))
            {
                bool on = Picked is { } p && p.Frame == f && (p.Row == r || p.Row == 0);
                Diamond(dc, new Point(X(a, f), RowY(r)), on ? Color.FromRgb(0xFF, 0xB5, 0x2E) : r == 1 ? Color.FromRgb(0xE8, 0xE8, 0xE8) : Color.FromRgb(0xC4, 0xC4, 0xC4), edge, r == 0 ? 5 : 5.5);
            }
        // Where you are: a blue line with the picture's number on top.
        double cx = Math.Round(X(a, Math.Round(frame))) + 0.5;
        var blue = Color.FromRgb(0x47, 0x72, 0xB3);
        dc.DrawLine(new Pen(new SolidColorBrush(blue), 2), new Point(cx, Ruler - 2), new Point(cx, h));
        var num = Text((Math.Round(frame) + 1).ToString(CultureInfo.InvariantCulture), 11.5, Colors.White, true);
        double bw = Math.Max(22, num.Width + 10);
        dc.DrawRoundedRectangle(new SolidColorBrush(blue), null, new Rect(cx - bw / 2, 2, bw, Ruler - 4), 4, 4);
        dc.DrawText(num, new Point(cx - num.Width / 2, (Ruler - num.Height) / 2));
    }

    static void Diamond(DrawingContext dc, Point c, Color fill, Pen edge, double r)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X, c.Y - r), true, true);
            x.LineTo(new Point(c.X + r, c.Y), true, false);
            x.LineTo(new Point(c.X, c.Y + r), true, false);
            x.LineTo(new Point(c.X - r, c.Y), true, false);
        }
        dc.DrawGeometry(new SolidColorBrush(fill), edge, g);
    }

    // ================================================================ the mouse

    (int Row, int Frame)? KeyAt(Point p)
    {
        var (a, _, bone, _) = _state();
        if (a == null) return null;
        for (int r = 0; r < 2; r++)
        {
            if (Math.Abs(p.Y - RowY(r)) > Row / 2) continue;
            foreach (int f in Keys(a, r, bone).OrderBy(f => Math.Abs(X(a, f) - p.X)))
                if (Math.Abs(X(a, f) - p.X) <= Math.Max(6, Wide / a.Length / 2)) return (r, f);
        }
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var (a, _, _, _) = _state();
        if (a == null) return;
        var p = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
        if (p.Y > Ruler && KeyAt(p) is { } k)
        {
            Picked = k;
            _from = k.Frame;
            _before = a.Tracks.ToDictionary(x => x.Key, x => x.Value.ToList());
            _go(k.Frame);
        }
        else
        {
            Picked = null;
            _scrub = true;
            _go(FrameAt(a, p.X));
        }
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var (a, _, bone, _) = _state();
        if (a == null || !IsMouseCaptured) return;
        int to = FrameAt(a, e.GetPosition(this).X);
        if (_scrub) { _go(to); InvalidateVisual(); return; }
        if (Picked is not { } k || _before == null || to == k.Frame) return;
        MoveKeys(a, k.Row, bone, to);
    }

    /// <summary>Moves the picked keys from where they were when the drag started to another picture (a key already there is replaced).</summary>
    void MoveKeys(Animation a, int row, int bone, int to)
    {
        a.Tracks.Clear();
        foreach (var (b, keys) in _before!) a.Tracks[b] = keys.ToList();
        foreach (var (b, keys) in a.Tracks)
        {
            if (row == 1 && b != bone) continue;
            int i = keys.FindIndex(x => x.Frame == _from);
            if (i < 0) continue;
            var key = keys[i] with { Frame = to };
            keys.RemoveAt(i);
            keys.RemoveAll(x => x.Frame == to);
            keys.Add(key);
            keys.Sort((x, y) => x.Frame.CompareTo(y.Frame));
        }
        Picked = (row, to);
        _go(to);
        _live();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool moved = !_scrub && _before != null && Picked is { } k && k.Frame != _from;
        _scrub = false;
        _before = null;
        ReleaseMouseCapture();
        if (moved) _moved();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { _scrub = false; }

    // ---- for the tests
    internal Point KeyPointForTest(int row, int frame) { var a = _state().Anim!; return new Point(X(a, frame), RowY(row)); }
    internal void DragForTest(Point from, Point to)
    {
        var a = _state().Anim;
        if (a == null) return;
        if (KeyAt(from) is { } k)
        {
            Picked = k;
            _from = k.Frame;
            _before = a.Tracks.ToDictionary(x => x.Key, x => x.Value.ToList());
            MoveKeys(a, k.Row, _state().Bone, FrameAt(a, to.X));
            _before = null;
            if (Picked is { } p && p.Frame != _from) _moved();
        }
        else { Picked = null; _go(FrameAt(a, to.X)); InvalidateVisual(); }
    }
}
