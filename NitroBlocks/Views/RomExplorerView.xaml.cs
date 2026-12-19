using NitroBlocks.Services;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

/// <summary>What the Files tab needs from the main window.</summary>
public interface IRomHost
{
    Window HostWindow { get; }
    void OpenSource(IFileSource source, bool? asText);
    void OpenRomDialog();
    bool SaveRom(bool saveAs);
    bool CloseRom();
    /// <summary>Shows a program of the game in the code viewer.</summary>
    void ShowCode(string program);
}

/// <summary>One file found in the ROM, before it's turned into tree rows.</summary>
sealed record FileItem(IFileSource Source, string Name, string Folder, long Size, string Location, FileTypeInfo Type)
{
    public string Path => Folder.Length == 0 ? Name : Folder + "/" + Name;
}

public partial class RomExplorerView : UserControl
{
    static readonly Brush FolderBrush = Frozen(0xD9, 0xA4, 0x00);
    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    readonly IRomHost _host;
    List<FileItem> _items = new();
    RomNode? _selected;

    public NdsRom? Rom { get; private set; }

    public RomExplorerView(IRomHost host)
    {
        _host = host;
        InitializeComponent();
        Panes.Remember(Parts, "files");
    }

    // ================================================================ loading

    public void SetRom(NdsRom? rom)
    {
        Rom = rom;
        _selected = null;
        SearchBox.Text = "";
        if (rom == null)
        {
            EmptyState.Visibility = Visibility.Visible;
            RomView.Visibility = Visibility.Collapsed;
            Tree.ItemsSource = null;
            _items = new();
            return;
        }
        EmptyState.Visibility = Visibility.Collapsed;
        RomView.Visibility = Visibility.Visible;
        _items = BuildItems(rom);
        UpdateInfoBar();
        RebuildTree();
    }

    /// <summary>Called when the ROM changes (a file was saved into it).</summary>
    public void OnRomChanged()
    {
        if (Rom == null) return;
        UpdateInfoBar();
        if (_selected is { Source: { } src } node)
        {
            try
            {
                var data = src.Read();
                node.Size = data.Length;
                node.Type = FileTypes.Detect(src.Name, data);
                node.Hint = HintFor(node.Path ?? "", data.Length, node.ShowFolderInHint);
                if (src is RomFileSource rf)
                {
                    var (s, _) = Rom.GetFat(rf.FileId);
                    node.Location = $"ROM offset 0x{s:X8} · file ID {rf.FileId}";
                }
            }
            catch { /* keep old info */ }
            ShowDetails(node);
        }
    }

    void UpdateInfoBar()
    {
        var rom = Rom!;
        var banner = rom.Banner;
        string[] lines = (banner?.EnglishTitle ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        RomTitle.Text = lines.Length > 0 ? lines[0] : rom.GameTitle.Length > 0 ? rom.GameTitle : "(no title)";
        string extra = lines.Length > 1 ? string.Join(" · ", lines.Skip(1)) + "   |   " : "";
        RomSubtitle.Text = $"{extra}Code {rom.GameCode} · Maker {rom.MakerCode} · {rom.ConsoleName}";
        RomStats.Text = $"{FileTypes.FormatSize(rom.Data.Length)} · {rom.FileCount:N0} files · {rom.Overlays.Count} overlay{(rom.Overlays.Count == 1 ? "" : "s")} · " +
                        $"{System.IO.Path.GetFileName(rom.FilePath ?? "")}{(rom.IsModified ? "  ·  unsaved changes (Save ROM to keep them)" : "")}";
        RomIcon.Source = banner != null ? MakeIcon(banner.IconBgra) : null;
    }

    static BitmapSource MakeIcon(byte[] bgra)
    {
        var bmp = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, bgra, 32 * 4);
        bmp.Freeze();
        return bmp;
    }

