using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>"How much room may it take?": a box for KB or MB and a slider. Whoever uses it makes the thing fit and tells what came out.</summary>
public sealed class RoomPicker : StackPanel
{
    readonly TextBox _box = new() { Width = 70, Padding = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Type how much room it may take, and press Enter" };
    readonly ComboBox _unit = new() { ItemsSource = new[] { "KB", "MB" }, SelectedIndex = 0, Width = 58, Margin = new Thickness(6, 0, 0, 0) };
    readonly Slider _slide = new() { Minimum = 0, Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, Margin = new Thickness(0, 8, 0, 0), ToolTip = "Left: less room. Right: better quality." };
    readonly TextBlock _what = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock _left = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Theme.Tone(0x707684) };
    int _bytes = 1024, _least = 256, _most = 4096;
    bool _filling;

    /// <summary>The most room somebody wants it to take, in bytes.</summary>
    public event Action<int>? Asked;

    public RoomPicker(string title = "Room in the game")
    {
        Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _box, _unit } });
        Children.Add(_slide);
        Children.Add(new DockPanel { LastChildFill = false, Children = { End("Smaller", Dock.Left), End("Better", Dock.Right) } });
        Children.Add(_what);
        Children.Add(_left);
        _slide.ValueChanged += (_, _) => { if (!_filling) Asked?.Invoke(_slide.Value >= 1 ? _most : At(_slide.Value)); };
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Typed(); _box.SelectAll(); e.Handled = true; } };
        _box.LostKeyboardFocus += (_, _) => Typed();
        // The number is written again in the other unit; what it takes stays the same.
        _unit.SelectionChanged += (_, _) => { if (!_filling) Write(); };
    }

    static TextBlock End(string t, Dock side)
    {
        var b = new TextBlock { Text = t, FontSize = 10.5, Foreground = Theme.Tone(0x8A90A0) };
        DockPanel.SetDock(b, side);
        return b;
    }

    // Every bit to the right is the same many times more: 1 KB to 2 KB is as far as 100 KB to 200 KB.
    int At(double v) => (int)Math.Round(_least * Math.Pow(_most / (double)_least, v));
    double Place(int bytes) => _most <= _least ? 1 : Math.Clamp(Math.Log(bytes / (double)_least) / Math.Log(_most / (double)_least), 0, 1);

    /// <summary>Shows what it takes now.</summary>
    /// <param name="least">The smallest and the biggest it can be.</param>
    /// <param name="what">What that means: "128 × 96 pixels".</param>
    /// <param name="room">What the game has left for it, or null if that doesn't matter.</param>
    /// <param name="where">What that room is for: "costumes".</param>
    public void Show(int bytes, int least, int most, string what, int? room = null, string where = "")
    {
        (_bytes, _least, _most) = (Math.Max(1, bytes), Math.Max(1, least), Math.Max(least, most));
        _filling = true;
        _slide.IsEnabled = _most > _least;
        // While it's being dragged it stays under the mouse.
        if (!_slide.IsMouseCaptureWithin) _slide.Value = Place(_bytes);
        Write();
        _filling = false;
        _what.Text = what;
        bool over = room is { } r && bytes > r;
        _left.Text = room is not { } left ? "" : over ? $"⚠ Your game only has {Words(left)} left{(where.Length > 0 ? " for " + where : "")}. Make it smaller, or delete something." : $"Your game has {Words(left)} left{(where.Length > 0 ? " for " + where : "")}.";
        _left.Foreground = over ? Theme.Tone(0xB03030) : Theme.Tone(0x707684);
    }

    void Write()
    {
        double v = _bytes / (_unit.SelectedIndex == 1 ? 1048576.0 : 1024.0);
        _box.Text = v.ToString(_unit.SelectedIndex == 1 ? "0.###" : v < 10 ? "0.##" : v < 100 ? "0.#" : "0", CultureInfo.InvariantCulture);
        _written = _box.Text;
    }

    string _written = "";

    void Typed()
    {
        if (_box.Text == _written) return;
        if (Read(_box.Text, _unit.SelectedIndex == 1) is not { } bytes) { Write(); return; }
        if (_box.Text.Contains('m', StringComparison.OrdinalIgnoreCase)) { _filling = true; _unit.SelectedIndex = 1; _filling = false; }
        int want = (int)Math.Clamp(bytes, 1, int.MaxValue);
        Asked?.Invoke(Math.Clamp(want, _least, _most));
        Write();
        if (want < _least) _left.Text = $"{Words(_least)} is the smallest this can be. {_left.Text}";
        else if (want > _most * 1.02) _left.Text = $"{Words(_most)} is the most this can use. {_left.Text}";
    }

    /// <summary>"12", "12.5 KB", "1,5mb" in bytes, or null if it isn't a size.</summary>
    internal static double? Read(string text, bool mega)
    {
        var t = text.Trim().ToLowerInvariant().Replace(',', '.');
        double k = mega ? 1048576 : 1024;
        foreach (var (end, by) in new[] { ("mb", 1048576.0), ("kb", 1024.0), ("bytes", 1.0), ("m", 1048576.0), ("k", 1024.0), ("b", 1.0) })
            if (t.EndsWith(end)) { t = t[..^end.Length].Trim(); k = by; break; }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && double.IsFinite(v) ? v * k : null;
    }

    public static string Words(int bytes) => bytes < 1024 ? $"{bytes} bytes" : bytes < 1048576 ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB") : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.##} MB");

    /// <summary>Memory that's still free for backdrops, sounds and models, with a little kept for the blocks and the rest.</summary>
    public static int Memory(GameProject p) => Math.Max(0, BuildResult.MemoryLimit - 400_000 - p.Backdrops.Sum(b => b.GameBytes) - p.Sounds.Sum(s => s.GameBytes) - p.Models.Sum(m => m.GameBytes));

    internal (string Box, string What, string Left) ForTest => (_box.Text, _what.Text, _left.Text);
    internal void TypeForTest(string text) { _box.Text = text; Typed(); }
    internal void SlideForTest(double at) => _slide.Value = at;
}
