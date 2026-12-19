using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using WPoint = System.Windows.Point;

namespace NitroBlocks.Views;

/// <summary>
/// A 3D model's own editor, laid out like Blender: the 3D view with a grid floor in the middle, the scene tree and the properties
/// on the right, the timeline under it, and Object Mode or Pose Mode at the top. Every change goes into the game right away (and Ctrl+Z undoes it).
/// </summary>
public sealed class ModelEditWindow : Window
{
    // Blender's colors.
    internal static readonly SolidColorBrush Back = Make(0x303030), Panel = Make(0x2B2B2B), Edge = Make(0x1D1D1D), Viewport = Make(0x3D3D3D),
        Ink = Make(0xE5E5E5), Dim = Make(0x9A9A9A), Blue = Make(0x4772B3), Field = Make(0x1D1D1D), ButtonBack = Make(0x545454);
    static SolidColorBrush Make(uint c) { var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)); b.Freeze(); return b; }

    readonly ModelsPanel _panel;
    readonly GameTab _tab;
    public readonly ModelViewer View = new();
    public readonly AnimationEditor Animator;
    readonly ComboBox _mode = new() { Width = 130 };
    readonly TreeView _outliner = new() { BorderThickness = new Thickness(0) };
    readonly ComboBox _solid = new() { ItemsSource = ModelsPanel.Shapes };
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Dim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 10) };
    readonly TextBlock _corner = new() { Foreground = Ink, FontSize = 12, Margin = new Thickness(10, 8, 0, 0), IsHitTestVisible = false };
    readonly TextBlock _status = new() { Foreground = Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly ContentControl _props = new();
    readonly List<(RadioButton Button, FrameworkElement Page)> _tabs = new();
    readonly AxisGizmo _gizmo;
    readonly Border _timelineHost = new();
    GameModel? _model;
    bool _filling;

    public ModelEditWindow(ModelsPanel panel, GameTab tab, Window? owner)
    {
        (_panel, _tab) = (panel, tab);
        Owner = owner;
        Title = "Edit Model";
        Width = 1280; Height = 820; MinWidth = 900; MinHeight = 600;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = Back;
        Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12.5;
        // The dark buttons, boxes and lists, in Blender's grays.
        var dark = new ResourceDictionary { Source = new Uri("pack://application:,,,/NitroBlocksStudio;component/Themes/Dark.xaml") };
        foreach (var (key, c) in new (string, uint)[] { ("D.Ink", 0xE5E5E5), ("D.Dim", 0x9A9A9A), ("D.Box", 0x1D1D1D), ("D.Button", 0x545454), ("D.Line", 0x3D3D3D), ("D.Menu", 0x2B2B2B), ("D.Over", 0x656565), ("D.Picked", 0x4772B3), ("D.Focus", 0x4772B3), ("D.Thumb", 0x5A5A5A), ("D.ThumbOver", 0x7A7A7A) })
            if (dark[key] is SolidColorBrush b && !b.IsFrozen) b.Color = Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
        Resources.MergedDictionaries.Add(dark);
        Theme.DressEarly(this);

        View.Background = Viewport;
        View.Spin = false;
        View.Under = new GridFloor(View);
        Animator = new AnimationEditor(tab, View, panel.CommitRigFromEditor, dark: true) { Width = double.NaN, Margin = new Thickness(0) };
        Animator.BonePicked += b => { _filling = true; Pick(_outliner.Items, b); _filling = false; UpdateCorner(); };
        _gizmo = new AxisGizmo(View);

        // ---- the bar at the top: the mode, views, undo, and Done
        _mode.SelectionChanged += (_, _) => { if (!_filling) SetMode(_mode.SelectedIndex == 1); };
        Button Bar(string text, string tip, Action act, bool blue = false)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 4, 0), MinHeight = 24 };
            if (blue) { b.Background = Blue; b.Foreground = Brushes.White; b.BorderBrush = Blue; }
            b.Click += (_, _) => act();
            return b;
        }
        var top = new DockPanel { Background = Back, LastChildFill = false, Margin = new Thickness(6, 5, 6, 5) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            _mode, new Border { Width = 10 },
            Bar("Front", "Look at it from the front (Numpad 1)", () => View.SetView(180, 0)),
            Bar("Right", "Look at it from the right (Numpad 3)", () => View.SetView(90, 0)),
            Bar("Top", "Look at it from above (Numpad 7)", () => View.SetView(180, 89)),
            Bar("Around", "Look at it from the front and a bit above, like when it opens", () => View.SetView(150, 20)),
            new Border { Width = 10 },
            Bar("↶ Undo", "Ctrl+Z", () => { _tab.Undo(); }),
            Bar("↷ Redo", "Ctrl+Y", () => { _tab.Redo(); }),
        } };
        var done = Bar("Done", "Closes the editor. Everything is already in your game.", Close, blue: true);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(done, Dock.Right);
        top.Children.Add(left);
        top.Children.Add(done);

        // ---- the 3D view, with the corner text and the axes
        var viewport = new Grid { Children = { View, _corner, _gizmo } };
        _gizmo.HorizontalAlignment = HorizontalAlignment.Right;
        _gizmo.VerticalAlignment = VerticalAlignment.Top;
        _gizmo.Margin = new Thickness(0, 8, 8, 0);
        View.Turned += UpdateCorner;

        // ---- the right: the scene tree above the properties
        _outliner.Background = Panel;
        _outliner.Foreground = Ink;
        _outliner.SelectedItemChanged += (_, _) => { if (!_filling && _outliner.SelectedItem is TreeViewItem { Tag: int b }) { if (_mode.SelectedIndex != 1 && _mode.Items.Count > 1) _mode.SelectedIndex = 1; Animator.PickBoneFromOutside(b); } };
        var outliner = Area("Outliner", _outliner);
        var tabStrip = new StackPanel { Background = Edge, Width = 34 };
        var propsArea = new DockPanel { Background = Panel, Children = { tabStrip, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _props, Padding = new Thickness(12, 10, 12, 10) } } };
        DockPanel.SetDock(tabStrip, Dock.Left);
        void Tab(string glyph, string tip, FrameworkElement page)
        {
            var r = new RadioButton { GroupName = "props", ToolTip = tip, Width = 30, Height = 30, Margin = new Thickness(2, 4, 2, 0), Cursor = Cursors.Hand, Template = TabLook, Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            r.Checked += (_, _) => _props.Content = page;
            _tabs.Add((r, page));
            tabStrip.Children.Add(r);
        }
        Tab("\uF158", "Object: size, polygons, picture and how it bumps", ObjectPage());
        Tab("\uE916", "Pose and animation: bones, animations and keys", Animator);
        var right = new Grid { RowDefinitions = { new RowDefinition { Height = new GridLength(2, GridUnitType.Star) }, new RowDefinition { Height = new GridLength(4) }, new RowDefinition { Height = new GridLength(5, GridUnitType.Star) } } };
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Edge };
        Grid.SetRow(splitter, 1);
        var propsFrame = Area("Properties", propsArea);
        Grid.SetRow(propsFrame, 2);
        right.Children.Add(outliner); right.Children.Add(splitter); right.Children.Add(propsFrame);

        var middle = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(4) }, new ColumnDefinition { Width = new GridLength(330), MinWidth = 260 } } };
        var view = Area("3D Viewport", viewport);
        var split2 = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Edge };
        Grid.SetColumn(split2, 1);
        Grid.SetColumn(right, 2);
        middle.Children.Add(view); middle.Children.Add(split2); middle.Children.Add(right);

        // ---- the timeline at the bottom, and the hints under everything
        _timelineHost.Child = Animator.Timeline;
        Animator.Timeline.Margin = new Thickness(0);
        var statusBar = new Border { Background = Edge, Height = 24, Child = _status };
        var all = new DockPanel { Background = Back };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        DockPanel.SetDock(_timelineHost, Dock.Bottom);
        all.Children.Add(top); all.Children.Add(statusBar); all.Children.Add(_timelineHost); all.Children.Add(middle);
        Content = all;

        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { _tab.Undo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { _tab.Redo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Tab && _mode.Items.Count > 1) { _mode.SelectedIndex = 1 - _mode.SelectedIndex; e.Handled = true; }
            else if (e.Key is Key.NumPad1 or Key.NumPad3 or Key.NumPad7 && !(e.OriginalSource is TextBox))
            {
                if (e.Key == Key.NumPad1) View.SetView(180, 0); else if (e.Key == Key.NumPad3) View.SetView(90, 0); else View.SetView(180, 89);
                e.Handled = true;
            }
        };
        Closed += (_, _) => Animator.SaveNow();
        ShowModel(panel.Picked);
    }

    /// <summary>A part of the window with a name over it, like Blender's editors.</summary>
    static Border Area(string name, UIElement inside)
    {
        var head = new Border { Background = Back, Height = 22, Child = new TextBlock { Text = name, Foreground = Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) } };
        DockPanel.SetDock(head, Dock.Top);
        return new Border { BorderBrush = Edge, BorderThickness = new Thickness(1), Child = new DockPanel { Children = { head, inside } } };
    }

    static readonly ControlTemplate TabLook = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='RadioButton'>
        <Border x:Name='b' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' CornerRadius='4' Background='Transparent'><ContentPresenter Margin='0' HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='#B0B0B0'/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='Background' Value='#4772B3'/></Trigger>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");

    FrameworkElement ObjectPage()
    {
        TextBlock Head(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6), Foreground = Ink };
        var adjust = new Button { Content = "Size, polygons and picture…", Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12), ToolTip = "How many KB it takes, how many polygons, how big it is, which way it stands, and a picture (texture) on it" };
        adjust.Click += (_, _) => _panel.Adjust(this);
        _solid.SelectionChanged += (_, _) => { if (!_filling && _solid.SelectedIndex >= 0) _panel.SetSolid(_solid.SelectedIndex); };
        var sprite = new Button { Content = "Make a sprite with it", Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0), ToolTip = "Adds a sprite with blocks that turn it into this model" };
        sprite.Click += (_, _) => _panel.MakeSpriteOfPicked();
        return new StackPanel { Children = { Head("Object"), _info, Head("Looks"), adjust, Head("When it's solid, others bump into"), _solid, sprite } };
    }

    /// <summary>Shows the model again after it changed (or undo changed it).</summary>
    public void ShowModel(GameModel? g)
    {
        if (g == null) { Close(); return; }
        bool same = _model != null && ReferenceEquals(_model, g);
        _model = g;
        Title = $"Edit Model - {g.Name}";
        var m = g.Model;
        if (!same) { View.Show(m); Animator.ShowModel(m); }
        _filling = true;
        _solid.SelectedIndex = (int)m.Solid;
        _info.Text = ModelsPanel.Describe(m) + (g.SourceTriangles > 0 ? $" Made from {g.SourceTriangles:N0} triangles." : "");
        bool rigged = m.Rig != null;
        int was = _mode.SelectedIndex;
        _mode.Items.Clear();
        _mode.Items.Add("Object Mode");
        if (rigged) _mode.Items.Add("Pose Mode");
        _mode.SelectedIndex = rigged ? (was < 0 ? 1 : Math.Min(was, 1)) : 0;
        _mode.IsEnabled = rigged;
        _timelineHost.Visibility = rigged ? Visibility.Visible : Visibility.Collapsed;
        FillOutliner(g);
        _filling = false;
        SetMode(rigged && _mode.SelectedIndex == 1);
        if (!_tabs.Any(t => t.Button.IsChecked == true)) _tabs[rigged ? 1 : 0].Button.IsChecked = true;
        if (!rigged && _tabs[1].Button.IsChecked == true) _tabs[0].Button.IsChecked = true;
        _tabs[1].Button.Visibility = rigged ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetMode(bool pose)
    {
        Animator.PoseMode = pose;
        _status.Text = pose
            ? "Click a bone: pick it     Drag a ring: turn it (a key at this picture)     Drag elsewhere: look around     Wheel: zoom     I: key     X: delete key     Space: play     Ctrl+Tab: Object Mode"
            : "Drag: look around     Wheel: zoom     Numpad 1, 3, 7: front, right, top" + (_mode.Items.Count > 1 ? "     Ctrl+Tab: Pose Mode" : "");
        UpdateCorner();
    }

    void UpdateCorner()
    {
        string bone = Animator.PickedBoneName is { Length: > 0 } b && Animator.PoseMode ? " : " + b : "";
        _corner.Text = $"User Perspective\n({Animator.FrameNumber}) {_model?.Name}{bone}";
    }

    void FillOutliner(GameModel g)
    {
        _outliner.Items.Clear();
        TreeViewItem Item(string glyph, string text, object? tag = null, Brush? color = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11, Foreground = color ?? Dim, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = text, Foreground = Ink },
            } };
            return new TreeViewItem { Header = row, Tag = tag, IsExpanded = true, Foreground = Ink };
        }
        var scene = Item("\uE8B7", "Scene Collection");
        var obj = Item("\uF158", g.Name, null, new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x40)));
        scene.Items.Add(obj);
        obj.Items.Add(Item("\uE7B8", $"Mesh: {g.Model.Faces.Count} polygons", null, new SolidColorBrush(Color.FromRgb(0x60, 0xC0, 0xE0))));
        if (g.Model.Rig is { } rig)
        {
            var arm = Item("\uE8D4", $"Armature: {rig.Bones.Count} bones", null, new SolidColorBrush(Color.FromRgb(0x90, 0xD0, 0x90)));
            obj.Items.Add(arm);
            var items = new TreeViewItem[rig.Bones.Count];
            for (int i = 0; i < rig.Bones.Count; i++)
            {
                items[i] = Item("\uE8D4", rig.Bones[i].Name, i, new SolidColorBrush(Color.FromRgb(0x9C, 0xE8, 0xE8)));
                int p = rig.Bones[i].Parent;
                (p >= 0 && p < i ? items[p].Items : arm.Items).Add(items[i]);
            }
            if (rig.Animations.Count > 0)
            {
                var anims = Item("\uE916", $"Animations: {rig.Animations.Count}");
                foreach (var a in rig.Animations) anims.Items.Add(Item("\uE768", $"{a.Name} ({a.Length} pictures)"));
                anims.IsExpanded = false;
                obj.Items.Add(anims);
            }
        }
        _outliner.Items.Add(scene);
        if (Animator.PickedBone >= 0) Pick(_outliner.Items, Animator.PickedBone);
    }

    static bool Pick(ItemCollection items, int bone)
    {
        foreach (TreeViewItem i in items)
        {
            if (i.Tag is int b && b == bone) { i.IsSelected = true; i.BringIntoView(); return true; }
            if (Pick(i.Items, bone)) return true;
        }
        return false;
    }

    /// <summary>The animation editor saved a new version of the model: keep it, and show its animations in the tree.</summary>
    internal void Track(GameModel g)
    {
        _model = g;
        _filling = true;
        FillOutliner(g);
        _filling = false;
    }

    // ---- for the tests
    internal string ModeForTest => _mode.SelectedItem as string ?? "";
    internal void ModeForTest2(bool pose) => _mode.SelectedIndex = pose ? 1 : 0;
    internal int OutlinerBonesForTest
    {
        get
        {
            int n = 0;
            void Count(ItemCollection items) { foreach (TreeViewItem i in items) { if (i.Tag is int) n++; Count(i.Items); } }
            Count(_outliner.Items);
            return n;
        }
    }
    internal void PickInOutlinerForTest(int bone) => Pick(_outliner.Items, bone);
    internal string CornerForTest => _corner.Text;
    internal void ObjectTabForTest() => _tabs[0].Button.IsChecked = true;
}

