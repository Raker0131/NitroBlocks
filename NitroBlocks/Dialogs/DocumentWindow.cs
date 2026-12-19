using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Game;
using NitroBlocks.Views;

namespace NitroBlocks.Dialogs;

/// <summary>Shows how to use every block Scratch doesn't have: what it does, tips, an example, and for 3D rotations a picture of it happening.</summary>
public sealed class DocumentWindow : Window
{
    const double Edge = 16;
    readonly ListBox _list = new() { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(6, 10, 6, 10) };
    readonly StackPanel _text = new() { Margin = new Thickness(26, Edge, 26, 300), MaxWidth = 800, HorizontalAlignment = HorizontalAlignment.Left };
    readonly ScrollViewer _scroll;
    readonly List<FrameworkElement> _heads = new();
    readonly Dictionary<string, FrameworkElement> _cards = new();
    readonly List<RotationPicture> _moving = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    bool _following;

    static DocumentWindow? _open;

    /// <summary>Opens it beside the game, or brings it forward when it's open already. It can stay open while you work.</summary>
    public static DocumentWindow Open(Window? owner)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return _open;
        }
        var w = _open = new DocumentWindow { Owner = owner };
        w.Closed += (_, _) => _open = null;
        w.Show();
        return w;
    }

    public DocumentWindow()
    {
        Theme.DressEarly(this);
        Title = "Document: how to use the blocks that Scratch doesn't have";
        Width = 1010;
        Height = 700;
        MinWidth = 640;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _list.Background = Theme.Tone(0xF9F9FB);
        _list.BorderBrush = Theme.Tone(0xD4D8E0);
        foreach (var (title, text, blocks) in BlockDocs.All)
        {
            _list.Items.Add(new ListBoxItem { Content = title, Padding = new Thickness(10, 7, 10, 7) });
            var head = new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _heads.Count == 0 ? 0 : 22, 0, 4) };
            _heads.Add(head);
            _text.Children.Add(head);
            if (text.Length > 0) _text.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 0, 0, 12), Foreground = Theme.Tone(0x50566A) });
            foreach (var d in blocks) _text.Children.Add(_cards[d.Op] = Card(d));
        }
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _text, Background = Theme.Tone(0xFFFFFF) };
        _list.SelectionChanged += (_, _) => { if (!_following && _list.SelectedIndex >= 0) GoTo(_heads[_list.SelectedIndex]); };
        // The list on the left shows where you are.
        _scroll.ScrollChanged += (_, _) =>
        {
            if (!_text.IsLoaded) return;
            _following = true;
            _list.SelectedIndex = Math.Max(0, _heads.FindLastIndex(h => From(h) <= _scroll.VerticalOffset + 60));
            _list.ScrollIntoView(_list.SelectedItem);
            _following = false;
        };
        var grid = new Grid { ColumnDefinitions = { new() { Width = new GridLength(175) }, new() } };
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_list);
        grid.Children.Add(_scroll);
        Content = grid;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        _timer.Tick += (_, _) => Move(_clock.Elapsed.TotalSeconds);
        // Someone who turned animations off in Windows sees a still picture.
        Loaded += (_, _) => { if (SystemParameters.ClientAreaAnimation) _timer.Start(); else Rotate(40); };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>How far down the page something is.</summary>
    double From(FrameworkElement e) => e.TransformToAncestor(_text).Transform(new Point()).Y + Edge;

    void GoTo(FrameworkElement e)
    {
        UpdateLayout();
        _scroll.ScrollToVerticalOffset(From(e) - 12);
        UpdateLayout();
    }

    public void ShowBlock(string op) => GoTo(_cards[op]);
    public void ShowPart(int part) => GoTo(_heads[part]);

    /// <summary>Goes to the first block of a category, like the one whose Document button was clicked.</summary>
    public void ShowCategory(string category)
    {
        if (BlockDocs.All.SelectMany(p => p.Blocks).FirstOrDefault(d => BlockDefs.Find(d.Op)?.Category == category) is { } d) GoTo(_cards[d.Op]);
    }

    void Rotate(double degrees) { foreach (var p in _moving) p[p.Axis] = degrees; }

    /// <summary>Goes around once in five seconds, with a short stop where it starts. Only pictures you can see are drawn.</summary>
    void Move(double time)
    {
        if (WindowState == WindowState.Minimized) return;
        double angle = Math.Clamp((time % 5.8 - 0.8) / 5, 0, 1) * 360;
        foreach (var p in _moving)
        {
            double y = p.TransformToAncestor(_scroll).Transform(new Point()).Y;
            if (y > -p.Height && y < _scroll.ActualHeight) p[p.Axis] = angle >= 360 ? 0 : angle;
        }
    }

    FrameworkElement Card(BlockDocs.Doc d)
    {
        var left = new StackPanel();
        left.Children.Add(new Viewbox { Child = new Picture(new[] { Block.Create(d.Op) }), StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) });
        left.Children.Add(new TextBlock { Text = d.What, TextWrapping = TextWrapping.Wrap, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        foreach (var line in d.How.Split('\n'))
        {
            var mark = new TextBlock { Text = "•", Width = 16, Foreground = Theme.Tone(0x60667A), LineHeight = 20 };
            DockPanel.SetDock(mark, Dock.Left);
            left.Children.Add(new DockPanel { Margin = new Thickness(0, 2, 0, 2), Children = { mark, new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, LineHeight = 20 } } });
        }
        var script = new Picture(d.Example);
        bool wide = script.Width > 340; // too small to read in the column on the right
        var example = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Example", FontSize = 11.5, Foreground = Theme.Tone(0x70768A), Margin = new Thickness(0, 0, 0, 4) },
                new Viewbox { Child = script, MaxWidth = wide ? 720 : 290, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left },
            },
        };
        FrameworkElement right = example;
        int axis = d.Op switch { "tilt3" => 0, "spin3" => 1, "roll3" => 2, "setrot3" => -1, _ => -2 };
        if (axis > -2)
        {
            // The picture goes beside the block, and the example under the text.
            var picture = new RotationPicture("robot", axis) { HorizontalAlignment = HorizontalAlignment.Left };
            if (axis >= 0) { _moving.Add(picture); right = picture; }
            else right = WithSliders(picture);
            right.VerticalAlignment = VerticalAlignment.Top;
            example.Margin = new Thickness(0, 10, 0, 0);
            left.Children.Add(example);
        }
        var grid = new Grid { ColumnDefinitions = { new(), new() { Width = new GridLength(22) }, new() { Width = new GridLength(290) } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        if (wide && right == example)
        {
            example.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(example, 1);
            Grid.SetColumnSpan(example, 3);
            Grid.SetColumnSpan(left, 3);
        }
        else Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return new Border { Child = grid, Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Theme.Tone(0xDDE1E9), Background = Theme.Tone(0xF8F8FA) };
    }

    readonly List<Slider> _sliders = new();

    /// <summary>The picture with a slider for X, Y and Z, to try numbers out.</summary>
    StackPanel WithSliders(RotationPicture picture)
    {
        var all = new StackPanel { Children = { picture } };
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            var number = new TextBlock { Text = "0", Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = "XYZ"[i].ToString(), Width = 18, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Foreground = BlockArt.Tone(RotationPicture.Colors[i]) };
            var slider = new Slider { Minimum = -180, Maximum = 180, SmallChange = 5, LargeChange = 45, IsSnapToTickEnabled = true, TickFrequency = 5, VerticalAlignment = VerticalAlignment.Center };
            slider.ValueChanged += (_, e) => { picture[axis] = e.NewValue; number.Text = $"{e.NewValue:0}"; };
            DockPanel.SetDock(name, Dock.Left);
            DockPanel.SetDock(number, Dock.Right);
            all.Children.Add(new DockPanel { Width = 288, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Children = { name, number, slider } });
            _sliders.Add(slider);
        }
        _tried = picture;
        return all;
    }

    RotationPicture? _tried;
    internal IReadOnlyCollection<string> OpsForTest => _cards.Keys;
    internal int PartForTest { get => _list.SelectedIndex; set => _list.SelectedIndex = value; }
    internal void RotateForTest(double degrees) { _timer.Stop(); Rotate(degrees); UpdateLayout(); }
    internal RotationPicture PictureForTest(int axis) => _moving[axis];
    internal RotationPicture SlideForTest(params double[] xyz) { for (int i = 0; i < 3; i++) _sliders[i].Value = xyz[i]; UpdateLayout(); return _tried!; }

    /// <summary>Blocks, drawn like on the Code page. They can't be dragged.</summary>
    sealed class Picture : FrameworkElement
    {
        readonly List<BlockNode> _nodes;

        public Picture(IReadOnlyList<Block> blocks)
        {
            _nodes = BlockArt.LayoutStack(blocks, 1, 1, null);
            var size = BlockArt.Measure(_nodes);
            Width = size.Width + 3;
            Height = size.Height + 3;
        }

        protected override void OnRender(DrawingContext dc) { foreach (var n in _nodes) BlockArt.Draw(dc, n); }
    }
}
