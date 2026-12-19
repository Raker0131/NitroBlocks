using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Images;
using NitroBlocks.Nds;

namespace NitroBlocks.Documents;

/// <summary>A sound archive (SDAT) opened from the ROM: play, export and replace its songs, streams and samples.</summary>
public sealed class SoundArchiveTab : DocumentBase
{
    static readonly Brush Teal = Frozen(0x16, 0xA0, 0x85);

    byte[] _data;
    Sdat _sdat;
    readonly Window _owner;
    readonly Grid _root = new();
    readonly TextBlock _summary = new() { Margin = new Thickness(10, 8, 10, 6), TextWrapping = TextWrapping.Wrap };
    readonly ListView _list = new() { BorderThickness = new Thickness(0, 1, 1, 0) };
    readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x696969), Margin = new Thickness(0, 2, 0, 8) };
    readonly Image _wave = new() { Height = 140, Stretch = Stretch.Fill, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly Button _play = new() { Content = "▶  Play", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 6) };
    readonly WrapPanel _buttons = new();
    Audio? _audio;
    int _renderId;

    public SoundArchiveTab(Window owner, IFileSource source, byte[] data)
    {
        _owner = owner;
        _data = data;
        _sdat = Sdat.Parse(data);
        Source = source;
        Title = source.Name;

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 260 });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
        _root.Background = Theme.Tone(0xFFFFFF);
        Grid.SetColumnSpan(_summary, 2);
        _root.Children.Add(_summary);

        var grid = new GridView();
        GridViewColumn Col(string head, string path, double w) => new() { Header = head, Width = w, DisplayMemberBinding = new System.Windows.Data.Binding(path) };
        grid.Columns.Add(Col("Kind", nameof(SoundEntry.KindName), 96));
        grid.Columns.Add(Col("Name", nameof(SoundEntry.Name), 170));
        grid.Columns.Add(Col("File", nameof(SoundEntry.FileId), 40));
        grid.Columns.Add(Col("Bytes", nameof(SoundEntry.Bytes), 64));
        _list.View = grid;
        _list.SelectionChanged += (_, _) => ShowSelected();
        _list.MouseDoubleClick += (_, _) => Play();
        Grid.SetRow(_list, 1);
        _root.Children.Add(_list);

        var right = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        right.Children.Add(_title);
        right.Children.Add(_info);
        right.Children.Add(new Border { BorderBrush = Theme.Tone(0xDCDCDC), BorderThickness = new Thickness(1), Child = _wave, Margin = new Thickness(0, 0, 0, 8) });
        _play.Click += (_, _) => { if (AudioPlayer.IsPlaying) AudioPlayer.Stop(); else Play(); };
        _buttons.Children.Add(_play);
        Button Btn(string text, string tip, Action a)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => a();
            _buttons.Children.Add(b);
            return b;
        }
        Btn("Export WAV...", "Save what it sounds like as a .wav file", ExportWav);
        Btn("Extract File...", "Save the DS file itself", ExtractFile);
        Btn("Replace...", "Swap it for your own sound (or MIDI, for songs). Save the tab to put it in the ROM.", ReplaceSelected);
        right.Children.Add(_buttons);
        right.Children.Add(_status);
        var scroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        Grid.SetColumn(scroll, 1);
        _root.Children.Add(scroll);

        AudioPlayer.Stopped += () => _root.Dispatcher.BeginInvoke(() => _play.Content = "▶  Play");
        Reload();
    }

    public IReadOnlyList<SoundEntry> Entries => (IReadOnlyList<SoundEntry>)_list.ItemsSource;
    public Sdat Archive => _sdat;

    void Reload()
    {
        var entries = SoundArchiveTools.List(_sdat);
        int sel = _list.SelectedIndex;
        _list.ItemsSource = entries;
        static string N(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        _summary.Text = $"Sound archive: {N(entries.Count(e => e.Kind == SoundKind.Song), "song", "songs")}, {N(entries.Count(e => e.Kind == SoundKind.Stream), "music stream", "music streams")}, " +
                        $"{N(entries.Count(e => e.Kind == SoundKind.Wave), "sound sample", "sound samples")} in {N(_sdat.WaveArchives.Count(w => w != null), "wave archive", "wave archives")} · {FileTypes.FormatSize(_data.Length)}. " +
                        "Double-click to listen.";
        _list.SelectedIndex = entries.Count == 0 ? -1 : Math.Clamp(sel, 0, entries.Count - 1);
    }

    SoundEntry? Selected => _list.SelectedItem as SoundEntry;

    public void Select(int index) => _list.SelectedIndex = index;

    async void ShowSelected()
    {
        AudioPlayer.Stop();
        _audio = null;
        _wave.Source = null;
        _status.Text = "";
        if (Selected is not { } e) { _title.Text = "Nothing picked"; _info.Text = ""; return; }
        _title.Text = e.Name;
        _info.Text = SoundArchiveTools.Describe(_sdat, e);
        int id = ++_renderId;
        _status.Text = e.Kind == SoundKind.Song ? "Playing the song through the DS instruments…" : "";
        try
        {
            var sdat = _sdat;
            var audio = await Task.Run(() => SoundArchiveTools.Render(sdat, e, 120));
            if (id != _renderId) return;
            _audio = audio;
            _wave.Source = ImageRenderer.ToBitmap(AudioTools.Waveform(audio, 560, 140));
            _status.Text = $"{audio.Seconds:0.0} seconds" + (e.Kind == SoundKind.Song && audio.Seconds >= 119.9 ? " (the preview stops after 2 minutes)" : "");
        }
        catch (Exception ex)
        {
            if (id == _renderId) _status.Text = "Couldn't play this: " + ex.Message;
        }
    }

    /// <summary>Waits until the selected sound is ready (for tests).</summary>
    public async Task<Audio?> WaitForAudioAsync()
    {
        for (int i = 0; i < 400 && _audio == null; i++) await Task.Delay(25);
        return _audio;
    }

    void Play()
    {
        if (_audio == null) return;
        AudioPlayer.Play(_audio);
        _play.Content = "■  Stop";
    }

    public void StopPlaying() => AudioPlayer.Stop();

    void ExportWav()
    {
        if (_audio == null || Selected is not { } e) return;
        var dlg = new SaveFileDialog { Filter = "WAV sound (*.wav)|*.wav", FileName = e.Name + ".wav" };
        if (dlg.ShowDialog(_owner) == true) File.WriteAllBytes(dlg.FileName, AudioTools.ToWav(_audio));
    }

    void ExtractFile()
    {
        if (Selected is not { } e) return;
        var dlg = new SaveFileDialog { Filter = $"DS sound file (*{e.Extension})|*{e.Extension}", FileName = e.Name.Replace(" #", "_") + e.Extension };
        if (dlg.ShowDialog(_owner) == true) File.WriteAllBytes(dlg.FileName, SoundArchiveTools.Extract(_sdat, e));
    }

    void ReplaceSelected()
    {
        if (Selected is not { } e) return;
        var dlg = new OpenFileDialog { Filter = e.Kind == SoundKind.Song ? "MIDI songs (*.mid;*.midi)|*.mid;*.midi" : AudioTools.Filter };
        if (dlg.ShowDialog(_owner) != true) return;
        try { ReplaceWith(e, dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(_owner, "Couldn't replace it.\n\n" + ex.Message, "NitroBlocks Studio", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    public List<string> ReplaceWith(SoundEntry e, string path)
    {
        AudioPlayer.Stop();
        var (data, notes) = SoundArchiveTools.Replace(_data, e, path);
        _data = data;
        _sdat = Sdat.Parse(data);
        IsModified = true;
        Reload();
        _status.Text = "Replaced. " + string.Join(" ", notes) + " Save (Ctrl+S) to put it into the ROM.";
        return notes;
    }

    public override byte[] GetBytes() => _data;
    protected override void MarkSaved() => IsModified = false;
    public override void Save(string path) { File.WriteAllBytes(path, _data); }
    public override string IconGlyph => "";
    public override Brush IconBrush => IsModified ? base.IconBrush : Teal;
    public override FrameworkElement View => _root;
    public override string StatusType => "Sound archive (SDAT)";
    public override string StatusSize => $"length : {_data.Length:N0}";
}