/// <summary>The axes in the corner of the 3D view, like Blender's: they turn with the view, and a click on one looks along it.</summary>
public sealed class AxisGizmo : FrameworkElement
{
    readonly ModelViewer _view;
    // Blender's names: x right (red), y away (green), z up (blue). In NitroBlocks, up is y and away is z.
    static readonly (string Name, Vector3 Dir, Color Color)[] Axes =
    {
        ("X", Vector3.UnitX, Color.FromRgb(0xFF, 0x36, 0x53)), ("Y", Vector3.UnitZ, Color.FromRgb(0x8B, 0xDC, 0x00)), ("Z", Vector3.UnitY, Color.FromRgb(0x2C, 0x8F, 0xFF)),
    };

    public AxisGizmo(ModelViewer view)
    {
        _view = view;
        Width = Height = 80;
        Cursor = Cursors.Hand;
        _view.Turned += InvalidateVisual;
        ToolTip = "Click an axis to look along it";
    }

    WPoint Flat(Vector3 d, out double toward)
    {
        double a = _view.Turn * Math.PI / 180, t = _view.Tilt * Math.PI / 180;
        double x = d.X * Math.Cos(a) + d.Z * Math.Sin(a), z = d.Z * Math.Cos(a) - d.X * Math.Sin(a);
        double y = d.Y * Math.Cos(t) - z * Math.Sin(t);
        toward = d.Y * Math.Sin(t) + z * Math.Cos(t);
        return new WPoint(40 + x * 28, 40 - y * 28);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), null, new WPoint(40, 40), 38, 38);
        var tf = new Typeface("Segoe UI Semibold");
        var ends = new List<(double Toward, Action Draw)>();
        foreach (var (name, dir, color) in Axes)
            foreach (int way in new[] { 1, -1 })
            {
                var p = Flat(dir * way, out double toward);
                var c = color;
                ends.Add((toward, () =>
                {
                    if (way > 0) dc.DrawLine(new Pen(new SolidColorBrush(c), 2), new WPoint(40, 40), p);
                    dc.DrawEllipse(new SolidColorBrush(way > 0 ? c : Color.FromArgb(110, c.R, c.G, c.B)), null, p, way > 0 ? 8 : 6.5, way > 0 ? 8 : 6.5);
                    if (way > 0)
                    {
                        var t = new FormattedText(name, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 10.5, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                        dc.DrawText(t, new WPoint(p.X - t.Width / 2, p.Y - t.Height / 2));
                    }
                }));
            }
        foreach (var e in ends.OrderBy(e => e.Toward)) e.Draw();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        foreach (var (_, dir, _) in Axes)
            foreach (int way in new[] { 1, -1 })
                if ((Flat(dir * way, out _) - p).Length < 9)
                {
                    var d = dir * way;
                    double tilt = Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI;
                    double turn = Math.Abs(d.Y) > 0.99 ? _view.Turn : Math.Atan2(-d.X, d.Z) * 180 / Math.PI;
                    _view.SetView(turn, Math.Clamp(tilt, -89, 89));
                    e.Handled = true;
                    return;
                }
    }
}

