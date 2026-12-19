using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Views;

namespace NitroBlocks.Dialogs;

/// <summary>
/// What a game takes of the DS, for every world: picture memory for costumes, sprites, 3D polygons,
/// and how busy the DS was while the game ran. And the memory the whole game takes.
/// </summary>
public sealed class BudgetWindow : Window
{
    readonly GameTab _tab;
    readonly EmulatorView? _emu;
    readonly StackPanel _body = new() { Margin = new Thickness(16, 10, 16, 16) };
    readonly TextBlock _state = new() { Foreground = Theme.Tone(0x707684), Margin = new Thickness(16, 10, 16, 0), TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    BuildResult? _built;
    int _builtVersion = -1, _builtLoads = -1;
    bool _building;
    string _shown = "";

    static BudgetWindow? _open;

    /// <summary>Only one: opening it again brings it to the front.</summary>
    public static BudgetWindow Open(Window owner, GameTab tab)
    {
        if (_open is { IsLoaded: true } w && w._tab == tab) { w.Activate(); return w; }
        _open?.Close();
        _open = new BudgetWindow(owner, tab);
        _open.Show();
        return _open;
    }

    BudgetWindow(Window owner, GameTab tab)
    {
        Theme.DressEarly(this);
        Owner = owner;
        _tab = tab;
        _emu = (owner as MainWindow)?.Emulator;
        Title = "Budget: what the game takes of the DS";
        Width = 560; Height = 640; MinWidth = 420; MinHeight = 300;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        Background = Theme.Tone(0xFEFEFC);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DockPanel.SetDock(_state, Dock.Top);
        Content = new DockPanel { Children = { _state, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body } } };
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => { _timer.Stop(); if (_open == this) _open = null; };
    }

    // ================================================================ measuring

    async void Refresh()
    {
        if (_built == null || _builtVersion != _tab.Version || _builtLoads != _tab.Loads)
        {
            if (!_building)
            {
                _building = true;
                int version = _tab.Version, loads = _tab.Loads;
                var copy = _tab.Project.Copy();
                string? problem = null;
                var built = await Task.Run(() => { try { return GameBuilder.Build(copy); } catch (Exception ex) { problem = ex.Message; return null; } });
                _building = false;
                if (version == _tab.Version && loads == _tab.Loads)
                {
                    (_built, _builtVersion, _builtLoads) = (built, version, loads);
                    if (built == null) { _state.Text = "The game can't be built right now, so this is what can be told without building it.\n" + problem; }
                }
            }
        }
        Render();
    }

