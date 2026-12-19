using System.Text;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Game;

/// <summary>Everything about a built game that's needed to turn it into a changed version while it runs.</summary>
/// <param name="Project">How the blocks were when the game was built. Never changed.</param>
/// <param name="Code">The lines of the generated code.</param>
/// <param name="Stride">How many words one sprite takes in memory.</param>
public sealed record LiveGame(GameProject Project, CodeMap Map, CodeMap Map7, List<CompiledScript> Scripts, string[] Code, List<string> Models, List<Costume> Skins, int Stride, List<string> Variables, List<string> Lists)
{
    public uint Var(string name) => Map.Variables[name].Address;
    /// <summary>It's busy with files, the microphone or the keyboard: a changed version has to start from the beginning.</summary>
    public bool Stays { get; init; }
    /// <summary>For finding the function that a return address belongs to.</summary>
    internal Dictionary<uint, (FunctionInfo F, int Call)> Returns => _returns ??= Map.Functions.Values.SelectMany(f => f.Calls.Select((c, i) => (c.Return, f, i))).GroupBy(x => x.Return).ToDictionary(x => x.Key, x => (x.First().f, x.First().i));
    Dictionary<uint, (FunctionInfo F, int Call)>? _returns;
    /// <summary>The version this one took over from while the game was running.</summary>
    public LiveGame? Before { get; set; }
}

/// <summary>
/// Puts changed blocks into a running game without starting it over. The new version is started on a second DS that nobody sees
/// and held still before its first picture. Then everything that's going on in the old one moves over: sprites and clones,
/// variables, text, sounds, the 3D camera, and every script at the block where it is.
/// </summary>
public static class LiveSwap
{
    const int MaxObjects = 64, MaxThreads = 64, StackBytes = 1536, ThreadWords = 8;
    const int Used = 0, SpriteNumber = 1, X = 2, Y = 3, Dir = 4, Size = 5, CostumeNumber = 6, Show = 7, IsClone = 8, OnScreen = 9, Rot = 10, Saying = 12, Layer = 13, ModelNumber = 16, Skin = 24, Own = GameBuilder.OwnVariables;

    /// <summary>Starts the new version on a machine of its own, up to the point where it waits for its first picture. Null if it doesn't get there.</summary>
    public static NdsMachine? Prepare(byte[] rom, LiveGame g)
    {
        var m = new NdsMachine { AudioEnabled = false };
        m.Boot(rom);
        for (int i = 0; i < 400; i++)
        {
            m.RunFrame();
            if (m.Crashed(out _)) return null;
            // The variables are zero once the program has cleared them, so keep asking.
            Poke(m, g.Var("hold"), 1);
            if (i > 3 && Peek(m, g.Var("orig")) != 0 && Resting(m, g)) return m;
        }
        return null;
    }

    /// <summary>
    /// Where every script is right now: the script, and the block in it that it's at (in <see cref="LiveGame.Project"/>, as a path:
    /// sprite, script, then the place in each list of blocks down to it). Inside a block of its own, both the call and the inside.
    /// Empty when a script is in the middle of something, which only happens between pictures in a game that can't keep up.
    /// </summary>
    public static List<int[]> Running(NdsMachine m, LiveGame g)
    {
        var o = new List<int[]>();
        if (!Resting(m, g)) return o;
        uint th = g.Var("th");
        // A game with no scripts has no threads at all (the compiler leaves out what nothing uses).
        if (!g.Map.Functions.TryGetValue("threadmain", out var mainF)) return o;
        uint main = mainF.Address;
        var byName = g.Scripts.GroupBy(s => s.Function).ToDictionary(x => x.Key, x => x.First());
        for (int i = 0; i < MaxThreads; i++)
        {
            uint t = th + (uint)(i * ThreadWords * 4);
            if (Peek(m, t + 12) == 0) continue;
            uint sp = Peek(m, t);
            var r = new uint[8];
            for (int k = 0; k < 8; k++) r[k] = Peek(m, sp + (uint)k * 4);
            uint back = Peek(m, sp + 32);
            sp += 36;
            if (back == main) continue; // not started yet
            for (int depth = 0; depth < 200; depth++)
            {
                if (!g.Returns.TryGetValue(back, out var at)) break;
                var (f, call) = at;
                if (byName.TryGetValue(f.Name, out var c) && Path(g, c, f.Calls[call].Line) is { } path) o.Add(path);
                if (f.Name == "threadmain") break;
                uint fp = r[7];
                for (int k = 0; k < f.Registers; k++) r[k] = Peek(m, fp + (uint)k * 4);
                r[7] = Peek(m, fp + (uint)f.Registers * 4);
                back = Peek(m, fp + (uint)f.Registers * 4 + 4);
            }
        }
        return o;
    }

    /// <summary>The innermost block whose code has this line.</summary>
    static int[]? Path(LiveGame g, CompiledScript c, int line)
    {
        Block? best = null; int size = int.MaxValue;
        foreach (var (b, from, to) in c.Spots) if (line >= from && line <= to && to - from < size) (best, size) = (b, to - from);
        var sprite = g.Project.Sprites[c.Sprite];
        int script = sprite.Scripts.IndexOf(c.Script);
        if (script < 0) return null;
        var path = new List<int> { c.Sprite, script };
        if (best != null && !Find(c.Script.Blocks, best, path)) return null;
        return path.ToArray();
    }

