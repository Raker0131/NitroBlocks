using System.Globalization;
using System.Text;

namespace NitroBlocks.Game;

/// <summary>A script and the function made from it.</summary>
public sealed record CompiledScript(Script Script, int Sprite, string Function, List<int> Lines)
{
    /// <summary>Every block of the script (also those inside others) and the lines of code made from it.</summary>
    public List<(Block Block, int From, int To)> Spots { get; } = new();
}

/// <summary>Turns a project's blocks into Nitro code (readable, and compiled next to the engine).</summary>
public sealed class BlockCompiler
{
    readonly GameProject _p;
    readonly StringBuilder _o = new();
    readonly List<string> _fire = new();
    Sprite _sprite = null!;
    CustomBlock? _custom;
    int _loop;

    public List<string> Warnings { get; } = new();
    public HashSet<int> SoundsUsed { get; } = new();
    /// <summary>The game has 3D blocks, so it needs the 3D engine.</summary>
    public bool Uses3D { get; private set; }
    /// <summary>The game draws with the pen.</summary>
    public bool UsesPen { get; private set; }
    /// <summary>Some block is about playing with other DSes.</summary>
    public bool UsesNet { get; private set; }
    /// <summary>Blocks that save games or work with files.</summary>
    public bool UsesFiles { get; private set; }
    public bool UsesInfo { get; private set; }
    public bool UsesKeyboard { get; private set; }
    /// <summary>The game has worlds: each loads its own costumes, and games with them restart when they're changed.</summary>
    public bool UsesWorlds { get; private set; }
    /// <summary>Something that the ARM9 has to ask the ARM7 for.</summary>
    public bool UsesChips => UsesFiles || UsesInfo || UsesMic;
    /// <summary>A picture file or the music's album cover is shown.</summary>
    public bool UsesPictures { get; private set; }
    public bool UsesArt { get; private set; }
    public bool UsesMic { get; private set; }
    public bool UsesRecordings { get; private set; }
    /// <summary>Blocks that play .mp3 files from the memory card.</summary>
    public bool UsesMusic { get; private set; }
    /// <summary>Blocks that load 3D models from the game's file; those models stay out of the game's memory.</summary>
    public bool UsesStream { get; private set; }
    public List<string> StreamedModels { get; } = new();
    /// <summary>Sections that blocks load: backdrops, sounds and models in them stay in the game's file. In this order in the game.</summary>
    public List<string> SectionsUsed { get; } = new();
    readonly StringBuilder _watch = new();
    readonly List<string> _edges = new();
    public List<string> ModelsUsed { get; } = new();
    /// <summary>Costumes wrapped around models.</summary>
    public List<Costume> SkinsUsed { get; } = new();
    /// <summary>Animations of 3D characters that blocks play: the model's name and the animation's.</summary>
    public List<(string Model, string Anim)> AnimsUsed { get; } = new();

    /// <summary>Every script that runs: the function it became and the line where each of its blocks starts (the hat isn't one).</summary>
    public List<CompiledScript> Scripts { get; } = new();
    readonly List<(List<int> Lines, int At)> _lines = new();
    // Each block gets a mark before and after its code, to know its lines. They're taken out again at the end.
    CompiledScript? _marking;
    readonly List<(CompiledScript Script, Block Block)> _marks = new();

    public BlockCompiler(GameProject p) => _p = p;

    void Warn(string text) { text = $"{_sprite.Name}: {text}"; if (!Warnings.Contains(text)) Warnings.Add(text); }

    static string Id(string name)
    {
        var s = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_').ToArray());
        return s.Length > 24 ? s[..24] : s;
    }

    internal string VarId(int i) => $"v{i + 1}_{Id(_p.Variables[i].Name)}";
    internal string ListId(int i) => $"l{i + 1}_{Id(_p.Lists[i])}";
    string BlockId(Sprite s, CustomBlock c) => $"b{_p.Sprites.IndexOf(s)}_{s.Blocks.IndexOf(c) + 1}_{Id(c.Name)}";
    static string Quote(string s) => "\"" + Plain(s).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";

