using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>The sound editor: a big wave to pick a part on, with editing above it and effects below it.</summary>
public sealed class SoundEditor : UserControl
{
    const uint Purple = 0xC85CC8;
    const double MaxSeconds = 600;

    /// <summary>Copied sound. It stays when another sound or game is opened.</summary>
    static Audio? _copied;

    readonly TextBox _name = new() { Width = 130, Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "The sound's name" };
    readonly WaveView _wave;
    readonly Button _undo, _redo, _paste, _cut;
    readonly Button _play;
    readonly Path _playIcon = new() { Fill = Theme.OnMain };
    static readonly Geometry Triangle = Geometry.Parse("M0,0 L17,10 L0,20 Z"), Square = Geometry.Parse("M0,0 H16 V16 H0 Z");
    readonly TextBlock _time = new() { FontWeight = FontWeights.SemiBold, FontSize = 13 };
    readonly TextBlock _size = new() { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock _hint = new() { Foreground = Theme.Tone(0x808080), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    static readonly FontFamily Icons = new("Segoe MDL2 Assets");
    Audio? _audio;
    string _shown = "";
    double _playStart;
    bool _playing;

    /// <summary>The sound was edited.</summary>
    public event Action<Audio>? Edited;
    /// <summary>A part should become a sound of its own.</summary>
    public event Action<Audio>? NewSound;
    /// <summary>Everything was picked and deleted.</summary>
    public event Action? DeletedAll;
    public event Action<string>? Renamed;
    public event Action? UndoAsked, RedoAsked;
    public event Action<string>? Problem;
    public Func<(bool Undo, bool Redo)>? CanStep;

    /// <summary>How many samples a second it has in the game, so it's played like that here too. 0: play it as it is.</summary>
    public int Quality { get; set; }
    Action? _change;
    readonly Button _changeSize = new() { Content = "Quality and size…", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed, ToolTip = "Choose how many KB this sound takes in the game" };
    /// <summary>What the button next to the size does. Without it there's no button.</summary>
    public Action? ChangeSize { set { _change = value; _changeSize.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible; } }

    public SoundEditor()
    {
        _wave = new WaveView(this);

        // ---- editing
        _undo = Act(Glyph(""), null, "Undo (Ctrl+Z)", () => { _wave.Clear(); UndoAsked?.Invoke(); });
        _redo = Act(Glyph(""), null, "Redo (Ctrl+Y)", () => { _wave.Clear(); RedoAsked?.Invoke(); });
        _paste = Act(Glyph(""), "Paste", "Put the copied sound in place of the picked part, at the line you right-clicked, or at the end (Ctrl+V)", Paste);
        _cut = Act(Glyph(""), "Delete", "Delete the picked part (Del)", DeletePart);
        var steps = new Border { BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _undo, _redo } } };
        var top = new WrapPanel
        {
            Children =
            {
                new TextBlock { Text = "Sound", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _name, steps, Line(),
                Act(Glyph(""), "Copy", "Copy the picked part, or the whole sound (Ctrl+C)", Copy),
                _paste,
                Act(Glyph(""), "Copy to New", "Make a new sound from the picked part, or from the whole sound", () => { if (Picked() is { } p) NewSound?.Invoke(SoundEdits.Part(_audio!, p.From, p.To)); }),
                Line(), _cut,
            },
        };

        // ---- playing and effects
        _play = new Button { Width = 50, Height = 50, Content = _playIcon, Template = Round, Background = Theme.Main, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        _play.Click += (_, _) => Toggle();
        _changeSize.Click += (_, _) => { FinishTyping(); Stop(); _change?.Invoke(); };
        _size.VerticalAlignment = _time.VerticalAlignment = VerticalAlignment.Center;
        var effects = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        void Fx(UIElement icon, string label, string tip, SoundEffect fx) => effects.Children.Add(Act(icon, label, tip + " Changes the picked part, or the whole sound.", () => Effect(fx)));
        Fx(Drawn("M0,2 L8.5,8 L0,14 Z M8.5,2 L17,8 L8.5,14 Z"), "Faster", "Shorter and higher.", SoundEffect.Faster);
        Fx(Drawn("M17,2 L8.5,8 L17,14 Z M8.5,2 L0,8 L8.5,14 Z"), "Slower", "Longer and deeper.", SoundEffect.Slower);
        Fx(Drawn("M0,5 H3.6 L8.4,1 V15 L3.6,11 H0 Z M10,5 Q12.4,8 10,11 L11,12 Q14.4,8 11,4 Z M12.6,2.6 Q16.6,8 12.6,13.4 L13.7,14.3 Q18.4,8 13.7,1.7 Z"), "Louder", "Turns it up.", SoundEffect.Louder);
        Fx(Drawn("M0,5 H3.6 L8.4,1 V15 L3.6,11 H0 Z M10,5 Q12.4,8 10,11 L11,12 Q14.4,8 11,4 Z"), "Softer", "Turns it down.", SoundEffect.Softer);
        Fx(Drawn("M0,5 H3.6 L8.4,1 V15 L3.6,11 H0 Z M10.4,6 L11.6,4.8 L16.6,9.8 L15.4,11 Z M15.4,4.8 L16.6,6 L11.6,11 L10.4,9.8 Z"), "Mute", "Makes it silent.", SoundEffect.Mute);
        Fx(Drawn("M0,7.4 L13,1 L13,15 L0,8.6 Z M15,0 H16.4 V16 H15 Z"), "Fade in", "Starts silent and gets louder.", SoundEffect.FadeIn);
        Fx(Drawn("M16.4,7.4 L3.4,1 L3.4,15 L16.4,8.6 Z M0,0 H1.4 V16 H0 Z"), "Fade out", "Gets softer until it's silent.", SoundEffect.FadeOut);
        Fx(Glyph("", Purple), "Reverse", "Plays it backwards.", SoundEffect.Reverse);
        Fx(Glyph("", Purple), "Robot", "Sounds like a robot.", SoundEffect.Robot);
        Fx(Drawn("M0,6 H2.4 V10 H0 Z M4,3.6 Q7.6,8 4,12.4 L5.2,13.4 Q9.8,8 5.2,2.6 Z M8,1.4 Q13.2,8 8,14.6 L9.2,15.6 Q15.4,8 9.2,.4 Z"), "Echo", "Repeats it a few times, softer and softer.", SoundEffect.Echo);
        var playLine = Line();
        DockPanel.SetDock(_play, Dock.Left); DockPanel.SetDock(playLine, Dock.Left);
        var below = new DockPanel { Margin = new Thickness(0, 12, 0, 8), Children = { _play, playLine, effects } };
        var foot = new StackPanel { Children = { below, new Grid { Children = { _time, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _size, _changeSize } } } }, _hint } };

        var frame = new Border { BorderBrush = Theme.Tone(0xD4C4D8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = _wave, MinHeight = 120, MaxHeight = 340, Margin = new Thickness(0, 12, 0, 0) };
        Grid.SetRow(frame, 1); Grid.SetRow(foot, 2);
        Content = new Grid
        {
            Margin = new Thickness(16, 12, 16, 12),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MaxHeight = 352 }, new RowDefinition { Height = GridLength.Auto } },
            Children = { top, frame, foot },
        };