    static bool Find(List<Block> list, Block want, List<int> path)
    {
        for (int i = 0; i < list.Count; i++)
        {
            path.Add(i);
            if (list[i] == want) return true;
            for (int k = 0; k < list[i].Inside.Count; k++)
            {
                path.Add(k);
                if (Find(list[i].Inside[k], want, path)) return true;
                path.RemoveAt(path.Count - 1);
            }
            path.RemoveAt(path.Count - 1);
        }
        return false;
    }

    /// <summary>Asks a running game to wait at the end of the picture it's working on. <see cref="Resting"/> tells when it does.</summary>
    public static void Hold(NdsMachine m, LiveGame g) => Poke(m, g.Var("hold"), 1);
    public static void LetGo(NdsMachine m, LiveGame g) => Poke(m, g.Var("hold"), 0);

    /// <summary>Both processors sleep and no script is in the middle of something.</summary>
    public static bool Resting(NdsMachine m, LiveGame g) => m.Arm9.Halted && m.Arm7.Halted && Peek(m, g.Var("cur")) == 0;

    static uint Peek(NdsMachine m, uint a) => NdsMachine.R32(m.MainRam, (int)(a & 0x3FFFFC));
    static void Poke(NdsMachine m, uint a, uint v) => NdsMachine.W32(m.MainRam, (int)(a & 0x3FFFFC), v);

    /// <summary>Moves what's going on in <paramref name="from"/> to <paramref name="to"/>, which came out of <see cref="Prepare"/>. Both have to be resting.</summary>
    public static void Move(NdsMachine from, LiveGame old, NdsMachine to, LiveGame now) 
    {
        new Mover(from, old, to, now).Run();
        now.Before = old;
        old.Before = null; // only the last one matters
    }

    static int Fixed(double v) => (int)Math.Round(v * 4096);

    // ================================================================ what belongs to what

    /// <summary>For every new name its place in the old list, or -1. A name that's different at the same place in a list that's as long as before was renamed.</summary>
    static int[] Match(IReadOnlyList<string> old, IReadOnlyList<string> now)
    {
        var o = new int[now.Count];
        for (int i = 0; i < now.Count; i++)
        {
            o[i] = -1;
            for (int k = 0; k < old.Count && o[i] < 0; k++) if (old[k] == now[i]) o[i] = k;
            if (o[i] < 0 && old.Count == now.Count && !now.Contains(old[i])) o[i] = i;
        }
        return o;
    }

    /// <summary>A copy of the old blocks with today's names, so a renamed thing doesn't look like changed blocks.</summary>
    static GameProject WithNewNames(GameProject old, GameProject now)
    {
        var p = old.Copy();
        void Rename(IReadOnlyList<string> a, IReadOnlyList<string> b, string[] menus, string? op, Sprite? only, Action<int, string> set)
        {
            var at = Match(a.ToList(), b);
            var names = a.ToList();
            for (int i = 0; i < b.Count; i++)
                if (at[i] >= 0 && names[at[i]] != b[i]) { p.RenameInBlocks(names[at[i]], b[i], menus, op, only); set(at[i], b[i]); }
        }
        static List<string> Names<T>(IEnumerable<T> l, Func<T, string> name) => l.Select(name).ToList();
        Rename(Names(p.Sprites, s => s.Name), Names(now.Sprites, s => s.Name), new[] { "sprite", "cloneof", "place", "target", "distance", "touching", "who" }, null, null, (i, n) => p.Sprites[i].Name = n);
        Rename(Names(p.Variables, v => v.Name), Names(now.Variables, v => v.Name), new[] { "variable" }, "var", null, (i, n) => p.Variables[i].Name = n);
        Rename(p.Lists, now.Lists, new[] { "list" }, null, null, (i, n) => p.Lists[i] = n);
        Rename(p.Messages, now.Messages, new[] { "message" }, null, null, (i, n) => p.Messages[i] = n);
        Rename(Names(p.Backdrops, b => b.Name), Names(now.Backdrops, b => b.Name), new[] { "backdrop" }, null, null, (i, n) => p.Backdrops[i] = new Backdrop { Name = n });
        Rename(Names(p.Sounds, s => s.Name), Names(now.Sounds, s => s.Name), new[] { "sound" }, null, null, (i, n) => p.Sounds[i] = p.Sounds[i].With(n));
        Rename(Names(p.Models, s => s.Name), Names(now.Models, s => s.Name), new[] { "model" }, null, null, (_, _) => { });
        foreach (var s in p.Sprites)
        {
            if (now.Sprites.FirstOrDefault(x => x.Name == s.Name) is not { } n) continue;
            Rename(Names(s.Variables, v => v.Name), Names(n.Variables, v => v.Name), new[] { "variable" }, "var", s, (i, name) => s.Variables[i].Name = name);
            Rename(Names(s.Costumes, v => v.Name), Names(n.Costumes, v => v.Name), new[] { "costume", "skin" }, null, s, (i, name) => s.Costumes[i] = s.Costumes[i].Named(name));
        }
        return p;
    }

