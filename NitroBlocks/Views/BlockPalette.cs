using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NitroBlocks.Documents;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>The left panel: categories, and every block you can drag into your game.</summary>
public sealed class BlockPalette : UserControl
{
    readonly StackPanel _list = new() { Margin = new Thickness(10, 4, 10, 200) };
    readonly ScrollViewer _scroll;
    readonly TextBox _find = new() { Padding = new Thickness(24, 4, 6, 4), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Theme.Tone(0xCFD4DD), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Find a block by what it says or does (Ctrl+F in the block list)" };
    readonly Dictionary<string, TextBlock> _headings = new();
    readonly Dictionary<string, Border> _marks = new();
    GameTab? _tab;
    string _built = "";
    string? _jump;
    double _jumpAt; // where the list stops after a jump
    (double From, TimeSpan? Start)? _slide; // the list is on its way to _jumpAt

    public BlockPalette()
    {
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Background = Theme.Tone(0xF8F8FA) };
    }

    bool Mod => _tab!.IsMod;

    void Make()
    {
        var cats = new StackPanel { Background = Theme.Tone(0xFEFEFC) };
        foreach (var name in BlockDefs.Categories(Mod))
        {
            var color = BlockDefs.Colors[name];
            var label = name.Replace("Game Memory", "Memory").Replace("Game Code", "Game").Replace("Mod Events", "Events").Replace(" (extension)", "").Replace("DS Buttons", "Buttons").Replace("Touch Screen", "Touch").Replace("Two Screens", "Screens").Replace("Screen Effects", "Effects");
            var mark = new Border
            {
                Padding = new Thickness(1, 3, 1, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = name,
                Child = new StackPanel
                {
                    Children =
                    {
                        new Ellipse { Width = 19, Height = 19, Fill = BlockArt.Tone(color), Stroke = BlockArt.Tone(color, 80) },
                        new TextBlock { Text = label, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0), Foreground = Theme.Tone(0x50566A) },
                    },
                },
            };
            mark.MouseLeftButtonDown += (_, _) => Jump(name);
            _marks[name] = mark;
            cats.Children.Add(mark);
        }
        _scroll.Resources[typeof(ScrollBar)] = Looks.SlimBar;
        _scroll.ScrollChanged += (_, e) =>
        {
            // The last categories can't be scrolled to the top, so the one that was clicked stays marked until the list moves again.
            if (_jump != null && _slide == null && e.VerticalChange != 0 && Math.Abs(_jumpAt - e.VerticalOffset) > 1) _jump = null;
            Highlight();
        };
        // Scrolling by hand takes over from the slide.
        _scroll.PreviewMouseWheel += (_, _) => StopSlide(true);
        _scroll.PreviewMouseDown += (_, _) => StopSlide(true);
        Unloaded += (_, _) => StopSlide(true);
        var add = new Button
        {
            Height = 50, Template = Looks.Flat, Tag = new CornerRadius(0), Background = Theme.Main, Focusable = false, Cursor = Cursors.Hand, ToolTip = Mod ? "Make your own blocks and variables" : "Make your own blocks, variables and lists",
            Content = new Grid
            {
                Width = 24, Height = 20,
                Children =
                {
                    new Path { Data = Looks.Blocks, Fill = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom },
                    new Path { Data = Looks.Plus, Fill = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top },
                },
            },
        };
        add.Click += (_, _) =>
        {
            var m = Mod ? Menu(("Make a Block…", () => _tab!.NewCustomBlock()), ("Make a Variable…", () => _tab!.NewVariable())) : Menu(("Make a Block…", () => _tab!.NewCustomBlock()), ("Make a Variable…", () => _tab!.NewVariable()), ("Make a List…", () => _tab!.NewList()), ("Show the 3D blocks", () => Jump(BlockDefs.ThreeD)));
            m.PlacementTarget = add;
            m.Placement = PlacementMode.Top;
            m.IsOpen = true;
        };
        DockPanel.SetDock(add, Dock.Bottom);
        var side = new DockPanel { Width = 62, Background = Theme.Tone(0xFEFEFC), Children = { add, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = cats } } };
        var line = new Border { BorderBrush = Theme.Tone(0xCFD4DD), BorderThickness = new Thickness(0, 0, 1, 0), Child = side };
        DockPanel.SetDock(line, Dock.Left);
        var hint = new TextBlock { Text = "Search blocks", Foreground = Theme.Tone(0x9AA0B0), Margin = new Thickness(26, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var glass = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Foreground = Theme.Tone(0x8A90A0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var findBox = new Grid { Height = 30, Background = Theme.Tone(0xFEFEFC), Children = { _find, hint, glass } };
        _find.TextChanged += (_, _) => { hint.Visibility = _find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Rebuild(); _scroll.ScrollToTop(); };
        _find.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _find.Clear(); e.Handled = true; } };
        _scroll.PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _find.Focus(); e.Handled = true; } };
        DockPanel.SetDock(findBox, Dock.Top);
        Content = new DockPanel { Children = { line, new DockPanel { Children = { findBox, _scroll } } } };
    }

    /// <summary>Raised when blocks are about to be dragged, so the window can show the Code tab.</summary>
    public event Action? DragStarting;

    GameView? _view;

    /// <param name="view">The page it's in (the tab doesn't know it yet while that's being made).</param>
    public void Init(GameTab tab, GameView view)
    {
        _tab = tab;
        _view = view;
        Make();
        tab.Changed += Rebuild;
        Rebuild();
    }

    internal IEnumerable<string> OpsForTest => Tiles(_list).Select(t => t.Op);
    static IEnumerable<Tile> Tiles(Panel p) => p.Children.OfType<Tile>().Concat(p.Children.OfType<Panel>().SelectMany(Tiles));

    internal void StartDragForTest(Block b) { DragStarting?.Invoke(); _view!.Canvas.DragFromPalette(b, new Vector(5, 5)); }

    /// <summary>Blocks with some space above them, so related ones stand together.</summary>
    static readonly HashSet<string> Groups = new()
    {
        "gotoplace", "point", "changex", "bounce", "rotation", "xpos", "costume", "backdrop", "changesize", "changeghost", "show", "write", "costumeno", "stopsound", "note", "setvolume", "onbackdrop", "pencolor", "changepensize", "setlayer", "lookof", "swapcolor", "hex", "effect", "border", "netevent", "netme", "nettell", "netset", "netshare",
        "repeat", "if", "waituntil", "stop", "onclone", "distance", "timer", "now", "random", "gt", "and", "join", "mod", "math", "onabove", "receive", "setvar", "listadd", "listget", "key", "touchdown",
        "modkey", "modcode", "modchange", "memget", "memptr", "regset", "leave", "callgame", "patchreturn", "stopmod",
        "goto3", "glide3", "tilt3", "zpos", "gravity", "onground", "color3", "eyes3", "camfollow", "camgo", "camaim", "camdir", "camis", "sun3", "polys3",
    };

    const double SlideTime = 0.45;

    /// <param name="slide">The list slides there, so you see where you're going. Not when Windows is set to show no animations.</param>
    void Jump(string category, bool slide = true)
    {
        if (!_headings.TryGetValue(category, out var h)) return;
        StopSlide(false);
        _jump = category;
        _jumpAt = Math.Clamp(h.TransformToAncestor(_list).Transform(new Point(0, 0)).Y - 2, 0, _scroll.ScrollableHeight);
        _marks[category].BringIntoView();
        if (slide && SystemParameters.ClientAreaAnimation && Math.Abs(_jumpAt - _scroll.VerticalOffset) > 1)
        {
            _slide = (_scroll.VerticalOffset, null);
            CompositionTarget.Rendering += Slide;
        }
        else _scroll.ScrollToVerticalOffset(_jumpAt);
        Highlight();
    }

    /// <summary>One picture of the slide: quick at first, then slower until it's there.</summary>
    void Slide(object? sender, EventArgs e)
    {
        if (_slide is not { } s) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (s.Start is not { } start) { _slide = (s.From, now); return; }
        double t = (now - start).TotalSeconds / SlideTime;
        if (t >= 1) { StopSlide(false); _scroll.ScrollToVerticalOffset(_jumpAt); return; }
        _scroll.ScrollToVerticalOffset(s.From + (_jumpAt - s.From) * (1 - Math.Pow(1 - t, 3)));
    }

    void StopSlide(bool byHand)
    {
        if (_slide == null) return;
        _slide = null;
        CompositionTarget.Rendering -= Slide;
        if (byHand) { _jump = null; Highlight(); }
    }

    public void ShowCategory(string category) { UpdateLayout(); Jump(category, false); }

    internal (double At, double Goal, bool Sliding, string? Marked) SlideForTest => (_scroll.VerticalOffset, _jumpAt, _slide != null, _marks.FirstOrDefault(m => m.Value.Background != Brushes.Transparent).Key);
    internal void ClickForTest(string category) => _marks[category].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent });
    internal void WheelForTest(int delta)
    {
        _scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = PreviewMouseWheelEvent });
        _scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = MouseWheelEvent });
    }

    void Highlight()
    {
        if (_tab == null) return;
        string now = BlockDefs.Categories(Mod).First();
        foreach (var (name, h) in _headings)
            if (h.IsLoaded && h.TransformToAncestor(_list).Transform(new Point(0, 0)).Y <= _scroll.VerticalOffset + 24) now = name;
        if (_jump != null) now = _jump;
        foreach (var (name, m) in _marks) m.Background = name == now ? Theme.Tone(0xE6EAF3) : Brushes.Transparent;
    }

    /// <summary>Makes the list again, but only when something it shows has changed.</summary>
    void Rebuild()
    {
        if (_tab == null) return;
        var p = _tab.Project;
        var s = _tab.Sprite;
        var key = string.Join("\u0001", new[] { p.Sprites.IndexOf(s).ToString() }
            .Concat(p.Variables.Concat(s.Variables).Select(v => v.Name + v.Show + v.Screen)).Append("/").Concat(p.Lists).Append("/")
            .Concat(s.Blocks.Select(b => b.Name + b.Fast + string.Join("\u0002", b.Inputs.Select(i => i.Name + i.IsBool))))
            .Append("/").Concat(p.Sprites.Select(x => x.Name)).Concat(s.Costumes.Select(c => c.Name)).Append("/").Concat(p.Backdrops.Select(b => b.Name)).Append("/").Concat(p.Sounds.Select(x => x.Name)).Concat(p.Messages).Append("/").Concat(p.Models.Select(m => m.Name))
            .Append("/").Concat(p.Watches.Select(w => w.Op + w.Sprite)).Append("/").Append(_find.Text.Trim().ToLowerInvariant()));
        if (key == _built) return;
        _built = key;
        StopSlide(true);
        _list.Children.Clear();
        _headings.Clear();
        bool stage = s == p.Stage;
        if (_find.Text.Trim().Length > 0) { Found(p, s, stage); return; }
        foreach (var category in BlockDefs.Categories(Mod))
        {
            var head = new TextBlock { Text = category, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), Foreground = Theme.Tone(0x40465A) };
            _headings[category] = head;
            _list.Children.Add(head);
            if (category == BlockDefs.Variables) VariableTiles(p, s);
            if (category == BlockDefs.Worlds) WorldTiles(p);
            if (category == BlockDefs.ThreeD) _document = AddButton("Document", () => Dialogs.DocumentWindow.Open(Window.GetWindow(this)), "Shows you how to use each 3D block, with pictures");
            else if (BlockDocs.Has(category))
            {
                var c = category;
                var b = AddButton("Document", () => Dialogs.DocumentWindow.Open(Window.GetWindow(this)).ShowCategory(c), $"How to use the {c} blocks, with an example for each");
                _documents[c] = b;
            }
            if (category == BlockDefs.MyBlocks)
            {
                AddButton("Make a Block", _tab.NewCustomBlock);
                foreach (var c in s.Blocks)
                {
                    var b = Block.Create("call", c.Name);
                    foreach (var _ in c.Inputs) b.Inputs.Add(new BlockInput { Value = "" });
                    var name = c.Name;
                    var tile = AddTile(b);
                    tile.ContextMenu = Menu(("Edit…", () => _tab.EditCustomBlock(_tab.Sprite, name)), ("Delete everywhere", () => _tab.Edit(() => _tab.RemoveCustomBlock(_tab.Sprite, name))));
                }
                continue;
            }
            var defs = BlockDefs.All.Where(d => d.Category == category && d.Spec.Length > 0 && BlockDefs.Fits(d, Mod) && !BlockDefs.Retired.Contains(d.Op)).ToList();
            bool first = true;
            foreach (var d in defs)
            {
                if (stage && d.SpriteOnly) continue;
                if (category == BlockDefs.Variables && !Useful(d, p, s)) continue;
                var fresh = Fresh(d, p, s);
                FrameworkElement tile = AddTile(fresh);
                if (!Mod && BlockDefs.Watchable(d)) tile = WatchBox((Tile)tile, fresh, d, p, s);
                if (Groups.Contains(d.Op) && !first) tile.Margin = new Thickness(0, 14, 0, tile.Margin.Bottom);
                first = false;
            }
            if (stage && defs.All(d => d.SpriteOnly)) Note(p.Sprites.Count > 1 ? "The Stage has no picture of its own. Pick a sprite at the bottom to use these." : "Add a sprite first: click the + at the bottom.");
        }
    }

    /// <summary>What a block says and does, to search in.</summary>
    static string Words(BlockDef d) => (string.Join(" ", d.Parts.Select(x => x is Slot sl ? sl.Default + " " + sl.Menu : x.ToString())) + " " + d.Help + " " + d.Category + " " + d.Op).ToLowerInvariant();

    /// <summary>The blocks that have every searched word, the ones whose label has them first.</summary>
    void Found(GameProject p, Sprite s, bool stage)
    {
        var words = _find.Text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string Label(BlockDef d) => string.Join(" ", d.Parts.Select(x => x is Slot sl ? sl.Default : x.ToString())).ToLowerInvariant();
        var hits = BlockDefs.All.Where(d => d.Spec.Length > 0 && BlockDefs.Fits(d, Mod) && !BlockDefs.Retired.Contains(d.Op) && !(stage && d.SpriteOnly) && BlockDefs.Categories(Mod).Contains(d.Category))
            .Where(d => words.All(w => Words(d).Contains(w)))
            .OrderBy(d => words.All(w => Label(d).Contains(w)) ? 0 : 1).ToList();
        var mine = s.Blocks.Where(c => words.All(w => c.Name.ToLowerInvariant().Contains(w))).ToList();
        var head = new TextBlock { Text = hits.Count + mine.Count == 0 ? "No block has that" : $"{hits.Count + mine.Count} block{(hits.Count + mine.Count == 1 ? "" : "s")} found", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6), Foreground = Theme.Tone(0x40465A) };
        _list.Children.Add(head);
        if (hits.Count + mine.Count == 0) { Note("Try another word, like move, sound, touch, score or 3D. Esc shows all blocks again."); return; }
        string? last = null;
        foreach (var d in hits)
        {
            if (d.Category != last) { _list.Children.Add(new TextBlock { Text = d.Category, FontSize = 11, Foreground = BlockArt.Tone(BlockDefs.Colors[d.Category], 60), Margin = new Thickness(0, 8, 0, 3) }); last = d.Category; }
            AddTile(Fresh(d, p, s));
        }
        foreach (var c in mine)
        {
            var b = Block.Create("call", c.Name);
            foreach (var _ in c.Inputs) b.Inputs.Add(new BlockInput { Value = "" });
            AddTile(b);
        }
    }

    internal void SearchForTest(string text) => _find.Text = text;

    static bool Useful(BlockDef d, GameProject p, Sprite s)
    {
        bool list = d.Slots.Any(x => x.Menu == "list");
        return list ? p.Lists.Count > 0 : p.Variables.Count + s.Variables.Count > 0;
    }

    /// <summary>A new block whose menus already point at something that exists.</summary>
    public static Block Fresh(BlockDef d, GameProject p, Sprite s)
    {
        var b = Block.Create(d.Op);
        for (int i = 0; i < d.Slots.Count; i++)
        {
            if (d.Slots[i].Kind == SlotKind.Menu && BlockCompiler.Choices(p, s, d.Slots[i].Menu) is { Count: > 0 } c && !c.Contains(b.Inputs[i].Value)) b.Inputs[i].Value = c[0];
            // No model in the game yet: the block waits for one to be picked.
            else if (d.Slots[i] is { Kind: SlotKind.Menu, Menu: "model" } && p.Models.Count == 0) b.Inputs[i].Value = "";
        }
        return b;
    }

    void WorldTiles(GameProject p)
    {
        AddButton("Make a World", () => _tab!.NewWorld(), "Worlds or levels: each has its own sprites, and its own 128 KB of costumes on the DS");
        if (p.Worlds.Count == 0) { Note("Worlds are like the levels of a game. Each one has its own sprites and loads its own costumes, so every world can use the DS's whole picture memory. Sprites like a score can be in every world."); return; }
        for (int i = 0; i < p.Worlds.Count; i++)
        {
            var name = p.Worlds[i];
            int n = p.Sprites.Count(x => x.World == name);
            _list.Children.Add(new TextBlock
            {
                Text = $"{i + 1}. {name}" + (i == 0 ? "  (starts the game)" : "") + $"  · {n} sprite{(n == 1 ? "" : "s")}", Margin = new Thickness(2, 0, 0, 6), Foreground = Theme.Tone(0x1E7A93), ToolTip = "Right-click to rename, move or delete",
                ContextMenu = Menu(("Rename…", () => _tab!.RenameWorld(name)), ("Move up (the first one starts the game)", () => _tab!.MoveWorld(name, -1)), ("Move down", () => _tab!.MoveWorld(name, 1)), ("Delete", () => _tab!.DeleteWorld(name))),
            });
        }
    }

    /// <summary>A check box in front of a reporter, like Scratch's: ticked, its value is shown on the screen while the game runs.</summary>
    FrameworkElement WatchBox(Tile tile, Block block, BlockDef d, GameProject p, Sprite s)
    {
        string? who = d.SpriteOnly ? s.Name : null;
        bool Mine(Watch w) => w.Op == d.Op && w.Sprite == who;
        var box = new CheckBox { IsChecked = p.Watches.Any(Mine), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4),
            ToolTip = "Show its value on the screen while the game runs" + (who != null ? $" (for {who})" : "") };
        box.Click += (_, _) => _tab!.Edit(() =>
        {
            p.Watches.RemoveAll(Mine);
            if (box.IsChecked == true) p.Watches.Add(new Watch { Op = d.Op, Menu = block.Inputs.Select(i => i.Value).ToList(), Sprite = who });
        });
        int at = _list.Children.IndexOf(tile);
        _list.Children.RemoveAt(at);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = d.Op };
        row.Children.Add(box);
        row.Children.Add(tile);
        _list.Children.Insert(at, row);
        return row;
    }


    /// <summary>For tests: the check box in front of a block in the list, if it has one.</summary>
    public CheckBox? WatchBoxForTest(string op) => _list.Children.OfType<StackPanel>().FirstOrDefault(r => r.Tag as string == op)?.Children.OfType<CheckBox>().FirstOrDefault();

    void VariableTiles(GameProject p, Sprite s)
    {
        AddButton("Make a Variable", () => _tab!.NewVariable());
        foreach (var v in p.Variables.Concat(s.Variables))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var box = new CheckBox { IsChecked = v.Show, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), ToolTip = "Show its value on the screen when the game starts" };
            box.Click += (_, _) => _tab!.Edit(() => v.Show = box.IsChecked == true);
            var tile = new Tile(this, Block.Create("var", v.Name), s)
            {
                ToolTip = s.Variables.Contains(v) ? $"Only for {s.Name}. Every clone has its own value." : "For all sprites",
                ContextMenu = Mod ? Menu(("Rename…", () => _tab!.RenameVariable(v)), ("Delete", () => _tab!.DeleteVariable(v))) : Menu(("Rename…", () => _tab!.RenameVariable(v)), ("Delete", () => _tab!.DeleteVariable(v)),
                    (v.Screen == 0 ? "Show it on the bottom screen" : "Show it on the top screen", () => _tab!.Edit(() => { v.Screen = 1 - v.Screen; v.Show = true; }))),
            };
            if (!Mod) row.Children.Add(box);
            else tile.ToolTip = "A whole number. It starts at 0.";
            row.Children.Add(tile);
            _list.Children.Add(row);
        }
        if (Mod) return;
        AddButton("Make a List", () => _tab!.NewList());
        foreach (var l in p.Lists)
        {
            var name = l;
            _list.Children.Add(new TextBlock
            {
                Text = "List: " + l, Margin = new Thickness(2, 0, 0, 6), Foreground = Theme.Tone(0xA05010), ToolTip = "Right-click to rename or delete",
                ContextMenu = Menu(("Rename…", () => _tab!.RenameList(name)), ("Delete", () => _tab!.DeleteList(name))),
            });
        }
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

    Button? _document;
    readonly Dictionary<string, Button> _documents = new();
    internal IReadOnlyDictionary<string, Button> DocumentsForTest => _documents;
    internal Button? DocumentForTest => _document;

    Button AddButton(string text, Action act, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 2, 0, 8), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = tip };
        b.Click += (_, _) => act();
        _list.Children.Add(b);
        return b;
    }

    void Note(string text) => _list.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x8A90A0), FontSize = 11.5, MaxWidth = 205, HorizontalAlignment = HorizontalAlignment.Left });

    Tile AddTile(Block b)
    {
        var t = new Tile(this, b, _tab!.Sprite);
        _list.Children.Add(t);
        return t;
    }

    /// <summary>One block in the palette.</summary>
    sealed class Tile : FrameworkElement
    {
        static readonly ScaleTransform Small = new(0.88, 0.88); // so more of the long blocks fits
        readonly BlockPalette _palette;
        readonly Block _block;
        readonly BlockNode _node;
        public string Op => _block.Op;
        Point? _down;

        public Tile(BlockPalette palette, Block block, Sprite sprite)
        {
            _palette = palette;
            _block = block;
            _node = BlockArt.Layout(block, 0, 0, sprite);
            Width = _node.W + 2;
            Height = _node.H + 5;
            Margin = new Thickness(0, 0, 0, 8);
            HorizontalAlignment = HorizontalAlignment.Left;
            LayoutTransform = Small;
            Cursor = Cursors.Hand;
            if (block.Def.Help.Length > 0) ToolTip = block.Def.Help;
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            BlockArt.Draw(dc, _node);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _down = e.GetPosition(this); e.Handled = true; }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => _down = null;
        protected override void OnMouseLeave(MouseEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) Start(); _down = null; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_down is { } d && e.LeftButton == MouseButtonState.Pressed && (e.GetPosition(this) - d).Length > 3) Start();
        }

        void Start()
        {
            if (_down is not { } d) return;
            _down = null;
            _palette.DragStarting?.Invoke();
            _palette._view!.Canvas.DragFromPalette(_block.Clone(), (Vector)d);
        }
    }
}
