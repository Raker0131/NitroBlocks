using NitroBlocks.Services;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Images;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

public partial class ImagesView : UserControl
{
    readonly IRomHost _host;
    NdsRom? _rom;
    ImageRenderer? _renderer;
    List<ImageItem> _all = new();
    CancellationTokenSource? _cts;
    ImageItem? _current;
    Img? _currentImg;
    bool _building;

    public ImagesView(IRomHost host)
    {
        _host = host;
        InitializeComponent();
        Panes.Remember(Parts, "images");
    }

    public int ItemCount => _all.Count;
    public IReadOnlyList<ImageItem> Items => _all;
    public Task? ScanTask { get; private set; }

    // ================================================================ ROM

    public void SetRom(NdsRom? rom)
    {
        _cts?.Cancel();
        _rom = rom;
        _all = new();
        _current = null;
        List.ItemsSource = null;
        if (rom == null)
        {
            EmptyState.Visibility = Visibility.Visible;
            Main.Visibility = Visibility.Collapsed;
            return;
        }
        EmptyState.Visibility = Visibility.Collapsed;
        Main.Visibility = Visibility.Visible;
        _renderer = new ImageRenderer(rom);
        ClearViewer();
        ScanTask = Scan();
    }

    async Task Scan()
    {
        var cts = new CancellationTokenSource();
        _cts = cts;
        var rom = _rom!;
        var renderer = _renderer!;
        ScanPanel.Visibility = Visibility.Visible;
        ScanText.Text = "Looking for pictures…";
        ScanBar.Value = 0;
        IProgress<(int Done, int Total)> progress = new Progress<(int Done, int Total)>(p =>
        {
            if (cts.IsCancellationRequested) return;
            ScanBar.Value = p.Total == 0 ? 100 : p.Done * 100.0 / p.Total;
            ScanText.Text = $"Looking for pictures… {p.Done:N0} of {p.Total:N0} files";
        });
        try
        {
            var items = await Task.Run(() => ImageScanner.Scan(rom, renderer, (d, t) => progress.Report((d, t)), cts.Token));
            if (cts.IsCancellationRequested) return;
            _all = items;
            ApplyFilter();
            ScanPanel.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ScanText.Text = "Couldn't finish looking for pictures: " + ex.Message;
        }
    }

    /// <summary>A file changed inside the ROM: redraw everything.</summary>
    public void OnRomChanged()
    {
        _renderer?.Clear();
        foreach (var it in _all) it.Invalidate();
        ShowCurrent(keepZoom: true);
    }

    // ================================================================ list

    static readonly ImageKind[][] FilterKinds =
    {
        Array.Empty<ImageKind>(),
        new[] { ImageKind.Sprite },
        new[] { ImageKind.Background },
        new[] { ImageKind.TileSheet },
        new[] { ImageKind.Texture },
        new[] { ImageKind.Palette },
        new[] { ImageKind.Icon, ImageKind.Picture },
        new[] { ImageKind.Font },
    };