    /// <summary>Everything a block does, as text. A custom block counts as what's in its definition.</summary>
    static void Describe(Block b, Sprite s, StringBuilder o, HashSet<string> open)
    {
        o.Append(b.Op).Append('\u0001').Append(b.Name);
        foreach (var i in b.Inputs) { o.Append('\u0002'); if (i.Block != null) Describe(i.Block, s, o, open); else o.Append(i.Value); }
        foreach (var l in b.Inside) { o.Append('\u0003'); foreach (var c in l) { Describe(c, s, o, open); o.Append('\u0004'); } }
        if (b.Op != "call" || b.Name == null || !open.Add(b.Name)) return;
        if (s.Blocks.FirstOrDefault(c => c.Name == b.Name) is { } custom) o.Append('\u0005').Append(Shape(custom));
        foreach (var d in s.Scripts.Where(x => x.Blocks.Count > 0 && x.Blocks[0].Op == "define" && x.Blocks[0].Name == b.Name))
            foreach (var c in d.Blocks.Skip(1)) { Describe(c, s, o, open); o.Append('\u0004'); }
        open.Remove(b.Name);
    }

    static string Describe(Block b, Sprite s) { var o = new StringBuilder(); Describe(b, s, o, new()); return o.ToString(); }
    static string Shape(CustomBlock c) => string.Join(",", c.Inputs.Select(i => i.Name + (i.IsBool ? "?" : "#"))) + (c.Fast ? "!" : "");

    /// <summary>For every call in the old function the same one in the new function, or -1.</summary>
    static int[] MatchCalls(FunctionInfo a, string[] codeA, FunctionInfo b, string[] codeB, Func<string, string?> rename)
    {
        int n = a.Calls.Count, m = b.Calls.Count;
        var o = new int[n];
        Array.Fill(o, -1);
        var name = a.Calls.Select(c => rename(c.Callee)).ToArray();
        string Line(string[] code, CallSite c) => c.Line >= 1 && c.Line <= code.Length ? code[c.Line - 1] : "";
        int Score(int i, int j) => name[i] != b.Calls[j].Callee || a.Calls[i].Waiting != b.Calls[j].Waiting ? 0
            : 4 + (Line(codeA, a.Calls[i]).Trim() == Line(codeB, b.Calls[j]).Trim() ? 2 : 0) + (a.Calls[i].Locals == b.Calls[j].Locals ? 1 : 0);
        int start = 0;
        while (start < n && start < m && Score(start, start) == 7) { o[start] = start; start++; }
        int endA = n, endB = m;
        while (endA > start && endB > start && Score(endA - 1, endB - 1) == 7) { endA--; endB--; o[endA] = endB; }
        int w = endA - start, h = endB - start;
        if (w == 0 || h == 0 || (long)w * h > 4_000_000) return o;
        var best = new int[w + 1, h + 1];
        for (int i = w - 1; i >= 0; i--)
            for (int j = h - 1; j >= 0; j--)
            {
                int s = Score(start + i, start + j);
                best[i, j] = Math.Max(Math.Max(best[i + 1, j], best[i, j + 1]), s > 0 ? best[i + 1, j + 1] + s : 0);
            }
        for (int i = 0, j = 0; i < w && j < h;)
        {
            int s = Score(start + i, start + j);
            if (s > 0 && best[i, j] == best[i + 1, j + 1] + s) { o[start + i] = start + j; i++; j++; }
            else if (best[i, j] == best[i + 1, j]) i++;
            else j++;
        }
        return o;
    }

    // ================================================================ moving

    /// <summary>One function on a script's stack: where it is, its variables and its half-finished results.</summary>
    sealed record Frame(FunctionInfo F, int Call, uint[] Locals, uint[] Waiting);

    sealed class Mover
    {
        readonly NdsMachine _a, _b;
        readonly LiveGame _old, _now;
        readonly GameProject _before, _after;          // the old blocks with today's names, and the new blocks
        readonly int[] _spriteWas;                     // new sprite → old sprite or -1
        readonly Dictionary<int, int> _spriteIs = new();
        readonly uint[] _object = new uint[MaxObjects]; // where every old object is now (0: gone)
        readonly Dictionary<string, string> _same = new(); // old function → new function, for scripts and custom blocks
        readonly HashSet<string> _ours = new(), _changed = new(); // functions made from blocks; new functions that aren't like they were
        readonly Dictionary<string, int[]> _calls = new();
        readonly Dictionary<uint, (FunctionInfo F, int Call)> _returns = new();

        public Mover(NdsMachine a, LiveGame old, NdsMachine b, LiveGame now)
        {
            (_a, _old, _b, _now) = (a, old, b, now);
            _after = now.Project;
            _before = WithNewNames(old.Project, _after);
            _spriteWas = Match(_before.Sprites.Select(s => s.Name).ToList(), _after.Sprites.Select(s => s.Name).ToList());
            _spriteWas[0] = 0; // the stage
            for (int i = 0; i < _spriteWas.Length; i++) if (_spriteWas[i] >= 0) _spriteIs[_spriteWas[i]] = i;
            foreach (var f in old.Map.Functions.Values) for (int i = 0; i < f.Calls.Count; i++) _returns[f.Calls[i].Return] = (f, i);
        }

        uint A(string name) => _old.Var(name);
        uint B(string name) => _now.Var(name);
        uint ObjectA(int i) => A("objs") + (uint)(i * _old.Stride * 4);
        uint ObjectB(int i) => B("objs") + (uint)(i * _now.Stride * 4);

