using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

public enum PaintTool { Select, Center, Brush, Eraser, Fill, Text, Line, Circle, Square, Pick }

/// <summary>The paint program for costumes, backdrops and the icon. The picture itself is in PaintSurface.cs.</summary>
public sealed partial class PixelEditor : UserControl
{
    static readonly FontFamily Icons = new("Segoe MDL2 Assets");
    static readonly Geometry BrushShape = Geometry.Parse("M15.5,0.5 Q17,2 15.6,3.8 L8.7,11.3 L5.9,8.5 L13,0.9 Q14.3,-0.5 15.5,0.5 Z M5,9.6 L7.6,12.2 Q7.6,16.5 1,16.5 Q0,16.5 0.3,15.8 Q2.2,14.8 2,12.6 Q2.5,9.6 5,9.6 Z");
    static readonly Geometry BucketShape = Geometry.Parse("F0 M5.2,0 L14.6,8.8 L8,15.4 Q7,16.4 6,15.4 L0.8,10.2 Q-0.2,9.2 0.8,8.2 L5.8,3.2 L4,1.4 Z M7,4.4 L2.8,8.6 H11.4 Z M15.8,10.6 Q18,13.6 18,15 Q18,17 15.9,17 Q13.8,17 13.8,15 Q13.8,13.6 15.8,10.6 Z");
    static readonly Geometry ArrowShape = Geometry.Parse("M0,0 L0,14.5 L4,11 L6.6,16.6 L9.2,15.4 L6.7,10 L11.8,9.7 Z");
    static readonly Geometry AcrossShape = Geometry.Parse("M0,2 L7,8 L0,14 Z M20,2 L13,8 L20,14 Z M9.4,0 H10.6 V2.5 H9.4 Z M9.4,4.5 H10.6 V7 H9.4 Z M9.4,9 H10.6 V11.5 H9.4 Z M9.4,13.5 H10.6 V16 H9.4 Z");
    static readonly Geometry DownShape = Geometry.Parse("M4,0 L10,6.2 L16,0 Z M4,18 L10,11.8 L16,18 Z M2,8.4 H4.5 V9.6 H2 Z M6.5,8.4 H9 V9.6 H6.5 Z M11,8.4 H13.5 V9.6 H11 Z M15.5,8.4 H18 V9.6 H15.5 Z");

    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    static readonly ControlTemplate Soft = (ControlTemplate)XamlReader.Parse($@"<ControlTemplate {Ns} TargetType='Button'>
        <Border Background='{{TemplateBinding Background}}' CornerRadius='5'><Border x:Name='b' Background='Transparent' CornerRadius='5' Padding='{{TemplateBinding Padding}}'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></Border>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{{DynamicResource AccentSoft}}'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.38'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");

    readonly Surface _surface;
    readonly Dictionary<PaintTool, Button> _tools = new();
    readonly WrapPanel _bar = new() { Margin = new Thickness(12, 8, 8, 4) };
    readonly StackPanel _nameBox = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    readonly TextBox _name = new() { Width = 96, BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _what = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBox _number = new() { Width = 30, MaxLength = 2, BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _numberName = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), Width = 40, TextAlignment = TextAlignment.Right };
    readonly Border _fillShow = new() { Width = 30, CornerRadius = new CornerRadius(3, 0, 0, 3) }, _lineShow = new() { Width = 18, Height = 18, Background = Brushes.White, BorderThickness = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
    readonly Button _undo, _redo, _paste, _delete;
    readonly TextBlock _size = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x808080), Margin = new Thickness(12, 0, 0, 0) };
    readonly StackPanel _acts = new() { Orientation = Orientation.Horizontal };
    readonly ScrollBar _across = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 1), Style = Looks.SlimBar };
    readonly ScrollBar _down = new() { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 1, 12), Style = Looks.SlimBar };
    readonly Canvas _over = new();

    /// <summary>The last copied picture or part, for every page.</summary>
    static Img? _copied;

    PaintTool _tool = PaintTool.Brush, _toolBefore = PaintTool.Brush;
    bool _pickOutline, _sized;
    uint? _fill = 0x9966FF, _outline = 0x000000;
    int _brush = 1, _line = 1, _text = 12;
    Img? _img;
    (int X, int Y)? _center;
    bool? _nightSquares;

    /// <summary>Raised after every finished change, with the new picture.</summary>
    public event Action<Img>? Painted;
    /// <summary>The center was put somewhere else (null: back in the middle).</summary>
    public event Action<(int X, int Y)?>? CenterMoved;
    public event Action<string>? Renamed;
    public event Action? UndoAsked, RedoAsked;
    public Func<(bool Undo, bool Redo)>? CanStep;

    /// <summary>The row under the picture, on the left.</summary>
    public WrapPanel Foot { get; } = new() { VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Where the center is now; flipping the picture moves it.</summary>
    public (int X, int Y)? Center => _center;

    public PixelEditor()
    {
        _surface = new Surface(this);
        SnapsToDevicePixels = true;

        // ---- the rows on top
        static StackPanel Row(params UIElement[] parts)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Height = 48 };
            foreach (var x in parts) p.Children.Add(x);
            return p;
        }
        static Border Pill(UIElement inside) => new() { CornerRadius = new CornerRadius(15), Height = 30, Padding = new Thickness(10, 0, 10, 0), BorderThickness = new Thickness(1), BorderBrush = Theme.Tone(0xC4C8D0), Background = Theme.Tone(0xF8F8FA), VerticalAlignment = VerticalAlignment.Center, Child = inside };
        Button Step(string glyph, string tip, Action act)
        {
            var b = new Button { Template = Soft, Width = 32, Height = 30, Background = Brushes.Transparent, Focusable = false, ToolTip = tip, Content = Glyph(glyph, 14) };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => { FinishTyping(); CloseText(true); act(); };
            return b;
        }
        _undo = Step("", "Undo (Ctrl+Z)", () => UndoAsked?.Invoke());
        _redo = Step("", "Redo (Ctrl+Y)", () => RedoAsked?.Invoke());
        var steps = new Border { BorderBrush = Theme.Tone(0xC4C8D0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _undo, new Rectangle { Width = 1, Fill = Theme.Tone(0xC4C8D0) }, _redo } } };
        _nameBox.Children.Add(_what);
        _nameBox.Children.Add(Pill(_name));
        _nameBox.Children.Add(new Border { Width = 14 });
        _name.LostKeyboardFocus += (_, _) => FinishTyping();
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FinishTyping(); _surface.Focus(); e.Handled = true; } };

        _paste = Act(Glyph(""), "Paste", "Adds what you copied, also from another picture (Ctrl+V)", Paste);
        _delete = Act(Glyph(""), "Delete", "Deletes the part you picked with the arrow (Del)", DeletePart);
        Button ColorButton(Border show, string tip, bool outline)
        {
            var arrow = new Border { Width = 15, Child = new TextBlock { Text = "", FontFamily = Icons, FontSize = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x707684) } };
            UIElement left = outline ? new Border { Width = 30, Child = new Border { Width = 20, Height = 20, BorderBrush = Theme.Tone(0xA0A4B0), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = show } } : show;
            var b = new Button
            {
                Template = Looks.Flat, Tag = new CornerRadius(4), Height = 30, Background = Theme.Tone(0xF8F8FA), BorderBrush = Theme.Tone(0xC4C8D0), BorderThickness = new Thickness(1), Focusable = false, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Height = 28, Children = { left, new Rectangle { Width = 1, Fill = Theme.Tone(0xC4C8D0) }, arrow } },
            };
            b.Click += (_, _) => OpenColors(b, outline);
            return b;
        }
        static TextBlock Word(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _number.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ReadNumber(); _surface.Focus(); e.Handled = true; } };
        _number.PreviewKeyDown += (_, e) => { if (e.Key is Key.Up or Key.Down) { ReadNumber(); Number += e.Key == Key.Up ? 1 : -1; e.Handled = true; } };
        _number.LostKeyboardFocus += (_, _) => ReadNumber();
        var pill = Pill(_number);
        pill.MouseWheel += (_, e) => { Number += e.Delta > 0 ? 1 : -1; e.Handled = true; };

        _bar.Children.Add(Row(_nameBox, steps, _size, new Border { Width = 20 }));
        _bar.Children.Add(Row(Word("Fill"), ColorButton(_fillShow, "The color of the brush, the paint bucket, text and the inside of shapes", false),
            new Border { Width = 14 }, Word("Outline"), ColorButton(_lineShow, "The color of lines and of the edge of shapes", true), _numberName, pill, new Border { Width = 16 }));
        _bar.Children.Add(Row(Act(Glyph(""), "Copy", "Copies the picked part, or the whole picture (Ctrl+C)", Copy), _paste, Dashes(), _delete, Dashes(),
            Act(Drawn(AcrossShape), "Flip Horizontal", "Mirrors left and right: the picked part, or the whole picture", () => Flip(false)),
            Act(Drawn(DownShape), "Flip Vertical", "Turns it upside down: the picked part, or the whole picture", () => Flip(true)), _acts));

        // ---- the tools on the left
        var tools = new UniformGrid { Columns = 2, Width = 92, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
        void Add(PaintTool t, FrameworkElement icon, string tip)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            var b = new Button { Template = Soft, Width = 38, Height = 38, Margin = new Thickness(3), Focusable = false, ToolTip = tip, Content = icon, Background = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetName(b, t.ToString());
            b.Click += (_, _) => { FinishTyping(); _pickOutline = false; Use(t); };
            _tools[t] = b;
            tools.Children.Add(b);
        }
        static TextBlock Sign(string glyph) => new() { Text = glyph, FontFamily = Icons, FontSize = 18 };
        Add(PaintTool.Select, new Path { Data = ArrowShape }, "Select: drag a box around a part. Then move it, pull its corners, copy it or delete it.");
        Add(PaintTool.Pick, Sign("\uEF3C"), "Take a color from the picture");
        Add(PaintTool.Brush, new Path { Data = BrushShape }, "Brush");
        Add(PaintTool.Eraser, Sign(""), "Eraser: makes pixels see-through");
        Add(PaintTool.Fill, new Path { Data = BucketShape }, "Paint bucket: fills an area");
        Add(PaintTool.Text, new TextBlock { Text = "T", FontFamily = new FontFamily("Georgia"), FontWeight = FontWeights.Bold, FontSize = 22 }, "Text: click in the picture and type");
        Add(PaintTool.Line, new Path { Data = Geometry.Parse("M0,16 L16,0"), StrokeThickness = 2.4 }, "Straight line");
        Add(PaintTool.Circle, new Ellipse { Width = 18, Height = 18, StrokeThickness = 2.4 }, "Circle. Hold Shift to make it perfectly round.");
        Add(PaintTool.Square, new Rectangle { Width = 17, Height = 17, StrokeThickness = 2.4 }, "Box. Hold Shift to make it a square.");
        Add(PaintTool.Center, Sign("\uE81D"), "Center: click where the sprite should turn around. Click with the right button to put it back in the middle.");
        _tools[PaintTool.Center].Visibility = Visibility.Collapsed;

        // ---- under the picture
        static Button Small(string glyph, string tip, Action act)
        {
            var b = new Button { Template = Soft, Width = 32, Height = 28, Background = Brushes.Transparent, Focusable = false, ToolTip = tip, Content = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 14, Foreground = Theme.Tone(0x707684) } };
            b.Click += (_, _) => act();
            return b;
        }
        static Border Group(params UIElement[] parts)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var x in parts) p.Children.Add(x);
            return new Border { BorderBrush = Theme.Tone(0xC4C8D0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = p };
        }
        var view = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Group(Small("", "Dark or light squares behind the picture", () => { _nightSquares = !Night; _surface.InvalidateVisual(); })),
                Group(Small("", "Zoom out (Ctrl and mouse wheel)", () => _surface.ZoomBy(false, null)), Small("", "See the whole picture", () => _surface.Fit()), Small("", "Zoom in (Ctrl and mouse wheel)", () => _surface.ZoomBy(true, null))),
            },
        };
        DockPanel.SetDock(view, Dock.Right);
        var foot = new DockPanel { Margin = new Thickness(0, 7, 12, 8), MinHeight = 32, Children = { view, Foot } };

        _across.Scroll += (_, _) => _surface.ScrollTo(_across.Value, null);
        _down.Scroll += (_, _) => _surface.ScrollTo(null, _down.Value);
        var frame = new Border { BorderBrush = Theme.Tone(0xCFD4DD), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 12, 0), Child = new Grid { ClipToBounds = true, Children = { _surface, _over, _across, _down } } };

        var line = new Line { X2 = 1, Stretch = Stretch.Fill, Stroke = Theme.Tone(0xC4C8D0), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 }, Margin = new Thickness(12, 2, 12, 10) };
        DockPanel.SetDock(_bar, Dock.Top); DockPanel.SetDock(line, Dock.Top); DockPanel.SetDock(tools, Dock.Left); DockPanel.SetDock(foot, Dock.Bottom);
        Content = new DockPanel { Background = Theme.Tone(0xFEFEFC), Children = { _bar, line, tools, foot, frame } };

        IsVisibleChanged += (_, _) =>
        {
            if (_window != null) _window.PreviewMouseLeftButtonDown -= ClickedOff;
            _window = IsVisible ? Window.GetWindow(this) : null;
            if (_window != null) _window.PreviewMouseLeftButtonDown += ClickedOff;
            CloseText(false);
            Buttons();
        };
        // Less room: smaller buttons without words, so the picture keeps its space.
        SizeChanged += (_, _) =>
        {
            bool small = ActualHeight < 420;
            if (small == _small) return;
            _small = small;
            foreach (StackPanel row in _bar.Children)
            {
                row.Height = small ? 36 : 48;
                foreach (var b in row.Children.OfType<Button>().Concat(_acts.Children.OfType<Button>()))
                    if (b.Content is StackPanel { Children: [Grid, TextBlock word] }) { word.Visibility = small ? Visibility.Collapsed : Visibility.Visible; b.MinWidth = small ? 34 : 48; }
                foreach (var d in row.Children.OfType<Rectangle>().Concat(_acts.Children.OfType<Rectangle>())) { d.Height = small ? 26 : 38; d.Margin = new Thickness(small ? 4 : 8, 0, small ? 4 : 8, 0); }
            }
            _size.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
            _name.Width = small ? 76 : 96;
            _bar.Margin = new Thickness(12, small ? 3 : 8, 8, small ? 0 : 4);
            line.Margin = new Thickness(12, 2, 12, small ? 5 : 10);
            foot.Margin = new Thickness(0, small ? 4 : 7, 12, small ? 4 : 8);
            tools.Width = small ? 72 : 92;
            foreach (var b in _tools.Values) { b.Width = b.Height = small ? 28 : 38; b.Margin = new Thickness(small ? 1 : 3); }
        };
        ShowColors();
        Use(PaintTool.Brush);
    }

    bool _small;

    Window? _window;

    /// <summary>A click off the picture lets go of the picked part. Buttons and boxes don't count: they work with it.</summary>
    void ClickedOff(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == _surface || d == _over || d is ButtonBase or TextBoxBase or ScrollBar or MenuItem) return;
        CloseText(true);
        _surface.LetGo();
    }

    // ================================================================ looks

    static TextBlock Glyph(string g, double size = 16) => new() { Text = g, FontFamily = Icons, FontSize = size, Foreground = Theme.MainInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    static Path Drawn(Geometry g) => new() { Data = g, Fill = Theme.MainInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    static Rectangle Dashes() => new() { Width = 1, Height = 38, Stroke = Theme.Tone(0xC4C8D0), StrokeDashArray = new DoubleCollection { 3, 3 }, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };

    Button Act(UIElement icon, string label, string tip, Action act)
    {
        var b = new Button
        {
            Template = Soft, Padding = new Thickness(5, 4, 5, 4), MinWidth = 48, Focusable = false, ToolTip = tip, Background = Brushes.Transparent, Tag = label,
            Content = new StackPanel { Children = { new Grid { Height = 18, Children = { icon } }, new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = Theme.Ink } } },
        };
        ToolTipService.SetShowOnDisabled(b, true);
        b.Click += (_, _) => { FinishTyping(); CloseText(true); act(); };
        return b;
    }

    /// <summary>One more button after the flips.</summary>
    public void AddAct(string glyph, string label, string tip, Action act)
    {
        if (_acts.Children.Count == 0) _acts.Children.Add(Dashes());
        _acts.Children.Add(Act(Glyph(glyph), label, tip, act));
    }

    /// <summary>A big button in the main color, for under the picture.</summary>
    public static Button MainButton(string glyph, string text, string tip, Action act)
    {
        var b = new Button
        {
            Template = Looks.Flat, Tag = new CornerRadius(5), Height = 32, Background = Theme.Main, Focusable = false, Cursor = Cursors.Hand, ToolTip = tip,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(11, 0, 12, 0),
                Children = { new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 15, Foreground = Theme.OnMain, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = Theme.OnMain, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        b.Click += (_, _) => act();
        return b;
    }

    bool Night => _nightSquares ?? Theme.Dark;

    // ================================================================ tools, colors and sizes

    public PaintTool Tool => _tool;

    public void Use(PaintTool t)
    {
        CloseText(true);
        if (t != PaintTool.Pick) _toolBefore = t;
        _tool = t;
        if (t != PaintTool.Select) _surface.LetGo();
        foreach (var (k, b) in _tools)
        {
            bool on = k == t;
            b.Background = on ? Theme.Main : Brushes.Transparent;
            Brush ink = on ? Theme.OnMain : Theme.Tone(0x6C78A8);
            if (b.Content is TextBlock word) word.Foreground = ink;
            else if (k is PaintTool.Select or PaintTool.Brush or PaintTool.Fill) ((Shape)b.Content).Fill = ink;
            else ((Shape)b.Content).Stroke = ink;
        }
        _surface.Cursor = t == PaintTool.Select ? Cursors.Arrow : t == PaintTool.Text ? Cursors.IBeam : Cursors.Cross;
        ShowNumber();
        _surface.InvalidateVisual();
    }

    bool Shaping => _tool is PaintTool.Line or PaintTool.Circle or PaintTool.Square;

    /// <summary>The size of the brush, of the text or of an outline, whichever the tool uses.</summary>
    public int Number
    {
        get => _tool == PaintTool.Text ? _text : Shaping ? _line : _brush;
        set
        {
            if (_tool == PaintTool.Text) _text = Math.Clamp(value, 5, 99);
            else if (Shaping) _line = Math.Clamp(value, 1, 50);
            else _brush = Math.Clamp(value, 1, 50);
            ShowNumber();
        }
    }

    void ShowNumber()
    {
        _numberName.Text = _tool == PaintTool.Text ? "Text" : Shaping ? "Width" : "Brush";
        _number.Text = Number.ToString(CultureInfo.InvariantCulture);
        _number.ToolTip = (_tool == PaintTool.Text ? "How tall the letters are" : Shaping ? "How thick lines and edges are" : "How big the brush and the eraser are") + ", in pixels. The mouse wheel changes it too.";
    }

    void ReadNumber() { if (int.TryParse(_number.Text, out int v)) Number = v; else ShowNumber(); }

    public uint? FillColor { get => _fill; set { _fill = value; ShowColors(); } }
    public uint? OutlineColor { get => _outline; set { _outline = value; ShowColors(); } }

    void ShowColors()
    {
        _fillShow.Background = ColorPicker.Paint(_fill);
        _lineShow.BorderBrush = ColorPicker.Paint(_outline);
    }

    void OpenColors(UIElement at, bool outline)
    {
        FinishTyping();
        CloseText(true);
        var pop = new Popup { PlacementTarget = at, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var pick = new ColorPicker(outline ? _outline : _fill, true, () => { pop.IsOpen = false; _pickOutline = outline; Use(PaintTool.Pick); });
        pick.Changed += c =>
        {
            if (outline) OutlineColor = c; else FillColor = c;
            if (_tool is PaintTool.Pick or PaintTool.Eraser) Use(PaintTool.Brush);
        };
        pop.Child = new Border { Background = Theme.Paper, BorderBrush = Theme.Tone(0xC9CDD6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), Child = pick };
        pop.IsOpen = true;
    }

    // ================================================================ showing a picture

    /// <summary>Shows a picture that has a center.</summary>
    public void Show(Img? img, (int X, int Y)? center)
    {
        _tools[PaintTool.Center].Visibility = Visibility.Visible;
        _center = center;
        Show(img);
        _surface.InvalidateVisual();
    }

    public void Show(Img? img)
    {
        Buttons();
        if (ReferenceEquals(img, _img)) return;
        // Big pictures start with a bigger brush.
        if (img != null && !_sized) { _sized = true; if (img.Width > 64) { _brush = 4; _line = 4; _text = 24; ShowNumber(); } }
        _img = img;
        _size.Text = img == null ? "" : $"{img.Width} × {img.Height}";
        _surface.Set(img);
    }

    string _shownName = "";

    /// <summary>The name box, like "Costume [costume1]".</summary>
    public void ShowName(string what, string name)
    {
        _nameBox.Visibility = Visibility.Visible;
        _what.Text = what;
        _shownName = name;
        if (!_name.IsKeyboardFocused) _name.Text = name;
    }

    void FinishTyping()
    {
        if (_nameBox.Visibility != Visibility.Visible) return;
        string n = _name.Text.Trim();
        if (n.Length > 0 && n != _shownName) Renamed?.Invoke(n);
        _name.Text = _shownName; // the new name may have got a number behind it
    }

    void Buttons()
    {
        var (u, r) = CanStep?.Invoke() ?? (false, false);
        _undo.IsEnabled = u;
        _redo.IsEnabled = r;
        _paste.IsEnabled = _copied != null;
        _delete.IsEnabled = _surface.Picked != null;
    }

    void Tell(Img img)
    {
        _img = img;
        Painted?.Invoke(img);
        Buttons();
    }

    // ================================================================ the picked part

    /// <summary>The picked part of the picture, or null.</summary>
    public Int32Rect? Picked => _surface.Picked;
    public void Pick(int x, int y, int w, int h) { Use(PaintTool.Select); _surface.Pick(x, y, w, h); }

    public void Copy() { _copied = _surface.Part() ?? _img; Buttons(); }
    public void Paste() { if (_copied is { } c && _img != null) { Use(PaintTool.Select); _surface.Float(c, null); } }
    public void DeletePart() => _surface.Delete();

    public void Flip(bool down)
    {
        if (_img is not { } i) return;
        if (_surface.Picked != null) { _surface.FlipPart(down); return; }
        // The center goes along, unless it's just the middle: that stays the middle.
        if (_center is { } c && c != (Costume.Middle(i.Width), Costume.Middle(i.Height))) _center = down ? (c.X, i.Height - c.Y) : (i.Width - c.X, c.Y);
        var made = Mirror(i, down);
        Tell(made);
        _surface.Set(made);
    }

    public static Img Mirror(Img i, bool down)
    {
        var p = new uint[i.Pixels.Length];
        for (int y = 0; y < i.Height; y++) for (int x = 0; x < i.Width; x++) p[y * i.Width + x] = down ? i.Pixels[(i.Height - 1 - y) * i.Width + x] : i.Pixels[y * i.Width + i.Width - 1 - x];
        return new Img(i.Width, i.Height, p);
    }

    /// <summary>What the mouse does with the tool, from one pixel to another. For tests.</summary>
    public void Drag((int X, int Y) from, (int X, int Y) to, bool even = false) => _surface.Drag(from, to, even);
    public double Zoom => _surface.Scale;
    public void ZoomBy(bool closer) => _surface.ZoomBy(closer, null);

    // ================================================================ text

    TextBox? _typing;
    (int X, int Y) _typeAt;

    void OpenText((int X, int Y) at, Point where, double scale)
    {
        _typeAt = at;
        uint color = _fill ?? _outline ?? 0;
        var ink = BlockArt.Tone(color);
        var seen = Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
        _typing = new TextBox
        {
            MinWidth = 60, AcceptsReturn = true, Padding = new Thickness(0), BorderThickness = new Thickness(1), BorderBrush = Theme.Main, Background = BlockArt.Tone(Theme.Contrast(seen, Colors.White) > 2 ? 0xFFFFFFu : 0x303030u),
            Foreground = ink, CaretBrush = ink, FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.SemiBold, FontSize = Math.Clamp(_text * scale, 9, 220), ToolTip = "Click next to it when you're done. Esc: no text.",
        };
        _typing.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseText(false); _surface.Focus(); e.Handled = true; } };
        Canvas.SetLeft(_typing, where.X);
        Canvas.SetTop(_typing, where.Y);
        _over.Children.Add(_typing);
        Dispatcher.BeginInvoke(() => _typing?.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void CloseText(bool keep)
    {
        if (_typing is not { } t) return;
        _typing = null;
        _over.Children.Clear();
        if (keep && t.Text.Trim().Length > 0) Write(t.Text.TrimEnd(), _typeAt.X, _typeAt.Y);
    }

    /// <summary>Puts text in the picture. It stays picked, so it can be moved.</summary>
    public void Write(string text, int x, int y)
    {
        if (_img == null || Letters(text, _text, _fill ?? _outline ?? 0) is not { } img) return;
        Use(PaintTool.Select);
        _surface.Float(img, (x, y));
    }

    /// <summary>Text as pixels, without half see-through edges: the DS doesn't have those.</summary>
    static Img? Letters(string text, int size, uint color)
    {
        var v = new DrawingVisual();
        TextOptions.SetTextRenderingMode(v, TextRenderingMode.Aliased);
        TextOptions.SetTextHintingMode(v, TextHintingMode.Fixed);
        var f = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, Brushes.Black, null, TextFormattingMode.Display, 1);
        int w = Math.Clamp((int)Math.Ceiling(f.WidthIncludingTrailingWhitespace) + 2, 1, 1024), h = Math.Clamp((int)Math.Ceiling(f.Height) + 2, 1, 1024);
        using (var dc = v.RenderOpen()) dc.DrawText(f, new Point(1, 0));
        var r = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        r.Render(v);
        var p = new uint[w * h];
        r.CopyPixels(p, w * 4, 0);
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = p[i] >> 24 >= 110 ? 0xFF000000 | color : 0;
            if (p[i] == 0) continue;
            x0 = Math.Min(x0, i % w); x1 = Math.Max(x1, i % w); y0 = Math.Min(y0, i / w); y1 = Math.Max(y1, i / w);
        }
        return x1 < 0 ? null : Converters.ImageLoader.Crop(new Img(w, h, p), x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    // ================================================================ the squares behind see-through parts

    internal static readonly Brush Checks = MakeChecks(0xFFFFFF, 0xE2E5EC);
    static readonly Brush NightChecks = MakeChecks(0x1B1B1B, 0x262626);

    static Brush MakeChecks(uint a, uint b)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(BlockArt.Tone(a), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        g.Children.Add(new GeometryDrawing(BlockArt.Tone(b), null, new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 8, 8)), new RectangleGeometry(new Rect(8, 8, 8, 8)) } }));
        var d = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute };
        d.Freeze();
        return d;
    }
}
