using NitroBlocks.Services;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using Microsoft.Win32;
using NitroBlocks.Dialogs;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;

namespace NitroBlocks.Views;

/// <summary>Read-only code where names have colors, and lines can be marked.</summary>
sealed class CodePane : TextEditor
{
    public CodeText Code { get; private set; } = new();
    readonly MarkedLines _marks;

    public CodePane(string highlighting)
    {
        IsReadOnly = true;
        FontFamily = new FontFamily("Consolas, Courier New");
        FontSize = Services.AppSettings.Current.TextSize;
        Background = Theme.Tone(0xFFFFFF);
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Padding = new Thickness(8, 4, 4, 4);
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        SyntaxHighlighting = HighlightingManager.Instance.GetDefinition(highlighting);
        TextArea.TextView.LineTransformers.Add(new DarkInk());
        TextArea.TextView.LineTransformers.Add(new SpanColors(this));
        TextArea.TextView.BackgroundRenderers.Add(_marks = new MarkedLines());
        TextArea.SelectionCornerRadius = 0;
        SearchPanel.Install(TextArea);
    }

    public void Show(CodeText code, bool keepPlace)
    {
        double y = VerticalOffset, x = HorizontalOffset;
        int caret = CaretOffset;
        Code = code;
        _marks.Lines.Clear();
        Document.Text = code.Text;
        if (keepPlace) { CaretOffset = Math.Min(caret, Document.TextLength); ScrollToVerticalOffset(y); ScrollToHorizontalOffset(x); }
        else { CaretOffset = 0; ScrollToHome(); }
    }

    public uint AddressAt(int line) => line >= 1 && line <= Code.Lines.Count ? Code.Lines[line - 1] : 0;
    public CodeSpan? CaretSpan => Code.SpanAt(CaretOffset) ?? (CaretOffset > 0 ? Code.SpanAt(CaretOffset - 1) : null);

    public int Marked => _marks.Lines.Count;

    public void Mark(Func<uint, bool> which, bool scroll)
    {
        _marks.Lines.Clear();
        for (int i = 0; i < Code.Lines.Count; i++) if (Code.Lines[i] != 0 && which(Code.Lines[i])) _marks.Lines.Add(i + 1);
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        if (scroll && _marks.Lines.Count > 0)
        {
            int first = _marks.Lines.Min();
            double top = TextArea.TextView.GetVisualTopByDocumentLine(first), h = TextArea.TextView.ActualHeight;
            if (top < VerticalOffset + 10 || top > VerticalOffset + h - 40) ScrollToVerticalOffset(Math.Max(0, top - h / 3));
        }
    }

    static readonly Dictionary<SpanKind, uint> Colors = new()
    {
        [SpanKind.Function] = 0x795E26, [SpanKind.Data] = 0x267F99, [SpanKind.Register] = 0xB0267A, [SpanKind.Variable] = 0x001080,
        [SpanKind.Text] = 0xA31515, [SpanKind.Note] = 0x2E8B2E, [SpanKind.Warning] = 0xC06000, [SpanKind.Address] = 0x8A92A0,
    };

    sealed class SpanColors(CodePane pane) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var spans = pane.Code.Spans;
            // Spans are in order, so look for the first one on this line.
            int lo = 0, hi = spans.Count;
            while (lo < hi) { int m = (lo + hi) / 2; if (spans[m].Start + spans[m].Length <= line.Offset) lo = m + 1; else hi = m; }
            for (; lo < spans.Count && spans[lo].Start < line.EndOffset; lo++)
            {
                var s = spans[lo];
                int a = Math.Max(s.Start, line.Offset), b = Math.Min(s.Start + s.Length, line.EndOffset);
                if (a < b) ChangeLinePart(a, b, e =>
                {
                    e.TextRunProperties.SetForegroundBrush(Theme.Tone(Colors[s.Kind]));
                    var t = e.TextRunProperties.Typeface;
                    e.TextRunProperties.SetTypeface(new Typeface(t.FontFamily, s.Kind is SpanKind.Note or SpanKind.Warning ? FontStyles.Italic : FontStyles.Normal, FontWeights.Normal, t.Stretch));
                });
            }
        }
    }

    sealed class MarkedLines : IBackgroundRenderer
    {
        public readonly HashSet<int> Lines = new();
        public KnownLayer Layer => KnownLayer.Background;
        public void Draw(TextView view, DrawingContext dc)
        {
            if (Lines.Count == 0 || !view.VisualLinesValid) return;
            foreach (var l in view.VisualLines)
                if (Lines.Contains(l.FirstDocumentLine.LineNumber))
                    dc.DrawRectangle(Theme.Tone(0xFFF3C4), null, new Rect(0, l.VisualTop - view.ScrollOffset.Y, view.ActualWidth, l.Height));
        }
    }
}

/// <summary>The Code Viewer: a game's functions on the left, their code in the middle, and what they're about on the right.</summary>
public sealed class CodeViewerView : UserControl
{
    sealed record Row(string Name, string Info, uint Address, string Program, bool Mine)
    {
        public string Where => $"{Address:X8}";
        public FontWeight Weight => Mine ? FontWeights.SemiBold : FontWeights.Normal;
    }
    sealed record Place(string Program, uint Address);