        public void Run()
        {
            Simple();
            Variables();
            Objects();
            Backdrops();
            MatchScripts();
            foreach (var (o, n) in _same) // so "when timer > 10" doesn't run again
                if (_old.Map.Variables.TryGetValue("edge_" + o, out var a) && _now.Map.Variables.TryGetValue("edge_" + n, out var b)) Copy(a.Address, b.Address, 4);
            Threads();
            Pictures();
            Sound();
            lock (_a.Screens) _a.Screens.CopyTo(_b.Screens, 0);
            // Until the first picture with everything in its place. With other costumes the sprites have to be drawn again before that.
            _b.KeepPicture = SameData("objtiles") && SameData("objpal") ? 3 : 6;
            _b.AudioEnabled = _a.AudioEnabled;
            _b.Clock = _a.Clock;
            _b.Buttons = _a.Buttons;
            (_b.TouchDown, _b.TouchX, _b.TouchY) = (_a.TouchDown, _a.TouchX, _a.TouchY);
            Poke(_b, B("hold"), 0);
        }

        static readonly string[] Kept =
        {
            "toplayer", "botlayer", "saybuf", "tag", "lasttag", "vbl", "lastvbl", "framevbl", "timer0", "rng", "keys", "oldkeys", "heldatstart", "tdown", "oldtdown", "tx", "ty",
            "textcolor", "tmap", "smap", "oam", "blend", "volume", "effects", "border",
            "camx", "camy", "camz", "camdir", "camtilt", "camfov", "camway", "camdist", "camhigh", "camnew", "focx", "focy", "focz", "gravity", "sundir", "sunhigh", "bright", "fogkind", "fogcolor",
            "fx", "fy", "fz", "rx", "rz", "ux", "uy", "uz", "zoom", "lastx", "lasty",
            "netst", "netno", "netmax", "netid", "netwait", "netturn", "pon", "pst", "pid", "pseen", "pseq", "pack", "pkt", "qid", "qval", "qfirst", "qn", "netnum", "joined", "left", "netgot", "lid", "lval", "lnum",
        };

        void Simple()
        {
            foreach (var name in Kept)
                if (_old.Map.Variables.TryGetValue(name, out var a) && _now.Map.Variables.TryGetValue(name, out var b)) Copy(a.Address, b.Address, Math.Min(a.Bytes, b.Bytes));
            // The part of memory both processors use: buttons, touch screen, clock, waiting sounds.
            Copy(0x023FE000, 0x023FE000, 0xF40); // with the wireless packets
            _b.TakeWifiFrom(_a);
            if (!_old.Map7.Variables.ContainsKey("radio") && _now.Map7.Variables.TryGetValue("radio", out var radio))
            {
                // Only the new version plays with others: it starts with that now.
                Poke(_b, radio.Address, 0);
                Poke(_b, B("netst"), 0);
                Poke(_b, 0x023FE000 + 18 * 4, 0);
            }
            foreach (var (name, v) in _old.Map7.Variables) if (_now.Map7.Variables.TryGetValue(name, out var w)) Copy(v.Address, w.Address, Math.Min(v.Bytes, w.Bytes));
        }

        /// <summary>What the pen has drawn, and replaced costume colors.</summary>
        void Pictures()
        {
            if (SameData("objpal")) { Copy(A("objcol"), B("objcol"), 512); Poke(_b, B("objcolnew"), 1); }
            if (!_old.Map.Variables.TryGetValue("pencolors", out var colors) || !_now.Map.Variables.ContainsKey("pencolors")) return;
            Copy(colors.Address, B("pencolors"), colors.Bytes);
            Copy(A("pencount"), B("pencount"), 8);
            Poke(_b, B("pennew"), 1);
            bool flat = !_old.Map.Data.ContainsKey("models") && !_now.Map.Data.ContainsKey("models");
            foreach (int bank in flat ? new[] { 0, 2 } : new[] { 2 }) Array.Copy(_a.Vram.Banks[bank], 0x14000, _b.Vram.Banks[bank], 0x14000, 0xC000);
        }

        bool SameData(string name)
        {
            if (!_old.Map.Data.TryGetValue(name, out var a) || !_now.Map.Data.TryGetValue(name, out var b)) return true;
            return _a.MainRam.AsSpan((int)(a.Address & 0x3FFFFF), a.Bytes).SequenceEqual(_b.MainRam.AsSpan((int)(b.Address & 0x3FFFFF), b.Bytes));
        }

        void Copy(uint a, uint b, int bytes) => Array.Copy(_a.MainRam, (int)(a & 0x3FFFFF), _b.MainRam, (int)(b & 0x3FFFFF), bytes);

        void Variables()
        {
            var was = Match(_before.Variables.Select(v => v.Name).ToList(), _after.Variables.Select(v => v.Name).ToList());
            for (int i = 0; i < was.Length; i++)
            {
                var name = _now.Variables[i];
                bool show = _after.Variables[i].Show;
                if (was[i] < 0) { Poke(_b, B(name), 0); Poke(_b, B("show_" + name), show ? 1u : 0); continue; }
                var from = _old.Variables[was[i]];
                Poke(_b, B(name), Peek(_a, A(from)));
                Poke(_b, B("show_" + name), show != _before.Variables[was[i]].Show ? show ? 1u : 0 : Peek(_a, A("show_" + from)));
            }
            var lists = Match(_before.Lists, _after.Lists);
            for (int i = 0; i < lists.Length; i++)
                if (lists[i] < 0) Poke(_b, B(_now.Lists[i]), 0); else Copy(A(_old.Lists[lists[i]]), B(_now.Lists[i]), 201 * 4);
        }

