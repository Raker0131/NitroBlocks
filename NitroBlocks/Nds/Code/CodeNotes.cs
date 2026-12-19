using System.IO;
using System.Text;
using System.Text.Json;
using NitroBlocks.Services;

namespace NitroBlocks.Nds.Code;

/// <summary>The names and notes the user gives to a game's code. They're kept beside the app's settings, never inside the game.</summary>
public sealed class CodeNotes
{
    public sealed class Data
    {
        public string Made { get; set; } = "NitroBlocks Studio names and notes";
        public string Game { get; set; } = "";
        public string Title { get; set; } = "";
        /// <summary>"arm9:02000800" → name.</summary>
        public SortedDictionary<string, string> Names { get; set; } = new(StringComparer.Ordinal);
        public SortedDictionary<string, string> Notes { get; set; } = new(StringComparer.Ordinal);
        /// <summary>"arm9:02000800:arg0" → name.</summary>
        public SortedDictionary<string, string> Variables { get; set; } = new(StringComparer.Ordinal);
    }

    public Data All { get; private set; } = new();
    public event Action? Changed;
    readonly string? _path;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public CodeNotes(string game, string title, string? path = null)
    {
        All.Game = game;
        All.Title = title;
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try { All = Clean(JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Json)) ?? All; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Keep the damaged file, so nothing the user wrote is lost.
            try { File.Copy(path, path + ".damaged", true); } catch { }
        }
    }

    static Data? Clean(Data? d)
    {
        if (d == null) return null;
        d.Game ??= ""; d.Title ??= "";
        d.Names = new(d.Names ?? new(), StringComparer.Ordinal); d.Notes = new(d.Notes ?? new(), StringComparer.Ordinal); d.Variables = new(d.Variables ?? new(), StringComparer.Ordinal);
        foreach (var l in new[] { d.Names, d.Notes, d.Variables }) foreach (var k in l.Where(x => string.IsNullOrWhiteSpace(x.Value)).Select(x => x.Key).ToList()) l.Remove(k);
        foreach (var l in new[] { d.Names, d.Variables }) foreach (var k in l.Where(x => !IsName(x.Value)).Select(x => x.Key).ToList()) l.Remove(k);
        return d;
    }

    /// <summary>The notes file for a game. Homebrew games often share one code, so the title counts too.</summary>
    public static CodeNotes For(NdsRom rom)
    {
        string game = GameId(rom);
        return new CodeNotes(game, TitleOf(rom), Path.Combine(AppSettings.Dir, "notes", game + ".json"));
    }

    static string TitleOf(NdsRom rom) => rom.Banner?.EnglishTitle.Split('\n')[0].Trim() is { Length: > 0 } t ? t : rom.GameTitle;

    /// <summary>A file name for what's kept about a game.</summary>
    public static string GameId(NdsRom rom)
    {
        string Safe(string s) => new(s.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
        string game = $"{Safe(rom.GameCode)}-{rom.RomVersion}-{Safe(TitleOf(rom))}";
        return game.Length > 80 ? game[..80] : game;
    }

    static string Key(string program, uint address) => $"{program}:{address:X8}";

    public string? Name(string program, uint address) => All.Names.TryGetValue(Key(program, address), out var n) ? n : null;
    public string? Note(string program, uint address) => All.Notes.TryGetValue(Key(program, address), out var n) ? n : null;
    public string? Variable(string program, uint function, string name) => All.Variables.TryGetValue(Key(program, function) + ":" + name, out var n) ? n : null;

    public void SetName(string program, uint address, string? name) => Set(All.Names, Key(program, address), name);
    public void SetNote(string program, uint address, string? note) => Set(All.Notes, Key(program, address), note?.Replace("\r", "").TrimEnd());
    public void SetVariable(string program, uint function, string name, string? to) => Set(All.Variables, Key(program, function) + ":" + name, to);

    void Set(SortedDictionary<string, string> l, string key, string? value)
    {
        value = value?.Trim('\n', ' ');
        if (string.IsNullOrEmpty(value)) { if (!l.Remove(key)) return; }
        else { if (l.TryGetValue(key, out var old) && old == value) return; l[key] = value; }
        Save();
        Changed?.Invoke();
    }

    /// <summary>The address part of a key in <see cref="Data.Names"/> or <see cref="Data.Notes"/>.</summary>
    public static (string Program, uint Address)? Parse(string key)
    {
        var p = key.Split(':');
        return p.Length >= 2 && uint.TryParse(p[1], System.Globalization.NumberStyles.HexNumber, null, out uint a) ? (p[0], a) : null;
    }

    /// <summary>Is it usable as a name in code: letters, digits and _, not starting with a digit?</summary>
    public static bool IsName(string s) => s.Length is > 0 and <= 60 && !char.IsDigit(s[0]) && s.All(c => c == '_' || char.IsLetterOrDigit(c)) && !Words.Contains(s);

    static readonly HashSet<string> Words = new() { "if", "else", "while", "for", "do", "switch", "case", "default", "break", "continue", "return", "goto", "int", "void", "true", "false", "u8", "s8", "u16", "s16", "u32" };

    /// <summary>"my name" → "my_name": what people type is nearly always fine with spaces changed.</summary>
    public static string Tidy(string s)
    {
        var o = new StringBuilder();
        foreach (char c in s.Trim()) o.Append(c == '_' || char.IsLetterOrDigit(c) ? c : '_');
        if (o.Length > 0 && char.IsDigit(o[0])) o.Insert(0, '_');
        return o.ToString();
    }

    void Save()
    {
        if (_path == null || AppSettings.ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Write a new file first, so a crash can't leave half of one.
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(All, Json));
            File.Move(_path + ".new", _path, true);
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
    }

    /// <summary>Why the last change couldn't be saved, if it couldn't.</summary>
    public string? Problem { get; private set; }

    public string Export() => JsonSerializer.Serialize(All, Json);

    /// <summary>Adds someone else's names and notes. The user's own ones stay. Returns how many were added.</summary>
    public (int Added, int Kept, bool OtherGame) Import(string json)
    {
        Data? d;
        try { d = Clean(JsonSerializer.Deserialize<Data>(json, Json)); }
        catch (JsonException ex) { throw new InvalidDataException("This isn't a names and notes file, or it's damaged.\n" + ex.Message); }
        if (d == null || d.Names.Count + d.Notes.Count + d.Variables.Count == 0) throw new InvalidDataException("There are no names or notes in this file.");
        int added = 0, kept = 0;
        void Merge(SortedDictionary<string, string> from, SortedDictionary<string, string> to)
        {
            foreach (var (k, v) in from)
                if (Parse(k) == null) continue;
                else if (to.TryGetValue(k, out var mine)) { if (mine != v) kept++; }
                else { to[k] = v; added++; }
        }
        Merge(d.Names, All.Names); Merge(d.Notes, All.Notes); Merge(d.Variables, All.Variables);
        bool other = d.Game != All.Game;
        Save();
        Changed?.Invoke();
        return (added, kept, other);
    }
}

