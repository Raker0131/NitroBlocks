using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Rendering;
using NitroBlocks.Services;

namespace NitroBlocks;

/// <summary>
/// The light and the dark look. Colors are written down once, for the light look; the dark ones are worked out from them.
/// In XAML: {DynamicResource T.F0F0F0}. In code: Theme.Tone(0xF0F0F0), which is swapped when the look changes.
/// </summary>
public static partial class Theme
{
    static readonly Dictionary<uint, SolidColorBrush>[] Cache = { new(), new() };
    static readonly Dictionary<SolidColorBrush, uint>[] Known = { new(ReferenceEqualityComparer.Instance), new(ReferenceEqualityComparer.Instance) };
    static readonly Dictionary<uint, Pen>[] Pens = { new(), new() };
    static ResourceDictionary? _dark;

    public static bool Dark { get; private set; }

    /// <summary>The Code page is darker than the rest in the dark look, so the blocks stand out.</summary>
    static readonly Dictionary<uint, uint> Exact = new()
    {
        [0xFBFBFD] = 0x1E1E1E, [0xF8F8FA] = 0x141414, [0xFEFEFC] = 0x111111, [0xE9ECF1] = 0x111111, [0xDFE3EA] = 0x2B2B2B, [0xCFD4DD] = 0x3A3A3A, [0xDADCE5] = 0x3C3C3C, [0xFEFEFE] = 0x0C0C0C, [0xE8EBF1] = 0x161616, [0xE6EAF3] = 0x242628,
    };

    public static SolidColorBrush Tone(uint light)
    {
        int d = Dark ? 1 : 0;
        if (Cache[d].TryGetValue(light, out var b)) return b;
        var c = Color.FromRgb((byte)(light >> 16), (byte)(light >> 8), (byte)light);
        b = new SolidColorBrush(!Dark ? c : Exact.TryGetValue(light, out var x) ? Color.FromRgb((byte)(x >> 16), (byte)(x >> 8), (byte)x) : ToDark(c));
        b.Freeze();
        Known[d][b] = light;
        return Cache[d][light] = b;
    }

    /// <summary>A line of one pixel.</summary>
    public static Pen Line(uint light)
    {
        int d = Dark ? 1 : 0;
        if (Pens[d].TryGetValue(light, out var p)) return p;
        p = new Pen(Tone(light), 1);
        p.Freeze();
        return Pens[d][light] = p;
    }

    public static SolidColorBrush Ink => Tone(0x000000);
    public static SolidColorBrush Paper => Tone(0xFFFFFF);
    public static SolidColorBrush Gray => Tone(0x808080);

    static readonly (double Light, double Dark)[] Steps = { (0, .90), (.33, .74), (.5, .62), (.70, .36), (.78, .27), (.855, .20), (.94, .165), (1, .118) };