    static List<FileItem> BuildItems(NdsRom rom)
    {
        var items = new List<FileItem>();

        // System parts of the ROM
        foreach (var r in rom.Regions)
        {
            var (cat, name, desc) = r.Kind switch
            {
                RegionKind.Header => (FileCategory.System, "ROM header", "The very start of the ROM: the game's name and code, and where everything else is stored."),
                RegionKind.Arm9 => (FileCategory.GameCode, "Main game code (ARM9)", "The main program. It runs on the DS's main processor and controls the gameplay."),
                RegionKind.Arm7 => (FileCategory.GameCode, "Helper code (ARM7)", "Runs on the DS's second processor and handles sound, touch screen, buttons and Wi-Fi."),
                RegionKind.Arm9i => (FileCategory.GameCode, "DSi main code (ARM9i)", "Extra main code used only on a DSi."),
                RegionKind.Arm7i => (FileCategory.GameCode, "DSi helper code (ARM7i)", "Extra helper code used only on a DSi."),
                RegionKind.Fnt => (FileCategory.System, "File name table", "The list of folder and file names. The editor keeps it up to date for you."),
                RegionKind.Fat => (FileCategory.System, "File location table", "Where each file is stored inside the ROM. The editor keeps it up to date for you."),
                RegionKind.Ovt9 or RegionKind.Ovt7 => (FileCategory.GameCode, "Overlay table", "Lists the overlays (extra code files) and where they go in memory."),
                RegionKind.Banner => (FileCategory.System, "Icon and title (banner)", "The 32×32 icon and the title shown on the DS menu."),
                _ => (FileCategory.System, r.FileName, ""),
            };
            if (!r.Writable) desc += " It can be viewed but not replaced directly.";
            items.Add(new FileItem(new RomRegionSource(rom, r.Kind, r.FileName), r.FileName, "(system)", r.Size,
                $"ROM offset 0x{r.Offset:X8}", new FileTypeInfo(name, cat, desc)));
        }

        // Overlays
        var overlayIds = new HashSet<int>();
        foreach (var ov in rom.Overlays)
        {
            overlayIds.Add(ov.FileId);
            if (ov.FileId < 0 || ov.FileId >= rom.FileCount) continue;
            string fname = $"overlay{(ov.Arm9 ? "9" : "7")}_{ov.OverlayId:0000}.bin";
            var (s, e) = rom.GetFat(ov.FileId);
            var desc = $"Extra game code that is loaded into memory at 0x{ov.RamAddress:X8} only when it's needed" +
                       (ov.Compressed ? ". It's packed with BLZ compression." : ".");
            items.Add(new FileItem(new RomFileSource(rom, ov.FileId, fname, "overlay/" + fname), fname, "overlay",
                e - s, $"ROM offset 0x{s:X8} · file ID {ov.FileId}", new FileTypeInfo("Code overlay", FileCategory.GameCode, desc)));
        }

        // Named files
        var named = new HashSet<int>();
        foreach (var f in rom.NamedFiles)
        {
            if (f.Id < 0 || f.Id >= rom.FileCount) continue;
            named.Add(f.Id);
            var (s, e) = rom.GetFat(f.Id);
            var span = rom.FileSpan(f.Id);
            items.Add(new FileItem(new RomFileSource(rom, f.Id, f.Name, f.Path), f.Name, f.Dir.Path, span.Length,
                $"ROM offset 0x{s:X8} · file ID {f.Id}", FileTypes.Detect(f.Name, span)));
        }

        // Files with no name and no overlay entry
        for (int id = 0; id < rom.FileCount; id++)
        {
            if (named.Contains(id) || overlayIds.Contains(id)) continue;
            var (s, e) = rom.GetFat(id);
            if (e <= s) continue;
            string fname = $"file_{id:0000}.bin";
            var span = rom.FileSpan(id);
            items.Add(new FileItem(new RomFileSource(rom, id, fname, "(unnamed)/" + fname), fname, "(unnamed)", span.Length,
                $"ROM offset 0x{s:X8} · file ID {id}", FileTypes.Detect(fname, span)));
        }
        return items;
    }

    // ================================================================ tree building

    void RebuildTree()
    {
        if (Rom == null) return;
        string q = SearchBox.Text.Trim();
        if (q.Length > 0) Tree.ItemsSource = BuildSearch(q);
        else if (ByFolderRadio.IsChecked == true) Tree.ItemsSource = BuildByFolder();
        else Tree.ItemsSource = BuildByType();
        ShowOverview();
    }

