using System.IO;
using System.Text.Json;

namespace NitroBlocks.Services;

/// <summary>User preferences, stored in %APPDATA%\NitroBlocksStudio\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>When true (test runs), settings are never written to disk.</summary>
    public static bool ReadOnly { get; set; }

    public List<string> RecentFiles { get; set; } = new();
    public bool WordWrap { get; set; }
    public bool ShowWhitespace { get; set; }
    public bool ShowBlocksPanel { get; set; } = true;
    public bool ShowEmulatorPanel { get; set; } = true;
    public bool ShowToolbar { get; set; } = true;
    public bool ShowStatusBar { get; set; } = true;

    /// <summary>"Light", "Dark", or "Windows" to do the same as Windows.</summary>
    public string Look { get; set; } = "Light";
    /// <summary>The color of tabs, buttons and whatever is picked.</summary>
    public string MainColor { get; set; } = "#FF4C4C";
    /// <summary>From older versions, where it only colored the stripe on the tab.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Accent { get; set; }
    /// <summary>Size of the whole window in percent.</summary>
    public int Scale { get; set; } = 100;
    public int ToolIconSize { get; set; } = 16;
    public int TabSize { get; set; } = 12;
    public int TextSize { get; set; } = 13;
    public string TextFont { get; set; } = "Consolas";
    public bool LineNumbers { get; set; } = true;
    public bool CurrentLine { get; set; } = true;
    public int TabWidth { get; set; } = 4;
    public bool TabsAsSpaces { get; set; }

    /// <summary>Changed blocks go into the running game right away.</summary>
    public bool LiveBlocks { get; set; } = true;

    /// <summary>The NitroBlocks Community site's address (File › Share Online, Browse Online Games).</summary>
    public string CommunitySite { get; set; } = Gallery;
    /// <summary>The NitroBlocks game gallery on GitHub (the repository's GitHub Pages website).</summary>
    public const string Gallery = "https://raker0131.github.io/NitroBlocks";
    /// <summary>What CommunitySite was before there was a gallery: a site on your own PC.</summary>
    const string OldDefault = "http://localhost:5080";
    /// <summary>Who is signed in to the site from this Studio, and the key the site gave for it (never the password).</summary>
    public string? CommunityName { get; set; }
    public string? CommunityToken { get; set; }
    /// <summary>The GitHub name games are shared under, when the address is a GitHub game gallery.</summary>
    public string? CommunityGitHubName { get; set; }
    /// <summary>"Sign in with GitHub": GitHub's key, locked with Windows' encryption for this Windows user (see GitHubShare), and the account's number.</summary>
    public string? CommunityGitHubKey { get; set; }
    public long? CommunityGitHubId { get; set; }

    /// <summary>The emulator's memory card is in the slot. See <see cref="CardFolder"/>.</summary>
    public bool CardIn { get; set; } = true;
    /// <summary>Games with microphone blocks may listen to the PC's microphone.</summary>
    public bool EmulatorMic { get; set; } = true;

    /// <summary>Keys that were changed: "1A" is the first player's A button. See <see cref="Services.PlayKeys"/>.</summary>
    public Dictionary<string, string> PlayKeys { get; set; } = new();
    /// <summary>Controller buttons that were changed.</summary>
    public Dictionary<string, string> PlayPad { get; set; } = new();

    /// <summary>Where the window was when it didn't fill the screen: left, top, width, height.</summary>
    public double[]? Window { get; set; }
    /// <summary>It filled the whole screen.</summary>
    public bool WindowFilled { get; set; }
    /// <summary>Where the bars between the parts were dragged. See <see cref="Services.Panes"/>.</summary>
    public Dictionary<string, double[]> Panes { get; set; } = new();

    static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    /// <summary>Everything in the Settings window goes back to how it was at first. Recent files and how the window is arranged stay.</summary>
    public void ResetLook()
    {
        var fresh = new AppSettings();
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && p.GetMethod!.IsStatic == false && p.Name is not (nameof(RecentFiles) or nameof(Window) or nameof(WindowFilled) or nameof(Panes)) && !p.Name.StartsWith("Community"))) p.SetValue(this, p.GetValue(fresh));
    }

    /// <summary>Numbers from a file someone changed by hand can be anything.</summary>
    public AppSettings Checked()
    {
        Scale = Math.Clamp(Scale, 80, 160);
        // Settings saved before the gallery existed still have the old address; unless you signed in to a site there, use the gallery.
        if (CommunitySite == OldDefault && CommunityToken == null) CommunitySite = Gallery;
        ToolIconSize = Math.Clamp(ToolIconSize, 12, 32);
        TabSize = Math.Clamp(TabSize, 10, 20);
        TextSize = Math.Clamp(TextSize, 9, 28);
        TabWidth = Math.Clamp(TabWidth, 2, 8);
        Look ??= "Light";
        if (Accent != null && !Accent.Equals("#FFA200", StringComparison.OrdinalIgnoreCase)) MainColor = Accent; // somebody chose it
        Accent = null;
        MainColor = $"#{Theme.MainOf(this):X6}";
        TextFont ??= "Consolas";
        RecentFiles ??= new();
        PlayKeys ??= new();
        PlayPad ??= new();
        Panes ??= new();
        foreach (var k in Panes.Where(p => p.Value == null || p.Value.Any(v => !(v >= 0 && v < 10000))).Select(p => p.Key).ToList()) Panes.Remove(k);
        return this;
    }

    /// <summary>NB_SETTINGS: another folder, for trying things out without touching somebody's own settings.</summary>
    /// <summary>A test uses a settings folder of its own.</summary>
    public static bool IsElsewhere => Environment.GetEnvironmentVariable("NB_SETTINGS") is { Length: > 0 };
    public static string Dir => Environment.GetEnvironmentVariable("NB_SETTINGS") is { Length: > 0 } other ? other : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NitroBlocksStudio");
    static string SettingsPath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        if (ReadOnly) return new AppSettings();
        try
        {
            if (File.Exists(SettingsPath))
                return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings()).Checked();
        }
        catch { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are best effort */ }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12) RecentFiles.RemoveRange(12, RecentFiles.Count - 12);
    }
}
