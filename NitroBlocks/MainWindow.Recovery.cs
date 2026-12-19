using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Services;

namespace NitroBlocks;

/// <summary>Keeps a spare copy of games and mods that aren't saved yet, for when the computer or the app stops suddenly.</summary>
public partial class MainWindow
{
    internal static string RecoveryDir = Path.Combine(AppSettings.Dir, "recovery");
    readonly DispatcherTimer _spareTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly Dictionary<GameTab, (string File, int Version)> _spares = new();

    /// <summary>Starts keeping spare copies, and offers the ones that an earlier run left behind.</summary>
    public void StartRecovery()
    {
        _spareTimer.Tick += (_, _) => KeepSpares();
        _spareTimer.Start();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, OfferSpares);
    }

    internal void KeepSpares()
    {
        try
        {
            foreach (var tab in _spares.Keys.Where(t => !t.IsModified || !_docs.Contains(t)).ToList()) Forget(tab);
            foreach (var tab in _docs.OfType<GameTab>().Where(t => t.IsModified && !t.IsChanging))
            {
                if (_spares.TryGetValue(tab, out var was) && was.Version == tab.Version) continue;
                Directory.CreateDirectory(RecoveryDir);
                var file = was.File ?? Path.Combine(RecoveryDir, $"{Environment.ProcessId}_{Guid.NewGuid():N}{tab.Extension}");
                File.WriteAllBytes(file + ".tmp", tab.Project.ToBytes());
                File.Move(file + ".tmp", file, true);
                File.WriteAllText(file + ".txt", tab.FilePath ?? "");
                _spares[tab] = (file, tab.Version);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a spare copy is never worth an error box
    }

    void Forget(GameTab tab)
    {
        if (_spares.Remove(tab, out var s)) DeleteSpare(s.File);
    }

    static void DeleteSpare(string file)
    {
        try { File.Delete(file); File.Delete(file + ".txt"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The window is closing, and everything was saved or given up.</summary>
    void EndRecovery()
    {
        _spareTimer.Stop();
        foreach (var tab in _spares.Keys.ToList()) Forget(tab);
    }

    /// <summary>Copies from runs that aren't there any more.</summary>
    internal static List<string> LeftSpares()
    {
        if (!Directory.Exists(RecoveryDir)) return new();
        bool Runs(string file)
        {
            if (!int.TryParse(Path.GetFileName(file).Split('_')[0], out int id)) return false;
            if (id == Environment.ProcessId) return true;
            try { using var p = Process.GetProcessById(id); return p.ProcessName.StartsWith("NitroBlocks", StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        }
        return Directory.GetFiles(RecoveryDir).Where(f => Path.GetExtension(f) is GameProject.Extension or ModInfo.Extension && !Runs(f)).OrderBy(File.GetLastWriteTime).ToList();
    }

    void OfferSpares()
    {
        List<string> left;
        try { left = LeftSpares(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (left.Count == 0) return;
        var what = left.Select(f => (File: f, Project: Read(f), Path: File.Exists(f + ".txt") ? File.ReadAllText(f + ".txt") : "")).Where(x => x.Project != null).ToList();
        if (what.Count > 0)
        {
            var r = MessageBox.Show(this, "NitroBlocks stopped last time before you saved:\n\n" + string.Join("\n", what.Select(x => $"  • {x.Project!.Title} ({File.GetLastWriteTime(x.File):g})"))
                + "\n\nOpen " + (what.Count == 1 ? "it" : "them") + " again? If you pick No, " + (what.Count == 1 ? "it's" : "they're") + " deleted.", AppName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return; // asks again next time
            if (r == MessageBoxResult.Yes) foreach (var x in what) if (!Recover(x.Project!, x.Path)) return;
            KeepSpares(); // under this run's name, before the old ones go
        }
        foreach (var f in left) DeleteSpare(f);
    }

    static GameProject? Read(string file)
    {
        try { return GameProject.FromBytes(File.ReadAllBytes(file)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Opens a spare copy as a project with changes that aren't saved.</summary>
    internal bool Recover(GameProject p, string path)
    {
        GameTab tab;
        if (p.Mod != null) tab = AddMod(p, path.Length > 0 ? path : null);
        else
        {
            OpenProject(p, null);
            if (_gameTab.Project != p) return false;
            if (path.Length > 0) _gameTab.Load(p, path);
            tab = _gameTab;
        }
        tab.MarkChanged();
        tab.Tell("This is the copy from before NitroBlocks stopped. Save it to keep it.");
        return true;
    }
}