        _name.LostKeyboardFocus += (_, _) => FinishTyping();
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FinishTyping(); _wave.Focus(); e.Handled = true; } };
        _timer.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) =>
        {
            if (_window != null) _window.PreviewMouseLeftButtonDown -= ClickedOff;
            _window = IsVisible ? Window.GetWindow(this) : null;
            if (_window != null) _window.PreviewMouseLeftButtonDown += ClickedOff;
            if (!IsVisible) Stop();
        };
        Update();
    }

    Window? _window;

    /// <summary>A click anywhere off the wave picks nothing. Buttons and boxes don't count: they work with what's picked.</summary>
    void ClickedOff(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == _wave || d is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ScrollBar or MenuItem or ComboBox) return;
        if (_wave.From >= 0) _wave.Clear();
    }

    // ================================================================ looks

    static TextBlock Glyph(string g, uint? color = null) => new() { Text = g, FontFamily = Icons, FontSize = 17, Foreground = color is { } c ? BlockArt.Tone(c) : Theme.MainInk, HorizontalAlignment = HorizontalAlignment.Center };
    static Path Drawn(string data) => new() { Data = Geometry.Parse(data), Fill = BlockArt.Tone(Purple), Height = 16, Width = 17, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
    static Rectangle Line() => new() { Width = 1, Height = 40, Stroke = Theme.Tone(0xC4C8D0), StrokeDashArray = new DoubleCollection { 3, 3 }, Margin = new Thickness(10, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };

    static readonly ControlTemplate Flat = Template("<Border x:Name='b' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'><ContentPresenter/></Border><ControlTemplate.Triggers>" +
        "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#30C85CC8'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Background' Value='#60C85CC8'/></Trigger>" +
        "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.38'/></Trigger></ControlTemplate.Triggers>");
    static readonly ControlTemplate Round = Template("<Border x:Name='b' Background='{TemplateBinding Background}' CornerRadius='25'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers>" +
        "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger></ControlTemplate.Triggers>");
    static ControlTemplate Template(string inside) => (ControlTemplate)XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" + inside + "</ControlTemplate>");

    Button Act(UIElement icon, string? label, string tip, Action act)
    {
        var body = new StackPanel { Children = { icon } };
        if (label != null) body.Children.Add(new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0), Foreground = Theme.Ink });
        // The wave keeps the keyboard, so Space and Delete go on working after a click here.
        var b = new Button { Content = body, Template = Flat, Padding = label == null ? new Thickness(8, 5, 8, 5) : new Thickness(3, 5, 3, 5), MinWidth = label == null ? 30 : 48, ToolTip = tip, Focusable = false };
        ToolTipService.SetShowOnDisabled(b, true);
        b.Click += (_, _) => { FinishTyping(); act(); };
        return b;
    }

    // ================================================================ showing a sound

    /// <summary>Shows a sound. The picked part stays if it's still the same one.</summary>
    public void Show(string name, Audio a)
    {
        if (name != _shown && !(_name.IsKeyboardFocused && _audio == a)) _wave.Clear();
        _shown = name;
        _name.Text = name;
        _audio = a;
        _wave.Show(a);
        Update();
    }

    public WaveView Wave => _wave;

    /// <summary>Takes over a name that's still being typed.</summary>
    public void FinishTyping()
    {
        var n = _name.Text.Trim();
        if (n.Length == 0 || n == _shown) { _name.Text = _shown; return; }
        _shown = n;
        Renamed?.Invoke(n);
    }

    static string Clock(double s) => $"{(int)(s / 60):00}:{Math.Floor(s % 60 * 100) / 100:00.00}";

    void Update()
    {
        var (undo, redo) = CanStep?.Invoke() ?? (false, false);
        _undo.IsEnabled = undo; _redo.IsEnabled = redo;
        _paste.IsEnabled = _copied != null;
        bool part = _wave.To > _wave.From;
        _cut.IsEnabled = part;
        _playIcon.Data = _playing ? Square : Triangle;
        _playIcon.Margin = _playing ? default : new Thickness(4, 0, 0, 0);
        _play.ToolTip = _playing ? "Stop (Space)" : part ? "Play the picked part (Space)" : "Play (Space)";
        if (_audio is not { } a) return;
        _time.Text = $"{Clock(_playing ? _wave.Head / a.Rate : Math.Max(0, _wave.From) / (double)a.Rate)} / {Clock(a.Seconds)}";
        int rate = Quality == 0 ? GameSound.RateIn(a, GameSound.MostRate) : GameSound.RateIn(a, Quality);
        _size.Text = $"Takes {RoomPicker.Words(GameSound.BytesAt(a, rate))} in the game";
        _size.ToolTip = $"{rate:N0} Hz. All sounds together have to fit in about 3 MB (nearly 5 minutes). Only sounds that a block uses are put in the game.";
        _hint.Text = part ? _wave.To - _wave.From >= a.Length ? "The whole sound is picked. Click next to the wave to pick nothing." : $"{(_wave.To - _wave.From) / (double)a.Rate:0.00} seconds picked. The buttons change only this part. Click anywhere else to pick nothing."
            : "Click the wave to pick the whole sound, or drag over it to pick a part. Right-click to choose where to paste or play from.";
    }

    internal void PickChanged() { if (!_playing) Update(); else { _cut.IsEnabled = _wave.To > _wave.From; } }

    // ================================================================ playing

    /// <summary>Plays the picked part, or everything from where you clicked.</summary>
    public void Play()
    {
        if (_audio is not { Length: > 0 } a) return;
        bool part = _wave.To > _wave.From;
        int from = Math.Max(0, _wave.From), to = part ? _wave.To : a.Length;
        if (from >= to) from = 0;
        _playStart = from;
        var heard = SoundEdits.Part(a, from, to);
        if (Quality > 0 && Quality < a.Rate) heard = AudioTools.Resample(heard, Quality);
        AudioPlayer.Play(heard);
        _playing = true;
        _wave.Head = from;
        _timer.Start();
        Update();
    }

    public void Stop()
    {
        if (!_playing) return;
        AudioPlayer.Stop();
        Ended();
    }

    void Ended()
    {
        _playing = false;
        _timer.Stop();
        _wave.Head = -1;
        Update();
    }

    public bool Playing => _playing;
    internal void Toggle() { FinishTyping(); if (_playing) Stop(); else Play(); }

    void Tick()
    {
        if (!AudioPlayer.IsPlaying || _audio is not { } a) { Ended(); return; }
        // What has been sent to the speakers is a little ahead of what's heard.
        _wave.Head = Math.Min(a.Length, _playStart + Math.Max(0, AudioPlayer.PositionSeconds - 0.12) * a.Rate);
        _time.Text = $"{Clock(_wave.Head / a.Rate)} / {Clock(a.Seconds)}";
    }

    // ================================================================ editing

    /// <summary>The picked part, or everything.</summary>
    (int From, int To)? Picked() => _audio is not { Length: > 0 } a ? null : _wave.To > _wave.From ? (_wave.From, _wave.To) : (0, a.Length);

    void Change(Audio a, int from, int to)
    {
        if (a.Seconds > MaxSeconds) { Problem?.Invoke("That would make the sound longer than 10 minutes."); return; }
        Stop();
        Edited?.Invoke(a);
        _wave.Pick(from, to);
    }

    public void Effect(SoundEffect fx)
    {
        if (Picked() is not { } p) return;
        bool part = _wave.To > _wave.From;
        var (a, end) = SoundEdits.Apply(_audio!, fx, p.From, p.To);
        if (part) Change(a, p.From, end); else Change(a, -1, -1);
    }

    public void Copy()
    {
        if (Picked() is not { } p) return;
        _copied = SoundEdits.Part(_audio!, p.From, p.To);
        Update();
    }

    public void Paste()
    {
        if (_copied is not { } c || _audio is not { } a) return;
        int from = _wave.From < 0 ? a.Length : _wave.From, to = Math.Max(from, _wave.To);
        var made = SoundEdits.Insert(a, from, to, c);
        Change(made, from, from + made.Length - (a.Length - (to - from)));
    }

    public void DeletePart()
    {
        if (_audio is not { } a || _wave.To <= _wave.From) return;
        if (_wave.To - _wave.From >= a.Length) { _wave.Clear(); DeletedAll?.Invoke(); return; }
        Change(SoundEdits.Remove(a, _wave.From, _wave.To), _wave.From, _wave.From);
    }

    // ================================================================ the wave

    public sealed class WaveView : FrameworkElement
    {
        readonly SoundEditor _e;
        Audio? _a;
        Geometry? _shape;
        Size _shapeSize;
        double _head = -1;
        int _anchor;
        double _startX;
        bool _dragging;

        /// <summary>The picked part in samples. Both the same: only a place. -1: nothing.</summary>
        public int From { get; private set; } = -1;
        public int To { get; private set; } = -1;
        /// <summary>Where it's playing now, in samples.</summary>
        public double Head { get => _head; set { _head = value; InvalidateVisual(); } }

        public WaveView(SoundEditor e)
        {
            _e = e;
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;
            Cursor = Cursors.IBeam;
        }

        public void Show(Audio a)
        {
            if (_a != a) _shape = null;
            _a = a;
            From = Math.Min(From, a.Length); To = Math.Min(To, a.Length);
            InvalidateVisual();
        }

        public void Clear() => Pick(-1, -1);

        public void Pick(int from, int to)
        {
            int n = _a?.Length ?? 0;
            From = Math.Min(from, n); To = Math.Min(to, n);
            InvalidateVisual();
            _e.PickChanged();
        }

        /// <summary>A smooth outline through the loudest moments.</summary>
        static Geometry Outline(short[] s, Size size)
        {
            const double step = 4;
            int n = Math.Max(2, (int)(size.Width / step) + 1);
            var raw = new double[n];
            for (int i = 0; i < n; i++)
            {
                long from = (long)i * s.Length / n, to = Math.Max(from + 1, (long)(i + 1) * s.Length / n);
                int top = 0;
                for (long k = from; k < Math.Min(to, s.Length); k++) top = Math.Max(top, Math.Abs((int)s[k]));
                raw[i] = top / 32768.0;
            }
            double mid = size.Height / 2, w = size.Width / (n - 1);
            double Y(int i) => Math.Max(1.2, ((raw[Math.Max(0, i - 1)] + raw[i] * 2 + raw[Math.Min(n - 1, i + 1)]) / 4) * (mid - 6));
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(0, mid - Y(0)), true, true);
                // Curves through the middles of the points.
                for (int i = 1; i < n; i++) c.QuadraticBezierTo(new Point((i - 1) * w, mid - Y(i - 1)), new Point((i - .5) * w, mid - (Y(i - 1) + Y(i)) / 2), true, true);
                c.LineTo(new Point(size.Width, mid - Y(n - 1)), true, true);
                c.LineTo(new Point(size.Width, mid + Y(n - 1)), true, true);
                for (int i = n - 1; i > 0; i--) c.QuadraticBezierTo(new Point(i * w, mid + Y(i)), new Point((i - .5) * w, mid + (Y(i - 1) + Y(i)) / 2), true, true);
                c.LineTo(new Point(0, mid + Y(0)), true, true);
            }
            g.Freeze();
            return g;
        }

        double X(double sample) => _a is { Length: > 0 } a ? sample / a.Length * ActualWidth : 0;
        int Sample(double x) => _a is not { } a || ActualWidth <= 0 ? 0 : (int)Math.Round(Math.Clamp(x / ActualWidth, 0, 1) * a.Length);

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(BlockArt.Tone(Theme.Dark ? 0x2E1F2Eu : 0xFBF1FBu), null, new Rect(RenderSize));
            if (_a is not { Length: > 0 } a || ActualWidth < 4) return;
            if (_shape == null || _shapeSize != RenderSize) { _shape = Outline(a.Channels[0], RenderSize); _shapeSize = RenderSize; }
            dc.DrawGeometry(BlockArt.Tone(Theme.Dark ? 0xDE90DEu : 0xE3A0E3u), new Pen(BlockArt.Tone(0xB43CB4), 1.6), _shape);
            if (To > From)
            {
                var r = new Rect(new Point(X(From), 0), new Point(X(To), ActualHeight));
                dc.DrawRectangle(Theme.MainSoft, null, r);
                var edge = new Pen(Theme.Main, 2);
                dc.DrawLine(edge, new Point(r.Left + 1, 0), new Point(r.Left + 1, ActualHeight));
                dc.DrawLine(edge, new Point(r.Right - 1, 0), new Point(r.Right - 1, ActualHeight));
                // Round handles on both ends of both edges, to hold and slide.
                foreach (double x in new[] { r.Left + 1, r.Right - 1 })
                    foreach (double y in new[] { Knob, ActualHeight - Knob })
                        dc.DrawEllipse(Theme.Main, new Pen(Theme.OnMain, 1.5), new Point(Math.Clamp(x, Knob, ActualWidth - Knob), y), Knob, Knob);
            }
            else if (From >= 0) Mark(dc, X(From), Theme.Main, 1.5);
            if (_head >= 0) Mark(dc, X(_head), Theme.Ink, 2);
        }

        const double Knob = 7, Grab = 10;
        internal bool HandlesShownForTest => To > From;

        void Mark(DrawingContext dc, double x, Brush b, double w) { x = Math.Clamp(x, 1, ActualWidth - 1); dc.DrawLine(new Pen(b, w), new Point(x, 0), new Point(x, ActualHeight)); }
        protected override void OnRenderSizeChanged(SizeChangedInfo i) => InvalidateVisual();

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _e.FinishTyping();
            Focus();
            CaptureMouse();
            Press(e.GetPosition(this).X, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            e.Handled = true;
        }

        /// <summary>The button went down. Nothing changes until it's clear if this is a click or a drag.</summary>
        public void Press(double x, bool more = false)
        {
            _startX = x;
            _dragging = true;
            _anchor = Sample(x);
            // Near an edge of the picked part (or with Shift), that edge moves.
            if (To > From && Math.Abs(x - X(From)) < Grab && Math.Abs(x - X(From)) <= Math.Abs(x - X(To))) _anchor = To;
            else if (To > From && Math.Abs(x - X(To)) < Grab) _anchor = From;
            else if (more && From >= 0) _anchor = From;
            else { _dragging = false; return; }
        }

        /// <summary>The button went up without dragging: a click picks the whole sound, and a click next to the picked part unpicks it.</summary>
        public void Release(double x)
        {
            if (_dragging) { _dragging = false; return; }
            if (To <= From) Pick(0, _a?.Length ?? 0);
            else if (Sample(x) < From || Sample(x) > To) Clear();
        }

        /// <summary>The right button puts a line, to paste or play from there.</summary>
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            _e.FinishTyping();
            Focus();
            int at = Sample(e.GetPosition(this).X);
            Pick(at, at);
            e.Handled = true;
        }

        public void DragTo(double x)
        {
            if (!_dragging && Math.Abs(x - _startX) < 4) return; // a click that shook a little
            _dragging = true;
            int at = Sample(x);
            Pick(Math.Min(_anchor, at), Math.Max(_anchor, at));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X;
            if (IsMouseCaptured) DragTo(x);
            else Cursor = To > From && (Math.Abs(x - X(From)) < Grab || Math.Abs(x - X(To)) < Grab) ? Cursors.SizeWE : Cursors.IBeam;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (!IsMouseCaptured) return; ReleaseMouseCapture(); Release(e.GetPosition(this).X); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Space: _e.Toggle(); break;
                case Key.Delete or Key.Back: _e.DeletePart(); break;
                case Key.Escape: Clear(); break;
                case Key.A when ctrl: Pick(0, _a?.Length ?? 0); break;
                case Key.C when ctrl: _e.Copy(); break;
                case Key.X when ctrl: if (To > From) { _e.Copy(); _e.DeletePart(); } break;
                case Key.V when ctrl: _e.Paste(); break;
                default: e.Handled = false; break;
            }
        }
    }
}
