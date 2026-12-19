using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace NitroBlocks.Services;

/// <summary>
/// Remembers how somebody arranged the program: where the window is, how big, and where the bars between its parts were dragged.
/// It's written down a moment after every change, so it's also there if the computer is switched off without closing anything.
/// </summary>
public static class Panes
{
    static AppSettings S => AppSettings.Current;

    /// <summary>For tests: windows that close note their place, though nothing is written to disk.</summary>
    internal static bool InTests;
    static bool On => !AppSettings.ReadOnly || InTests;

    static DispatcherTimer? _soon;
    static void SaveSoon()
    {
        if (AppSettings.ReadOnly) return;
        if (_soon == null)
        {
            _soon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _soon.Tick += (_, _) => { _soon.Stop(); S.Save(); };
        }
        _soon.Stop();
        _soon.Start();
    }

    // ================================================================ bars between parts

    /// <summary>A remembered size, or how it is at first.</summary>
    public static double Get(string name, int part, double first) => S.Panes.TryGetValue(name, out var v) && part < v.Length && v[part] > 0 ? v[part] : first;

    public static void Set(string name, params double[] sizes)
    {
        if (!On) return;
        S.Panes[name] = sizes.Select(v => Math.Round(v, 3)).ToArray();
        SaveSoon();
    }

    /// <summary>Puts a grid's columns or rows back to where they were dragged, and remembers it when somebody drags them.
    /// Parts that share the room keep their shares, the others their size.</summary>
    public static void Remember(Grid g, string name, bool rows = false, Func<bool>? when = null)
    {
        int n = rows ? g.RowDefinitions.Count : g.ColumnDefinitions.Count;
        if (S.Panes.TryGetValue(name, out var was) && was.Length == n)
            for (int i = 0; i < n; i++) if (Read(g, rows, i) is { IsAuto: false } now && was[i] > 0) Write(g, rows, i, new GridLength(was[i], now.GridUnitType));
        OnDrag(g, () =>
        {
            if (when?.Invoke() == false) return;
            // After dragging, the shares are numbers of pixels. The last one becomes 1, so they mean the same everywhere.
            int count = rows ? g.RowDefinitions.Count : g.ColumnDefinitions.Count;
            var all = Enumerable.Range(0, count).Select(i => Read(g, rows, i)).ToArray();
            double one = all.LastOrDefault(l => l.IsStar && l.Value > 0) is { IsStar: true } star ? star.Value : 1;
            for (int i = 0; i < count; i++) if (all[i].IsStar && all[i].Value > 0) Write(g, rows, i, all[i] = new GridLength(all[i].Value / one, GridUnitType.Star));
            Set(name, all.Select(l => l.IsAuto ? 0 : l.Value).ToArray());
        });
    }

    /// <summary>Does something each time a bar of this grid was dragged, or moved with the arrow keys.</summary>
    public static void OnDrag(Grid g, Action then)
    {
        g.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) => { if (e.OriginalSource is GridSplitter s && s.Parent == g) then(); }), true);
        g.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) => { if (e.OriginalSource is GridSplitter s && s.Parent == g) then(); }), true);
    }

    static GridLength Read(Grid g, bool rows, int i) => rows ? g.RowDefinitions[i].Height : g.ColumnDefinitions[i].Width;
    static void Write(Grid g, bool rows, int i, GridLength l) { if (rows) g.RowDefinitions[i].Height = l; else g.ColumnDefinitions[i].Width = l; }

    // ================================================================ the window

    /// <summary>Call this before the window is shown: it opens where and how it was closed.</summary>
    public static void Remember(Window w)
    {
        if (S.Window is { Length: 4 } r && r.All(double.IsFinite) && r[2] >= 200 && r[3] >= 200)
        {
            w.Width = Math.Clamp(r[2], w.MinWidth, Math.Max(w.MinWidth, SystemParameters.VirtualScreenWidth + 20));
            w.Height = Math.Clamp(r[3], w.MinHeight, Math.Max(w.MinHeight, SystemParameters.VirtualScreenHeight + 20));
            // If its screen isn't connected anymore, it opens in the middle of the main one, and not bigger than that.
            if (Reachable(new Rect(r[0], r[1], w.Width, w.Height))) (w.WindowStartupLocation, w.Left, w.Top) = (WindowStartupLocation.Manual, r[0], r[1]);
            else (w.Width, w.Height) = (Math.Max(w.MinWidth, Math.Min(w.Width, SystemParameters.WorkArea.Width)), Math.Max(w.MinHeight, Math.Min(w.Height, SystemParameters.WorkArea.Height)));
        }
        bool filled = S.WindowFilled;
        if (filled) w.WindowState = WindowState.Maximized;

        void Note()
        {
            if (!On || !w.IsLoaded) return;
            if (w.WindowState != WindowState.Minimized) filled = w.WindowState == WindowState.Maximized;
            var b = w.WindowState == WindowState.Normal ? new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight) : w.RestoreBounds;
            if (!b.IsEmpty && double.IsFinite(b.X) && double.IsFinite(b.Y) && b.Width >= 200 && b.Height >= 200) S.Window = new[] { Math.Round(b.X), Math.Round(b.Y), Math.Round(b.Width), Math.Round(b.Height) };
            S.WindowFilled = filled;
            SaveSoon();
        }
        // While it's getting bigger to fill the screen its size is already new and its state still old, so this looks a moment later.
        var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        look.Tick += (_, _) => { look.Stop(); Note(); };
        void Later() { if (On && w.IsLoaded) { look.Stop(); look.Start(); } }
        w.SizeChanged += (_, _) => Later();
        w.LocationChanged += (_, _) => Later();
        w.StateChanged += (_, _) => Later();
        w.Closing += (_, _) => Note();
        w.Closed += (_, _) => look.Stop();
    }

    /// <summary>Is enough of the window's title on a screen to grab it with the mouse?</summary>
    internal static bool Reachable(Rect r)
    {
        using var dc = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
        double s = dc.DpiX / 96;
        var title = new Box { Left = (int)((r.X + 60) * s), Top = (int)((r.Y + 8) * s), Right = (int)((r.Right - 60) * s), Bottom = (int)((r.Y + 28) * s) };
        var m = MonitorFromRect(ref title, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (m == IntPtr.Zero || !GetMonitorInfo(m, ref info)) return false;
        var a = info.Work;
        return Math.Min(a.Right, title.Right) - Math.Max(a.Left, title.Left) >= 80 * s && Math.Min(a.Bottom, title.Bottom) - Math.Max(a.Top, title.Top) >= 10 * s;
    }

    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Box All, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Box r, uint otherwise);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo info);
}
