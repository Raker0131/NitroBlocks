using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NitroBlocks.Controls;

/// <summary>
/// A fast, virtualized hex editor: offset column, 16 bytes per row, decoded-text column.
/// Edits overwrite bytes in place (file size never changes), with undo/redo.
/// </summary>
public sealed class HexView : FrameworkElement
{
    public const int BytesPerRow = 16;
    const int HexStartCol = 10;
    const int HexChars = 48;      // width of the hex block in characters
    const int AsciiCol = 61;
    const int TotalCols = 78;
    const double Pad = 6;
    const string HexDigits = "0123456789ABCDEF";


    static Brush HeaderBg => Theme.Tone(0xECECEC);
    static Brush HeaderFg => Theme.Tone(0x3060A0);
    static Brush OffsetBg => Theme.Tone(0xF3F3F6);
    static Brush OffsetFg => Theme.Tone(0x8080A0);
    static Brush HexFg => Theme.Tone(0x1E1E1E);
    static Brush ZeroFg => Theme.Tone(0xB0B0B0);
    static Brush ChangedFg => Theme.Tone(0xE03030);
    static Brush AsciiFg => Theme.Tone(0x404040);
    static Brush DotFg => Theme.Tone(0xB8B8B8);
    static Brush SelBg => Theme.Tone(0xCCE0FF);
    static Brush CaretBg => Theme.Tone(0xFFC860);
    static Brush StripeBg => Theme.Tone(0xFAFAFA);
    static Pen SepPen => Theme.Line(0xD8D8D8);
    static Pen CaretPen => Theme.Line(0xFF9000);


    public readonly record struct ByteEdit(long Offset, byte Old, byte New);

    byte[] _data = Array.Empty<byte>();
    readonly Dictionary<long, byte> _originals = new();
    readonly Stack<ByteEdit[]> _undo = new();
    readonly Stack<ByteEdit[]> _redo = new();
    int _savedUndoDepth;
    bool _savedStateLost;

    long _topRow, _caret, _anchor = -1, _dragStart = -1;
    int _nibble;
    bool _inAscii, _dragging;