        void Objects()
        {
            uint orig = A("orig"), origNow = B("orig");
            for (int i = 0; i < MaxObjects; i++) for (int k = 0; k < _now.Stride; k++) Poke(_b, ObjectB(i) + (uint)k * 4, 0);

            // Where every costume, model and own variable is now.
            var costumes = new int[_after.Sprites.Count][];
            var own = new int[_after.Sprites.Count][];
            for (int s = 0; s < _after.Sprites.Count; s++)
            {
                var old = _spriteWas[s] >= 0 ? _before.Sprites[_spriteWas[s]] : new Sprite();
                costumes[s] = Match(old.Costumes.Select(c => c.Name).ToList(), _after.Sprites[s].Costumes.Select(c => c.Name).ToList());
                own[s] = Match(old.Variables.Select(v => v.Name).ToList(), _after.Sprites[s].Variables.Select(v => v.Name).ToList());
            }
            for (int i = 0; i < MaxObjects; i++)
            {
                uint a = ObjectA(i), b = ObjectB(i);
                if (Peek(_a, a) == 0 || !_spriteIs.TryGetValue((int)Peek(_a, a + SpriteNumber * 4), out int s)) continue;
                _object[i] = b;
                for (int k = 0; k < Own; k++) Poke(_b, b + (uint)k * 4, Peek(_a, a + (uint)k * 4));
                void Set(int word, int v) => Poke(_b, b + (uint)word * 4, (uint)v);
                Set(SpriteNumber, s);
                int costume = (int)Peek(_a, a + CostumeNumber * 4), at = Array.IndexOf(costumes[s], costume);
                Set(CostumeNumber, at >= 0 ? at : Math.Clamp(costume, 0, Math.Max(0, _after.Sprites[s].Costumes.Count - 1)));
                for (int k = 0; k < own[s].Length; k++) if (own[s][k] >= 0) Poke(_b, b + (uint)(Own + k) * 4, Peek(_a, a + (uint)(Own + own[s][k]) * 4));
                Model(a, b);
            }
            int top = (int)Peek(_b, B("toplayer"));
            for (int s = 0; s < _after.Sprites.Count; s++)
            {
                var p = _after.Sprites[s];
                uint place = origNow + (uint)s * 4, at = 0;
                var old = _spriteWas[s] >= 0 ? _before.Sprites[_spriteWas[s]] : null;
                if (old != null) at = ObjectNow(Peek(_a, orig + (uint)_spriteWas[s] * 4));
                bool fresh = at == 0;
                if (fresh)
                {
                    int free = Enumerable.Range(0, MaxObjects).FirstOrDefault(i => Peek(_b, ObjectB(i)) == 0, -1);
                    if (free < 0) { Poke(_b, place, 0); continue; }
                    at = ObjectB(free);
                }
                Poke(_b, place, at);
                void Set(int word, int v) => Poke(_b, at + (uint)word * 4, (uint)v);
                if (fresh) { Set(Used, 1); Set(SpriteNumber, s); Set(Dir, Fixed(90)); Set(Size, Fixed(100)); Set(Layer, ++top); }
                if (s > 0)
                {
                    // What was changed in the sprite's own panel.
                    if (fresh || p.X != old!.X) Set(X, Fixed(p.X));
                    if (fresh || p.Y != old!.Y) Set(Y, Fixed(p.Y));
                    if (fresh || p.Direction != old!.Direction) { double d = (p.Direction + 180) % 360; if (d < 0) d += 360; d -= 180; Set(Dir, Fixed(d == -180 ? 180 : d)); }
                    if (fresh || p.Size != old!.Size) Set(Size, Fixed(Math.Clamp(p.Size, 5, 800)));
                    if (fresh || p.Rotation != old!.Rotation) Set(Rot, p.Rotation);
                    if (fresh || p.Screen != old!.Screen) Set(OnScreen, p.Screen);
                    if (fresh || p.Visible != old!.Visible) Set(Show, p.Visible ? 1 : 0);
                }
                for (int k = 0; k < p.Variables.Count; k++)
                {
                    int was = own[s][k];
                    bool show = p.Variables[k].Show;
                    Poke(_b, B($"show_s{s}_{k + 1}"), was < 0 || old!.Variables[was].Show != show ? show ? 1u : 0 : Peek(_a, A($"show_s{_spriteWas[s]}_{was + 1}")));
                }
            }
            Poke(_b, B("toplayer"), (uint)top);
            if (_now.Map.Variables.ContainsKey("camobj")) Poke(_b, B("camobj"), _old.Map.Variables.ContainsKey("camobj") ? ObjectNow(Peek(_a, A("camobj"))) : 0);
        }

        /// <summary>The 3D model and what's wrapped around it, which have other numbers when other ones are used.</summary>
        void Model(uint a, uint b)
        {
            int model = (int)Peek(_a, a + ModelNumber * 4), skin = (int)Peek(_a, a + Skin * 4);
            int skinNow = 0;
            if (skin > 0 && skin <= _old.Skins.Count)
            {
                var c = _old.Skins[skin - 1];
                int s = _old.Project.Sprites.FindIndex(x => x.Costumes.Contains(c)), i = s < 0 ? -1 : _old.Project.Sprites[s].Costumes.IndexOf(c);
                if (s >= 0 && _spriteIs.TryGetValue(s, out int n)) { var name = _before.Sprites[s].Costumes[i].Name; skinNow = _now.Skins.FindIndex(x => x.Name == name && _after.Sprites[n].Costumes.Contains(x)) + 1; }
            }
            Poke(_b, b + Skin * 4, (uint)skinNow);
            if (model == 0) return;
            int to = -1;
            if (_now.Map.Data.ContainsKey("models")) to = model - 1 == _old.Models.Count ? _now.Models.Count : model - 1 < _old.Models.Count ? _now.Models.IndexOf(_old.Models[model - 1]) : -1;
            Poke(_b, b + ModelNumber * 4, (uint)(to + 1));
            if (to < 0) Poke(_b, b + Dir * 4, (uint)Fixed(90)); // flat again
        }

