using NitroBlocks.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using NitroBlocks.Dialogs;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Views;

/// <summary>The strip beside the code: a red dot where the game will stop, an arrow where it is. Clicking puts a dot there or takes it away.</summary>
sealed class DotMargin : AbstractMargin
{
    readonly CodePane _pane;
    public HashSet<int> Dots = new();
    /// <summary>Line of the arrow, or 0.</summary>
    public int Arrow;
    public event Action<int>? Clicked;

    public DotMargin(CodePane pane) { _pane = pane; Cursor = Cursors.Hand; ToolTip = "Click to stop the game at this line (F9)"; }

    protected override Size MeasureOverride(Size s) => new(18, 0);
    protected override void OnTextViewChanged(TextView? old, TextView? now)
    {
        if (old != null) old.VisualLinesChanged -= Again;
        base.OnTextViewChanged(old, now);
        if (now != null) now.VisualLinesChanged += Again;
    }
    void Again(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Tone(0xF3F4F7), null, new Rect(0, 0, ActualWidth - 2, ActualHeight));
        if (TextView is not { VisualLinesValid: true } view) return;
        foreach (var l in view.VisualLines)
        {
            int n = l.FirstDocumentLine.LineNumber;
            double y = l.VisualTop - view.VerticalOffset + l.Height / 2;
            if (Dots.Contains(n)) dc.DrawEllipse(BlockArt.Tone(0xE04040), null, new Point(8, y), 5, 5);
            if (n != Arrow) continue;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(3, y - 1.5), true, true);
                foreach (var (px, py) in new[] { (8, -1.5), (8, -5), (14, 0), (8, 5), (8, 1.5), (3, 1.5) }) c.LineTo(new Point(px, y + py), true, false);
            }
            dc.DrawGeometry(BlockArt.Tone(0xFFB000), new Pen(BlockArt.Tone(0x7A5200), 0.8), g);
        }
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (TextView is not { } view) return;
        if (view.GetVisualLineFromVisualTop(e.GetPosition(view).Y + view.VerticalOffset) is { } l) Clicked?.Invoke(l.FirstDocumentLine.LineNumber);
    }
}

