using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Views;

namespace NitroBlocks.Dialogs;

/// <summary>
/// Every variable and list of the running game, and where each sprite is, about ten times a second.
/// What just changed lights up. A number can be typed in to change it in the game.
/// </summary>
public sealed class VariableWatcher : Window
{
    /// <summary>One line: a name and its number. Where the number is can move (a sprite's own place in memory), so it's asked every time.</summary>
    sealed class Line
    {
        public required string Name;
        public required Func<NdsMachine, uint?> Where;
        public required TextBox Value;
        public required Border Back;
        public uint? Last;
        public DateTime Lit;
    }

    readonly EmulatorView _emu;
    readonly StackPanel _rows = new() { Margin = new Thickness(0, 0, 0, 10) };
    readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14), Foreground = Theme.Tone(0x707684) };
    readonly List<Line> _lines = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly Dictionary<string, bool> _closed = new(); // groups that were folded
    GameSymbols? _for;
    int _listLengths; // so the rows are made again when a list gets longer or shorter
    const int ListShown = 40;

    static readonly SolidColorBrush Changed = new(Color.FromRgb(0xFF, 0xE6, 0x6B));

    public VariableWatcher(Window owner, EmulatorView emu)
    {
        Theme.DressEarly(this);
        Owner = owner;
        _emu = emu;
        Title = "Variables";
        Width = 300; Height = 520; MinWidth = 200; MinHeight = 200;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        Background = Theme.Tone(0xFEFEFC);
        // On the right side of the program, where it covers the least.
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        Left = Math.Clamp(owner.Left + owner.ActualWidth - Width - 30, area.Left, area.Right - Width);
        Top = Math.Clamp(owner.Top + 90, area.Top, area.Bottom - Height);
        var tip = new TextBlock
        {
            Text = "Updates while the game runs. Yellow: just changed. Click a number and type another one to change it in the game.",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Theme.Tone(0x707684), Margin = new Thickness(12, 8, 12, 6),
        };
        DockPanel.SetDock(tip, Dock.Top);
        Content = new DockPanel { Children = { tip, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _empty, _rows } } } } };
        _timer.Tick += (_, _) => Update();
        Loaded += (_, _) => { Update(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    // ================================================================ making the rows

    void Build(GameSymbols? s, NdsMachine? m)
    {
        _for = s;
        _lines.Clear();
        _rows.Children.Clear();
        var live = s?.Live;
        if (s == null || live == null)
        {
            _empty.Text = _emu.HasGame ? "This game wasn't made from blocks, so its variables have no names. The Memory Finder can look for numbers in it." : "Start a game made from blocks, and its variables show up here.";
            _empty.Visibility = Visibility.Visible;
            return;
        }
        _empty.Visibility = Visibility.Collapsed;
        var p = live.Project;
        _listLengths = 0;

        Group("Variables", s.Values.Where(v => v.Group == "Variables").Select(v => (v.Name, Direct(v.Address))).ToList(), "No variables for all sprites.");
        for (int i = 0; i < p.Lists.Count; i++)
        {
            uint at = live.Map.Variables[live.Lists[i]].Address;
            int n = m == null ? 0 : (int)Math.Clamp(NdsMachine.R32(m.MainRam, (int)(at & 0x3FFFFF)), 0, 200);
            _listLengths += n + 1;
            var items = new List<(string, Func<NdsMachine, uint?>)> { ("length", Direct(at)) };
            for (int k = 1; k <= Math.Min(n, ListShown); k++) items.Add((k.ToString(), Direct(at + (uint)k * 4)));
            if (n > ListShown) items.Add(($"… {n - ListShown} more", _ => null));
            Group("List: " + p.Lists[i], items, null, wholeNumbers: true);
        }
        foreach (var sprite in s.Values.Where(v => v.Group != "Variables").GroupBy(v => v.Group))
            Group(sprite.Key, sprite.Select(v => (v.Name, InSprite(v.Address, v.Offset))).ToList(), null);
    }

    static Func<NdsMachine, uint?> Direct(uint at) => _ => at;
    /// <summary>A sprite's numbers are in its own place, which can be anywhere.</summary>
    static Func<NdsMachine, uint?> InSprite(uint place, int offset) => m => NdsMachine.R32(m.MainRam, (int)(place & 0x3FFFFF)) is var o and >= 0x02000000 and < 0x02400000 ? o + (uint)offset : null;

    void Group(string title, List<(string Name, Func<NdsMachine, uint?> Where)> items, string? none, bool wholeNumbers = false)
    {
        bool closed = _closed.GetValueOrDefault(title);
        var body = new StackPanel { Visibility = closed ? Visibility.Collapsed : Visibility.Visible };
        var arrow = new TextBlock { Text = closed ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 9, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var head = new Border
        {
            Background = Theme.Tone(0xF1F3F7), BorderBrush = Theme.Tone(0xDDE1E8), BorderThickness = new Thickness(0, 1, 0, 1), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 6, 0, 2), Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, new TextBlock { Text = title, FontWeight = FontWeights.SemiBold } } },
        };
        head.MouseLeftButtonUp += (_, _) =>
        {
            bool shut = body.Visibility == Visibility.Visible;
            _closed[title] = shut;
            body.Visibility = shut ? Visibility.Collapsed : Visibility.Visible;
            arrow.Text = shut ? "" : "";
        };
        _rows.Children.Add(head);
        _rows.Children.Add(body);
        if (items.Count == 0 && none != null) body.Children.Add(new TextBlock { Text = none, Foreground = Theme.Tone(0x9A9FB0), Margin = new Thickness(14, 2, 10, 2) });
        foreach (var (name, where) in items)
        {
            bool whole = wholeNumbers && name == "length";
            var value = new TextBox
            {
                MinWidth = 70, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4, 1, 4, 1), TextAlignment = TextAlignment.Right,
                FontFamily = new FontFamily("Consolas"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Type a number and press Enter to change it in the game",
            };
            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0), ToolTip = name };
            DockPanel.SetDock(value, Dock.Right);
            var back = new Border { Padding = new Thickness(0, 2, 8, 2), Child = new DockPanel { Children = { value, label } } };
            var line = new Line { Name = name, Where = where, Value = value, Back = back };
            value.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { line.Last = null; Keyboard.ClearFocus(); e.Handled = true; }
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if (!double.TryParse(value.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) { value.Text = "?"; return; }
                if (_emu.Machine is { } m && line.Where(m) is { } at) NdsMachine.W32(m.MainRam, (int)(at & 0x3FFFFF), whole ? (uint)(int)Math.Clamp(Math.Round(d), 0, 200) : (uint)(int)Math.Round(Math.Clamp(d, -524287, 524287) * 4096));
                line.Last = null;
                Keyboard.ClearFocus();
            };
            if (whole) value.Tag = "whole";
            if (name.StartsWith('…')) { value.Visibility = Visibility.Collapsed; label.Foreground = Theme.Tone(0x9A9FB0); }
            _lines.Add(line);
            body.Children.Add(back);
        }
    }

    // ================================================================ every tenth of a second

    void Update()
    {
        var s = _emu.HasGame ? _emu.Symbols : null;
        var m = _emu.HasGame ? _emu.Machine : null;
        if (s != _for || (m != null && s?.Live is { } live && ListLengths(m, live) != _listLengths)) Build(s, m);
        if (m == null) return;
        var now = DateTime.Now;
        foreach (var l in _lines)
        {
            if (l.Value.IsKeyboardFocused || l.Value.Visibility != Visibility.Visible) continue;
            uint? v = l.Where(m) is { } at ? NdsMachine.R32(m.MainRam, (int)(at & 0x3FFFFF)) : null;
            if (v != l.Last)
            {
                if (l.Last != null) l.Lit = now;
                l.Last = v;
                l.Value.Text = v is not { } x ? "–" : Equals(l.Value.Tag, "whole") ? ((int)x).ToString() : Number((int)x);
            }
            l.Back.Background = (now - l.Lit).TotalMilliseconds < 600 ? Changed : Brushes.Transparent;
        }
    }

    int ListLengths(NdsMachine m, LiveGame live)
    {
        int n = 0;
        foreach (var id in live.Lists) n += (int)Math.Clamp(NdsMachine.R32(m.MainRam, (int)(live.Map.Variables[id].Address & 0x3FFFFF)), 0, 200) + 1;
        return n;
    }

    /// <summary>The way the game shows it: up to 3 decimals, without zeros at the end.</summary>
    public static string Number(int fixed12) => Math.Round(fixed12 / 4096.0, 3).ToString("0.###", CultureInfo.InvariantCulture);

    // ---- for tests
    internal IEnumerable<(string Name, string Value, bool Lit)> Shown => _lines.Select(l => (l.Name, l.Value.Text, l.Back.Background == Changed));
    internal void UpdateNow() => Update();
    internal bool Set(string name, string value)
    {
        var l = _lines.FirstOrDefault(x => x.Name == name);
        if (l == null) return false;
        l.Value.Text = value;
        l.Value.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(l.Value) ?? PresentationSource.FromVisual(this)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        return true;
    }
}
