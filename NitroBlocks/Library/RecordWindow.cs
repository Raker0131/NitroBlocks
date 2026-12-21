using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NAudio.Wave;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Views;

namespace NitroBlocks.Library;

/// <summary>Where recorded sound comes from: the microphone, or (in the self-test) a made-up one.</summary>
public interface ISoundInput : IDisposable
{
    int Rate { get; }
    /// <summary>Called with each new piece of sound, on any thread.</summary>
    event Action<short[]>? Heard;
    void Start();
    void Stop();
}

/// <summary>The computer's microphone (the one Windows uses by default), mono 16-bit.</summary>
public sealed class Microphone : ISoundInput
{
    readonly WaveInEvent _in;
    public int Rate => 22050;
    public event Action<short[]>? Heard;
    public static bool Any => WaveInEvent.DeviceCount > 0;

    public Microphone()
    {
        _in = new WaveInEvent { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 30 };
        _in.DataAvailable += (_, e) =>
        {
            var s = new short[e.BytesRecorded / 2];
            Buffer.BlockCopy(e.Buffer, 0, s, 0, s.Length * 2);
            Heard?.Invoke(s);
        };
    }

    public void Start() => _in.StartRecording();
    public void Stop() { try { _in.StopRecording(); } catch (NAudio.MmException) { } }
    public void Dispose() { Stop(); _in.Dispose(); }
}

/// <summary>
/// Records a sound, like Scratch: a level meter and a round Record button; while recording, the sound shows as it
/// comes in, with Stop recording; then two green handles cut off the start and end, with Play, Re-record and Save.
/// </summary>
public sealed class RecordWindow : Window
{
    public const double MostSeconds = 15;

    readonly Func<ISoundInput> _make;
    ISoundInput? _input;
    readonly List<short> _heard = new();
    readonly object _lock = new();
    bool _recording;
    double _level;

    readonly Wave _wave = new();
    readonly Border _meter = new() { Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left, Background = Art.B(0x58C070) };
    readonly Border _meterBack = new() { Height = 14, Width = 300, CornerRadius = new CornerRadius(7), Background = Theme.Tone(0xE2E6EE) };
    readonly TextBlock _say = new() { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(40) };
    Audio? _sound;

    /// <summary>The sound to add (cut to the handles), once Save was clicked.</summary>
    public GameSound? Made { get; private set; }

    internal static Func<ISoundInput>? FakeInput;
    internal static Action<RecordWindow>? Shown;