    static string HintFor(string path, long size, bool showFolder)
    {
        var folder = showFolder ? System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') : null;
        return string.IsNullOrEmpty(folder) ? FileTypes.FormatSize(size) : $"{folder}  ·  {FileTypes.FormatSize(size)}";
    }

    static RomNode FileNode(FileItem it, bool showFolder) =>
        MakeFileNode(it.Source, it.Name, it.Path, it.Size, it.Location, it.Type, showFolder);

    static RomNode MakeFileNode(IFileSource src, string name, string path, long size, string? location, FileTypeInfo type, bool showFolder)
    {
        var cat = FileTypes.Info(type.Category);
        var node = new RomNode
        {
            Name = name, Glyph = cat.Glyph, Brush = cat.Brush, Source = src, Type = type, Size = size,
            Location = location, Path = path, ShowFolderInHint = showFolder,
        };
        node.Hint = HintFor(path, size, showFolder);
        if (type.IsNarc)
        {
            IFileSource archive = type.Compression != LzType.None ? new UnpackedSource(src, type.Compression) : src;
            node.SetLazyChildren(() => NarcChildren(archive));
        }
        return node;
    }

    static IEnumerable<RomNode> NarcChildren(IFileSource archive)
    {
        var narc = Narc.Parse(archive.Read());
        var list = new List<RomNode>();
        for (int i = 0; i < narc.Files.Count; i++)
        {
            var data = narc.Files[i];
            string name = narc.Names[i] ?? $"{i}";
            var src = new NarcMemberSource(archive, i, name);
            var type = FileTypes.Detect(name, data);
            var node = MakeFileNode(src, name, src.DisplayPath, data.Length, $"Member #{i} of the archive", type, false);
            if (narc.Names[i] == null) node.Hint = $"{type.Name}  ·  {FileTypes.FormatSize(data.Length)}";
            list.Add(node);
        }
        return list;
    }

    List<RomNode> BuildByType()
    {
        var roots = new List<RomNode>();
        foreach (var cat in FileTypes.Categories)
        {
            var inCat = _items.Where(i => i.Type.Category == cat.Category).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
            if (inCat.Count == 0) continue;
            var node = new RomNode
            {
                Name = cat.Title, Glyph = cat.Glyph, Brush = cat.Brush, Description = cat.Description, ItemCount = inCat.Count,
                Hint = $"{inCat.Count:N0} file{(inCat.Count == 1 ? "" : "s")}  ·  {FileTypes.FormatSize(inCat.Sum(i => i.Size))}",
            };
            foreach (var it in inCat) node.Children.Add(FileNode(it, true));
            roots.Add(node);
        }
        return roots;
    }

