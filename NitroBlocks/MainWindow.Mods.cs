using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;

namespace NitroBlocks;

/// <summary>Mods: blocks for other games, and patch files.</summary>
public partial class MainWindow
{
    // ================================================================ the mod tab

    void NewMod_Click(object sender, RoutedEventArgs e) => NewMod();

    void ExampleMod_Click(object sender, RoutedEventArgs e) => OpenExampleMod();

    /// <summary>Builds Star Catcher, opens it like any other DS game, and opens a mod for it.</summary>
    public ModTab? OpenExampleMod()
    {
        try
        {
            var (game, mod) = Services.SampleGames.ExampleMod();
            var dir = Path.Combine(Path.GetTempPath(), "NitroBlocks examples");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Star Catcher.nds");
            if (_filesTab.Rom != null && !CloseRom()) return null;
            File.WriteAllBytes(path, game);
            OpenRom(path);
            if (_filesTab.Rom == null) return null;
            var tab = AddMod(mod, null);
            tab.Tell($"This mod changes a finished game, like it would change any other DS game. Press Run: the lives stay at 9, L (the {Services.PlayKeys.Names(_settings, 1, "L")} key) gives 10 stars, and the hero is twice as fast.");
            return tab;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BuildError)
        {
            MessageBox.Show(this, $"Couldn't open the example.\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    /// <summary>A new mod for the open game.</summary>
    public ModTab? NewMod()
    {
        if (!NeedRom("A mod changes a DS game that you have. Open the game now?")) return null;
        var tab = AddMod(ModBuilder.NewProject(_filesTab.Rom!), null);
        tab.Tell("Drag in a block from Mod Events to start. The Memory Finder and the Code Viewer find the addresses: both have \"Make a mod block\" in their menus.");
        return tab;
    }

    bool NeedRom(string question)
    {
        if (_filesTab.Rom != null) return true;
        if (MessageBox.Show(this, question, AppName, MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK) OpenRomDialog();
        return _filesTab.Rom != null;
    }

    ModTab AddMod(GameProject p, string? path)
    {
        var tab = new ModTab(p, path);
        tab.GameView.RunRequested += () => RunGame();
        tab.GameView.BuildRequested += BuildGame;
        tab.GameView.PatchRequested += ExportPatch;
        tab.CodeRequested += (title, code) => AddDocument(TextDocumentTab.FromCode(title, code, _settings));
        tab.Changed += () =>
        {
            if (!IsLiveMod(tab) || tab.Version == _modVersion) return;
            _modTimer.Stop();
            _modTimer.Start();
        };
        AddDocument(tab);
        tab.GameView.ShowPalette(_settings.ShowBlocksPanel);
        return tab;
    }

    /// <summary>Opens a .nbmod file.</summary>
    void OpenMod(string path)
    {
        if (_docs.OfType<ModTab>().FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase)) is { } open) { Tabs.SelectedItem = open; return; }
        var p = GameProject.FromBytes(File.ReadAllBytes(path));
        if (p.Mod == null) throw new InvalidDataException("This file isn't a NitroBlocks mod.");
        var tab = AddMod(p, path);
        if (_filesTab.Rom == null) tab.Tell($"This mod changes {p.Mod.Game}. Open your copy of that game (Ctrl+R) to run it.");
        _settings.AddRecent(path);
        _settings.Save();
    }

    /// <summary>The mod tab to add blocks to: the one that was used last, or a new one.</summary>
    ModTab? ModForBlocks() => _docs.OfType<ModTab>().LastOrDefault(t => _filesTab.Rom is { } rom && ModTab.SumOf(rom) == t.Info.Crc) ?? NewMod();

    /// <summary>Puts new blocks in a mod, from the code viewer or the memory finder.</summary>
    public ModTab? MakeModBlock(params Block[] blocks)
    {
        if (ModForBlocks() is not { } tab) return null;
        Tabs.SelectedItem = tab;
        UpdateLayout();
        tab.AddBlocks(blocks);
        return tab;
    }

    static Block With(string op, params string[] values)
    {
        var b = Block.Create(op);
        for (int i = 0; i < values.Length; i++) b.Inputs[i].Value = values[i];
        return b;
    }

    void ModFromCode(string kind, string program, uint address, bool thumb)
    {
        var label = ModInfo.LabelOf(program);
        var at = $"0x{address | (kind == "modcode" && thumb ? 1u : 0):X8}";
        if (kind == "modcode") MakeModBlock(With("modcode", at, label));
        else MakeModBlock(With("modchange"), kind == "patchskip" ? With("patchskip", at, label) : With("patchreturn", at, "1", label));
    }

    void ModFromMemory(uint address, int size, uint bits) =>
        MakeModBlock(With("modframe"), With("memset", size == 1 ? "Small" : size == 2 ? "Medium" : "Big", $"0x{address:X8}", (size == 4 ? (int)bits : (long)bits).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // ================================================================ building

    /// <summary>Asks about files with changes that aren't in the game yet.</summary>
    bool PutPending(NdsRom rom, string before)
    {
        var pending = _docs.Where(d => d.IsModified && d.Source?.Rom == rom).ToList();
        if (pending.Count == 0) return true;
        var r = MessageBox.Show(this,
            $"{pending.Count} file(s) from this game have changes that aren't in it yet:\n\n" + string.Join("\n", pending.Select(d => "  • " + d.Title)) + $"\n\nPut them into the game before {before}?",
            AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r == MessageBoxResult.No || r == MessageBoxResult.Yes && pending.All(SaveIntoRom);
    }

    ModResult? BuildMod(ModTab tab, string before)
    {
        if (!NeedRom($"This mod changes {tab.Info.Game}. Open your copy of that game now?")) return null;
        Tabs.SelectedItem = tab;
        if (!PutPending(_filesTab.Rom!, before)) return null;
        return tab.BuildMod(_filesTab.Rom!);
    }

    void BuildModdedGame(ModTab tab)
    {
        if (BuildMod(tab, "building it") is not { } built) return;
        var from = _filesTab.Rom!.FilePath;
        var dlg = new SaveFileDialog { Filter = "DS games (*.nds)|*.nds", FileName = SafeName(Path.GetFileNameWithoutExtension(from ?? tab.Info.Game)) + " (modded).nds", Title = "Save the Modded Game" };
        if (from != null) dlg.InitialDirectory = Path.GetDirectoryName(from);
        if (dlg.ShowDialog(this) != true) return;
        if (from != null && string.Equals(Path.GetFullPath(from), Path.GetFullPath(dlg.FileName), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "That's the game the mod is made from. Pick another name, so you keep the original.", AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            File.WriteAllBytes(dlg.FileName, built.Rom);
            tab.Tell($"Saved {Path.GetFileName(dlg.FileName)} ({built.Rom.Length / 1024:N0} KB). To share your mod, use \"Make a patch\" instead: a patch only has your changes in it, not the game.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save the game:\n{dlg.FileName}\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ================================================================ patch files

    void ExportPatch_Click(object sender, RoutedEventArgs e) => ExportPatch();
    void ApplyPatch_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = Patches.Filter, Title = "Pick a Mod Patch" };
        if (dlg.ShowDialog(this) == true) ApplyPatch(dlg.FileName);
    }

    /// <summary>Saves the differences between the game as it was opened and how it is now (with the mod that's showing).</summary>
    async void ExportPatch()
    {
        var tab = Active as ModTab;
        if (tab == null && !NeedRom("A patch has the differences between a DS game and your changed version of it. Open the game now?")) return;
        byte[] now;
        if (tab != null) { if (BuildMod(tab, "making the patch") is not { } built) return; now = built.Rom; }
        else { if (!PutPending(_filesTab.Rom!, "making the patch")) return; now = (byte[])_filesTab.Rom!.Data.Clone(); }
        var rom = _filesTab.Rom!;
        var before = rom.Original;
        if (before.AsSpan().SequenceEqual(now))
        {
            MessageBox.Show(this, "The game is still the same as when you opened it, so there's nothing to put in a patch yet.\n\nChange files or pictures in the Files and Images tabs, or make a mod with blocks (File > New Mod of the Open Game).", "Export Mod Patch", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool ips = Ips.Fits(before, now);
        var dlg = new SaveFileDialog
        {
            Title = "Export Mod Patch", FileName = SafeName(tab?.Project.Title ?? Path.GetFileNameWithoutExtension(rom.FilePath ?? rom.GameTitle) + " mod"),
            Filter = "BPS patch, checks that the game is the right one (*.bps)|*.bps|xdelta patch (*.xdelta)|*.xdelta" + (ips ? "|IPS patch, for old patching programs (*.ips)|*.ips" : ""),
        };
        if (tab?.FilePath != null) dlg.InitialDirectory = Path.GetDirectoryName(tab.FilePath);
        if (dlg.ShowDialog(this) != true) return;
        var kind = Path.GetExtension(dlg.FileName).ToLowerInvariant() switch { ".xdelta" => PatchKind.Xdelta, ".ips" when ips => PatchKind.Ips, _ => PatchKind.Bps };
        try
        {
            Cursor = Cursors.Wait;
            var patch = await Task.Run(() => Patches.Create(kind, before, now, tab?.Project.Title ?? ""));
            File.WriteAllBytes(dlg.FileName, patch);
            var said = $"Saved {Path.GetFileName(dlg.FileName)} ({Math.Max(1, patch.Length / 1024):N0} KB). It only has your changes in it. People use it on their own copy of the same game: {rom.GameTitle} ({rom.GameCode}), {before.Length / 1048576.0:0.#} MB, CRC-32 {ModTab.SumOf(rom):X8}.";
            if (tab != null) tab.Tell(said); else MessageBox.Show(this, said, "Export Mod Patch", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is PatchError or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save the patch.\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Cursor = null; }
    }

    /// <summary>Uses somebody's patch on a game and saves the result as a new file.</summary>
    async void ApplyPatch(string path)
    {
        string game = "";
        byte[]? before = null;
        if (_filesTab.Rom is { } open)
        {
            var r = MessageBox.Show(this, $"Use \"{Path.GetFileName(path)}\" on the game that's open now, {Path.GetFileName(open.FilePath ?? open.GameTitle)}?\n\nPick No to choose another game.", "Apply a Mod Patch", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes) (game, before) = (open.FilePath ?? open.GameTitle + ".nds", open.Original);
        }
        try
        {
            if (before == null)
            {
                var pick = new OpenFileDialog { Filter = "DS games (*.nds;*.srl;*.dsi)|*.nds;*.srl;*.dsi|All files (*.*)|*.*", Title = "Pick the Game for This Patch" };
                if (pick.ShowDialog(this) != true) return;
                game = pick.FileName;
                if (new FileInfo(game).Length > (1L << 30)) throw new PatchError("The file is larger than 1 GB.");
                before = File.ReadAllBytes(game);
            }
            var patch = File.ReadAllBytes(path);
            Cursor = Cursors.Wait;
            byte[] now;
            try { now = await Task.Run(() => Patches.Apply(before, patch)); } finally { Cursor = null; }
            bool onDisk = Path.IsPathRooted(game);
            var dlg = new SaveFileDialog
            {
                Filter = "DS games (*.nds)|*.nds|All files (*.*)|*.*", Title = "Save the Patched Game",
                FileName = SafeName($"{Path.GetFileNameWithoutExtension(game)} ({Path.GetFileNameWithoutExtension(path)})") + ".nds",
            };
            if (onDisk) dlg.InitialDirectory = Path.GetDirectoryName(game);
            if (dlg.ShowDialog(this) != true) return;
            if (onDisk && string.Equals(Path.GetFullPath(game), Path.GetFullPath(dlg.FileName), StringComparison.OrdinalIgnoreCase)) throw new PatchError("That's the game the patch was used on. Pick another name, so you keep the original.");
            File.WriteAllBytes(dlg.FileName, now);
            if (MessageBox.Show(this, $"Saved {Path.GetFileName(dlg.FileName)}.{(Patches.Detect(patch) == PatchKind.Ips ? "\n\nThis kind of patch (IPS) can't check whether the game is the right one, so try it out first." : "")}\n\nOpen it now?", "Apply a Mod Patch", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) OpenRom(dlg.FileName);
        }
        catch (Exception ex) when (ex is PatchError or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't use this patch.\n\n{ex.Message}", AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ================================================================ changing a mod while it runs

    readonly DispatcherTimer _modTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    ModTab? _modPlaying;
    ModResult? _modResult;
    int _modVersion = -1;
    bool _modBusy, _modTold;

    bool IsLiveMod(ModTab tab) => _settings.LiveBlocks && _modPlaying == tab && _modResult != null && Emulator.HasGame && ReferenceEquals(Emulator.Machine?.Rom, _modResult.Rom);

    void StartLiveMods() => _modTimer.Tick += (_, _) => PutModIntoGame();

    async void PutModIntoGame()
    {
        if (_modPlaying is not { } tab || !IsLiveMod(tab) || tab.Version == _modVersion || _filesTab.Rom is not { } rom) { _modTimer.Stop(); return; }
        if (_modBusy || tab.IsChanging) return;
        _modTimer.Stop();
        if (Emulator.Debug is { IsStopped: true }) { Emulator.Tell("Your changes wait, because the debugger stopped this game. Press Run on the mod's page to play the new version."); return; }
        _modBusy = true;
        int version = _modVersion = tab.Version;
        var old = _modResult!;
        var p = tab.Project.Copy();
        try
        {
            var (now, problem) = await Task.Run<(ModResult?, string?)>(() =>
            {
                try { return (ModBuilder.Build(rom, p), null); }
                catch (BuildError ex) { return (null, ex.Message); }
                catch (Exception ex) { return (null, "Something went wrong: " + ex.Message); }
            });
            if (!IsLiveMod(tab)) return;
            if (now == null) { _modTold = true; tab.Tell("The game keeps running the way it was. " + problem); return; }
            if (ModTab.Said(now) is var said && (said != null || _modTold)) tab.Tell(said);
            _modTold = said != null;
            if (old.Block.AsSpan().SequenceEqual(now.Block) && old.Sites.Count == now.Sites.Count && old.Sites.Zip(now.Sites).All(x => x.First.Address == x.Second.Address && x.First.New.AsSpan().SequenceEqual(x.Second.New))) return;
            if (!ModLive.Can(old, now)) { Emulator.Tell("This change needs a new start. Press Run to play the new version."); return; }
            bool good = await Emulator.Between(m => ModLive.Change(m, old, now));
            if (good && _modPlaying == tab && ReferenceEquals(_modResult, old)) _modResult = now with { Rom = old.Rom }; // the emulator still has the first one
            Emulator.Tell(good ? "The running game has your changes." : "Your changes didn't fit into the running game. Press Run to start the new version.");
        }
        finally
        {
            _modBusy = false;
            if (tab.Version != version) { _modTimer.Stop(); _modTimer.Start(); }
        }
    }
}