    void Render()
    {
        var p = _tab.Project;
        var b = _built;
        var busy = _emu?.HasGame == true && _emu.Symbols?.Live?.Project.Title == p.Title ? _emu.Busy.ToDictionary(x => x.Key, x => x.Value) : new();
        var key = $"{_builtVersion}/{_builtLoads}/{b != null}/" + string.Join(";", busy.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value.Average:0.00}:{x.Value.Most:0.00}"));
        if (key == _shown) return;
        _shown = key;
        if (b != null) _state.Text = _emu?.HasGame == true ? "Measured from the game as it is now, and from the emulator while it runs." : "Measured from the game as it is now. Run the game to see how busy the DS gets in each world.";
        _body.Children.Clear();
        _bars.Clear();

        // ---- the whole game
        Head("The whole game");
        if (b != null)
        {
            Bar("Memory", b.MemoryBytes, BuildResult.MemoryLimit, $"{Mb(b.MemoryBytes)} of 3 MB", "Everything the game keeps while it runs: blocks, costumes, backdrops, sounds and 3D models.");
            if (b.Uses3D) Bar("3D pictures", b.TextureBytes, 128 * 1024, $"{b.TextureBytes / 1024} of 128 KB", "The pictures on 3D models. ");
        }
        else Say("Build the game (or fix what stops it) to measure its memory.");

        // ---- each world
        var worlds = p.Worlds.Count == 0 ? new List<string?> { null } : p.Worlds.Select(w => (string?)w).ToList();
        for (int i = 0; i < worlds.Count; i++)
        {
            var w = worlds[i];
            Head(w == null ? "On the screen" : $"World {i + 1}: {w}" + (i == 0 ? "  (starts the game)" : ""));
            var sprites = p.Sprites.Skip(1).Where(s => s.World == null || s.World == w).ToList();
            int own = sprites.Count(s => s.World != null);

            // Costumes: measured when built, otherwise counted from their sizes.
            int pics = b == null ? sprites.SelectMany(s => s.Costumes).Sum(c => GameBuilder.CostumeBytes(c.Image.Width, c.Image.Height))
                : w == null ? b.CostumeBytes : b.WorldCostumeBytes.GetValueOrDefault(w, b.CostumeBytes);
            Bar("Costumes", pics, BuildResult.CostumeLimit, $"{pics / 1024} of 128 KB" + (b == null ? " (about)" : ""),
                "The DS's picture memory for sprites (video memory). " + (w == null ? "All costumes are in it at once." : $"The sprites in every world take {(b?.SharedCostumeBytes ?? 0) / 1024} KB of it, and this world's own sprites the rest."));

            Bar("Sprites", sprites.Count, 64, $"{sprites.Count} of 64" + (w == null ? "" : $" ({own} of its own)"), "Sprites and their clones together: the game has room for 64 at the same time. Every clone counts as one more.");

            if (b != null && b.Uses3D)
            {
                var polys = b.Items.Where(x => x.Kind == "3D model").ToDictionary(x => x.Name, x => x.Polygons);
                int poly = 0;
                foreach (var s in sprites)
                    foreach (var name in s.AllBlocks().Where(x => x.Op == "tomodel").Select(x => x.Inputs[0].Value).Distinct().Take(1))
                        poly += polys.GetValueOrDefault(name);
                Bar("3D polygons", poly, 2048, $"about {poly} of 2048", "The DS draws up to 2048 polygons in a picture. Counted with one copy of each sprite's first model; clones add theirs.");
            }

            if (busy.TryGetValue(w == null ? -1 : i, out var u))
                Bar("DS busy", (int)(u.Most * 1000), 1000, $"{u.Average * 100:0}% on average, {u.Most * 100:0}% at most",
                    "How much of its time the DS's main processor needed while the game was in this world. Near 100% the game slows down: fewer clones, simpler loops or \"run without screen refresh\" in fewer places help.");
            else Say(_emu?.HasGame == true ? "DS busy: go to this world in the game to measure it." : "DS busy: run the game to measure it.");
        }

        // ---- what takes the most
        if (b != null && b.Items.Count > 0)
        {
            Head("What takes the most room");
            foreach (var item in b.Items.Take(12))
                Say($"{item.Kind}: {item.Name}" + (item.World != null ? $" (world {item.World})" : "") + $" — {RoomPicker.Words(item.Bytes)}" + (item.Polygons > 0 ? $", {item.Polygons} polygons" : ""));
        }
    }

    static string Mb(int bytes) => (bytes / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";

    void Head(string text) => _body.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), Foreground = Theme.Tone(0x30364A) });
    void Say(string text) => _body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x60667A), Margin = new Thickness(0, 2, 0, 4) });

    void Bar(string name, int used, int limit, string text, string tip)
    {
        double part = Math.Clamp(used / (double)limit, 0, 1);
        var fill = new Border { Width = 200 * part, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(4), Background = Theme.Tone(part >= 0.95 ? 0xE5484Du : part >= 0.75 ? 0xF0A030u : 0x46B866u) };
        var track = new Border { Width = 200, Height = 10, CornerRadius = new CornerRadius(4), Background = Theme.Tone(0xD9DDE6), VerticalAlignment = VerticalAlignment.Center, Child = fill };
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), ToolTip = tip, Background = Brushes.Transparent };
        var label = new TextBlock { Text = name, Width = 92, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x40465A) };
        var says = new TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = part >= 0.95 ? Theme.Tone(0xC0302F) : Theme.Tone(0x40465A) };
        DockPanel.SetDock(label, Dock.Left); DockPanel.SetDock(track, Dock.Left);
        row.Children.Add(label); row.Children.Add(track); row.Children.Add(says);
        _body.Children.Add(row);
        _bars.Add((name, text, part));
    }

    readonly List<(string Name, string Text, double Part)> _bars = new();
    /// <summary>For tests: every bar shown last, in order.</summary>
    internal List<(string Name, string Text, double Part)> BarsForTest() { _bars.Clear(); _shown = ""; Render(); return _bars.ToList(); }
    internal bool BuiltForTest => _built != null && _builtVersion == _tab.Version;
}
