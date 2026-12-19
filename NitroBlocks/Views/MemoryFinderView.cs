using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Dialogs;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Services;

namespace NitroBlocks.Views;

/// <summary>Finds where the running game keeps its numbers (lives, coins, positions), changes them and holds them still.</summary>
public sealed class MemoryFinderView : UserControl
{
    sealed class Row(uint address, uint last, NumberKind kind) : INotifyPropertyChanged
    {
        public uint Address => address;
        public string Where { get; } = $"{address:X8}";
        public string Last { get; } = kind.Text(last);
        string _now = kind.Text(last);
        public string Now { get => _now; private set { if (_now == value) return; _now = value; PropertyChanged?.Invoke(this, new(nameof(Now))); } }
        public void Look(NdsMachine m) => Now = kind.Text(m.Peek(address, kind.Size()));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>One number in "My finds", with its boxes.</summary>
    sealed record Find(MemoryItem Item, TextBox Value, CheckBox Hold, FrameworkElement View);

    readonly Window _owner;
    readonly EmulatorView _emu;
    readonly MemorySearch _search = new();
    NdsMachine? _machine;
    Game.LiveGame? _live;
    MemoryList _list = new();
    readonly List<MemoryItem> _linked = new();
    readonly List<Find> _finds = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    readonly ComboBox _kind = new(), _how = new();
    readonly TextBox _value = new() { Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(0, 6, 0, 0) };
    readonly Button _go, _undo, _again, _keep;
    readonly TextBlock _count = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) };
    readonly ListBox _results = new() { BorderThickness = new Thickness(0, 1, 0, 0) };
    readonly StackPanel _mine = new() { Margin = new Thickness(12, 4, 12, 12) };
    readonly LiveHex _hex = new();
    readonly TextBox _place = new() { Width = 80, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 2, 4, 2), FontFamily = new FontFamily("Consolas"), ToolTip = "Type an address like 02000800 and press Enter" };
    readonly TextBlock _placeInfo = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap };
    readonly Border _message;

    /// <summary>"Find what changes this": address, size and name, for the debugger.</summary>
    public event Action<uint, int, string>? WatchRequested;
    /// <summary>Make a mod block that keeps this number: address, bytes, value.</summary>
    public event Action<uint, int, uint>? ModRequested;
    public event Action? StatusChanged;

    static TextBlock Head(string t, double top = 12) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };
    static TextBlock Say(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x707684), Margin = new Thickness(0, 0, 0, 6) };

    static Button Tool(string text, string tip, Action act)
    {
        var b = new Button { Content = text, ToolTip = tip.Length > 0 ? tip : null, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        ToolTipService.SetShowOnDisabled(b, true);
        b.Click += (_, _) => act();
        return b;
    }

    public MemoryFinderView(Window owner, EmulatorView emu)
    {
        _owner = owner;
        _emu = emu;
        _hex.Machine = () => _emu.Machine;

        // ---- searching
        foreach (var k in Enum.GetValues<NumberKind>()) _kind.Items.Add(k.Title());
        _kind.ToolTip = "Lives and levels are nearly always small numbers. Coins and scores are medium or big. Games made with NitroBlocks use NitroBlocks numbers for everything.";
        _how.SelectionChanged += (_, _) => Arrange();
        _value.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Search(); e.Handled = true; } };
        _go = Tool("Search", "", Search);
        _go.FontWeight = FontWeights.SemiBold;
        _undo = Tool("Undo", "Take back the last search", () => { _search.Undo(); Show(); });
        _again = Tool("Start over", "Forget everything and begin a new search", () => { _search.Clear(); Show(); });
        _keep = Tool("Add to My finds", "Keep the picked place, so you can name it and change it (or double-click it)", KeepPicked);
        _results.ItemTemplate = Template();
        _results.MouseDoubleClick += (_, _) => KeepPicked();
        _results.SelectionChanged += (_, _) => { if (_results.SelectedItem is Row r) _hex.GoTo(r.Address); _keep.IsEnabled = _results.SelectedItem != null; };
        _results.KeyDown += (_, e) => { if (e.Key == Key.Enter) { KeepPicked(); e.Handled = true; } };

        var search = new StackPanel
        {
            Margin = new Thickness(12, 10, 12, 4),
            Children =
            {
                new TextBlock { Text = "Find a number", FontSize = 16, FontWeight = FontWeights.SemiBold },
                Head("What kind of number?", 8), _kind, Head("What do you know about it?"), _how, _value,
                new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { _go, _undo, _again } }, _count,
            },
        };
        _keep.Margin = new Thickness(12, 6, 12, 8);
        _keep.HorizontalAlignment = HorizontalAlignment.Left;
        var left = new DockPanel { Background = Theme.Tone(0xF9F9FB) };
        DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(_keep, Dock.Bottom);
        left.Children.Add(search); left.Children.Add(_keep); left.Children.Add(_results);

        // ---- memory
        _place.KeyDown += (_, e) => { if (e.Key == Key.Enter) { GoTo(_place.Text); e.Handled = true; } };
        _hex.Moved += ShowPlace;
        var keepHere = Tool("Keep", "Add the picked place to My finds", () => Add(_hex.Picked));
        var watchHere = Tool("What changes this?", "Find the code that writes here", () => WatchRequested?.Invoke(_hex.Picked & ~3u, 4, ""));
        var bar = new DockPanel { Margin = new Thickness(10, 5, 4, 5) };
        foreach (var b in new[] { watchHere, keepHere }) { DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        bar.Children.Add(new TextBlock { Text = "Memory at", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        bar.Children.Add(_place); bar.Children.Add(_placeInfo);
        var top = new Border { Background = Theme.Tone(0xF3F4F7), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        DockPanel.SetDock(top, Dock.Top);
        var memory = new DockPanel { Children = { top, _hex } };

        // ---- together
        _message = new Border { Visibility = Visibility.Collapsed, Background = Theme.Tone(0xFFF7E0), BorderBrush = Theme.Tone(0xF0D890), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 6, 12, 6), Child = _messageText };
        var right = new Grid();
        right.RowDefinitions.Add(new() { Height = new GridLength(1.15, GridUnitType.Star) });
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var mine = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _mine, Background = Theme.Tone(0xFFFFFF) };
        var split = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC), ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(split, 1); Grid.SetRow(memory, 2);
        Panes.Remember(right, "finder rows", rows: true);
        right.Children.Add(mine); right.Children.Add(split); right.Children.Add(memory);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(265), MinWidth = 200 });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        var bar2 = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC) };
        Grid.SetColumn(bar2, 1); Grid.SetColumn(right, 2);
        Panes.Remember(grid, "finder");
        grid.Children.Add(left); grid.Children.Add(bar2); grid.Children.Add(right);
        DockPanel.SetDock(_message, Dock.Top);
        Content = new DockPanel { Children = { _message, grid } };

        _kind.SelectedIndex = 0;
        _timer.Tick += (_, _) => Tick();
        _emu.StateChanged += GameChanged;
        Tell(NoGame);
        FillMine();
        GameChanged();
        Show();
        ShowPlace();
        _timer.Start();
    }

    public void Close()
    {
        _timer.Stop();
        _emu.StateChanged -= GameChanged;
        _emu.EachFrame = null;
    }

    public void Zoom(double by) => _hex.FontSize = by == 0 ? AppSettings.Current.TextSize : _hex.FontSize * by;
    public void FocusSearch() => _value.Focus();
    public string StatusCount => _search.Started ? $"places left : {_search.Count:N0}" : "";

    static DataTemplate Template()
    {
        FrameworkElementFactory Cell(string path, double width, bool gray = false)
        {
            var t = new FrameworkElementFactory(typeof(TextBlock));
            t.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            t.SetValue(WidthProperty, width);
            t.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (gray) t.SetResourceReference(TextBlock.ForegroundProperty, "T.808080");
            else t.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            return t;
        }
        var all = new FrameworkElementFactory(typeof(StackPanel));
        all.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        all.SetValue(MarginProperty, new Thickness(6, 1, 0, 1));
        all.AppendChild(Cell("Where", 76, true)); all.AppendChild(Cell("Now", 82)); all.AppendChild(Cell("Last", 70, true));
        return new DataTemplate { VisualTree = all };
    }

    void Tell(string? text)
    {
        _messageText.Text = text ?? "";
        _message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ================================================================ the running game

    const string NoGame = "No game is running. Press Run (F5) to play your game, or open a DS game first (Ctrl+R).";

    void GameChanged()
    {
        if (_emu.Machine == _machine) return;
        bool changed = _machine != null && _emu.Symbols?.Live != null && _emu.Symbols.Live.Before == _live; // the same game with other blocks
        _machine = _emu.Machine;
        _live = _emu.Symbols?.Live;
        _search.Clear();
        var were = _linked.ToList();
        _linked.Clear();
        if (_machine == null)
        {
            // The finds stay in view: the game may start again.
            foreach (var i in _list.Items) i.Frozen = false;
            Tell(NoGame);
        }
        else
        {
            Tell(null);
            if (_emu.Symbols is { } s)
            {
                if (!changed) { _list = new MemoryList(); were.Clear(); }
                _linked.AddRange(s.Values.Select(v =>
                {
                    var was = were.FirstOrDefault(w => w.Link!.Group == v.Group && w.Link.Name == v.Name);
                    return new MemoryItem { Name = v.Name, Kind = NumberKind.Block, Link = v, Frozen = was?.Frozen ?? false, Keep = was?.Keep ?? 0 };
                }));
                if (!changed) _kind.SelectedIndex = (int)NumberKind.Block;
            }
            else
            {
                try { _list = MemoryList.For(new NdsRom(_machine.Rom)); }
                catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentException or IndexOutOfRangeException) { _list = new MemoryList(); }
                if (_kind.SelectedIndex == (int)NumberKind.Block) _kind.SelectedIndex = 0;
            }
        }
        _emu.EachFrame = _list.Apply;
        Keep();
        FillMine();
        Show();
    }

    void Tick()
    {
        if (!IsVisible || _emu.Machine is not { } m) return;
        _hex.Refresh();
        if (_results.ItemsSource is List<Row> rows) foreach (var r in rows) r.Look(m);
        foreach (var f in _finds)
        {
            if (!f.View.IsVisible) continue;
            uint at = f.Item.Where(m);
            f.Value.IsEnabled = at != 0;
            if (f.Value.IsKeyboardFocused) continue;
            var t = at == 0 ? "" : f.Item.Kind.Text(f.Item.Read(m));
            if (f.Value.Text != t) f.Value.Text = t;
        }
        ShowPlace();
    }

    // ================================================================ searching

    static readonly (Compare How, string Text)[] First =
    {
        (Compare.Equals, "It's exactly…"), (Compare.Unknown, "I don't know it yet"), (Compare.Bigger, "It's bigger than…"), (Compare.Smaller, "It's smaller than…"),
    };
    static readonly (Compare How, string Text)[] Next =
    {
        (Compare.Equals, "Now it's exactly…"), (Compare.Down, "It went down"), (Compare.Up, "It went up"), (Compare.Changed, "It changed"), (Compare.Same, "It stayed the same"),
        (Compare.ChangedBy, "It changed by…  (like 5 or -1)"), (Compare.Bigger, "It's bigger than…"), (Compare.Smaller, "It's smaller than…"), (Compare.Not, "It's anything but…"),
    };
    (Compare How, string Text)[] _choices = First;
    Compare How => _how.SelectedIndex >= 0 && _how.SelectedIndex < _choices.Length ? _choices[_how.SelectedIndex].How : Compare.Equals;

    void Arrange() => _value.Visibility = How is Compare.Unknown or Compare.Changed or Compare.Same or Compare.Up or Compare.Down ? Visibility.Collapsed : Visibility.Visible;

    void Search()
    {
        if (_emu.Machine is not { } m) { Tell(NoGame); return; }
        var kind = _search.Started ? _search.Kind : (NumberKind)_kind.SelectedIndex;
        uint v = 0;
        bool typing = _value.Visibility == Visibility.Visible;
        if (typing)
        {
            if (kind.Parse(_value.Text) is not { } typed)
            {
                Tell(_value.Text.Trim().Length == 0 ? "Type the number you see in the game first." : $"\"{_value.Text.Trim()}\" isn't a number that fits here. This kind is for: {kind.Title()}.");
                _value.Focus(); _value.SelectAll();
                return;
            }
            v = typed;
        }
        Tell(null);
        _search.Search(m, kind, How, v);
        Show();
        if (typing) { _value.Focus(); _value.SelectAll(); }
    }

    void Show()
    {
        var how = How;
        _choices = _search.Started ? Next : First;
        _how.ItemsSource = _choices.Select(c => c.Text).ToArray();
        // After "I don't know it yet", the next question is whether it went up or down.
        _how.SelectedIndex = Math.Max(0, Array.FindIndex(_choices, c => c.How == (how == Compare.Unknown && _search.Started ? Compare.Down : how)));
        Arrange();
        _kind.IsEnabled = !_search.Started;
        if (_search.Started) _kind.SelectedIndex = (int)_search.Kind;
        _undo.IsEnabled = _search.CanUndo;
        _again.IsEnabled = _search.Started;
        _go.Content = _search.Started ? "Search again" : "Search";
        const int Most = 300;
        var rows = _search.Started ? _search.Results(Most).Select(r => new Row(r.Address, r.Last, _search.Kind)).ToList() : new List<Row>();
        _results.ItemsSource = rows;
        _results.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        _keep.Visibility = _results.Visibility;
        _keep.IsEnabled = false;
        _count.Text = !_search.Started
            ? "Look at the game and type a number you see, like your lives. Search, play until it changes, then search again. After a few times only the right place is left."
            : _search.Count == 0 ? "Nothing is left. Press Undo, or start over with another kind of number. Some games keep a number differently from how they show it."
            : _search.Count == 1 ? "Only one place is left. Double-click it to keep it."
            : $"{_search.Count:N0} places left. " + (_search.Count > Most ? $"Play until the number changes, then search again. The first {Most}:" : "Address, number now, number at the last search:");
        StatusChanged?.Invoke();
    }

    void KeepPicked() { if (_results.SelectedItem is Row r) Add(r.Address, _search.Kind); }

    // ================================================================ my finds

    /// <summary>For the self-test: holds a variable still.</summary>
    internal void Hold(string name, uint bits)
    {
        var i = _linked.First(x => x.Name == name);
        (i.Frozen, i.Keep) = (true, bits);
        Keep();
    }

    void Keep()
    {
        _list.Changed(_linked);
        if (_list.Problem is { } p) Tell("Your finds couldn't be saved: " + p);
    }

    /// <summary>Adds a place to the list.</summary>
    public void Add(uint address, NumberKind kind = NumberKind.Byte, string name = "")
    {
        if (_emu.Machine == null) { Tell(NoGame); return; }
        if (!_list.Items.Any(i => i.Address == address && i.Kind == kind))
            _list.Items.Add(new MemoryItem { Address = address, Kind = kind, Name = name.Length > 0 ? name : $"Find {_list.Items.Count + 1}" });
        Keep();
        FillMine();
        var f = _finds.First(f => f.Item.Link == null && f.Item.Address == address && f.Item.Kind == kind);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { f.View.BringIntoView(); if (f.View is Grid g && g.Children.OfType<TextBox>().FirstOrDefault() is { IsVisible: true } box) { box.Focus(); box.SelectAll(); } });
    }

    void FillMine()
    {
        _mine.Children.Clear();
        _finds.Clear();
        var head = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
        var add = Tool("Add an address…", "If you know where a number is, for example from a website about the game", AskAddress);
        add.Margin = new Thickness();
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        head.Children.Add(new TextBlock { Text = "My finds", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _mine.Children.Add(head);
        if (_list.Items.Count == 0) _mine.Children.Add(Say(_linked.Count > 0 ? "Places you find and keep go here. Your own game's numbers are already below." : "Places you find and keep go here. You can name them, type a new number, or tick Hold to keep a number from changing."));
        else
        {
            if (_linked.Count > 0) _mine.Children.Add(Say("These only fit this version of your game. Places move when you change its blocks."));
            foreach (var i in _list.Items) _mine.Children.Add(MakeRow(i));
        }
        if (_linked.Count == 0) return;
        _mine.Children.Add(new TextBlock { Text = "Your game's numbers", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 2) });
        foreach (var g in _linked.GroupBy(i => i.Link!.Group))
        {
            var rows = new StackPanel { Margin = new Thickness(14, 0, 0, 4), Visibility = g.Key == "Variables" ? Visibility.Visible : Visibility.Collapsed };
            foreach (var i in g) rows.Children.Add(MakeRow(i));
            var arrow = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 9, Width = 14, VerticalAlignment = VerticalAlignment.Center, Text = rows.Visibility == Visibility.Visible ? "" : "" };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 5, 0, 3), Children = { arrow, new TextBlock { Text = g.Key, FontWeight = FontWeights.SemiBold } } };
            title.MouseLeftButtonDown += (_, _) =>
            {
                bool open = rows.Visibility != Visibility.Visible;
                rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                arrow.Text = open ? "" : "";
            };
            _mine.Children.Add(title);
            _mine.Children.Add(rows);
        }
    }

    FrameworkElement MakeRow(MemoryItem item)
    {
        bool linked = item.Link != null;
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(linked ? 0 : 76), new GridLength(linked ? 0 : 88), new GridLength(96), GridLength.Auto, GridLength.Auto }) g.ColumnDefinitions.Add(new() { Width = w });
        void Put(UIElement e, int c) { Grid.SetColumn(e, c); g.Children.Add(e); }
        var value = new TextBox { Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(6, 0, 8, 0), FontWeight = FontWeights.SemiBold, ToolTip = "Type a new number and press Enter" };
        var hold = new CheckBox { Content = "Hold", IsChecked = item.Frozen, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Keep this number the same, whatever the game does" };

        if (linked) Put(new TextBlock { Text = item.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, 0);
        else
        {
            var name = new TextBox { Text = item.Name, Padding = new Thickness(4, 2, 4, 2), ToolTip = "Name it" };
            name.LostKeyboardFocus += (_, _) => { if (item.Name != name.Text) { item.Name = name.Text; Keep(); } };
            name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { value.Focus(); e.Handled = true; } };
            var kind = new ComboBox { ItemsSource = Enum.GetValues<NumberKind>().Select(k => k.Short()).ToArray(), SelectedIndex = (int)item.Kind, ToolTip = "How big the number is" };
            kind.SelectionChanged += (_, _) =>
            {
                item.Kind = (NumberKind)kind.SelectedIndex;
                if (_emu.Machine is { } m) item.Keep = item.Read(m);
                Keep();
            };
            Put(name, 0);
            Put(new TextBlock { Text = $"{item.Address:X8}", FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = Theme.Tone(0x808080), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }, 1);
            Put(kind, 2);
        }
        value.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Keyboard.ClearFocus(); e.Handled = true; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (_emu.Machine is not { } m) return;
            if (item.Kind.Parse(value.Text) is not { } bits) { Tell($"\"{value.Text.Trim()}\" isn't a number that fits here. This kind is for: {item.Kind.Title()}."); return; }
            Tell(null);
            item.Write(m, bits);
            value.SelectAll();
        };
        value.GotKeyboardFocus += (_, _) => value.SelectAll();
        hold.Click += (_, _) =>
        {
            if (_emu.Machine is { } m) item.Keep = item.Read(m);
            item.Frozen = hold.IsChecked == true;
            Keep();
        };
        Put(value, 3); Put(hold, 4);

        var menu = new ContextMenu();
        void Item(string text, Action act, bool on = true) { var i = new MenuItem { Header = text, IsEnabled = on }; i.Click += (_, _) => act(); menu.Items.Add(i); }
        uint At() => _emu.Machine is { } m ? item.Where(m) : 0;
        Item("What changes this?", () => { if (At() is var a and not 0) WatchRequested?.Invoke(a, item.Kind.Size(), item.Link is { Group: not "Variables" } l ? $"{l.Group}: {item.Name}" : item.Name); });
        Item("Show it in memory", () => { if (At() is var a and not 0) _hex.GoTo(a); });
        if (!linked)
        {
            Item("Copy as an Action Replay code", () => { if (_emu.Machine is { } m) CopyCode(item, item.Read(m)); }, item.Address >> 24 == 2);
            Item("Make a mod block", () => { if (_emu.Machine is { } m) ModRequested?.Invoke(item.Address, item.Kind.Size(), item.Read(m)); });
            Item("Copy address", () => Copy($"{item.Address:X8}"));
            menu.Items.Add(new Separator());
            Item("Delete", () => { item.Frozen = false; _list.Items.Remove(item); Keep(); FillMine(); });
        }
        var more = new Button { Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets") }, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(8, 0, 0, 0), ToolTip = "More", ContextMenu = menu };
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; };
        Put(more, 5);
        _finds.Add(new(item, value, hold, g));
        return g;
    }

    void CopyCode(MemoryItem i, uint bits)
    {
        if (i.CheatCode(bits) is not { } code) { Tell("This place can't be written as a code, because of how its address lines up."); return; }
        Copy(code);
        Tell($"Copied {code}. It keeps {i.Name} at {i.Kind.Text(bits)}.");
    }

    static void Copy(string s) { try { Clipboard.SetText(s); } catch (System.Runtime.InteropServices.COMException) { } }

    static uint? Address(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, null, out uint a) && a >= 0x01000000 ? a : null;
    }

    void AskAddress()
    {
        if (_emu.Machine == null) { Tell(NoGame); return; }
        if (InputDialog.Ask(_owner, "Add an Address", "Where is the number? Addresses look like 02000800:", "") is not { } s) return;
        if (GoTo(s)) Add(_hex.Picked);
    }

    bool GoTo(string s)
    {
        if (Address(s) is not { } a) { Tell($"\"{s}\" isn't an address. Addresses look like 02000800."); return false; }
        Tell(null);
        _hex.GoTo(a);
        return true;
    }

    void ShowPlace()
    {
        if (!_place.IsKeyboardFocused) _place.Text = $"{_hex.Picked:X8}";
        if (_emu.Machine is not { } m) { _placeInfo.Text = ""; return; }
        uint a = _hex.Picked, w = m.Peek(a & ~3u, 4);
        _placeInfo.Text = $"Small {m.Peek(a)}   Medium {m.Peek(a & ~1u, 2)}   Big {(int)w}   Blocks {NumberKind.Block.Text(w)}";
    }

    // ================================================================ for tests

    public MemorySearch Searching => _search;
    public MemoryList List => _list;
    public IReadOnlyList<MemoryItem> Linked => _linked;
    public LiveHex Hex => _hex;
    public string Message => _message.Visibility == Visibility.Visible ? _messageText.Text : "";
    public void TestSearch(NumberKind kind, Compare how, string value = "")
    {
        if (!_search.Started) _kind.SelectedIndex = (int)kind;
        _how.SelectedIndex = Array.FindIndex(_choices, c => c.How == how);
        _value.Text = value;
        Search();
    }
    /// <summary>Types a number in a find's box, or ticks Hold.</summary>
    public void TestType(MemoryItem item, string? value, bool? hold = null)
    {
        var f = _finds.First(f => f.Item == item);
        if (value != null) { f.Value.Text = value; f.Item.Write(_emu.Machine!, f.Item.Kind.Parse(value)!.Value); }
        if (hold is { } h) { f.Hold.IsChecked = h; f.Hold.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
    }
}
