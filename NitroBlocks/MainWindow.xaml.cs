using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Highlighting;
using Microsoft.Win32;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Services;
using NitroBlocks.Views;

namespace NitroBlocks;

public static class AppCommands
{
    static RoutedUICommand Make(string text, string name, params KeyGesture[] gestures)
    {
        var c = new InputGestureCollection();
        foreach (var g in gestures) c.Add(g);
        return new RoutedUICommand(text, name, typeof(AppCommands), c);
    }

    public static readonly RoutedUICommand SaveAll = Make("Save All", nameof(SaveAll), new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand CloseAll = Make("Close All", nameof(CloseAll), new KeyGesture(Key.W, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand OpenHex = Make("Open in Hex Editor", nameof(OpenHex), new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand OpenRom = Make("Open NDS ROM", nameof(OpenRom), new KeyGesture(Key.R, ModifierKeys.Control));
    public static readonly RoutedUICommand OpenConverter = Make("Convert Files for DS", nameof(OpenConverter), new KeyGesture(Key.C, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand OpenCode = Make("Code Viewer", nameof(OpenCode), new KeyGesture(Key.E, ModifierKeys.Control));
    public static readonly RoutedUICommand OpenFinder = Make("Memory Finder", nameof(OpenFinder), new KeyGesture(Key.M, ModifierKeys.Control));
    public static readonly RoutedUICommand OpenWatcher = Make("Variables", nameof(OpenWatcher), new KeyGesture(Key.V, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand OpenDebugger = Make("Debugger", nameof(OpenDebugger), new KeyGesture(Key.D, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand OpenSettings = Make("Settings", nameof(OpenSettings), new KeyGesture(Key.OemComma, ModifierKeys.Control, "Ctrl+,"));
    public static readonly RoutedUICommand RunGame = Make("Run Game in Emulator", nameof(RunGame), new KeyGesture(Key.F5));
    public static readonly RoutedUICommand SendToCard = Make("Send to SD Card", nameof(SendToCard), new KeyGesture(Key.B, ModifierKeys.Control | ModifierKeys.Shift));
    public static readonly RoutedUICommand BuildGame = Make("Build NDS Game", nameof(BuildGame), new KeyGesture(Key.B, ModifierKeys.Control));
    public static readonly RoutedUICommand StepGame = Make("Next Picture", nameof(StepGame), new KeyGesture(Key.F7));
    public static readonly RoutedUICommand PauseGame = Make("Pause / Continue", nameof(PauseGame), new KeyGesture(Key.F6));
    public static readonly RoutedUICommand StopGame = Make("Stop Emulator", nameof(StopGame), new KeyGesture(Key.F5, ModifierKeys.Shift));
    public static readonly RoutedUICommand GoTo = Make("Go To", nameof(GoTo), new KeyGesture(Key.G, ModifierKeys.Control));
    public static readonly RoutedUICommand FindNext = Make("Find Next", nameof(FindNext), new KeyGesture(Key.F3));
    public static readonly RoutedUICommand ZoomIn = Make("Zoom In", nameof(ZoomIn),
        new KeyGesture(Key.OemPlus, ModifierKeys.Control, "Ctrl++"), new KeyGesture(Key.Add, ModifierKeys.Control));
    public static readonly RoutedUICommand ZoomOut = Make("Zoom Out", nameof(ZoomOut),
        new KeyGesture(Key.OemMinus, ModifierKeys.Control, "Ctrl+-"), new KeyGesture(Key.Subtract, ModifierKeys.Control));
    public static readonly RoutedUICommand ZoomReset = Make("Restore Default Zoom", nameof(ZoomReset),
        new KeyGesture(Key.D0, ModifierKeys.Control, "Ctrl+0"), new KeyGesture(Key.NumPad0, ModifierKeys.Control));
}

public partial class MainWindow : Window, IRomHost
{
    static readonly HashSet<string> RomExtensions = new(StringComparer.OrdinalIgnoreCase) { ".nds", ".srl", ".dsi" };
    readonly GameTab _gameTab;
    readonly FilesTab _filesTab;
    readonly ImagesTab _imagesTab;

    const string AppName = "NitroBlocks Studio";
    const string FileFilter =
        "All files (*.*)|*.*|" +
        "NitroBlocks games and mods (*.nbgame;*.nbmod)|*.nbgame;*.nbmod|" +
        "Mod patches (*.bps;*.xdelta;*.ips;*.ups)|*.bps;*.xdelta;*.ips;*.ups|" +
        "3D models (*.fbx;*.glb;*.gltf;*.obj;*.stl)|*.fbx;*.glb;*.gltf;*.obj;*.stl|" +
        "Text files (*.txt)|*.txt|" +
        "C / C++ source (*.c;*.h;*.cpp;*.hpp)|*.c;*.h;*.cpp;*.hpp|" +
        "ARM assembly (*.s;*.asm)|*.s;*.asm|" +
        "NDS ROM (*.nds)|*.nds|" +
        "Binary data (*.bin)|*.bin";

    readonly ObservableCollection<DocumentBase> _docs = new();
    readonly AppSettings _settings = AppSettings.Current;
    readonly ContextMenu _tabMenu;
    FindReplaceWindow? _find;
    DocumentBase? _statusDoc;
    int _untitledCounter;
    bool _readingCode;
    GridLength _rightWidth = new(Panes.Get("emulator", 0, 330));
    /// <summary>The list of blocks, inside the Code page.</summary>
    public BlockPalette Palette => _gameTab.GameView.Palette;

    public MainWindow()
    {
        Theme.Apply(_settings); // the window is made out of these colors and sizes
        InitializeComponent();
        Theme.DressEarly(this);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += WindowsLookChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsLookChanged;

        Tabs.ItemsSource = _docs;

        _gameTab = new GameTab();
        _docs.Add(_gameTab);
        Palette.DragStarting += () => { Tabs.SelectedItem = _gameTab; _gameTab.GameView.ShowPage(0); UpdateLayout(); };
        _gameTab.GameView.RunRequested += () => RunGame();
        _gameTab.GameView.BuildRequested += BuildGame;
        StartLive();
        StartPlayers();
        _gameTab.CodeRequested += (title, code) => AddDocument(TextDocumentTab.FromCode(title, code, _settings));
        _imagesTab = new ImagesTab(this);
        _docs.Add(_imagesTab);
        _filesTab = new FilesTab(this);
        _docs.Add(_filesTab);

        BindCommands();
        _tabMenu = BuildTabMenu();

        ApplySettings();
        Panes.OnDrag(MainArea, () => { KeepPanelWidths(); if (RightPanel.IsVisible) Panes.Set("emulator", ColRight.Width.Value); });
        // A wide emulator gets smaller in a small window, and wide again in a big one.
        (MainArea.Wide, MainArea.Others, MainArea.Least) = (ColRight, 325, 220);
        Panes.Remember(this);

        NewDocument();
        Tabs.SelectedIndex = 0;
    }

    // ================================================================ commands

    DocumentBase? Active => Tabs.SelectedItem as DocumentBase;

    void Bind(ICommand cmd, Action exec, Func<bool>? canExec = null)
    {
        var b = new CommandBinding(cmd, (_, e) => { exec(); e.Handled = true; });
        if (canExec != null) b.CanExecute += (_, e) => { e.CanExecute = canExec(); e.Handled = true; };
        CommandBindings.Add(b);
    }

    void BindCommands()
    {
        bool CanSave() => Active?.CanSave == true;

        Bind(ApplicationCommands.New, NewDocument);
        Bind(ApplicationCommands.Open, () => OpenDialog(forceHex: null));
        Bind(AppCommands.OpenHex, () => OpenDialog(forceHex: true));
        Bind(AppCommands.OpenRom, OpenRomDialog);
        Bind(ApplicationCommands.Help, () => OpenGuide());
        Bind(AppCommands.OpenConverter, () => OpenConverter());
        Bind(AppCommands.OpenSettings, () => OpenSettings());
        Bind(AppCommands.OpenCode, () => OpenCode("arm9"));
        Bind(AppCommands.OpenFinder, () => OpenFinder());
        Bind(AppCommands.OpenDebugger, () => OpenDebugger());
        Bind(AppCommands.OpenWatcher, () => OpenWatcher());
        Emulator.WatcherRequested += () => OpenWatcher();
        // Someone has to say why the game stopped.
        Emulator.DebugStopped += _ => { if (_docs.OfType<DebuggerTab>().FirstOrDefault() is { } tab) Tabs.SelectedItem = tab; };
        Emulator.FinderRequested += () => OpenFinder();
        Emulator.DebuggerRequested += () => OpenDebugger();
        Bind(ApplicationCommands.Save, () => { if (Active is { } d) Save(d); }, CanSave);
        Bind(ApplicationCommands.SaveAs, () => { if (Active is { } d) SaveAs(d); }, CanSave);
        Bind(AppCommands.SaveAll, SaveAll);
        Bind(ApplicationCommands.Close, () => { if (Active is { IsPinned: false } d) CloseDoc(d); }, () => Active is { IsPinned: false });
        Bind(AppCommands.CloseAll, () => CloseAll(except: null));
        Bind(ApplicationCommands.Find, () => ShowFind(false));
        Bind(ApplicationCommands.Replace, () => ShowFind(true));
        Bind(AppCommands.FindNext, () => { if (_find is { HasQuery: true }) _find.FindNext(); else ShowFind(false); });
        Bind(AppCommands.GoTo, GoTo, () => Active is TextDocumentTab or HexDocumentTab or CodeViewerTab or DebuggerTab);
        Bind(AppCommands.ZoomIn, () => Active?.ZoomIn());
        Bind(AppCommands.ZoomOut, () => Active?.ZoomOut());
        Bind(AppCommands.ZoomReset, () => Active?.ZoomReset());
        Bind(AppCommands.RunGame, () => { if (Emulator is { HasGame: true, IsRunning: false } && (Active is MemoryFinderTab or DebuggerTab)) Emulator.Resume(); else RunGame(); });
        Bind(AppCommands.BuildGame, BuildGame);
        Bind(AppCommands.SendToCard, () => SendToCard());
        Bind(AppCommands.StepGame, () => Emulator.Step(), () => Emulator.HasGame && !Emulator.IsRunning);
        Bind(AppCommands.PauseGame, () => { if (Emulator.IsRunning) Emulator.Pause(); else Emulator.Resume(); }, () => Emulator.HasGame);
        Bind(AppCommands.StopGame, () => Emulator.Stop(), () => Emulator.HasGame);
        Emulator.GetGame = GameForEmulator;
        _gameTab.RunningGame = () => Emulator.Machine;
        Emulator.RunRequested += () => RunGame();
        Emulator.PlayerRequested += () => AddPlayer();
        Emulator.StateChanged += CommandManager.InvalidateRequerySuggested;

        InputBindings.Add(new KeyBinding(ApplicationCommands.Close, Key.W, ModifierKeys.Control));
    }

    // ================================================================ documents

    void AddDocument(DocumentBase doc)
    {
        _docs.Add(doc);
        Tabs.SelectedItem = doc;
    }

    void NewDocument()
    {
        _untitledCounter++;
        AddDocument(TextDocumentTab.CreateNew($"new {_untitledCounter}", _settings));
    }

    public ConverterTab OpenConverter()
    {
        var tab = _docs.OfType<ConverterTab>().FirstOrDefault();
        if (tab == null) AddDocument(tab = new ConverterTab(this));
        else Tabs.SelectedItem = tab;
        return tab;
    }

    /// <summary>Opens the code viewer on a program of the open game: "arm9", "arm7" or an overlay like "ov9_3".</summary>
    public CodeViewerTab? OpenCode(string program)
    {
        if (_filesTab.Rom == null)
        {
            var r = MessageBox.Show(this, "The Code Viewer reads the code of a DS game. Open one now?", "Code Viewer", MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (r == MessageBoxResult.OK) OpenRomDialog();
            if (_filesTab.Rom == null) return null;
        }
        var tab = _docs.OfType<CodeViewerTab>().FirstOrDefault();
        bool fresh = tab == null;
        if (tab == null)
        {
            AddDocument(tab = new CodeViewerTab(this, _filesTab.Rom));
            tab.Viewer.StopRequested += (arm9, address) =>
            {
                if (Emulator.HasGame && Emulator.Symbols != null) MessageBox.Show(this, "Your own block game is running, and this code is from another game.\n\nPress Run (F5) on this page first, then pick \"Stop the game here\" again.", AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                else OpenDebugger().Debugger.StopAt(arm9, address);
            };
            tab.Viewer.ModRequested += ModFromCode;
        }
        else Tabs.SelectedItem = tab;
        if (fresh || program != "arm9") _ = tab.Viewer.Open(program);
        return tab;
    }

    public void ShowCode(string program) => OpenCode(program);

    /// <summary>Opens the page that finds numbers in the running game.</summary>
    Dialogs.VariableWatcher? _watcher;
    /// <summary>The window with every variable of the running game. Only one.</summary>
    public Dialogs.VariableWatcher OpenWatcher()
    {
        if (_watcher is { IsLoaded: true }) { _watcher.Activate(); return _watcher; }
        _watcher = new Dialogs.VariableWatcher(this, Emulator);
        _watcher.Closed += (_, _) => _watcher = null;
        _watcher.Show();
        return _watcher;
    }

    public MemoryFinderTab OpenFinder()
    {
        var tab = _docs.OfType<MemoryFinderTab>().FirstOrDefault();
        if (tab == null)
        {
            AddDocument(tab = new MemoryFinderTab(this, Emulator));
            tab.Finder.WatchRequested += (address, size, name) => OpenDebugger().Debugger.Watch(address, size, name);
            tab.Finder.ModRequested += ModFromMemory;
        }
        else Tabs.SelectedItem = tab;
        return tab;
    }

    /// <summary>Opens the page that stops the running game and walks through its code.</summary>
    public DebuggerTab OpenDebugger()
    {
        var tab = _docs.OfType<DebuggerTab>().FirstOrDefault();
        if (tab == null) AddDocument(tab = new DebuggerTab(this, Emulator));
        else Tabs.SelectedItem = tab;
        return tab;
    }

    public void SelectRomFile(string name, bool byFolder) => _filesTab.SelectByName(name, byFolder);

    /// <summary>Opens a file from the open ROM by its path, the way double-clicking it does (used by tests).</summary>
    public DocumentBase? OpenRomFile(string path)
    {
        if (_filesTab.Rom is not { } rom) return null;
        var f = rom.NamedFiles.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (f == null) return null;
        IFileSource src = new RomFileSource(rom, f.Id, f.Name, f.Path);
        var lz = Lz.Detect(rom.FileSpan(f.Id));
        if (lz != LzType.None) src = new UnpackedSource(src, lz);
        OpenSource(src, null);
        return _docs.LastOrDefault(d => d.Source?.Key == src.Key);
    }

    public async void SelectImage(string name)
    {
        if (_imagesTab.ImagesView.ScanTask is { } t) await t;
        Tabs.SelectedItem = _imagesTab;
        _imagesTab.ImagesView.SelectByName(name);
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < _docs.Count) Tabs.SelectedIndex = index;
    }

    public void OpenFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths) OpenFile(p, null);
    }

    void OpenDialog(bool? forceHex)
    {
        var dlg = new OpenFileDialog { Filter = FileFilter, Multiselect = true, Title = forceHex == true ? "Open in Hex Editor" : "Open" };
        if (dlg.ShowDialog(this) == true)
            foreach (var f in dlg.FileNames) OpenFile(f, forceHex);
    }

    void OpenFile(string path, bool? forceHex)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (forceHex != true && RomExtensions.Contains(Path.GetExtension(path)))
            {
                OpenRom(path);
                return;
            }
            if (forceHex != true && Path.GetExtension(path).Equals(GameProject.Extension, StringComparison.OrdinalIgnoreCase))
            {
                OpenProject(GameProject.FromBytes(File.ReadAllBytes(path)), path);
                return;
            }
            if (forceHex != true && Path.GetExtension(path).Equals(ModInfo.Extension, StringComparison.OrdinalIgnoreCase)) { OpenMod(path); return; }
            if (forceHex == null && Patches.Extensions.Contains(Path.GetExtension(path))) { ApplyPatch(path); return; }
            if (forceHex == null && NitroBlocks.Converters.ModelLoader.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                Tabs.SelectedItem = _gameTab;
                _gameTab.GameView.UploadModel(path);
                return;
            }
            var existing = _docs.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                bool isHex = existing is HexDocumentTab;
                if (forceHex == null || forceHex == isHex) { Tabs.SelectedItem = existing; return; }
                Reopen(existing, forceHex.Value);
                return;
            }

            var info = new FileInfo(path);
            if (info.Length > (1L << 30))
            {
                MessageBox.Show(this, "That file is larger than 1 GB, which is too big to open.", AppName,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var data = File.ReadAllBytes(path);
            DocumentBase doc = CreateDocument(path, data, forceHex ?? FileSniffer.LooksBinary(path, data));

            // Like Notepad++: an untouched empty "new 1" tab is replaced by the opened file.
            if (_docs.FirstOrDefault(d => d is TextDocumentTab { IsUntitled: true, IsModified: false } t && t.Editor.Document.TextLength == 0) is { } blank)
                _docs[_docs.IndexOf(blank)] = doc;
            else
                _docs.Add(doc);
            Tabs.SelectedItem = doc;

            _settings.AddRecent(path);
            _settings.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open the file:\n{path}\n\n{ex.Message}", AppName,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    DocumentBase CreateDocument(string path, byte[] data, bool hex) =>
        hex ? new HexDocumentTab(path, data) : TextDocumentTab.FromFile(path, data, _settings);

    void Reopen(DocumentBase doc, bool asHex)
    {
        if (doc.FilePath == null)
        {
            MessageBox.Show(this, "Save this file first, then it can be reopened.", AppName);
            return;
        }
        if (doc.IsModified)
        {
            var r = MessageBox.Show(this, $"Save changes to \"{doc.Title}\" before reopening it?", AppName,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes && !Save(doc)) return;
        }
        try
        {
            var nd = CreateDocument(doc.FilePath, File.ReadAllBytes(doc.FilePath), asHex);
            _docs[_docs.IndexOf(doc)] = nd;
            Tabs.SelectedItem = nd;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    bool Save(DocumentBase doc)
    {
        if (doc is FilesTab) return SaveRom(false);
        if (doc is GameTab && doc.FilePath == null) return SaveAs(doc);
        if (doc.IsPinned && doc is not GameTab) return true;
        if (doc.Source != null) return SaveIntoRom(doc);
        if (doc.IsUntitled) return SaveAs(doc);
        return SaveTo(doc, doc.FilePath!);
    }

    bool SaveIntoRom(DocumentBase doc)
    {
        try
        {
            doc.SaveIntoSource();
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't put \"{doc.Title}\" back into the ROM.\n\n{ex.Message}", AppName,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    bool SaveAs(DocumentBase doc)
    {
        if (doc is FilesTab) return SaveRom(true);
        if (doc.IsPinned && doc is not GameTab) return true;
        var dlg = doc is GameTab g
            ? new SaveFileDialog { Filter = g.FileFilter, FileName = doc.FilePath != null ? Path.GetFileName(doc.FilePath) : SafeName(g.Project.Title) + g.Extension, Title = g.IsMod ? "Save Mod" : "Save Game Project" }
            : new SaveFileDialog { Filter = FileFilter, FileName = doc.Title };
        if (doc.FilePath != null) dlg.InitialDirectory = Path.GetDirectoryName(doc.FilePath);
        if (dlg.ShowDialog(this) != true) return false;
        if (!SaveTo(doc, dlg.FileName)) return false;
        _settings.AddRecent(dlg.FileName);
        _settings.Save();
        return true;
    }

    bool SaveTo(DocumentBase doc, string path)
    {
        try
        {
            doc.Save(path);
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save:\n{path}\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    void SaveAll()
    {
        // ROM files first, so the ROM save afterwards includes them.
        foreach (var d in _docs.Where(d => d.IsModified).OrderBy(d => d is FilesTab).ToList())
        {
            Tabs.SelectedItem = d;
            if (!Save(d)) return;
        }
    }

    // ================================================================ block games

    static string SafeName(string s)
    {
        s = string.Concat(s.Split(Path.GetInvalidFileNameChars())).Trim();
        return s.Length == 0 ? "My Game" : s;
    }

    /// <summary>Puts another project in the Code tab, after offering to save the current one.</summary>
    void OpenProject(GameProject p, string? path)
    {
        if (_gameTab.IsModified)
        {
            Tabs.SelectedItem = _gameTab;
            var r = MessageBox.Show(this, $"Save changes to \"{_gameTab.SavePromptName}\"?", AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !Save(_gameTab))) return;
        }
        _gameTab.Load(p, path);
        Tabs.SelectedItem = _gameTab;
        if (path == null) return;
        _settings.AddRecent(path);
        _settings.Save();
    }

    void NewGame_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.Blank("My Game"), null);
    void ExampleTiny_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.FirstGame().Respace(), null);
    void ExampleTiny3D_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.First3D().Respace(), null);
    void Example_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.StarCatcher().Respace(), null);
    void ExampleRace_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.StarRace().Respace(), null);
    void ExampleExplorer_Click(object sender, RoutedEventArgs e) => OpenProject(TestGames.Explorer().Respace(), null);
    void ExampleVoice_Click(object sender, RoutedEventArgs e) => OpenProject(TestGames.VoiceChanger().Respace(), null);
    void ExamplePaint_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.PaintPad().Respace(), null);
    void Example3D_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.CoinIsland().Respace(), null);
    void ExampleFirst_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.BalloonBlaster().Respace(), null);
    void ExampleHills_Click(object sender, RoutedEventArgs e) => OpenProject(SampleGames.PlanetHills().Respace(), null);
    void NewGame3D_Click(object sender, RoutedEventArgs e) => NewGame3D();

    /// <summary>An empty game, with the 3D blocks in view.</summary>
    public void NewGame3D()
    {
        var p = SampleGames.Blank("My 3D Game");
        OpenProject(p, null);
        if (_gameTab.Project != p) return; // the question about saving was cancelled
        _gameTab.GameView.ShowPage(0);
        Palette.ShowCategory(BlockDefs.ThreeD);
    }
    void ShowCode_Click(object sender, RoutedEventArgs e) => (Active as GameTab ?? _gameTab).ShowCode();
    public GameTab BlockGame => _gameTab;

    /// <summary>Saves the block game as a .nds file.</summary>
    void BuildGame()
    {
        if (Active is ModTab mod) { BuildModdedGame(mod); return; }
        Tabs.SelectedItem = _gameTab;
        if (_gameTab.Build() is not { } built) return;
        var dlg = new SaveFileDialog { Filter = "DS games (*.nds)|*.nds", FileName = SafeName(_gameTab.Project.Title) + ".nds", Title = "Build NDS Game" };
        if (_gameTab.FilePath != null) dlg.InitialDirectory = Path.GetDirectoryName(_gameTab.FilePath);
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dlg.FileName, built.Rom);
            _gameTab.Tell($"Built {Path.GetFileName(dlg.FileName)} ({built.Rom.Length / 1024:N0} KB). It runs in DS emulators and on a real DS.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't save the game:\n{dlg.FileName}\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Builds the game and puts it on the DS memory card in the computer. Gives back where it went.</summary>
    public string? SendToCard(string? root = null)
    {
        if (Active is ModTab) { MessageBox.Show(this, "Build the mod with Build NDS Game first. Send to SD Card is for games made from blocks.", AppName, MessageBoxButton.OK, MessageBoxImage.Information); return null; }
        Tabs.SelectedItem = _gameTab;
        if (_gameTab.Build() is not { } built) return null;
        if (root == null)
        {
            var cards = SdCard.Cards();
            if (cards.Count == 1) root = cards[0].RootDirectory.FullName;
            else
            {
                if (cards.Count == 0 && MessageBox.Show(this, "No memory card is in the computer.\n\nPut the DS's SD card (or the flashcard's microSD) in the computer, then try again.\n\nOr pick a folder yourself?", "Send to SD Card", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return null;
                var pick = new OpenFolderDialog { Title = cards.Count > 1 ? "Which memory card? Pick its drive" : "Where should the game go?" };
                if (cards.Count > 0) pick.InitialDirectory = cards[0].RootDirectory.FullName;
                if (pick.ShowDialog(this) != true) return null;
                root = pick.FolderName;
            }
        }
        try
        {
            var path = SdCard.Send(root, SafeName(_gameTab.Project.Title) + ".nds", built.Rom);
            _gameTab.Tell($"Sent {Path.GetFileName(path)} to {Path.GetDirectoryName(path)}. Use \"Safely Remove\" (or Eject) in Windows before taking the card out.");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't put the game on the card:\n{root}\n\n{ex.Message}\n\nIs the card locked (the little switch on its side) or full?", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    // ================================================================ ROMs

    public Window HostWindow => this;

    public void OpenRomDialog()
    {
        var dlg = new OpenFileDialog { Filter = "DS games (*.nds;*.srl;*.dsi)|*.nds;*.srl;*.dsi|All files (*.*)|*.*", Title = "Open NDS ROM" };
        if (dlg.ShowDialog(this) == true) OpenRom(dlg.FileName);
    }

    void OpenRom(string path)
    {
        if (_filesTab.Rom != null && string.Equals(_filesTab.Rom.FilePath, path, StringComparison.OrdinalIgnoreCase))
        {
            Tabs.SelectedItem = _filesTab;
            return;
        }
        if (!CloseRom()) return;

        NdsRom rom;
        try
        {
            if (new FileInfo(path).Length > (1L << 30)) throw new InvalidDataException("The file is larger than 1 GB.");
            rom = NdsRom.Load(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            var r = MessageBox.Show(this, $"Couldn't open this as a DS game.\n\n{ex.Message}\n\nOpen it in the hex editor instead?",
                AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Yes) OpenFile(path, true);
            return;
        }

        _filesTab.SetRom(rom);
        _imagesTab.SetRom(rom);
        Tabs.SelectedItem = _filesTab;
        _settings.AddRecent(path);
        _settings.Save();
    }

    public bool SaveRom(bool saveAs)
    {
        var rom = _filesTab.Rom;
        if (rom == null) return false;

        var pending = _docs.Where(d => d.IsModified && d.Source?.Rom == rom).ToList();
        if (pending.Count > 0)
        {
            var r = MessageBox.Show(this,
                $"{pending.Count} file(s) from this ROM have changes that aren't in it yet:\n\n" +
                string.Join("\n", pending.Select(d => "  • " + d.Title)) + "\n\nPut them into the ROM before saving?",
                AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes && pending.Any(d => !SaveIntoRom(d))) return false;
        }

        string? path = rom.FilePath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "DS games (*.nds)|*.nds|All files (*.*)|*.*",
                FileName = Path.GetFileNameWithoutExtension(path ?? rom.GameTitle) + (saveAs ? "_modded" : "") + ".nds",
            };
            if (path != null) dlg.InitialDirectory = Path.GetDirectoryName(path);
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            rom.Save(path);
            _settings.AddRecent(path);
            _settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't save the ROM:\n{path}\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    public bool CloseRom()
    {
        var rom = _filesTab.Rom;
        if (rom == null) return true;
        foreach (var d in _docs.Where(d => d.Source?.Rom == rom).ToList())
            if (!CloseDoc(d)) return false;
        if (rom.IsModified)
        {
            Tabs.SelectedItem = _filesTab;
            var r = MessageBox.Show(this, $"Save changes to {Path.GetFileName(rom.FilePath ?? "the ROM")}?", AppName,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes && !SaveRom(false)) return false;
        }
        foreach (var d in _docs.OfType<CodeViewerTab>().ToList()) CloseDoc(d);
        Emulator.Stop();
        _filesTab.SetRom(null);
        _imagesTab.SetRom(null);
        return true;
    }

    public void OpenSource(IFileSource source, bool? asText)
    {
        var existing = _docs.FirstOrDefault(d => d.Source != null && d.Source.Rom == source.Rom && d.Source.Key == source.Key);
        if (existing != null)
        {
            bool isText = existing is TextDocumentTab;
            if (asText == null || asText == isText) { Tabs.SelectedItem = existing; return; }
            if (!CloseDoc(existing)) return;
        }
        try
        {
            var data = source.Read();
            if (asText == null && OpenGameFormat(source, data) is { } special) { AddDocument(special); return; }
            bool text = asText ?? FileTypes.LooksLikeText(data);
            DocumentBase doc = text ? TextDocumentTab.FromSource(source, data, _settings) : new HexDocumentTab(source, data);
            AddDocument(doc);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't open \"{source.Name}\".\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Files with their own editor: sound archives and game text.</summary>
    DocumentBase? OpenGameFormat(IFileSource source, byte[] data)
    {
        if (Sdat.IsSdat(data))
        {
            try { return new SoundArchiveTab(this, source, data); }
            catch { return null; } // a broken archive opens in the hex editor instead
        }
        if (Bmg.IsBmg(data))
        {
            try
            {
                var bmg = Bmg.Parse(data);
                return TextDocumentTab.FromCodec(source, bmg.ToText(), "Game text (BMG)", text =>
                {
                    bmg.FromText(text);
                    return bmg.Build();
                }, _settings);
            }
            catch { return null; }
        }
        return null;
    }

    internal IReadOnlyList<DocumentBase> TabsForTest => _docs;

    public bool CloseTab(DocumentBase doc) => CloseDoc(doc);

    bool CloseDoc(DocumentBase doc)
    {
        if (doc.IsPinned) return true;
        if (doc.IsModified)
        {
            Tabs.SelectedItem = doc;
            var where = doc.Source != null ? " into the ROM" : "";
            MessageBoxResult r;
            if (App.Testing) { App.Unanswered.Add($"Save file \"{doc.Title}\"?"); r = MessageBoxResult.No; }
            else r = MessageBox.Show(this, $"Save file \"{doc.Title}\"{where}?", AppName,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes && !Save(doc)) return false;
        }
        int index = _docs.IndexOf(doc);
        if (doc is ConverterTab ct) ct.ConverterView.StopPlaying();
        if (doc is SoundArchiveTab st) st.StopPlaying();
        if (doc is CodeViewerTab cv) cv.Viewer.Close();
        if (doc is MemoryFinderTab mf) mf.Finder.Close();
        if (doc is DebuggerTab db) db.Debugger.Close();
        _docs.Remove(doc);
        if (!_docs.Any(d => !d.IsPinned)) NewDocument();
        else if (Tabs.SelectedItem == null) Tabs.SelectedIndex = Math.Min(index, _docs.Count - 1);
        return true;
    }

    void CloseAll(DocumentBase? except)
    {
        foreach (var d in _docs.Where(d => !d.IsPinned && d != except).ToList())
            if (!CloseDoc(d)) return;
    }

    // ================================================================ tabs & status

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
        if (_statusDoc != null) _statusDoc.StatusChanged -= OnDocStatusChanged;
        _statusDoc = Active;
        if (_readingCode != (Active is CodeViewerTab or MemoryFinderTab or DebuggerTab))
        {
            KeepPanelWidths();
            _readingCode = Active is CodeViewerTab or MemoryFinderTab or DebuggerTab;
            ApplyPanels();
        }
        if (_statusDoc != null) _statusDoc.StatusChanged += OnDocStatusChanged;
        UpdateStatus();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Active?.FocusEditor());
    }

    void OnDocStatusChanged(object? sender, EventArgs e) => UpdateStatus();

    void UpdateStatus()
    {
        var d = Active;
        StType.Text = d?.StatusType ?? "";
        StSize.Text = d?.StatusSize ?? "";
        StPos.Text = d?.StatusPosition ?? "";
        StEol.Text = d?.StatusEol ?? "";
        StEnc.Text = d?.StatusEncoding ?? "";
        StMode.Text = d?.StatusMode ?? "";
        UpdateTitle();
    }

    void UpdateTitle()
    {
        var d = Active;
        Title = d is GameTab g
            ? $"{(g.IsModified ? "*" : "")}{g.FilePath ?? g.Project.Title} - {AppName}"
            : d == null || d.IsPinned ? AppName
            : $"{(d.IsModified ? "*" : "")}{d.FilePath ?? d.Title} - {AppName}";
    }

    void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentBase d }) CloseDoc(d);
        e.Handled = true;
    }

    void TabItem_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is TabItem { DataContext: DocumentBase { IsPinned: false } d })
        {
            CloseDoc(d);
            e.Handled = true;
        }
    }

    void TabItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TabItem { DataContext: DocumentBase d } item) return;
        Tabs.SelectedItem = d;
        _tabMenu.PlacementTarget = item;
        _tabMenu.IsOpen = true;
        e.Handled = true;
    }

    ContextMenu BuildTabMenu()
    {
        var menu = new ContextMenu();
        MenuItem Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        var close = Add("Close", () => { if (Active is { } d) CloseDoc(d); });
        var closeOthers = Add("Close All But This", () => CloseAll(Active));
        menu.Items.Add(new Separator());
        var save = Add("Save", () => { if (Active is { } d) Save(d); });
        var saveAs = Add("Save As...", () => { if (Active is { } d) SaveAs(d); });
        menu.Items.Add(new Separator());
        var folder = Add("Open Containing Folder", () =>
        {
            if (Active?.FilePath is { } p) Process.Start("explorer.exe", $"/select,\"{p}\"");
        });
        var copyPath = Add("Copy Full File Path", () => { if (Active?.FilePath is { } p) Clipboard.SetText(p); });
        menu.Items.Add(new Separator());
        var asHex = Add("Reopen as Hex", () => { if (Active is { } d) Reopen(d, true); });
        var asText = Add("Reopen as Text", () => { if (Active is { } d) Reopen(d, false); });

        menu.Opened += (_, _) =>
        {
            var d = Active;
            bool file = d is { IsPinned: false };
            close.IsEnabled = closeOthers.IsEnabled = save.IsEnabled = saveAs.IsEnabled = file;
            if (d is GameTab) save.IsEnabled = saveAs.IsEnabled = true;
            folder.IsEnabled = copyPath.IsEnabled = d?.FilePath != null;
            asHex.IsEnabled = d is TextDocumentTab { FilePath: not null };
            asText.IsEnabled = d is HexDocumentTab;
        };
        return menu;
    }

    // ================================================================ menus

    void FileMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        var gh = GitHubShare.Current;
        CommunitySignOutItem.Visibility = Community.Current.SignedIn || gh.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        CommunitySignOutItem.Header = gh.SignedIn ? $"Sign Out of GitHub ({gh.Name!.Replace("_", "__")})"
            : Community.Current.SignedIn ? $"Sign Out of the Community ({Community.Current.Name!.Replace("_", "__")})" : "Sign Out";
        RecentMenu.Items.Clear();
        int n = 1;
        foreach (var path in _settings.RecentFiles)
        {
            var p = path;
            var mi = new MenuItem { Header = $"_{n++}: {p.Replace("_", "__")}" };
            mi.Click += (_, _) =>
            {
                if (File.Exists(p)) OpenFile(p, null);
                else
                {
                    MessageBox.Show(this, $"This file no longer exists:\n{p}", AppName);
                    _settings.RecentFiles.Remove(p);
                    _settings.Save();
                }
            };
            RecentMenu.Items.Add(mi);
        }
        if (RecentMenu.Items.Count == 0) RecentMenu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        else
        {
            RecentMenu.Items.Add(new Separator());
            var clear = new MenuItem { Header = "Empty Recent Files List" };
            clear.Click += (_, _) => { _settings.RecentFiles.Clear(); _settings.Save(); };
            RecentMenu.Items.Add(clear);
        }
    }

    void EncodingMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        var t = Active as TextDocumentTab;
        foreach (var item in EncodingMenu.Items.OfType<MenuItem>())
        {
            item.IsEnabled = t != null;
            var enc = TextEncodings.FromKey((string)item.Tag);
            item.IsChecked = t != null && enc != null && TextEncodings.Name(enc) == TextEncodings.Name(t.Encoding);
        }
    }

    void Encoding_Click(object sender, RoutedEventArgs e)
    {
        if (Active is TextDocumentTab t && sender is MenuItem { Tag: string key } && TextEncodings.FromKey(key) is { } enc)
            t.SetEncoding(enc);
    }

    void LanguageMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        LanguageMenu.Items.Clear();
        var t = Active as TextDocumentTab;

        var normal = new MenuItem { Header = "Normal Text", IsEnabled = t != null, IsChecked = t?.Editor.SyntaxHighlighting == null };
        normal.Click += (_, _) => (Active as TextDocumentTab)?.SetLanguage(null);
        LanguageMenu.Items.Add(normal);
        LanguageMenu.Items.Add(new Separator());

        foreach (var def in HighlightingManager.Instance.HighlightingDefinitions.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            var d = def;
            var mi = new MenuItem { Header = d.Name.Replace("_", "__"), IsEnabled = t != null, IsChecked = t?.Editor.SyntaxHighlighting == d };
            mi.Click += (_, _) => (Active as TextDocumentTab)?.SetLanguage(d);
            LanguageMenu.Items.Add(mi);
        }
    }

    void WindowMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        WindowMenu.Items.Clear();
        int n = 1;
        foreach (var doc in _docs)
        {
            var d = doc;
            var mi = new MenuItem { Header = $"_{n++}: {d.Title.Replace("_", "__")}{(d.IsModified ? " *" : "")}", IsChecked = d == Active };
            mi.Click += (_, _) => Tabs.SelectedItem = d;
            WindowMenu.Items.Add(mi);
        }
    }

    void Eol_Click(object sender, RoutedEventArgs e)
    {
        if (Active is not TextDocumentTab t || sender is not MenuItem { Tag: string tag }) return;
        t.ConvertEol(tag switch { "lf" => "\n", "cr" => "\r", _ => "\r\n" });
    }

    void WordWrapToggle_Click(object sender, RoutedEventArgs e) { _settings.WordWrap = WordWrapToggle.IsChecked == true; ApplySettings(); _settings.Save(); }

    // ================================================================ settings

    SettingsWindow? _settingsWindow;

    public SettingsWindow OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(this, _settings, () => { ApplySettings(); _settings.Save(); });
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        _settingsWindow.Activate();
        return _settingsWindow;
    }

    /// <summary>Makes the window look the way the settings say.</summary>
    public void ApplySettings()
    {
        Theme.Apply(_settings, _docs.Select(d => d.View));
        PlayKeys.Use(_settings);
        Emulator.ShowKeys();
        foreach (var w in _players) w.ShowKeys();
        Root.LayoutTransform = _settings.Scale == 100 ? Transform.Identity : new ScaleTransform(_settings.Scale / 100.0, _settings.Scale / 100.0);
        Shortcuts.Visibility = _settings.ShowToolbar ? Visibility.Visible : Visibility.Collapsed;
        BottomBar.Visibility = _settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        WordWrapToggle.IsChecked = _settings.WordWrap;
        KeepPanelWidths();
        ApplyPanels();
        foreach (var t in _docs.OfType<TextDocumentTab>()) t.ApplySettings(_settings);
        if (_textSize != _settings.TextSize)
        {
            _textSize = _settings.TextSize;
            foreach (var d in _docs.Where(d => d is TextDocumentTab or HexDocumentTab or CodeViewerTab or MemoryFinderTab or DebuggerTab)) d.ZoomReset();
        }
    }

    int _textSize = AppSettings.Current.TextSize;

    void WindowsLookChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_settings.Look == "Windows") Dispatcher.BeginInvoke(ApplySettings);
    }

    // ================================================================ emulator

    GameTab? _runTab; // the game or mod made of blocks; null plays the open ROM

    /// <summary>Plays the block game when the Code tab is showing (or nothing else is open), and otherwise the open ROM with your edits.</summary>
    public bool RunGame()
    {
        if (!_settings.ShowEmulatorPanel)
        {
            _settings.ShowEmulatorPanel = true;
            ApplySettings();
            _settings.Save();
        }
        // From the pages about the running game: the same one again.
        if (_runTab != null && !_docs.Contains(_runTab)) _runTab = null;
        _runTab = Active is GameTab g ? g : Active is MemoryFinderTab or DebuggerTab && _runTab != null ? _runTab : _filesTab.Rom == null ? _gameTab : null;
        return Emulator.RunCurrentGame();
    }

    (byte[] Rom, string Title, string? Path, GameSymbols? Symbols)? GameForEmulator()
    {
        _modPlaying = null;
        if (_runTab is ModTab mod)
        {
            if (BuildMod(mod, "running it") is not { } modded) return null;
            (_modPlaying, _modResult, _modVersion, _modTold) = (mod, modded, mod.Version, modded.Warnings.Count > 0);
            return (modded.Rom, $"{mod.Info.Game} + {mod.Project.Title}", _filesTab.Rom!.FilePath, null);
        }
        if (_runTab != null)
        {
            if (_gameTab.Build() is not { } built) return null;
            (_liveGame, _liveVersion) = (_gameTab.Loads, _gameTab.Version);
            return (built.Rom, _gameTab.Project.Title, null, built.Symbols);
        }
        var rom = _filesTab.Rom;
        if (rom == null) return null;
        if (!PutPending(rom, "running it")) return null;
        return ((byte[])rom.Data.Clone(), rom.GameTitle, rom.FilePath, null);
    }

    void KeepPanelWidths()
    {
        if (RightPanel.IsVisible) _rightWidth = ColRight.Width;
    }

    void ApplyPanels()
    {
        bool right = _settings.ShowEmulatorPanel;
        foreach (var g in _docs.OfType<GameTab>()) g.GameView.ShowPalette(_settings.ShowBlocksPanel);
        ColRight.MinWidth = right ? 220 : 0;
        ColRight.Width = right ? _rightWidth : new GridLength(0);
        RightPanel.Visibility = SplitRight.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
    }

    void ReopenHex_Click(object sender, RoutedEventArgs e)
    {
        if (Active is TextDocumentTab d) Reopen(d, true);
    }

    void ReopenText_Click(object sender, RoutedEventArgs e)
    {
        if (Active is HexDocumentTab d) Reopen(d, false);
    }

    void GoTo()
    {
        switch (Active)
        {
            case CodeViewerTab c:
                c.Viewer.FocusGoTo();
                break;
            case DebuggerTab db:
                db.Debugger.FocusGoTo();
                break;
            case TextDocumentTab t:
            {
                var s = InputDialog.Ask(this, "Go To...", $"Go to line (1 - {t.Editor.Document.LineCount}):", t.CurrentLine.ToString());
                if (int.TryParse(s, out var line)) t.GoToLine(line);
                break;
            }
            case HexDocumentTab h:
            {
                var s = InputDialog.Ask(this, "Go To...", $"Go to offset (hex, e.g. 1A2B or 0x1A2B) - file is 0x{h.Hex.Length:X} bytes:",
                    $"{h.Hex.CaretOffset:X}");
                if (s == null) return;
                s = s.Trim();
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
                if (long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var off)) h.Hex.GoTo(off);
                break;
            }
        }
    }

    void ShowFind(bool replace)
    {
        if (!replace && Active is GameTab g) { g.GameView.StartFind(); return; }
        if (_find == null)
        {
            _find = new FindReplaceWindow(() => Active) { Owner = this };
            _find.Closed += (_, _) => _find = null;
            _find.Show();
        }
        _find.SetMode(replace);
        _find.Seed(Active is TextDocumentTab t ? t.Editor.SelectedText : null);
        _find.Activate();
    }

    HelpWindow? _guide;
    void Guide_Click(object sender, RoutedEventArgs e) => OpenGuide();

    public HelpWindow OpenGuide()
    {
        if (_guide == null)
        {
            _guide = new HelpWindow { Owner = this };
            _guide.Closed += (_, _) => _guide = null;
            _guide.Show();
        }
        _guide.Activate();
        return _guide;
    }

    void Roadmap_Click(object sender, RoutedEventArgs e) => new RoadmapWindow { Owner = this }.ShowDialog();

    void About_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            $"{AppName} {typeof(MainWindow).Assembly.GetName().Version!.ToString(2)}\n\nA Scratch-style game maker, file editor and modding tool for the Nintendo DS.\n\n" +
            $"Build progress: {Roadmap.PercentDone}% (stage {Roadmap.CompletedStages} of {Roadmap.Stages.Count}).\n\n" +
            "Made with AvalonEdit, NAudio, NVorbis and .NET (all MIT license).\n\n" +
            "Not connected to Nintendo or to Scratch. Nintendo DS is a trademark of Nintendo.",
            "About " + AppName, MessageBoxButton.OK, MessageBoxImage.Information);

    void Exit_Click(object sender, RoutedEventArgs e) => Close();

    void ToolBar_Loaded(object sender, RoutedEventArgs e)
    {
        // Hide the overflow arrow and grip so the toolbar looks flat, like Notepad++.
        if (sender is not ToolBar tb) return;
        if (tb.Template.FindName("OverflowGrid", tb) is FrameworkElement overflow) overflow.Visibility = Visibility.Collapsed;
        if (tb.Template.FindName("MainPanelBorder", tb) is FrameworkElement border) border.Margin = new Thickness(0);
    }

    // ================================================================ window

    void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Where(File.Exists)) OpenFile(f, null);
        e.Handled = true;
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var d in _docs.Where(d => d.IsModified).OrderBy(d => d is FilesTab).ToList())
        {
            if (!d.IsModified) continue; // may have been saved along with the ROM
            Tabs.SelectedItem = d;
            var r = MessageBox.Show(this, $"Save {(d is FilesTab ? "changes to" : "file")} \"{d.SavePromptName}\"?", AppName,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !Save(d)))
            {
                e.Cancel = true;
                return;
            }
        }
        EndRecovery();
        _find?.Close();
        _guide?.Close();
        ClosePlayers();
        Emulator.Stop();
        _settings.Save();
    }
}