        uint ObjectNow(uint a)
        {
            long at = (long)a - A("objs");
            int bytes = _old.Stride * 4;
            return a != 0 && at >= 0 && at < MaxObjects * bytes && at % bytes == 0 ? _object[at / bytes] : 0;
        }

        void Backdrops()
        {
            var was = Match(_before.Backdrops.Select(b => b.Name).ToList(), _after.Backdrops.Select(b => b.Name).ToList());
            for (int s = 0; s < 2; s++)
            {
                int a = s == 0 ? _before.TopBackdrop : _before.BottomBackdrop, b = s == 0 ? _after.TopBackdrop : _after.BottomBackdrop;
                int showing = Array.IndexOf(was, (int)Peek(_a, A("backnew") + (uint)s * 4));
                // Another one was picked to start with: show that.
                if (showing < 0 && b >= 0 || (b < 0 ? a >= 0 : b >= was.Length || was[b] != a)) showing = Math.Clamp(b, -1, was.Length - 1);
                Poke(_b, B("backnew") + (uint)s * 4, (uint)showing);
            }
        }

        // ------------------------------------------------------------ scripts

        sealed record Info(CompiledScript Made, Sprite Sprite, string Hat, List<string> Blocks);

        List<Info> About(LiveGame g, GameProject named)
        {
            return g.Scripts.Select(c =>
            {
                var s = named.Sprites[c.Sprite];
                var script = s.Scripts[g.Project.Sprites[c.Sprite].Scripts.IndexOf(c.Script)]; // the same one, with today's names
                return new Info(c, s, Describe(script.Blocks[0], s), script.Blocks.Skip(1).Select(b => Describe(b, s)).ToList());
            }).ToList();
        }

        List<Info> _olds = new(), _news = new();

        void MatchScripts()
        {
            _olds = About(_old, _before);
            _news = About(_now, _after);
            foreach (var o in _olds) _ours.Add(o.Made.Function);
            for (int s = 0; s < _after.Sprites.Count; s++)
            {
                var left = _olds.Where(o => o.Made.Sprite == _spriteWas[s]).ToList();
                var mine = _news.Where(n => n.Made.Sprite == s).ToList();
                foreach (bool exact in new[] { true, false })
                    foreach (var n in mine.ToList())
                    {
                        var o = left.Where(x => x.Hat == n.Hat && (!exact || x.Blocks.SequenceEqual(n.Blocks))).OrderByDescending(x => x.Blocks.Intersect(n.Blocks).Count()).FirstOrDefault();
                        if (o == null) continue;
                        left.Remove(o);
                        mine.Remove(n);
                        if (n.Made.Script.Blocks[0].Op == "define")
                        {
                            // With other inputs its variables aren't where they were.
                            var name = n.Made.Script.Blocks[0].Name;
                            string Inputs(Sprite x) => x.Blocks.FirstOrDefault(c => c.Name == name) is { } c ? string.Join(",", c.Inputs.Select(i => i.Name)) : "";
                            if (Inputs(o.Sprite) != Inputs(n.Sprite)) continue;
                        }
                        _same[o.Made.Function] = n.Made.Function;
                        if (!exact) _changed.Add(n.Made.Function);
                    }
                foreach (var n in mine) _changed.Add(n.Made.Function);
            }
        }

        string? NewName(string function) => _same.TryGetValue(function, out var n) ? n : _ours.Contains(function) ? null : function;

        int CallNow(FunctionInfo f, FunctionInfo now, int call)
        {
            if (!_calls.TryGetValue(f.Name, out var map))
                _calls[f.Name] = map = _ours.Contains(f.Name) ? MatchCalls(f, _old.Code, now, _now.Code, NewName)
                    : f.Calls.Count == now.Calls.Count ? Enumerable.Range(0, f.Calls.Count).ToArray() : Enumerable.Repeat(-1, f.Calls.Count).ToArray();
            int c = map[call];
            return c >= 0 && now.Calls[c].Locals <= f.Calls[call].Locals && now.Calls[c].Waiting == f.Calls[call].Waiting ? c : -1;
        }