    public RecordWindow(Window? owner, Func<ISoundInput>? input = null)
    {
        _make = input ?? FakeInput ?? (() => new Microphone());
        Owner = owner;
        Title = "Record Sound";
        Width = 640; Height = 460; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        Background = Theme.Tone(0xFFFFFF);
        Theme.DressEarly(this);

        var head = new Border { Background = Theme.Main, Height = 44, Child = new TextBlock { Text = "Record Sound", Foreground = Theme.OnMain, FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        _wave.Height = 170;
        _wave.Margin = new Thickness(24, 20, 24, 0);
        var meterRow = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0), Children = { _meterBack, _meter } };
        Content = new DockPanel { Children = { Top(head), new StackPanel { Children = { _wave, meterRow, _say, _buttons } } } };

        _tick.Tick += (_, _) => Update();
        Loaded += (_, _) => { Ready(); Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Shown?.Invoke(this)); };
        Closed += (_, _) => { _tick.Stop(); CloseInput(); AudioPlayer.Stop(); };
    }

    static UIElement Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); return e; }

    Button Big(string glyph, string text, uint color, Action act, string tip)
    {
        var b = new Button
        {
            Margin = new Thickness(8, 0, 8, 0), Background = Art.B(color), Foreground = Brushes.White, BorderThickness = new Thickness(0),
            Template = Looks.Flat, Tag = new CornerRadius(22), Cursor = Cursors.Hand, ToolTip = tip,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 10, 22, 10), Children =
            {
                new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold },
            } },
        };
        b.Click += (_, _) => act();
        return b;
    }

    /// <summary>Opens the microphone (to show how loud it is) and shows the Record button.</summary>
    void Ready()
    {
        _sound = null;
        _wave.Show(null);
        _buttons.Children.Clear();
        if (_input == null)
        {
            if (FakeInput == null && !Microphone.Any) { _say.Text = "No microphone was found. Plug one in (or turn it on), then open this again."; return; }
            try
            {
                _input = _make();
                _input.Heard += Heard;
                _input.Start();
            }
            catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
            {
                CloseInput();
                _say.Text = "Windows didn't let NitroBlocks use the microphone. In Windows Settings → Privacy → Microphone, let desktop apps use it, then try again.";
                return;
            }
        }
        _say.Text = "Make a sound to see the bar move, then click Record.";
        _buttons.Children.Add(Big("\uE7C8", "Record", 0xE8453C, StartRecording, $"Records up to {MostSeconds:0} seconds"));
        _tick.Start();
    }

    void Heard(short[] s)
    {
        double peak = 0;
        foreach (var v in s) peak = Math.Max(peak, Math.Abs(v / 32768.0));
        lock (_lock)
        {
            _level = Math.Max(peak, _level * 0.85);
            if (_recording) _heard.AddRange(s);
        }
    }

    void StartRecording()
    {
        lock (_lock) { _heard.Clear(); _recording = true; }
        _buttons.Children.Clear();
        _buttons.Children.Add(Big("\uE71A", "Stop recording", 0xE8453C, StopRecording, "Stops recording"));
        _say.Text = "Recording… 0.0 s";
    }

    void StopRecording()
    {
        short[] got;
        lock (_lock) { _recording = false; got = _heard.ToArray(); }
        if (got.Length < (_input?.Rate ?? 22050) / 20) { Ready(); _say.Text = "That was too short. Click Record and make a sound."; return; }
        _sound = new Audio(new[] { got }, _input!.Rate);
        _wave.Show(_sound);
        _wave.Cut = (0, 1);
        _buttons.Children.Clear();
        _buttons.Children.Add(Big("\uE768", "Play", 0x4A78E0, PlayCut, "Plays the part between the green handles"));
        _buttons.Children.Add(Big("\uE72C", "Re-record", 0x808898, () => { AudioPlayer.Stop(); Ready(); }, "Throws this one away and records again"));
        _buttons.Children.Add(Big("\uE74E", "Save", 0x3EA858, Save, "Adds this sound to the game"));
        _say.Text = $"{_sound.Length / (double)_sound.Rate:0.0} s. Drag the green handles to cut off the start and end.";
    }

    void Update()
    {
        double level;
        int count;
        lock (_lock) { level = _level; count = _heard.Count; _level *= 0.9; }
        _meter.Width = Math.Clamp(Math.Sqrt(level), 0, 1) * _meterBack.Width;
        _meter.Background = Art.B(level > 0.9 ? 0xE8453Cu : level > 0.5 ? 0xF2B830u : 0x58C070u);
        if (_recording)
        {
            short[] live;
            lock (_lock) live = _heard.ToArray();
            double secs = count / (double)_input!.Rate;
            _wave.ShowLive(live, (int)(MostSeconds * _input.Rate));
            _say.Text = $"Recording… {secs:0.0} s";
            if (secs >= MostSeconds) StopRecording();
        }
        else if (_sound != null) _wave.Playhead = AudioPlayer.IsPlaying ? _playFrom + AudioPlayer.PositionSeconds * _sound.Rate / _sound.Length : -1;
    }

    double _playFrom;

    Audio Cut()
    {
        var (a, b) = _wave.Cut;
        int from = (int)(a * _sound!.Length), to = Math.Max(from + 1, (int)(b * _sound.Length));
        var s = _sound.Channels[0][from..to];
        int fade = Math.Min(s.Length / 2, _sound.Rate / 200); // 5 ms, so the cut ends don't click
        for (int i = 0; i < fade; i++) { s[i] = (short)(s[i] * i / fade); s[^(i + 1)] = (short)(s[^(i + 1)] * i / fade); }
        return new Audio(new[] { s }, _sound.Rate);
    }

    void PlayCut()
    {
        if (_sound == null) return;
        _playFrom = _wave.Cut.From;
        AudioPlayer.Play(Cut());
    }

    void Save()
    {
        if (_sound == null) return;
        Made = new GameSound { Name = "recording", Wav = AudioTools.ToWav(Cut()) };
        DialogResult = true;
    }

    void CloseInput()
    {
        if (_input == null) return;
        _input.Heard -= Heard;
        try { _input.Dispose(); } catch (NAudio.MmException) { }
        _input = null;
    }

    /// <summary>Opens the window and gives back the recorded sound, or null.</summary>
    public static GameSound? Ask(Window? owner)
    {
        var w = new RecordWindow(owner);
        return w.ShowDialog() == true ? w.Made : null;
    }

    // ---- for the self-test
    internal void RecordForTest() => StartRecording();
    internal void StopForTest() => StopRecording();
    internal void UpdateForTest() => Update();
    internal void CutForTest(double from, double to) => _wave.Cut = (from, to);
    internal void SaveForTest() => Save();
    internal void RerecordForTest() { AudioPlayer.Stop(); Ready(); }
    internal string SayForTest => _say.Text;
    internal string[] ButtonsForTest => _buttons.Children.OfType<Button>().Select(b => ((TextBlock)((StackPanel)b.Content).Children[1]).Text).ToArray();
    internal double MeterForTest => _meter.Width / _meterBack.Width;
    internal int HeardForTest { get { lock (_lock) return _heard.Count; } }
    internal bool InputOpenForTest => _input != null;
    internal void DragHandleForTest(bool left, double x) => _wave.DragForTest(left, x);

    /// <summary>The sound's shape, with the two green handles once it's recorded.</summary>
    sealed class Wave : FrameworkElement
    {
        short[]? _s;
        int _most;
        bool _live;
        (double From, double To) _cut = (0, 1);
        int _dragging = -1; // 0 left handle, 1 right
        public double Playhead { get => _play; set { if (Math.Abs(value - _play) > 1e-4) { _play = value; InvalidateVisual(); } } }
        double _play = -1;

        public (double From, double To) Cut { get => _cut; set { _cut = (Math.Clamp(value.From, 0, 1), Math.Clamp(value.To, 0, 1)); InvalidateVisual(); } }

        public Wave()
        {
            Cursor = Cursors.Arrow;
            MouseLeftButtonDown += (_, e) =>
            {
                if (_s == null || _live) return;
                double x = e.GetPosition(this).X / ActualWidth;
                _dragging = Math.Abs(x - _cut.From) < Math.Abs(x - _cut.To) ? 0 : 1;
                CaptureMouse();
                Move(x);
            };
            MouseMove += (_, e) =>
            {
                double x = e.GetPosition(this).X / ActualWidth;
                if (_dragging >= 0) Move(x);
                else if (_s != null && !_live) Cursor = Math.Min(Math.Abs(x - _cut.From), Math.Abs(x - _cut.To)) * ActualWidth < 14 ? Cursors.SizeWE : Cursors.Arrow;
            };
            MouseLeftButtonUp += (_, _) => { _dragging = -1; ReleaseMouseCapture(); };
        }

        void Move(double x)
        {
            const double least = 0.02;
            Cut = _dragging == 0 ? (Math.Clamp(x, 0, _cut.To - least), _cut.To) : (_cut.From, Math.Clamp(x, _cut.From + least, 1));
        }

        public void DragForTest(bool left, double x) { _dragging = left ? 0 : 1; Move(x); _dragging = -1; }

        public void Show(Audio? a) { _s = a?.Channels[0]; _live = false; _cut = (0, 1); _play = -1; InvalidateVisual(); }
        public void ShowLive(short[] s, int most) { _s = s; _most = most; _live = true; InvalidateVisual(); }

        protected override void OnRender(DrawingContext g)
        {
            double w = ActualWidth, h = ActualHeight, mid = h / 2;
            g.DrawRoundedRectangle(Theme.Tone(0xF4F6FA), new Pen(Theme.Tone(0xD8DCE6), 1), new Rect(0, 0, w, h), 10, 10);
            if (_s == null || _s.Length == 0) { g.DrawLine(new Pen(Theme.Tone(0xC8CCD8), 2), new Point(12, mid), new Point(w - 12, mid)); return; }
            // While recording, the sound grows from the left across the whole time there is; afterwards it fills the box.
            int len = _live ? Math.Max(_most, _s.Length) : _s.Length;
            int bars = (int)(w / 3);
            var main = Art.B(_live ? 0xE8453Cu : 0x9A5AD8u);
            var dim = Art.B(0xC8C0D8);
            for (int b = 0; b < bars; b++)
            {
                int a = (int)((long)b * len / bars), z = (int)((long)(b + 1) * len / bars);
                if (a >= _s.Length) break;
                double peak = 0;
                for (int i = a; i < Math.Min(z, _s.Length); i++) peak = Math.Max(peak, Math.Abs(_s[i] / 32768.0));
                double bh = Math.Max(1.5, Math.Sqrt(peak) * (h / 2 - 10)), x = b * w / bars, f = (b + 0.5) / bars;
                bool inside = _live || (f >= _cut.From && f <= _cut.To);
                g.DrawRectangle(inside ? main : dim, null, new Rect(x + 0.5, mid - bh, Math.Max(1, w / bars - 1), bh * 2));
            }
            if (_live) return;
            // The handles: the cut part has a green frame, with a grip on each side.
            var green = Art.B(0x3EA858);
            double l = _cut.From * w, r = _cut.To * w;
            g.DrawRectangle(null, new Pen(green, 3), new Rect(l + 1.5, 1.5, Math.Max(0, r - l - 3), h - 3));
            foreach (var x in new[] { l, r })
            {
                g.DrawRoundedRectangle(green, null, new Rect(x - 7, mid - 22, 14, 44), 5, 5);
                g.DrawLine(new Pen(Brushes.White, 1.5), new Point(x - 2, mid - 10), new Point(x - 2, mid + 10));
                g.DrawLine(new Pen(Brushes.White, 1.5), new Point(x + 2, mid - 10), new Point(x + 2, mid + 10));
            }
            if (_play >= 0 && _play <= 1) g.DrawLine(new Pen(Theme.Tone(0x303648), 2), new Point(_play * w, 4), new Point(_play * w, h - 4));
        }
    }
}