    readonly Window _owner;
    readonly NdsRom _rom;
    readonly Dictionary<string, Task<CodeAnalysis>> _read = new();
    public CodeNotes Notes { get; }
    readonly List<CodeProgram.Entry> _programs;
    readonly CancellationTokenSource _closed = new();

    CodeAnalysis? _an;
    ProgramNames? _names;
    string _key = "";
    Place? _place;
    PseudoFunction? _pseudo;
    readonly Stack<Place> _back = new(), _forward = new();
    bool _filling;
    int _turn;

    readonly ComboBox _program = new() { MinWidth = 190, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox _show = new() { Width = 150, Margin = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ItemsSource = new[] { "Both", "Pseudocode", "Machine code" }, SelectedIndex = 0, ToolTip = "Pseudocode is easier to read. Machine code is what's really in the game." };
    readonly TextBox _goto = new() { Width = 150, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Type an address like 02000800, or a name, and press Enter (Ctrl+G)" };
    readonly Button _backButton, _forwardButton, _rename, _noteButton;
    readonly TextBox _search = new() { Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(6, 4, 6, 6), ToolTip = "Find by name, address, or what it uses (like \"buttons\")" };
    readonly ListView _list = new() { BorderThickness = new Thickness(0) };
    readonly RadioButton[] _kinds;
    readonly TextBlock _count = new() { Foreground = Theme.Tone(0x808080), Margin = new Thickness(8, 4, 8, 4), FontSize = 11 };
    readonly CodePane _c = new("C++"), _asm = new("ARM Assembly");
    readonly Grid _center = new();
    readonly GridSplitter _split = new() { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC) };
    readonly StackPanel _info = new() { Margin = new Thickness(12, 10, 12, 12) };
    readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(5), ToolTip = "Write anything that helps you remember. It's saved by itself." };
    readonly TextBlock _busyText = new() { FontSize = 15, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30) };
    readonly Border _busy;
    readonly TextBlock _messageText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _message;
    readonly Button _readAgain = new() { Content = "Read again", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse, MaxWidth = 440 };

    public event Action? StatusChanged;
    /// <summary>"Stop the game here": which processor, and where.</summary>
    public event Action<bool, uint>? StopRequested;
    /// <summary>Make a mod block for a place in the code: which block, the program, the address, and whether it's Thumb code.</summary>
    public event Action<string, string, uint, bool>? ModRequested;
    public string Status => _an == null ? "Code viewer" : $"Code viewer: {_an.Program.Title}";
    public string StatusCount => _an == null ? "" : $"functions : {_an.Functions.Count:N0}    texts : {_an.Texts.Count:N0}";
    public string StatusPlace => _place == null ? "" : $"{_place.Address:X8}";

    public CodeViewerView(Window owner, NdsRom rom, CodeNotes? notes = null)
    {
        _owner = owner;
        _rom = rom;
        Notes = notes ?? CodeNotes.For(rom);
        _programs = CodeProgram.List(rom);

        Button Tool(string text, string tip, Action act)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 5, 0) };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => act();
            return b;
        }
        Button Icon(string glyph, string tip, Action act) { var b = Tool("", tip, act); b.Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets") }; return b; }

        // ---- top bar
        foreach (var p in _programs) _program.Items.Add(p.Title);
        _program.SelectionChanged += (_, _) => { if (!_filling && _program.SelectedIndex >= 0) Go(new Place(_programs[_program.SelectedIndex].Key, 0)); };
        _program.ToolTip = "DS games have one program for each of the two processors. Big games also load extra parts, called overlays, when they're needed.";
        _backButton = Icon("", "Back (Backspace)", Back);
        _forwardButton = Icon("", "Forward", Forward);
        _rename = Tool("Rename…", "Give the picked name your own name (F2)", Rename);
        _noteButton = Tool("Note…", "Write a note at this line (;)", LineNote);
        _goto.KeyDown += (_, e) => { if (e.Key == Key.Enter) { GoTo(_goto.Text); e.Handled = true; } };
        _show.SelectionChanged += (_, _) => Arrange();
        var bar = new WrapPanel
        {
            Margin = new Thickness(6, 5, 6, 3),
            Children =
            {
                _program, _backButton, _forwardButton, new TextBlock { Text = "Go to", Margin = new Thickness(6, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }, _goto, _show,
                _rename, _noteButton, Tool("Export names…", "Save your names and notes to a file you can share. It has no code from the game in it.", Export), Tool("Import names…", "Add names and notes someone else shared", Import),
            },
        };
        foreach (FrameworkElement e in bar.Children) e.Margin = new Thickness(e.Margin.Left, 0, e.Margin.Right, 3);
        var top = new Border { Background = Theme.Tone(0xF3F4F7), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };

        // ---- message bar
        _readAgain.Click += (_, _) => ReadAgain();
        DockPanel.SetDock(_readAgain, Dock.Right);
        _message = new Border { Visibility = Visibility.Collapsed, Background = Theme.Tone(0xFFF7E0), BorderBrush = Theme.Tone(0xF0D890), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 5, 8, 5), Child = new DockPanel { Children = { _readAgain, _messageText } } };

        // ---- list
        var kinds = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(6, 6, 6, 0) };
        _kinds = new[] { ("Functions", "Pieces of code that do one job each"), ("Texts", "Words and sentences inside the program"), ("My names", "Everything you've named or written a note about") }.Select((k, i) =>
        {
            var r = new RadioButton { Content = k.Item1, ToolTip = k.Item2, IsChecked = i == 0, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(3) };
            r.SetResourceReference(StyleProperty, typeof(System.Windows.Controls.Primitives.ToggleButton));
            r.Checked += (_, _) => FillList();
            kinds.Children.Add(r);
            return r;
        }).ToArray();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        wait.Tick += (_, _) => { wait.Stop(); FillList(); };
        _search.TextChanged += (_, _) => { wait.Stop(); wait.Start(); };
        _list.ItemTemplate = RowTemplate();
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        _list.SelectionChanged += (_, _) => { if (!_filling && _list.SelectedItem is Row r) Go(new Place(r.Program, r.Address)); };
        var left = new DockPanel { Background = Theme.Tone(0xF9F9FB) };
        DockPanel.SetDock(kinds, Dock.Top); DockPanel.SetDock(_search, Dock.Top); DockPanel.SetDock(_count, Dock.Bottom);
        left.Children.Add(kinds); left.Children.Add(_search); left.Children.Add(_count); left.Children.Add(_list);

        // ---- code
        foreach (var pane in new[] { _c, _asm })
        {
            pane.TextArea.MouseDoubleClick += (_, e) => { if (Follow(pane)) e.Handled = true; };
            pane.TextArea.Caret.PositionChanged += (_, _) => { if (pane.TextArea.IsKeyboardFocusWithin) Sync(pane); };
            pane.PreviewMouseLeftButtonUp += (_, _) => { if (pane.SelectionLength == 0) { if (Keyboard.Modifiers == ModifierKeys.Control) Follow(pane); else Sync(pane); } };
            pane.TextArea.PreviewKeyDown += (_, e) => PaneKey(pane, e);
            pane.TextArea.PreviewTextInput += (_, e) => { if (e.Text == ";") { LineNote(); e.Handled = true; } };
            pane.MouseHover += (_, e) => Hover(pane, e);
            pane.MouseHoverStopped += (_, _) => _tip.IsOpen = false;
            pane.TextArea.TextView.ScrollOffsetChanged += (_, _) => _tip.IsOpen = false;
            pane.PreviewMouseRightButtonDown += (_, e) => { if (pane.GetPositionFromPoint(e.GetPosition(pane)) is { } at) { _last = pane; pane.CaretOffset = pane.Document.GetOffset(at.Location); } };
            var menu = new ContextMenu();
            void Item(string text, string key, Action act) { var m = new MenuItem { Header = text, InputGestureText = key }; m.Click += (_, _) => act(); menu.Items.Add(m); }
            Item("Open", "Enter", () => Follow(pane));
            Item("Rename…", "F2", Rename);
            Item("Note at this line…", ";", LineNote);
            menu.Items.Add(new Separator());
            Item("Stop the game here", "", () => { if (_an != null && AddressHere(pane) is { } a) StopRequested?.Invoke(_an.Program.Arm9, a); });
            var mods = new MenuItem { Header = "Make a mod block" };
            void Mod(string text, string kind, bool start)
            {
                var m = new MenuItem { Header = text };
                m.Click += (_, _) => MakeMod(kind, start ? (AddressHere(pane) is { } x ? _an?.FunctionWith(x)?.Address : null) : AddressHere(pane));
                mods.Items.Add(m);
            }
            Mod("When the game runs this line…", "modcode", false);
            Mod("When the game runs this function…", "modcode", true);
            Mod("Make this function always give back a number…", "patchreturn", true);
            Mod("Turn off this instruction", "patchskip", false);
            menu.Items.Add(mods);
            menu.Items.Add(new Separator());
            Item("Copy", "Ctrl+C", () => pane.Copy());
            Item("Copy address", "", () => { if (AddressHere(pane) is { } a) try { Clipboard.SetText($"{a:X8}"); } catch (System.Runtime.InteropServices.COMException) { } });
            pane.ContextMenu = menu;
        }
        _last = _c;
        _split.ResizeDirection = GridResizeDirection.Rows;
        _center.Children.Add(_c); _center.Children.Add(_split); _center.Children.Add(_asm);
        _busy = new Border { Background = Theme.Tone(0xFFFFFF), Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _busyText, new ProgressBar { IsIndeterminate = true, Width = 260, Height = 6 } } } };

        _note.LostKeyboardFocus += (_, _) => KeepNote();

        // ---- everything together
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(225), MinWidth = 120 });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(220), MinWidth = 100 });
        void Put(UIElement e, int col, int span = 1) { Grid.SetColumn(e, col); Grid.SetColumnSpan(e, span); grid.Children.Add(e); }
        static GridSplitter Bar() => new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Background = Theme.Tone(0xE1E4EC) };
        Put(left, 0); Put(Bar(), 1); Put(_center, 2); Put(Bar(), 3);
        Put(new ScrollViewer { Background = Theme.Tone(0xF9F9FB), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _info }, 4);
        Put(_busy, 0, 5);
        Panes.Remember(grid, "code");
        Panes.Remember(_center, "code rows", rows: true);
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(_message, Dock.Top);
        Content = new DockPanel { Children = { top, _message, grid } };
        Arrange();

        Notes.Changed += NamesChanged;
        _rom.Changed += RomChanged;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control) { FocusGoTo(); e.Handled = true; }
            else if (e.Key == Key.F2) { Rename(); e.Handled = true; }
            else if (e.Key == Key.BrowserBack || (e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)) { Back(); e.Handled = true; }
            else if (e.Key == Key.BrowserForward || (e.SystemKey == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)) { Forward(); e.Handled = true; }
        };
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) { Back(); e.Handled = true; } else if (e.ChangedButton == MouseButton.XButton2) { Forward(); e.Handled = true; } };
    }

    public void Close()
    {
        KeepNote();
        _closed.Cancel();
        _tip.IsOpen = false;
        Notes.Changed -= NamesChanged;
        _rom.Changed -= RomChanged;
    }

    public void FocusGoTo() { _goto.Focus(); _goto.SelectAll(); }
    public void FocusCode() => (_show.SelectedIndex == 2 ? _asm : _c).TextArea.Focus();
    public void Zoom(double by) { foreach (var p in new[] { _c, _asm }) p.FontSize = by == 0 ? Services.AppSettings.Current.TextSize : Math.Clamp(p.FontSize * by, 7, 40); }

    static DataTemplate RowTemplate()
    {
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        name.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding("Weight"));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Name"));
        var where = new FrameworkElementFactory(typeof(TextBlock));
        where.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Where"));
        where.SetValue(TextBlock.ForegroundProperty, Theme.Tone(0x808080));
        where.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
        where.SetValue(TextBlock.FontSizeProperty, 11.0);
        where.SetValue(DockPanel.DockProperty, Dock.Left);
        where.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        var info = new FrameworkElementFactory(typeof(TextBlock));
        info.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Info"));
        info.SetValue(TextBlock.ForegroundProperty, Theme.Tone(0x808080));
        info.SetValue(TextBlock.FontSizeProperty, 11.0);
        info.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var second = new FrameworkElementFactory(typeof(DockPanel));
        second.AppendChild(where); second.AppendChild(info);
        var all = new FrameworkElementFactory(typeof(StackPanel));
        all.SetValue(MarginProperty, new Thickness(2, 2, 2, 2));
        all.AppendChild(name); all.AppendChild(second);
        return new DataTemplate { VisualTree = all };
    }

    void Arrange()
    {
        int s = _show.SelectedIndex;
        bool data = _place != null && _pseudo == null && _place.Address != 0;
        bool c = s != 2 && !data, asm = s != 1 || data;
        _center.RowDefinitions.Clear();
        _center.RowDefinitions.Add(new() { Height = c ? new GridLength(Panes.Get("code rows", 0, 1.2), GridUnitType.Star) : new GridLength(0) });
        _center.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _center.RowDefinitions.Add(new() { Height = asm ? new GridLength(1, GridUnitType.Star) : new GridLength(0) });
        Grid.SetRow(_split, 1); Grid.SetRow(_asm, 2);
        _c.Visibility = c ? Visibility.Visible : Visibility.Collapsed;
        _asm.Visibility = asm ? Visibility.Visible : Visibility.Collapsed;
        _split.Visibility = c && asm ? Visibility.Visible : Visibility.Collapsed;
    }

    void Tell(string? text, bool again = false)
    {
        _messageText.Text = text ?? "";
        _readAgain.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
        _message.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ================================================================ reading programs

    Task<CodeAnalysis> Read(string key)
    {
        if (_read.TryGetValue(key, out var t)) return t;
        var parent = key is "arm9" or "arm7" ? null : Read(key.StartsWith("ov9") ? "arm9" : "arm7");
        var cancel = _closed.Token;
        var lastSaid = DateTime.MinValue;
        void Say(string s)
        {
            if ((DateTime.Now - lastSaid).TotalMilliseconds < 120) return;
            lastSaid = DateTime.Now;
            Dispatcher.BeginInvoke(() => _busyText.Text = s);
        }
        return _read[key] = Task.Run(async () =>
        {
            var up = parent != null ? await parent : null;
            return CodeAnalysis.Run(CodeProgram.Load(_rom, key, _ => up!.Program), up, Say, cancel);
        }, cancel);
    }

    void RomChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { if (!_closed.IsCancellationRequested) Tell("The game's files have changed since the code was read.", true); });

    void ReadAgain()
    {
        _read.Clear();
        _an = null;
        _key = "";
        Tell(null);
        _ = Open(_place ?? new Place("arm9", 0));
    }

    // ================================================================ moving around

    void Go(Place p)
    {
        if (p == _place) return;
        if (_place != null) _back.Push(_place);
        _forward.Clear();
        _ = Open(p);
    }

    void Back() { if (_back.Count > 0) { if (_place != null) _forward.Push(_place); _ = Open(_back.Pop()); } }
    void Forward() { if (_forward.Count > 0) { if (_place != null) _back.Push(_place); _ = Open(_forward.Pop()); } }

    /// <summary>Shows a program, and a place in it. Address 0: where the program starts.</summary>
    public async Task Open(string program, uint address = 0)
    {
        if (_place != null) _back.Push(_place);
        _forward.Clear();
        await Open(new Place(program, address));
    }

    async Task Open(Place p)
    {
        KeepNote();
        int turn = ++_turn;
        try
        {
            if (_key != p.Program || _an == null)
            {
                _busyText.Text = "Reading the game's code…";
                _busy.Visibility = Visibility.Visible;
                var an = await Read(p.Program);
                if (turn != _turn || _closed.IsCancellationRequested) return;
                _an = an;
                _key = p.Program;
                _names = new ProgramNames(an, Notes);
                _filling = true;
                _program.SelectedIndex = _programs.FindIndex(x => x.Key == p.Program);
                _filling = false;
                if (an.Program.Problem is { } bad) Tell(bad);
                FillList();
            }
            if (p.Address == 0)
            {
                uint first = _an.Program.Entries.Select(e => e & ~1u).FirstOrDefault(_an.IsFunction);
                p = p with { Address = first != 0 ? first : _an.Functions.Count > 0 ? _an.Functions.First().Key : _an.Program.Segments[0].Address };
            }
            _place = p;
            _pseudo = null;
            if (_an.Functions.TryGetValue(p.Address, out var f))
            {
                var a = _an;
                _pseudo = await Task.Run(() => new Decompiler(a.Program, a).Run(f.Address, f.Thumb));
                if (turn != _turn || _closed.IsCancellationRequested) return;
            }
            Arrange();
            Write(false);
            SelectRow();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            if (turn != _turn) return;
            _read.Remove(p.Program);
            Tell("This code couldn't be read: " + ex.Message);
        }
        _busy.Visibility = Visibility.Collapsed;
        _backButton.IsEnabled = _back.Count > 0;
        _forwardButton.IsEnabled = _forward.Count > 0;
        StatusChanged?.Invoke();
    }

    /// <summary>Writes the code of the picked place again, for example after a name changed.</summary>
    void Write(bool keepPlace)
    {
        if (_an == null || _names == null || _place == null) return;
        if (_pseudo != null && _an.Functions.TryGetValue(_place.Address, out var f))
        {
            _c.Show(new PseudoWriter(_names, _pseudo).Write(), keepPlace);
            _asm.Show(CodeListing.Function(_an, f, _names), keepPlace);
        }
        else
        {
            _c.Show(new CodeText(), false);
            _asm.Show(CodeListing.Data(_an, _place.Address, _names), keepPlace);
        }
        ShowInfo();
    }

    /// <summary>Opens the function or data at an address, in whichever program it belongs to.</summary>
    bool Visit(uint a)
    {
        if (_an == null || _names == null) return false;
        for (var x = _an; x != null; x = x.Parent)
        {
            if (!x.Program.Owns(a) && !(x.Parent == null && x.Program.SegmentAt(a) == null)) continue;
            if (x.FunctionWith(a) is { } f && x.KindAt(a) is 1 or 2 && x.Functions.ContainsKey(x.FunctionWith(a)!.Address))
            {
                uint start = x.FunctionWith(a)!.Address;
                Go(new Place(x.Program.Key, start));
                if (a != start) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Mark(a));
            }
            else Go(new Place(x.Program.Key, a));
            return true;
        }
        return false;
    }

    public bool GoTo(string text)
    {
        text = text.Trim();
        if (_an == null || text.Length == 0) return false;
        Tell(null);
        uint? at = null;
        foreach (var (k, v) in Notes.All.Names) if (v.Equals(text, StringComparison.OrdinalIgnoreCase) && CodeNotes.Parse(k) is { } p) { Go(new Place(p.Program, p.Address)); return true; }
        for (var x = _an; x != null && at == null; x = x.Parent) foreach (var f in x.Functions.Values) if (string.Equals(f.AutoName, text, StringComparison.OrdinalIgnoreCase)) { at = f.Address; break; }
        var number = text.Replace("sub_", "").Replace("data_", "").Replace("loc_", "");
        if (number.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) number = number[2..];
        if (at == null && uint.TryParse(number, System.Globalization.NumberStyles.HexNumber, null, out uint n) && n >= 0x01000000) at = n;
        if (at == null && RegisterAddress(text) is { } reg) at = reg;
        if (at == null) { Tell($"\"{text}\" isn't an address or a name in this program. Addresses look like 02000800."); return false; }
        Tell(null);
        return Visit(at.Value);
    }

    uint? RegisterAddress(string name)
    {
        for (uint a = 0x04000000; a < 0x04001100; a += 2) if (HardwareRegisters.Find(a, _an!.Program.Arm9) is { } r && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return a;
        return null;
    }

    // ================================================================ the code panes

    CodePane _last;

    internal void MakeMod(string kind, uint? address)
    {
        if (_an == null || address is not { } a) return;
        if (_an.FunctionWith(a) is not { } f) { MessageBox.Show(Window.GetWindow(this)!, "This isn't a line of code. Pick a line inside a function.", "Make a mod block"); return; }
        ModRequested?.Invoke(kind, _an.Program.Key, a, f.Thumb);
    }

    uint? AddressHere(CodePane p) => p.AddressAt(p.TextArea.Caret.Line) is var a and not 0 ? a : _place?.Address;

    void PaneKey(CodePane pane, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Follow(pane); e.Handled = true; }
        else if (e.Key is Key.Back && Keyboard.Modifiers == ModifierKeys.None) { Back(); e.Handled = true; }
    }

    bool Follow(CodePane pane)
    {
        if (pane.CaretSpan is not { } s) return false;
        if (s.Kind is SpanKind.Function or SpanKind.Data or SpanKind.Text or SpanKind.Register) { if (s.Address == _place?.Address) return false; return Visit(s.Address); }
        if (s.Kind == SpanKind.Address && _pseudo != null && s.Address != pane.AddressAt(pane.TextArea.Caret.Line)) { Mark(s.Address); return true; }
        return false;
    }

    /// <summary>Marks an instruction in both panes.</summary>
    void Mark(uint a)
    {
        _asm.Mark(x => x == a, true);
        if (_c.Code.Covering(a) is { } c) _c.Mark(x => x == c, true);
    }

    /// <summary>Clicking a line marks the lines that do the same work in the other pane.</summary>
    void Sync(CodePane pane)
    {
        _last = pane;
        uint a = pane.AddressAt(pane.TextArea.Caret.Line);
        if (_pseudo == null || a == 0) { _c.Mark(_ => false, false); _asm.Mark(_ => false, false); return; }
        if (pane == _c)
        {
            _c.Mark(x => x == a, false);
            _asm.Mark(x => _c.Code.Covering(x) == a, true);
        }
        else
        {
            _asm.Mark(x => x == a, false);
            uint? c = _c.Code.Covering(a);
            _c.Mark(x => x == c, true);
        }
        StatusChanged?.Invoke();
    }

    void Hover(CodePane pane, MouseEventArgs e)
    {
        if (pane.GetPositionFromPoint(e.GetPosition(pane)) is not { } at || pane.Code.SpanAt(pane.Document.GetOffset(at.Location)) is not { } s || Explain(s) is not { } text) return;
        _tip.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        _tip.PlacementTarget = pane;
        _tip.IsOpen = true;
    }

    string? Explain(CodeSpan s)
    {
        if (_an == null || _names == null) return null;
        switch (s.Kind)
        {
            case SpanKind.Function:
            {
                if (_an.FunctionAt(s.Address) is not { } f) return $"Code at {s.Address:X8}, outside this program. It may be in an overlay.";
                string about = _an.About(f);
                return $"{_names.FunctionName(s.Address)}\n{f.Instructions:N0} instructions, called from {f.Callers.Count:N0} place{(f.Callers.Count == 1 ? "" : "s")}" + (about.Length > 0 ? $"\nUses: {about}" : "") + (_names.Note(s.Address) is { } n ? "\n\n" + n : "") + (s.Address != _place?.Address ? "\n\nDouble-click to open it" : "");
            }
            case SpanKind.Register:
                return HardwareRegisters.Find(s.Address, _names.Arm9) is { } r ? $"{r.Name}  ({s.Address:X8})\n{r.About}" : null;
            case SpanKind.Data:
                return $"{s.Name}\n{char.ToUpper((HardwareRegisters.Region(s.Address) ?? "memory")[0])}{(HardwareRegisters.Region(s.Address) ?? "memory")[1..]} at {s.Address:X8}" + (_names.Note(s.Address) is { } m ? "\n\n" + m : "") + "\n\nDouble-click to see it, F2 to name it";
            case SpanKind.Text: return _names.TextAt(s.Address);
            case SpanKind.Variable:
                if (s.Name == null) return null;
                if (s.Name.StartsWith("arg")) return "Something this function is given when it's called.\nPress F2 to name it";
                if (s.Name.StartsWith("flag_")) return "A yes/no left over from the last comparison.\nPress F2 to name it";
                if (s.Name.StartsWith("old_") || s.Name == "return_address") return "A value that was already there before this function started.\nPress F2 to name it";
                return "A value this function keeps for a while.\nPress F2 to name it";
            default: return null;
        }
    }

    // ================================================================ names and notes

    void NamesChanged()
    {
        Write(true);
        FillList();
        if (Notes.Problem is { } p) Tell("Your names couldn't be saved: " + p);
    }

    void Rename()
    {
        if (_names == null || _place == null) return;
        var span = _last.CaretSpan;
        if (span is { Kind: SpanKind.Variable, Name: { } variable })
        {
            string now = _names.VariableName(_place.Address, variable) ?? variable;
            if (AskName("Rename Variable", $"New name for {now} (empty: back to {variable}):", now) is not { } to) return;
            if (to == variable) to = "";
            var taken = _c.Code.Spans.Where(s => s.Kind == SpanKind.Variable && s.Name != variable).Select(s => _names.VariableName(_place.Address, s.Name!) ?? s.Name);
            if (to.Length > 0 && taken.Contains(to)) { Tell($"This function already has something called {to}."); return; }
            Tell(null);
            Notes.SetVariable(_names.KeyOf(_place.Address), _place.Address, variable, to);
            return;
        }
        uint at = span is { Kind: SpanKind.Function or SpanKind.Data or SpanKind.Text } ? span.Address : _place.Address;
        if (span?.Kind == SpanKind.Register) { Tell($"{span.Name} is part of the DS itself, so it keeps its name."); return; }
        bool code = _an!.IsFunction(at);
        string old = _names.Mine(at) ?? "", shown = code ? _names.FunctionName(at) : old.Length > 0 ? old : $"data_{at:X8}";
        if (AskName(code ? "Rename Function" : "Rename Data", $"New name for {shown} (empty: back to its first name):", shown) is not { } name) return;
        RenameTo(at, name);
    }

    /// <summary>Gives a place a name. Returns false, with a message, if it can't have that one.</summary>
    public bool RenameTo(uint at, string name)
    {
        if (_names == null || _an == null) return false;
        if (name == (_an.FunctionAt(at)?.AutoName ?? $"sub_{at:X8}") || name == $"data_{at:X8}") name = "";
        string key = _names.KeyOf(at);
        if (name.Length > 0)
        {
            if (Notes.All.Names.Any(n => n.Value == name && CodeNotes.Parse(n.Key) is { } p && (p.Program, p.Address) != (key, at)) || HardwareRegisters.Find(name) != null || _an.Functions.Values.Any(f => f.AutoName == name && f.Address != at))
            {
                Tell($"Something else is already called {name}. Names have to be different, so you can find them.");
                return false;
            }
        }
        Tell(null);
        Notes.SetName(key, at, name);
        return true;
    }

    string? AskName(string title, string prompt, string initial)
    {
        var s = InputDialog.Ask(_owner, title, prompt, initial);
        if (s == null) return null;
        s = CodeNotes.Tidy(s);
        if (s.Length > 60) s = s[..60];
        if (s.Length > 0 && !CodeNotes.IsName(s)) { Tell($"\"{s}\" means something in code already, so it can't be a name."); return null; }
        return s;
    }

    void LineNote()
    {
        if (_names == null || _place == null) return;
        uint at = _pseudo != null && AddressHere(_last) is { } a ? a : _place.Address;
        if (at == _place.Address) { _note.Focus(); _note.SelectAll(); return; }
        if (InputDialog.Ask(_owner, "Note", "Note at this line (empty: no note):", _names.Note(at)?.Replace("\n", " ") ?? "") is { } text) Notes.SetNote(_names.KeyOf(at), at, text);
    }

    uint _noteAt;
    string _noteKey = "";

    void KeepNote()
    {
        if (_noteAt == 0) return;
        Notes.SetNote(_noteKey, _noteAt, _note.Text);
    }

    void Export()
    {
        KeepNote();
        if (Notes.All.Names.Count + Notes.All.Notes.Count + Notes.All.Variables.Count == 0) { Tell("You haven't named anything in this game yet."); return; }
        var d = new SaveFileDialog { Filter = "Names and notes (*.nbnotes)|*.nbnotes", FileName = string.Concat(Notes.All.Title.Split(Path.GetInvalidFileNameChars())) + ".nbnotes" };
        if (d.ShowDialog(_owner) != true) return;
        try { File.WriteAllText(d.FileName, Notes.Export()); Tell(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Tell("Couldn't save the file: " + ex.Message); }
    }

    void Import()
    {
        var d = new OpenFileDialog { Filter = "Names and notes (*.nbnotes)|*.nbnotes|All files (*.*)|*.*" };
        if (d.ShowDialog(_owner) != true) return;
        KeepNote();
        try
        {
            var (added, kept, other) = Notes.Import(File.ReadAllText(d.FileName));
            Tell($"Added {added:N0} names and notes." + (kept > 0 ? $" {kept:N0} of yours were different, so yours stayed." : "") + (other ? " Careful: this file was made for a different game or version, so names may be in the wrong places." : ""));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Tell(ex.Message); }
    }

    // ================================================================ list and info

    void FillList()
    {
        if (_an == null || _names == null) return;
        string q = _search.Text.Trim();
        IEnumerable<Row> rows;
        if (_kinds[1].IsChecked == true)
            rows = _an.Texts.Select(t => new Row(PseudoWriter.Quote(t.Value), _an.DataUses.TryGetValue(t.Key, out var u) ? $"used in {u.Count:N0} place{(u.Count == 1 ? "" : "s")}" : "", t.Key, _key, false));
        else if (_kinds[2].IsChecked == true)
        {
            var titles = _programs.ToDictionary(p => p.Key, p => p.Title);
            rows = Notes.All.Names.Keys.Concat(Notes.All.Notes.Keys).Distinct().Select(k => (Key: k, At: CodeNotes.Parse(k))).Where(k => k.At != null && titles.ContainsKey(k.At.Value.Program)).OrderBy(k => k.At!.Value.Program).ThenBy(k => k.At!.Value.Address).Select(k =>
            {
                var (program, a) = k.At!.Value;
                Notes.All.Notes.TryGetValue(k.Key, out var note);
                return new Row(Notes.All.Names.TryGetValue(k.Key, out var n) ? n : program == _key ? _names.FunctionName(a) : $"{a:X8}", note?.Split('\n')[0] ?? titles[program], a, program, n != null);
            });
        }
        else rows = _an.Functions.Values.Select(f => new Row(_names.FunctionName(f.Address), _an.About(f), f.Address, _key, _names.Mine(f.Address) != null));
        var list = rows.Where(r => q.Length == 0 || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Info.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Where.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _filling = true;
        _list.ItemsSource = list;
        _filling = false;
        _count.Text = _kinds[2].IsChecked == true && list.Count == 0 && q.Length == 0 ? "Press F2 on any name in the code to give it your own name." : $"{list.Count:N0} {(_kinds[1].IsChecked == true ? "texts" : _kinds[2].IsChecked == true ? "names and notes" : "functions")}";
        SelectRow();
    }

    void SelectRow()
    {
        if (_place == null || _list.ItemsSource is not List<Row> rows) return;
        _filling = true;
        var row = rows.FirstOrDefault(r => r.Address == _place.Address && r.Program == _place.Program);
        _list.SelectedItem = row;
        if (row != null) _list.ScrollIntoView(row);
        _filling = false;
    }

    void ShowInfo()
    {
        _info.Children.Clear();
        if (_an == null || _names == null || _place == null) return;
        uint at = _place.Address;
        void Head(string t) => _info.Children.Add(new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Foreground = Theme.Tone(0x60667A), Margin = new Thickness(0, 12, 0, 3) });
        void Say(string t) => _info.Children.Add(new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap });
        void Links(string title, IEnumerable<(string Text, uint To)> links, string none)
        {
            var l = links.DistinctBy(x => x.Text).ToList();
            Head(l.Count > 0 ? $"{title} ({l.Count:N0})" : title);
            if (l.Count == 0) { Say(none); return; }
            foreach (var (text, to) in l.Take(60))
            {
                var h = new Hyperlink(new Run(text)) { TextDecorations = null };
                h.Click += (_, _) => Visit(to);
                _info.Children.Add(new TextBlock { Inlines = { h }, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text, Margin = new Thickness(0, 1, 0, 1) });
            }
            if (l.Count > 60) Say($"… and {l.Count - 60:N0} more");
        }
        string FromSite(uint site) => _an.FunctionWith(site) is { } w ? _names.FunctionName(w.Address) : $"{site:X8}";

        bool isCode = _an.Functions.TryGetValue(at, out var f);
        var register = HardwareRegisters.Find(at, _names.Arm9);
        string title = isCode ? _names.FunctionName(at) : _names.TextAt(at) is { } tx ? PseudoWriter.Quote(tx) : _names.DataName(at) ?? $"{at:X8}";
        _info.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        _info.Children.Add(new TextBlock { Text = $"{at:X8}" + (isCode ? f!.Thumb ? "  ·  Thumb code" : "  ·  ARM code" : ""), Foreground = Theme.Tone(0x808080), FontFamily = new FontFamily("Consolas"), FontSize = 11, Margin = new Thickness(0, 1, 0, 0) });

        Head("My note");
        _noteAt = at;
        _noteKey = _names.KeyOf(at);
        _note.Text = _names.Note(at) ?? "";
        (_note.Parent as Panel)?.Children.Remove(_note);
        _info.Children.Add(_note);

        if (isCode)
        {
            string about = _an.About(f!);
            Head("Uses");
            Say(about.Length > 0 ? char.ToUpper(about[0]) + about[1..] : "Nothing special: it only works with memory and numbers.");
            Links("Called by", f!.Callers.Select(c => (FromSite(c), c)), "Nothing calls it directly. The game may reach it through a table.");
            Links("Calls", f.Calls.Select(c => (_names.FunctionName(c.Target), c.Target)), "No other functions.");
            var texts = f.Data.Where(d => _names.TextAt(d.Data) != null).Select(d => (PseudoWriter.Quote(_names.TextAt(d.Data)!), d.Data)).ToList();
            if (texts.Count > 0) Links("Texts", texts, "");
            return;
        }
        Head("What is this?");
        if (register != null) Say(register.About);
        else if (_names.TextAt(at) != null) Say("Text inside the program.");
        else if (_an.Program.SegmentAt(at) != null) Say("Data inside the program: numbers, tables or pictures the code uses.");
        else
        {
            string region = HardwareRegisters.Region(at) ?? "memory";
            Say($"It's {(region.StartsWith("a ") || region.StartsWith("the ") ? "" : "in ")}{region}. Nothing is stored here in the game file; it's filled in while the game runs.");
            var overlays = _rom.Overlays.Where(o => o.Arm9 == _names.Arm9 && at >= o.RamAddress && at < o.RamAddress + o.RamSize).ToList();
            if (overlays.Count > 0)
            {
                Head("Overlays loaded here");
                foreach (var o in overlays.Take(40))
                {
                    string key = $"ov{(o.Arm9 ? 9 : 7)}_{o.OverlayId}";
                    var h = new Hyperlink(new Run($"Overlay {o.OverlayId}")) { TextDecorations = null };
                    h.Click += (_, _) => Go(new Place(key, at));
                    _info.Children.Add(new TextBlock { Inlines = { h } });
                }
            }
        }
        Links("Used by", (_an.DataUses.TryGetValue(at, out var uses) ? uses : new List<uint>()).Select(s => (FromSite(s), s)), "No code was found that uses it directly.");
    }

    // For tests.
    public string PseudoText => _c.Text;
    public string MachineText => _asm.Text;
    public int Marked => _asm.Marked;
    public int Rows => _list.Items.Count;
    public uint At => _place?.Address ?? 0;
    public string Message => _message.Visibility == Visibility.Visible ? _messageText.Text : "";
    public bool Busy => _busy.Visibility == Visibility.Visible;
    public void Search(string text, int kind) { _search.Text = text; _kinds[kind].IsChecked = true; FillList(); }
    public void ClickLine(string containing)
    {
        int i = _c.Text.IndexOf(containing, StringComparison.Ordinal);
        if (i < 0) return;
        _c.CaretOffset = i;
        Sync(_c);
    }
}
