using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Views;

/// <summary>Shows the running game's memory as it changes. Bytes that just changed light up; typing over one changes it in the game.</summary>
public sealed class LiveHex : FrameworkElement
{
    public Func<NdsMachine?> Machine = () => null;
    uint _top = 0x02000000, _picked = 0x02000000;
    bool _half; // the first digit of a byte has been typed
    byte[] _seen = Array.Empty<byte>();
    long[] _when = Array.Empty<long>();
    uint _seenTop;
    double _size, _w, _h;
    readonly Typeface _font = new("Consolas");

    public event Action? Moved;
    public uint Picked => _picked;
    public uint Top => _top;

    public LiveHex()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        FontSize = Services.AppSettings.Current.TextSize;
    }

    public double FontSize
    {
        get => _size;
        set
        {
            _size = Math.Clamp(value, 7, 40);
            var t = Text("0", Brushes.Black);
            _w = t.WidthIncludingTrailingWhitespace;
            _h = Math.Ceiling(t.Height + 2);
            InvalidateVisual();
        }
    }

    FormattedText Text(string s, Brush b) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _font, _size, b, 1);
    int Rows => Math.Max(1, (int)(ActualHeight / _h) - 1);
    double ByteX(int i) => (10 + i * 3 + (i >= 8 ? 1 : 0)) * _w + 8;
    double LetterX(int i) => (10 + 50 + i) * _w + 8;

    public void GoTo(uint a)
    {
        _picked = a;
        _half = false;
        if (a < _top || a >= _top + (uint)Rows * 16) _top = (a & ~15u) - Math.Min(a & ~15u, 16u * (uint)(Rows / 3));
        InvalidateVisual();
        Moved?.Invoke();
    }

    /// <summary>Looks at memory again. Call this a few times a second.</summary>
    public void Refresh() { if (IsVisible) InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Tone(0xFFFFFF), null, new Rect(RenderSize));
        var gray = Theme.Tone(0x8A92A0);
        var m = Machine();
        if (m == null) { dc.DrawText(Text("Run a game to see its memory.", gray), new Point(8, 6)); return; }
        dc.DrawText(Text("Address", gray), new Point(8, 1));
        for (int i = 0; i < 16; i++) dc.DrawText(Text($"{i:X2}", gray), new Point(ByteX(i), 1));
        int n = (Rows + 1) * 16;
        long now = Environment.TickCount64;
        bool same = _seenTop == _top && _seen.Length == n;
        if (!same) { _seen = new byte[n]; _when = new long[n]; _seenTop = _top; }
        Brush ink = Theme.Tone(0x202428), zero = Theme.Tone(0xB4BAC4), hot = Theme.Tone(0xD05A00), mark = Theme.Tone(IsKeyboardFocused ? 0xA8CCF5u : 0xDCE4EEu);
        for (int r = 0; r <= Rows; r++)
        {
            uint a = _top + (uint)r * 16;
            double y = (r + 1) * _h + 2;
            dc.DrawText(Text($"{a:X8}", gray), new Point(8, y));
            for (int i = 0; i < 16; i++)
            {
                int k = r * 16 + i;
                byte v = (byte)m.Peek(a + (uint)i);
                if (same && v != _seen[k]) _when[k] = now;
                _seen[k] = v;
                if (a + (uint)i == _picked)
                {
                    dc.DrawRectangle(mark, null, new Rect(ByteX(i) - 1, y - 1, _w * 2 + 2, _h));
                    dc.DrawRectangle(mark, null, new Rect(LetterX(i), y - 1, _w, _h));
                }
                var b = _when[k] != 0 && now - _when[k] < 900 ? hot : v == 0 ? zero : ink;
                dc.DrawText(Text($"{v:X2}", b), new Point(ByteX(i), y));
                dc.DrawText(Text(v is >= 32 and < 127 ? ((char)v).ToString() : ".", b), new Point(LetterX(i), y));
            }
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        int r = (int)((p.Y - 2) / _h) - 1;
        if (r < 0) return;
        int at = -1;
        for (int i = 0; i < 16; i++) if ((p.X >= ByteX(i) - _w / 2 && p.X < ByteX(i) + _w * 2.5) || (p.X >= LetterX(i) && p.X < LetterX(i) + _w)) at = i;
        if (at < 0) return;
        _picked = _top + (uint)(r * 16 + at);
        _half = false;
        InvalidateVisual();
        Moved?.Invoke();
    }

    void Move(long by)
    {
        _picked = (uint)Math.Clamp(_picked + by, 0, 0xFFFFFFFFL);
        _half = false;
        if (_picked < _top) _top = _picked & ~15u;
        else if (_picked >= _top + (uint)Rows * 16) _top = (_picked & ~15u) - (uint)(Rows - 1) * 16;
        InvalidateVisual();
        Moved?.Invoke();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) FontSize += e.Delta > 0 ? 1 : -1;
        else { _top = (uint)Math.Clamp(_top + (e.Delta > 0 ? -48L : 48L), 0, 0xFFFFFF00L); InvalidateVisual(); }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: Move(-1); break;
            case Key.Right: Move(1); break;
            case Key.Up: Move(-16); break;
            case Key.Down: Move(16); break;
            case Key.PageUp: Move(-Rows * 16); break;
            case Key.PageDown: Move(Rows * 16); break;
            default:
                int d = e.Key is >= Key.D0 and <= Key.D9 ? e.Key - Key.D0 : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? e.Key - Key.NumPad0 : e.Key is >= Key.A and <= Key.F ? e.Key - Key.A + 10 : -1;
                if (d < 0) { e.Handled = false; return; }
                TypeDigit(d);
                break;
        }
    }

    public void TypeDigit(int d)
    {
        if (Machine() is not { } m) return;
        uint old = m.Peek(_picked);
        m.Poke(_picked, _half ? (old & 0xF0) | (uint)d : (old & 0x0F) | (uint)d << 4);
        if (_half) Move(1); else { _half = true; InvalidateVisual(); }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { _half = false; InvalidateVisual(); }
}