/// <summary>Blender's grid floor under the model, with the red and green lines through the middle.</summary>
public sealed class GridFloor : FrameworkElement
{
    readonly ModelViewer _view;
    public GridFloor(ModelViewer view) { _view = view; Width = 256; Height = 192; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        if (_view.Shown is not { } m) return;
        float r = Math.Max(0.0001f, m.Radius);
        float floor = m.Middle.Y - m.HalfY;
        // Lines about a quarter of the model apart, at a round number of steps.
        double raw = r / 4, pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = new[] { 1, 2, 5, 10 }.Select(k => k * pow).First(s => s >= raw);
        int n = (int)Math.Ceiling(r * 2.2 / step);
        (WPoint P, double Far) At(double x, double z)
        {
            var v = (new Vector3((float)x, floor, (float)z) - m.Middle) / r;
            var (px, py, far) = ModelRenderer.Project(v.X, v.Y, v.Z, _view.Turn, _view.Tilt, _view.Zoom);
            return (new WPoint(px, py), far);
        }
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(150, 0x55, 0x55, 0x55)), 0.5);
        var red = new Pen(new SolidColorBrush(Color.FromRgb(0x9C, 0x3A, 0x48)), 0.9);
        var green = new Pen(new SolidColorBrush(Color.FromRgb(0x5E, 0x84, 0x1E)), 0.9);
        double cx = Math.Round(m.Middle.X / step) * step, cz = Math.Round(m.Middle.Z / step) * step;
        void Line(double x0, double z0, double x1, double z1, Pen pen)
        {
            var (a, fa) = At(x0, z0);
            var (b, fb) = At(x1, z1);
            if (fa < 0.3 || fb < 0.3) return;
            dc.DrawLine(pen, a, b);
        }
        for (int i = -n; i <= n; i++)
        {
            double x = cx + i * step, z = cz + i * step;
            Line(x, cz - n * step, x, cz + n * step, Math.Abs(x) < step / 2 ? green : grid);
            Line(cx - n * step, z, cx + n * step, z, Math.Abs(z) < step / 2 ? red : grid);
        }
    }
}
