using System.IO;
using System.Security.Cryptography;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>A folder on the PC that's the memory card of the emulator. A game sees a real card with the folder's files on it,
/// and what the game saves, changes or deletes there happens in the folder too. Nothing outside of it is ever touched.</summary>
public sealed class CardFolder
{
    const long Blocks = 8L * 1024 * 1024; // 4 GB
    const long Most = 512L * 1024 * 1024;

    /// <summary>The folder for a player's DS, which is made when it isn't there yet.</summary>
    public static string For(int player)
    {
        var d = Path.Combine(AppSettings.Dir, player <= 1 ? "Memory card" : $"Memory card of player {player}");
        Directory.CreateDirectory(d);
        return d;
    }

    readonly string _root;
    readonly Dictionary<string, (bool Folder, byte[] Hash)> _known = new(StringComparer.OrdinalIgnoreCase);
    int _writes, _seen, _calm;
    public MemoryCard Card { get; } = new(Blocks);
    /// <summary>Something that went wrong the last time, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Where the running game is on the card, for games that load 3D models from their own file. The game hears it from the menu, like on a real DSi.</summary>
    public const string GamePath = "NitroBlocks game.nds";

    /// <summary>folder null: a card with nothing but the game on it.</summary>
    public CardFolder(string? folder, byte[]? game = null)
    {
        _root = folder == null ? "" : Path.GetFullPath(folder);
        long size = folder == null ? 0 : new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        if (size > Most) throw new IOException($"There's more than {Most >> 20} MB in the memory card folder. Take something out.");
        var disk = FatDisk.Format(Card, true);
        if (game != null && HasModels(game)) disk.Extra = (GamePath, game);
        disk.Fill(folder == null ? null : _root);
        foreach (var e in FatDisk.Read(Card, new())) _known[e.Path] = (e.Folder, SHA1.HashData(e.Data));
        _writes = _seen = Card.Writes;
    }

    /// <summary>After every picture, on the game's thread: when the game is done writing, the folder gets what's new.</summary>
    public void Frame()
    {
        if (Card.Writes == _writes) return;
        if (Card.Writes != _seen) { _seen = Card.Writes; _calm = 0; return; }
        if (++_calm >= 40) Save();
    }

    /// <summary>Puts what the game changed into the folder.</summary>
    public void Save()
    {
        if (Card.Writes == _writes || _root.Length == 0) return;
        _writes = _seen = Card.Writes;
        var problems = new List<string>();
        List<CardEntry> now;
        try { now = FatDisk.Read(Card, problems); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or IndexOutOfRangeException or ArgumentException) { Problem = "The game left the memory card damaged, so the folder stays how it was."; return; }
        if (problems.Count > 0) { Problem = "The game left the memory card damaged (" + problems[0] + "), so the folder stays how it was."; return; }
        Problem = null;
        try
        {
            foreach (var e in now.Where(e => e.Folder).OrderBy(e => e.Path.Length))
            {
                if (Place(e.Path) is not { } at) continue;
                if (!_known.ContainsKey(e.Path)) Directory.CreateDirectory(at);
                _known[e.Path] = (true, Array.Empty<byte>());
            }
            foreach (var e in now.Where(e => !e.Folder && !e.Path.Equals(GamePath, StringComparison.OrdinalIgnoreCase)))
            {
                var hash = SHA1.HashData(e.Data);
                if (_known.TryGetValue(e.Path, out var k) && !k.Folder && k.Hash.AsSpan().SequenceEqual(hash)) continue;
                if (Place(e.Path) is not { } at) continue;
                var temp = at + ".new";
                File.WriteAllBytes(temp, e.Data);
                File.Move(temp, at, true);
                _known[e.Path] = (false, hash);
            }
            // Only what was on the card before can have been deleted by the game. Things that were put into the folder meanwhile stay.
            var there = now.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, k) in _known.Where(k => !there.Contains(k.Key)).OrderByDescending(k => k.Key.Length).ToList())
            {
                _known.Remove(path);
                if (Place(path) is not { } at) continue;
                if (k.Folder) { if (Directory.Exists(at) && !Directory.EnumerateFileSystemEntries(at).Any()) Directory.Delete(at); }
                else if (File.Exists(at) && SHA1.HashData(File.ReadAllBytes(at)).AsSpan().SequenceEqual(k.Hash)) File.Delete(at);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = "Couldn't write into the memory card folder: " + ex.Message; }
    }

    /// <summary>Where something on the card is in the folder, or null for names that Windows can't have or that lead somewhere else.</summary>
    string? Place(string path)
    {
        var parts = path.Split('/');
        string[] reserved = { "CON", "PRN", "AUX", "NUL" };
        foreach (var p in parts)
        {
            if (p.Length == 0 || p.Trim('.', ' ').Length == 0 || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.EndsWith('.') || p.EndsWith(' ')) return null;
            var plain = p.Split('.')[0].ToUpperInvariant();
            if (reserved.Contains(plain) || plain.Length == 4 && (plain.StartsWith("COM") || plain.StartsWith("LPT")) && char.IsDigit(plain[3])) return null;
        }
        var at = Path.GetFullPath(Path.Combine(_root, Path.Combine(parts)));
        return at.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? at : null;
    }

    /// <summary>The game keeps 3D models at the end of its file (see enginestream.nc).</summary>
    public static bool HasModels(byte[] rom) => rom.Length >= 1024 && rom.AsSpan(rom.Length - 512, 8).SequenceEqual("NBSTREAM"u8);

    /// <summary>Games that can use a memory card have room for a flashcard's driver, or are made for a DSi.</summary>
    public static bool Wants(byte[] rom)
    {
        if (NdsMachine.WantsDsi(rom)) return true;
        ReadOnlySpan<byte> mark = new byte[] { 0xED, 0xA5, 0x8D, 0xBF, 0x20, 0x43, 0x68, 0x69, 0x73, 0x68, 0x6D, 0 };
        return rom.AsSpan().IndexOf(mark) >= 0;
    }
}