    List<RomNode> BuildByFolder()
    {
        var rom = Rom!;
        var roots = new List<RomNode>();

        RomNode Folder(string name, string desc, IEnumerable<RomNode> children)
        {
            var kids = children.ToList();
            var n = new RomNode { Name = name, Glyph = "", Brush = FolderBrush, Description = desc, ItemCount = kids.Count, Hint = $"{kids.Count:N0} item{(kids.Count == 1 ? "" : "s")}" };
            foreach (var k in kids) n.Children.Add(k);
            return n;
        }

        var system = _items.Where(i => i.Folder == "(system)").Select(i => FileNode(i, false)).ToList();
        var overlays = _items.Where(i => i.Folder == "overlay").Select(i => FileNode(i, false)).ToList();
        if (overlays.Count > 0) system.Add(Folder("overlay", "Extra pieces of game code loaded only when needed.", overlays));
        roots.Add(Folder("(system)", FileTypes.Info(FileCategory.System).Description, system));

        var byId = _items.Where(i => i.Source is RomFileSource && i.Folder != "overlay" && i.Folder != "(unnamed)")
                         .ToDictionary(i => ((RomFileSource)i.Source).FileId);

        IEnumerable<RomNode> DirChildren(FntDir dir)
        {
            foreach (var d in dir.Dirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                yield return Folder(d.Name, $"A folder inside the game: {d.Path}", DirChildren(d));
            foreach (var f in dir.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                if (byId.TryGetValue(f.Id, out var it)) yield return FileNode(it, false);
        }
        roots.AddRange(DirChildren(rom.Root));

        var unnamed = _items.Where(i => i.Folder == "(unnamed)").Select(i => FileNode(i, false)).ToList();
        if (unnamed.Count > 0) roots.Add(Folder("(unnamed)", "Files the game stores without a name. It finds them by number.", unnamed));
        return roots;
    }

    List<RomNode> BuildSearch(string q)
    {
        var hits = _items.Where(i => i.Path.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                     i.Type.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var node = new RomNode
        {
            Name = hits.Count == 0 ? $"No files match \"{q}\"" : $"Search results for \"{q}\"",
            Glyph = "", Brush = Theme.Tone(0x808080), Hint = hits.Count > 0 ? $"{hits.Count:N0} found" : "",
            Description = "Files whose name, folder or type contains your search.", ItemCount = hits.Count,
            IsExpanded = true,
        };
        foreach (var it in hits.Take(3000)) node.Children.Add(FileNode(it, true));
        return new List<RomNode> { node };
    }

    // ================================================================ details panel

    void ShowOverview()
    {
        Details.Children.Clear();
        var rom = Rom!;
        AddHeading("", FolderBrush, "What's in this game", "Click anything on the left to learn what it is.");
        foreach (var cat in FileTypes.Categories)
        {
            var inCat = _items.Where(i => i.Type.Category == cat.Category).ToList();
            if (inCat.Count == 0) continue;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var icon = new TextBlock { Text = cat.Glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = cat.Brush, FontSize = 14, Width = 24 };
            var size = new TextBlock { Text = $"{inCat.Count:N0}  ·  {FileTypes.FormatSize(inCat.Sum(i => i.Size))}", Foreground = Theme.Tone(0x808080) };
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(icon);
            row.Children.Add(size);
            row.Children.Add(new TextBlock { Text = cat.Title });
            Details.Children.Add(row);
        }
        if (!rom.HeaderCrcOk)
            AddNote("The header checksum doesn't match. Saving the ROM will fix it.", Theme.Tone(0xFF8C00));
        if (rom.IsDsi)
            AddNote("This game has DSi-only parts. Changed DSi games still run in DS mode, but a real DSi checks a signature, so DSi-only features may stop working after edits.", Theme.Tone(0xFF8C00));
    }

    void ShowDetails(RomNode node)
    {
        Details.Children.Clear();
        if (!node.IsFile)
        {
            if (node.Description == null) { ShowOverview(); return; }
            AddHeading(node.Glyph, node.Brush, node.Name, node.Hint);
            AddParagraph(node.Description);
            return;
        }

        var type = node.Type!;
        var src = node.Source!;
        AddHeading(node.Glyph, node.Brush, node.Name, type.Name);
        AddLabel("What is this?");
        AddParagraph(type.Description);

        AddLabel("Details");
        AddField("Inside the game", src.DisplayPath);
        AddField("Size", $"{node.Size:N0} bytes ({FileTypes.FormatSize(node.Size)})");
        if (node.Location != null) AddField("Stored at", node.Location);
        AddField("Category", FileTypes.Info(type.Category).Title);
        if (type.Compression != LzType.None) AddField("Compression", type.Compression == LzType.Lz10 ? "LZ10 (packed)" : "LZ11 (packed)");

        AddLabel("Actions");
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        Button Act(string text, string tip, RoutedEventHandler click, bool enabled = true)
        {
            var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip, IsEnabled = enabled };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += click;
            actions.Children.Add(b);
            return b;
        }
        if (type.Name.Contains("SDAT"))
            Act("Open Sound Archive", "Listen to the songs, music and sound effects, and swap in your own", (_, _) => _host.OpenSource(src, null));
        if (type.Name.Contains("BMG"))
            Act("Open Game Text", "Read and change the game's messages", (_, _) => _host.OpenSource(src, null));
        if (ProgramOf(src) is { } program)
            Act("Read the Code", "See what this program does, as pseudocode and machine code", (_, _) => _host.ShowCode(program));
        Act("Open in Hex Editor", "Look at and change the raw bytes", (_, _) => _host.OpenSource(src, false));
        Act("Open as Text", "Open it in the text editor", (_, _) => _host.OpenSource(src, true));
        if (type.Compression != LzType.None)
            Act("Open Unpacked", "Unpack it first, then open it. Saving packs it again automatically.",
                (_, _) => _host.OpenSource(new UnpackedSource(src, type.Compression), type.IsText ? true : null));
        Act("Extract...", "Save a copy of this file on your computer", (_, _) => Extract(node));
        if (type.Compression != LzType.None)
            Act("Extract Unpacked...", "Save an unpacked copy on your computer", (_, _) => Extract(node, unpacked: true));
        Act("Replace...", src.CanWrite ? "Swap this file for one from your computer" : "This part can't be replaced directly",
            (_, _) => Replace(node), src.CanWrite);
        Details.Children.Add(actions);

        AddLabel("First bytes");
        try
        {
            var data = src.Read();
            Details.Children.Add(new TextBlock
            {
                Text = HexPreview(data, 128), FontFamily = new FontFamily("Consolas"), FontSize = 11.5,
                Foreground = Theme.Tone(0x404040), Margin = new Thickness(0, 2, 0, 0),
            });
        }
        catch (Exception ex)
        {
            AddNote("Couldn't read this file: " + ex.Message, Theme.Tone(0xB22222));
        }
    }

    /// <summary>Which program a file is: "arm9", "arm7", or an overlay.</summary>
    string? ProgramOf(IFileSource src) => src switch
    {
        RomRegionSource { Kind: RegionKind.Arm9 } => "arm9",
        RomRegionSource { Kind: RegionKind.Arm7 } => "arm7",
        RomFileSource f => Rom?.Overlays.FirstOrDefault(o => o.FileId == f.FileId) is { } o ? $"ov{(o.Arm9 ? 9 : 7)}_{o.OverlayId}" : null,
        _ => null,
    };

    static string HexPreview(byte[] d, int max)
    {
        if (d.Length == 0) return "(empty)";
        var sb = new StringBuilder();
        int n = Math.Min(max, d.Length);
        for (int row = 0; row < n; row += 8)
        {
            int c = Math.Min(8, n - row);
            for (int i = 0; i < 8; i++) sb.Append(i < c ? d[row + i].ToString("X2") + " " : "   ");
            sb.Append(' ');
            for (int i = 0; i < c; i++) { byte b = d[row + i]; sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.'); }
            sb.AppendLine();
        }
        if (d.Length > max) sb.Append("…");
        return sb.ToString().TrimEnd();
    }

    void AddHeading(string glyph, Brush brush, string title, string subtitle)
    {
        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = brush, Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(subtitle)) text.Children.Add(new TextBlock { Text = subtitle, Foreground = Theme.Tone(0x808080), TextWrapping = TextWrapping.Wrap });
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        Details.Children.Add(row);
    }

    void AddLabel(string text) => Details.Children.Add(new TextBlock
    {
        Text = text.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Tone(0x808080),
        Margin = new Thickness(0, 12, 0, 4),
    });

    void AddParagraph(string text) => Details.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 18 });

