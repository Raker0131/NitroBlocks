using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NitroBlocks.Views;

/// <summary>Picks a color: ready-made ones, three sliders, or a color code.</summary>
public sealed class ColorPicker : StackPanel
{
    static readonly uint[] Swatches =
    {
        0x000000, 0x404858, 0x8A92A0, 0xC8CCD4, 0xFFFFFF, 0x6B3A1E, 0xA86432, 0xE8B080, 0xFFE0C0,
        0xC02020, 0xF04848, 0xFF9090, 0xE87818, 0xFFB030, 0xFFE040, 0xFFF8A0, 0x186830, 0x30A848,
        0x80D860, 0xC8F0A0, 0x104890, 0x2880E0, 0x60C0F8, 0xB0E8FF, 0x502890, 0x9966FF, 0xE070C8,
    };

    readonly Strip _hue, _rich, _light;
    readonly TextBox _code = new() { Width = 76, MaxLength = 7, Padding = new Thickness(4, 3, 4, 3), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Color code, like FF8800" };
    readonly Border _now = new() { Width = 34, CornerRadius = new CornerRadius(5), BorderBrush = Theme.Tone(0x9AA0B0), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
    uint? _color;

    /// <summary>Another color, also while a slider is still moving. Null: see-through.</summary>
    public event Action<uint?>? Changed;
    /// <summary>The mouse was let go, or a color was clicked.</summary>
    public event Action? Done;

    /// <param name="none">Offers "see-through" too.</param>
    /// <param name="fromPicture">Adds a button that takes a color from the picture.</param>
    public ColorPicker(uint? color, bool none = false, Action? fromPicture = null, bool swatches = true)
    {
        Width = 252;
        _color = color;
        Strip Add(string name, Func<double, Color> paint)
        {
            var value = new TextBlock { Foreground = Theme.Gray, FontSize = 11 };
            DockPanel.SetDock(value, Dock.Right);
            var s = new Strip(paint, value);
            s.Moved += () => Set(FromHsv(_hue!.Value, _rich!.Value, _light!.Value), false, true);
            s.Released += () => Done?.Invoke();
            Children.Add(new DockPanel { Margin = new Thickness(2, 0, 2, 1), Children = { value, new TextBlock { Text = name, FontSize = 11, Foreground = Theme.Ink } } });
            Children.Add(s);
            return s;
        }
        _hue = Add("Color", v => ToColor(FromHsv(v, 1, 1)));
        _rich = Add("Saturation", v => ToColor(FromHsv(_hue!.Value, v, Math.Max(.15, _light?.Value ?? 1))));
        _light = Add("Brightness", v => ToColor(FromHsv(_hue.Value, _rich.Value, v)));

        if (swatches)
        {
            var grid = new UniformGrid { Columns = 9, Margin = new Thickness(0, 6, 0, 2) };
            foreach (var c in Swatches)
            {
                var b = new Border { Background = BlockArt.Tone(c), Height = 20, Margin = new Thickness(2), CornerRadius = new CornerRadius(4), BorderBrush = Theme.Tone(0xB0B4BC), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                b.MouseLeftButtonDown += (_, e) => { Set(c, true, true); Done?.Invoke(); e.Handled = true; };
                grid.Children.Add(b);
            }
            Children.Add(grid);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 8, 0, 0), Children = { _now, _code } };
        Button Make(UIElement content, string tip, Action act)
        {
            var b = new Button { Content = content, ToolTip = tip, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(6, 0, 0, 0) };
            b.Click += (_, _) => act();
            row.Children.Add(b);
            return b;
        }
        if (fromPicture != null) Make(new TextBlock { Text = "\uEF3C", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14 }, "Take a color from the picture", fromPicture);
        if (none) Make(new TextBlock { Text = "None" }, "No color: see-through", () => { Set(null, true, true); Done?.Invoke(); });
        Children.Add(row);

        void Read()
        {
            if (uint.TryParse(_code.Text.Trim().TrimStart('#'), NumberStyles.HexNumber, null, out var v) && v <= 0xFFFFFF) { if (v != _color) { Set(v, true, true); Done?.Invoke(); } }
            else Show();
        }
        _code.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Read(); e.Handled = true; } };
        _code.LostFocus += (_, _) => Read();
        Set(color, true, false);
    }

