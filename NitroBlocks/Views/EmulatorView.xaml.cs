using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NAudio.Wave;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Services;

using Debugger = NitroBlocks.Nds.Emu.Debugger;

namespace NitroBlocks.Views;

/// <summary>The DS emulator panel: runs a game on a background thread and shows both screens.</summary>
public partial class EmulatorView : UserControl
{
    public const double FramesPerSecond = 59.8261;

    NdsMachine? _m;
    Thread? _thread;
    volatile bool _running, _quit;
    volatile int _keys;
    volatile bool _touchDown;
    volatile int _touchX, _touchY;
    double _speed = 1;
    bool _sound = true;
    string? _savePath;
    string _title = "";
    long _shownFrame = -1;
    int _framesThisSecond;
    readonly Stopwatch _fpsClock = new();
    readonly WriteableBitmap _top = new(256, 192, 96, 96, PixelFormats.Bgra32, null);
    readonly WriteableBitmap _bottom = new(256, 192, 96, 96, PixelFormats.Bgra32, null);
    readonly uint[] _pixels = new uint[256 * 384];
    readonly uint[] _half = new uint[256 * 192];
    WaveOutEvent? _wave;
    BufferedWaveProvider? _audio;

    /// <summary>Asks the main window for the game to run: its bytes (with edits), a title and its file path (for the save file).</summary>
    public Func<(byte[] Rom, string Title, string? Path, Game.GameSymbols? Symbols)?>? GetGame;
    public event Action? StateChanged;
    /// <summary>Run was pressed with no game going: the main window picks the game.</summary>
    public event Action? RunRequested;

    public bool HasGame => _m != null;
    public bool IsRunning => _running;
    public NdsMachine? Machine => _m;
    /// <summary>For stopping the game and looking inside. There's a new one every time a game starts.</summary>
    public Debugger? Debug { get; private set; }
    /// <summary>The names in a game made from blocks, or null.</summary>
    public Game.GameSymbols? Symbols { get; private set; }
    /// <summary>Runs on the game's thread after every frame.</summary>
    public volatile Action<NdsMachine>? EachFrame;
    /// <summary>Several times a second while a game from blocks runs: where its scripts are (see <see cref="Game.LiveSwap.Running"/>). Empty when it stops.</summary>
    public volatile Action<List<int[]>>? Running;
    int _runTick;
    /// <summary>How busy the DS was in each world while it ran (-1 for a game without worlds): on average, and the most in a quarter of a second, from 0 to 1.</summary>
    public readonly System.Collections.Concurrent.ConcurrentDictionary<int, (double Average, double Most)> Busy = new();
    double _busySum, _quarterSum; int _busyN, _quarterN; double _busyMost;
    int _steps; // pictures to run while paused, one per click of "next picture"
    bool _pausedShown;
    bool _toldRunning;
    /// <summary>The debugger stopped the game.</summary>
    public event Action<StopInfo>? DebugStopped;
    public event Action? FinderRequested, DebuggerRequested, PlayerRequested, KeysRequested, WatcherRequested;
    /// <summary>Gets a new DS ready before its game starts.</summary>
    public Action<NdsMachine>? Starting;
    public event Action? Started;
    public event Action<NdsMachine>? Stopped;
    /// <summary>A key that isn't a button of this DS. Key.None, up: all of them are let go.</summary>
    public Func<Key, bool, bool>? OtherKey;
    /// <summary>1 is normal, 0 as fast as possible.</summary>
    public double Speed { get => _speed; set => _speed = value; }
    bool _second;

    /// <summary>For another player's window: the panel in the main window has the buttons, and the sound.</summary>
    public void BeSecond(string help, int player)
    {
        _player = player;
        _second = true;
        _sound = false;
        SoundBox.IsChecked = false;
        MainButtons.Visibility = SpeedLabel.Visibility = SpeedBox.Visibility = KeysHelp.Visibility = Visibility.Collapsed;
        Message.Text = _help = help;
    }
    int _player; // whose controller this DS listens to

    /// <summary>The keys were changed in the settings, or a controller came or went.</summary>
    public void ShowKeys()
    {
        _keys = 0;
        var pads = GamePads.All;
        KeysHelp.Text = PlayKeys.Help(AppSettings.Current, 1) + " · Mouse = stylus" + (pads.Count == 0 ? "" : pads.Count == 1 ? $"\n{pads[0].Name} connected" : $"\n{pads.Count} controllers connected: the second one plays as player 2");
    }