        void Threads()
        {
            uint th = A("th"), thNow = B("th"), stacks = B("stacks");
            for (int i = 0; i < MaxThreads * ThreadWords; i++) Poke(_b, thNow + (uint)i * 4, 0);
            var running = new HashSet<(string Function, uint Object)>();
            for (int i = 0; i < MaxThreads; i++)
            {
                uint t = th + (uint)(i * ThreadWords * 4), n = thNow + (uint)(i * ThreadWords * 4);
                uint W(int k) => Peek(_a, t + (uint)k * 4);
                if (W(3) == 0) continue;
                uint o = ObjectNow(W(1)), fn = W(2);
                if (o == 0) continue;
                var script = _olds.FirstOrDefault(s => _old.Map.Functions.TryGetValue(s.Made.Function, out var f) && f.Address == fn);
                if (script == null || !_same.TryGetValue(script.Made.Function, out var name)) continue; // the script was deleted
                running.Add((name, o));
                var now = _news.First(x => x.Made.Function == name);
                var frames = Unwind(W(0), out bool notStarted);
                bool startsOver = now.Made.Script.Blocks[0].Def.Event is var e && (e.StartsWith("EV_START") || e.StartsWith("EV_CLONE"));
                List<Frame>? moved = null;
                bool again = notStarted;
                if (frames is { Count: > 1 })
                {
                    moved = Translate(frames, script, now);
                    int at = Place(script.Made, frames[1].F.Calls[frames[1].Call].Line);
                    if (moved != null && startsOver && _changed.Contains(name))
                    {
                        // Something above the place where it is was changed. Only running it from the top shows that.
                        int place = Place(now.Made, moved[1].F.Calls[moved[1].Call].Line);
                        if (!script.Blocks.Take(at).SequenceEqual(now.Blocks.Take(place))) (moved, again) = (null, true);
                    }
                    else if (moved == null && startsOver)
                        // What it was doing is gone. With nothing new after that it's simply finished.
                        again = !(now.Blocks.Count <= at && script.Blocks.Take(now.Blocks.Count).SequenceEqual(now.Blocks));
                }
                else if (!notStarted) again = startsOver;
                if (moved == null && !again) continue;
                uint sp = moved != null ? Wind(moved, stacks + (uint)((i + 1) * StackBytes) - 4) : FreshStack(i);
                int fast = moved?.Count(f => _after.Sprites[now.Made.Sprite].Blocks.Any(c => c.Fast && _news.Any(x => x.Made.Function == f.F.Name && x.Made.Script.Blocks[0].Op == "define" && x.Made.Script.Blocks[0].Name == c.Name))) ?? 0;
                SetThread(n, sp, o, name, W(4), fast);
                for (int k = 6; k < ThreadWords; k++) Poke(_b, n + (uint)k * 4, W(k));
            }

            // "When game starts" scripts that are new, or that had already finished and are different now.
            foreach (var n in _news)
            {
                if (!_changed.Contains(n.Made.Function) || !n.Made.Script.Blocks[0].Def.Event.StartsWith("EV_START")) continue;
                uint o = Peek(_b, B("orig") + (uint)n.Made.Sprite * 4);
                if (o == 0 || running.Contains((n.Made.Function, o))) continue;
                int free = Enumerable.Range(0, MaxThreads).FirstOrDefault(i => Peek(_b, thNow + (uint)(i * ThreadWords * 4 + 12)) == 0, -1);
                if (free >= 0) SetThread(thNow + (uint)(free * ThreadWords * 4), FreshStack(free), o, n.Made.Function, 0, 0);
            }
        }

        void SetThread(uint at, uint sp, uint obj, string function, uint tag, int fast)
        {
            // A script that nothing starts isn't in the program.
            if (!_now.Map.Functions.TryGetValue(function, out var f)) return;
            foreach (var v in new[] { sp, obj, f.Address, 1u, tag, (uint)fast }) { Poke(_b, at, v); at += 4; }
        }

        uint FreshStack(int i)
        {
            uint s = B("stacks") + (uint)((i + 1) * StackBytes) - 40;
            for (uint k = 0; k < 8; k++) Poke(_b, s + k * 4, 0);
            Poke(_b, s + 32, _now.Map.Functions.TryGetValue("threadmain", out var tm) ? tm.Address : 0);
            return s;
        }

        /// <summary>Which of a script's blocks a line of code is in.</summary>
        static int Place(CompiledScript s, int line) => Math.Max(0, s.Lines.FindLastIndex(l => l <= line));

        /// <summary>The functions on a script's stack, the outermost first. Null if it doesn't look like it should.</summary>
        List<Frame>? Unwind(uint sp, out bool notStarted)
        {
            var r = new uint[8]; // r4 to r11
            for (int i = 0; i < 8; i++) r[i] = Peek(_a, sp + (uint)i * 4);
            uint back = Peek(_a, sp + 32);
            sp += 36;
            notStarted = !_old.Map.Functions.TryGetValue("threadmain", out var tm) || back == tm.Address;
            if (notStarted) return null;
            var o = new List<Frame>();
            while (o.Count < 200)
            {
                if (!_returns.TryGetValue(back, out var at)) return null;
                var (f, call) = at;
                uint fp = r[7];
                int waiting = f.Calls[call].Waiting;
                if (sp != fp - (uint)(f.OnStack + waiting) * 4) return null;
                var locals = new uint[f.Registers + f.OnStack];
                for (int i = 0; i < locals.Length; i++) locals[i] = i < f.Registers ? r[i] : Peek(_a, fp - (uint)(i - f.Registers + 1) * 4);
                var half = new uint[waiting];
                for (int i = 0; i < waiting; i++) half[i] = Peek(_a, fp - (uint)(f.OnStack + i + 1) * 4);
                o.Insert(0, new Frame(f, call, locals, half));
                if (f.Name == "threadmain") return o;
                for (int i = 0; i < f.Registers; i++) r[i] = Peek(_a, fp + (uint)i * 4);
                r[7] = Peek(_a, fp + (uint)f.Registers * 4);
                back = Peek(_a, fp + (uint)f.Registers * 4 + 4);
                sp = fp + (uint)f.Registers * 4 + 8;
            }
            return null;
        }

