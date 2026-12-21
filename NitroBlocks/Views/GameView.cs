using NitroBlocks.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Images;

namespace NitroBlocks.Views;

/// <summary>The Code tab: blocks, costumes, backdrops and sounds on top, all sprites at the bottom.</summary>
public sealed class GameView : UserControl
{
    static readonly FontFamily Icons = new("Segoe MDL2 Assets");

    readonly GameTab _tab;
    readonly CostumesPanel _costumes;
    readonly BackdropsPanel _backdrops;
    public BackdropsPanel BackdropPage => _backdrops;
    public CostumesPanel CostumePage => _costumes;
    readonly SoundsPanel _sounds;
    public SoundsPanel SoundPage => _sounds;
    readonly ModelsPanel _models;
    readonly BudgetPanel _budget;
    internal BudgetPanel BudgetPage => _budget;
    readonly BannerPanel _banner;
    readonly List<RadioButton> _pages = new();
    readonly FrameworkElement[] _views;
    readonly WrapPanel _sprites = new() { Margin = new Thickness(6) };
    readonly Border _message;
    readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x7A5A00) };
    readonly TextBox _title = new() { Width = 98, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 2, 4, 2), MaxLength = 40, ToolTip = "The name of your game, shown in the DS menu" };
    readonly ComboBox _fps = new() { ItemsSource = new[] { "30 fps", "60 fps" }, Margin = new Thickness(6, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "30 is like Scratch. 60 is smoother, and forever loops run twice as often." };
    readonly TextBox _name, _x, _y, _size, _dir;
    readonly Border _showOn, _showOff; // the two eye buttons: shown or hidden when the game starts
    readonly WrapPanel _stageCol = new() { Orientation = Orientation.Vertical };
    readonly Border _stageTile = new();
    readonly TextBlock _backdropCount = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly ComboBox _showWorld = new() { ToolTip = "Show only the sprites of one world down here (and the ones in every world). New sprites go into that world.", FontSize = 11, MinWidth = 110 };
    readonly Grid _props;
    readonly Grid _strip = new() { Background = Theme.Tone(0xE9ECF2) };
    readonly Border _bottom = new() { BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 1, 0, 0) };
    readonly DirectionDial _dial;
    readonly ColumnDefinition _stageColumn = new() { Width = new GridLength(118) };
    bool _filling;

    public BlockCanvas Canvas { get; } = new();
    public BlockPalette Palette { get; } = new();
    public BlockFinder Finder { get; }
    readonly CodeArea _code;
    readonly Controls.RoomyGrid _body = new();
    public const double StripHeight = 262;
    /// <summary>The bar above the sprites and the Stage.</summary>
    public GridSplitter StripBar { get; } = new() { Height = 7, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Theme.Tone(0xE9ECF1), Cursor = System.Windows.Input.Cursors.SizeNS };
    readonly GridSplitter _split = new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Tone(0xE9ECF1) };
    GridLength _paletteWidth = new(Panes.Get("blocks", 0, 292));
    bool _showPalette = true;
    public event Action? RunRequested;
    public event Action? BuildRequested;
    /// <summary>Only in mods.</summary>
    public event Action? PatchRequested;

    public GameView(GameTab tab)
    {
        _tab = tab;
        bool mod = tab.IsMod;
        Canvas.Init(tab);
        _code = new CodeArea(Canvas);
        Canvas.IsTrash = p => Palette.IsVisible && new Rect(Palette.RenderSize).Contains(Palette.PointFromScreen(p));
        Finder = new BlockFinder(tab) { Margin = new Thickness(12, 0, 8, 0) };
        Finder.Picked += f =>
        {
            if (!_tab.Project.Sprites.Contains(f.Sprite)) return;
            if (_tab.Sprite != f.Sprite) _tab.Select(f.Sprite);
            if (_page != 0) ShowPage(0);
            Canvas.Reveal(f.Block);
        };
        _costumes = new CostumesPanel(tab);
        _backdrops = new BackdropsPanel(tab);
        _sounds = new SoundsPanel(tab);
        _models = new ModelsPanel(tab);
        _budget = new BudgetPanel(tab);
        _banner = new BannerPanel(tab);
        _views = new FrameworkElement[] { _code, _costumes, _backdrops, _sounds, _models, _budget, _banner };

        // ---- top bar
        var pages = new WrapPanel();
        foreach (var (text, glyph) in new[] { ("Code", ""), ("Costumes", ""), ("Backdrops", ""), ("Sounds", ""), ("Models", "\uF158"), ("Budget", "\uE9D9"), ("Icon & Banner", "\uE91B") })
        {
            int i = _pages.Count;
            UIElement icon = i == 0 ? new System.Windows.Shapes.Path { Data = Looks.Blocks, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) }
                : new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 13, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var r = new RadioButton
            {
                GroupName = "page", Margin = new Thickness(0, 0, 1, 0), IsChecked = i == 0, Padding = new Thickness(11, 7, 12, 8), Template = Looks.Tab, Cursor = Cursors.Hand, FocusVisualStyle = null,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = text, FontWeight = FontWeights.SemiBold } } },
            };
            // The Stage's backdrops are its costumes: they share one tab, named after what's picked.
            if (i == 1) _costumesLabel = (TextBlock)((StackPanel)r.Content).Children[1];
            if (i == 2) r.Visibility = Visibility.Collapsed;
            if (icon is System.Windows.Shapes.Path blocks) blocks.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { Source = r });
            r.Checked += (_, _) => ShowPage(i);
            if (mod && i > 0) r.Visibility = Visibility.Collapsed;
            _pages.Add(r);
            pages.Children.Add(r);
        }
        Button Act(string glyph, string text, string tip, Action act, uint color)
        {
            var b = new Button
            {
                Margin = new Thickness(5, 0, 0, 0), Padding = new Thickness(8, 3, 8, 3), ToolTip = tip,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = glyph, FontFamily = Icons, Foreground = Theme.Tone(color), Margin = new Thickness(0, 1, 0, 1), FontSize = 14, VerticalAlignment = VerticalAlignment.Center } } },
            };
            System.Windows.Automation.AutomationProperties.SetName(b, text);
            b.Click += (_, _) => act();
            return b;
        }
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                _title, _fps,
                Act("", "Build", mod ? "Save the modded game as a new DS file (Ctrl+B)" : "Save your game as a real DS file (Ctrl+B)", () => BuildRequested?.Invoke(), 0xE67E22),
                Act("", "Run", mod ? "Play the game with your mod in it (F5)" : "Play your game in the emulator (F5)", () => RunRequested?.Invoke(), 0x27AE60),
            },
        };
        if (mod)
        {
            _fps.Visibility = Visibility.Collapsed;
            _title.Width = 150;
            _title.ToolTip = "The name of your mod";
            right.Children.Insert(2, Act("\uE72D", "Make a patch", "Save your mod as a small patch file that you can share (it doesn't have the game in it)", () => PatchRequested?.Invoke(), 0x8E44AD));
        }
        // On a narrow window the second half goes on its own row.
        right.Margin = new Thickness(0, 4, 8, 4);
        right.VerticalAlignment = VerticalAlignment.Center;
        var bar = new Border { Background = Theme.Tone(0xE9ECF1), BorderBrush = Theme.Tone(0xCFD4DD), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 5, 0, 0), Child = new DockPanel() };
        var tools = new DockPanel { Children = { right, Finder } };
        DockPanel.SetDock(right, Dock.Right);
        Finder.HorizontalAlignment = HorizontalAlignment.Left;
        // On a narrow window the tools go above the tabs, so the tabs still touch their page.
        void Arrange(double width)
        {
            pages.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            bool wide = pages.DesiredSize.Width + tools.DesiredSize.Width + 4 <= width;
            var box = (DockPanel)bar.Child;
            if (box.Children.Count > 0 && (box.Children[0] == pages) == wide) return;
            box.Children.Clear();
            DockPanel.SetDock(pages, Dock.Left);
            DockPanel.SetDock(tools, Dock.Top);
            box.Children.Add(wide ? pages : tools);
            box.Children.Add(wide ? tools : pages);
        }
        Arrange(2000);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);

        // ---- messages from building
        var close = new Button { Content = "", FontFamily = Icons, FontSize = 9, Padding = new Thickness(5, 3, 5, 3), VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        close.Click += (_, _) => Tell(null);
        DockPanel.SetDock(close, Dock.Right);
        _message = new Border { Visibility = Visibility.Collapsed, Background = Theme.Tone(0xFFF7E0), BorderBrush = Theme.Tone(0xF0D890), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 6, 6, 6), Child = new DockPanel { Children = { close, _messageText } } };

        // It goes away by itself, but not while the mouse is on it or another page is in front of it.
        _messageTimer.Tick += (_, _) => HideMessage();
        _message.MouseEnter += (_, _) => TimeMessage();
        _message.MouseLeave += (_, _) => TimeMessage();
        _message.IsVisibleChanged += (_, _) => TimeMessage();

        // ---- the picked sprite's starting values
        // Rounded boxes, like pills.
        TextBox Box(double w, string tip) => new() { Width = w, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(2, 0, 2, 0), ToolTip = tip, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        _name = Box(118, "The sprite's name"); _name.TextAlignment = TextAlignment.Left;
        _x = Box(44, "Where it starts: -128 (left) to 127 (right). Click it and turn the mouse wheel to change it (Shift: by 10).");
        _y = Box(44, "Where it starts: -96 (bottom) to 95 (top). Click it and turn the mouse wheel to change it (Shift: by 10).");
        _size = Box(44, "Starting size in percent. Click it and turn the mouse wheel to change it (Shift: by 10).");
        _dir = Box(44, "Starting direction: 90 = right, -90 = left, 0 = up. Click it for a dial, or turn the mouse wheel (Shift: by 15).");
        Border Pill(TextBox t)
        {
            var b = new Border { CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1), BorderBrush = Theme.Tone(0xCDD2DC), Background = Theme.Tone(0xFFFFFF), Padding = new Thickness(9, 4, 9, 4), Child = t, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.IBeam, Margin = new Thickness(0, 3, 0, 3) };
            t.GotKeyboardFocus += (_, _) => { b.BorderBrush = Theme.Main; b.BorderThickness = new Thickness(2); b.Padding = new Thickness(8, 3, 8, 3); };
            t.LostKeyboardFocus += (_, _) => { b.BorderBrush = Theme.Tone(0xCDD2DC); b.BorderThickness = new Thickness(1); b.Padding = new Thickness(9, 4, 9, 4); };
            b.MouseLeftButtonDown += (_, e) => { t.Focus(); t.SelectAll(); e.Handled = true; };
            return b;
        }
        TextBlock L(string t, double left = 12) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, 7, 0), Foreground = Theme.Tone(0x50566A), FontWeight = FontWeights.SemiBold, FontSize = 11.5 };
        TextBlock Arrow(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 4, 0), Foreground = Theme.Tone(0x8A90A0), FontSize = 15 };
        Border Eye(string glyph, string tip, bool shown)
        {
            var b = new Border { Width = 34, Height = 30, Cursor = Cursors.Hand, ToolTip = tip, BorderBrush = Theme.Tone(0xCDD2DC), BorderThickness = new Thickness(1),
                CornerRadius = shown ? new CornerRadius(8, 0, 0, 8) : new CornerRadius(0, 8, 8, 0) };
            var eye = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var g = new Grid { Children = { eye } };
            // Hidden: the eye with a line through it.
            if (!shown) g.Children.Add(new System.Windows.Shapes.Line { X1 = 10, Y1 = 21, X2 = 23, Y2 = 7, StrokeThickness = 1.6, Stroke = Theme.Tone(0x8A90A0), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            b.Child = g;
            b.MouseLeftButtonDown += (_, _) => { if (_tab.Sprite != _tab.Project.Stage && _tab.Sprite.Visible != shown) _tab.Edit(() => _tab.Sprite.Visible = shown); };
            return b;
        }
        _showOn = Eye("\uE7B3", "Shown when the game starts", true);
        _showOff = Eye("\uE7B3", "Hidden when the game starts", false);
        _props = new Grid { Margin = new Thickness(12, 7, 10, 5) };
        static WrapPanel Bit(params UIElement[] parts) { var w = new WrapPanel(); foreach (var p in parts) w.Children.Add(p); return w; }
        var dirPill = Pill(_dir);
        var row1 = new WrapPanel { Children = { Bit(L("Sprite", 0), Pill(_name)), Bit(Arrow("↔"), L("x", 0), Pill(_x)), Bit(Arrow("↕"), L("y", 0), Pill(_y)) } };
        var row2 = new WrapPanel { Margin = new Thickness(0, 2, 0, 0), Children = { Bit(L("Show", 0), _showOn, _showOff), Bit(L("Size", 16), Pill(_size)), Bit(L("Direction", 16), dirPill) } };
        _props.Children.Add(new StackPanel { Children = { row1, row2 } });
        // Clicking the direction opens a dial, with how the picture turns.
        _dial = new DirectionDial(dirPill);
        _dial.Turning += d => { _dir.Text = Short(d); };
        _dial.Turned += d => { if (_tab.Sprite != _tab.Project.Stage && Short(d) != Short(_tab.Sprite.Direction)) _tab.Edit(() => _tab.Sprite.Direction = d); };
        _dial.Style += r => { if (_tab.Sprite != _tab.Project.Stage && r != _tab.Sprite.Rotation) _tab.Edit(() => _tab.Sprite.Rotation = r); };
        dirPill.MouseLeftButtonUp += (_, _) => { if (_tab.Sprite != _tab.Project.Stage) _dial.Open(_tab.Sprite.Direction, _tab.Sprite.Rotation); };
        _dir.PreviewMouseLeftButtonUp += (_, _) => { if (_tab.Sprite != _tab.Project.Stage && !_dial.IsOpen) _dial.Open(_tab.Sprite.Direction, _tab.Sprite.Rotation); };

        Commit(_name, s => _tab.RenameSprite(_tab.Sprite, s));
        Number(_x, v => _tab.Sprite.X = v, () => _tab.Sprite.X, -300, 300, 1, 10);
        Number(_y, v => _tab.Sprite.Y = v, () => _tab.Sprite.Y, -300, 300, 1, 10);
        Number(_size, v => _tab.Sprite.Size = v, () => _tab.Sprite.Size, 5, 800, 1, 10);
        Number(_dir, v => _tab.Sprite.Direction = v, () => _tab.Sprite.Direction, -360, 360, 1, 15);
        _showWorld.SelectionChanged += (_, _) =>
        {
            if (_filling || _showWorld.SelectedIndex < 0) return;
            _tab.NewSpritesWorld = _showWorld.SelectedIndex == 0 ? null : _tab.Project.Worlds.ElementAtOrDefault(_showWorld.SelectedIndex - 1);
            FillSprites();
        };
        _fps.SelectionChanged += (_, _) => { if (!_filling) _tab.Edit(() => _tab.Project.FramesPerSecond = _fps.SelectedIndex == 1 ? 60 : 30); };
        Commit(_title, s => { if (s.Trim().Length > 0 && s.Trim() != _tab.Project.Title) _tab.Edit(() => _tab.Project.Title = s.Trim()); });

        // ---- sprites
        // Two cards: the sprites with the picked one's values on top, and the Stage on the right.
        var strip = _strip;
        strip.ColumnDefinitions.Add(new ColumnDefinition());
        strip.ColumnDefinitions.Add(_stageColumn);
        Border Card(UIElement child, int col) { var c = new Border { Background = Theme.Tone(0xF8F9FB), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(col == 0 ? 8 : 4, 8, col == 0 ? 4 : 8, 8), Child = child }; Grid.SetColumn(c, col); strip.Children.Add(c); return c; }
        var spritesCard = new DockPanel();
        var propBox = new Border { BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 0, 1), Child = _props };
        DockPanel.SetDock(propBox, Dock.Top);
        spritesCard.Children.Add(propBox);
        Card(spritesCard, 0);
        // The Stage: its picture, how many backdrops, and a button for another one.
        var stageHead = new Border { BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 9, 0, 9), Child = new TextBlock { Text = "Stage", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center } };
        _stageTile.Width = 84; _stageTile.Height = 62; _stageTile.Margin = new Thickness(0, 12, 0, 10); _stageTile.CornerRadius = new CornerRadius(8); _stageTile.Cursor = Cursors.Hand; _stageTile.ClipToBounds = true;
        _stageTile.ToolTip = "The Stage: scripts for the whole game, and the backdrops";
        var stageAdd = RoundButton("\uEB9F", "Add a backdrop", () => { ShowPage(2); _backdrops.AddMenu(_stageAddButton!); });
        _stageAddButton = stageAdd;
        stageAdd.HorizontalAlignment = HorizontalAlignment.Center; stageAdd.VerticalAlignment = VerticalAlignment.Bottom; stageAdd.Margin = new Thickness(0, 0, 0, 12);
        var stageInfo = new StackPanel { Children = { _stageTile, new TextBlock { Text = "Backdrops", FontSize = 11.5, Foreground = Theme.Tone(0x60667A), HorizontalAlignment = HorizontalAlignment.Center }, _backdropCount } };
        var stageBody = new Grid { Children = { stageInfo, stageAdd } };
        DockPanel.SetDock(stageHead, Dock.Top);
        // The whole card is the Stage's button: it lights up under the mouse.
        _stageCard = Card(new DockPanel { Children = { stageHead, stageBody }, Background = Brushes.Transparent }, 1);
        _stageCard.Cursor = Cursors.Hand;
        _stageCard.ToolTip = "The Stage: scripts for the whole game, and the backdrops";
        _stageCard.MouseEnter += (_, _) => StageLook();
        _stageCard.MouseLeave += (_, _) => StageLook();
        _stageCard.MouseLeftButtonUp += (_, e) => { if (e.Handled) return; _tab.Select(_tab.Project.Stage); ShowPage(0); Canvas.Focus(); };
        var budget = new Button { Content = "Budget…", FontSize = 11, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(14, 0, 0, 0), ToolTip = "What the game takes of the DS: picture memory for each world, memory, 3D, sprites, and how busy the DS is while it runs" };
        budget.Click += (_, _) => Dialogs.BudgetWindow.Open(Window.GetWindow(this)!, _tab);
        _showWorld.Margin = new Thickness(0, 0, 14, 0);
        var meter = new WrapPanel { Margin = new Thickness(10, 0, 10, 5), Children = { _showWorld, _picsMeter.View, _memMeter.View, budget } };
        _picsMeter.View.Margin = new Thickness(0, 2, 14, 2);
        _memMeter.View.Margin = new Thickness(0, 2, 0, 2);
        DockPanel.SetDock(meter, Dock.Bottom);
        spritesCard.Children.Add(meter);
        var addSprite = RoundButton("\uE77B", "Add a sprite: 2D or 3D", AddSpriteMenu);
        addSprite.MouseEnter += (_, _) => AddSpriteMenu();
        addSprite.ToolTip = null;
        _addSpriteButton = addSprite;
        addSprite.HorizontalAlignment = HorizontalAlignment.Right; addSprite.VerticalAlignment = VerticalAlignment.Bottom; addSprite.Margin = new Thickness(0, 0, 14, 4);
        spritesCard.Children.Add(new Grid { Children = { new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sprites }, addSprite } });

        DockPanel.SetDock(bar, Dock.Top);
        var bottom = _bottom;
        bottom.Child = mod ? ModBar() : strip;
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(_message, Dock.Bottom);
        var center = new Grid();
        foreach (var v in _views) center.Children.Add(v);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = _paletteWidth });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        // The code on top; under it a bar to drag, and the sprites and the Stage, as tall as it was dragged (double-click: back to normal).
        var rest = new Grid();
        rest.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        rest.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var stripRow = new RowDefinition { Height = mod ? GridLength.Auto : new GridLength(Panes.Get("strip", 0, StripHeight)), MinHeight = mod ? 0 : 150 };
        rest.RowDefinitions.Add(stripRow);
        var top = new DockPanel { Children = { _message, center } };
        StripBar.Visibility = mod ? Visibility.Collapsed : Visibility.Visible;
        StripBar.ToolTip = "Drag up or down: the sprites and the Stage get taller or shorter. Double-click: back to normal.";
        // A little grip in its middle, so it looks like something to drag.
        var grip = new Border { Width = 40, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.Tone(0xB4BAC6), IsHitTestVisible = false, Visibility = StripBar.Visibility };
        Grid.SetRow(grip, 1);
        StripBar.MouseDoubleClick += (_, _) => { stripRow.Height = new GridLength(StripHeight); Panes.Set("strip", StripHeight); };
        Grid.SetRow(StripBar, 1); Grid.SetRow(bottom, 2);
        rest.Children.Add(top); rest.Children.Add(StripBar); rest.Children.Add(grip); rest.Children.Add(bottom);
        // As tall as it was dragged, but the code keeps some room.
        Panes.OnDrag(rest, () =>
        {
            double h = Math.Max(150, Math.Min(stripRow.Height.IsAbsolute ? stripRow.Height.Value : stripRow.ActualHeight, rest.ActualHeight - 125));
            stripRow.Height = new GridLength(h);
            Panes.Set("strip", h);
        });
        // A smaller window: the code keeps some room, without forgetting how tall it was dragged.
        rest.SizeChanged += (_, _) =>
        {
            if (mod) return;
            double want = Panes.Get("strip", 0, StripHeight), room = Math.Max(150, rest.ActualHeight - 125);
            stripRow.Height = new GridLength(Math.Min(want, room));
        };
        Grid.SetColumn(_split, 1); Grid.SetColumn(rest, 2);
        _body.Children.Add(Palette); _body.Children.Add(_split); _body.Children.Add(rest);
        Content = new DockPanel { Children = { bar, _body } };
        Panes.OnDrag(_body, () => { _paletteWidth = _body.ColumnDefinitions[0].Width; Panes.Set("blocks", _paletteWidth.Value); });
        (_body.Wide, _body.Others, _body.Least) = (_body.ColumnDefinitions[0], 205, 140);
        Palette.Init(tab, this);

        tab.Changed += Refresh;
        _measureTimer.Tick += (_, _) => Measure();
        IsVisibleChanged += (_, _) => { if (IsVisible) ShowMeter(); };
        WatchDragging();
        ShowPage(0);
        Refresh();
    }

    /// <summary>What's at the bottom of a mod, where games have their sprites: which game it changes, and where to look for addresses.</summary>
    FrameworkElement ModBar()
    {
        var info = _tab.Project.Mod!;
        Button To(string glyph, string text, string tip, ICommand command) => new()
        {
            Command = command, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(9, 4, 9, 4), VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = glyph, FontFamily = Icons, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = text } } },
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), Children = { To("\uE71E", "Find a number", "The Memory Finder (Ctrl+M): finds where the running game keeps lives, coins and other numbers", AppCommands.OpenFinder), To("\uE943", "Read the code", "The Code Viewer (Ctrl+E): shows the game's own code", AppCommands.OpenCode) } };
        var name = new TextBlock { Text = "Changes: " + info.Game, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var more = new TextBlock { Text = $"{(info.Code.All(char.IsAsciiLetterOrDigit) ? info.Code + ", " : "")}{info.Size / 1048576.0:0.#} MB. Your copy of the game stays the way it is.", FontSize = 11, Foreground = Theme.Tone(0x60667A), TextTrimming = TextTrimming.CharacterEllipsis };
        DockPanel.SetDock(buttons, Dock.Right);
        return new DockPanel { Background = Theme.Tone(0xEEF1F7), Height = 48, Children = { buttons, new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, more } } } };
    }

    // ================================================================ pages

    int _page;

    public void ShowPage(int page)
    {
        FinishTyping();
        bool stage = _tab.Sprite == _tab.Project.Stage;
        // Page 1 is "Costumes" for a sprite and "Backdrops" for the Stage; the backdrops always belong to the Stage.
        if (page == 1 && stage && !_tab.IsMod) page = 2;
        if (page == 2 && !stage) { _page = 2; _tab.Select(_tab.Project.Stage); }
        _page = page;
        int button = page == 2 ? 1 : page;
        for (int i = 0; i < _views.Length; i++) _views[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        if (_pages[button].IsChecked != true) _pages[button].IsChecked = true;
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Background = Theme.Tone(i == button ? 0xF8F8FAu : 0xDFE3EAu);
            _pages[i].BorderBrush = Theme.Tone(0xCFD4DD);
            _pages[i].Foreground = i == button ? Theme.MainInk : Theme.Tone(0x50566A);
        }
        PlacePalette();
        RefreshPage();
    }

    /// <summary>The list of blocks is only there on the Code page.</summary>
    void PlacePalette()
    {
        var col = _body.ColumnDefinitions[0];
        if (Palette.Visibility == Visibility.Visible && col.Width.Value > 0) _paletteWidth = col.Width;
        bool on = _page == 0 && _showPalette;
        col.MinWidth = on ? 140 : 0;
        col.Width = on ? _paletteWidth : new GridLength(0);
        Palette.Visibility = _split.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowPalette(bool on) { _showPalette = on; PlacePalette(); }

    /// <summary>Ctrl+F.</summary>
    public void StartFind() => Finder.Start();

    public ModelsPanel ModelsPage => _models;
    public BannerPanel BannerPage => _banner;

    /// <summary>For tests: every page button can be seen and clicked.</summary>
    public bool PageButtonsFree => _pages.Where(b => b.Visibility == Visibility.Visible).All(b =>
    {
        var at = b.TranslatePoint(new Point(b.ActualWidth - 4, b.ActualHeight / 2), this);
        return InputHitTest(at) is DependencyObject hit && (hit == b || b.IsAncestorOf(hit));
    });

    /// <summary>Asks how to convert a 3D model file and adds it to the game.</summary>
    /// <summary>The Models page (the "turn into 3D" block's menu sends you there to add a model).</summary>
    public void ShowModelsPage()
    {
        _pages[4].Visibility = Visibility.Visible;
        ShowPage(4);
        _pages[4].IsChecked = true;
    }

    public void UploadModel(string path)
    {
        _models.TryUpload(new[] { path });
        if (_tab.Project.ModelOf(_tab.Sprite) != null && _tab.Sprite != _tab.Project.Stage) ShowPage(4);
    }

    public void FocusCurrent() { if (_page == 0) Canvas.Focus(); }

    /// <summary>Takes over whatever is still being typed in a slot or a box.</summary>
    public void FinishTyping()
    {
        Canvas.CloseEditor(true);
        if (_page == 3 && _sounds.Editor.IsKeyboardFocusWithin) _sounds.Editor.FinishTyping();
        if (Keyboard.FocusedElement is TextBox t && (t == _title || _props.Children.Contains(t))) t.RaiseEvent(new RoutedEventArgs(LostFocusEvent, t));
    }

    internal double MessageOpacityForTest => _message.Opacity;
    internal string MessageForTest => _message.Visibility == Visibility.Visible ? _messageText.Text : "";

    public void Tell(string? text)
    {
        _messageText.Text = text ?? "";
        _message.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        TimeMessage();
    }

    readonly System.Windows.Threading.DispatcherTimer _messageTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    /// <summary>The five seconds start again.</summary>
    void TimeMessage()
    {
        _messageTimer.Stop();
        _message.BeginAnimation(OpacityProperty, null);
        if (_message.IsVisible && !_message.IsMouseOver) _messageTimer.Start();
    }

    void HideMessage()
    {
        _messageTimer.Stop();
        if (!SystemParameters.ClientAreaAnimation) { Tell(null); return; }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromSeconds(0.3));
        var text = _messageText.Text;
        // A new message, or the mouse, stops the fading: then it stays.
        fade.Completed += (_, _) => { if (_message.Opacity < 0.01 && _messageText.Text == text) Tell(null); };
        _message.BeginAnimation(OpacityProperty, fade);
    }

    void RefreshPage()
    {
        if (_page == 1) _costumes.Refresh();
        else if (_page == 2) _backdrops.Refresh();
        else if (_page == 3) _sounds.Refresh();
        else if (_page == 4) _models.Refresh();
        else if (_page == 5) _budget.Refresh();
        else if (_page == 6) _banner.Refresh();
    }

    /// <summary>A thin bar that fills up: green, orange near the end, red when it's full.</summary>
    sealed class Meter
    {
        readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3) };
        readonly TextBlock _text = new() { FontSize = 11, Foreground = Theme.Tone(0x60667A), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) };
        public readonly StackPanel View;
        public string Text => _text.Text;
        public double Part { get; private set; }
        public Meter(string name, string tip)
        {
            var track = new Border { Width = 110, Height = 7, CornerRadius = new CornerRadius(3), Background = Theme.Tone(0xD9DDE6), VerticalAlignment = VerticalAlignment.Center, Child = _fill };
            View = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = tip, Background = Brushes.Transparent, Children = { new TextBlock { Text = name, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Tone(0x60667A), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) }, track, _text } };
        }
        public void Show(int used, int limit, string text)
        {
            Part = Math.Clamp(used / (double)limit, 0, 1);
            _fill.Width = 110 * Part;
            _fill.Background = Theme.Tone(Part >= 0.95 ? 0xE5484Du : Part >= 0.75 ? 0xF0A030u : 0x46B866u);
            _text.Text = text;
        }
    }

    readonly Meter _picsMeter = new("Costumes", "How much of the DS's sprite picture memory the costumes take (128 KB). Smaller costumes or fewer of them make room.");
    readonly Meter _memMeter = new("Memory", "How much of the DS's 3 MB of game memory the game takes: blocks, backdrops, sounds and 3D models. \"About\" means it's guessed; building or running the game measures it.");

    /// <summary>The meters: measured after a build, guessed from the sizes of everything otherwise.</summary>
    public void ShowMeter()
    {
        var p = _tab.Project;
        if (_tab.LastBuild is { } b) { ShowBuilt(b); return; }
        if (_measured is { } m && m.Version == _tab.Version && m.Loads == _tab.Loads) { ShowBuilt(m.Built); return; }
        int pics = BuildResult.CostumeLimit - CostumesPanel.Room(p);
        int mem = BuildResult.MemoryLimit - RoomPicker.Memory(p);
        _picsMeter.Show(pics, BuildResult.CostumeLimit, $"{pics / 1024} of 128 KB");
        _memMeter.Show(mem, BuildResult.MemoryLimit, $"about {mem / 1048576.0:0.0} of 3 MB".Replace(',', '.'));
        // Then it's measured: the game is built in the background, a moment after the last change.
        _measureTimer.Stop();
        _measureTimer.Start();
    }

    void ShowBuilt(BuildResult b)
    {
        _picsMeter.Show(b.CostumeBytes, BuildResult.CostumeLimit, $"{b.CostumeBytes / 1024} of 128 KB");
        _memMeter.Show(b.MemoryBytes, BuildResult.MemoryLimit, $"{b.MemoryBytes / 1048576.0:0.00} of 3 MB".Replace(',', '.'));
    }

    (int Version, int Loads, BuildResult Built)? _measured;
    readonly System.Windows.Threading.DispatcherTimer _measureTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    bool _measuring;

    async void Measure()
    {
        _measureTimer.Stop();
        if (_measuring || _tab.IsMod || !IsVisible) return;
        _measuring = true;
        int version = _tab.Version, loads = _tab.Loads;
        var copy = _tab.Project.Copy();
        try
        {
            var built = await Task.Run(() => { try { return GameBuilder.Build(copy); } catch (Exception) { return null; } });
            if (built != null && version == _tab.Version && loads == _tab.Loads) { _measured = (version, loads, built); ShowBuilt(built); }
        }
        finally { _measuring = false; }
        if (version != _tab.Version || loads != _tab.Loads) _measureTimer.Start();
    }

    internal (string Pics, string Memory, double MemoryPart) MeterForTest => (_picsMeter.Text, _memMeter.Text, _memMeter.Part);

    TextBlock? _costumesLabel;
    internal void ClickStageForTest() => ClickStageCardForTest();
    internal (string Tab, int Page, bool BackdropsTabShown) PagesForTest => (_costumesLabel?.Text ?? "", _page, _pages[2].Visibility == Visibility.Visible);

    void Refresh()
    {
        var p = _tab.Project;
        var s = _tab.Sprite;
        bool stage = s == p.Stage;
        if (_costumesLabel != null) _costumesLabel.Text = stage ? "Backdrops" : "Costumes";
        if (_page is 1 or 2 && _page != (stage ? 2 : 1)) ShowPage(stage ? 2 : 1);
        // A sprite is 2D or 3D: a 3D one has no costumes tab, a 2D one (and the Stage) no models tab.
        if (!_tab.IsMod)
        {
            bool threeD = !stage && (p.ModelOf(s) != null || s.AllBlocks().Any(b => b.Op == "tomodel"));
            _pages[1].Visibility = threeD ? Visibility.Collapsed : Visibility.Visible;
            _pages[4].Visibility = threeD ? Visibility.Visible : Visibility.Collapsed;
            if (_page == 1 && threeD || _page == 4 && !threeD) ShowPage(0);
        }
        _filling = true;
        _title.Text = p.Title;
        _fps.SelectedIndex = p.FramesPerSecond == 60 ? 1 : 0;
        _name.Text = s.Name;
        _x.Text = Short(s.X); _y.Text = Short(s.Y); _size.Text = Short(s.Size); _dir.Text = Short(s.Direction);
        foreach (var (b, on) in new[] { (_showOn, s.Visible), (_showOff, !s.Visible) })
        {
            b.Background = on ? Theme.MainSoft : Theme.Tone(0xFFFFFF);
            var g = (Grid)b.Child;
            ((TextBlock)g.Children[0]).Foreground = on ? Theme.MainInk : Theme.Tone(0x8A90A0);
            if (g.Children.Count > 1) ((System.Windows.Shapes.Line)g.Children[1]).Stroke = on ? Theme.MainInk : Theme.Tone(0x8A90A0);
        }
        if (_tab.NewSpritesWorld != null && !p.Worlds.Contains(_tab.NewSpritesWorld)) _tab.NewSpritesWorld = null;
        _showWorld.ItemsSource = new[] { "All worlds" }.Concat(p.Worlds).ToList();
        _showWorld.SelectedIndex = _tab.NewSpritesWorld == null ? 0 : p.Worlds.IndexOf(_tab.NewSpritesWorld) + 1;
        _showWorld.Visibility = p.Worlds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _props.IsEnabled = !stage;
        _props.Opacity = stage ? 0.45 : 1;
        _filling = false;
        ShowMeter();
        Canvas.Show(s);
        RefreshPage();
        FillSprites();
    }

    static string Short(double v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);

    void Commit(TextBox box, Action<string> done)
    {
        box.LostFocus += (_, _) => { if (!_filling) done(box.Text); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { done(box.Text); box.SelectAll(); e.Handled = true; } };
    }

    void Number(TextBox box, Action<double> set, Func<double> get, double min, double max, double step, double big)
    {
        Commit(box, s =>
        {
            if (!double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) { box.Text = Short(get()); return; }
            v = Math.Clamp(v, min, max);
            if (Short(v) == Short(get())) { box.Text = Short(v); return; }
            _tab.Edit(() => set(v));
        });
        // Clicked, the mouse wheel turns it up and down: one step for Undo when the wheel stops.
        var done = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        done.Tick += (_, _) => { done.Stop(); _tab.EndEdit(); };
        box.PreviewMouseWheel += (_, e) =>
        {
            if (!box.IsKeyboardFocused || _tab.Sprite == _tab.Project.Stage) return;
            e.Handled = true;
            double by = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? big : step;
            double v = Math.Clamp(Math.Round(get()) + Math.Sign(e.Delta) * by, min, max);
            if (box == _dir && (v > 180 || v <= -180)) v = v > 180 ? v - 360 : v + 360;
            if (Short(v) == Short(get())) return;
            _tab.BeginEdit();
            set(v);
            box.Text = Short(v);
            box.SelectAll();
            done.Stop(); done.Start();
        };
        box.LostKeyboardFocus += (_, _) => { if (done.IsEnabled) { done.Stop(); _tab.EndEdit(); } };
    }

    /// <summary>For tests: turns the mouse wheel over a clicked box (x, y, size or direction).</summary>
    internal void WheelForTest(string which, int notches)
    {
        var box = which switch { "x" => _x, "y" => _y, "size" => _size, _ => _dir };
        box.Focus();
        for (int i = 0; i < Math.Abs(notches); i++)
            box.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, notches > 0 ? 120 : -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        _tab.EndEdit();
    }
    internal DirectionDial DialForTest => _dial;
    internal void ClickStageCardForTest() => _stageCard!.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

    Border? _stageCard;

    void StageLook()
    {
        if (_stageCard == null) return;
        bool picked = _tab.Sprite == _tab.Project.Stage, over = _stageCard.IsMouseOver;
        _stageCard.BorderBrush = picked || over ? Theme.Main : Theme.Tone(0xD4D8E0);
        _stageCard.BorderThickness = new Thickness(picked ? 2 : 1);
        _stageCard.Background = over ? Theme.MainSoft : Theme.Tone(0xF8F9FB);
    }



    // ================================================================ the sprite strip

    /// <summary>The world's number in the corner of a sprite, when the game has worlds.</summary>
    FrameworkElement WorldTag(Sprite s, bool stage, FrameworkElement pic)
    {
        if (stage || _tab.Project.Worlds.Count == 0) return pic;
        int w = _tab.Project.WorldOf(s);
        var tag = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(3), CornerRadius = new CornerRadius(3), Padding = new Thickness(3, 0, 3, 0),
            Background = Theme.Tone(w < 0 ? 0x8A90A0u : 0x2BA6C8u), Child = new TextBlock { Text = w < 0 ? "all" : (w + 1).ToString(), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
        return new Grid { Children = { pic, tag } };
    }

    Border? _addSpriteButton, _stageAddButton;

    /// <summary>A round red button with an icon and a little plus, that floats over a corner.</summary>
    static Border RoundButton(string glyph, string tip, Action act)
    {
        var b = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = Theme.Main, Cursor = Cursors.Hand, ToolTip = tip,
            BorderBrush = Theme.MainSoft, BorderThickness = new Thickness(4),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.25 },
            Child = new Grid
            {
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 17, Foreground = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "+", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -1, 3, 0) },
                },
            },
        };
        b.MouseEnter += (_, _) => b.RenderTransform = new ScaleTransform(1.08, 1.08, 23, 23);
        b.MouseLeave += (_, _) => b.RenderTransform = null;
        b.MouseLeftButtonUp += (_, e) => { act(); e.Handled = true; };
        return b;
    }

    internal ContextMenu? AddSpriteMenuForTest;
    internal string TabsForTest => string.Join(", ", _pages.Where(b => b.Visibility == Visibility.Visible).Select(b => ((TextBlock)((StackPanel)b.Content).Children[1]).Text));
    internal int PageForTest => _page;
    internal void HoverAddSpriteForTest() => _addSpriteButton!.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });

    void AddSpriteMenu()
    {
        if (AddSpriteMenuForTest?.IsOpen == true) return;
        var m = Menu(("2D sprite", () => { }), ("Choose from the library…", SpriteFromLibrary), ("Upload a picture…", UploadSprite), ("Paint a new one", () =>
        {
            _tab.AddSprite(new Sprite { Name = "Sprite1", Costumes = { Costume.From("costume", CostumesPanel.Blank(32, 32)) } });
            ShowPage(1);
        }), ("3D sprite", () => { }), ("Upload a 3D model…", () =>
        {
            var d = new OpenFileDialog { Filter = ModelLoader.Filter };
            if (d.ShowDialog(Window.GetWindow(this)) == true) UploadModel(d.FileName);
        }), ("Pick a built-in 3D model…", () => _models.PickBuiltIn(sprite: true)), ("Either", () => { }), ("Load a sprite file (.nbsprite)…", () =>
        {
            var d = new OpenFileDialog { Filter = SpriteFile.Filter };
            if (d.ShowDialog(Window.GetWindow(this)) == true) LoadSpriteFile(d.FileName);
        }));
        // The group names are headings, not choices.
        foreach (var head in m.Items.OfType<MenuItem>().Where(i => i.Header is "2D sprite" or "3D sprite" or "Either").ToList())
        {
            int at = m.Items.IndexOf(head);
            m.Items.RemoveAt(at);
            if (at > 0) m.Items.Insert(at++, new Separator());
            m.Items.Insert(at, new MenuItem { Header = head.Header, IsEnabled = false, FontWeight = FontWeights.SemiBold });
        }
        AddSpriteMenuForTest = m;
        m.PlacementTarget = _addSpriteButton;
        m.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        m.IsOpen = true;
    }

    void FillSprites()
    {
        _sprites.Children.Clear();
        var p = _tab.Project;
        foreach (var s in p.Sprites)
        {
            bool picked = s == _tab.Sprite, stage = s == p.Stage;
            if (stage) { if (picked && !_tab.IsMod) _code.ShowSprite(Back()); continue; }
            if (!picked && _tab.NewSpritesWorld != null && s.World != null && s.World != _tab.NewSpritesWorld) continue;
            var img = p.ModelOf(s) is { } model ? ModelRenderer.Icon(model) : s.Costumes.FirstOrDefault()?.Image;
            var pic = new Image { Source = img == null ? null : ImageRenderer.ToBitmap(img), Stretch = Stretch.Uniform, Margin = new Thickness(8, 8, 8, 2), Height = 48 };
            RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.NearestNeighbor);
            var label = new TextBlock { Text = s.Name, FontSize = 11.5, FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 3, 4, 4), Foreground = picked ? Theme.OnMain : Theme.Tone(0x40465A) };
            var name = new Border { Background = picked ? Theme.Main : Brushes.Transparent, CornerRadius = new CornerRadius(0, 0, 8, 8), Child = label };
            DockPanel.SetDock(name, Dock.Bottom);
            var card = new Border
            {
                Width = 86, Height = 86, CornerRadius = new CornerRadius(10), Background = Theme.Tone(0xFFFFFF), Cursor = Cursors.Hand,
                BorderBrush = picked ? Theme.Main : Theme.Tone(0xD0D5DE), BorderThickness = new Thickness(picked ? 3 : 1),
                Child = new DockPanel { Children = { name, WorldTag(s, false, pic) } },
                ToolTip = s.World == null ? s.Name + (p.Worlds.Count > 0 ? " (in every world)" : "") : $"{s.Name} (world: {s.World})",
            };
            if (picked) card.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xFF, 0x4C, 0x4C), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.35 };
            card.MouseLeftButtonUp += (_, _) => { if (!_dragging && _tab.Sprite != s) { _tab.Select(s); Canvas.Focus(); } };
            card.ContextMenu = SpriteMenu(s);
            // The picked one has a trash button on its corner.
            var holder = new Grid { Margin = new Thickness(6, 8, 6, 4), Children = { card }, Tag = s };
            if (s.Screen == 1)
                holder.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 4, 0, 0), CornerRadius = new CornerRadius(3), Padding = new Thickness(2, 1, 2, 1),
                    Background = Theme.Tone(0x8A90A0), Opacity = 0.85, ToolTip = "Starts on the touch screen (right-click to change)",
                    Child = new TextBlock { Text = "\uE70D", FontFamily = Icons, FontSize = 8, Foreground = Brushes.White },
                });
            if (picked)
            {
                var trash = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Theme.Main, BorderBrush = Theme.Tone(0xFFFFFF), BorderThickness = new Thickness(2), Cursor = Cursors.Hand,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -8, -8, 0), ToolTip = "Delete this sprite (Undo brings it back)",
                    Child = new TextBlock { Text = "\uE74D", FontFamily = Icons, FontSize = 12, Foreground = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                trash.MouseLeftButtonUp += (_, e) => { _tab.DeleteSprite(s); e.Handled = true; };
                trash.MouseLeftButtonDown += (_, e) => e.Handled = true;
                holder.Children.Add(trash);
                _trashForTest = trash;
                if (!_tab.IsMod) _code.ShowSprite(img);
            }
            _sprites.Children.Add(holder);
        }
        // The Stage card.
        bool stagePicked = _tab.Sprite == p.Stage;
        var back = new Image { Source = ImageRenderer.ToBitmap(Back()), Stretch = Stretch.UniformToFill };
        _stageTile.Child = back;
        _stageTile.BorderBrush = stagePicked ? Theme.Main : Theme.Tone(0xD0D5DE);
        _stageTile.BorderThickness = new Thickness(stagePicked ? 3 : 1);
        _backdropCount.Text = p.Backdrops.Count.ToString();
        StageLook();
    }

    /// <summary>Right-click on a sprite: what's not in the boxes above, like the screen and the world it starts in.</summary>
    ContextMenu SpriteMenu(Sprite s)
    {
        var p = _tab.Project;
        var m = Menu(("Duplicate", () => _tab.DuplicateSprite(s)), ("Rename…", () => { if (InputDialog.Ask(Window.GetWindow(this)!, "Rename Sprite", "New name:", s.Name) is { } n) _tab.RenameSprite(s, n); }));
        m.Items.Add(new Separator());
        foreach (var (text, screen) in new[] { ("Starts on the top screen", 0), ("Starts on the touch screen", 1) })
        {
            var i = new MenuItem { Header = text, IsCheckable = true, IsChecked = s.Screen == screen };
            i.Click += (_, _) => { if (s.Screen != screen) _tab.Edit(() => s.Screen = screen); };
            m.Items.Add(i);
        }
        m.Items.Add(new Separator());
        foreach (var (text, act) in new (string, Action)[] { ("Save to a file (to use in another game)…", () => SaveSpriteFile(s)), ("Delete", () => _tab.DeleteSprite(s)) })
        {
            var i = new MenuItem { Header = text };
            i.Click += (_, _) => act();
            m.Items.Add(i);
        }
        return m;
    }

    // ---- dragging a sprite to another place in the list: sprites further along start in front

    Point _down;
    Sprite? _downOn;
    bool _dragging;

    void WatchDragging()
    {
        _sprites.Background = Brushes.Transparent;
        _sprites.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragging = false;
            _downOn = (e.OriginalSource as DependencyObject) is { } o && Holder(o) is { Tag: Sprite s } && !IsTrash(o) ? s : null;
            _down = e.GetPosition(_sprites);
            if (_downOn != null && _downOn != _tab.Sprite) { _tab.Select(_downOn); Canvas.Focus(); }
        };
        _sprites.PreviewMouseMove += (_, e) =>
        {
            if (_downOn == null || e.LeftButton != MouseButtonState.Pressed) { if (_dragging) Drop(); _downOn = _dragging ? _downOn : null; return; }
            var at = e.GetPosition(_sprites);
            if (!_dragging && (at - _down).Length < 6) return;
            if (!_dragging) { _dragging = true; _sprites.CaptureMouse(); }
            DragTo(at);
        };
        _sprites.PreviewMouseLeftButtonUp += (_, e) => { if (_dragging) { Drop(); e.Handled = true; } _downOn = null; };
        _sprites.LostMouseCapture += (_, _) => { if (_dragging) Drop(); };
    }

    static Grid? Holder(DependencyObject o)
    {
        for (; o != null; o = VisualTreeHelper.GetParent(o)) if (o is Grid { Tag: Sprite } g) return g;
        return null;
    }

    bool IsTrash(DependencyObject o)
    {
        for (; o != null; o = VisualTreeHelper.GetParent(o)) if (o == _trashForTest) return true;
        return false;
    }

    /// <summary>Moves the dragged card to where the mouse is; the others make room.</summary>
    void DragTo(Point at)
    {
        var moving = _sprites.Children.OfType<Grid>().FirstOrDefault(g => g.Tag == _downOn);
        if (moving == null) return;
        moving.Opacity = 0.45;
        int index = 0;
        foreach (var g in _sprites.Children.OfType<Grid>())
        {
            if (g == moving) continue;
            var c = g.TranslatePoint(new Point(g.ActualWidth / 2, g.ActualHeight / 2), _sprites);
            double half = g.ActualHeight / 2 + 4;
            bool before = c.Y + half < at.Y || (Math.Abs(c.Y - at.Y) <= half && c.X < at.X);
            if (before) index++;
        }
        if (_sprites.Children.IndexOf(moving) != index) { _sprites.Children.Remove(moving); _sprites.Children.Insert(index, moving); }
    }

    void Drop()
    {
        if (!_dragging) return;
        _dragging = false;
        if (_sprites.IsMouseCaptured) _sprites.ReleaseMouseCapture();
        var order = _sprites.Children.OfType<Grid>().Select(g => g.Tag).OfType<Sprite>().ToList();
        MoveSprites(order);
    }

    /// <summary>Puts the shown sprites in this order; the others (and the Stage) stay where they are.</summary>
    internal void MoveSprites(List<Sprite> order)
    {
        var p = _tab.Project;
        var now = p.Sprites.Where(order.Contains).ToList();
        if (now.SequenceEqual(order)) { FillSprites(); return; }
        var picked = _tab.Sprite;
        _tab.Edit(() =>
        {
            int k = 0;
            for (int i = 0; i < p.Sprites.Count; i++) if (order.Contains(p.Sprites[i])) p.Sprites[i] = order[k++];
        });
        _tab.Select(picked);
    }

    internal void DragSpriteForTest(int from, int to)
    {
        var cards = _sprites.Children.OfType<Grid>().ToList();
        _downOn = (Sprite)cards[from].Tag;
        _dragging = true;
        var target = cards[to];
        var c = target.TranslatePoint(new Point(to > from ? target.ActualWidth - 2 : 2, target.ActualHeight / 2), _sprites);
        DragTo(c);
        Drop();
    }

    Border? _trashForTest;
    internal void TrashSpriteForTest() => _trashForTest?.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
    internal (int Tiles, bool Trash, string Backdrops) StripForTest => (_sprites.Children.Count, _trashForTest is { IsVisible: true } || _sprites.Children.OfType<Grid>().Any(g => g.Children.Count > 1), _backdropCount.Text);

    Img Back()
    {
        if (_tab.Project.Backdrops.ElementAtOrDefault(_tab.Project.TopBackdrop) is not { } b) return CostumesPanel.Blank(16, 12, 0xFFFFFFFF);
        return b.Image ?? CostumesPanel.Blank(16, 12, 0xFF000000 | b.Color);
    }

    static ContextMenu Menu(params (string Text, Action Do)[] items)
    {
        var m = new ContextMenu();
        foreach (var (text, act) in items)
        {
            var i = new MenuItem { Header = text };
            i.Click += (_, _) => act();
            m.Items.Add(i);
        }
        return m;
    }

    void SpriteFromLibrary()
    {
        if (Library.LibraryWindow.Ask(Window.GetWindow(this), Library.LibraryKind.Sprite) is not Library.LibrarySprite pick) return;
        var s = pick.MakeSprite();
        if (s.Costumes.Sum(c => GameBuilder.CostumeBytes(c.Image.Width, c.Image.Height)) > CostumesPanel.Room(_tab.Project)) { Tell($"There's no room for {pick.Name}'s costumes. Delete or shrink some costumes first."); return; }
        _tab.AddSprite(s);
        ShowPage(1);
        Tell($"Added {s.Name} with {s.Costumes.Count} costume{(s.Costumes.Count == 1 ? "" : "s")} and no code. Give it some blocks on the Code page.");
    }

    void UploadSprite()
    {
        var d = new OpenFileDialog { Filter = ImageLoader.Filter, Multiselect = true };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        foreach (var (name, pick, play, _) in PictureWindow.Ask(Window.GetWindow(this)!, d.FileNames, PictureUse.Costume, CostumesPanel.Room(_tab.Project))) AddPicture(name, pick, play);
    }

    void SaveSpriteFile(Sprite s)
    {
        var d = new SaveFileDialog { Filter = SpriteFile.Filter, FileName = string.Concat(s.Name.Split(System.IO.Path.GetInvalidFileNameChars())).Trim() is { Length: > 0 } n ? n : "Sprite", DefaultExt = SpriteFile.Extension };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        SaveSpriteFile(s, d.FileName);
    }

    /// <summary>Saves one sprite with what it needs, so another game can load it.</summary>
    public void SaveSpriteFile(Sprite s, string path)
    {
        try
        {
            System.IO.File.WriteAllBytes(path, SpriteFile.From(_tab.Project, s).ToBytes());
            Tell($"Saved {s.Name} to {System.IO.Path.GetFileName(path)}. In another game: Add sprite → Load a sprite file.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Tell("Couldn't save the sprite: " + ex.Message); }
    }

    /// <summary>Adds a sprite from a .nbsprite file, with the variables, lists and sounds it uses.</summary>
    public void LoadSpriteFile(string path)
    {
        SpriteFile f;
        try { f = SpriteFile.Load(System.IO.File.ReadAllBytes(path)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException)
        {
            Tell("Couldn't load the sprite: " + ex.Message);
            return;
        }
        List<string> added = new();
        _tab.Edit(() =>
        {
            added = f.AddNeeds(_tab.Project);
            added.AddRange(_tab.Project.AddBuiltInModels(f.Sprite));
            f.Sprite.Name = GameProject.FreshName(f.Sprite.Name, _tab.Project.Sprites.Select(x => x.Name));
            _tab.Project.Sprites.Add(f.Sprite);
        });
        _tab.Select(f.Sprite);
        Tell($"Added {f.Sprite.Name}" + (added.Count > 0 ? ", and what it uses: " + string.Join(", ", added) : "") + ".");
    }

    /// <summary>A new sprite wearing a picture, or playing an animated one.</summary>
    public void AddPicture(string name, PicturePick pick, bool play)
    {
        var s = new Sprite { Name = name, Costumes = pick.MadeCostumes(name) };
        if (play) CostumesPanel.AddAnimation(s, "playcostumes", s.Costumes[0].Name, s.Costumes[^1].Name, pick.Seconds);
        _tab.AddSprite(s);
    }
}
