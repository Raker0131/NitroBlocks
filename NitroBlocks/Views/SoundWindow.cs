using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Converters;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>Asks about a sound right after it was picked: cut it, change it, and choose how much room it takes.</summary>
public sealed class SoundWindow : Window
{
    readonly SoundEditor _edit = new();
    readonly RoomPicker _takes = new();
    readonly CheckBox _full = new() { Content = "Play it in full quality, to compare", Margin = new Thickness(0, 14, 0, 0), ToolTip = "Without this you hear it the way the game plays it" };
    readonly CheckBox _rest = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Stack<Audio> _undo = new(), _redo = new();
    readonly int? _room;
    readonly List<Audio> _parts = new();
    readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x50566A), Margin = new Thickness(0, 12, 0, 0) };
    Audio _audio;
    string _name;

    /// <summary>Samples a second in the game.</summary>
    public int Rate { get; private set; }
    public Audio Sound => _audio;
    public SoundEditor Editor => _edit;
    public RoomPicker Takes => _takes;
    public bool RestAsIs => _rest.IsChecked == true;

    public SoundWindow(Window? owner, Audio audio, string name, int rate = 0, int more = 0, int? room = null, string ok = "Add", string note = "")
    {
        Theme.DressEarly(this);
        if (owner?.IsVisible == true) Owner = owner;
        (_audio, _name, _room) = (audio, name, room);
        Rate = GameSound.RateIn(audio, rate);
        Title = "Sound: " + name;
        Width = 1000; Height = 560; MinWidth = 820; MinHeight = 480;
        WindowStartupLocation = owner?.IsVisible == true ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        _edit.CanStep = () => (_undo.Count > 0, _redo.Count > 0);
        _edit.UndoAsked += () => Step(_undo, _redo);
        _edit.RedoAsked += () => Step(_redo, _undo);
        _edit.Renamed += n => { _name = n; Refresh(); };
        _edit.Edited += a => { _undo.Push(_audio); _redo.Clear(); _audio = a; Refresh(); };
        _edit.DeletedAll += () => _note.Text = "That would leave nothing. Press Cancel if you don't want this sound.";
        _edit.NewSound += a => { _parts.Add(a); Refresh(); };
        _edit.Problem += t => _note.Text = t;
        _takes.Asked += b => { Rate = RateFor(_audio, b); Refresh(); };
        _full.Click += (_, _) => { _edit.Stop(); Refresh(); };

        var side = new StackPanel { Margin = new Thickness(14, 0, 14, 12), Children = { _takes, _full, _note } };
        _note.Text = note;

        var add = new Button { Content = ok, Padding = new Thickness(18, 5, 18, 5), IsDefault = true, FontWeight = FontWeights.SemiBold };
        add.Click += (_, _) => { _edit.FinishTyping(); DialogResult = true; };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 5, 14, 5), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { add, cancel } };
        DockPanel.SetDock(buttons, Dock.Right);
        _rest.Content = more == 1 ? "Add the other sound without asking, with the same quality" : $"Add the other {more} sounds without asking, with the same quality";
        _rest.Visibility = more > 0 ? Visibility.Visible : Visibility.Hidden;
        var foot = new Border { Padding = new Thickness(12, 9, 12, 9), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Theme.Tone(0xD4D8E0), Background = Theme.Tone(0xF3F4F7), Child = new DockPanel { Children = { buttons, _rest } } };
        DockPanel.SetDock(foot, Dock.Bottom);
        var right = new Border { Width = 270, Background = Theme.Tone(0xF9F9FB), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = side } };
        DockPanel.SetDock(right, Dock.Right);
        Content = new DockPanel { Background = Theme.Paper, Children = { foot, right, _edit } };
        Closed += (_, _) => _edit.Stop();
        Refresh();
    }

    void Step(Stack<Audio> from, Stack<Audio> to)
    {
        if (from.Count == 0) return;
        _edit.Stop();
        to.Push(_audio);
        _audio = from.Pop();
        Refresh();
    }

    /// <summary>The best quality that fits.</summary>
    public static int RateFor(Audio a, int bytes)
    {
        int least = GameSound.RateIn(a, GameSound.LeastRate), most = GameSound.RateIn(a, GameSound.MostRate);
        if (GameSound.BytesAt(a, most) <= bytes) return most;
        // Never more than was asked for.
        int lo = least, hi = most;
        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (GameSound.BytesAt(a, mid) <= bytes) lo = mid; else hi = mid - 1; }
        return lo;
    }

    /// <summary>What a number of samples a second sounds like.</summary>
    public static string Like(int rate) => rate >= 20000 ? "clear, like FM radio" : rate >= 14000 ? "good for music and voices" : rate >= 9500 ? "a little dull, fine for most effects" : rate >= 6500 ? "like a telephone" : "rough, like an old toy";

    void Refresh()
    {
        Rate = Math.Min(Rate, _audio.Rate);
        _edit.Quality = _full.IsChecked == true ? 0 : Rate;
        _edit.Show(_name, _audio);
        int bytes = GameSound.BytesAt(_audio, Rate), all = bytes + _parts.Sum(p => GameSound.BytesAt(p, GameSound.RateIn(p, Rate)));
        _takes.Show(bytes, GameSound.BytesAt(_audio, GameSound.RateIn(_audio, GameSound.LeastRate)), GameSound.BytesAt(_audio, GameSound.RateIn(_audio, GameSound.MostRate)),
            $"{Rate:N0} samples a second: {Like(Rate)}.\n{_audio.Seconds:0.0} seconds. A shorter sound takes less room too.", _room);
        if (_parts.Count > 0) _note.Text = $"{(_parts.Count == 1 ? "One more sound" : $"{_parts.Count} more sounds")} made from a part will be added too. Together: {RoomPicker.Words(all)}.";
    }

    /// <summary>What to add: the sound, and the ones made from parts of it.</summary>
    public List<GameSound> Made()
    {
        var l = new List<GameSound>();
        foreach (var a in _parts.Prepend(_audio)) l.Add(new GameSound { Name = GameProject.FreshName(_name, l.Select(s => s.Name)), Wav = AudioTools.ToWav(a), Rate = Rate == GameSound.RateIn(a, 0) ? 0 : Rate });
        return l;
    }

    /// <summary>A sound file, ready for the editor: one channel, 32,000 samples a second and 10 minutes at most.</summary>
    public static (Audio Sound, string Note) Open(string path)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var a = AudioTools.Load(path);
            if (a.Length == 0) throw new InvalidDataException("There's no sound in this file.");
            bool cut = a.Seconds > 600;
            if (cut) a = AudioTools.Cut(a, 600);
            a = AudioTools.ToMono(a);
            if (a.Rate > GameSound.MostRate) a = AudioTools.Resample(a, GameSound.MostRate);
            return (a, cut ? "This file is longer than 10 minutes, so only the first 10 are here." : "");
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>Asks about every file in turn.</summary>
    public static List<GameSound> Ask(Window owner, IEnumerable<string> files, int room)
    {
        var all = files.ToList();
        var done = new List<GameSound>();
        int? rate = null;
        for (int i = 0; i < all.Count; i++)
        {
            var name = Path.GetFileNameWithoutExtension(all[i]);
            Audio a; string note;
            try { (a, note) = Open(all[i]); }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"{Path.GetFileName(all[i])} couldn't be opened as a sound.\n\n{ex.Message}", "Upload", MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            List<GameSound> made;
            if (rate is { } same) made = new() { new GameSound { Name = name, Wav = AudioTools.ToWav(a), Rate = same } };
            else
            {
                var w = new SoundWindow(owner, a, name, more: all.Count - i - 1, room: room, note: note);
                if (w.ShowDialog() != true) continue;
                made = w.Made();
                if (w.RestAsIs) rate = w.Rate;
            }
            room = Math.Max(0, room - made.Sum(s => s.GameBytes));
            done.AddRange(made);
        }
        return done;
    }
}
