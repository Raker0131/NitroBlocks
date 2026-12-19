using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Services;
using NitroBlocks.Views;

namespace NitroBlocks;

/// <summary>More DSes next to the one in the emulator panel, for trying out games that people play together.</summary>
public partial class MainWindow
{
    public const int MostPlayers = 4;
    readonly WirelessAir _air = new();
    readonly List<PlayerWindow> _players = new();
    internal IReadOnlyList<PlayerWindow> Players => _players;

    void StartPlayers()
    {
        Emulator.Starting = m => { m.PlayerId = 0; m.Nickname = "Player 1"; _air.Join(m); };
        Emulator.Stopped += m => _air.Leave(m);
        Emulator.KeysRequested += () => OpenSettings().ShowKeys();
        Emulator.Started += () => { foreach (var w in _players.ToList()) w.Restart(); };
        Emulator.StateChanged += () => { foreach (var w in _players.ToList()) w.Follow(); };
        // The second player's keys work without clicking on their window.
        Emulator.OtherKey = (key, down) => _players.FirstOrDefault(w => w.Number == 2)?.SecondKey(key, down) == true;
    }

    /// <summary>One more DS that runs the same game.</summary>
    public PlayerWindow? AddPlayer()
    {
        if (!Emulator.HasGame && !RunGame()) return null;
        if (_players.Count >= MostPlayers - 1) { Emulator.Tell($"That's enough: {MostPlayers} DSes at once."); return null; }
        int number = Enumerable.Range(2, MostPlayers).First(n => _players.All(w => w.Number != n));
        var w = new PlayerWindow(Emulator, _air, number);
        if (IsLoaded) w.Owner = this;
        if (IsVisible)
        {
            // Next to the emulator panel, the third and fourth a little further.
            var at = Emulator.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(this);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = Math.Max(SystemParameters.VirtualScreenLeft, at.X / dpi.DpiScaleX - (w.Width + 8) * (number - 1));
            w.Top = Math.Max(SystemParameters.VirtualScreenTop, at.Y / dpi.DpiScaleY);
        }
        _players.Add(w);
        w.Closed += (_, _) => _players.Remove(w);
        w.Show();
        w.Restart();
        if (Emulator.Symbols?.Live is { } live && !live.Project.Sprites.SelectMany(s => s.AllBlocks()).Any(b => b.Op == "netstart"))
            Emulator.Tell("This game doesn't look for other players yet. Use \"look for other players\" from the Multiplayer blocks.");
        return w;
    }

    void AddPlayer_Click(object sender, RoutedEventArgs e) => AddPlayer();

    void ClosePlayers() { foreach (var w in _players.ToList()) w.Close(); }

    /// <summary>The other DSes get changed blocks too.</summary>
    void ChangePlayers(BuildResult built) { foreach (var w in _players.ToList()) w.Change(built); }
}

/// <summary>A window with another DS that runs the game from the emulator panel.</summary>
public sealed class PlayerWindow : Window
{
    readonly EmulatorView _main;
    readonly WirelessAir _air;
    public int Number { get; }
    public EmulatorView View { get; } = new();
    int _changes;

    public PlayerWindow(EmulatorView main, WirelessAir air, int number)
    {
        (_main, _air, Number) = (main, air, number);
        Theme.DressEarly(this);
        Title = $"Player {number}";
        Width = 330;
        Height = 560;
        MinWidth = 240;
        MinHeight = 400;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        View.BeSecond("", number - 1);
        ShowKeys();
        View.Starting = m => { m.PlayerId = number - 1; m.Nickname = $"Player {number}"; _air.Join(m); };
        View.Stopped += m => _air.Leave(m);
        Content = View;
        Closed += (_, _) => { _changes++; View.Stop(); };
    }

    public void ShowKeys() => View.SetHelp("Click here to play with the usual keys." + (Number == 2 ? "\nOr play from the main window: " + PlayKeys.Help(AppSettings.Current, 2) : ""));

    /// <summary>Starts the game that's in the panel, from the beginning.</summary>
    public void Restart()
    {
        if (_main.Machine is not { } m) return;
        _changes++;
        View.Start(m.Rom, $"Player {Number}", null, _main.Symbols);
        Follow();
    }

    /// <summary>Pauses, goes on and stops together with the panel.</summary>
    public void Follow()
    {
        View.Speed = _main.Speed;
        if (!_main.HasGame) { if (View.HasGame) View.Stop(); return; }
        if (!View.HasGame || View.IsRunning == _main.IsRunning) return;
        if (_main.IsRunning) View.Resume(false); else View.Pause();
    }

    public async void Change(BuildResult built)
    {
        if (!View.HasGame || View.Symbols?.Live == null) return;
        int mine = ++_changes;
        var ready = await Task.Run(() => LiveSwap.Prepare(built.Rom, built.Symbols!.Live!));
        if (mine != _changes || !View.HasGame) return;
        if (ready == null) { Restart(); return; }
        View.Change(ready, built.Symbols!, good => { if (!good) Restart(); });
    }

    public bool SecondKey(Key key, bool down)
    {
        int bit = key == Key.None ? -2 : PlayKeys.Bit(key, 2);
        if (bit == -1) return false;
        View.PressFromElsewhere(bit, down);
        return true;
    }
}
