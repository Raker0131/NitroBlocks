using System.Windows.Threading;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks;

/// <summary>Changed blocks go into the running game right away.</summary>
public partial class MainWindow
{
    readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    int _liveGame = -1, _liveVersion = -1; // what the running game was made from
    bool _liveBusy, _liveTold;
    string? _liveSaid; // so the same words don't come back after every change

    /// <summary>The block game that's running is the one that's being edited.</summary>
    bool IsLive => _settings.LiveBlocks && Emulator.HasGame && Emulator.Symbols?.Live != null && _liveGame == _gameTab.Loads;

    /// <summary>Lights up the blocks the running game is at, when it's the game that's being edited.</summary>
    void ShowRunning(List<int[]> at)
    {
        var scripts = new HashSet<Script>();
        var blocks = new HashSet<Block>();
        if (_liveGame == _gameTab.Loads && Emulator.Symbols?.Live is { } g)
        {
            var now = _gameTab.Project;
            foreach (var path in at)
            {
                // The same place in the blocks as they are now, if they're still the same there.
                int s = path[0], k = path[1];
                if (s >= g.Project.Sprites.Count || s >= now.Sprites.Count || g.Project.Sprites[s].Name != now.Sprites[s].Name) continue;
                var (was, isNow) = (g.Project.Sprites[s].Scripts, now.Sprites[s].Scripts);
                if (k >= was.Count || k >= isNow.Count || was[k].Blocks[0].Op != isNow[k].Blocks[0].Op) continue;
                scripts.Add(isNow[k]);
                List<Block> a = was[k].Blocks, b = isNow[k].Blocks;
                Block? found = null;
                for (int i = 2; i < path.Length; i += 2)
                {
                    int n = path[i];
                    if (n >= a.Count || n >= b.Count || a[n].Op != b[n].Op) { found = null; break; }
                    found = b[n];
                    if (i + 1 >= path.Length) break;
                    int m = path[i + 1];
                    if (m >= a[n].Inside.Count || m >= b[n].Inside.Count) { found = null; break; }
                    (a, b) = (a[n].Inside[m], b[n].Inside[m]);
                }
                if (found != null) blocks.Add(found);
            }
        }
        _gameTab.GameView.Canvas.ShowRunning(scripts, blocks);
    }

    void StartLive()
    {
        Emulator.Running = at => Dispatcher.BeginInvoke(() => ShowRunning(at));
        Emulator.StateChanged += () => { if (!Emulator.HasGame) ShowRunning(new()); };
        StartLiveMods();
        _gameTab.Changed += () =>
        {
            if (!IsLive || _gameTab.Version == _liveVersion) return;
            _liveTimer.Stop(); // after the last of several quick changes
            _liveTimer.Start();
        };
        _liveTimer.Tick += (_, _) => PutBlocksIntoGame();
    }

    async void PutBlocksIntoGame()
    {
        if (!IsLive || _gameTab.Version == _liveVersion) { _liveTimer.Stop(); return; }
        if (_liveBusy || _gameTab.IsChanging) return; // the timer asks again
        _liveTimer.Stop();
        if (Emulator.Debug is { } d && (d.IsStopped || d.Breakpoints.Count > 0 || d.Watches.Count > 0))
        {
            // Those belong to places in the old program.
            Emulator.Tell("Your changes wait, because the debugger is watching this game. Press Run on the Code page to play the new version.");
            return;
        }
        _liveBusy = true;
        int version = _liveVersion = _gameTab.Version;
        var playing = Emulator.Machine!;
        var p = _gameTab.Project.Copy();
        bool stays = Emulator.Symbols?.Live?.Stays == true;
        try
        {
            var (ready, built, problem) = await Task.Run(() => MakeReady(p, playing.Rom, stays));
            if (!IsLive || Emulator.Debug == null) return;
            if (problem != null)
            {
                _liveTold = true;
                if (_liveSaid != problem) _gameTab.Tell("The game keeps running the way it was. " + problem);
                _liveSaid = problem;
                return;
            }
            // What it says about the blocks.
            var said = built!.Warnings.Count == 0 ? null : string.Join("\n", built.Warnings.Take(6)) + (built.Warnings.Count > 6 ? $"\n…and {built.Warnings.Count - 6} more" : "");
            if ((said != null || _liveTold) && said != _liveSaid) _gameTab.Tell(said);
            _liveSaid = said;
            _liveTold = said != null;
            if (ready == null) return; // it's the same program: only something was moved around
            ChangePlayers(built);
            Emulator.Change(ready, built.Symbols!, good => Emulator.Tell(good ? "The running game has your changes." : "Your changes didn't fit into the running game. Press Run to start the new version."));
        }
        finally
        {
            _liveBusy = false;
            if (_gameTab.Version != version) { _liveTimer.Stop(); _liveTimer.Start(); }
        }
    }

    /// <summary>Builds the changed game and starts it where nobody sees it. On another thread.</summary>
    static (NdsMachine? Ready, BuildResult? Built, string? Problem) MakeReady(GameProject p, byte[] playing, bool stays)
    {
        try
        {
            var built = GameBuilder.Build(p);
            if (built.Rom.AsSpan().SequenceEqual(playing)) return (null, built, null);
            if (stays || built.Symbols!.Live!.Stays) return (null, built, "Games with worlds, files, saves, the microphone or the keyboard can't change while they run. Press Run to play the new version.");
            return LiveSwap.Prepare(built.Rom, built.Symbols!.Live!) is { } m ? (m, built, null) : (null, built, "The changed game doesn't start.");
        }
        catch (BuildError ex) { return (null, null, ex.Message); }
        catch (Exception ex) { return (null, null, "Something went wrong while building the changed game: " + ex.Message); }
    }
}