    public uint? Color
    {
        get => _color;
        set { if (value != _color) Set(value, true, false); }
    }

    void Set(uint? c, bool sliders, bool tell)
    {
        _color = c;
        if (sliders && c is { } v)
        {
            var (h, s, l) = ToHsv(v);
            // Black, white and gray have no hue of their own: the sliders stay where they were.
            if (s > 0) _hue.Value = h;
            if (l > 0) _rich.Value = s;
            _light.Value = l;
        }
        foreach (var strip in new[] { _hue, _rich, _light }) strip.InvalidateVisual();
        Show();
        if (tell) Changed?.Invoke(c);
    }

    void Show()
    {
        _code.Text = _color is { } c ? c.ToString("X6") : "";
        _now.Background = Paint(_color);
    }

    /// <summary>A color, or the sign for "none": white with a red line.</summary>
    public static Brush Paint(uint? c)
    {
        if (c is { } v) return BlockArt.Tone(v);
        var g = new DrawingGroup { Children = { new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 20, 20))), new GeometryDrawing(null, new Pen(BlockArt.Tone(0xE03030), 2), new LineGeometry(new Point(1, 19), new Point(19, 1))) } };
        g.ClipGeometry = new RectangleGeometry(new Rect(0, 0, 20, 20));
        g.Freeze();
        return new DrawingBrush(g) { Stretch = Stretch.Fill };
    }

    static Color ToColor(uint c) => System.Windows.Media.Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    public static uint FromHsv(double h, double s, double v)
    {
        uint C(double n)
        {
            double k = (n + h * 6) % 6;
            return (uint)Math.Round((v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))) * 255);
        }
        return C(5) << 16 | C(3) << 8 | C(1);
    }

    public static (double H, double S, double V) ToHsv(uint c)
    {
        double r = (c >> 16 & 255) / 255.0, g = (c >> 8 & 255) / 255.0, b = (c & 255) / 255.0, max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        if (d == 0) return (0, 0, max);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, d / max, max);
    }

    /// <summary>A bar of colors with a round knob.</summary>
    sealed class Strip : FrameworkElement
    {
        readonly Func<double, Color> _paint;
        readonly TextBlock _text;
        double _value;
        public event Action? Moved, Released;

        public Strip(Func<double, Color> paint, TextBlock text)
        {
            _paint = paint; _text = text;
            Height = 22; Margin = new Thickness(0, 0, 0, 6); Cursor = Cursors.Hand;
            Value = 0;
        }

        public double Value
        {
            get => _value;
            set { _value = Math.Clamp(value, 0, 1); _text.Text = Math.Round(_value * 100).ToString(CultureInfo.InvariantCulture); InvalidateVisual(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i <= 12; i++) g.GradientStops.Add(new GradientStop(_paint(i / 12.0), i / 12.0));
            dc.DrawRoundedRectangle(g, new Pen(Theme.Tone(0x9AA0B0), 0.6), new Rect(2, 4, Math.Max(0, ActualWidth - 4), 14), 7, 7);
            var at = new Point(11 + _value * Math.Max(0, ActualWidth - 22), 11);
            dc.DrawEllipse(new SolidColorBrush(_paint(_value)), new Pen(Brushes.Black, 4), at, 8, 8);
            dc.DrawEllipse(null, new Pen(Brushes.White, 2.4), at, 8, 8);
        }

        void To(MouseEventArgs e) { Value = (e.GetPosition(this).X - 11) / Math.Max(1, ActualWidth - 22); Moved?.Invoke(); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { CaptureMouse(); To(e); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) To(e); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (!IsMouseCaptured) return; ReleaseMouseCapture(); Released?.Invoke(); }
    }
}
