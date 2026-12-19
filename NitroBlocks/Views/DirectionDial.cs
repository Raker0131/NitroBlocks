using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NitroBlocks.Views;

/// <summary>
/// The little menu under the Direction box: a dial to drag the direction with, and how the picture turns
/// (all around, only left and right, or not at all).
/// </summary>
public sealed class DirectionDial
{
    const double R = 70;
    readonly Popup _pop;
    readonly Canvas _dial = new() { Width = 2 * R + 30, Height = 2 * R + 30, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Path _wedge = new() { Fill = Theme.MainSoft, Stroke = Theme.Main, StrokeThickness = 1.5 };
    readonly Line _hand = new() { Stroke = Theme.Main, StrokeThickness = 2 };
    readonly Border _knob = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Theme.Main, BorderBrush = Theme.OnMain, BorderThickness = new Thickness(2) };
    readonly RotateTransform _knobTurn = new();
    readonly Border[] _styles = new Border[3];
    double _dir;
    int _rot;

    /// <summary>While dragging, and when let go (one step for Undo).</summary>
    public event Action<double>? Turning, Turned;
    /// <summary>0 all around, 1 left-right, 2 don't rotate.</summary>
    public event Action<int>? Style;
    public bool IsOpen => _pop.IsOpen;
    internal double DirectionForTest => _dir;
    internal int StyleForTest => _rot;

    public DirectionDial(FrameworkElement under)
    {
        double c = _dial.Width / 2;
        _dial.Children.Add(Place(new Ellipse { Width = 2 * R, Height = 2 * R, Fill = Theme.Tone(0xEEF0F5), Stroke = Theme.Tone(0xCDD2DC), StrokeThickness = 1 }, c - R, c - R));
        for (int a = 0; a < 360; a += 15)
        {
            double t = a * Math.PI / 180, inner = a % 90 == 0 ? R - 12 : R - 6;
            _dial.Children.Add(new Line { X1 = c + Math.Sin(t) * inner, Y1 = c - Math.Cos(t) * inner, X2 = c + Math.Sin(t) * (R - 2), Y2 = c - Math.Cos(t) * (R - 2), Stroke = Theme.Tone(0xB4BAC6), StrokeThickness = a % 90 == 0 ? 1.6 : 1 });
        }
        _dial.Children.Add(_wedge);
        _dial.Children.Add(_hand);
        _dial.Children.Add(Place(new Ellipse { Width = 6, Height = 6, Fill = Theme.Main }, c - 3, c - 3));
        _knob.Child = new TextBlock { Text = "\uE72A", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Foreground = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _knobTurn, RenderTransformOrigin = new Point(0.5, 0.5) };
        _dial.Children.Add(_knob);
        _dial.MouseLeftButtonDown += (_, e) => { _dial.CaptureMouse(); Drag(e.GetPosition(_dial)); e.Handled = true; };
        _dial.MouseMove += (_, e) => { if (_dial.IsMouseCaptured) Drag(e.GetPosition(_dial)); };
        _dial.MouseLeftButtonUp += (_, e) => { if (!_dial.IsMouseCaptured) return; _dial.ReleaseMouseCapture(); Turned?.Invoke(_dir); e.Handled = true; };
        _dial.MouseWheel += (_, e) => { Set(Wrap(Math.Round(_dir) + Math.Sign(e.Delta) * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 15 : 1))); Turned?.Invoke(_dir); e.Handled = true; };

        var styles = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        string[] glyphs = { "\uE7AD", "\uE8AB", "\uE7AD" };
        string[] tips = { "All around: the picture turns with the direction", "Left-right: the picture only looks left or right", "Don't rotate: the picture stays the way it is" };
        for (int i = 0; i < 3; i++)
        {
            int k = i;
            var g = new Grid { Children = { new TextBlock { Text = glyphs[i], FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } };
            if (i == 2) g.Children.Add(new Line { X1 = 13, Y1 = 22, X2 = 27, Y2 = 8, Stroke = Theme.Tone(0x8A90A0), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            var b = _styles[i] = new Border
            {
                Width = 40, Height = 30, Cursor = Cursors.Hand, ToolTip = tips[i], Child = g, BorderBrush = Theme.Tone(0xCDD2DC), BorderThickness = new Thickness(i == 0 ? 1 : 0, 1, 1, 1),
                CornerRadius = i == 0 ? new CornerRadius(8, 0, 0, 8) : i == 2 ? new CornerRadius(0, 8, 8, 0) : new CornerRadius(0),
            };
            b.MouseLeftButtonUp += (_, e) => { ShowStyle(k); Style?.Invoke(k); e.Handled = true; };
            styles.Children.Add(b);
        }

        _pop = new Popup
        {
            PlacementTarget = under, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Background = Theme.Tone(0xFFFFFF), BorderBrush = Theme.Tone(0xCDD2DC), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.3 },
                Child = new StackPanel { Children = { _dial, styles } },
            },
        };
    }

    static UIElement Place(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }

    static double Wrap(double d) { d %= 360; if (d > 180) d -= 360; if (d <= -180) d += 360; return d; }

    void Drag(Point at)
    {
        double c = _dial.Width / 2;
        Set(Wrap(Math.Round(Math.Atan2(at.X - c, c - at.Y) * 180 / Math.PI)));
        Turning?.Invoke(_dir);
    }

    void Set(double dir)
    {
        _dir = dir;
        double c = _dial.Width / 2, t = dir * Math.PI / 180;
        var end = new Point(c + Math.Sin(t) * R, c - Math.Cos(t) * R);
        // The part from straight up to the direction is filled in, like in Scratch.
        var fig = new PathFigure { StartPoint = new Point(c, c), IsClosed = true };
        fig.Segments.Add(new LineSegment(new Point(c, c - R), true));
        fig.Segments.Add(new ArcSegment(end, new Size(R, R), 0, Math.Abs(dir) > 180, dir >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
        _wedge.Data = Math.Abs(dir) < 0.5 ? null : new PathGeometry { Figures = { fig } };
        (_hand.X1, _hand.Y1, _hand.X2, _hand.Y2) = (c, c, end.X, end.Y);
        Canvas.SetLeft(_knob, end.X - 14);
        Canvas.SetTop(_knob, end.Y - 14);
        _knobTurn.Angle = dir - 90;
    }

    void ShowStyle(int rot)
    {
        _rot = rot;
        for (int i = 0; i < 3; i++)
        {
            bool on = i == rot;
            _styles[i].Background = on ? Theme.MainSoft : Theme.Tone(0xFFFFFF);
            var g = (Grid)_styles[i].Child;
            ((TextBlock)g.Children[0]).Foreground = on ? Theme.MainInk : Theme.Tone(0x8A90A0);
            if (g.Children.Count > 1) ((Line)g.Children[1]).Stroke = on ? Theme.MainInk : Theme.Tone(0x8A90A0);
        }
    }

    public void Open(double dir, int rotation)
    {
        Set(Wrap(dir));
        ShowStyle(rotation);
        _pop.IsOpen = true;
    }

    public void Close() => _pop.IsOpen = false;

    internal void TurnForTest(double dir) { Set(Wrap(dir)); Turning?.Invoke(_dir); Turned?.Invoke(_dir); }
    internal void StyleClickForTest(int rot) { ShowStyle(rot); Style?.Invoke(rot); }
    internal FrameworkElement ContentForTest => (FrameworkElement)_pop.Child;
}
