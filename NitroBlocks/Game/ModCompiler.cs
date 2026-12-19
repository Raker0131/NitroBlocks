using System.Globalization;
using System.Text;

namespace NitroBlocks.Game;

/// <summary>What a mod project knows about the game it changes. The game itself is never in the file.</summary>
public sealed class ModInfo
{
    public string Game { get; set; } = "";
    public string Code { get; set; } = "";
    public int Version { get; set; }
    /// <summary>Size and checksum of the unchanged game, to tell other versions apart.</summary>
    public long Size { get; set; }
    public uint Crc { get; set; }
    /// <summary>The programs in the game that blocks can pick: "main program", "overlay 3".</summary>
    public List<string> Programs { get; set; } = new() { "main program" };

    public ModInfo Copy() => (ModInfo)MemberwiseClone();

    public const string Extension = ".nbmod";
    public const string FileFilter = "NitroBlocks mods (*.nbmod)|*.nbmod|All files (*.*)|*.*";

    /// <summary>"overlay 3" → "ov9_3", the way <see cref="Nds.Code.CodeProgram"/> names them.</summary>
    public static string KeyOf(string label) => label switch
    {
        "main program" => "arm9",
        "sound program" => "arm7",
        _ when label.StartsWith("overlay ") => label.EndsWith(" (sound)") ? "ov7_" + label[8..^8] : "ov9_" + label[8..],
        _ => "",
    };
    public static string LabelOf(string key) => key switch { "arm9" => "main program", "arm7" => "sound program", _ when key.StartsWith("ov7_") => $"overlay {key[4..]} (sound)", _ => "overlay " + key[(key.IndexOf('_') + 1)..] };

    public static ModInfo For(Nds.NdsRom rom) => new()
    {
        Game = rom.Banner?.EnglishTitle.Split('\n')[0].Trim() is { Length: > 0 } t ? t : rom.GameTitle,
        Code = rom.GameCode, Version = rom.RomVersion, Size = rom.Original.Length, Crc = Nds.Crc32.Compute(rom.Original),
        Programs = Nds.Code.CodeProgram.List(rom).Select(e => LabelOf(e.Key)).ToList(),
    };
}

/// <summary>A place in the game's own code where blocks run.</summary>
public sealed record ModHook(string Program, uint Address, List<string> Functions);
/// <summary>Bytes of the game that are simply different.</summary>
public sealed record ModChange(string Program, uint Address, string Op, long Value, string Size);

/// <summary>Turns a mod's blocks into Nitro code, and lists the places in the game that have to change.</summary>
public sealed class ModCompiler
{
    readonly GameProject _p;
    readonly Sprite _s;
    readonly StringBuilder _o = new();
    CustomBlock? _custom;
    bool _inCode;
    int _loop;

    public List<string> Warnings { get; } = new();
    public List<ModHook> Hooks { get; } = new();
    public List<ModChange> Changes { get; } = new();
    /// <summary>Some blocks run every frame.</summary>
    public bool EveryFrame { get; private set; }
    public bool UsesXY { get; private set; }

    public ModCompiler(GameProject p) { _p = p; _s = p.Stage; }