/// <summary>The debugger: stops the running game, shows where it is in the code and what the processor is doing, and goes on step by step.</summary>
public sealed class DebuggerView : UserControl
{
    readonly Window _owner;
    readonly EmulatorView _emu;
    NdsMachine? _machine;
    RunningCode? _code;
    bool _arm9 = true;
    uint _shown;             // the place that's on screen
    int _turn;
    bool _filling;
    uint[] _oldRegs = new uint[17];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    readonly Button _go, _into, _over, _out;
    readonly TextBlock _goIcon = new() { FontFamily = new FontFamily("Segoe MDL2 Assets"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _goText = new();
    readonly ComboBox _which = new() { ItemsSource = new[] { "Main processor (ARM9)", "Sound & touch (ARM7)" }, SelectedIndex = 0, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 3), ToolTip = "The DS has two processors that run at the same time" };
    readonly TextBox _place = new() { Width = 130, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 3), ToolTip = "Type an address like 02000800, or the name of a function, and press Enter" };
    readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap };
    readonly Border _message;
    readonly CodePane _c = new("C++"), _asm = new("ARM Assembly");
    readonly DotMargin _cDots, _asmDots;
    readonly Grid _center = new();
    readonly StackPanel _regs = new(), _calls = new(), _stops = new(), _watches = new();
    readonly LiveHex _hex = new();

    public event Action? StatusChanged;
    public string Status => _emu.Machine == null ? "Debugger" : _emu.IsRunning ? "Debugger: the game is running" : "Debugger: the game is stopped";
    public string StatusPlace => _shown == 0 ? "" : $"{_shown:X8}";

    static FontFamily Mono => new("Consolas");
    static TextBlock Gray(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x808080), Margin = new Thickness(0, 1, 0, 1) };

    public DebuggerView(Window owner, EmulatorView emu)
    {
        _owner = owner;
        _emu = emu;
        _hex.Machine = () => _emu.Machine;

        Button Tool(object content, string tip, Action act)
        {
            var b = new Button { Content = content, ToolTip = tip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 5, 3) };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => act();
            return b;
        }
        _go = Tool(new StackPanel { Orientation = Orientation.Horizontal, Children = { _goIcon, _goText } }, "Stop the game right now, or let it run on (F5 also runs it)", PauseOrGo);
        _into = Tool("Step", "Do one instruction. Goes into functions that are called. (F11)", () => Step(StepKind.Into));
        _over = Tool("Step over", "Do one instruction, and everything in the function it calls. (F10)", () => Step(StepKind.Over));
        _out = Tool("Step out", "Run until this function is done and back where it was called. (Shift+F11)", () => Step(StepKind.Out));
        _which.SelectionChanged += (_, _) => { if (_filling) return; _arm9 = _which.SelectedIndex == 0; ShowNow(); };
        _place.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = GoTo(_place.Text); } };
        var bar = new WrapPanel
        {
            Margin = new Thickness(6, 5, 6, 2),
            Children = { _go, _into, _over, _out, _which, new TextBlock { Text = "Go to", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 3) }, _place },
        };
        var top = new Border { Background = Theme.Tone(0xF3F4F7), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        _message = new Border { Background = Theme.Tone(0xFFF7E0), BorderBrush = Theme.Tone(0xF0D890), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 6, 12, 6), Child = _messageText };

        // ---- code
        DotMargin Dots(CodePane pane)
        {
            var d = new DotMargin(pane);
            pane.TextArea.LeftMargins.Add(d);
            pane.Padding = new Thickness(0, 4, 4, 4);
            d.Clicked += line => ToggleAt(pane, line);
            pane.TextArea.MouseDoubleClick += (_, e) => { if (Follow(pane)) e.Handled = true; };
            pane.PreviewMouseRightButtonDown += (_, e) => { if (pane.GetPositionFromPoint(e.GetPosition(pane)) is { } at) pane.CaretOffset = pane.Document.GetOffset(at.Location); };
            var menu = new ContextMenu();
            MenuItem Item(string text, string key, Action act) { var m = new MenuItem { Header = text, InputGestureText = key }; m.Click += (_, _) => act(); menu.Items.Add(m); return m; }
            Item("Stop here / don't stop here", "F9", () => ToggleAt(pane, pane.TextArea.Caret.Line));
            var run = Item("Run to this line", "Ctrl+F10", () => RunTo(pane));
            Item("Open", "Double-click", () => Follow(pane));
            menu.Items.Add(new Separator());
            Item("Copy", "Ctrl+C", () => pane.Copy());
            menu.Opened += (_, _) => run.IsEnabled = Standing;
            pane.ContextMenu = menu;
            return d;
        }
        _cDots = Dots(_c); _asmDots = Dots(_asm);
        var split = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC), ResizeDirection = GridResizeDirection.Rows };
        var split2 = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC), ResizeDirection = GridResizeDirection.Rows };
        foreach (var h in new[] { new GridLength(1.2, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(120) }) _center.RowDefinitions.Add(new() { Height = h });
        Panes.Remember(_center, "debugger rows", rows: true, when: () => _center.RowDefinitions[0].Height.Value > 0.15);
        Grid.SetRow(split, 1); Grid.SetRow(_asm, 2); Grid.SetRow(split2, 3); Grid.SetRow(_hex, 4);
        foreach (UIElement e in new UIElement[] { _c, split, _asm, split2, _hex }) _center.Children.Add(e);

        // ---- side
        var side = new StackPanel { Margin = new Thickness(12, 2, 12, 12) };
        void Section(string title, string tip, Panel body, (string Text, string Tip, Action Act)? button = null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 12, 0, 4) };
            if (button is { } b)
            {
                var add = Tool(b.Text, b.Tip, b.Act);
                add.Padding = new Thickness(7, 1, 7, 1); add.Margin = new Thickness();
                DockPanel.SetDock(add, Dock.Right);
                head.Children.Add(add);
            }
            head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center });
            side.Children.Add(head); side.Children.Add(body);
        }
        Section("Where it is", "The function the game is in, and who called it", _calls);
        Section("Stops", "Lines where the game stops before doing them", _stops, ("Add…", "Stop at an address or function", AskStop));
        Section("Watching", "Places in memory, and the code that changes them", _watches, ("Add…", "Watch a place in memory", AskWatch));
        Section("Registers", "The numbers the processor is working with right now. Click one to change it.", _regs);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(250), MinWidth = 150 });
        var bar2 = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC) };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Tone(0xF9F9FB), Content = side };
        Grid.SetColumn(bar2, 1); Grid.SetColumn(scroll, 2);
        Panes.Remember(grid, "debugger");
        grid.Children.Add(_center); grid.Children.Add(bar2); grid.Children.Add(scroll);
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(_message, Dock.Top);
        Content = new DockPanel { Children = { top, _message, grid } };

        PreviewKeyDown += Keys;
        _timer.Tick += (_, _) => Tick();
        _emu.StateChanged += GameChanged;
        _emu.DebugStopped += OnStopped;
        Tell(NoGame);
        GameChanged();
        _timer.Start();
    }

    public void Close()
    {
        _timer.Stop();
        _emu.StateChanged -= GameChanged;
        _emu.DebugStopped -= OnStopped;
        _emu.ForgetStops();
        // Without this page nobody would know why the game stops.
        if (_emu.Debug is not { } d) return;
        foreach (var b in d.Breakpoints) d.Remove(b);
        foreach (var w in d.Watches) d.Remove(w);
        if (d.IsStopped) _emu.Resume();
    }

    public void Zoom(double by) { foreach (var p in new[] { _c, _asm }) p.FontSize = by == 0 ? Services.AppSettings.Current.TextSize : Math.Clamp(p.FontSize * by, 7, 40); _hex.FontSize = _asm.FontSize; }
    public void FocusCode() => _asm.TextArea.Focus();
    public void FocusGoTo() { _place.Focus(); _place.SelectAll(); }

    /// <summary>The game stands still, so there's something to look at and steps can be made.</summary>
    bool Standing => _emu.Machine != null && !_emu.IsRunning;
    ArmCpu? Cpu => _emu.Machine is { } m ? _arm9 ? m.Arm9 : m.Arm7 : null;

    void Tell(string? text)
    {
        _messageText.Text = text ?? "";
        _message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ================================================================ the game starts, stops, goes on

    const string NoGame = "No game is running. Press Run (F5) to play your game, or open a DS game first (Ctrl+R).";

    void GameChanged()
    {
        if (_emu.Machine != _machine)
        {
            _machine = _emu.Machine;
            _code = null;
            _turn++;
            _shown = 0;
            _c.Show(new CodeText(), false); _asm.Show(new CodeText(), false);
            if (_machine == null) Tell(NoGame);
            else
            {
                try { _code = new RunningCode(_machine, _emu.Symbols); } catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentException or IndexOutOfRangeException) { }
                Tell("The game is running. Press Pause to see what it's doing right now, or type a place in \"Go to\" and click beside a line to stop there.");
            }
        }
        bool standing = Standing;
        _go.IsEnabled = _machine != null;
        _goIcon.Text = standing ? "" : "";
        _goText.Text = standing ? "Continue" : "Pause";
        _into.IsEnabled = _over.IsEnabled = _out.IsEnabled = standing;
        if (!standing) { _cDots.Arrow = _asmDots.Arrow = 0; Mark(0); FillCalls(null); }
        // The emulator's own Pause button stops between two pictures.
        else if (_emu.Debug is { IsStopped: false } && _shown == 0) { Tell("Paused between two pictures. Step shows what the game does next."); ShowNow(); }
        FillRegs();
        FillStops();
        FillWatches(true);
        StatusChanged?.Invoke();
    }

    async void OnStopped(StopInfo info)
    {
        _arm9 = info.Arm9;
        _filling = true; _which.SelectedIndex = _arm9 ? 0 : 1; _filling = false;
        uint look = info.Pc;
        string where = await NameOf(info.Arm9, info.At != 0 ? info.At : info.Pc);
        if (_emu.Symbols?.SpriteOf(where) is { } sprite) where += $" (a script of {sprite})";
        if (!Standing) return;
        switch (info.Why)
        {
            case StopWhy.Breakpoint: Tell($"Stopped in {where}, before doing the line with the arrow."); break;
            case StopWhy.Watch:
                string name = info.Watch!.Name.Length > 0 ? info.Watch.Name : $"{info.Watch.Address:X8}";
                var kind = KindOf(info.Watch);
                Tell(info.At == 0 ? $"{name} changed from {kind.Text(info.Old)} to {kind.Text(info.New)}. The hardware copied it there (DMA), not a line of code."
                    : info.Old == info.New ? $"{where} used {name} ({kind.Text(info.New)})." : $"{where} changed {name} from {kind.Text(info.Old)} to {kind.Text(info.New)}. The marked line did it.");
                break;
            case StopWhy.Paused: Tell($"Paused in {where}."); break;
            default: Tell(null); break;
        }
        if (info.Why == StopWhy.Watch && info.At != 0) await Show(info.At); else await Show(look);
        FillCalls(_emu.Machine);
        FillRegs();
        FillStops();
        FillWatches(true);
    }

    NumberKind KindOf(WatchPoint w) => w.Size == 1 ? NumberKind.Byte : w.Size == 2 ? NumberKind.Half : _emu.Symbols != null ? NumberKind.Block : NumberKind.Word;

    void PauseOrGo()
    {
        if (_emu.Machine == null) return;
        if (Standing) { KeepRegs(); _emu.Resume(); Tell("The game is running."); }
        else { Tell("Stopping…"); _emu.Debug?.Break(); }
    }

    public void Step(StepKind kind)
    {
        if (!Standing) return;
        KeepRegs();
        _emu.Step(kind, _arm9);
    }

    void RunTo(CodePane pane)
    {
        uint a = pane.AddressAt(pane.TextArea.Caret.Line);
        if (!Standing || a == 0) return;
        KeepRegs();
        Tell($"Running until {a:X8}…");
        _emu.Step(StepKind.None, _arm9, a);
    }

    void Keys(object sender, KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        var mod = Keyboard.Modifiers;
        e.Handled = true;
        if (k == Key.F11 && mod == ModifierKeys.None) Step(StepKind.Into);
        else if (k == Key.F11 && mod == ModifierKeys.Shift) Step(StepKind.Out);
        else if (k == Key.F10 && mod == ModifierKeys.None) Step(StepKind.Over);
        else if (k == Key.F10 && mod == ModifierKeys.Control) RunTo(LastPane);
        else if (k == Key.F5 && mod == ModifierKeys.None && Standing) PauseOrGo();
        else if (k == Key.F9) ToggleAt(LastPane, LastPane.TextArea.Caret.Line);
        else if (k == Key.G && mod == ModifierKeys.Control) FocusGoTo();
        else e.Handled = false;
    }
    CodePane LastPane => _c.IsKeyboardFocusWithin ? _c : _asm;

    // ================================================================ showing code

    void ShowNow()
    {
        if (Cpu is not { } cpu || !Standing) { if (_shown != 0) _ = Show(_shown); FillRegs(); return; }
        _ = Show(cpu.Pc);
        FillCalls(_emu.Machine);
        FillRegs();
    }

    async Task<string> NameOf(bool arm9, uint a)
    {
        if (a >= 0xFFFF0000 || (!arm9 && a < 0x4000)) return "the DS's own start-up program (BIOS)";
        var f = _code == null ? null : await _code.At(arm9, a);
        return f == null ? $"code at {a:X8}" : f.Names.FunctionName(f.Function.Address);
    }

    /// <summary>Shows the code around an address, with the arrow if the game stands there.</summary>
    async Task Show(uint a)
    {
        int turn = ++_turn;
        var m = _emu.Machine;
        if (m == null) return;
        bool arm9 = _arm9;
        _shown = a;
        RunningCode.Found? f = null;
        PseudoFunction? p = null;
        if (_code != null)
            try
            {
                _code.Reload();
                f = await _code.At(arm9, a);
                if (f != null && turn == _turn) p = await Task.Run(() => new Decompiler(f.Analysis.Program, f.Analysis).Run(f.Function.Address, f.Function.Thumb));
            }
            catch (Exception ex) { Tell("This code couldn't be read: " + ex.Message); }
        if (turn != _turn || m != _emu.Machine) return;
        if (f != null && p != null)
        {
            _c.Show(new PseudoWriter(f.Names, p).Write(), false);
            _asm.Show(CodeListing.Function(f.Analysis, f.Function, f.Names), false);
        }
        else
        {
            _c.Show(new CodeText { Text = "// This isn't in the game's file: the DS's own program, or code the game made or loaded itself.", Lines = { 0 } }, false);
            _asm.Show(Plain(m, arm9, a), false);
        }
        _center.RowDefinitions[0].Height = f != null ? new GridLength(Panes.Get("debugger rows", 0, 1.2), GridUnitType.Star) : new GridLength(0.15, GridUnitType.Star);
        UpdateLayout();
        MarkNow();
        StatusChanged?.Invoke();
    }

    /// <summary>Instructions straight from memory, for code that isn't in the game's file.</summary>
    static CodeText Plain(NdsMachine m, bool arm9, uint at)
    {
        var w = new CodeWriter();
        var cpu = arm9 ? m.Arm9 : m.Arm7;
        bool thumb = cpu.Thumb;
        uint a = at & (thumb ? ~1u : ~3u);
        for (int i = 0; i < 80; i++)
        {
            var ins = thumb ? Disassembler.Thumb((ushort)m.Peek(a, 2, arm9), (ushort)m.Peek(a + 2, 2, arm9), a, arm9) : Disassembler.Arm(m.Peek(a, 4, arm9), a, arm9);
            w.At(a);
            w.Span($"{a:X8}", SpanKind.Address, a);
            var (name, ops) = ins.Text();
            w.Add("  " + (ins.Size == 2 ? $"{ins.Raw:X4}    " : $"{ins.Raw:X8}") + "  " + name.PadRight(9) + " " + ops);
            w.Line();
            a += ins.Size;
        }
        return w.Done();
    }

    void MarkNow()
    {
        uint pc = Standing && Cpu is { } cpu ? cpu.Pc : 0;
        _asmDots.Arrow = pc == 0 ? 0 : _asm.Code.Lines.IndexOf(pc) + 1;
        uint? line = pc != 0 && _asmDots.Arrow > 0 ? _c.Code.Covering(pc) : null;
        _cDots.Arrow = line == null ? 0 : _c.Code.Lines.IndexOf(line.Value) + 1;
        Mark(_shown);
        ShowDots();
    }

    void Mark(uint a)
    {
        _asm.Mark(x => x == a, true);
        uint? c = a != 0 && _asm.Marked > 0 ? _c.Code.Covering(a) : null;
        _c.Mark(x => x == c, true);
        _cDots.InvalidateVisual(); _asmDots.InvalidateVisual();
    }

    void ShowDots()
    {
        var at = (_emu.Debug?.Breakpoints ?? Array.Empty<Breakpoint>()).Where(b => b.On && b.Arm9 == _arm9).Select(b => b.Address).ToList();
        _asmDots.Dots = at.Select(a => _asm.Code.Lines.IndexOf(a) + 1).Where(l => l > 0).ToHashSet();
        _cDots.Dots = at.Where(a => _asm.Code.Lines.Contains(a)).Select(a => _c.Code.Covering(a) is { } c ? _c.Code.Lines.IndexOf(c) + 1 : 0).Where(l => l > 0).ToHashSet();
        _asmDots.InvalidateVisual(); _cDots.InvalidateVisual();
    }

    void ToggleAt(CodePane pane, int line)
    {
        uint a = pane.AddressAt(line);
        // Labels and empty lines count as the line under them.
        for (int i = line; a == 0 && i <= pane.Code.Lines.Count; i++) a = pane.AddressAt(i);
        if (a == 0 || _emu.Debug is not { } d) return;
        if (pane == _c)
        {
            // Take away whatever is on this line; otherwise stop at the first instruction of it.
            var here = d.Breakpoints.Where(b => b.Arm9 == _arm9 && _asm.Code.Lines.Contains(b.Address) && _c.Code.Covering(b.Address) == a).ToList();
            if (here.Count > 0) foreach (var b in here) d.Remove(b);
            else d.Toggle(_arm9, _asm.Code.Lines.Where(x => x != 0 && _c.Code.Covering(x) == a).DefaultIfEmpty(a).Min());
        }
        else d.Toggle(_arm9, a);
        FillStops();
        ShowDots();
    }

    bool Follow(CodePane pane)
    {
        if (pane.CaretSpan is not { } s) return false;
        if (s.Kind == SpanKind.Function) { _ = Show(s.Address); return true; }
        if (s.Kind is SpanKind.Data or SpanKind.Text or SpanKind.Register) { _hex.GoTo(s.Address); return true; }
        return false;
    }

    /// <summary>Goes to an address or a function's name.</summary>
    public async Task<bool> GoTo(string text)
    {
        if (await Find(text) is not { } a) return false;
        Tell(null);
        if (a >= 0x04000000 && a < 0xFFFF0000) _hex.GoTo(a); else await Show(a);
        return true;
    }

    async Task<uint?> Find(string text)
    {
        text = text.Trim();
        if (_emu.Machine == null || text.Length == 0) return null;
        var t = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text.Replace("sub_", "");
        if (_code != null)
        {
            var (an, names) = await _code.Main(_arm9);
            foreach (var f in an.Functions.Values) if (string.Equals(names.FunctionName(f.Address), text, StringComparison.OrdinalIgnoreCase)) return f.Address;
        }
        if (t.Length >= 6 && uint.TryParse(t, NumberStyles.HexNumber, null, out uint a)) return a;
        Tell($"\"{text}\" isn't an address or the name of a function. Addresses look like 02000800.");
        return null;
    }

    // ================================================================ the side

    void KeepRegs() { if (Cpu is { } c) { for (int i = 0; i < 16; i++) _oldRegs[i] = i == 15 ? c.Pc : c.R[i]; _oldRegs[16] = c.Cpsr; } }

    void FillRegs()
    {
        _regs.Children.Clear();
        if (Cpu is not { } cpu || !Standing) { _regs.Children.Add(Gray(_emu.Machine == null ? "No game." : "They change all the time while the game runs. Pause to see them.")); return; }
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        for (int i = 0; i < 16; i++)
        {
            int r = i;
            uint v = i == 15 ? cpu.Pc : cpu.R[i];
            var name = new Run(Ins.RegNames[i].PadRight(4)) { Foreground = Theme.Tone(0x808080) };
            var t = new TextBlock { FontFamily = Mono, Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = $"{Ins.RegNames[i]} = {(int)v}{(i == 13 ? "\nThe stack: where functions keep their own numbers" : i == 14 ? "\nWhere this function goes back to" : i == 15 ? "\nThe next instruction" : "")}\nClick to change it" };
            t.Inlines.Add(name);
            t.Inlines.Add(new Run($"{v:X8}") { Foreground = v != _oldRegs[i] ? Theme.Tone(0xD05A00) : Theme.Ink });
            t.MouseLeftButtonUp += (_, _) => ChangeReg(r);
            g.Children.Add(t);
        }
        _regs.Children.Add(g);
        string flags = string.Join("  ", new[] { (31, "negative"), (30, "zero"), (29, "carry"), (28, "overflow") }.Where(f => (cpu.Cpsr >> f.Item1 & 1) != 0).Select(f => f.Item2));
        _regs.Children.Add(Gray($"Last comparison: {(flags.Length > 0 ? flags : "no flags")}"));
        _regs.Children.Add(Gray(cpu.Halted ? "Asleep until something happens" : cpu.Thumb ? "Thumb code (short instructions)" : "ARM code"));
    }

    void ChangeReg(int r)
    {
        if (!Standing || Cpu is not { } cpu) return;
        uint now = r == 15 ? cpu.Pc : cpu.R[r];
        if (InputDialog.Ask(_owner, "Change " + Ins.RegNames[r], "New number (like 100, -1 or 0x1F):", "0x" + now.ToString("X")) is not { } s) return;
        if (NumberKind.Word.Parse(s) is not { } v) { Tell($"\"{s}\" isn't a number."); return; }
        SetReg(r, v);
    }

    public void SetReg(int r, uint v)
    {
        if (!Standing || Cpu is not { } cpu) return;
        if (r == 15) { cpu.Pc = v & (cpu.Thumb ? ~1u : ~3u); ShowNow(); } else cpu.R[r] = v;
        FillRegs();
    }

    int _callsTurn;

    async void FillCalls(NdsMachine? m)
    {
        int turn = ++_callsTurn;
        if (m == null || !Standing) { _calls.Children.Clear(); _calls.Children.Add(Gray(_emu.Machine == null ? "No game." : "The game is running.")); return; }
        bool arm9 = _arm9;
        var functions = new Func<uint, uint>(_ => 0);
        if (_code != null)
        {
            var (an, _) = await _code.Main(arm9);
            // Overlays: everything that isn't in the main program.
            var pc = await _code.At(arm9, (arm9 ? m.Arm9 : m.Arm7).Pc);
            functions = a => pc?.Analysis.FunctionWith(a)?.Address ?? an.FunctionWith(a)?.Address ?? 0;
        }
        if (turn != _callsTurn || !Standing) return;
        var rows = new List<(string Name, uint At)>();
        foreach (var a in Debugger.Calls(m, arm9, functions)) rows.Add((await NameOf(arm9, a), a));
        if (turn != _callsTurn || !Standing) return;
        _calls.Children.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            uint a = rows[i].At;
            var h = new Hyperlink(new Run(rows[i].Name)) { TextDecorations = null };
            h.Click += (_, _) => _ = Show(a);
            var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(i == 0 ? 0 : 8, 1, 0, 1), ToolTip = i == 0 ? $"The game is here now ({a:X8})" : $"Called the one above, from {a:X8}" };
            if (i > 0) t.Inlines.Add(new Run("from ") { Foreground = Theme.Tone(0x808080) });
            t.Inlines.Add(h);
            _calls.Children.Add(t);
        }
        if (rows.Count == 1) _calls.Children.Add(Gray(_emu.Symbols != null ? "Not called by another function: the game starts this script itself." : "Couldn't find who called it."));
    }

    static Button Cross(string tip, Action act)
    {
        var b = new Button { Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8 }, Padding = new Thickness(5, 3, 5, 3), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => act();
        DockPanel.SetDock(b, Dock.Right);
        return b;
    }

    int _stopsTurn;

    async void FillStops()
    {
        int turn = ++_stopsTurn;
        var rows = new List<(Breakpoint B, string Name)>();
        foreach (var b in _emu.Debug?.Breakpoints ?? Array.Empty<Breakpoint>()) rows.Add((b, await NameOf(b.Arm9, b.Address)));
        if (turn != _stopsTurn) return;
        _stops.Children.Clear();
        if (rows.Count == 0) { _stops.Children.Add(Gray("Click beside a line of code to stop the game there.")); return; }
        foreach (var (b, name) in rows)
        {
            var on = new CheckBox { IsChecked = b.On, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Stop here", Margin = new Thickness(0, 0, 5, 0) };
            on.Click += (_, _) => { b.On = on.IsChecked == true; _emu.Debug?.Refresh(); ShowDots(); };
            var h = new Hyperlink(new Run(name)) { TextDecorations = null };
            h.Click += (_, _) => { SetProcessor(b.Arm9); _ = Show(b.Address); };
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1), ToolTip = $"{b.Address:X8}{(b.Arm9 ? "" : " on the ARM7")}. Stopped here {b.Hits:N0} time{(b.Hits == 1 ? "" : "s")}." };
            row.Children.Add(Cross("Remove", () => { _emu.Debug?.Remove(b); FillStops(); ShowDots(); }));
            row.Children.Add(on);
            row.Children.Add(new TextBlock { Inlines = { h }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            _stops.Children.Add(row);
        }
    }

    void SetProcessor(bool arm9) { _arm9 = arm9; _filling = true; _which.SelectedIndex = arm9 ? 0 : 1; _filling = false; FillRegs(); }

    string _watchesShown = "?";
    int _watchesTurn;

    async void FillWatches(bool always = false)
    {
        int turn = ++_watchesTurn;
        var all = (_emu.Debug?.Watches ?? Array.Empty<WatchPoint>()).Select(w => (W: w, Who: w.Found())).ToList();
        // Only when there's something new, so the list doesn't jump under the mouse.
        string now = string.Join("|", all.Select(x => $"{x.W.Address:X}:{x.W.Stop}:{x.W.Name}:" + string.Join(",", x.Who.Take(8).Select(w => $"{w.At:X}={w.Count}"))));
        if (!always && now == _watchesShown) return;
        _watchesShown = now;
        var blocks = new List<UIElement>();
        foreach (var (w, who) in all)
        {
            var kind = KindOf(w);
            var head = new DockPanel { Margin = new Thickness(0, 4, 0, 1) };
            head.Children.Add(Cross("Stop watching", () => { _emu.Debug?.Remove(w); FillWatches(true); }));
            head.Children.Add(new TextBlock { Text = w.Name.Length > 0 ? w.Name : $"{w.Address:X8}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{w.Address:X8}, {w.Size} byte{(w.Size == 1 ? "" : "s")}", VerticalAlignment = VerticalAlignment.Center });
            blocks.Add(head);
            var stop = new CheckBox { Content = "Stop the game when it changes", IsChecked = w.Stop, Margin = new Thickness(0, 2, 0, 2) };
            stop.Click += (_, _) => w.Stop = stop.IsChecked == true;
            blocks.Add(stop);
            if (who.Count == 0) blocks.Add(Gray("Nothing has changed it yet. Play until the number changes."));
            foreach (var x in who.Take(8))
            {
                var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 1, 0, 1), ToolTip = x.At == 0 ? "The hardware copied something over it" : $"{x.At:X8}. Changed it {x.Count:N0} time{(x.Count == 1 ? "" : "s")}, the last time to {kind.Text(x.Last)}." };
                if (x.At == 0) t.Text = $"copied by the hardware  ×{x.Count:N0}";
                else
                {
                    var h = new Hyperlink(new Run(await NameOf(x.Arm9, x.At))) { TextDecorations = null };
                    h.Click += (_, _) => { SetProcessor(x.Arm9); _ = Show(x.At); };
                    t.Inlines.Add(h);
                    t.Inlines.Add(new Run($"  ×{x.Count:N0}, to {kind.Text(x.Last)}") { Foreground = Theme.Tone(0x808080) });
                }
                blocks.Add(t);
            }
            if (who.Count > 8) blocks.Add(Gray($"… and {who.Count - 8} more places"));
        }
        if (turn != _watchesTurn) return;
        _watches.Children.Clear();
        if (blocks.Count == 0) blocks.Add(Gray("To see what code changes a number, find it in the Memory Finder and pick \"What changes this?\"."));
        foreach (var b in blocks) _watches.Children.Add(b);
    }

    /// <summary>Starts writing down which code changes a place in memory.</summary>
    public void Watch(uint address, int size, string name)
    {
        if (_emu.Debug is not { } d || _emu.Machine is not { } m) { Tell("Start the game first."); return; }
        address = m.Home(address, true);
        if (!d.Watches.Any(w => w.Address == address && w.Size == size)) d.Add(new WatchPoint(address, size) { Name = name });
        _hex.GoTo(address);
        Tell($"Watching {(name.Length > 0 ? name : $"{address:X8}")}. Play until it changes: the code that does it shows up on the right, under Watching.");
        FillWatches(true);
    }

    async void AskStop()
    {
        if (_emu.Debug is not { } d) { Tell("Start the game first."); return; }
        if (InputDialog.Ask(_owner, "Stop at", "An address or the name of a function:", "") is { } s) await StopAt(s);
    }

    public async Task<bool> StopAt(string place)
    {
        if (await Find(place) is not { } a || _emu.Debug is not { } d) return false;
        d.Add(new Breakpoint(_arm9, a));
        FillStops();
        await Show(a);
        return true;
    }

    /// <summary>"Stop the game here" in the Code Viewer.</summary>
    public async void StopAt(bool arm9, uint address)
    {
        if (_emu.Debug is not { } d || _emu.Machine is not { } m) { Tell("Start the game first (F5), then pick \"Stop the game here\" again."); return; }
        SetProcessor(arm9);
        d.Add(new Breakpoint(arm9, address));
        FillStops();
        await Show(address);
        if (m == _emu.Machine) Tell($"The game will stop when it gets to {address:X8}. Play on!");
    }

    void AskWatch()
    {
        if (_emu.Debug == null) { Tell("Start the game first."); return; }
        if (InputDialog.Ask(_owner, "Watch Memory", "Address of the number (like 02000800):", $"{_hex.Picked:X8}") is not { } s) return;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (uint.TryParse(s, NumberStyles.HexNumber, null, out uint a) && a >= 0x01000000) Watch(a, (a & 3) == 0 ? 4 : (a & 1) == 0 ? 2 : 1, "");
        else Tell($"\"{s}\" isn't an address. Addresses look like 02000800.");
    }

    void Tick()
    {
        if (!IsVisible || _emu.Machine == null) return;
        _hex.Refresh();
        if (_emu.Debug?.Watches.Count > 0) FillWatches();
    }

    // ================================================================ for tests

    public string Message => _message.Visibility == Visibility.Visible ? _messageText.Text : "";
    public string PseudoText => _c.Text;
    public string MachineText => _asm.Text;
    public int ArrowLine => _asmDots.Arrow;
    public int PseudoArrow => _cDots.Arrow;
    public int Dots => _asmDots.Dots.Count;
    public int PseudoDots => _cDots.Dots.Count;
    public void ClickDot(bool pseudo, int line) => ToggleAt(pseudo ? _c : _asm, line);
    static string Read(Panel p) => string.Join("\n", p.Children.OfType<FrameworkElement>().Select(ReadOne));
    static string ReadOne(FrameworkElement e) => e switch
    {
        TextBlock t => string.Concat(t.Inlines.Select(Words)),
        Panel p => string.Join(" ", p.Children.OfType<FrameworkElement>().Select(ReadOne)),
        _ => "",
    };
    static string Words(Inline i) => i is Run r ? r.Text : i is Span s ? string.Concat(s.Inlines.Select(Words)) : "";
    public string CallsText => Read(_calls);
    public string StopsText => Read(_stops);
    public string WatchesText => Read(_watches);
    public string RegsText => Read(_regs);
}