    /// <summary>The dark look's version of a color: white paper turns dark gray, black text turns light gray, and colors keep their hue.</summary>
    public static Color ToDark(Color c)
    {
        var (h, s, l) = Hsl(c);
        double spread = (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B))) / 255.0;
        if (spread > .25 && l < .78) return h is > .58 and < .78 ? FromHsl(h, s * .85, Math.Clamp(l, .73, .78)) : FromHsl(h, s * .8, Math.Clamp(l, .64, .74)); // an icon or a colored word (blue looks darker than the rest)
        int i = 1;
        while (i < Steps.Length - 1 && l > Steps[i].Light) i++;
        var (a, b) = (Steps[i - 1], Steps[i]);
        double v = a.Dark + (b.Dark - a.Dark) * (l - a.Light) / (b.Light - a.Light);
        if (spread > .05 && l > .8) return FromHsl(h, Math.Min(s, 1) * .38, v + .06); // a pale tint
        return FromHsl(220 / 360.0, v > .5 ? .06 : .05, v);
    }

    static (double H, double S, double L) Hsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
        if (d == 0) return (0, 0, l);
        double s = l > .5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, s, l);
    }

    static Color FromHsl(double h, double s, double l)
    {
        double q = l < .5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        byte C(double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            double v = t < 1 / 6.0 ? p + (q - p) * 6 * t : t < .5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
        return Color.FromRgb(C(h + 1 / 3.0), C(h), C(h - 1 / 3.0));
    }

    // ================================================================ using it

    /// <summary>What Windows itself is set to.</summary>
    public static bool WindowsIsDark()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch (Exception e) when (e is System.Security.SecurityException or System.IO.IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Uses the look and the sizes from the settings, everywhere and right away.</summary>
    public static void Apply(AppSettings s, IEnumerable<DependencyObject>? alsoThese = null)
    {
        var app = Application.Current.Resources;
        bool dark = s.Look == "Dark" || (s.Look == "Windows" && WindowsIsDark()), first = !app.Contains("T.FFFFFF"), changed = dark != Dark;
        Dark = dark;
        if (first || changed)
        {
            foreach (uint t in XamlTones) app[$"T.{t:X6}"] = Tone(t);
            _dark ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/NitroBlocksStudio;component/Themes/Dark.xaml") };
            app.MergedDictionaries.Remove(_dark);
            if (dark) app.MergedDictionaries.Add(_dark);
        }
        if (first || changed)
        {
            Style Make(Type t, params (DependencyProperty, object)[] set)
            {
                var style = new Style(t, Application.Current.TryFindResource(t) as Style);
                foreach (var (p, v) in set) style.Setters.Add(new Setter(p, v));
                return style;
            }
            var expanded = new System.Windows.Data.Binding("IsExpanded") { Mode = System.Windows.Data.BindingMode.TwoWay };
            var picked = new System.Windows.Data.Binding("IsSelected") { Mode = System.Windows.Data.BindingMode.TwoWay };
            app["NodeItem"] = Make(typeof(TreeViewItem), (TreeViewItem.IsExpandedProperty, expanded), (TreeViewItem.IsSelectedProperty, picked));
            app["BarButton"] = Make(typeof(Button), (Control.PaddingProperty, new Thickness(10, 4, 10, 4)), (FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0)));
            app["RomButton"] = Make(typeof(Button), (Control.PaddingProperty, new Thickness(10, 4, 10, 4)), (FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0)), (Control.BackgroundProperty, Tone(dark ? 0xC8C8C8u : 0xFFFFFFu)), (Control.BorderBrushProperty, Tone(0xC8C8C8)));
        }
        SetMain(MainOf(s));
        app["ToolIcon"] = (double)s.ToolIconSize;
        app["ToolIconBox"] = s.ToolIconSize + 2.0;
        app["TabText"] = (double)s.TabSize;
        app["TabIcon"] = s.TabSize + 1.0;
        app["TabClose"] = Math.Round(s.TabSize * .7);
        app["TabCloseBox"] = Math.Round(s.TabSize * 1.35);
        app["TabPad"] = new Thickness(Math.Round(s.TabSize * .7), Math.Round(s.TabSize * .25), Math.Round(s.TabSize * .4), Math.Round(s.TabSize * .4));
        if (changed && !first)
        {
            var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
            foreach (Window w in Application.Current.Windows) { Retint(w, seen); DressTitle(w); }
            foreach (var d in alsoThese ?? Array.Empty<DependencyObject>()) Retint(d, seen);
        }
    }

    // ================================================================ the main color

    /// <summary>The color of what's picked and of the big buttons. Everybody shares these brushes, and changing the color changes them all at once.</summary>
    public static SolidColorBrush Main { get; } = new(Color.FromRgb(0xFF, 0x4C, 0x4C));
    /// <summary>For words and icons on top of the main color.</summary>
    public static SolidColorBrush OnMain { get; } = new(Colors.White);
    /// <summary>For words and icons in the main color: a bit darker or lighter when it would be hard to read on the page.</summary>
    public static SolidColorBrush MainInk { get; } = new(Color.FromRgb(0xFF, 0x4C, 0x4C));
    /// <summary>A see-through bit of the main color.</summary>
    public static SolidColorBrush MainSoft { get; } = new(Color.FromRgb(0xFF, 0x4C, 0x4C)) { Opacity = 0.28 };

    public static uint MainOf(AppSettings s) => uint.TryParse((s.MainColor ?? "").TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out var v) && v <= 0xFFFFFF ? v : 0xFF4C4C;

    public static void SetMain(uint rgb)
    {
        var c = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        Main.Color = MainSoft.Color = c;
        // White words as long as they can be read, like on Scratch's buttons; black ones on yellow and other light colors.
        OnMain.Color = Contrast(c, Colors.White) >= 2.1 ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A);
        var page = Dark ? Color.FromRgb(0x1E, 0x1E, 0x1E) : Colors.White;
        var (h, s, l) = Hsl(c);
        var ink = c;
        for (int i = 0; i < 50 && Contrast(ink, page) < 3.1; i++) ink = FromHsl(h, s, l = Math.Clamp(l + (Dark ? .02 : -.02), 0, 1));
        MainInk.Color = ink;
        if (Application.Current?.Resources is not { } app) return;
        // Resources are frozen by the app, so they get copies.
        foreach (var (name, brush) in new[] { ("Accent", Main), ("AccentSoft", MainSoft) }) { var b = brush.Clone(); b.Freeze(); app[name] = b; }
    }

    public static double Contrast(Color a, Color b)
    {
        static double Light(Color c)
        {
            static double P(byte v) { double x = v / 255.0; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); }
            return .2126 * P(c.R) + .7152 * P(c.G) + .0722 * P(c.B);
        }
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    /// <summary>Swaps the colors that were set from code.</summary>
    static void Retint(DependencyObject d, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(d)) return;
        var old = Known[Dark ? 0 : 1];
        List<(DependencyProperty, uint)>? swap = null;
        var values = d.GetLocalValueEnumerator();
        while (values.MoveNext())
            if (values.Current.Value is SolidColorBrush b && !values.Current.Property.ReadOnly && old.TryGetValue(b, out uint tone)) (swap ??= new()).Add((values.Current.Property, tone));
        foreach (var (p, tone) in swap ?? new()) d.SetValue(p, Tone(tone));
        if (d is TextView tv) tv.Redraw();
        else if (d is UIElement e) e.InvalidateVisual();
        foreach (var k in LogicalTreeHelper.GetChildren(d)) if (k is DependencyObject kid) Retint(kid, seen);
        if (d is Visual or System.Windows.Media.Media3D.Visual3D)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Retint(VisualTreeHelper.GetChild(d, i), seen);
    }

    /// <summary>The program's own icon, made by Tools/make_icon.py.</summary>
    static readonly ImageSource AppIcon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/NitroBlocksStudio;component/Assets/app.ico"));

    /// <summary>Every window gets the look by itself when it opens.</summary>
    public static void WatchWindows() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) =>
    {
        if (o is not Window w) return;
        w.Icon ??= AppIcon;
        if (w is not MainWindow)
        {
            w.SetResourceReference(Control.BackgroundProperty, "T.FFFFFF");
            double k = AppSettings.Current.Scale / 100.0;
            if (k != 1 && w.Content is FrameworkElement f)
            {
                f.LayoutTransform = new ScaleTransform(k, k);
                var area = SystemParameters.WorkArea;
                if (w.SizeToContent is SizeToContent.Manual or SizeToContent.Height) w.Width = Math.Min(w.Width * k, area.Width);
                if (w.SizeToContent is SizeToContent.Manual or SizeToContent.Width) w.Height = Math.Min(w.Height * k, area.Height);
            }
        }
        w.SetResourceReference(Control.ForegroundProperty, "T.000000");
        DressTitle(w);
    }));

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    /// <summary>
    /// Call this while making a window. Windows 10 only looks at the color of a title bar when it draws the bar,
    /// so it has to be known before the window shows; otherwise the bar stays white until something draws it again.
    /// </summary>
    public static void DressEarly(Window w) => w.SourceInitialized += (_, _) => DressTitle(w);

    static void DressTitle(Window w)
    {
        var handle = new WindowInteropHelper(w).Handle;
        if (handle == IntPtr.Zero) return;
        int on = Dark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4); // 19 on older versions of Windows 10
        if (!w.IsVisible) return;
        // It's on the screen already (the look was changed): drawing the bar as "not active" and back makes the new color show.
        const int Activate = 0x86;
        IntPtr now = w.IsActive ? 1 : 0, other = w.IsActive ? 0 : 1;
        SendMessage(handle, Activate, other, IntPtr.Zero);
        SendMessage(handle, Activate, now, IntPtr.Zero);
    }
}

/// <summary>Code colors are made for white paper. On dark paper this makes every one of them readable.</summary>
public sealed class DarkInk : IVisualLineTransformer
{
    static readonly Dictionary<Color, Brush> Made = new();

    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        if (!Theme.Dark) return;
        var plain = (context.TextView.GetValue(System.Windows.Documents.TextElement.ForegroundProperty) as SolidColorBrush)?.Color;
        foreach (var e in elements)
        {
            if (e.TextRunProperties.ForegroundBrush is not SolidColorBrush b || b.Color == plain) continue;
            if (!Made.TryGetValue(b.Color, out var dark)) { dark = new SolidColorBrush(Theme.ToDark(b.Color)); dark.Freeze(); Made[b.Color] = dark; }
            e.TextRunProperties.SetForegroundBrush(dark);
            if (e.BackgroundBrush != null) e.BackgroundBrush = null;
        }
    }
}
