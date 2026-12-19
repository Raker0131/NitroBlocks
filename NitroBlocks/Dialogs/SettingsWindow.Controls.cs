using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Services;

namespace NitroBlocks.Dialogs;

/// <summary>The page where you choose keys and controller buttons: click one, then press what it should be.</summary>
public sealed partial class SettingsWindow
{
    enum Column { Key, Pad, Second }
    sealed record Cell(string Button, Column Column, Button Box, TextBlock Text);

    int _controls;
    readonly List<Cell> _cells = new();
    readonly TextBlock _padText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly System.Windows.Shapes.Ellipse _padDot = new() { Width = 9, Height = 9, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _controlsSay = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 32, Margin = new Thickness(0, 8, 0, 6) };
    readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly Dictionary<string, uint> _heldBefore = new();
    Cell? _waiting;

    const string ControlsHelp = "Click a button in the list, then press the new key or controller button. If something else had it, the two swap. Whatever you press lights up here, so you can try it out.";

    public void ShowKeys() => ShowPage(_controls);

    UIElement Controls()
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (double w in new[] { 0.8, 1.15, 1.25, 1.0 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        void Put(UIElement e, int row, int column) { Grid.SetRow(e, row); Grid.SetColumn(e, column); grid.Children.Add(e); }
        for (int i = 0; i <= PlayKeys.Buttons.Length; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (text, c) in new[] { ("DS button", 0), ("Keyboard", 1), ("Controller", 2), ("Player 2's keys", 3) }) Put(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(c == 0 ? 0 : 4, 0, 0, 5) }, 0, c);
        for (int i = 0; i < PlayKeys.Buttons.Length; i++)
        {
            var b = PlayKeys.Buttons[i];
            Put(new TextBlock { Text = b.Says, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) }, i + 1, 0);
            foreach (var c in new[] { Column.Key, Column.Pad, Column.Second })
            {
                var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
                var box = new Button { Content = text, Height = 25, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(box, $"{b.Says}, {(c == Column.Key ? "keyboard" : c == Column.Pad ? "controller" : "player 2")}");
                var cell = new Cell(b.Name, c, box, text);
                box.Click += (_, _) => { if (_waiting == cell) StopWaiting(); else WaitFor(cell); };
                _cells.Add(cell);
                Put(box, i + 1, (int)c + 1);
            }
        }
        _fill.Add(ShowCells);

        Button Small(string text, string tip, Action<AppSettings> what)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => { StopWaiting(); Use(() => what(_s)); };
            return b;
        }
        return new StackPanel
        {
            Children =
            {
                Head("Keys and controller", ""),
                new DockPanel { Children = { _padDot, _padText } },
                _controlsSay, grid,
                new WrapPanel
                {
                    Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        Small("Keys from the start", "Only the keys, for both players", s => s.PlayKeys.Clear()),
                        Small("Controller: same places as on a DS", "The right button is A, like on a DS. Also sets the rest of the controller back.", s => s.PlayPad.Clear()),
                        Small("Controller: same letters", "The button with an A on it (Xbox) is A. Also sets the rest of the controller back.", PlayKeys.SameLetters),
                    },
                },
            },
        };
    }

    string Says(Cell c) => c.Column switch
    {
        Column.Pad => string.Join(" or ", PlayKeys.PadOf(_s, c.Button).Select(p => GamePad.Says(p, GamePads.All is { Count: > 0 } a ? a[0].Kind : PadKind.Xbox))),
        var p => PlayKeys.Names(_s, p == Column.Key ? 1 : 2, c.Button),
    };

    void ShowCells()
    {
        foreach (var c in _cells)
        {
            bool wait = c == _waiting;
            c.Text.Text = wait ? c.Column == Column.Pad ? "Press a button…" : "Press a key…" : Says(c) is { Length: > 0 } s ? s : "–";
            c.Box.ToolTip = wait ? null : c.Text.Text == "–" ? "Nothing yet. Click to choose." : c.Text.Text + " (click to change)";
            c.Text.FontWeight = wait ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    void ShowPads()
    {
        var pads = GamePads.All;
        _padDot.Fill = pads.Count > 0 ? Theme.Tone(0x2FA84F) : Theme.Tone(0xB4B9C4);
        _padText.Text = pads.Count switch
        {
            0 => "No controller connected. Plug one in or connect it with Bluetooth, and it shows up here by itself.",
            1 => pads[0].Name + " connected. A second one would play as player 2.",
            _ => $"{pads.Count} controllers connected: {string.Join(", ", pads.Take(4).Select((p, i) => $"player {i + 1} {p.Name}"))}.",
        };
        ShowCells();
    }

    void Say(string text, bool trouble = false)
    {
        _controlsSay.Text = text;
        _controlsSay.Foreground = trouble ? Theme.Tone(0xC0392B) : Theme.Gray;
    }

    void StartControls()
    {
        Say(ControlsHelp);
        GamePads.Changed += ShowPads;
        _look.Tick += (_, _) => Watch();
        ShowPads();
        Deactivated += (_, _) => StopWaiting();
        Closed += (_, _) => { WatchControls(false); GamePads.Changed -= ShowPads; };
        PreviewKeyDown += (_, e) => e.Handled = TakeKey(e.Key == Key.System ? e.SystemKey : e.Key, e.IsRepeat);
    }

    void WatchControls(bool on)
    {
        if (on == _look.IsEnabled) return;
        _look.IsEnabled = on;
        if (on) GamePads.Need(); else GamePads.Done();
    }

    void WaitFor(Cell c)
    {
        _waiting = c;
        _heldBefore.Clear();
        foreach (var p in GamePads.All) _heldBefore[p.Id] = p.Pressed;
        string what = PlayKeys.Buttons.First(b => b.Name == c.Button).Says;
        if (c.Column == Column.Pad) Say(GamePads.All.Count == 0 ? $"Connect a controller, then press the button that should be {what}. Esc stops." : $"Press the controller button that should be {what}. Esc stops.", GamePads.All.Count == 0);
        else Say($"Press the key that should be {what}{(c.Column == Column.Second ? " for player 2" : "")}. Esc stops.");
        ShowCells();
    }

    void StopWaiting()
    {
        if (_waiting == null) return;
        _waiting = null;
        Say(ControlsHelp);
        ShowCells();
    }

    /// <summary>Uses a key for the button that's waiting for one. False: none is waiting.</summary>
    internal bool TakeKey(Key k, bool again = false)
    {
        if (_waiting is not { } c) return false;
        if (again) return true;
        if (k == Key.Escape) { StopWaiting(); return true; }
        if (c.Column == Column.Pad) return true;
        if (!PlayKeys.Allowed(k)) { Say("Windows or NitroBlocks needs that key. Take another one, or press Esc.", true); return true; }
        _waiting = null;
        Say(ControlsHelp);
        Use(() => PlayKeys.SetKey(_s, c.Column == Column.Key ? 1 : 2, c.Button, k));
        return true;
    }

    /// <summary>Looks what's pressed right now.</summary>
    void Watch()
    {
        uint held = 0;
        foreach (var p in GamePads.All)
        {
            uint now = p.Pressed, fresh = now & ~_heldBefore.GetValueOrDefault(p.Id);
            _heldBefore[p.Id] = now;
            held |= now;
            if (fresh == 0 || _waiting is not { Column: Column.Pad } w) continue;
            _waiting = null;
            Say(ControlsHelp);
            Use(() => PlayKeys.SetPad(_s, w.Button, (PadButton)System.Numerics.BitOperations.TrailingZeroCount(fresh)));
        }
        int keys = PlayKeys.FromPad(held);
        foreach (var c in _cells)
        {
            bool lit = c == _waiting || (_waiting == null && IsActive && (c.Column == Column.Pad ? (keys >> PlayKeys.Buttons.First(b => b.Name == c.Button).Bit & 1) != 0 : PlayKeys.KeysOf(_s, c.Column == Column.Key ? 1 : 2, c.Button).Any(Keyboard.IsKeyDown)));
            Light(c, lit);
        }
    }

    static void Light(Cell c, bool on)
    {
        if (on == (c.Box.Tag != null)) return;
        c.Box.Tag = on ? "lit" : null;
        if (on) { c.Box.Background = Theme.Main; c.Text.Foreground = Theme.OnMain; }
        else { c.Box.ClearValue(BackgroundProperty); c.Text.ClearValue(TextBlock.ForegroundProperty); }
    }

    /// <summary>For tests: clicks on a button of the list.</summary>
    internal void Pick(string button, int column) => WaitFor(_cells.First(c => c.Button == button && (int)c.Column == column));
    internal string Shown(string button, int column) => _cells.First(c => c.Button == button && (int)c.Column == column).Text.Text;
    internal bool Lit(string button, int column) => _cells.First(c => c.Button == button && (int)c.Column == column).Box.Tag != null;
    internal string PadLine => _padText.Text;
    internal void WatchNow() => Watch();
}