    void AddNote(string text, Brush brush) => Details.Children.Add(new TextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = brush, Margin = new Thickness(0, 10, 0, 0),
    });

    void AddField(string label, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var l = new TextBlock { Text = label, Width = 110, Foreground = Theme.Tone(0x808080) };
        DockPanel.SetDock(l, Dock.Left);
        row.Children.Add(l);
        row.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Details.Children.Add(row);
    }

    // ================================================================ actions

    void Extract(RomNode node, bool unpacked = false)
    {
        var src = node.Source!;
        var dlg = new SaveFileDialog { FileName = SafeName(node.Name), Filter = "All files (*.*)|*.*" };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        try
        {
            var data = unpacked ? Lz.Decompress(src.Read()) : src.Read();
            File.WriteAllBytes(dlg.FileName, data);
        }
        catch (Exception ex) { Error("Couldn't extract the file", ex); }
    }

    void Replace(RomNode node)
    {
        var src = node.Source!;
        var dlg = new OpenFileDialog { Title = $"Replace {node.Name} with...", Filter = "All files (*.*)|*.*" };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        try
        {
            var data = File.ReadAllBytes(dlg.FileName);
            var oldType = node.Type!;
            var newType = FileTypes.Detect(node.Name, data);
            if (oldType.Category != FileCategory.Other && newType.Name != oldType.Name)
            {
                var r = MessageBox.Show(_host.HostWindow,
                    $"The new file looks like \"{newType.Name}\", but the old one was \"{oldType.Name}\".\n\n" +
                    "The game may not be able to read it. Replace it anyway?", "Replace file",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return;
            }
            src.Write(data);
        }
        catch (Exception ex) { Error("Couldn't replace the file", ex); }
    }

    void Error(string what, Exception ex) =>
        MessageBox.Show(_host.HostWindow, $"{what}.\n\n{ex.Message}", "NitroBlocks Studio", MessageBoxButton.OK, MessageBoxImage.Error);

    static string SafeName(string name)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    void ExtractAll_Click(object sender, RoutedEventArgs e)
    {
        if (Rom == null) return;
        var dlg = new OpenFolderDialog { Title = "Choose where to put the extracted files" };
        if (dlg.ShowDialog(_host.HostWindow) != true) return;
        string root = System.IO.Path.Combine(dlg.FolderName, SafeName($"{Rom.GameCode}_{Rom.GameTitle}_files"));
        int count = 0;
        try
        {
            foreach (var it in _items)
            {
                var parts = it.Path.Split('/').Select(SafeName).ToArray();
                string target = System.IO.Path.Combine(new[] { root }.Concat(parts).ToArray());
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, it.Source.Read());
                count++;
            }
        }
        catch (Exception ex) { Error($"Extracting stopped after {count} files", ex); return; }

        var r = MessageBox.Show(_host.HostWindow, $"Extracted {count:N0} files to:\n{root}\n\nOpen the folder?", "Extract All",
            MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (r == MessageBoxResult.Yes) Process.Start("explorer.exe", $"\"{root}\"");
    }

    /// <summary>Test hook: switch view and select (and expand) the first row with this name.</summary>
    public void SelectByName(string name, bool byFolder)
    {
        if (byFolder) ByFolderRadio.IsChecked = true;
        RebuildTree();
        bool Visit(RomNode n)
        {
            if (n.Name == name) { n.IsSelected = true; n.IsExpanded = true; return true; }
            foreach (var c in n.Children.ToList())
                if (Visit(c)) { n.IsExpanded = true; return true; }
            return false;
        }
        if (Tree.ItemsSource is IEnumerable<RomNode> roots)
            foreach (var r in roots) if (Visit(r)) break;
    }

    // ================================================================ events

    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _selected = e.NewValue as RomNode;
        if (_selected != null) ShowDetails(_selected);
    }

    void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_selected is not { IsFile: true } node) return;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Tree, d) == null) return;
        OpenDefault(node);
        e.Handled = true;
    }

    void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _selected is { IsFile: true } node)
        {
            OpenDefault(node);
            e.Handled = true;
        }
    }

    void OpenDefault(RomNode node)
    {
        var type = node.Type!;
        if (type.IsNarc) { node.IsExpanded = !node.IsExpanded; return; }
        if (type.Compression != LzType.None)
            _host.OpenSource(new UnpackedSource(node.Source!, type.Compression), type.IsText ? true : null);
        else
            _host.OpenSource(node.Source!, type.IsText ? true : null);
    }

    void ViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RebuildTree();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Rom != null) RebuildTree();
    }

    void OpenRom_Click(object sender, RoutedEventArgs e) => _host.OpenRomDialog();
    void SaveRom_Click(object sender, RoutedEventArgs e) => _host.SaveRom(false);
    void SaveRomAs_Click(object sender, RoutedEventArgs e) => _host.SaveRom(true);
    void CloseRom_Click(object sender, RoutedEventArgs e) => _host.CloseRom();
}