        /// <summary>The same stack in the new program. Null if the script can't go on from where it is.</summary>
        List<Frame>? Translate(List<Frame> frames, Info was, Info now)
        {
            var o = new List<Frame>();
            foreach (var f in frames)
            {
                bool ours = _ours.Contains(f.F.Name);
                FunctionInfo? n = null;
                int call = NewName(f.F.Name) is { } name && _now.Map.Functions.TryGetValue(name, out n) ? CallNow(f.F, n, f.Call) : -1;
                if (call < 0) break;
                var locals = new uint[n!.Registers + n.OnStack];
                for (int i = 0; i < locals.Length && i < f.Locals.Length; i++) locals[i] = ours ? f.Locals[i] : Pointer(f.Locals[i]);
                o.Add(new Frame(n, call, locals, ours ? f.Waiting : f.Waiting.Select(Pointer).ToArray()));
            }
            if (o.Count == frames.Count) return o;

            // The block it's at is gone. Go on at the end of the loop around it, if that's still there.
            for (int k = Math.Min(o.Count, frames.Count - 1); k >= 1; k--)
            {
                var f = frames[k];
                if (!_ours.Contains(f.F.Name) || NewName(f.F.Name) is not { } name || !_now.Map.Functions.TryGetValue(name, out var n)) continue;
                var made = _olds.First(x => x.Made.Function == f.F.Name).Made;
                int place = Place(made, f.F.Calls[f.Call].Line);
                for (int c = f.Call + 1; c < f.F.Calls.Count; c++)
                {
                    var site = f.F.Calls[c];
                    if (Place(made, site.Line) != place) break;
                    if (site.Callee != "yield" || site.Locals > f.F.Calls[f.Call].Locals || CallNow(f.F, n, c) is not (>= 0 and var call)) continue;
                    var locals = new uint[n.Registers + n.OnStack];
                    for (int i = 0; i < locals.Length && i < f.Locals.Length; i++) locals[i] = f.Locals[i];
                    o.RemoveRange(k, o.Count - k);
                    o.Add(new Frame(n, call, locals, Array.Empty<uint>()));
                    if (!_now.Map.Functions.TryGetValue("yield", out var y)) return null;
                    o.Add(new Frame(y, y.Calls.FindLastIndex(x => x.Callee == "swapstack"), new uint[y.Registers + y.OnStack], Array.Empty<uint>()));
                    return o;
                }
            }
            return null;
        }

        /// <summary>The engine's own functions keep addresses of things in memory in their variables.</summary>
        uint Pointer(uint v)
        {
            if (v >> 24 != 2) return v;
            if (ObjectNow(v) is not 0 and var o) return o;
            foreach (var name in new[] { "th", "stacks", "saybuf", "wbuf" })
            {
                var (a, bytes) = _old.Map.Variables[name];
                if (v >= a && v < a + bytes) return v - a + B(name);
            }
            return v;
        }

        /// <summary>Writes a stack the way the functions would have filled it.</summary>
        uint Wind(List<Frame> frames, uint sp)
        {
            var r = new uint[8];
            uint back = 0;
            void Push(uint v) { sp -= 4; Poke(_b, sp, v); }
            foreach (var f in frames)
            {
                Push(back);
                Push(r[7]);
                for (int i = f.F.Registers - 1; i >= 0; i--) Push(r[i]);
                r[7] = sp;
                for (int i = 0; i < f.F.Registers; i++) r[i] = f.Locals[i];
                for (int i = f.F.Registers; i < f.Locals.Length; i++) Push(f.Locals[i]);
                foreach (var w in f.Waiting) Push(w);
                back = f.F.Calls[f.Call].Return;
            }
            Push(back);
            for (int i = 7; i >= 0; i--) Push(r[i]);
            return sp;
        }

        // ------------------------------------------------------------ sound

        void Sound()
        {
            var was = Match(_before.Sounds.Select(s => s.Name).ToList(), _after.Sounds.Select(s => s.Name).ToList());
            int Number(int old) => Array.IndexOf(was, old - 1) + 1; // 0: gone
            var places = _old.Map.Data.Where(d => d.Key.StartsWith("snd")).ToDictionary(d => d.Value.Address, d => int.Parse(d.Key[3..]));
            (uint, uint, bool)? Place(uint address)
            {
                if (!places.TryGetValue(address, out int n) || Number(n) is var k && k == 0 || !_now.Map.Data.TryGetValue("snd" + k, out var d)) return null;
                return (d.Address, (uint)d.Bytes / 4, _before.Sounds[n - 1].Rate != _after.Sounds[k - 1].Rate || !_before.Sounds[n - 1].Wav.AsSpan().SequenceEqual(_after.Sounds[k - 1].Wav));
            }
            _b.TakeSoundFrom(_a, Place);
            if (_now.Map7.Variables.TryGetValue("chan", out var chan))
                for (uint i = 0; i < 16; i++) if (Peek(_b, chan.Address + i * 4) is > 0 and var id) Poke(_b, chan.Address + i * 4, (uint)Number((int)id));
            // Sounds that were asked for but haven't started yet.
            const uint shared = 0x023FE000;
            for (uint i = Peek(_b, shared + 17 * 4); i != Peek(_b, shared + 16 * 4); i++)
            {
                uint e = shared + (32 + (i & 31) * 4) * 4;
                if (Peek(_b, e) == 5) Poke(_b, e + 4, (uint)Number((int)Peek(_b, e + 4)));
                if (Peek(_b, e) != 1) continue;
                if (Place(Peek(_b, e + 4)) is not ({ } at, { } words, _)) { Poke(_b, e, 0); continue; }
                uint info = Peek(_b, e + 12);
                Poke(_b, e + 4, at); Poke(_b, e + 8, words);
                Poke(_b, e + 12, (info & 0x1FFFF) | ((uint)Number((int)(info >> 17)) << 17));
            }
        }
    }
}
