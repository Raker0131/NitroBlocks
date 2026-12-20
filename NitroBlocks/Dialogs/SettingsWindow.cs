using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NitroBlocks.Services;

namespace NitroBlocks.Dialogs;

/// <summary>View ▸ Settings. Everything that's changed here is used right away.</summary>
public sealed partial class SettingsWindow : Window
{
    readonly AppSettings _s;
    readonly Action _changed;
    readonly Grid _pages = new();
    readonly List<RadioButton> _tabs = new();
    readonly List<Action> _fill = new();
    bool _filling;

    static readonly (string Name, string Color)[] Mains =
    {
        ("Red", "#FF4C4C"), ("Orange", "#FF8C1A"), ("Yellow", "#F5C518"), ("Green", "#3DA85A"), ("Teal", "#16A5A0"), ("Blue", "#4C97FF"), ("Purple", "#9966FF"), ("Pink", "#E0559E"), ("Gray", "#8A909C"),
    };

    public SettingsWindow(Window? owner, AppSettings settings, Action changed)
    {
        Theme.DressEarly(this);
        _s = settings;
        _changed = changed;
        Owner = owner;
        Title = "Settings";
        Width = 690; Height = 660; MinWidth = 520; MinHeight = 380;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        var side = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };
        void Page(string name, string glyph, params UIElement[] parts)
        {
            int i = _tabs.Count;
            var stack = new StackPanel { Margin = new Thickness(22, 14, 22, 18) };
            foreach (var p in parts) stack.Children.Add(p);
            var page = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack, Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed };
            _pages.Children.Add(page);
            var r = new RadioButton
            {
                GroupName = "page", IsChecked = i == 0, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = name } },
                },
            };
            r.SetResourceReference(StyleProperty, typeof(ToggleButton));
            r.Checked += (_, _) => ShowPage(i);
            _tabs.Add(r);
            side.Children.Add(r);
        }

        Page("Look", "",
            Head("Colors", "Dark is easier on your eyes at night."), Looks(),
            Head("Main color", "The color of the open tab, the big buttons and whatever you pick."), MainColor());
        Page("Sizes", "",
            Slide("Everything", "Makes the whole window bigger or smaller.", 80, 160, 10, "%", () => _s.Scale, v => _s.Scale = v, late: true),
            Slide("Shortcut icons", "The icons in the row under the menu.", 12, 32, 2, " px", () => _s.ToolIconSize, v => _s.ToolIconSize = v),
            Slide("Tabs", "The tabs at the top, like Game, Images and Files.", 10, 20, 1, " px", () => _s.TabSize, v => _s.TabSize = v),
            Slide("Text in editors", "Text files, bytes and code. Ctrl + mouse wheel changes only the tab you're in.", 9, 28, 1, " px", () => _s.TextSize, v => _s.TextSize = v));
        Page("Show and hide", "",
            Head("Parts of the window", "Hide what you don't need, to get more room."),
            Check("Shortcut icons", () => _s.ShowToolbar, v => _s.ShowToolbar = v),
            Check("Blocks panel (left)", () => _s.ShowBlocksPanel, v => _s.ShowBlocksPanel = v),
            Check("DS emulator (right)", () => _s.ShowEmulatorPanel, v => _s.ShowEmulatorPanel = v),
            Check("Bar with information at the bottom", () => _s.ShowStatusBar, v => _s.ShowStatusBar = v),
            Head("Playing your block game", "Off: changed blocks only count after you press Run again."),
            Check("Show changes in the running game right away", () => _s.LiveBlocks, v => _s.LiveBlocks = v));
        _controls = _tabs.Count;
        Page("Controls", "\uE7FC", Controls());
        Page("Text editor", "",
            Head("Text files", ""),
            Check("Wrap long lines to the window", () => _s.WordWrap, v => _s.WordWrap = v),
            Check("Show line numbers", () => _s.LineNumbers, v => _s.LineNumbers = v),
            Check("Color the line you're on", () => _s.CurrentLine, v => _s.CurrentLine = v),
            Check("Show spaces, tabs and line endings", () => _s.ShowWhitespace, v => _s.ShowWhitespace = v),
            Check("The Tab key types spaces", () => _s.TabsAsSpaces, v => _s.TabsAsSpaces = v),
            Slide("Width of a tab", "How many letters wide the Tab key's space is.", 2, 8, 1, " letters", () => _s.TabWidth, v => _s.TabWidth = v),
            Head("Letters", ""), FontBox());
        Page("Sharing", "",
            Head("Online games", "Where File › Browse Online Games and Share Online go: a NitroBlocks game gallery on GitHub, or a NitroBlocks Community site."),
            Field("Address", () => _s.CommunitySite, v => _s.CommunitySite = v,
                v => Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? null : "The address should start with https:// (or http://)"),
            GitHubAccount(),
            Field("Your GitHub name (for sharing to a gallery by hand)", () => _s.CommunityGitHubName ?? "", v => _s.CommunityGitHubName = v.Length > 0 ? v : null,
                v => v.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(v, "^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$") ? null : "GitHub names are letters, numbers and -"));

        var reset = new Button { Content = "Back to how it was at first", Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (_, _) => Reset();
        var close = new Button { Content = "Close", Width = 90, Padding = new Thickness(0, 4, 0, 4), IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        var foot = new Border { Padding = new Thickness(12, 9, 12, 9), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Theme.Tone(0xD4D8E0), Background = Theme.Tone(0xF3F4F7), Child = new DockPanel { Children = { close, reset } } };
        var left = new Border { Width = 158, Background = Theme.Tone(0xF3F4F7), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(0, 0, 1, 0), Child = side };
        DockPanel.SetDock(foot, Dock.Bottom);
        DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel { Background = Theme.Paper, Children = { foot, left, _pages } };
        Fill();
        StartControls();
    }

    public void ShowPage(int page)
    {
        StopWaiting();
        for (int i = 0; i < _pages.Children.Count; i++) _pages.Children[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        _tabs[page].IsChecked = true;
        WatchControls(page == _controls);
    }

    public int PageCount => _tabs.Count;

    void Fill()
    {
        _filling = true;
        foreach (var f in _fill) f();
        _filling = false;
    }

    void Use(Action change)
    {
        if (_filling) return;
        change();
        Fill();
        _changed();
    }

    public void Reset() => Use(_s.ResetLook);

    // ================================================================ parts

    static UIElement Head(string text, string about)
    {
        var p = new StackPanel { Margin = new Thickness(0, 8, 0, 8), Children = { new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold } } };
        if (about.Length > 0) p.Children.Add(new TextBlock { Text = about, Foreground = Theme.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        return p;
    }

    UIElement Check(string text, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { Content = text, Margin = new Thickness(0, 4, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
        c.Click += (_, _) => Use(() => set(c.IsChecked == true));
        _fill.Add(() => c.IsChecked = get());
        return c;
    }

    /// <summary>Sign in with GitHub, or who you're signed in as and Sign out.</summary>
    UIElement GitHubAccount()
    {
        var gh = GitHubShare.Current;
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) };
        var button = new Button { Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
        void Show()
        {
            text.Text = gh.SignedIn ? $"Signed in to GitHub as {gh.Name}. Share Online sends games by itself."
                : gh.Ready ? "Sign in with GitHub, and Share Online sends your games to the gallery by itself."
                : "This copy of the Studio can't sign in to GitHub.";
            button.Content = gh.SignedIn ? "Sign out" : "Sign in with GitHub";
            button.IsEnabled = gh.SignedIn || gh.Ready;
        }
        button.Click += (_, _) =>
        {
            if (gh.SignedIn) gh.SignOut(); else GitHubSignInWindow.Run(this, gh);
            Show(); Fill();
        };
        _fill.Add(Show);
        DockPanel.SetDock(button, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { button, text } };
    }

    /// <summary>A line of text. It's used when it's right (check gives null), else check's message shows under it.</summary>
    UIElement Field(string text, Func<string> get, Action<string> set, Func<string, string?> check)
    {
        var box = new TextBox { Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 4, 0, 0) };
        var why = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        box.TextChanged += (_, _) =>
        {
            var v = box.Text.Trim().TrimEnd('/');
            why.Text = check(v) ?? "";
            if (why.Text.Length == 0 && v != get()) Use(() => set(v));
        };
        _fill.Add(() => { if (box.Text.Trim().TrimEnd('/') != get()) box.Text = get(); });
        return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { new TextBlock { Text = text, FontWeight = FontWeights.SemiBold }, box, why } };
    }

    UIElement Slide(string text, string about, int from, int to, int step, string unit, Func<int> get, Action<int> set, bool late = false)
    {
        var value = new TextBlock { Width = 62, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var s = new Slider { Minimum = from, Maximum = to, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step, VerticalAlignment = VerticalAlignment.Center };
        bool dragging = false;
        // The size of everything would move the slider away from under the mouse, so that one waits until it's let go.
        if (late)
        {
            s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
            s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { dragging = false; Use(() => set((int)s.Value)); }));
        }
        s.ValueChanged += (_, _) =>
        {
            value.Text = (int)s.Value + unit;
            if (!dragging && (int)s.Value != get()) Use(() => set((int)s.Value));
        };
        _fill.Add(() => { s.Value = get(); value.Text = get() + unit; });
        DockPanel.SetDock(value, Dock.Right);
        return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { Head(text, about), new DockPanel { Children = { value, s } } } };
    }

    UIElement Looks()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        // The little pictures always show the real colors of each look, so they aren't swapped.
        static Brush Fixed(uint c) => Views.BlockArt.Tone(c);
        static FrameworkElement Picture(bool dark)
        {
            uint paper = dark ? 0x1E1F22u : 0xFFFFFFu, bar = dark ? 0x2A2C31u : 0xE9E9ECu, ink = dark ? 0x8E929Bu : 0xA8ACB6u;
            var top = new Border { Height = 12, Background = Fixed(bar) };
            DockPanel.SetDock(top, Dock.Top);
            var lines = new StackPanel { Margin = new Thickness(8, 8, 8, 0) };
            foreach (var (w, c) in new[] { (44, 0x4C97FFu), (62, ink), (30, 0xFFAB19u), (52, ink) }) lines.Children.Add(new Border { Width = w, Height = 5, Margin = new Thickness(0, 0, 0, 4), Background = Fixed(c), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left });
            return new DockPanel { Background = Fixed(paper), Children = { top, lines } };
        }
        foreach (var (key, name) in new[] { ("Light", "Light"), ("Dark", "Dark"), ("Windows", "Same as Windows") })
        {
            var pic = new Grid { Width = 112, Height = 62, ClipToBounds = true };
            if (key == "Windows")
            {
                pic.Children.Add(Picture(false));
                var half = Picture(true);
                half.Clip = new RectangleGeometry(new Rect(56, 0, 56, 62));
                pic.Children.Add(half);
            }
            else pic.Children.Add(Picture(key == "Dark"));
            var r = new RadioButton
            {
                GroupName = "look", Padding = new Thickness(6), Margin = new Thickness(0, 0, 8, 6),
                Content = new StackPanel { Children = { new Border { BorderThickness = new Thickness(1), BorderBrush = Theme.Tone(0xC8CEDA), Child = pic }, new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) } } },
            };
            r.SetResourceReference(StyleProperty, typeof(ToggleButton));
            r.Click += (_, _) => Use(() => _s.Look = key);
            _fill.Add(() => r.IsChecked = _s.Look == key);
            row.Children.Add(r);
        }
        return row;
    }

    UIElement MainColor()
    {
        var row = new WrapPanel();
        foreach (var (name, color) in Mains)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            var r = new RadioButton { GroupName = "main", ToolTip = name, Padding = new Thickness(5), Margin = new Thickness(0, 0, 6, 6), Content = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = brush } };
            r.SetResourceReference(StyleProperty, typeof(ToggleButton));
            r.Click += (_, _) => Use(() => _s.MainColor = color);
            _fill.Add(() => r.IsChecked = string.Equals(_s.MainColor, color, StringComparison.OrdinalIgnoreCase));
            row.Children.Add(r);
        }
        var own = new Views.ColorPicker(Theme.MainOf(_s), swatches: false) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 24, 0) };
        // The whole program follows the slider while it moves; it's only saved when it's let go.
        own.Changed += c => { if (!_filling && c is { } v) Theme.SetMain(v); };
        own.Done += () => { if (own.Color is { } v) Use(() => _s.MainColor = $"#{v:X6}"); };
        _fill.Add(() => own.Color = Theme.MainOf(_s));
        // What it looks like on a button, on a picked thing and in words.
        static Border Show(string text, Brush back, Brush ink, Brush edge) => new()
        {
            Background = back, BorderBrush = edge, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock { Text = text, Foreground = ink, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
        };
        var sample = new StackPanel { Width = 120, VerticalAlignment = VerticalAlignment.Center, Children = { Show("Button", Theme.Main, Theme.OnMain, Theme.Main), Show("Picked", Theme.MainSoft, Theme.Ink, Theme.Main), Show("Open tab", Brushes.Transparent, Theme.MainInk, Brushes.Transparent) } };
        return new StackPanel { Children = { row, new TextBlock { Text = "Or make your own:", Margin = new Thickness(0, 4, 0, 6), Foreground = Theme.Gray }, new WrapPanel { Children = { own, sample } } } };
    }

    UIElement FontBox()
    {
        // Only fonts where every letter is equally wide: that's what lines code up.
        var names = new[] { "Consolas", "Cascadia Code", "Cascadia Mono", "Courier New", "Lucida Console", "JetBrains Mono", "Fira Code", "Source Code Pro" };
        var have = Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var box = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = names.Where(have.Contains).ToList() };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string f) Use(() => _s.TextFont = f); };
        _fill.Add(() => box.SelectedItem = _s.TextFont);
        return box;
    }
}