/// <summary>All the names for one program: the user's first, then the hardware's, then ones made from the address.</summary>
public sealed class ProgramNames(CodeAnalysis an, CodeNotes notes) : ICodeNames
{
    string Key(uint address) => Home(address).Program.Key;

    /// <summary>The program an address belongs to: overlays use the main program's functions and data too.</summary>
    CodeAnalysis Home(uint address)
    {
        for (var a = an; a != null; a = a.Parent) if (a.Program.Owns(address)) return a;
        // Memory that isn't in any file belongs to the main program.
        var top = an;
        while (top.Parent != null) top = top.Parent;
        return top;
    }

    public string KeyOf(uint address) => Key(address);
    public bool Arm9 => an.Program.Arm9;
    public bool IsFunction(uint address) => an.IsFunction(address);
    public string? Mine(uint address) => notes.Name(Key(address), address);
    public string FunctionName(uint address) => Mine(address) ?? an.FunctionAt(address)?.AutoName ?? $"sub_{address:X8}";
    public string? Note(uint address) => notes.Note(Key(address), address);
    public string? VariableName(uint function, string name) => notes.Variable(Key(function), function, name);

    public string? TextAt(uint address)
    {
        if (Mine(address) != null) return null;
        for (var a = an; a != null; a = a.Parent) if (a.Texts.TryGetValue(address, out var t)) return t;
        return null;
    }

    public string? DataName(uint address)
    {
        if (Mine(address) is { } mine) return mine;
        if (HardwareRegisters.Find(address, Arm9) is { } r) return r.Name;
        if (an.IsFunction(address)) return FunctionName(address);
        // Places in memory get a name made from their address.
        if (address is >= 0x02000000 and < 0x02400000 || (Arm9 && address is >= 0x01FF8000 and < 0x02000000) || an.Program.SegmentAt(address) != null) return $"data_{address:X8}";
        return null;
    }
}
