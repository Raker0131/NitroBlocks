using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Game;
using NitroBlocks.Services;

namespace NitroBlocks.Dialogs;

// The Studio's windows for the NitroBlocks Community site:
//   CommunitySignIn   name, password and the site's address (the password is sent once; only the site's key is kept)
//   ShareWindow       File › Share Online: title, instructions, then builds the game and sends the .nds and the project
//   BrowseWindow      File › Browse Online Games: lists games with their pictures; Open puts one in the Code tab to change
// Share Online decides by the project's OnlineId: your own game is updated, someone else's becomes a remix that credits it.

static class CommunityLook
{
    public static TextBlock Text(string s, double size = 12, bool bold = false, Brush? color = null) => new()
    {
        Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
        Foreground = color ?? (Brush)Application.Current.FindResource(SystemColors.ControlTextBrushKey),
    };

    public static Brush Soft => Theme.Tone(0x6B7180);
    public static Brush Bad => Theme.Tone(0xC0261C);

    public static Button Btn(string text, bool main = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };
        if (main) { b.Background = Theme.Main; b.Foreground = Theme.OnMain; b.FontWeight = FontWeights.SemiBold; }
        return b;
    }

    public static Window Dress(Window w, Window? owner, string title)
    {
        Theme.DressEarly(w);
        w.Owner = owner;
        w.Title = title;
        w.WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        w.ShowInTaskbar = false;
        w.FontFamily = new FontFamily("Segoe UI");
        w.FontSize = 12;
        return w;
    }

    public static void OpenInBrowser(string url)
    {
        if (!url.StartsWith("http://") && !url.StartsWith("https://")) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}

/// <summary>Sign in to the community site from the Studio.</summary>
public sealed class CommunitySignIn : Window
{
    readonly TextBox _name = new() { Padding = new Thickness(4), MaxLength = 20 };
    readonly PasswordBox _pass = new() { Padding = new Thickness(4) };
    readonly TextBox _site = new() { Padding = new Thickness(4) };
    readonly TextBlock _error = CommunityLook.Text("", 12, false, CommunityLook.Bad);
    readonly Button _go = CommunityLook.Btn("Sign in", true);
    readonly Community _c;

    /// <summary>For tests: types these and presses Sign in as soon as the window is open.</summary>
    internal static (string Name, string Password)? AutoFill;
    internal static Action<CommunitySignIn>? Shown;
    internal string ErrorText => _error.Text;