    double _fontSize = 13, _charW = 7, _lineH = 16, _textDy, _pixelsPerDip = 1;
    readonly Typeface _typeface = new(new FontFamily("Consolas, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public event EventHandler? CaretMoved;
    public event EventHandler? DataChanged;
    public event EventHandler? ScrollChanged;

    public HexView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        ClipToBounds = true;

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => Copy(), (_, e) => e.CanExecute = _data.Length > 0));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, _) => Paste(), (_, e) => e.CanExecute = _data.Length > 0 && Clipboard.ContainsText()));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, _) => SelectAll(), (_, e) => e.CanExecute = _data.Length > 0));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (_, _) => Undo(), (_, e) => e.CanExecute = _undo.Count > 0));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, (_, _) => Redo(), (_, e) => e.CanExecute = _redo.Count > 0));

        Loaded += (_, _) =>
        {
            _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            UpdateMetrics();
        };
        UpdateMetrics();
    }

    // ---------------------------------------------------------------- state

    public byte[] Data => _data;
    public long Length => _data.LongLength;
    public long RowCount => Math.Max(1, (Length + BytesPerRow - 1) / BytesPerRow);
    double HeaderH => _lineH + 4;
    public int VisibleRows => Math.Max(1, (int)((ActualHeight - HeaderH) / _lineH));
    public long MaxTopRow => Math.Max(0, RowCount - VisibleRows);
    public long CaretOffset => _caret;
    public bool IsAsciiSide => _inAscii;
    public bool HasSelection => _anchor >= 0;
    public long SelectionStart => HasSelection ? Math.Min(_anchor, _caret) : _caret;
    public long SelectionLength => HasSelection ? Math.Abs(_anchor - _caret) + 1 : 0;
    public bool IsModified => _savedStateLost || _undo.Count != _savedUndoDepth;

    public long TopRow
    {
        get => _topRow;
        set
        {
            var v = Math.Clamp(value, 0, MaxTopRow);
            if (v != _topRow) { _topRow = v; InvalidateVisual(); }
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public double FontSizeValue
    {
        get => _fontSize;
        set
        {
            _fontSize = Math.Clamp(value, 7, 40);
            UpdateMetrics();
            EnsureCaretVisible();
        }
    }

    public string InspectorText
    {
        get
        {
            if (Length == 0) return "empty file";
            int c = (int)_caret;
            var sb = new StringBuilder();
            byte b = _data[c];
            sb.Append($"u8 : {b}   s8 : {(sbyte)b}");
            if (c + 1 < Length) sb.Append($"   u16 : {BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(c, 2))}");
            if (c + 3 < Length) sb.Append($"   u32 : 0x{BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(c, 4)):X8}");
            return sb.ToString();
        }
    }

    public void Load(byte[] data)
    {
        _data = data;
        _originals.Clear();
        _undo.Clear();
        _redo.Clear();
        _savedUndoDepth = 0;
        _savedStateLost = false;
        _topRow = 0; _caret = 0; _anchor = -1; _nibble = 0;
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MarkSaved()
    {
        _savedUndoDepth = _undo.Count;
        _savedStateLost = false;
        _originals.Clear();
        InvalidateVisual();
    }

    // ---------------------------------------------------------------- layout & drawing

    static int HexCol(int i) => HexStartCol + i * 3 + (i >= 8 ? 1 : 0);
    double X(double col) => Pad + col * _charW;

    FormattedText MakeText(string s, Brush brush) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, brush, _pixelsPerDip);

    void UpdateMetrics()
    {
        var ft = MakeText("0", HexFg);
        _charW = ft.WidthIncludingTrailingWhitespace;
        _lineH = Math.Ceiling(ft.Height * 1.2);
        _textDy = (_lineH - ft.Height) / 2;
        InvalidateMeasure();
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Pad * 2 + TotalCols * _charW, double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        TopRow = _topRow; // re-clamp and resync the scrollbar
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = Math.Max(ActualWidth, Pad * 2 + TotalCols * _charW);
        double h = ActualHeight;
        double hh = HeaderH;
        double offRight = X(HexStartCol - 1);

        dc.DrawRectangle(Theme.Paper, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(OffsetBg, null, new Rect(0, hh, offRight, Math.Max(0, h - hh)));

        // Header row
        dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, w, hh));
        var header = new StringBuilder(new string(' ', TotalCols));
        Put(header, 0, "Offset(h)");
        for (int i = 0; i < BytesPerRow; i++) Put(header, HexCol(i), i.ToString("X2"));
        Put(header, AsciiCol, "Decoded text");
        dc.DrawText(MakeText(header.ToString(), HeaderFg), new Point(Pad, 2 + _textDy));
        dc.DrawLine(SepPen, new Point(0, hh - 0.5), new Point(w, hh - 0.5));

        long selS = SelectionStart;
        long selE = HasSelection ? selS + SelectionLength - 1 : -1;
        bool focused = IsKeyboardFocusWithin;
        int rows = VisibleRows + 1;

        for (int r = 0; r < rows; r++)
        {
            long row = _topRow + r;
            if (row >= RowCount) break;
            double y = hh + r * _lineH;
            if (y > h) break;
            long start = row * BytesPerRow;
            int count = (int)Math.Max(0, Math.Min(BytesPerRow, Length - start));

            if (row % 2 == 1) dc.DrawRectangle(StripeBg, null, new Rect(offRight, y, w - offRight, _lineH));

            // Selection
            for (int i = 0; i < count; i++)
            {
                long off = start + i;
                if (off < selS || off > selE) continue;
                bool nextSelected = i + 1 < count && off + 1 <= selE;
                double hw = (nextSelected ? HexCol(i + 1) - HexCol(i) : 2) * _charW;
                dc.DrawRectangle(SelBg, null, new Rect(X(HexCol(i)), y, hw, _lineH));
                dc.DrawRectangle(SelBg, null, new Rect(X(AsciiCol + i), y, _charW, _lineH));
            }

            // Caret
            if (Length > 0 && _caret >= start && _caret < start + count)
            {
                int i = (int)(_caret - start);
                var hexNibble = new Rect(X(HexCol(i) + _nibble), y, _charW, _lineH);
                var hexByte = new Rect(X(HexCol(i)), y, 2 * _charW, _lineH);
                var asc = new Rect(X(AsciiCol + i), y, _charW, _lineH);
                var active = _inAscii ? asc : hexNibble;
                var passive = _inAscii ? hexByte : asc;
                if (focused) dc.DrawRectangle(CaretBg, null, active);
                else dc.DrawRectangle(null, CaretPen, Inset(active));
                dc.DrawRectangle(null, CaretPen, Inset(passive));
            }

            // Text
            dc.DrawText(MakeText(start.ToString("X8"), OffsetFg), new Point(X(0), y + _textDy));

            var hex = new char[HexChars];
            Array.Fill(hex, ' ');
            var ascii = new char[count];
            for (int i = 0; i < count; i++)
            {
                byte b = _data[start + i];
                int c = HexCol(i) - HexStartCol;
                hex[c] = HexDigits[b >> 4];
                hex[c + 1] = HexDigits[b & 15];
                ascii[i] = b >= 0x20 && b < 0x7F ? (char)b : '.';
            }

            var hft = MakeText(new string(hex), HexFg);
            var aft = MakeText(new string(ascii), AsciiFg);
            for (int i = 0; i < count; i++)
            {
                long off = start + i;
                byte b = _data[off];
                int c = HexCol(i) - HexStartCol;
                bool changed = _originals.TryGetValue(off, out var orig) && orig != b;
                if (changed)
                {
                    hft.SetForegroundBrush(ChangedFg, c, 2);
                    hft.SetFontWeight(FontWeights.Bold, c, 2);
                    aft.SetForegroundBrush(ChangedFg, i, 1);
                }
                else if (b == 0)
                {
                    hft.SetForegroundBrush(ZeroFg, c, 2);
                }
                if (!changed && (b < 0x20 || b >= 0x7F)) aft.SetForegroundBrush(DotFg, i, 1);
            }
            dc.DrawText(hft, new Point(X(HexStartCol), y + _textDy));
            dc.DrawText(aft, new Point(X(AsciiCol), y + _textDy));
        }

        double sep1 = Math.Round(offRight) + 0.5;
        double sep2 = Math.Round(X(AsciiCol - 1.5)) + 0.5;
        dc.DrawLine(SepPen, new Point(sep1, hh), new Point(sep1, h));
        dc.DrawLine(SepPen, new Point(sep2, hh), new Point(sep2, h));
    }

    static Rect Inset(Rect r) => new(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));

    static void Put(StringBuilder sb, int col, string text)
    {
        for (int i = 0; i < text.Length && col + i < sb.Length; i++) sb[col + i] = text[i];
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

    // ---------------------------------------------------------------- mouse

    (long Offset, int Nibble, bool Ascii)? HitTest(Point p)
    {
        if (Length == 0) return null;
        long row = _topRow + (long)Math.Floor((p.Y - HeaderH) / _lineH);
        row = Math.Clamp(row, 0, RowCount - 1);
        double col = (p.X - Pad) / _charW;

        if (col >= AsciiCol - 1.5)
        {
            int i = Math.Clamp((int)Math.Floor(col - AsciiCol), 0, BytesPerRow - 1);
            return (Math.Min(row * BytesPerRow + i, Length - 1), 0, true);
        }

        int best = 0;
        for (int i = 0; i < BytesPerRow; i++)
            if (col >= HexCol(i) - 0.5) best = i;
        int nibble = col - HexCol(best) >= 1 ? 1 : 0;
        return (Math.Min(row * BytesPerRow + best, Length - 1), nibble, false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var hit = HitTest(e.GetPosition(this));
        if (hit == null) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (shift) { if (_anchor < 0) _anchor = _caret; }
        else _anchor = -1;
        _caret = hit.Value.Offset;
        _nibble = hit.Value.Ascii ? 0 : hit.Value.Nibble;
        _inAscii = hit.Value.Ascii;
        _dragStart = shift ? (_anchor >= 0 ? _anchor : _caret) : _caret;
        _dragging = true;
        CaptureMouse();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !IsMouseCaptured) return;
        var p = e.GetPosition(this);
        if (p.Y < HeaderH) TopRow = _topRow - 1;
        else if (p.Y > ActualHeight) TopRow = _topRow + 1;
        var hit = HitTest(p);
        if (hit == null) return;
        if (hit.Value.Offset != _dragStart) _anchor = _dragStart;
        _caret = hit.Value.Offset;
        _nibble = 0;
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            FontSizeValue += e.Delta > 0 ? 1 : -1;
        else
            TopRow = _topRow - Math.Sign(e.Delta) * 3 * Math.Max(1, Math.Abs(e.Delta) / 120);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None)
        {
            _inAscii = !_inAscii;
            _nibble = 0;
            InvalidateVisual();
            CaretMoved?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Length == 0 || e.Handled) return;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        long page = (long)BytesPerRow * VisibleRows;
        long target;

        switch (e.Key)
        {
            case Key.Left: target = _caret - 1; break;
            case Key.Right: target = _caret + 1; break;
            case Key.Up: target = _caret >= BytesPerRow ? _caret - BytesPerRow : _caret; break;
            case Key.Down: target = _caret + BytesPerRow < Length ? _caret + BytesPerRow : _caret; break;
            case Key.PageUp: target = _caret - page; TopRow = _topRow - VisibleRows; break;
            case Key.PageDown: target = _caret + page; TopRow = _topRow + VisibleRows; break;
            case Key.Home: target = ctrl ? 0 : _caret - _caret % BytesPerRow; break;
            case Key.End: target = ctrl ? Length - 1 : _caret - _caret % BytesPerRow + BytesPerRow - 1; break;
            default: return;
        }
        MoveCaret(target, shift);
        e.Handled = true;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (Length == 0 || string.IsNullOrEmpty(e.Text)) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        char ch = e.Text[0];

        if (_inAscii)
        {
            if (ch < 0x20 || ch > 0x7E) return;
            Apply(new[] { new ByteEdit(_caret, _data[_caret], (byte)ch) });
            if (_caret < Length - 1) _caret++;
        }
        else
        {
            int v = HexDigits.IndexOf(char.ToUpperInvariant(ch));
            if (v < 0) return;
            byte old = _data[_caret];
            byte nb = _nibble == 0 ? (byte)((v << 4) | (old & 0x0F)) : (byte)((old & 0xF0) | v);
            Apply(new[] { new ByteEdit(_caret, old, nb) });
            if (_nibble == 0) _nibble = 1;
            else { _nibble = 0; if (_caret < Length - 1) _caret++; }
        }
        _anchor = -1;
        EnsureCaretVisible();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- navigation

    void MoveCaret(long target, bool extend)
    {
        target = Math.Clamp(target, 0, Math.Max(0, Length - 1));
        if (extend) { if (_anchor < 0) _anchor = _caret; }
        else _anchor = -1;
        _caret = target;
        _nibble = 0;
        EnsureCaretVisible();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    void EnsureCaretVisible()
    {
        long row = _caret / BytesPerRow;
        if (row < _topRow) TopRow = row;
        else if (row >= _topRow + VisibleRows) TopRow = row - VisibleRows + 1;
    }

    public void GoTo(long offset)
    {
        MoveCaret(offset, false);
        Focus();
    }

    public void Select(long offset, int length)
    {
        if (Length == 0) return;
        _anchor = Math.Clamp(offset, 0, Length - 1);
        _caret = Math.Clamp(offset + Math.Max(1, length) - 1, 0, Length - 1);
        _nibble = 0;
        EnsureCaretVisible();
        long firstRow = _anchor / BytesPerRow;
        if (firstRow < _topRow) TopRow = firstRow;
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll()
    {
        if (Length == 0) return;
        _anchor = 0;
        _caret = Length - 1;
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finds the next occurrence of <paramref name="pattern"/> after the caret.</summary>
    public bool Find(byte[] pattern, bool wrap)
    {
        if (pattern.Length == 0 || Length == 0) return false;
        long start = HasSelection ? SelectionStart + 1 : _caret + 1;
        long found = -1;
        if (start < Length)
        {
            int idx = _data.AsSpan((int)start).IndexOf(pattern);
            if (idx >= 0) found = start + idx;
        }
        if (found < 0 && wrap)
        {
            int idx = _data.AsSpan().IndexOf(pattern);
            if (idx >= 0) found = idx;
        }
        if (found < 0) return false;
        Select(found, pattern.Length);
        return true;
    }

    // ---------------------------------------------------------------- editing

    void Apply(ByteEdit[] edits)
    {
        if (edits.Length == 0) return;
        foreach (var e in edits)
        {
            _originals.TryAdd(e.Offset, e.Old);
            _data[e.Offset] = e.New;
        }
        if (_undo.Count < _savedUndoDepth) _savedStateLost = true;
        _undo.Push(edits);
        _redo.Clear();
        InvalidateVisual();
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var g = _undo.Pop();
        for (int i = g.Length - 1; i >= 0; i--) _data[g[i].Offset] = g[i].Old;
        _redo.Push(g);
        AfterUndoRedo(g[0].Offset);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var g = _redo.Pop();
        foreach (var e in g) _data[e.Offset] = e.New;
        _undo.Push(g);
        AfterUndoRedo(g[0].Offset);
    }

    void AfterUndoRedo(long offset)
    {
        _caret = offset;
        _anchor = -1;
        _nibble = 0;
        EnsureCaretVisible();
        InvalidateVisual();
        DataChanged?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void Copy()
    {
        if (Length == 0) return;
        long s = SelectionStart;
        long n = Math.Min(Math.Max(1, SelectionLength), 4 * 1024 * 1024);
        var sb = new StringBuilder();
        for (long i = 0; i < n; i++)
        {
            byte b = _data[s + i];
            if (_inAscii) sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            else { if (i > 0) sb.Append(' '); sb.Append(HexDigits[b >> 4]).Append(HexDigits[b & 15]); }
        }
        Clipboard.SetText(sb.ToString());
    }

    public void Paste()
    {
        if (!Clipboard.ContainsText()) return;
        var text = Clipboard.GetText();
        byte[] bytes = _inAscii ? Encoding.Latin1.GetBytes(text) : ParseHex(text) ?? Encoding.Latin1.GetBytes(text);
        WriteBytes(SelectionStart, bytes);
    }

    /// <summary>Overwrites bytes starting at <paramref name="at"/> as one undo step (never grows the file).</summary>
    public void WriteBytes(long at, byte[] bytes)
    {
        int n = (int)Math.Min(bytes.Length, Length - at);
        if (n <= 0 || at < 0) return;
        var edits = new ByteEdit[n];
        for (int i = 0; i < n; i++) edits[i] = new ByteEdit(at + i, _data[at + i], bytes[i]);
        Apply(edits);
        _anchor = -1;
        _caret = Math.Min(at + n, Length - 1);
        EnsureCaretVisible();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Parses "FF 00 1A", "ff001a", "0xFF,0x00" etc. Returns null if the text isn't hex.</summary>
    public static byte[]? ParseHex(string s)
    {
        var digits = new StringBuilder();
        var cleaned = s.Replace("0x", " ").Replace("0X", " ");
        foreach (char c in cleaned)
        {
            if (Uri.IsHexDigit(c)) digits.Append(c);
            else if (c is ' ' or ',' or '-' or '\t' or '\r' or '\n') continue;
            else return null;
        }
        if (digits.Length == 0 || digits.Length % 2 != 0) return null;
        return Convert.FromHexString(digits.ToString());
    }
}

/// <summary>Hosts a <see cref="HexView"/> with a vertical scrollbar (and horizontal scrolling when narrow).</summary>
public sealed class HexEditorHost : Grid
{
    readonly ScrollBar _bar = new() { Orientation = Orientation.Vertical, SmallChange = 1 };

    public HexView View { get; }

    public HexEditorHost(HexView view)
    {
        View = view;
        Background = Theme.Paper;
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var scroller = new ScrollViewer
        {
            Content = view,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        Children.Add(scroller);
        SetColumn(_bar, 1);
        Children.Add(_bar);

        _bar.Scroll += (_, _) => view.TopRow = (long)Math.Round(_bar.Value);
        view.ScrollChanged += (_, _) => Sync();
        Loaded += (_, _) => Sync();
    }

    void Sync()
    {
        _bar.Minimum = 0;
        _bar.Maximum = View.MaxTopRow;
        _bar.ViewportSize = View.VisibleRows;
        _bar.LargeChange = Math.Max(1, View.VisibleRows - 1);
        _bar.Value = View.TopRow;
    }
}