    string _help = "Click the screens, then use the keys below. Mouse = stylus on the bottom screen.";

    volatile int _elsewhere; // buttons that another window holds down on this DS
    public void PressFromElsewhere(int bit, bool down) => _elsewhere = bit < 0 ? 0 : down ? _elsewhere | 1 << bit : _elsewhere & ~(1 << bit);

    public EmulatorView()
    {
        InitializeComponent();
        TopImage.Source = _top;
        BottomImage.Source = _bottom;
        UpdateButtons();
        ShowKeys();
        KeysHelp.MouseLeftButtonUp += (_, e) => { KeysRequested?.Invoke(); e.Handled = true; };
        KeysHelp.MouseEnter += (_, _) => KeysHelp.TextDecorations = System.Windows.TextDecorations.Underline;
        KeysHelp.MouseLeave += (_, _) => KeysHelp.TextDecorations = null;
        GamePads.Changed += ShowPads;
        Unloaded += (_, _) => { if (_second) GamePads.Changed -= ShowPads; };
    }

    void ShowPads() { if (!_second) ShowKeys(); }

    // ================================================================ starting and stopping

    /// <summary>Starts a game from the beginning.</summary>
    public bool Start(byte[] rom, string title, string? romPath, Game.GameSymbols? symbols = null)
    {
        Stop();
        var m = new NdsMachine();
        Starting?.Invoke(m);
        var missing = Connect(m, rom);
        _savePath = romPath == null ? null : Path.ChangeExtension(romPath, ".sav");
        byte[]? save = null;
        try { if (_savePath != null && File.Exists(_savePath)) save = File.ReadAllBytes(_savePath); } catch (IOException) { }
        try { m.Boot(rom, save); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException)
        {
            Message.Text = "Couldn't start this game: " + ex.Message;
            Stopped?.Invoke(m);
            return false;
        }
        _m = m;
        Symbols = symbols;
        Debug = Watch(m);
        // The same program again: its breakpoints still make sense.
        if (_stopsIn != null && SameProgram(_stopsIn, rom)) foreach (var b in _stops) Debug.Add(new Breakpoint(b.Arm9, b.Address) { On = b.On });
        _title = title.Trim().Length > 0 ? title.Trim() : "DS game";
        Title.Text = _title;
        Message.Text = missing ?? _help;
        TopLabel.Visibility = BottomLabel.Visibility = Visibility.Collapsed;
        _shownFrame = -1;
        _quit = false;
        _running = true;
        StartAudio();
        GamePads.Need();
        _thread = new Thread(Loop) { IsBackground = true, Name = "DS emulator", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        CompositionTarget.Rendering += OnRendering;
        _fpsClock.Restart();
        if (!_second) Focus();
        Started?.Invoke();
        UpdateButtons();
        return true;
    }

    Debugger Watch(NdsMachine m)
    {
        var d = new Debugger(m);
        d.Stopped += info =>
        {
            _running = false;
            Dispatcher.BeginInvoke(() =>
            {
                if (_m != m || _running) return;
                Fps.Text = "Stopped";
                Message.Text = "The debugger stopped the game. Press Run to let it continue.";
                UpdateButtons();
                DebugStopped?.Invoke(info);
            });
        };
        return d;
    }

    // ================================================================ changing a game while it runs

    sealed record Version(NdsMachine Machine, Game.GameSymbols Symbols, Action<bool> Done);
    volatile Version? _next;
    int _waited;

    /// <summary>Goes on with a changed version of the running block game, which came out of <see cref="Game.LiveSwap.Prepare"/>.
    /// Afterwards <paramref name="done"/> hears whether it worked.</summary>
    public void Change(NdsMachine ready, Game.GameSymbols symbols, Action<bool> done)
    {
        if (_m == null || Symbols?.Live == null || symbols.Live == null) return;
        _waited = 0;
        _next = new Version(ready, symbols, done);
    }

    /// <summary>On the game's thread, between two frames.</summary>
    NdsMachine Swap(NdsMachine m, Version next)
    {
        if (Symbols?.Live is not { } old || Debug is { IsStopped: true }) return m;
        if (!Game.LiveSwap.Resting(m, old))
        {
            // It's in the middle of a picture: ask it to wait when that's done.
            if (!_running) return m;
            Game.LiveSwap.Hold(m, old);
            if (++_waited < 180) return m;
            Game.LiveSwap.LetGo(m, old);
            End(next, false);
            return m;
        }
        try { Game.LiveSwap.Move(m, old, next.Machine, next.Symbols.Live!); }
        catch (Exception ex) when (ex is KeyNotFoundException or IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            Game.LiveSwap.LetGo(m, old);
            End(next, false);
            return m;
        }
        EachFrame = null; // what it looked at is somewhere else now; whoever set it hears that from StateChanged
        Debug = Watch(next.Machine);
        Symbols = next.Symbols;
        _m = next.Machine;
        End(next, true);
        return next.Machine;
    }

    (Func<NdsMachine, bool> Do, TaskCompletionSource<bool> Done)? _act;
    readonly object _actLock = new();

    /// <summary>Does something to the running game between two frames. It's tried again for a few seconds if it returns false.</summary>
    public Task<bool> Between(Func<NdsMachine, bool> act)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_actLock)
        {
            if (_m == null || _act != null) { done.SetResult(false); return done.Task; }
            _waited = 0;
            _act = (act, done);
        }
        return done.Task;
    }

    void DoAct(NdsMachine m)
    {
        (Func<NdsMachine, bool> Do, TaskCompletionSource<bool> Done) a;
        lock (_actLock) { if (_act is not { } x) return; a = x; }
        bool good = !m.Crashed(out _) && Debug is not { IsStopped: true } && a.Do(m);
        if (!good && ++_waited < 240) return;
        lock (_actLock) _act = null;
        a.Done.TrySetResult(good);
    }

    void End(Version v, bool good)
    {
        Interlocked.CompareExchange(ref _next, null, v);
        Dispatcher.BeginInvoke(() =>
        {
            if (_m == null) return;
            UpdateButtons();
            v.Done(good);
        });
    }

    /// <summary>Says something under the screens.</summary>
    public void Tell(string text) => Message.Text = text;
    /// <summary>What it says when there's nothing else to say.</summary>
    public void SetHelp(string text) { if (Message.Text == _help) Message.Text = text; _help = text; }

    byte[]? _stopsIn;
    IReadOnlyList<Breakpoint> _stops = Array.Empty<Breakpoint>();
    /// <summary>The next game won't stop where the last one did.</summary>
    public void ForgetStops() => _stopsIn = null;

    static bool SameProgram(byte[] a, byte[] b)
    {
        uint from = NdsMachine.R32(a, 0x20), size = NdsMachine.R32(a, 0x2C);
        return a.AsSpan(0x20, 0x20).SequenceEqual(b.AsSpan(0x20, 0x20)) && from + size <= a.Length && from + size <= b.Length && a.AsSpan((int)from, (int)size).SequenceEqual(b.AsSpan((int)from, (int)size));
    }

    /// <summary>Runs the game the main window gives us (the open ROM, with your edits).</summary>
    public bool RunCurrentGame()
    {
        var g = GetGame?.Invoke();
        if (g is not { } game) return false;
        return Start(game.Rom, game.Title, game.Path, game.Symbols);
    }

    public void Pause()
    {
        if (_m == null) return;
        _running = false;
        Fps.Text = "Paused";
        UpdateButtons();
    }

    /// <summary>Paused: runs the game for one more picture, and shows where every script is then.</summary>
    public void Step()
    {
        if (_m == null || _running) return;
        // A game made from blocks draws a new picture every 2 screen refreshes, unless it was set to 60 a second.
        Interlocked.Add(ref _steps, Symbols?.Live?.Project.FramesPerSecond is 30 ? 2 : 1);
    }

    public void Resume(bool focus = true)
    {
        if (_m == null) return;
        _running = true;
        if (Debug is { IsStopped: true } d) d.Go();
        Message.Text = _help;
        if (focus) Focus();
        UpdateButtons();
    }

    /// <summary>Continues for one step, or up to a place.</summary>
    public void Step(StepKind kind, bool arm9, uint runTo = 0)
    {
        if (_m == null || _running) return;
        _running = true;
        Debug!.Go(kind, arm9, runTo);
        UpdateButtons();
    }

    /// <summary>Stops the game and writes its save file.</summary>
    public void Stop()
    {
        if (_m == null) return;
        _quit = true;
        _running = false;
        Debug?.Release();
        _thread?.Join(2000);
        _thread = null;
        CompositionTarget.Rendering -= OnRendering;
        StopAudio();
        GamePads.Done();
        WriteSave();
        Disconnect();
        _stopsIn = _m.Rom;
        Stopped?.Invoke(_m);
        _stops = Debug?.Breakpoints ?? Array.Empty<Breakpoint>();
        _m = null;
        _next = null;
        lock (_actLock) { _act?.Done.TrySetResult(false); _act = null; }
        Debug = null;
        Symbols = null;
        Array.Clear(_pixels);
        ShowPixels();
        TopLabel.Visibility = BottomLabel.Visibility = Visibility.Visible;
        Title.Text = "DS Emulator";
        Fps.Text = "";
        Message.Text = "Stopped. Press Run to start the game again.";
        UpdateButtons();
    }

    void WriteSave()
    {
        var m = _m;
        if (m == null || !m.SaveDirty || _savePath == null) return;
        try
        {
            File.WriteAllBytes(_savePath, m.Save);
            m.SaveDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message.Text = "Couldn't write the save file: " + ex.Message;
        }
    }

    void UpdateButtons()
    {
        bool has = _m != null;
        RunButton.IsEnabled = !_running;
        RunButton.ToolTip = has ? "Continue (F5)" : "Run the open game (F5)";
        PauseButton.IsEnabled = has && _running;
        FlagPauseButton.IsEnabled = FlagStopButton.IsEnabled = has;
        FlagPauseButton.ToolTip = has && !_running ? "Go on" : "Pause";
        StepButton.IsEnabled = has && !_running;
        StopButton.IsEnabled = has;
        RestartButton.IsEnabled = has;
        ShotButton.IsEnabled = has;
        StateChanged?.Invoke();
    }

    // ================================================================ the emulation thread

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    void Measure(NdsMachine m)
    {
        double b = m.Busy9;
        _busySum += b; _busyN++; _quarterSum += b; _quarterN++;
        if (_quarterN == 15) { _busyMost = Math.Max(_busyMost, _quarterSum / 15); _quarterSum = 0; _quarterN = 0; }
        if (_busyN < 60) return;
        int world = -1;
        if (Symbols?.Live is { } live && live.Map.Variables.TryGetValue("world", out var w) && live.Project.Worlds.Count > 0) world = (int)NdsMachine.R32(m.MainRam, (int)(w.Address & 0x3FFFFF));
        var was = Busy.TryGetValue(world, out var x) ? x : (0, 0);
        Busy[world] = (_busySum / _busyN, Math.Max(was.Most, _busyMost));
        _busySum = 0; _busyN = 0; _busyMost = 0;
    }

    void Loop()
    {
        Busy.Clear(); _busySum = _quarterSum = _busyMost = 0; _busyN = _quarterN = 0;
        var m = _m!;
        var clock = Stopwatch.StartNew();
        double due = 0;
        var samples = new short[4096];
        var bytes = new byte[samples.Length * 2];
        int appliedKeys = -1;
        timeBeginPeriod(1);
        try
        {
            while (!_quit)
            {
                if (_next is { } next && Swap(m, next) is var now && now != m) { m = now; appliedKeys = -1; }
                if (_act != null) DoAct(m);
                if (!_running)
                {
                    if (Volatile.Read(ref _steps) > 0)
                    {
                        Interlocked.Decrement(ref _steps);
                        m.Buttons = _keys | _elsewhere | GamePads.Keys(_player); appliedKeys = -1;
                        m.TouchX = _touchX; m.TouchY = _touchY; m.TouchDown = _touchDown;
                        m.RunFrame();
                        EachFrame?.Invoke(m);
                        ExtrasFrame(m);
                        m.TakeAudio(samples);
                        _pausedShown = false;
                    }
                    // Paused, the blocks keep showing where each script stopped.
                    if (!_pausedShown)
                    {
                        _pausedShown = true;
                        if (Running is { } r) { var lv = Symbols?.Live; var at = lv == null ? new List<int[]>() : Game.LiveSwap.Running(m, lv); r(at); _toldRunning = at.Count > 0; }
                    }
                    Thread.Sleep(15);
                    clock.Restart();
                    due = 0;
                    m.TakeAudio(samples);
                    continue;
                }
                int keys = _keys | _elsewhere | GamePads.Keys(_player);
                if (keys != appliedKeys) { m.Buttons = keys; appliedKeys = keys; }
                m.TouchX = _touchX; m.TouchY = _touchY; m.TouchDown = _touchDown;

                _pausedShown = false;
                m.RunFrame();
                Measure(m);
                EachFrame?.Invoke(m);
                if (Running is { } run && ++_runTick % 6 == 0)
                {
                    var live = Symbols?.Live;
                    var at = live == null ? new List<int[]>() : Game.LiveSwap.Running(m, live);
                    // A game that can't keep up is in the middle of something at the end of most pictures: then it says nothing new.
                    if (live == null || at.Count > 0 || Game.LiveSwap.Resting(m, live)) { run(at); _toldRunning = at.Count > 0; }
                }
                ExtrasFrame(m);
                Interlocked.Increment(ref _framesThisSecond);

                if (m.Crashed(out var who))
                {
                    _running = false;
                    Dispatcher.BeginInvoke(() =>
                    {
                        Message.Text = $"The game stopped: its {who} processor hit something NitroBlocks can't run yet. " +
                                       "Homebrew and NitroBlocks games work best; big commercial games may use parts of the DS that aren't copied here.";
                        Fps.Text = "Stopped";
                        UpdateButtons();
                    });
                }

                // Sound: only at normal speed (otherwise it would sound wrong).
                int n;
                while ((n = m.TakeAudio(samples)) > 0)
                {
                    var a = _audio;
                    if (a == null || !_sound || _speed != 1 || a.BufferedDuration.TotalMilliseconds > 150) continue;
                    Buffer.BlockCopy(samples, 0, bytes, 0, n * 2);
                    a.AddSamples(bytes, 0, n * 2);
                }

                if (_speed <= 0) continue;
                due += 1.0 / FramesPerSecond / _speed;
                double ahead = due - clock.Elapsed.TotalSeconds;
                if (ahead < -0.25) due = clock.Elapsed.TotalSeconds; // fell far behind: don't try to catch up
                while (ahead > 0.0015 && !_quit)
                {
                    Thread.Sleep(1);
                    ahead = due - clock.Elapsed.TotalSeconds;
                }
            }
        }
        finally { timeEndPeriod(1); }
    }

    void StartAudio()
    {
        StopAudio();
        try
        {
            _audio = new BufferedWaveProvider(new WaveFormat(NdsMachine.SampleRate, 16, 2))
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromSeconds(1),
            };
            _wave = new WaveOutEvent { DesiredLatency = 100 };
            _wave.Init(_audio);
            _wave.Play();
        }
        catch (Exception)
        {
            // No sound device: run without sound.
            _wave?.Dispose();
            _wave = null;
            _audio = null;
        }
    }

    void StopAudio()
    {
        var w = _wave;
        _wave = null;
        _audio = null;
        if (w == null) return;
        try { w.Stop(); } catch { }
        w.Dispose();
    }

    // ================================================================ showing the screens

    void OnRendering(object? sender, EventArgs e)
    {
        var m = _m;
        if (m == null) return;
        if (m.FrameCount != _shownFrame)
        {
            _shownFrame = m.FrameCount;
            lock (m.Screens) Array.Copy(m.Screens, _pixels, _pixels.Length);
            ShowPixels();
        }
        if (_fpsClock.ElapsedMilliseconds >= 1000)
        {
            int frames = Interlocked.Exchange(ref _framesThisSecond, 0);
            double fps = frames * 1000.0 / _fpsClock.ElapsedMilliseconds;
            _fpsClock.Restart();
            if (_running) Fps.Text = $"{fps:0} fps · {fps / FramesPerSecond * 100:0}%";
        }
    }

    void ShowPixels()
    {
        Array.Copy(_pixels, 0, _half, 0, _half.Length);
        _top.WritePixels(new Int32Rect(0, 0, 256, 192), _half, 256 * 4, 0);
        Array.Copy(_pixels, _half.Length, _half, 0, _half.Length);
        _bottom.WritePixels(new Int32Rect(0, 0, 256, 192), _half, 256 * 4, 0);
    }

    // ================================================================ buttons

    void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_m != null) Resume();
        else RunRequested?.Invoke();
    }

    void Find_Click(object sender, RoutedEventArgs e) => FinderRequested?.Invoke();
    void Watch_Click(object sender, RoutedEventArgs e) => WatcherRequested?.Invoke();
    void Debug_Click(object sender, RoutedEventArgs e) => DebuggerRequested?.Invoke();
    void Player_Click(object sender, RoutedEventArgs e) => PlayerRequested?.Invoke();
    void Pause_Click(object sender, RoutedEventArgs e) => Pause();

    /// <summary>The green flag: like in Scratch it always starts from the beginning, with the latest blocks.</summary>
    void Flag_Click(object sender, RoutedEventArgs e)
    {
        if (_m != null) RunCurrentGame();
        else RunRequested?.Invoke();
    }

    void FlagPause_Click(object sender, RoutedEventArgs e) { if (_running) Pause(); else if (_m != null) Resume(); }


    internal (bool Flag, bool Pause, bool Stop) FlagButtonsForTest => (FlagButton.IsVisible, FlagPauseButton.IsEnabled, FlagStopButton.IsEnabled);
    internal void KeysForTest(int keys) => _keys = keys;
    internal void FlagForTest() => Flag_Click(this, new RoutedEventArgs());
    internal void FlagPauseForTest() => FlagPause_Click(this, new RoutedEventArgs());
    internal void FlagStopForTest() => Stop_Click(this, new RoutedEventArgs());
    void Step_Click(object sender, RoutedEventArgs e) => Step();
    void Stop_Click(object sender, RoutedEventArgs e) => Stop();
    void Restart_Click(object sender, RoutedEventArgs e) => RunCurrentGame();

    void Shot_Click(object sender, RoutedEventArgs e)
    {
        var m = _m;
        if (m == null) return;
        var dlg = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = MakeFileName(_title) + "_screens.png" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) SelfTestEmu.SaveScreens(m, dlg.FileName);
    }

    static string MakeFileName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 0 ? clean : "ds";
    }

    void Speed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedBox.SelectedItem is ComboBoxItem { Tag: string t } && double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
            _speed = v;
        StateChanged?.Invoke();
        Focus();
    }

    void Sound_Click(object sender, RoutedEventArgs e)
    {
        _sound = SoundBox.IsChecked == true;
        Focus();
    }

    // ================================================================ keyboard and stylus

    void View_KeyDown(object sender, KeyEventArgs e)
    {
        if (_m == null || Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Alt) return;
        if (e.OriginalSource is ComboBox or ComboBoxItem) return;
        int bit = PlayKeys.Bit(e.Key, 1);
        if (bit < 0) { if (OtherKey?.Invoke(e.Key, true) == true) e.Handled = true; return; }
        _keys |= 1 << bit;
        e.Handled = true;
    }

    void View_KeyUp(object sender, KeyEventArgs e)
    {
        int bit = PlayKeys.Bit(e.Key, 1);
        if (bit < 0) OtherKey?.Invoke(e.Key, false);
        if (bit < 0 || _m == null) return;
        _keys &= ~(1 << bit);
        e.Handled = true;
    }

    void View_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsKeyboardFocusWithin) { _keys = 0; OtherKey?.Invoke(Key.None, false); }
    }

    void View_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_m != null) Focus();
    }

    void SetTouch(MouseEventArgs e)
    {
        var p = e.GetPosition(TouchArea);
        _touchX = Math.Clamp((int)p.X, 0, 255);
        _touchY = Math.Clamp((int)p.Y, 0, 191);
    }

    void Touch_Down(object sender, MouseButtonEventArgs e)
    {
        if (_m == null) return;
        Focus();
        SetTouch(e);
        _touchDown = true;
        TouchArea.CaptureMouse();
        e.Handled = true;
    }

    void Touch_Move(object sender, MouseEventArgs e)
    {
        if (_touchDown) SetTouch(e);
    }

    void Touch_Up(object sender, MouseButtonEventArgs e)
    {
        _touchDown = false;
        TouchArea.ReleaseMouseCapture();
    }
}
