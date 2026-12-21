using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Images;
using NitroBlocks.Views;

namespace NitroBlocks.Library;

/// <summary>What the library window is choosing.</summary>
public enum LibraryKind { Sprite, Costume, Sound }

/// <summary>
/// The library: a search box, a row of category buttons and a grid of tiles. Pointing at a sprite plays its looks;
/// a sound's round button plays it. Clicking a tile chooses it and closes the window.
/// </summary>
public sealed class LibraryWindow : Window
{
    /// <summary>One tile: what it shows, the words searched, and what choosing it gives.</summary>
    sealed record Item(string Name, string Category, Func<int, ImageSource>? Picture, int Looks, LibrarySound? Sound, object Value);

    readonly LibraryKind _kind;
    readonly List<Item> _items;
    readonly WrapPanel _grid = new() { Margin = new Thickness(10, 4, 10, 10) };
    readonly TextBox _search = new() { Padding = new Thickness(30, 6, 8, 6), FontSize = 14, BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center };
    readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 6) };
    readonly TextBlock _empty = new() { Text = "Nothing here has that name.", FontSize = 14, Margin = new Thickness(16), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(260) };
    string _category = "All";
    Button? _playing;

    /// <summary>What was chosen: a LibrarySprite, a LibraryCostume or a LibrarySound.</summary>
    public object? Chosen { get; private set; }

    /// <summary>For the self-test: called once the window is up.</summary>
    internal static Action<LibraryWindow>? Shown;

    public LibraryWindow(Window? owner, LibraryKind kind)
    {
        _kind = kind;
        Owner = owner;
        Title = kind switch { LibraryKind.Sprite => "Choose a Sprite", LibraryKind.Costume => "Choose a Costume", _ => "Choose a Sound" };
        Width = 900; Height = 640; MinWidth = 520; MinHeight = 380;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        Background = Theme.Tone(0xF2F4F8);
        Theme.DressEarly(this);

        _items = kind switch
        {
            LibraryKind.Sprite => SpriteLibrary.All.Select(s => new Item(s.Name, s.Category, i => Pic(s.Picture(i)), s.Looks.Count, null, s)).ToList(),
            LibraryKind.Costume => SpriteLibrary.All.SelectMany(s => s.Looks.Select((l, i) => new Item(s.Looks.Count == 1 ? s.Name : l.Name, s.Category, _ => Pic(s.Picture(i)), 1, null, new LibraryCostume(s, i)))).ToList(),
            _ => SoundLibrary.All.Select(s => new Item(s.Name, s.Category, null, 1, s, s)).ToList(),
        };

        // ---- top: the title and the search box
        var head = new DockPanel { Background = Theme.Main, LastChildFill = true };
        var back = new Button { Content = new TextBlock { Text = "\uE72B", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 }, Width = 44, Height = 44, Background = Brushes.Transparent, Foreground = Theme.OnMain, BorderThickness = new Thickness(0), Template = Looks.Flat, Tag = new CornerRadius(0), Cursor = Cursors.Hand, ToolTip = "Back (nothing is added)" };
        back.Click += (_, _) => Close();
        DockPanel.SetDock(back, Dock.Left);
        head.Children.Add(back);
        head.Children.Add(new TextBlock { Text = Title, Foreground = Theme.OnMain, FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 44, 0) });

        var searchBox = new Grid { Width = 260, Margin = new Thickness(10, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        searchBox.Children.Add(_search);
        searchBox.Children.Add(new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = Theme.Tone(0x808080), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
        var hint = new TextBlock { Text = "Search", Foreground = Theme.Tone(0x9098A8), FontSize = 14, Margin = new Thickness(31, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        searchBox.Children.Add(hint);
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Fill(); };

        // ---- category buttons
        var cats = new[] { "All" }.Concat(kind == LibraryKind.Sound ? SoundLibrary.Categories : SpriteLibrary.Categories);
        foreach (var c in cats)
        {
            var chip = new Button { Content = new TextBlock { Text = c, Margin = new Thickness(15, 5, 15, 6) }, Uid = c, Margin = new Thickness(0, 0, 6, 0), FontSize = 13, Cursor = Cursors.Hand, Template = Looks.Flat, Tag = new CornerRadius(15), BorderThickness = new Thickness(1) };
            chip.Click += (_, _) => { _category = c; Chips(); Fill(); };
            _chips.Children.Add(chip);
        }
        Chips();

        var scroll = new ScrollViewer { Content = new StackPanel { Children = { _grid, _empty } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var top = new StackPanel { Children = { head, searchBox, new ScrollViewer { Content = _chips, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(scroll);
        Content = root;

        _anim.Tick += (_, _) => Step();
        Loaded += (_, _) => { _search.Focus(); Fill(); Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Shown?.Invoke(this)); };
        Closed += (_, _) => { _anim.Stop(); if (_playing != null) AudioPlayer.Stop(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        AudioPlayer.Stopped += PlayStopped;
        Closed += (_, _) => AudioPlayer.Stopped -= PlayStopped;
    }

    static ImageSource Pic(Nds.Img img) => ImageRenderer.ToBitmap(img);

    void Chips()
    {
        foreach (Button b in _chips.Children)
        {
            bool on = b.Uid == _category;
            b.Background = on ? Theme.Main : Theme.Tone(0xFFFFFF);
            b.Foreground = on ? Theme.OnMain : Theme.Tone(0x303648);
            b.BorderBrush = on ? Theme.Main : Theme.Tone(0xC8CCD8);
        }
    }

    /// <summary>The tiles that match the category and the search words.</summary>
    IEnumerable<Item> Matching()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _items.Where(i => (_category == "All" || i.Category == _category) && words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || i.Category.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    void Fill()
    {
        _grid.Children.Clear();
        foreach (var it in Matching()) _grid.Children.Add(Tile(it));
        _empty.Visibility = _grid.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static readonly Dictionary<string, uint> SoundColors = new()
    {
        ["Game"] = 0xE0507A, ["Instruments"] = 0x8A5AD8, ["Drums"] = 0xE8823A, ["Nature"] = 0x48A860, ["Machines"] = 0x5A7AA8, ["Tunes"] = 0x2E9AC8,
    };
    static readonly Dictionary<string, string> SoundGlyphs = new()
    {
        ["Game"] = "\uE7FC", ["Instruments"] = "\uEC4F", ["Drums"] = "\uE8D6", ["Nature"] = "\uE9CA", ["Machines"] = "\uE945", ["Tunes"] = "\uE8D6",
    };

    FrameworkElement Tile(Item it)
    {
        var box = new Grid { Width = 64, Height = 64, Margin = new Thickness(0, 6, 0, 2) };
        Image? img = null;
        if (it.Picture != null)
        {
            img = new Image { Source = it.Picture(0), Width = 64, Height = 64, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            box.Children.Add(img);
        }
        else
        {
            uint c = SoundColors.GetValueOrDefault(it.Category, 0x808080u);
            box.Children.Add(new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Background = Art.B(c), Child = new TextBlock { Text = SoundGlyphs.GetValueOrDefault(it.Category, "\uE767"), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 24, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        }
        var name = new TextBlock { Text = it.Name, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100, FontSize = 12.5, Foreground = Theme.Tone(0x303648) };
        var stack = new StackPanel { Children = { box, name } };
        if (it.Looks > 1) stack.Children.Add(new TextBlock { Text = $"{it.Looks} costumes", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 10.5, Foreground = Theme.Tone(0x8088A0) });
        var tile = new Button
        {
            Width = 112, Height = 122, Margin = new Thickness(5), Content = stack, Background = Theme.Tone(0xFFFFFF), BorderBrush = Theme.Tone(0xD8DCE6), BorderThickness = new Thickness(1),
            Template = Looks.Flat, Tag = new CornerRadius(10), Cursor = Cursors.Hand, VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = _kind switch { LibraryKind.Sprite => $"Add {it.Name} (pictures only, no code)", LibraryKind.Costume => $"Add {it.Name} to this sprite's costumes", _ => $"Add the {it.Name} sound" },
        };
        tile.Click += (_, _) => Choose(it.Value);
        tile.MouseEnter += (_, _) => tile.BorderBrush = Theme.Main;
        tile.MouseLeave += (_, _) => tile.BorderBrush = Theme.Tone(0xD8DCE6);

        if (img != null && it.Looks > 1)
        {
            // Pointing at a sprite plays its costumes, like an animation.
            tile.MouseEnter += (_, _) => { _hover = (img, it, 0); _anim.Start(); };
            tile.MouseLeave += (_, _) => { _anim.Stop(); img.Source = it.Picture!(0); _hover = null; };
        }
        if (it.Sound is { } snd)
        {
            var play = new Button
            {
                Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0),
                Background = Theme.Main, Foreground = Theme.OnMain, BorderThickness = new Thickness(0), Template = Looks.Flat, Tag = new CornerRadius(14), Cursor = Cursors.Hand,
                Content = new TextBlock { Text = "\uE768", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12 }, ToolTip = "Play it",
            };
            play.Click += (_, e) => { e.Handled = true; Play(play, snd); };
            var g = new Grid { Children = { tile, play } };
            return g;
        }
        return tile;
    }

    (Image Img, Item It, int Look)? _hover;

    void Step()
    {
        if (_hover is not { } h) return;
        int next = (h.Look + 1) % h.It.Looks;
        h.Img.Source = h.It.Picture!(next);
        _hover = (h.Img, h.It, next);
    }

    void Play(Button b, LibrarySound s)
    {
        bool same = _playing == b && (PlayHook != null || AudioPlayer.IsPlaying);
        if (_playing != null) Unplay(_playing);
        AudioPlayer.Stop();
        if (same) return;
        if (PlayHook != null) PlayHook(s.Audio); else AudioPlayer.Play(s.Audio);
        _playing = b;
        ((TextBlock)b.Content).Text = "\uE71A";
        b.ToolTip = "Stop";
        PlayedForTest = s.Name;
    }

    void Unplay(Button b)
    {
        ((TextBlock)b.Content).Text = "\uE768";
        b.ToolTip = "Play it";
        if (_playing == b) _playing = null;
    }

    void PlayStopped() => Dispatcher.BeginInvoke(() =>
    {
        if (_playing != null && !AudioPlayer.IsPlaying) Unplay(_playing);
    });

    void Choose(object v)
    {
        Chosen = v;
        DialogResult = true;
    }

    /// <summary>Opens the library and gives back what was chosen, or null.</summary>
    public static object? Ask(Window? owner, LibraryKind kind)
    {
        var w = new LibraryWindow(owner, kind);
        return w.ShowDialog() == true ? w.Chosen : null;
    }

    // ---- for the self-test
    /// <summary>Plays instead of the speakers (the self-test makes no noise).</summary>
    internal static Action<Audio>? PlayHook;
    internal string? PlayedForTest;
    internal int TilesForTest => _grid.Children.Count;
    internal string[] NamesForTest => Matching().Select(i => i.Name).ToArray();
    internal void SearchForTest(string text) => _search.Text = text;
    internal void CategoryForTest(string c) { _category = c; Chips(); Fill(); }
    internal void ChooseForTest(string name) => Choose(Matching().First(i => i.Name == name).Value);
    readonly Dictionary<string, Button> _testButtons = new();
    internal void PlayForTest(string name)
    {
        if (!_testButtons.TryGetValue(name, out var b)) _testButtons[name] = b = new Button { Content = new TextBlock() };
        Play(b, SoundLibrary.All.First(s => s.Name == name));
    }
    internal void HoverForTest(int tile, int steps)
    {
        var b = _grid.Children[tile] is Grid g ? (Button)g.Children[0] : (Button)_grid.Children[tile];
        b.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        for (int i = 0; i < steps; i++) Step();
    }
}

/// <summary>One costume of a library sprite.</summary>
public sealed record LibraryCostume(LibrarySprite Sprite, int Look)
{
    public Game.Costume Make() => Sprite.MakeCostume(Look);
}
