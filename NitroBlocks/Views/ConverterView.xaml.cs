using NitroBlocks.Services;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Images;
using NitroBlocks.Nds;
using Frame = NitroBlocks.Converters.Frame;

namespace NitroBlocks.Views;

public enum ConvertKind { Background, Sprite, TileSheet, Texture, Font, SoundEffect, Music, Midi, Text }

public partial class ConverterView : UserControl
{
    readonly Window _owner;
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _player = new();
    List<Frame>? _frames;
    bool _isGif;
    string? _filePath;
    FontFamily? _fontFromFile;
    ConvertResult? _result;
    int _frame, _job;
    bool _ready;
    Audio? _sound;
    string? _soundLabel;
    byte[]? _midi;

    public ConverterView(Window owner)
    {
        _owner = owner;
        InitializeComponent();
        Panes.Remember(Parts, "converter");
        foreach (var s in TextureEncoder.Sizes.Take(7)) { TexW.Items.Add(s); TexH.Items.Add(s); }
        TexW.SelectedItem = 64; TexH.SelectedItem = 64;
        foreach (var c in FontMaker.CharacterSets) FontChars.Items.Add(c);
        FontChars.SelectedIndex = 0;
        var families = Fonts.SystemFontFamilies.Select(f => f.Source).Where(n => !n.StartsWith("@")).OrderBy(n => n).ToList();
        foreach (var f in families) FontFamilyBox.Items.Add(f);
        FontFamilyBox.SelectedItem = families.Contains("Segoe UI") ? "Segoe UI" : families.FirstOrDefault();
        FontSizeText.Text = $"{FontSizeSlider.Value:0} px";
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = Run(); };
        _player.Tick += (_, _) => NextFrame();
        AudioPlayer.Stopped += () => Dispatcher.BeginInvoke(() => SoundPlay.Content = "▶ Play sound");
        _ready = true;
        UpdateOptionVisibility();
    }

    public ConvertKind Kind =>
        KindSprite.IsChecked == true ? ConvertKind.Sprite :
        KindTiles.IsChecked == true ? ConvertKind.TileSheet :
        KindTexture.IsChecked == true ? ConvertKind.Texture :
        KindFont.IsChecked == true ? ConvertKind.Font :
        KindSfx.IsChecked == true ? ConvertKind.SoundEffect :
        KindMusic.IsChecked == true ? ConvertKind.Music :
        KindMidi.IsChecked == true ? ConvertKind.Midi :
        KindText.IsChecked == true ? ConvertKind.Text : ConvertKind.Background;

    bool IsSoundKind => Kind is ConvertKind.SoundEffect or ConvertKind.Music or ConvertKind.Midi;

    public ConvertResult? Result => _result;

    // ================================================================ input

    public void SetKind(ConvertKind k)
    {
        (k switch
        {
            ConvertKind.Sprite => KindSprite,
            ConvertKind.TileSheet => KindTiles,
            ConvertKind.Texture => KindTexture,
            ConvertKind.Font => KindFont,
            ConvertKind.SoundEffect => KindSfx,
            ConvertKind.Music => KindMusic,
            ConvertKind.Midi => KindMidi,
            ConvertKind.Text => KindText,
            _ => KindBg,
        }).IsChecked = true;
    }

    static readonly string[] SoundExts = { ".wav", ".mp3", ".ogg", ".flac", ".m4a", ".aac", ".wma" };
    static bool IsMidiFile(string p) => p.EndsWith(".mid", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".midi", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".rmi", StringComparison.OrdinalIgnoreCase);
    static bool IsSoundFile(string p) => SoundExts.Contains(Path.GetExtension(p).ToLowerInvariant());

    /// <summary>Opens a sound or MIDI file (picks the right kind if needed).</summary>
    public void LoadSound(string path)
    {
        try
        {
            AudioPlayer.Stop();
            if (IsMidiFile(path))
            {
                _midi = File.ReadAllBytes(path);
                MidiFile.Parse(_midi); // check it now so the error shows here
                if (Kind != ConvertKind.Midi) KindMidi.IsChecked = true;
            }
            else
            {
                _sound = AudioTools.Load(path);
                if (Kind is not (ConvertKind.SoundEffect or ConvertKind.Music)) (_sound.Seconds > 10 ? KindMusic : KindSfx).IsChecked = true;
            }
            _soundLabel = Path.GetFileName(path);
            _filePath = path;
            NameBox.Text = SafeName(Path.GetFileNameWithoutExtension(path));
            UpdateOptionVisibility();
            Schedule();
        }
        catch (Exception ex)
        {
            MessageBox.Show(_owner, "That file couldn't be opened as a sound.\n\n" + ex.Message, "Convert for DS", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void SoundBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = Kind == ConvertKind.Midi
            ? new OpenFileDialog { Filter = "MIDI songs (*.mid;*.midi;*.rmi)|*.mid;*.midi;*.rmi|All files (*.*)|*.*", Title = "Choose a MIDI song" }
            : new OpenFileDialog { Filter = AudioTools.Filter, Title = "Choose a sound" };
        if (dlg.ShowDialog(_owner) == true) LoadSound(dlg.FileName);
    }

    void TextFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*", Title = "Choose a text file" };
        if (dlg.ShowDialog(_owner) != true) return;
        LoadText(dlg.FileName);
    }

    public void LoadText(string path)
    {
        var (text, _) = Services.FileSniffer.DecodeText(File.ReadAllBytes(path));
        TextInput.Text = text;
        _filePath = path;
        NameBox.Text = SafeName(Path.GetFileNameWithoutExtension(path));
    }

    public void SetText(string text) => TextInput.Text = text;

    void SoundPlay_Click(object sender, RoutedEventArgs e)
    {
        if (AudioPlayer.IsPlaying) { AudioPlayer.Stop(); return; }
        if (_result?.Audio is not { } a) return;
        AudioPlayer.Play(a);
        SoundPlay.Content = "■ Stop";
    }

    public void LoadFile(string path)
    {
        if (IsMidiFile(path) || IsSoundFile(path)) { LoadSound(path); return; }
        if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) { KindText.IsChecked = true; LoadText(path); return; }
        try
        {
            var frames = ImageLoader.Load(path);
            SetFrames(frames, Path.GetFileName(path));
            _filePath = path;
            NameBox.Text = SafeName(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex)
        {
            MessageBox.Show(_owner, "That file couldn't be opened as a picture.\n\n" + ex.Message, "Convert for DS", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    List<Frame>? _uncut;
    string _label = "";

    /// <summary>Always starts from the picture as it was opened.</summary>
    void Part_Click(object sender, RoutedEventArgs e)
    {
        if (_uncut is not { } all) return;
        if (PictureWindow.AskOne(_owner, all, _label, PictureUse.Other) is not { } pick) return;
        SetFrames(pick.MadeFrames(), _label);
        _uncut = all;
    }

    public void SetFrames(List<Frame> frames, string label)
    {
        _frames = _uncut = frames;
        _label = label;
        PartButton.IsEnabled = true;
        _isGif = frames.Count > 1;
        var f = frames[0].Image;
        FileText.Text = $"{label}  ({f.Width}×{f.Height}{(_isGif ? $", {frames.Count} frames" : "")})";
        FileText.Foreground = Theme.Tone(0x000000);
        if (_isGif && KindBg.IsChecked == true) KindSprite.IsChecked = true;
        UpdateOptionVisibility();
        Schedule();
    }

    static string SafeName(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '_').ToArray();
        var name = new string(chars).Trim('_');
        return name.Length == 0 ? "picture" : name.Length > 24 ? name[..24] : name;
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = ImageLoader.Filter, Title = "Choose a picture to convert" };
        if (dlg.ShowDialog(_owner) == true) LoadFile(dlg.FileName);
    }

    void FontFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Fonts (*.ttf;*.otf)|*.ttf;*.otf", Title = "Choose a font file" };
        if (dlg.ShowDialog(_owner) != true) return;
        try
        {
            _fontFromFile = FontMaker.FromFile(dlg.FileName);
            FontFileText.Text = "Using " + Path.GetFileName(dlg.FileName);
            NameBox.Text = SafeName(Path.GetFileNameWithoutExtension(dlg.FileName));
            Schedule();
        }
        catch (Exception ex)
        {
            MessageBox.Show(_owner, "That font file couldn't be used.\n\n" + ex.Message, "Convert for DS");
        }
    }

    void View_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void View_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        var f = files[0];
        if (f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
        {
            KindFont.IsChecked = true;
            try { _fontFromFile = FontMaker.FromFile(f); FontFileText.Text = "Using " + Path.GetFileName(f); Schedule(); } catch { }
            return;
        }
        if (IsMidiFile(f) || IsSoundFile(f) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) { LoadFile(f); return; }
        if (KindFont.IsChecked == true || IsSoundKind || Kind == ConvertKind.Text) KindBg.IsChecked = true;
        LoadFile(f);
    }

    // ================================================================ options

    void Kind_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        UpdateOptionVisibility();
        Schedule();
    }

    void UpdateOptionVisibility()
    {
        var k = Kind;
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        bool font = k == ConvertKind.Font;
        bool sound = k is ConvertKind.SoundEffect or ConvertKind.Music or ConvertKind.Midi, text = k == ConvertKind.Text;
        bool picture = !font && !sound && !text;
        Step2Title.Text = font ? "2. Pick a font" : k == ConvertKind.Midi ? "2. Pick a MIDI song" : sound ? "2. Pick a sound" : text ? "2. Write the text" : "2. Pick a picture";
        PicturePick.Visibility = V(picture);
        SoundPick.Visibility = V(sound);
        TextPick.Visibility = V(text);
        SoundBrowse.Content = k == ConvertKind.Midi ? "Choose MIDI..." : "Choose Sound...";
        bool haveIt = k == ConvertKind.Midi ? _midi != null && _soundLabel != null && IsMidiFile(_soundLabel) : _sound != null && _soundLabel != null && !IsMidiFile(_soundLabel);
        SoundFileText.Text = haveIt ? _soundLabel + (k != ConvertKind.Midi && _sound != null ? $"  ({_sound.Seconds:0.0} s, {(_sound.Stereo ? "stereo" : "mono")})" : "") : "or drop one onto this window";
        SoundFileText.Foreground = haveIt ? Theme.Tone(0x000000) : Theme.Tone(0x808080);
        SoundOptions.Visibility = V(k is ConvertKind.SoundEffect or ConvertKind.Music);
        SoundStereo.Visibility = V(k == ConvertKind.Music);
        SoundTrim.Visibility = V(k == ConvertKind.SoundEffect);
        LoopOptions.Visibility = V(sound);
        LoopStartPanel.Visibility = V(k != ConvertKind.Midi && SoundLoop.IsChecked == true);
        TextOptions.Visibility = V(text);
        FitOptions.Visibility = V(false);
        ColorOptions.Visibility = V(false);
        SaveHint.Text = sound ? "To change sounds inside a game, open its sound archive (.sdat) from the Files tab."
                      : text ? "To change a game's own text, open its text file (BMG) from the Files tab: it opens as editable messages."
                      : "To put a picture straight into a game, open the game's Images tab and use Replace with Picture.";
        if (sound || text)
        {
            BgOptions.Visibility = SpriteOptions.Visibility = TextureOptions.Visibility = FontOptions.Visibility = Dither.Visibility = ReuseFlipped.Visibility = Visibility.Collapsed;
            FontPick.Visibility = Visibility.Collapsed;
            if (NameBox.Text is "picture" or "font" or "sound" or "song" or "text") NameBox.Text = k == ConvertKind.Midi ? "song" : text ? "text" : "sound";
            return;
        }
        if (NameBox.Text is "sound" or "song" or "text") NameBox.Text = font ? "font" : "picture";
        FontPick.Visibility = V(font);
        BgOptions.Visibility = V(k == ConvertKind.Background);
        FitOptions.Visibility = V(k is ConvertKind.Background or ConvertKind.Texture);
        SpriteOptions.Visibility = V(k == ConvertKind.Sprite);
        StripOptions.Visibility = V(!_isGif);
        GifText.Visibility = V(_isGif);
        if (_isGif && _frames != null) GifText.Text = $"Animated GIF: {_frames.Count} frames, with the timing from the GIF.";
        TextureOptions.Visibility = V(k == ConvertKind.Texture);
        ColorOptions.Visibility = V(k is ConvertKind.Background or ConvertKind.Sprite or ConvertKind.TileSheet);
        Dither.Visibility = V(!font);
        ReuseFlipped.Visibility = V(k == ConvertKind.Background);
        FontOptions.Visibility = V(font);
        if (font && NameBox.Text == "picture") NameBox.Text = "font";
        if (!font && NameBox.Text == "font") NameBox.Text = "picture";
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready && sender == SoundLoop) UpdateOptionVisibility();
        Schedule();
    }

    void FontSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeText != null) FontSizeText.Text = $"{FontSizeSlider.Value:0} px";
        Schedule();
    }

    void Schedule()
    {
        if (!_ready) return;
        _debounce.Stop();
        _debounce.Start();
    }

    static int Int(TextBox b, int fallback) => int.TryParse(b.Text.Trim(), out var v) && v >= 0 ? v : fallback;

    // ================================================================ converting

    /// <summary>Converts with the current options (also used by tests).</summary>
    public async Task Run()
    {
        _debounce.Stop();
        int job = ++_job;
        var kind = Kind;
        string name = SafeName(NameBox.Text);
        if (kind == ConvertKind.Font)
        {
            try
            {
                var family = _fontFromFile ?? new FontFamily(FontFamilyBox.SelectedItem as string ?? "Segoe UI");
                var codes = FontMaker.Codes(FontChars.SelectedIndex, FontSample.Text);
                var r = FontMaker.Convert(family, name, (int)FontSizeSlider.Value, FontBold.IsChecked == true, FontShades.SelectedIndex == 0 ? 1 : 2, codes, FontSample.Text);
                Show(r, null);
            }
            catch (Exception ex) { ShowError(ex.Message); }
            return;
        }

        if (kind == ConvertKind.Text)
        {
            try
            {
                int enc = int.Parse((TextEncoding.SelectedItem as ComboBoxItem)?.Tag as string ?? "2");
                var input = TextInput.Text;
                var r = await Task.Run(() => TextConverter.Convert(input, name, enc));
                if (job == _job) Show(r, null);
            }
            catch (Exception ex) { if (job == _job) ShowError(ex.Message); }
            return;
        }
        if (kind is ConvertKind.SoundEffect or ConvertKind.Music or ConvertKind.Midi)
        {
            var sound = _sound;
            var midi = _midi;
            if (kind == ConvertKind.Midi ? midi == null : sound == null) { ShowEmpty(); return; }
            int rate = int.Parse((SoundRate.SelectedItem as ComboBoxItem)?.Tag as string ?? "16384");
            int type = Math.Max(0, SoundType.SelectedIndex);
            bool loop = SoundLoop.IsChecked == true, stereo = SoundStereo.IsChecked == true, norm = SoundNormalize.IsChecked == true, trim = SoundTrim.IsChecked == true;
            double loopAt = double.TryParse(LoopStart.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var la) && la >= 0 ? la : 0;
            ShowBusy(kind == ConvertKind.Midi ? "Playing the song with the DS instruments…" : "Converting the sound…");
            try
            {
                var r = await Task.Run(() => kind switch
                {
                    ConvertKind.Midi => SoundConverter.Midi(midi!, name, loop),
                    ConvertKind.Music => SoundConverter.Music(sound!, name, rate, type, stereo, loop, loopAt, norm),
                    _ => SoundConverter.SoundEffect(sound!, name, rate, type, loop, loopAt, norm, trim),
                });
                if (job == _job) Show(r, null);
            }
            catch (Exception ex) { if (job == _job) ShowError(ex.Message); }
            return;
        }

        if (_frames == null) { ShowEmpty(); return; }
        var frames = _frames;
        bool bpp8 = ColorsBox.SelectedIndex == 1, dither = Dither.IsChecked == true, sharp = PixelArt.IsChecked == true;
        var fit = (FitMode)Math.Max(0, FitBox.SelectedIndex);
        int bgSize = BgSize.SelectedIndex;
        bool reuse = ReuseFlipped.IsChecked == true;
        int fw = Int(FrameW, 0), fh = Int(FrameH, 0), ms = Math.Max(17, Int(FrameMs, 100));
        double scale = SpriteScale.SelectedIndex switch { 0 => 0.5, 2 => 2, _ => 1 };
        int tw = TexW.SelectedItem as int? ?? 64, th = TexH.SelectedItem as int? ?? 64;
        int format = int.Parse((TexFormat.SelectedItem as ComboBoxItem)?.Tag as string ?? "3");
        bool isGif = _isGif;

        try
        {
            var (result, original) = await Task.Run(() =>
            {
                var first = frames[0].Image;
                switch (kind)
                {
                    case ConvertKind.Background:
                    {
                        var (w, h) = bgSize switch { 1 => (256, 256), 2 => (512, 256), 3 => (256, 512), 4 => (512, 512), 5 => (ImageLoader.RoundUp8(first.Width), ImageLoader.RoundUp8(first.Height)), _ => (256, 192) };
                        var img = bgSize == 5 ? first : ImageLoader.Fit(first, w, h, fit, sharp);
                        return (DsConverter.Background(img, name, bpp8, dither, reuse), img);
                    }
                    case ConvertKind.Sprite:
                    {
                        var list = isGif ? frames : ImageLoader.Split(first, fw, fh, ms);
                        if (scale != 1)
                            list = list.Select(f => new Frame(ImageLoader.Resize(f.Image, Math.Max(1, (int)(f.Image.Width * scale)), Math.Max(1, (int)(f.Image.Height * scale)), true), f.DelayMs)).ToList();
                        if (list.Count > 256) throw new InvalidOperationException($"That makes {list.Count} frames. Check the frame size (at most 256 frames).");
                        return (DsConverter.Sprite(list, name, bpp8, dither), list[0].Image);
                    }
                    case ConvertKind.TileSheet:
                        return (DsConverter.TileSheet(first, name, bpp8, dither), first);
                    default:
                    {
                        var img = ImageLoader.Fit(first, tw, th, fit, sharp);
                        return (DsConverter.Texture(img, name, format, dither), img);
                    }
                }
            });
            if (job != _job) return;
            Show(result, original);
        }
        catch (Exception ex)
        {
            if (job == _job) ShowError(ex.Message);
        }
    }

    Img? _original;

    void ShowBusy(string message)
    {
        Placeholder.Visibility = Visibility.Visible;
        ImageStack.Visibility = Visibility.Collapsed;
        TextPreview.Visibility = Visibility.Collapsed;
        PlaceholderText.Text = message;
    }

    void Show(ConvertResult r, Img? original)
    {
        _player.Stop();
        AudioPlayer.Stop();
        bool sound = r.Audio != null, text = r.Text != null;
        ZoomLabel.Visibility = ZoomSlider.Visibility = ZoomText.Visibility = sound || text ? Visibility.Collapsed : Visibility.Visible;
        PreviewSub.Text = sound ? "Press Play to hear it. This is read back from the real DS files." : "This preview is read back from the real DS files.";
        SoundPlay.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        TextPreview.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        PreviewTitle.Text = sound ? "How it will sound on the DS" : text ? "The messages in the DS file" : "How it will look on the DS";
        if (text)
        {
            _result = r;
            Placeholder.Visibility = Visibility.Collapsed;
            ImageStack.Visibility = Visibility.Collapsed;
            PlayBar.Visibility = Visibility.Collapsed;
            ShowOriginal.Visibility = Visibility.Collapsed;
            TextPreview.Text = r.Text;
            FactList.ItemsSource = r.Facts;
            WarningList.ItemsSource = r.Warnings;
            FileList.ItemsSource = r.Files.Select(f => new { f.Name, Size = FileTypes.FormatSize(f.Data.Length) }).ToList();
            SaveButton.IsEnabled = r.Files.Count > 0;
            return;
        }
        PlayButton.Content = "▶ Play";
        _result = r;
        _original = original;
        _frame = 0;
        Placeholder.Visibility = Visibility.Collapsed;
        ImageStack.Visibility = Visibility.Visible;
        FactList.ItemsSource = r.Facts;
        WarningList.ItemsSource = r.Warnings;
        FileList.ItemsSource = r.Files.Select(f => new { f.Name, Size = FileTypes.FormatSize(f.Data.Length) }).ToList();
        SaveButton.IsEnabled = r.Files.Count > 0;

        bool font = Kind == ConvertKind.Font;
        bool anim = !font && !sound && r.Preview.Count > 1;
        PlayBar.Visibility = anim ? Visibility.Visible : Visibility.Collapsed;
        ShowOriginal.Visibility = font || sound ? Visibility.Collapsed : Visibility.Visible;
        if (anim)
        {
            FrameSlider.Maximum = r.Preview.Count - 1;
            FrameSlider.Value = 0;
        }
        SecondLabel.Visibility = SecondFrame.Visibility = font ? Visibility.Visible : Visibility.Collapsed;
        ImageFrame.Background = font || sound ? Theme.Tone(0xFFFFFF) : (Brush)FindResource("Checker");
        if (font && r.Preview.Count > 1) Second.Source = ImageRenderer.ToBitmap(r.Preview[1]);

        var main = r.Preview[0];
        int longest = Math.Max(main.Width, main.Height);
        double avail = Math.Max(120, Math.Min(Canvas.ActualWidth, Canvas.ActualHeight) - 60);
        if (Canvas.ActualWidth <= 0) avail = 400;
        ZoomSlider.Value = sound ? 1 : Math.Clamp(Math.Floor(avail / Math.Max(1, longest)), 1, font ? 3 : 8);
        ShowFrame();
        if (anim) Play(true);
    }

    void ShowFrame()
    {
        if (_result == null) return;
        Img img = ShowOriginal.IsChecked == true && _original != null ? _original : _result.Preview[Math.Clamp(_frame, 0, _result.Preview.Count - 1)];
        Big.Source = ImageRenderer.ToBitmap(img);
        FrameText.Text = _result.Preview.Count > 1 ? $"frame {_frame + 1} of {_result.Preview.Count}" : "";
        ApplyZoom();
    }

    void ShowEmpty()
    {
        _result = null;
        ImageStack.Visibility = Visibility.Collapsed;
        TextPreview.Visibility = Visibility.Collapsed;
        SoundPlay.Visibility = Visibility.Collapsed;
        Placeholder.Visibility = Visibility.Visible;
        PlaceholderText.Text = Kind == ConvertKind.Midi ? "Choose a MIDI song to hear how it will sound on the DS."
            : IsSoundKind ? "Choose a sound to hear how it will sound on the DS." : "Choose a picture to see how it will look on the DS.";
        FactList.ItemsSource = null; WarningList.ItemsSource = null; FileList.ItemsSource = null;
        SaveButton.IsEnabled = false;
        PlayBar.Visibility = Visibility.Collapsed;
    }

    void ShowError(string message)
    {
        ShowEmpty();
        PlaceholderText.Text = "This can't be converted yet:\n\n" + message;
    }

    // ================================================================ preview controls

    void ApplyZoom()
    {
        double z = ZoomSlider.Value;
        Big.LayoutTransform = new ScaleTransform(z, z);
        Second.LayoutTransform = new ScaleTransform(Math.Max(1, z - 1), Math.Max(1, z - 1));
        ZoomText.Text = $"{z:0}×";
    }

    void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Big != null) ApplyZoom();
    }

    void Canvas_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        ZoomSlider.Value += e.Delta > 0 ? 1 : -1;
        e.Handled = true;
    }

    void ShowOriginal_Click(object sender, RoutedEventArgs e) => ShowFrame();

    void Play(bool on)
    {
        if (on && _result is { Preview.Count: > 1 })
        {
            PlayButton.Content = "❚❚ Pause";
            _player.Interval = TimeSpan.FromMilliseconds(Tick(_frame));
            _player.Start();
        }
        else
        {
            PlayButton.Content = "▶ Play";
            _player.Stop();
        }
    }

    double Tick(int f) => _result != null && f < _result.Durations.Count ? _result.Durations[f] * 1000.0 / 60 : 100;

    void Play_Click(object sender, RoutedEventArgs e) => Play(!_player.IsEnabled);

    void NextFrame()
    {
        if (_result == null) { _player.Stop(); return; }
        _frame = (_frame + 1) % _result.Preview.Count;
        FrameSlider.Value = _frame;
        _player.Interval = TimeSpan.FromMilliseconds(Tick(_frame));
        ShowFrame();
    }

    void FrameSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_result == null || (int)FrameSlider.Value == _frame) return;
        _frame = (int)FrameSlider.Value;
        ShowFrame();
    }

    public void StopPlaying() { _player.Stop(); AudioPlayer.Stop(); }

    // ================================================================ saving

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        var dlg = new OpenFolderDialog { Title = "Choose where to save the DS files" };
        if (_filePath != null) dlg.InitialDirectory = Path.GetDirectoryName(_filePath);
        if (dlg.ShowDialog(_owner) != true) return;
        var existing = _result.Files.Where(f => File.Exists(Path.Combine(dlg.FolderName, f.Name))).Select(f => f.Name).ToList();
        if (existing.Count > 0 &&
            MessageBox.Show(_owner, "These files are already there and will be replaced:\n\n" + string.Join("\n", existing) + "\n\nReplace them?",
                "Save DS Files", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            foreach (var f in _result.Files) File.WriteAllBytes(Path.Combine(dlg.FolderName, f.Name), f.Data);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_owner, "Couldn't save the files.\n\n" + ex.Message, "Save DS Files", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (MessageBox.Show(_owner, $"Saved {_result.Files.Count} file{(_result.Files.Count == 1 ? "" : "s")} to:\n{dlg.FolderName}\n\nOpen the folder?",
                "Save DS Files", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            Process.Start("explorer.exe", $"\"{dlg.FolderName}\"");
    }
}