    void Warn(string t) { if (!Warnings.Contains(t)) Warnings.Add(t); }
    static string Id(string name) => new(BlockCompiler.Plain(name).Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_').Take(20).ToArray());
    string VarId(int i) => $"v{i + 1}_{Id(_p.Variables[i].Name)}";
    string BlockId(CustomBlock c) => $"b{_s.Blocks.IndexOf(c) + 1}_{Id(c.Name)}";
    static string Label(Block b) => string.Join(" ", b.Def.Parts.Select((x, i) => x is string w ? w : b.Inputs[b.Def.Parts.Take(i).Count(y => y is Slot)].Value));

    public string Compile()
    {
        _o.Append($"// {BlockCompiler.Plain(_p.Title)} - a mod for {BlockCompiler.Plain(_p.Mod?.Game ?? "a game")}, made from blocks by NitroBlocks Studio\n// r is where the game's registers were kept: r[0] is r0.\n\n");
        for (int i = 0; i < _p.Variables.Count; i++) _o.Append($"int {VarId(i)};\n");
        _o.Append('\n');
        var frame = new StringBuilder();
        var first = new StringBuilder();
        int n = 0;
        foreach (var script in _s.Scripts)
        {
            var hat = script.Blocks.FirstOrDefault();
            if (hat == null || hat.Def.Shape != BlockShape.Hat) continue;
            _loop = 0;
            _custom = null;
            _inCode = hat.Op is "modcode" or "define";
            if (hat.Op == "define")
            {
                _custom = _s.Blocks.FirstOrDefault(c => c.Name == hat.Name);
                if (_custom == null) continue;
                _o.Append($"// my block: {BlockCompiler.Plain(_custom.Name)}\n");
                Function(BlockId(_custom), string.Concat(_custom.Inputs.Select((x, i) => $", int a{i + 1}_{Id(x.Name)}")), script);
                continue;
            }
            if (hat.Op == "modchange") { Static(script.Blocks.Skip(1)); continue; }
            var fn = $"s{++n}_{hat.Op}";
            _o.Append($"// {BlockCompiler.Plain(Label(hat))}\n");
            Function(fn, "", script);
            if (hat.Op == "modcode")
            {
                if (Place(hat, 0, 1) is not { } at) continue;
                var old = Hooks.FirstOrDefault(h => h.Program == at.Program && (h.Address & ~1u) == (at.Address & ~1u));
                if (old != null) old.Functions.Add(fn); else Hooks.Add(new(at.Program, at.Address, new() { fn }));
                continue;
            }
            EveryFrame = true;
            if (hat.Op == "modstart") first.Append($"        {fn}(r);\n");
            else if (hat.Op == "modkey") { NoteKey(hat.Inputs[0].Value); frame.Append($"    if (keyhit({Menu(hat, 0)})) {fn}(r);\n"); }
            else frame.Append($"    {fn}(r);\n");
        }
        foreach (var c in _s.Blocks.Where(c => _s.Scripts.All(x => x.Blocks.FirstOrDefault() is not { Op: "define" } d || d.Name != c.Name)))
            _o.Append($"int {BlockId(c)}(int r{string.Concat(c.Inputs.Select((x, i) => $", int a{i + 1}_{Id(x.Name)}"))}) {{ return 0; }}\n\n");
        _o.Append($"// ---------------- 60 times a second\nvoid modframe()\n{{\n    int r = &noregs;\n    framekeys();\n    if (!started)\n    {{\n        started = 1;\n{first}    }}\n{frame}}}\n\n");
        for (int i = 0; i < Hooks.Count; i++)
        {
            _o.Append($"// the game's code at {Hooks[i].Address:X8}\nint modhook{i}(int r)\n{{\n    int leave = 0;\n");
            foreach (var f in Hooks[i].Functions) _o.Append($"    if ({f}(r)) leave = 1;\n");
            _o.Append("    return leave;\n}\n\n");
        }
        if (Hooks.Count == 0 && !EveryFrame && Changes.Count == 0) Warn("This mod doesn't do anything yet. Start with a block like \"every frame\" or \"when making the modded game\".");
        return _o.ToString();
    }

    /// <summary>Every function gives 1 when the game's function has to stop here.</summary>
    void Function(string name, string more, Script script)
    {
        _o.Append($"int {name}(int r{more})\n{{\n");
        foreach (var b in script.Blocks.Skip(1))
            foreach (var line in Statement(b).TrimEnd('\n').Split('\n')) _o.Append("    ").Append(line).Append('\n');
        _o.Append("    return 0;\n}\n\n");
    }

    // ================================================================ places in the game

    long? Constant(BlockInput i)
    {
        if (i.Block != null) return null;
        return TryNumber(i.Value, out var v) ? v : null;
    }

    (string Program, uint Address)? Place(Block b, int address, int program)
    {
        var said = Label(b);
        if (Constant(b.Inputs[address]) is not { } a) { Warn($"\"{said}\": the address has to be a fixed number like 0x02012340."); return null; }
        var key = ModInfo.KeyOf(b.Inputs[program].Value);
        if (key.Length == 0) { Warn($"\"{said}\": pick the program the address is in."); return null; }
        if (a is < 0x01000000 or >= 0x08000000) { Warn($"\"{said}\" needs the address of a place in the game's code. Find one in the Code Viewer (right-click a line, then Make a mod block)."); return null; }
        return (key, (uint)a);
    }

    void Static(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.Op is not ("patchput" or "patchskip" or "patchreturn")) { Warn($"\"{Label(b)}\" can't go under \"when making the modded game\". Only the blocks that change the game's code can."); continue; }
            int at = b.Op == "patchput" ? 2 : 0;
            long value = 0;
            if (b.Op != "patchskip")
            {
                int v = b.Op == "patchput" ? 0 : 1;
                if (Constant(b.Inputs[v]) is not { } c) { Warn($"\"{Label(b)}\": the number has to be typed in, because this happens before the game runs."); continue; }
                value = c;
            }
            if (Place(b, at, at + (b.Op == "patchreturn" ? 2 : 1)) is { } p) Changes.Add(new(p.Program, p.Address, b.Op, value, b.Op == "patchput" ? b.Inputs[1].Value : ""));
        }
    }

    // ================================================================ blocks

    string Statement(Block b)
    {
        switch (b.Op)
        {
            case "call":
            {
                if (_s.Blocks.FirstOrDefault(x => x.Name == b.Name) is not { } c) { Warn($"The custom block \"{b.Name}\" doesn't exist any more."); return ";"; }
                // Blocks that use themselves can't go on forever.
                return $"if (deep < 24)\n{{\n    deep += 1;\n    {BlockId(c)}(r{string.Concat(c.Inputs.Select((x, i) => ", " + (x.IsBool ? Bool(b.Inputs[i]) : Num(b.Inputs[i]))))});\n    deep -= 1;\n}}";
            }
            case "patchput" or "patchskip" or "patchreturn": Warn($"\"{Label(b)}\" only works under \"when making the modded game\"."); return ";";
            case "leave":
                NeedsCode(b);
                if (_custom != null) { Warn($"\"{Label(b)}\" has to be directly under \"when the game runs the code at\", not inside a custom block."); return ";"; }
                if (!_inCode) return ";";
                break;
            case "regset": NeedsCode(b); break;
            case "callgame": NeedsCall(b); break;
            case "memset" or "memchange":
            {
                int size = 0;
                var put = b.Inputs[size].Value is var kind && kind.StartsWith("Small") ? "put8" : kind.StartsWith("Medium") ? "put16" : "put32";
                var at = Num(b.Inputs[1]);
                if (b.Op == "memset") return $"{put}({at}, {Num(b.Inputs[2])});";
                var t = "t" + ++_loop;
                return $"{{\n    int {t} = {at};\n    {put}({t}, {Get(b.Inputs[size].Value)}({t}) + {Num(b.Inputs[2])});\n}}";
            }
        }
        return Fill(b);
    }

    static string Get(string size) => size switch { "Small" => "get8", "Medium" => "get16", "Small (- or +)" => "get8s", "Medium (- or +)" => "get16s", _ => "get32" };

    void NeedsCode(Block b) { if (!_inCode) Warn($"\"{Label(b)}\" only works under \"when the game runs the code at\"."); }
    void NeedsCall(Block b) { if (!_inCode) Warn($"\"{Label(b)}\" can stop the game when it's under \"every frame\", because the game may be in the middle of something. It's safe under \"when the game runs the code at\"."); }
    void NoteKey(string key) { if (key is "X" or "Y") UsesXY = true; }

    string Inside(Block b, int n)
    {
        var s = new StringBuilder();
        foreach (var c in b.Inside[n])
            foreach (var line in Statement(c).TrimEnd('\n').Split('\n')) s.Append("    ").Append(line).Append('\n');
        return s.ToString();
    }

    string Fill(Block b)
    {
        if (b.Op == "key") NoteKey(b.Inputs[0].Value);
        if (!BlockDefs.ModCode.TryGetValue(b.Op, out var code)) { Warn($"\"{Label(b)}\" doesn't work in mods."); return b.Def.Shape is BlockShape.Reporter or BlockShape.Bool ? "0" : ";"; }
        string? counter = null;
        return System.Text.RegularExpressions.Regex.Replace(code, @"\{([SV]?)(\d?)\}", m =>
        {
            int i = m.Groups[2].Length > 0 ? m.Groups[2].Value[0] - '0' : 0;
            return m.Groups[1].Value switch
            {
                "S" => Inside(b, i),
                "V" => counter ??= "i" + ++_loop,
                _ => b.Def.Slots[i].Kind switch { SlotKind.Bool => Bool(b.Inputs[i]), SlotKind.Menu => Menu(b, i), _ => Num(b.Inputs[i]) },
            };
        });
    }

    string Menu(Block b, int i)
    {
        var slot = b.Def.Slots[i];
        var v = b.Inputs[i].Value;
        if (slot.Menu == "variable") return Var(v);
        return BlockDefs.Menus.TryGetValue(slot.Menu, out var f) && f.FirstOrDefault(x => x.Label == v) is { Code: { } c } ? c : "0";
    }

    string Var(string name)
    {
        int i = _p.Variables.FindIndex(v => v.Name == name);
        if (i >= 0) return VarId(i);
        Warn(name.Length == 0 ? "A block needs a variable. Make one in the Variables blocks." : $"The variable \"{name}\" doesn't exist any more.");
        return "nowhere";
    }

    /// <summary>Numbers in mods: 100, -5, 0x1F. Whole ones only.</summary>
    public static bool TryNumber(string s, out long v)
    {
        s = s.Trim();
        v = 0;
        if (s.Length == 0) return true;
        bool minus = s.StartsWith('-');
        var d = minus ? s[1..] : s;
        if (d.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { if (!uint.TryParse(d[2..], NumberStyles.HexNumber, null, out var h)) return false; v = minus ? -(long)h : h; return true; }
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || double.IsNaN(f) || f is < int.MinValue or > uint.MaxValue) return false;
        v = (long)Math.Round(f);
        return true;
    }

    string Num(BlockInput i)
    {
        if (i.Block != null) return Reporter(i.Block);
        if (!TryNumber(i.Value, out var v)) { Warn($"\"{i.Value}\" isn't a number, so it counts as 0."); return "0"; }
        if (i.Value.Contains('.') && double.TryParse(i.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f != Math.Floor(f)) Warn($"Mods use whole numbers, so {i.Value.Trim()} counts as {v}.");
        return i.Value.TrimStart().StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? $"0x{(uint)v:X}" : v < 0 ? $"(0 - {-v})" : v.ToString(CultureInfo.InvariantCulture);
    }

    string Bool(BlockInput i) => i.Block == null ? "0" : i.Block.Def.Shape == BlockShape.Bool ? Reporter(i.Block) : $"({Reporter(i.Block)} != 0)";

    string Reporter(Block b)
    {
        switch (b.Op)
        {
            case "var": return Var(b.Name ?? "");
            case "arg" or "argbool":
            {
                int i = _custom?.Inputs.FindIndex(x => x.Name == b.Name) ?? -1;
                if (i < 0) { Warn($"\"{b.Name}\" only has a value inside its own custom block."); return "0"; }
                return $"a{i + 1}_{Id(_custom!.Inputs[i].Name)}";
            }
            case "memget": return $"{Get(b.Inputs[0].Value)}({Num(b.Inputs[1])})";
            case "regget": NeedsCode(b); break;
            case "callgameget": NeedsCall(b); break;
        }
        return Fill(b);
    }
}
