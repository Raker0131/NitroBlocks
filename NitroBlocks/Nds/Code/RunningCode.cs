using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

/// <summary>The names from a built block game, behind the user's own ones.</summary>
sealed class SymbolNames(ProgramNames inner, Dictionary<uint, string> functions, Dictionary<uint, string> data) : ICodeNames
{
    public string FunctionName(uint a) => inner.Mine(a) ?? (functions.TryGetValue(a, out var n) ? n : inner.FunctionName(a));
    public string? DataName(uint a) => inner.Mine(a) ?? (data.TryGetValue(a, out var n) ? n : functions.TryGetValue(a, out n) ? n : inner.DataName(a));
    public string? TextAt(uint a) => data.ContainsKey(a) ? null : inner.TextAt(a);
    public bool IsFunction(uint a) => inner.IsFunction(a);
    public string? VariableName(uint f, string name) => inner.VariableName(f, name);
    public string? Note(uint a) => inner.Note(a);
    public bool Arm9 => inner.Arm9;
}

/// <summary>Reads the code of the game that's running, so the debugger can show it with names.</summary>
public sealed class RunningCode(NdsMachine m, GameSymbols? symbols)
{
    readonly NdsRom _rom = new(m.Rom);
    readonly Dictionary<string, Task<CodeAnalysis>> _read = new();
    CodeNotes? _notes;

    public sealed record Found(CodeAnalysis Analysis, CodeFunction Function, ICodeNames Names);

    Task<CodeAnalysis> Read(string key)
    {
        lock (_read)
        {
            if (_read.TryGetValue(key, out var t)) return t;
            var parent = key is "arm9" or "arm7" ? null : Read(key.StartsWith("ov9") ? "arm9" : "arm7");
            return _read[key] = Task.Run(async () =>
            {
                var up = parent != null ? await parent : null;
                return CodeAnalysis.Run(CodeProgram.Load(_rom, key, _ => up!.Program), up, known: key == "arm9" ? symbols?.Functions9.Keys : key == "arm7" ? symbols?.Functions7.Keys : null);
            });
        }
    }

    /// <summary>The notes are read again, so names given in the Code Viewer show up here.</summary>
    public void Reload() => _notes = null;

    ICodeNames Names(CodeAnalysis an)
    {
        _notes ??= symbols != null ? new CodeNotes("", "") : CodeNotes.For(_rom);
        var p = new ProgramNames(an, _notes);
        if (symbols == null) return p;
        return an.Program.Arm9 ? new SymbolNames(p, symbols.Functions9, symbols.Data9) : new SymbolNames(p, symbols.Functions7, symbols.Data7);
    }

    /// <summary>Is the code from the file really what's in memory there now?</summary>
    bool Same(CodeAnalysis an, uint a) => an.Program.SegmentAt(a) != null && an.Program.TryRead16(a & ~1u, out ushort v) && v == m.Peek(a & ~1u, 2, an.Program.Arm9);

    /// <summary>The function around an address, or null when it isn't in the game's file (or something else is loaded there).</summary>
    public async Task<Found?> At(bool arm9, uint a)
    {
        foreach (var key in _rom.Overlays.Where(o => o.Arm9 == arm9 && a >= o.RamAddress && a < o.RamAddress + o.RamSize).Select(o => $"ov{(arm9 ? 9 : 7)}_{o.OverlayId}").Prepend(arm9 ? "arm9" : "arm7"))
        {
            var an = await Read(key);
            if (Same(an, a) && an.FunctionWith(a) is { } f && Same(an, f.Address)) return new(an, f, Names(an));
        }
        return null;
    }

    /// <summary>Names of the main program, once it has been read.</summary>
    public async Task<(CodeAnalysis An, ICodeNames Names)> Main(bool arm9) { var an = await Read(arm9 ? "arm9" : "arm7"); return (an, Names(an)); }
}