    List<ImageItem> Filtered()
    {
        var kinds = FilterKinds[Math.Max(0, KindFilter.SelectedIndex)];
        string q = SearchBox.Text.Trim();
        return _all.Where(i => (kinds.Length == 0 || kinds.Contains(i.Kind)) &&
                               (q.Length == 0 || i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                i.Path.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    void ApplyFilter()
    {
        if (!IsInitialized || SearchHint == null) return;
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var list = Filtered();
        List.ItemsSource = list;
        CountText.Text = _all.Count == 0 ? "" : list.Count == _all.Count ? $"{_all.Count:N0} pictures" : $"{list.Count:N0} of {_all.Count:N0} pictures";
        if (list.Count > 0 && (List.SelectedItem == null || !list.Contains(List.SelectedItem)))
        {
            var preferred = list.FirstOrDefault(i => i.Kind is ImageKind.Sprite or ImageKind.Background or ImageKind.Texture) ?? list[0];
            List.SelectedItem = preferred;
            List.ScrollIntoView(preferred);
        }
        if (list.Count == 0) ClearViewer(_all.Count == 0 ? "No pictures were found in this game." : "No pictures match.");
    }

    void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StopAnimation();
        _current = List.SelectedItem as ImageItem;
        ShowCurrent(keepZoom: false);
        BuildOptions();
    }

    /// <summary>Test hook: select the first picture with this name.</summary>
    public void SelectByName(string name)
    {
        var it = _all.FirstOrDefault(i => i.Name == name);
        if (it == null) return;
        KindFilter.SelectedIndex = 0;
        SearchBox.Text = "";
        List.SelectedItem = it;
        List.ScrollIntoView(it);
    }

    // ================================================================ viewer

    void ClearViewer(string message = "")
    {
        _currentImg = null;
        Big.Source = null;
        ViewTitle.Text = "";
        ViewSubtitle.Text = "";
        Options.Children.Clear();
        ImageFrame.Visibility = Visibility.Collapsed;
        ViewError.Text = message;
        ViewError.Foreground = Theme.Tone(0x808080);
        ViewError.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowCurrent(bool keepZoom)
    {
        var it = _current;
        if (it == null || _renderer == null) { ClearViewer(); return; }
        ViewTitle.Text = it.Name;
        try
        {
            var img = _renderer.Render(it);
            _currentImg = img;
            Big.Source = ImageRenderer.ToBitmap(img);
            ImageFrame.Visibility = Visibility.Visible;
            ViewError.Visibility = Visibility.Collapsed;
            if (!keepZoom)
            {
                double avail = Math.Max(100, Math.Min(Canvas.ActualWidth - 60, Canvas.ActualHeight - 60));
                if (avail <= 100) avail = 360;
                ZoomSlider.Value = Math.Clamp(Math.Floor(avail / Math.Max(img.Width, img.Height)), 1, 8);
            }
            ApplyZoom();
        }
        catch (Exception ex)
        {
            _currentImg = null;
            Big.Source = null;
            ImageFrame.Visibility = Visibility.Collapsed;
            ViewError.Text = "Couldn't draw this picture.\n\n" + ex.Message;
            ViewError.Foreground = Theme.Tone(0xB22222);
            ViewError.Visibility = Visibility.Visible;
        }
        ViewSubtitle.Text = $"{it.Subtitle}   ·   {it.Path}";
        ReplaceButton.IsEnabled = Replacer.CanReplace(it) && _rom != null;
        ReplaceButton.ToolTip = it.Kind switch
        {
            ImageKind.Sprite => "Repaint this frame with your own picture (same size and shape)",
            ImageKind.Palette => "Palettes can't be replaced with a picture",
            ImageKind.Font => "Make a new font in the Converter tab instead",
            _ => "Put your own picture into the game in place of this one",
        };
    }

    void ApplyZoom()
    {
        double z = ZoomSlider.Value;
        Big.LayoutTransform = new ScaleTransform(z, z);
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

    void Checker_Click(object sender, RoutedEventArgs e) =>
        ImageFrame.Background = CheckerBox.IsChecked == true ? (Brush)FindResource("Checker") : Theme.Tone(0xFFFFFF);

    // ================================================================ options

    void Changed(Action apply)
    {
        if (_building || _current == null) return;
        apply();
        _current.Invalidate();
        ShowCurrent(keepZoom: true);
    }

    void AddOption(string label, FrameworkElement control)
    {
        Options.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 18, 2),
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x696969), Margin = new Thickness(0, 0, 6, 0) }, control },
        });
    }

    void BuildOptions()
    {
        Options.Children.Clear();
        var it = _current;
        if (it == null) return;
        _building = true;
        try
        {
            if (it.Kind is ImageKind.TileSheet or ImageKind.Background or ImageKind.Sprite)
            {
                var palettes = _all.Where(i => i.Kind == ImageKind.Palette).ToList();
                var combo = new ComboBox { Width = 230 };
                string autoName = it.PaletteSource != null ? it.PaletteSource.Name : "none found, gray";
                combo.Items.Add(new ComboBoxItem { Content = $"Automatic ({autoName})", Tag = "auto" });
                combo.Items.Add(new ComboBoxItem { Content = "Grayscale", Tag = "gray" });
                foreach (var p in palettes) combo.Items.Add(new ComboBoxItem { Content = p.Path, Tag = p });
                combo.SelectedIndex = it.UseGrayscale ? 1 : it.PaletteChoice == null ? 0
                    : Math.Max(0, palettes.FindIndex(p => p.Source.Key == it.PaletteChoice.Key) + 2);
                combo.SelectionChanged += (_, _) => Changed(() =>
                {
                    var tag = (combo.SelectedItem as ComboBoxItem)?.Tag;
                    it.UseGrayscale = tag is "gray";
                    it.PaletteChoice = tag is ImageItem p ? p.Source : null;
                });
                AddOption("Palette", combo);
            }

            if (it.Kind == ImageKind.TileSheet)
            {
                var rows = new ComboBox { Width = 60 };
                for (int r = 0; r < 16; r++) rows.Items.Add(r.ToString());
                rows.SelectedIndex = it.PaletteRow;
                rows.SelectionChanged += (_, _) => Changed(() => it.PaletteRow = rows.SelectedIndex);
                AddOption("Color row", rows);

                int tiles = 1;
                try { tiles = Math.Max(1, _renderer!.Tiles(it.Source).TileCount); } catch { }
                int start = it.WidthTiles > 0 ? it.WidthTiles : (_renderer!.Tiles(it.Source).DefaultWidthTiles);
                var width = new Slider { Width = 140, Minimum = 1, Maximum = Math.Clamp(tiles, 1, 64), Value = Math.Min(start, 64), IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
                var widthText = new TextBlock { Text = $"{(int)width.Value} tiles", Width = 60, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                width.ValueChanged += (_, _) => { widthText.Text = $"{(int)width.Value} tiles"; Changed(() => it.WidthTiles = (int)width.Value); };
                AddOption("Width", new StackPanel { Orientation = Orientation.Horizontal, Children = { width, widthText } });
            }

            if (it.Kind is ImageKind.TileSheet or ImageKind.Background)
            {
                var see = new CheckBox { Content = "Color 0 is see-through", IsChecked = it.Transparent, VerticalAlignment = VerticalAlignment.Center };
                see.Click += (_, _) => Changed(() => it.Transparent = see.IsChecked == true);
                Options.Children.Add(new Border { Child = see, Margin = new Thickness(0, 2, 18, 2) });
            }

            if (it.Kind == ImageKind.Sprite && it.AnimSource != null)
            {
                NAnim? anim = null;
                try { anim = _renderer!.Animation(it.AnimSource); } catch { }
                if (anim is { Sequences.Count: > 0 })
                {
                    var seqBox = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 6, 0) };
                    for (int q = 0; q < anim.Sequences.Count; q++) seqBox.Items.Add($"Animation {q + 1}");
                    seqBox.SelectedIndex = 0;
                    var play = new Button { Content = "▶ Play", Width = 70 };
                    play.Click += (_, _) =>
                    {
                        if (_anim.IsEnabled) { StopAnimation(); return; }
                        StartAnimation(anim.Sequences[Math.Max(0, seqBox.SelectedIndex)], play);
                    };
                    seqBox.SelectionChanged += (_, _) => StopAnimation();
                    var panel = new StackPanel { Orientation = Orientation.Horizontal };
                    if (anim.Sequences.Count > 1) panel.Children.Add(seqBox);
                    panel.Children.Add(play);
                    AddOption("Animation", panel);
                }
            }

            if (it.Kind == ImageKind.Sprite && it.FrameCount > 1)
            {
                var frame = new Slider { Width = 180, Minimum = 0, Maximum = it.FrameCount - 1, Value = it.Frame, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
                var text = new TextBlock { Width = 90, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Text = $"{it.Frame + 1} of {it.FrameCount}" };
                frame.ValueChanged += (_, _) => { text.Text = $"{(int)frame.Value + 1} of {it.FrameCount}"; Changed(() => it.Frame = (int)frame.Value); };
                var prev = new Button { Content = "◀", Width = 26, Margin = new Thickness(0, 0, 4, 0) };
                var next = new Button { Content = "▶", Width = 26, Margin = new Thickness(4, 0, 0, 0) };
                prev.Click += (_, _) => frame.Value = Math.Max(0, frame.Value - 1);
                next.Click += (_, _) => frame.Value = Math.Min(frame.Maximum, frame.Value + 1);
                AddOption("Frame", new StackPanel { Orientation = Orientation.Horizontal, Children = { prev, frame, next, text } });
            }

            if (it.Kind == ImageKind.Texture)
            {
                var tex = _renderer!.Textures(it.Source);
                var combo = new ComboBox { Width = 200 };
                int auto = tex.DefaultPalette(it.TextureIndex);
                combo.Items.Add($"Automatic ({(auto >= 0 ? tex.Palettes[auto].Name : "none")})");
                foreach (var p in tex.Palettes) combo.Items.Add(p.Name);
                combo.SelectedIndex = it.TexturePalette < 0 ? 0 : it.TexturePalette + 1;
                combo.SelectionChanged += (_, _) => Changed(() => it.TexturePalette = combo.SelectedIndex == 0 ? -2 : combo.SelectedIndex - 1);
                if (tex.Palettes.Count > 0 && tex.Textures[it.TextureIndex].Format != 7) AddOption("Palette", combo);
            }
        }
        finally { _building = false; }
    }

    // ================================================================ animation

    readonly System.Windows.Threading.DispatcherTimer _anim = new();
    NSequence? _seq;
    int _seqPos;
    Button? _playButton;

    void StartAnimation(NSequence seq, Button play)
    {
        if (_current == null || seq.Frames.Count == 0) return;
        _seq = seq; _seqPos = 0; _playButton = play;
        play.Content = "❚❚ Stop";
        _anim.Tick -= AnimTick;
        _anim.Tick += AnimTick;
        ShowAnimFrame();
        _anim.Start();
    }

    void ShowAnimFrame()
    {
        if (_current == null || _seq == null) return;
        var f = _seq.Frames[_seqPos];
        _current.Frame = f.Cell;
        _anim.Interval = TimeSpan.FromMilliseconds(Math.Max(16, f.Duration * 1000.0 / 60));
        ShowCurrent(keepZoom: true);
    }

    void AnimTick(object? sender, EventArgs e)
    {
        if (_seq == null) { StopAnimation(); return; }
        _seqPos++;
        if (_seqPos >= _seq.Frames.Count)
        {
            if (_seq.PlayMode is 1 or 3) { StopAnimation(); return; }
            _seqPos = 0;
        }
        ShowAnimFrame();
    }

    void StopAnimation()
    {
        _anim.Stop();
        if (_playButton != null) _playButton.Content = "▶ Play";
        _seq = null;
    }

    // ================================================================ replace

    async void Replace_Click(object sender, RoutedEventArgs e)
    {
        var it = _current;
        if (it == null || _renderer == null || _rom == null || !Replacer.CanReplace(it)) return;
        StopAnimation();
        var dlg = new OpenFileDialog { Filter = Converters.ImageLoader.Filter, Title = $"Choose a picture to put in place of {it.Name}" };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        Img pic;
        try
        {
            var frames = Converters.ImageLoader.Load(dlg.FileName);
            var now = _renderer.Render(it);
            pic = frames[0].Image;
            // Another shape (or a GIF): ask which part goes in.
            if (frames.Count > 1 || Math.Abs((double)pic.Width / pic.Height - (double)now.Width / now.Height) > 0.01)
            {
                if (PictureWindow.AskOne(_host.HostWindow, frames, System.IO.Path.GetFileName(dlg.FileName), PictureUse.Other, (double)now.Width / now.Height) is not { } part) return;
                pic = part.Made(0);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(_host.HostWindow, "That file couldn't be opened as a picture.\n\n" + ex.Message, "Replace with Picture");
            return;
        }
        try
        {
            var report = await ReplaceAsync(it, pic, ReplaceDither.IsChecked == true);
            var lines = new List<string> { $"{it.Name} was replaced in the game." };
            lines.AddRange(report.Notes);
            if (report.Warnings.Count > 0) { lines.Add(""); lines.AddRange(report.Warnings.Select(w => "⚠ " + w)); }
            lines.Add("");
            lines.Add("Save the ROM (Ctrl+S in the Files tab) to keep this change, or close it without saving to undo.");
            MessageBox.Show(_host.HostWindow, string.Join("\n", lines), "Replace with Picture", MessageBoxButton.OK,
                report.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_host.HostWindow, "Couldn't replace the picture.\n\n" + ex.Message, "Replace with Picture", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Puts a picture into the game in place of <paramref name="it"/> (also used by tests).</summary>
    public Task<ReplaceReport> ReplaceAsync(ImageItem it, Img pic, bool dither)
    {
        var report = Replacer.Replace(it, _renderer!, pic, dither, _all);
        _renderer!.Clear();
        it.Invalidate();
        ShowCurrent(keepZoom: true);
        return Task.FromResult(report);
    }

    // ================================================================ export

    static string Safe(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }

    string DefaultFileName(ImageItem it) =>
        Safe(Path.GetFileNameWithoutExtension(it.Name)) + (it.Kind == ImageKind.Sprite && it.FrameCount > 1 ? $"_frame{it.Frame + 1:00}" : "") + ".png";

    void ExportOne_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || _currentImg == null) return;
        var dlg = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = DefaultFileName(_current) };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        try { ImageRenderer.SavePng(_currentImg, dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(_host.HostWindow, "Couldn't save the picture.\n\n" + ex.Message, "Export PNG"); }
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_currentImg != null) Clipboard.SetImage(ImageRenderer.ToBitmap(_currentImg));
    }

    void OpenHex_Click(object sender, RoutedEventArgs e)
    {
        if (_current != null) _host.OpenSource(_current.Source, false);
    }

    void OpenRom_Click(object sender, RoutedEventArgs e) => _host.OpenRomDialog();

    async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        if (_rom == null || _renderer == null) return;
        var items = Filtered();
        if (items.Count == 0) return;
        var dlg = new OpenFolderDialog { Title = $"Choose where to save {items.Count:N0} pictures" };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        string root = Path.Combine(dlg.FolderName, Safe($"{_rom.GameCode}_pictures"));
        Directory.CreateDirectory(root);

        ScanPanel.Visibility = Visibility.Visible;
        var renderer = _renderer;
        IProgress<int> progress = new Progress<int>(n =>
        {
            ScanBar.Value = n * 100.0 / items.Count;
            ScanText.Text = $"Saving pictures… {n:N0} of {items.Count:N0}";
        });
        var (saved, failed) = await Task.Run(() => ExportAll(items, renderer, root, progress));
        ScanPanel.Visibility = Visibility.Collapsed;

        var r = MessageBox.Show(_host.HostWindow,
            $"Saved {saved:N0} pictures to:\n{root}" + (failed > 0 ? $"\n\n{failed:N0} couldn't be drawn and were skipped." : "") + "\n\nOpen the folder?",
            "Export All as PNG", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (r == MessageBoxResult.Yes) Process.Start("explorer.exe", $"\"{root}\"");
    }

    static (int Saved, int Failed) ExportAll(List<ImageItem> items, ImageRenderer renderer, string root, IProgress<int> progress)
    {
        int saved = 0, failed = 0, n = 0;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Unique(string name)
        {
            string b = Path.GetFileNameWithoutExtension(name), candidate = name;
            for (int k = 2; !used.Add(candidate); k++) candidate = $"{b}_{k}.png";
            return candidate;
        }

        foreach (var it in items)
        {
            progress.Report(++n);
            string folder = Safe(it.Path.Replace('/', '_'));
            try
            {
                if (it.Kind == ImageKind.Sprite)
                {
                    renderer.Render(it);
                    int keep = it.Frame;
                    for (int f = 0; f < Math.Min(it.FrameCount, 256); f++)
                    {
                        it.Frame = f;
                        ImageRenderer.SavePng(renderer.Render(it), Path.Combine(root, Unique($"{folder}_frame{f + 1:000}.png")));
                        saved++;
                    }
                    it.Frame = keep;
                }
                else
                {
                    string name = it.Kind == ImageKind.Texture ? $"{folder}_{Safe(it.Name)}.png" : $"{folder}.png";
                    ImageRenderer.SavePng(renderer.Render(it), Path.Combine(root, Unique(name)));
                    saved++;
                }
            }
            catch { failed++; }
        }
        return (saved, failed);
    }
}