    /// <summary>The DS font has the plain English letters: é becomes e, curly quotes become straight.</summary>
    public static string Plain(string s)
    {
        var b = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            b.Append(c switch
            {
                '\r' => "", '\n' or '\t' => " ", '‘' or '’' => "'", '“' or '”' => "\"", '–' or '—' => "-", '…' => "...", '×' => "x",
                >= ' ' and <= '~' => c.ToString(), _ => "?",
            });
        }
        return b.ToString();
    }

    public static string Number(double v)
    {
        var s = Math.Round(v, 5).ToString("0.0####", CultureInfo.InvariantCulture);
        return s == "-0.0" ? "0.0" : s;
    }

    // ================================================================ the whole program

    /// <summary>The shown reporters that can be: their block exists and their sprite too.</summary>
    List<(Watch W, Block Block, int Sprite)> Watched() => _p.Mod != null ? new() : _p.Watches
        .Where(w => BlockDefs.Find(w.Op) is { } d && BlockDefs.Watchable(d))
        .Select(w => (w, w.MakeBlock(), w.Sprite == null ? 0 : _p.Sprites.FindIndex(x => x.Name == w.Sprite)))
        .Where(x => x.Item3 >= 0 && !(x.w.Sprite != null && x.Item3 == 0)).ToList();

    public string Compile()
    {
        _o.Clear();
        _o.Append($"// {Plain(_p.Title)} - made from blocks by NitroBlocks Studio\n// 1.5 is a fixed-point number; yield() lets the other scripts and the screen have a turn.\n\n");
        for (int i = 0; i < _p.Variables.Count; i++) _o.Append($"int {VarId(i)};\nint show_{VarId(i)};\n");
        for (int i = 0; i < _p.Lists.Count; i++) _o.Append($"int {ListId(i)}[201];\n");
        for (int s = 0; s < _p.Sprites.Count; s++)
            for (int i = 0; i < _p.Sprites[s].Variables.Count; i++) _o.Append($"int show_s{s}_{i + 1};\n");
        _o.Append('\n');
        // Every block, and the ones whose values are shown on the screen.
        var Used = _p.Sprites.SelectMany(s => s.AllBlocks()).Concat(Watched().Select(w => w.Block)).ToList();
        UsesPen = Used.Any(b => b.Def.Category == BlockDefs.Pen);
        UsesNet = Used.Any(b => b.Def.Category == BlockDefs.Multiplayer);
        UsesFiles = Used.Any(b => b.Def.Category is BlockDefs.Saves or BlockDefs.Files || b.Op is "recsave" or "recload" or "savetaught" or "loadtaught");
        UsesMic = Used.Any(b => b.Def.Category == BlockDefs.Mic || b.Op == "onabove" && b.Inputs[0].Value == "loudness"); 
        UsesArt = Used.Any(b => b.Op == "musicshowart");
        UsesPictures = Used.Any(b => b.Op is "musicshowart" or "picshow" or "pichide");
        UsesRecordings = Used.Any(b => b.Op.StartsWith("rec") && b.Def.Category == BlockDefs.Mic);
        UsesInfo = Used.Any(b => b.Def.Category == BlockDefs.Console);
        UsesWorlds = _p.Worlds.Count > 0;
        UsesKeyboard = Used.Any(b => b.Op is "ask" or "answer");
        UsesMusic = Used.Any(b => b.Op.StartsWith("music"));
        foreach (var b in Used.Where(b => b.Op is "ramload" or "ramloadsize" or "ramfree" or "ramin"))
            if (b.Inputs.Count > 0 && _p.FindModel(b.Inputs[0].Value) != null && !StreamedModels.Contains(b.Inputs[0].Value)) StreamedModels.Add(b.Inputs[0].Value);
        foreach (var b in Used.Where(b => b.Def.Category == BlockDefs.Sections))
            if (b.Inputs.Count > 0 && _p.Sections.Contains(b.Inputs[0].Value) && !SectionsUsed.Contains(b.Inputs[0].Value)) SectionsUsed.Add(b.Inputs[0].Value);
        UsesStream = Used.Any(b => b.Op.StartsWith("ram") && b.Def.Category == BlockDefs.ThreeD || b.Def.Category == BlockDefs.Sections);
        if (UsesStream) UsesFiles = true;

        foreach (var s in _p.Sprites)
        {
            _sprite = s;
            int index = _p.Sprites.IndexOf(s), n = 0;
            _o.Append($"// ---------------- {Plain(s.Name)}\n\n");
            foreach (var script in s.Scripts)
            {
                var hat = script.Blocks.FirstOrDefault();
                if (hat == null || hat.Def.Shape != BlockShape.Hat) continue; // loose blocks don't run
                _loop = 0;
                _custom = null;
                if (hat.Op == "define")
                {
                    _custom = s.Blocks.FirstOrDefault(c => c.Name == hat.Name);
                    if (_custom == null) continue;
                    _o.Append($"// my block: {Plain(_custom.Name)}\nvoid {BlockId(s, _custom)}({string.Join(", ", _custom.Inputs.Select((x, i) => $"int a{i + 1}_{Id(x.Name)}"))})\n{{\n    stackcheck();\n");
                    Body(script, index, BlockId(s, _custom));
                    _o.Append("}\n\n");
                    continue;
                }
                var fn = $"s{index}_{++n}_{hat.Op}";
                var label = string.Join(" ", hat.Def.Parts.Select((_, i) => PartText(hat, i)));
                _o.Append($"// {Plain(label)}\nvoid {fn}()\n{{\n");
                Body(script, index, fn);
                _o.Append("}\n\n");
                if (hat.Op == "onabove")
                {
                    var edge = "edge_" + fn;
                    _edges.Add(edge);
                    _watch.Append($"    me = orig[{index}];\n    if ({Menu(hat, 0)} > {Num(hat.Inputs[1])})\n    {{\n        if (!{edge}) {{ {edge} = 1; startfor({index}, &{fn}, 0); }}\n    }}\n    else {edge} = 0;\n");
                    continue;
                }
                var ev = hat.Def.Event.Split(',');
                var arg = ev[1].Trim();
                if (arg == "{0}") arg = Menu(hat, 0);
                _fire.Add($"if (event == {ev[0]} && arg == {arg}) startfor({index}, &{fn}, obj);");
            }
            // Custom blocks used but never given a definition script.
            foreach (var c in s.Blocks.Where(c => s.Scripts.All(x => x.Blocks.FirstOrDefault() is not { Op: "define" } d || d.Name != c.Name)))
                _o.Append($"void {BlockId(s, c)}({string.Join(", ", c.Inputs.Select((x, i) => $"int a{i + 1}_{Id(x.Name)}"))}) {{ }}\n\n");
        }

        // Where a sprite starts: when the game starts, and each time its world starts.
        _o.Append("// ---------------- where the sprites start\n\nvoid place(int i)\n{\n    int o = orig[i];\n");
        for (int i = 1; i < _p.Sprites.Count; i++)
        {
            var s = _p.Sprites[i];
            _o.Append($"    if (i == {i})\n    {{\n        o[OX] = {Number(s.X)};\n        o[OY] = {Number(s.Y)};\n        o[ODIR] = wrapdir({Number(s.Direction)});\n        o[OSIZE] = {Number(Math.Clamp(s.Size, 5, 800))};\n" +
                      $"        o[OROT] = {s.Rotation};\n        o[OSCREEN] = {s.Screen};\n        o[OSHOW] = {(s.Visible ? 1 : 0)};\n    }}\n");
        }
        _o.Append("}\n\n");
        _o.Append("// ---------------- starting the game\n\nvoid fire(int event, int arg, int obj)\n{\n");
        foreach (var f in _fire) _o.Append("    ").Append(f).Append('\n');
        _o.Append($"}}\n\nvoid watch()\n{{\n{_watch}}}\n\nvoid setup()\n{{\n    int o;\n");
        foreach (var e in _edges) _o.Append($"    {e} = 0;\n");
        for (int i = 0; i < _p.Variables.Count; i++) _o.Append($"    {VarId(i)} = 0;\n    show_{VarId(i)} = {(_p.Variables[i].Show ? 1 : 0)};\n");
        for (int i = 0; i < _p.Lists.Count; i++) _o.Append($"    {ListId(i)}[0] = 0;\n");
        for (int i = 0; i < _p.Sprites.Count; i++)
        {
            var s = _p.Sprites[i];
            _o.Append($"    o = newobj({i});\n    orig[{i}] = o;\n    place({i});\n");
            for (int k = 0; k < s.Variables.Count; k++) _o.Append($"    show_s{i}_{k + 1} = {(s.Variables[k].Show ? 1 : 0)};\n");
        }
        _o.Append($"    backnew[0] = {Math.Clamp(_p.TopBackdrop, -1, _p.Backdrops.Count - 1)};\n    backnew[1] = {Math.Clamp(_p.BottomBackdrop, -1, _p.Backdrops.Count - 1)};\n}}\n\nvoid monitors()\n{{\n    int keep = me;\n");
        for (int i = 0; i < _p.Variables.Count; i++) _o.Append($"    if (show_{VarId(i)}) monitor({_p.Variables[i].Screen}, {Quote(_p.Variables[i].Name + " ")}, {VarId(i)});\n");
        for (int s = 0; s < _p.Sprites.Count; s++)
            for (int i = 0; i < _p.Sprites[s].Variables.Count; i++)
            {
                var v = _p.Sprites[s].Variables[i];
                _o.Append($"    if (show_s{s}_{i + 1}) monitor({v.Screen}, {Quote($"{_p.Sprites[s].Name}: {v.Name} ")}, orig[{s}][OV0 + {i}]);\n");
            }
        // Blocks with their check boxes ticked, worked out for their sprite (or the Stage), and written like "say" would.
        foreach (var (w, block, sprite) in Watched())
        {
            var was = _sprite;
            _sprite = _p.Sprites[sprite];
            var parts = TextParts(new BlockInput { Block = block });
            _sprite = was;
            _o.Append($"    me = orig[{sprite}];\n    tbegin(monbuf, 48);\n    tchar(' ');\n    {string.Concat(parts.Select(x => x + "; "))}tchar(' ');\n    me = keep;\n    monitortext({Math.Clamp(w.Screen, 0, 1)}, {Quote(w.Label() + " ")}, monbuf);\n");
        }
        _o.Append("}\n");
        if (UsesFiles)
        {
            // Everything that's remembered in a saved game. The number comes from the name, so it stays the same in later versions of the game.
            _o.Append("\n// what a saved game remembers\nvoid saveall()\n{\n");
            for (int i = 0; i < _p.Variables.Count; i++) _o.Append($"    saveitem({SaveId("", _p.Variables[i].Name)}, &{VarId(i)}, 1);\n");
            for (int i = 0; i < _p.Lists.Count; i++) _o.Append($"    saveitem({SaveId("[]", _p.Lists[i])}, {ListId(i)}, 201);\n");
            for (int s = 0; s < _p.Sprites.Count; s++)
                for (int i = 0; i < _p.Sprites[s].Variables.Count; i++)
                    _o.Append($"    saveitem({SaveId(_p.Sprites[s].Name, _p.Sprites[s].Variables[i].Name)}, orig[{s}] + (OV0 + {i}) * 4, 1);\n");
            _o.Append("}\n");
        }
        // These go first, so the variables stay the last things in memory.
        if (_edges.Count > 0)
        {
            int top = _o.ToString().IndexOf("\n\n", StringComparison.Ordinal) + 2;
            var add = string.Concat(_edges.Select(e => $"int {e};\n"));
            _o.Insert(top, add);
            for (int i = 0; i < _lines.Count; i++) _lines[i] = (_lines[i].Lines, _lines[i].At + add.Length);
        }
        var code = _o.ToString();
        int line = 1, seen = 0;
        foreach (var (lines, at) in _lines)
        {
            for (; seen < at; seen++) if (code[seen] == '\n') line++;
            lines.Add(line);
        }
        return Unmark(code);
    }

    static string SaveId(string owner, string name) => "0x" + BitConverter.ToUInt32(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(owner + "\n" + name))).ToString("X8");

    string Unmark(string code)
    {
        var src = code.Split('\n');
        var kept = new List<string>(src.Length);
        var now = new int[src.Length + 2]; // a line with marks → the same line without them
        var open = new Dictionary<int, int>();
        for (int i = 0; i < src.Length; i++)
        {
            now[i + 1] = kept.Count + 1;
            var t = src[i].TrimStart();
            if (t.StartsWith("//@") && int.TryParse(t.AsSpan(3), out int id))
            {
                if (open.Remove(id, out int from)) _marks[id].Script.Spots.Add((_marks[id].Block, from, kept.Count));
                else open[id] = kept.Count + 1;
                continue;
            }
            kept.Add(src[i]);
        }
        now[src.Length + 1] = kept.Count + 1;
        foreach (var c in Scripts) for (int i = 0; i < c.Lines.Count; i++) c.Lines[i] = now[Math.Clamp(c.Lines[i], 0, src.Length + 1)];
        return string.Join("\n", kept);
    }

    void Body(Script script, int sprite, string function)
    {
        var c = new CompiledScript(script, sprite, function, new());
        Scripts.Add(c);
        _marking = c;
        foreach (var b in script.Blocks.Skip(1))
        {
            _lines.Add((c.Lines, _o.Length));
            Statements(new[] { b }, 1);
        }
        _marking = null;
    }

    static string PartText(Block b, int part)
    {
        var d = b.Def;
        if (d.Parts[part] is string w) return w;
        int slot = d.Parts.Take(part).Count(x => x is Slot);
        return slot < b.Inputs.Count ? b.Inputs[slot].Value : "";
    }

    // ================================================================ statements

    void Statements(IEnumerable<Block> blocks, int indent)
    {
        foreach (var b in blocks)
            foreach (var line in Statement(b).TrimEnd('\n').Split('\n'))
                _o.Append(' ', indent * 4).Append(line).Append('\n');
    }

    string Inside(Block b, int n)
    {
        if (n >= b.Inside.Count) return "";
        var s = new StringBuilder();
        foreach (var c in b.Inside[n])
            foreach (var line in Statement(c).TrimEnd('\n').Split('\n')) s.Append("    ").Append(line).Append('\n');
        return s.ToString();
    }

    string Statement(Block b)
    {
        var code = StatementCode(b);
        if (_marking == null) return code;
        int id = _marks.Count;
        _marks.Add((_marking, b));
        return $"//@{id}\n{code.TrimEnd('\n')}\n//@{id}\n";
    }

    string StatementCode(Block b)
    {
        if (b.Op == "call")
        {
            var c = _sprite.Blocks.FirstOrDefault(x => x.Name == b.Name);
            if (c == null) { Warn($"the custom block \"{b.Name}\" doesn't exist any more."); return ";"; }
            var args = c.Inputs.Select((inp, i) => i >= b.Inputs.Count ? "0" : inp.IsBool ? Bool(b.Inputs[i]) : Num(b.Inputs[i]));
            var call = $"{BlockId(_sprite, c)}({string.Join(", ", args)});";
            return c.Fast ? $"cur[TWARP] += 1;\n{call}\ncur[TWARP] -= 1;" : call;
        }
        var code = Fill(b);
        // The pen follows every step, also when the sprite moves twice before the next picture.
        return UsesPen && Moves.Contains(b.Op) ? code + "\npenfollow(me);" : code;
    }

    static readonly HashSet<string> Moves = new() { "move", "gotoplace", "goto", "glide", "changex", "setx", "changey", "sety", "bounce" };

    /// <summary>The block's code with its slots in place of {0}, {T0} (text), {L0} and {H0} (a text's length, and if it has the next one inside), {M0} (a variable's "shown" flag), {S0} (blocks inside) and {V} (a counter).</summary>
    string Fill(Block b)
    {
        string? counter = null;
        if (b.Def.Category == BlockDefs.ThreeD) Uses3D = true;
        return System.Text.RegularExpressions.Regex.Replace(b.Def.Code, @"\{([TMSVLHP]?)(\d?)\}", m =>
        {
            int i = m.Groups[2].Length > 0 ? m.Groups[2].Value[0] - '0' : 0;
            return m.Groups[1].Value switch
            {
                "T" => Text(b.Inputs[i]),
                "P" => Chain(Built(b.Inputs[i])),
                "L" => Chain(Built(b.Inputs[i]).Append("tlen()")),
                "H" => Chain(Built(b.Inputs[i]).Concat(Built(b.Inputs[i + 1])).Append("thas()")),
                "M" => ShowFlag(b.Inputs[i].Value),
                "S" => Inside(b, i),
                "V" => counter ??= "i" + ++_loop,
                _ => b.Def.Slots[i].Kind switch { SlotKind.Bool => Bool(b.Inputs[i]), SlotKind.Menu => Menu(b, i), SlotKind.Color => Color555(b.Inputs[i].Value), _ => Num(b.Inputs[i]) },
            };
        });
    }

    // ================================================================ values

    string Num(BlockInput i)
    {
        if (i.Block != null)
        {
            if (MakesText(i.Block)) return Chain(Built(i).Append("tval()")); // the number that's written in it
            var e = Reporter(i.Block);
            return i.Block.Def.Shape == BlockShape.Bool ? $"({e} ? 1.0 : 0)" : e;
        }
        var t = i.Value.Trim();
        if (t.Length == 0) return "0.0";
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) { Warn($"\"{t}\" isn't a number, so it counts as 0."); return "0.0"; }
        if (v is > 524287 or < -524288) { Warn($"{t} is too big. Numbers go from -524288 to 524287."); v = Math.Clamp(v, -524288, 524287); }
        return Number(v);
    }

    string Bool(BlockInput i)
    {
        if (i.Block == null) return "0";
        if (MakesText(i.Block)) return $"({Num(i)} != 0)";
        var e = Reporter(i.Block);
        return i.Block.Def.Shape == BlockShape.Bool ? e : $"({e} != 0)";
    }

    string Text(BlockInput i) => string.Concat(TextParts(i).Select(p => p + "; "));

    /// <summary>The calls that write a text.</summary>
    List<string> TextParts(BlockInput i)
    {
        if (i.Block == null) return i.Value.Length == 0 ? new() : new() { $"tstr({Quote(i.Value)})" };
        return i.Block.Op switch
        {
            "join" => TextParts(i.Block.Inputs[0]).Concat(TextParts(i.Block.Inputs[1])).ToList(),
            "letter" => Built(i.Block.Inputs[1]).Append($"tletter({Num(i.Block.Inputs[0])})").ToList(),
            "hex" => new() { $"tstr(\"#{Rgb(i.Block.Inputs[0].Value):x6}\")" },
            "netname" => new() { $"tname({Num(i.Block.Inputs[0])})" },
            _ when i.Block.Def.IsText => new() { Fill(i.Block) },
            _ => new() { i.Block.Def.Shape == BlockShape.Bool ? $"tbool({Reporter(i.Block)})" : $"tnum({Reporter(i.Block)})" },
        };
    }

    static bool MakesText(Block b) => b.Def.IsText || b.Op is "join" or "letter" or "hex" or "netname";
    /// <summary>The calls that write a text in a place of its own, for things that want to look at it.</summary>
    List<string> Built(BlockInput i) => TextParts(i).Prepend("tpush()").ToList();
    /// <summary>Calls one after another, inside a formula. It's worth what the last one gives.</summary>
    static string Chain(IEnumerable<string> calls) => calls.Aggregate((a, b) => $"seq({a}, {b})");

    static uint Rgb(string v) => uint.TryParse(v.TrimStart('#'), NumberStyles.HexNumber, null, out var c) ? c & 0xFFFFFF : 0;
    static string Color555(string v) => "0x" + Converters.Quantizer.To555(0xFF000000 | Rgb(v)).ToString("X4");

    string Reporter(Block b)
    {
        switch (b.Op)
        {
            case "var": return VarCode(b.Name ?? "");
            case "arg" or "argbool":
            {
                int i = _custom?.Inputs.FindIndex(x => x.Name == b.Name) ?? -1;
                if (i < 0) { Warn($"\"{b.Name}\" only has a value inside its own custom block."); return "0"; }
                return $"a{i + 1}_{Id(_custom!.Inputs[i].Name)}";
            }
            default: return Fill(b);
        }
    }

    string VarCode(string name)
    {
        int k = _sprite.Variables.FindIndex(v => v.Name == name);
        if (k >= 0) return $"me[OV0 + {k}]";
        int g = _p.Variables.FindIndex(v => v.Name == name);
        if (g >= 0) return VarId(g);
        Warn(name.Length == 0 ? "a block needs a variable. Make one in the Variables blocks." : $"the variable \"{name}\" doesn't exist any more.");
        return "nowhere[0]";
    }

    string ShowFlag(string name)
    {
        int k = _sprite.Variables.FindIndex(v => v.Name == name);
        if (k >= 0) return $"show_s{_p.Sprites.IndexOf(_sprite)}_{k + 1}";
        int g = _p.Variables.FindIndex(v => v.Name == name);
        if (g >= 0) return "show_" + VarId(g);
        VarCode(name);
        return "nowhere[0]";
    }

    int SpriteIndex(string name)
    {
        int i = _p.Sprites.FindIndex(1, s => s.Name == name);
        if (i > 0) return i;
        Warn(name.Length == 0 ? "a block needs a sprite picked in its menu." : $"the sprite \"{name}\" doesn't exist any more.");
        return 0;
    }

    string Menu(Block b, int slot)
    {
        var menu = b.Def.Slots[slot].Menu;
        var v = b.Inputs[slot].Value;
        if (BlockDefs.Menus.TryGetValue(menu, out var fixedMenu))
        {
            foreach (var (label, code) in fixedMenu) if (label == v) return code;
            return fixedMenu[0].Code;
        }
        switch (menu)
        {
            case "message":
            {
                int i = _p.Messages.IndexOf(v);
                if (i < 0) Warn("a broadcast block needs a message picked in its menu.");
                return i.ToString();
            }
            case "backdrop": return Math.Max(0, _p.Backdrops.FindIndex(x => x.Name == v)).ToString();
            case "world":
            {
                int i = _p.Worlds.IndexOf(v);
                if (i < 0) { Warn(_p.Worlds.Count == 0 ? "worlds were taken out of NitroBlocks, so this world block does nothing. Delete it; make levels with backdrops, show and hide, and broadcasts." : v.Length == 0 ? "a world block needs a world picked in its menu." : $"the world \"{v}\" doesn't exist any more."); i = 0; }
                return i.ToString();
            }
            case "costume":
            {
                int i = _sprite.Costumes.FindIndex(c => c.Name == v);
                if (i < 0) { if (v.Length > 0) Warn($"the costume \"{v}\" doesn't exist any more."); i = 0; }
                return Number(i + 1);
            }
            case "sound":
            {
                int i = _p.Sounds.FindIndex(s => s.Name == v);
                if (i < 0) { Warn(v.Length == 0 ? "a sound block needs a sound. Add one in the Sounds tab." : $"the sound \"{v}\" doesn't exist any more."); return "0"; }
                SoundsUsed.Add(i);
                return (i + 1).ToString();
            }
            case "variable": return VarCode(v);
            case "section":
            {
                int i = SectionsUsed.IndexOf(v);
                if (i < 0) { Warn(v.Length == 0 ? "a section block needs a section. Right-click a backdrop, sound or 3D model and pick Section to make one." : $"nothing is in the section \"{v}\" any more."); return "-1"; }
                return i.ToString();
            }
            case "model":
            {
                var name = v;
                if (v.Length == 0) { Warn("a 3D model block needs a model. Put one in the game on the Models page (upload one, or Built-in models…), then pick it in the block."); name = Models3D.Names[0]; }
                else if (_p.FindModel(v) == null) { Warn($"the 3D model \"{v}\" doesn't exist any more."); name = Models3D.Names[0]; }
                if (!ModelsUsed.Contains(name)) ModelsUsed.Add(name);
                return ModelsUsed.IndexOf(name).ToString();
            }
            case "anim":
            {
                // The sprite's own model first, then any character that has an animation with this name.
                var own = _p.ModelOf(_sprite);
                var found = _p.Models.Where(m => m.Model.Rig?.FindAnimation(v) != null).OrderBy(m => m.Model == own ? 0 : 1).Select(m => m.Name).FirstOrDefault();
                if (found == null)
                {
                    Warn(v.Length == 0 ? (_p.Models.Any(m => m.Model.Rig?.Animations.Count > 0) ? "an animation block needs an animation picked in its menu." : "an animation block needs a 3D character with an animation. Upload an FBX character with bones in the Models tab.") : $"the animation \"{v}\" doesn't exist any more.");
                    return "0";
                }
                if (!ModelsUsed.Contains(found)) ModelsUsed.Add(found);
                if (!AnimsUsed.Contains((found, v))) AnimsUsed.Add((found, v));
                return (AnimsUsed.IndexOf((found, v)) + 1).ToString();
            }
            case "skin":
            {
                if (v == "nothing") return "0";
                var c = _sprite.Costumes.FirstOrDefault(x => x.Name == v);
                if (c == null) { Warn($"the costume \"{v}\" doesn't exist any more."); return "0"; }
                if (!SkinsUsed.Contains(c)) SkinsUsed.Add(c);
                return (SkinsUsed.IndexOf(c) + 1).ToString();
            }
            case "list":
            {
                int i = _p.Lists.IndexOf(v);
                if (i >= 0) return ListId(i);
                Warn(v.Length == 0 ? "a block needs a list. Make one in the Variables blocks." : $"the list \"{v}\" doesn't exist any more.");
                return "nolist";
            }
            case "sprite": return SpriteIndex(v).ToString();
            case "who": return v == "this sprite" ? "me" : $"orig[{SpriteIndex(v)}]";
            case "cloneof": return v == "myself" ? "-1" : SpriteIndex(v).ToString();
            case "place":
                if (v == "random position") return "gotorandom();";
                if (v == "stylus") return "gotoxy(touchx(), touchy());";
                return $"gotoobj(orig[{SpriteIndex(v)}]);";
            case "target":
                return v == "stylus" ? "pointat(touchx(), touchy());" : $"pointobj(orig[{SpriteIndex(v)}]);";
            case "touching":
                if (v == "edge") return "touchingedge()";
                if (v == "stylus") return "touchingstylus()";
                return $"touching({SpriteIndex(v)})";
            case "distance":
                return v == "stylus" ? "distancetouch()" : $"distanceto(orig[{SpriteIndex(v)}])";
            default: return "0";
        }
    }

    /// <summary>The choices a menu offers right now.</summary>
    public static List<string> Choices(GameProject p, Sprite sprite, string menu)
    {
        if (BlockDefs.Menus.TryGetValue(menu, out var f)) return f.Select(x => x.Label).ToList();
        var others = p.Sprites.Skip(1).Where(s => s != sprite).Select(s => s.Name);
        return menu switch
        {
            "program" => p.Mod?.Programs.ToList() ?? new(),
            "message" => p.Messages.ToList(),
            "backdrop" => p.Backdrops.Select(b => b.Name).ToList(),
            "world" => p.Worlds.ToList(),
            "costume" => sprite.Costumes.Select(c => c.Name).ToList(),
            "model" => p.Models.Select(m => m.Name).ToList(),
            "section" => p.Sections,
            "skin" => sprite.Costumes.Select(c => c.Name).Append("nothing").ToList(),
            "anim" => (p.ModelOf(sprite)?.Rig is { Animations.Count: > 0 } own ? own.Animations.Select(a => a.Name) : p.Models.SelectMany(m => m.Model.Rig?.Animations.Select(a => a.Name) ?? Enumerable.Empty<string>())).Distinct().ToList(),
            "sound" => p.Sounds.Select(s => s.Name).ToList(),
            "variable" => p.Variables.Concat(sprite.Variables).Select(v => v.Name).ToList(),
            "list" => p.Lists.ToList(),
            "sprite" => p.Sprites.Skip(1).Select(s => s.Name).ToList(),
            "cloneof" => (sprite == p.Stage ? Enumerable.Empty<string>() : new[] { "myself" }).Concat(others).ToList(),
            "who" => (sprite == p.Stage ? Enumerable.Empty<string>() : new[] { "this sprite" }).Concat(others).ToList(),
            "place" => new[] { "random position", "stylus" }.Concat(others).ToList(),
            "target" or "distance" => new[] { "stylus" }.Concat(others).ToList(),
            "touching" => new[] { "edge", "stylus" }.Concat(p.Sprites.Skip(1).Select(s => s.Name)).ToList(),
            _ => new(),
        };
    }
}