    CommunitySignIn(Window? owner, Community c, AppSettings settings)
    {
        _c = c;
        CommunityLook.Dress(this, owner, "Sign in to NitroBlocks Community");
        SizeToContent = SizeToContent.Height; Width = 380; ResizeMode = ResizeMode.NoResize;
        _name.Text = settings.CommunityName ?? "";
        _site.Text = settings.CommunitySite;
        var join = new TextBlock { Margin = new Thickness(0, 10, 0, 0) };
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Make an account on the website"));
        link.Click += (_, _) => CommunityLook.OpenInBrowser(_site.Text.TrimEnd('/') + "/#/join");
        join.Inlines.Add("No account yet? "); join.Inlines.Add(link);
        var cancel = CommunityLook.Btn("Cancel"); cancel.IsCancel = true;
        _go.IsDefault = true;
        _go.Click += async (_, _) => await Go(settings);
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                CommunityLook.Text("Sign in with your NitroBlocks Community name and password. The Studio keeps only a key from the site, never your password.", 12, false, CommunityLook.Soft),
                Label("Name"), _name, Label("Password"), _pass,
                Label("Site address"), _site,
                join, _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { _go, cancel } },
            },
        };
        Loaded += async (_, _) =>
        {
            (_name.Text.Length == 0 ? (Control)_name : _pass).Focus();
            Shown?.Invoke(this);
            if (AutoFill is { } a) { _name.Text = a.Name; _pass.Password = a.Password; await Go(settings); }
        };
    }

    static TextBlock Label(string s) => new() { Text = s, Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold };

    async Task Go(AppSettings settings)
    {
        var site = _site.Text.Trim().TrimEnd('/');
        if (!Uri.TryCreate(site, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) { _error.Text = "The site address should start with http:// or https://"; return; }
        settings.CommunitySite = site;
        _go.IsEnabled = false; _error.Text = "";
        try
        {
            await _c.SignIn(_name.Text.Trim(), _pass.Password);
            DialogResult = true;
        }
        catch (CommunityError ex) { _error.Text = ex.Message; _go.IsEnabled = true; }
    }

    /// <summary>Signs in if needed. False if the person gave up.</summary>
    public static async Task<bool> Ensure(Window? owner, Community c, AppSettings settings)
    {
        if (c.SignedIn)
        {
            try { if (await c.StillSignedIn()) return true; }
            catch (CommunityError ex) { MessageBox.Show(owner!, ex.Message, "NitroBlocks Community", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        }
        return new CommunitySignIn(owner, c, settings).ShowDialog() == true;
    }
}

/// <summary>File › Share Online.</summary>
public sealed class ShareWindow : Window
{
    readonly TextBox _title = new() { Padding = new Thickness(4), MaxLength = 80 };
    readonly TextBox _about = new() { Padding = new Thickness(4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, MaxLength = 4000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly RadioButton _update = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly RadioButton _asNew = new() { Content = "Share it as a new game", Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock _what = CommunityLook.Text("", 12);
    readonly TextBlock _error = CommunityLook.Text("", 12, false, CommunityLook.Bad);
    readonly Button _go = CommunityLook.Btn("Share", true);
    readonly GameProject _project;
    readonly Func<BuildResult?> _build;
    readonly Community _c;
    OnlineGame? _from;

    /// <summary>The id the game got on the site after sharing.</summary>
    public long? SharedId { get; private set; }

    /// <summary>For tests: press Share as soon as the window knows what it's sharing.</summary>
    internal static bool AutoShare;
    internal static Action<ShareWindow>? Shown;

    ShareWindow(Window? owner, Community c, GameProject project, Func<BuildResult?> build)
    {
        _c = c; _project = project; _build = build;
        CommunityLook.Dress(this, owner, "Share Online");
        SizeToContent = SizeToContent.Height; Width = 460; ResizeMode = ResizeMode.NoResize;
        _title.Text = project.Title;
        var cancel = CommunityLook.Btn("Cancel"); cancel.IsCancel = true;
        _go.IsDefault = true;
        _go.Click += async (_, _) => await Go();
        _update.Visibility = _asNew.Visibility = Visibility.Collapsed;
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                CommunityLook.Text($"Signed in to {c.Site} as {c.Name}.", 12, false, CommunityLook.Soft),
                _what, _update, _asNew,
                Label("Title"), _title,
                Label("Instructions (how to play)"), _about,
                CommunityLook.Text("The Studio builds the game and sends both the game (.nds) and this project, so others can play it and remix it. Don't put your real name, school or photos in it.", 11, false, CommunityLook.Soft),
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { _go, cancel } },
            },
        };
        Loaded += async (_, _) => { await FindOrigin(); Shown?.Invoke(this); if (AutoShare) await Go(); };
    }

    static TextBlock Label(string s) => new() { Text = s, Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold };

    /// <summary>Looks up the game this project came from (OnlineId): ours means update it, someone else's means a remix.</summary>
    async Task FindOrigin()
    {
        _what.Margin = new Thickness(0, 8, 0, 0);
        if (_project.OnlineId is not long id) { _what.Text = "This game will be new on the site."; return; }
        _go.IsEnabled = false;
        try { _from = await _c.Game(id); }
        catch (CommunityError ex) { _error.Text = ex.Message; }
        _go.IsEnabled = true;
        if (_from == null) { _what.Text = "This game will be new on the site."; return; }
        if (_from.Mine)
        {
            _what.Text = $"This is your game “{_from.Title}” on the site.";
            _update.Content = "Update it (people see the new version)";
            _update.IsChecked = true;
            _update.Visibility = _asNew.Visibility = Visibility.Visible;
            _about.Text = _from.About;
            _title.Text = _from.Title;
        }
        else _what.Text = $"This will be a remix of “{_from.Title}” by {_from.Owner}. Your page will credit them.";
    }

    async Task Go()
    {
        _error.Text = "";
        if (_title.Text.Trim().Length == 0) { _error.Text = "Give your game a title."; return; }
        _go.IsEnabled = false; _go.Content = "Building…";
        var built = _build();
        if (built == null) { _go.IsEnabled = true; _go.Content = "Share"; _error.Text = "The game couldn't be built, so it can't be shared yet."; return; }
        _go.Content = "Sending…";
        long? update = _from is { Mine: true } && _update.IsChecked == true ? _from.Id : null;
        long? remixOf = _from is { Mine: false } ? _from.Id : null;
        try
        {
            var copy = _project.Copy();
            copy.OnlineId = null;   // the site adds it to downloads itself
            long id = await _c.Share(_title.Text.Trim(), _about.Text, built.Rom, copy.ToBytes(), update, remixOf);
            SharedId = id;
            DialogResult = true;
        }
        catch (CommunityError ex) { _error.Text = ex.Message; _go.IsEnabled = true; _go.Content = "Share"; }
    }

    /// <summary>Shares the project; returns the game's id on the site, or null.</summary>
    public static long? Run(Window? owner, Community c, GameProject project, Func<BuildResult?> build)
    {
        var w = new ShareWindow(owner, c, project, build);
        return w.ShowDialog() == true ? w.SharedId : null;
    }
}

/// <summary>File › Browse Online Games: pick a game from the site and open it in the Studio.</summary>
public sealed class BrowseWindow : Window
{
    readonly Community _c;
    readonly WrapPanel _grid = new();
    readonly ComboBox _sort = new() { Width = 130, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBox _search = new() { Width = 200, Padding = new Thickness(3) };
    readonly CheckBox _mine = new() { Content = "Only my games", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly TextBlock _status = CommunityLook.Text("", 12, false, CommunityLook.Soft);
    readonly Button _more = CommunityLook.Btn("Show more");
    int _page;

    /// <summary>The project picked to open, or null.</summary>
    public GameProject? Picked { get; private set; }

    internal static Action<BrowseWindow>? Shown;
    /// <summary>Tests: how many games are in the window now.</summary>
    internal int Count => _grid.Children.Count;

    BrowseWindow(Window? owner, Community c)
    {
        _c = c;
        CommunityLook.Dress(this, owner, "Browse Online Games – NitroBlocks Community");
        Width = 860; Height = 620; MinWidth = 500; MinHeight = 400;
        foreach (var s in new[] { "Newest", "Most loved", "Most played" }) _sort.Items.Add(s);   // (a GitHub gallery sorts the last two by remixes)
        _sort.SelectedIndex = 0;
        _sort.SelectionChanged += async (_, _) => await Reload();
        _mine.Visibility = c.SignedIn || c.GitHubName != null ? Visibility.Visible : Visibility.Collapsed;
        _mine.Click += async (_, _) => await Reload();
        var find = CommunityLook.Btn("Search");
        find.Click += async (_, _) => await Reload();
        _search.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Reload(); };
        var web = CommunityLook.Btn("Open the website");
        web.Click += (_, _) => CommunityLook.OpenInBrowser(c.Site + "/#/explore");
        _more.Click += async (_, _) => { _page++; await Load(); };
        _more.Visibility = Visibility.Collapsed;
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        var bar = new DockPanel { Margin = new Thickness(12, 12, 12, 6) };
        DockPanel.SetDock(web, Dock.Right);
        bar.Children.Add(web);
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _sort, _search, find, _mine } });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Margin = new Thickness(8), Children = { _grid, _more } } };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        var foot = new Border { Padding = new Thickness(12, 6, 12, 10), Child = _status };
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(foot); root.Children.Add(scroll);
        Content = root;
        Loaded += async (_, _) => { await Reload(); Shown?.Invoke(this); };
    }

    async Task Reload() { _page = 0; _grid.Children.Clear(); await Load(); }

    async Task Load()
    {
        _status.Text = "Loading…";
        try
        {
            string sort = _sort.SelectedIndex switch { 1 => "loved", 2 => "views", _ => "new" };
            var (games, more) = await _c.List(sort, _search.Text, _mine.IsChecked == true ? _c.Name ?? _c.GitHubName : null, _page);
            foreach (var g in games) _grid.Children.Add(Card(g));
            _more.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            _status.Text = _grid.Children.Count == 0 ? "No games found." : $"{_grid.Children.Count} games from {_c.Site}. Click a game to open it in the Studio and change it.";
        }
        catch (CommunityError ex) { _status.Text = ex.Message; _status.Foreground = CommunityLook.Bad; }
    }

    FrameworkElement Card(OnlineGame g)
    {
        var pic = new Image { Width = 180, Height = 135, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.NearestNeighbor);
        _ = LoadPicture(pic, g);
        var open = CommunityLook.Btn("Open", true); open.Margin = new Thickness(0);
        var page = CommunityLook.Btn("Web page"); page.Margin = new Thickness(6, 0, 0, 0);
        open.Click += async (_, _) => await Open(g, open);
        page.Click += (_, _) => CommunityLook.OpenInBrowser(_c.PageOf(g));
        var card = new Border
        {
            Width = 196, Margin = new Thickness(6), Padding = new Thickness(8), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1), BorderBrush = Theme.Tone(0xE3E5EA),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = Theme.Tone(0x2A2D36), Child = pic, Height = 135 },
                    new TextBlock { Text = g.Title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = g.Title },
                    CommunityLook.Text($"by {g.Owner}", 11, false, CommunityLook.Soft),
                    CommunityLook.Text((g.Key != null ? g.Added : $"♥ {g.Likes}  ▶ {g.Views}") + (g.Remixes > 0 ? $"  ⑂ {g.Remixes}" : ""), 11, false, CommunityLook.Soft),
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { open, page } },
                },
            },
        };
        return card;
    }

    async Task LoadPicture(Image pic, OnlineGame g)
    {
        try
        {
            var bytes = await _c.Thumbnail(g);
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(bytes); bmp.EndInit();
            bmp.Freeze();
            pic.Source = bmp;
        }
        catch { }   // no picture: the dark box stays
    }

    async Task Open(OnlineGame g, Button b)
    {
        b.IsEnabled = false; b.Content = "Downloading…";
        try
        {
            var p = GameProject.FromBytes(await _c.Project(g));
            if (g.Key != null) p.GalleryId = g.Key; else p.OnlineId = g.Id;
            Picked = p;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is CommunityError or InvalidDataException)
        {
            b.IsEnabled = true; b.Content = "Open";
            MessageBox.Show(this, ex.Message, "Couldn't open the game", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Lets the person pick a game; returns its project (with OnlineId), or null.</summary>
    public static GameProject? Run(Window? owner, Community c)
    {
        var w = new BrowseWindow(owner, c);
        return w.ShowDialog() == true ? w.Picked : null;
    }

    /// <summary>For tests: opens the first game shown, like pressing its Open button.</summary>
    internal async Task OpenFirst()
    {
        if (_grid.Children.Count == 0) return;
        var card = (StackPanel)((Border)_grid.Children[0]).Child;
        var open = (Button)((StackPanel)card.Children[^1]).Children[0];
        var g = (await _c.List("new", null, null, 0)).Games[0];
        await Open(g, open);
    }
}

/// <summary>
/// File › Share Online when the address is a GitHub game gallery: there's no server to send to, so this makes the game's
/// folder (game.nds, project.nbgame, info.json) in Documents\NitroBlocks Shares and opens GitHub's upload page for it.
/// The person drags the files there and proposes the change (a pull request); a maintainer approves it.
/// Your own game (same GitHub name as its author) keeps its folder, so it's an update; anyone else's becomes a remix.
/// </summary>
public sealed class GalleryShareWindow : Window
{
    readonly TextBox _github = new() { Padding = new Thickness(4), MaxLength = 39 };
    readonly TextBox _title = new() { Padding = new Thickness(4), MaxLength = 80 };
    readonly TextBox _about = new() { Padding = new Thickness(4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 100, MaxLength = 4000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBlock _what = CommunityLook.Text("", 12);
    readonly TextBlock _error = CommunityLook.Text("", 12, false, CommunityLook.Bad);
    readonly Button _go = CommunityLook.Btn("Make the files", true);
    readonly GameProject _project;
    readonly Func<BuildResult?> _build;
    readonly GalleryIndex _gallery;
    readonly AppSettings _settings;
    readonly OnlineGame? _from;

    /// <summary>The folder the files were put in.</summary>
    public string? Folder { get; private set; }
    /// <summary>The GitHub page that was opened for uploading them.</summary>
    public string? UploadPage { get; private set; }

    /// <summary>For tests: the GitHub name to type, and press the button as soon as the window is open. Pages aren't opened then.</summary>
    internal static string? AutoShareAs;
    internal static string? FolderForTest;
    internal static Action<GalleryShareWindow>? Shown;

    GalleryShareWindow(Window? owner, GameProject project, Func<BuildResult?> build, GalleryIndex gallery, AppSettings settings)
    {
        _project = project; _build = build; _gallery = gallery; _settings = settings;
        CommunityLook.Dress(this, owner, "Share Online (GitHub gallery)");
        SizeToContent = SizeToContent.Height; Width = 470; ResizeMode = ResizeMode.NoResize;
        _github.Text = settings.CommunityGitHubName ?? "";
        _title.Text = project.Title;
        _from = project.GalleryId is { } id ? gallery.Games.FirstOrDefault(g => g.Key == id) : null;
        if (_from != null) { _about.Text = _from.About; }
        _github.TextChanged += (_, _) => Explain();
        var cancel = CommunityLook.Btn("Cancel"); cancel.IsCancel = true;
        _go.IsDefault = true;
        _go.Click += (_, _) => Go();
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                CommunityLook.Text("Games are shared through GitHub. The Studio makes your game's files, then opens GitHub so you can send them. A maintainer approves new games before they show up.", 12, false, CommunityLook.Soft),
                Label("Your GitHub name"), _github,
                _what,
                Label("Title"), _title,
                Label("Instructions (how to play)"), _about,
                CommunityLook.Text("Don't put your real name, school or photos in it. Only share your own games or remixes.", 11, false, CommunityLook.Soft),
                _error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { _go, cancel } },
            },
        };
        Explain();
        Loaded += (_, _) =>
        {
            (_github.Text.Length == 0 ? _github : _title).Focus();
            Shown?.Invoke(this);
            if (AutoShareAs != null) { _github.Text = AutoShareAs; Go(); }
        };
    }

    static TextBlock Label(string s) => new() { Text = s, Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold };

    bool Mine => _from != null && _from.Owner.Equals(_github.Text.Trim(), StringComparison.OrdinalIgnoreCase);

    void Explain()
    {
        _what.Margin = new Thickness(0, 8, 0, 0);
        _what.Text = _from == null ? "This will be a new game in the gallery."
            : Mine ? $"This is your game “{_from.Title}”: sharing it again updates it."
            : $"This will be a remix of “{_from.Title}” by {(_from.Owner.Length > 0 ? _from.Owner : "NitroBlocks")}. Its page will link back to it.";
    }

    /// <summary>A folder name for the game: small letters, numbers and -, not used by anyone else's game.</summary>
    internal static string FolderName(string title, IEnumerable<string> taken)
    {
        var s = new string(title.ToLowerInvariant().Select(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : '-').ToArray());
        s = System.Text.RegularExpressions.Regex.Replace(s, "-+", "-").Trim('-');
        if (s.Length < 2) s = "game-" + s;
        if (s.Length > 36) s = s[..36].TrimEnd('-');
        var used = taken.ToHashSet();
        string name = s;
        for (int n = 2; used.Contains(name); n++) name = $"{s}-{n}";
        return name;
    }

    void Go()
    {
        _error.Text = "";
        var who = _github.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(who, "^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")) { _error.Text = "Type your GitHub name (letters, numbers and -). No account yet? Make one at github.com."; return; }
        if (_title.Text.Trim().Length == 0) { _error.Text = "Give your game a title."; return; }
        if (_gallery.Repo.Length == 0) { _error.Text = "This gallery doesn't say which GitHub repository it belongs to."; return; }
        _settings.CommunityGitHubName = who;
        _settings.Save();
        _go.IsEnabled = false; _go.Content = "Building…";
        var built = _build();
        _go.IsEnabled = true; _go.Content = "Make the files";
        if (built == null) { _error.Text = "The game couldn't be built, so it can't be shared yet."; return; }

        string folder = Mine ? _from!.Key! : FolderName(_title.Text, _gallery.Games.Select(g => g.Key!));
        var copy = _project.Copy();
        copy.OnlineId = null; copy.GalleryId = null;   // the gallery writes it in when people download it
        var info = new System.Text.Json.Nodes.JsonObject
        {
            ["title"] = _title.Text.Trim(),
            ["author"] = who,
            ["about"] = _about.Text.Trim(),
            ["remixOf"] = _from != null && !Mine ? _from.Key : null,
            ["added"] = Mine && _from!.Added.Length > 0 ? _from.Added : DateTime.Now.ToString("yyyy-MM-dd"),
        };
        var root = FolderForTest ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NitroBlocks Shares");
        var dir = Path.Combine(root, folder);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "game.nds"), built.Rom);
            File.WriteAllBytes(Path.Combine(dir, "project.nbgame"), copy.ToBytes());
            File.WriteAllText(Path.Combine(dir, "info.json"), info.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _error.Text = "Couldn't write the files: " + ex.Message; return; }
        Folder = dir;
        UploadPage = $"{_gallery.Repo}/upload/main/community/games/{folder}";
        if (AutoShareAs == null)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); } catch { }
            CommunityLook.OpenInBrowser(UploadPage);
        }
        DialogResult = true;
    }

    /// <summary>Makes the files and opens GitHub; returns the folder, or null.</summary>
    public static GalleryShareWindow? Run(Window? owner, GameProject project, Func<BuildResult?> build, GalleryIndex gallery, AppSettings settings)
    {
        var w = new GalleryShareWindow(owner, project, build, gallery, settings);
        return w.ShowDialog() == true ? w : null;
    }
}
