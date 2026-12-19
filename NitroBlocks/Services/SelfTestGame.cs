using System.IO;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Stage 7 self-tests: the code compiler, the engine, blocks and whole games running in the emulator.</summary>
static partial class SelfTestGame
{
    public static void Run(Action<string, bool> Check, string dir)
    {
        Language(Check);
        Blocks(Check);
        Games(Check, dir);
        ThreeD(Check);
        Uploads(Check, dir);
    }

    static NdsMachine RunCode(string source, int frames = 30)
    {
        var c = new NitroC(true, 0x02300000);
        c.Add(source);
        var m = new NdsMachine { AudioEnabled = false };
        m.Boot(SelfTestEmu.MiniRom(c.Compile(0x02000000, "main", 0x03002F7C)));
        for (int i = 0; i < frames; i++) m.RunFrame();
        return m;
    }

    static int Word(NdsMachine m, int i) => (int)NdsMachine.R32(m.MainRam, 0x200000 + i * 4);

    static void Language(Action<string, bool> Check)
    {
        // Random formulas: the DS must get the same answers as C#.
        var rnd = new Random(7);
        int[] vars = { 5, -3, 1000, 123456789, -77777, 0, 31, -2147483648 };
        const int count = 400;
        var src = new System.Text.StringBuilder("int g; int garr[8];\nvoid main()\n{\n");
        for (int i = 0; i < 8; i++) src.Append($"    int v{i} = {(vars[i] < 0 ? "0 - " + -(long)vars[i] : vars[i])};\n    garr[{i}] = v{i};\n");
        var expect = new int[count];
        (string, int) Make(int depth)
        {
            unchecked
            {
                if (depth == 0 || rnd.Next(6) == 0)
                {
                    int k = rnd.Next(8);
                    switch (rnd.Next(4))
                    {
                        case 0: return ("v" + k, vars[k]);
                        case 1: return ($"garr[{k}]", vars[k]);
                        case 2: int small = rnd.Next(300); return (small.ToString(), small);
                        default: int big = rnd.Next(); return (big.ToString(), big);
                    }
                }
                var (a, x) = Make(depth - 1);
                if (rnd.Next(8) == 0) return rnd.Next(3) switch { 0 => ($"(-{a})", -x), 1 => ($"(~{a})", ~x), _ => ($"(!{a})", x == 0 ? 1 : 0) };
                var (b, y) = Make(depth - 1);
                if (rnd.Next(12) == 0) { var (c, z) = Make(depth - 1); return ($"({a} ? {b} : {c})", x != 0 ? y : z); }
                switch (rnd.Next(17))
                {
                    case 0: return ($"({a} + {b})", x + y);
                    case 1: return ($"({a} - {b})", x - y);
                    case 2: return ($"({a} * {b})", x * y);
                    case 3: return ($"({a} & {b})", x & y);
                    case 4: return ($"({a} | {b})", x | y);
                    case 5: return ($"({a} ^ {b})", x ^ y);
                    case 6: return ($"({a} < {b})", x < y ? 1 : 0);
                    case 7: return ($"({a} >= {b})", x >= y ? 1 : 0);
                    case 8: return ($"({a} == {b})", x == y ? 1 : 0);
                    case 9: return ($"({a} && {b})", x != 0 && y != 0 ? 1 : 0);
                    case 10: return ($"({a} || {b})", x != 0 || y != 0 ? 1 : 0);
                    case 11: { int s = rnd.Next(1, 31); return ($"({a} << {s})", x << s); }
                    case 12: { int s = rnd.Next(1, 31); return ($"({a} >> {s})", x >> s); }
                    case 13: { int s = rnd.Next(1, 31); return ($"({a} >>> {s})", (int)((uint)x >> s)); }
                    case 14: return ($"fmul({a}, {b})", (int)(((long)x * y) >> 12));
                    case 15: if (y != 0 && y != -1) return ($"({a} / {b})", x / y); goto case 0;
                    default: if (y != 0 && y != -1) return ($"({a} % {b})", x % y); goto case 1;
                }
            }
        }
        for (int i = 0; i < count; i++)
        {
            var (e, v) = Make(4);
            expect[i] = v;
            src.Append($"    w32({0x02200000 + i * 4}, {e});\n");
        }
        src.Append("}\n");
        var m = RunCode(src.ToString());
        int bad = Enumerable.Range(0, count).Count(i => Word(m, i) != expect[i]);
        Check($"code: {count} random formulas match ({bad} wrong)", bad == 0 && !m.Crashed(out _));

        m = RunCode("""
            const OUT = 0x02200000;
            int fact(int n) { if (n <= 1) return 1; return n * fact(n - 1); }
            int many(int a, int b, int c, int d, int e, int f) { return a + b * 10 + c * 100 + d * 1000 + e * 10000 + f * 100000; }
            int sum(int n)
            {
                int t = 0; int a = 1; int b = 2; int c = 3; int d = 4; int e = 5; int f = 6; int g = 7; int h = 8;
                for (int i = 1; i <= n; i++) { if (i == 5) continue; if (i == 9) break; t += i; }
                return t + a + b + c + d + e + f + g + h;
            }
            byte bytes[8]; half halves[4];
            int length(int s) { int n = 0; while (r8(s)) { s++; n++; } return n; }
            void main()
            {
                OUT[0] = fact(10);
                OUT[1] = many(1, 2, 3, 4, 5, fact(3));
                OUT[2] = sum(100);
                bytes[3] = 300; halves[2] = 70000;
                OUT[3] = bytes[3]; OUT[4] = halves[2];
                OUT[5] = length("Hello");
                OUT[6] = call(&fact, 5);
                int k = 10;
                do k--; while (k > 4);
                OUT[7] = k;
                OUT[8] = 7 / 0;
                OUT[9] = 1.5;
                OUT[10] = -2.25;
            }
            """);
        Check("code: functions that call themselves", Word(m, 0) == 3628800);
        Check("code: six parameters", Word(m, 1) == 654321);
        Check("code: loops, break, continue, many variables", Word(m, 2) == 31 + 36);
        Check("code: bytes and halves", Word(m, 3) == 44 && Word(m, 4) == 4464);
        Check("code: text and calling by address", Word(m, 5) == 5 && Word(m, 6) == 120);
        Check("code: do-while, divide by zero, decimals", Word(m, 7) == 4 && Word(m, 8) == 0 && Word(m, 9) == 6144 && Word(m, 10) == -9216);
        bool Fails(string s) { try { var c = new NitroC(true, 0x02300000); c.Add(s); c.Compile(0x02000000, "main", 0); return false; } catch (CodeError) { return true; } }
        Check("code: mistakes are reported", Fails("void main() { x = 1; }") && Fails("void main() { nope(); }") && Fails("void main( {") && Fails("int f(int a) { return a; } void main() { f(); }"));
    }

    // ================================================================ blocks

    /// <summary>Runs one script on the Stage-less test sprite and reads variables from the screen's number printer.</summary>
    sealed class Rig
    {
        public readonly GameProject P = Starter();
        public Sprite S => P.Sprites[1];
        public NdsMachine M = null!;
        public BuildResult Built = null!;

        public Rig(params string[] variables)
        {
            P.BottomBackdrop = 0;
            foreach (var v in variables) P.Variables.Add(new Variable { Name = v });
            P.Lists.Add("list");
            P.Lists.Add("out");
        }

        public Rig Go(int frames)
        {
            if (M == null) { Built = GameBuilder.Build(P); M = new NdsMachine(); M.Boot(Built.Rom); }
            for (int i = 0; i < frames; i++) M.RunFrame();
            return this;
        }

        /// <summary>Finds a global's address the same way the compiler hands them out: the blocks' code comes last.</summary>
        public double Var(int i) => NdsMachine.R32(M.MainRam, (int)(Base() + i * 8 - 0x02000000)) is var v ? (int)v / 4096.0 : 0;
        public double[] List(int l)
        {
            int at = (int)(Base() + P.Variables.Count * 8 + l * 804 - 0x02000000);
            return Enumerable.Range(1, (int)NdsMachine.R32(M.MainRam, at)).Select(k => (int)NdsMachine.R32(M.MainRam, at + k * 4) / 4096.0).ToArray();
        }

        uint Base()
        {
            // Everything the blocks declare: variables (value + shown flag), lists, then per-sprite shown flags.
            int tail = P.Variables.Count * 8 + P.Lists.Count * 804 + P.Sprites.Sum(s => s.Variables.Count) * 4;
            return GameBuilder.LastArm9BssEnd - (uint)tail;
        }

        public uint Pixel(int screen, int x, int y) { lock (M.Screens) return M.Screens[screen * 49152 + y * 256 + x]; }

        uint Global(string name) => Built.Symbols!.Live!.Map.Variables[name].Address - 0x02000000;
        /// <summary>A word of a sprite's own object (the original, not a clone), like 2 for x.</summary>
        public int ObjWord(int sprite, int word) => (int)NdsMachine.R32(M.MainRam, (int)(NdsMachine.R32(M.MainRam, (int)Global("orig") + sprite * 4) - 0x02000000) + word * 4);
        /// <summary>A row of the text layer (what "write", shown variables and shown values put there).</summary>
        public string TextRow(int screen, int row) => new(Enumerable.Range(0, 32).Select(col =>
        {
            int c = (NdsMachine.R16(M.MainRam, (int)Global("smap") + (screen * 768 + row * 32 + col) * 2) & 0x3FF) - 64;
            return c is >= 32 and < 127 ? (char)c : ' ';
        }).ToArray());
    }

    static bool Near(double a, double b, double by = 0.01) => Math.Abs(a - b) <= by;

    internal static void AllBlocks(Action<string, bool> Check) => Blocks(Check);

    static void Blocks(Action<string, bool> Check)
    {
        // Every block that isn't a hat, compiled with its default values.
        var all = new Rig("v");
        all.P.Worlds.Add("World 1");
        all.P.Models.Add(TestCharacter()); // for the animation blocks
        all.P.Backdrops.Add(new Backdrop { Name = "far away", Color = 0x406080, Section = "Level 2" }); // for the section blocks
        foreach (var d in BlockDefs.All.Where(d => d.Spec.Length > 0 && BlockDefs.Fits(d, false)))
        {
            var b = Block.Create(d.Op);
            for (int i = 0; i < d.Slots.Count; i++)
                if (d.Slots[i].Kind == SlotKind.Menu && BlockCompiler.Choices(all.P, all.S, d.Slots[i].Menu) is { Count: > 0 } ch && !ch.Contains(b.Inputs[i].Value)) b.Inputs[i].Value = ch[0];
            if (d.Shape == BlockShape.Hat) all.S.Scripts.Add(Script(0, 0, b));
            else if (d.Shape == BlockShape.Bool) all.S.Scripts.Add(Script(0, 0, B("start"), B("if", b, Array.Empty<Block>())));
            else if (d.Op == "join") all.S.Scripts.Add(Script(0, 0, B("start"), B("say", b)));
            else if (d.Shape == BlockShape.Reporter) all.S.Scripts.Add(Script(0, 0, B("start"), B("setvar", "v", b)));
            else all.S.Scripts.Add(Script(0, 0, B("start"), b));
        }
        all.Go(60);
        Check($"blocks: all {BlockDefs.All.Count} kinds build and run", !all.M.Crashed(out _) && all.Built.Warnings.Count == 0);
        foreach (var w in all.Built.Warnings) Check("blocks: warning: " + w, false);

        // Math
        var r = new Rig("v");
        var calc = new (Block B, double Want)[]
        {
            (B("add", 1.5, 2.25), 3.75), (B("sub", 1, 4), -3), (B("mul", -2.5, 4), -10), (B("div", 1, 8), 0.125), (B("div", 5, 0), 0),
            (B("mod", -1, 10), 9), (B("mod", 7.5, 2), 1.5), (B("round", 2.5), 3), (B("round", -2.6), -3), (B("math", "floor", -1.5), -2), (B("math", "ceiling", 1.2), 2),
            (B("math", "abs", -7), 7), (B("math", "sqrt", 144), 12), (B("math", "sqrt", 2), 1.4142), (B("math", "sin", 30), 0.5), (B("math", "cos", 60), 0.5),
            (B("math", "cos", 180), -1), (B("math", "tan", 45), 1), (B("math", "atan", 1), 45), (B("math", "atan", -3), -71.565),
            (B("mul", 700, 700), 490000), (B("add", B("gt", 5, 3), 1), 2), (B("sub", 0, B("mul", B("add", 1, 2), B("add", 3, 4))), -21),
        };
        var script = new List<Block> { B("start") };
        foreach (var (b, _) in calc) script.Add(B("listadd", b, "out"));
        r.S.Scripts.Add(Script(0, 0, script.ToArray()));
        var got = r.Go(10).List(1);
        Check("blocks: operators", got.Length == calc.Length);
        for (int i = 0; i < Math.Min(got.Length, calc.Length); i++)
            if (!Near(got[i], calc[i].Want, 0.02)) Check($"blocks: {calc[i].B.Op} {string.Join(" ", calc[i].B.Inputs.Select(x => x.Value))} gave {got[i]}, not {calc[i].Want}", false);

        // Motion and sensing
        r = new Rig("a", "b", "c", "d", "e", "f", "g", "h");
        r.S.Rotation = 0;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("goto", 10, 20), B("point", 0), B("move", 30), B("setvar", "a", B("ypos")),
            B("point", -90), B("move", 25), B("setvar", "b", B("xpos")), B("turnright", 45), B("move", 10), B("setvar", "c", B("xpos")),
            B("goto", 120, 0), B("point", 60), B("bounce"), B("setvar", "d", B("dir")), B("setvar", "e", B("touching", "edge")),
            B("goto", 0, 0), B("glide", 0.5, 60, -40), B("setvar", "f", B("xpos")), B("setvar", "g", B("ypos")), B("setvar", "h", B("timer"))));
        r.Go(60);
        Check("blocks: move and point", Near(r.Var(0), 50) && Near(r.Var(1), -15));
        Check("blocks: turn", Near(r.Var(2), -15 - 7.071, 0.05));
        Check("blocks: bounce off the edge", Near(r.Var(3), -60, 0.5) && r.Var(4) == 0);
        Check("blocks: glide ends in place, on time", r.Var(5) == 60 && r.Var(6) == -40 && Near(r.Var(7), 0.5, 0.12));

        // Loops wait for the screen: 30 turns a second, like Scratch.
        r = new Rig("count", "sum");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "count", 1) })));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("repeat", 10, new[] { B("repeat", 3, new[] { B("changevar", "sum", 1) }) })));
        r.Go(130);
        Check($"blocks: forever runs 30 times a second ({r.Var(0)} in 2 seconds)", r.Var(0) is >= 58 and <= 64);
        Check("blocks: repeat inside repeat", r.Var(1) == 30);

        // Broadcasts, clones, custom blocks, lists
        r = new Rig("order", "clones", "result", "deep");
        r.P.Messages = new() { "go", "other" };
        r.S.Variables.Add(new Variable { Name = "mine" });
        r.S.Scripts.Add(Script(0, 0, B("start"), B("setvar", "order", 1), B("broadcastwait", "go"), B("setvar", "order", B("add", B("mul", Var("order"), 10), 3))));
        r.S.Scripts.Add(Script(0, 0, B("receive", "go"), B("wait", 0.3), B("setvar", "order", B("add", B("mul", Var("order"), 10), 2))));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("repeat", 5, new[] { B("changevar", "mine", 1), B("clone", "myself") })));
        r.S.Scripts.Add(Script(0, 0, B("onclone"), B("changevar", "clones", Var("mine")), B("wait", 0.2), B("deleteclone"), B("changevar", "clones", 1000)));
        r.S.Blocks.Add(new CustomBlock { Name = "add up to", Fast = true, Inputs = { new CustomInput { Name = "n" } } });
        r.S.Blocks.Add(new CustomBlock { Name = "endless", Inputs = { new CustomInput { Name = "n" } } });
        var define = Block.Create("define", "add up to");
        var recursive = Block.Create("call", "add up to");
        recursive.Inputs.Add(new BlockInput { Block = B("sub", Block.Create("arg", "n"), 1) });
        r.S.Scripts.Add(Script(0, 0, define, B("if", B("gt", Block.Create("arg", "n"), 0), new[] { B("changevar", "result", Block.Create("arg", "n")), recursive }), B("repeat", 100, new[] { B("changevar", "result", 1) })));
        var callIt = Block.Create("call", "add up to"); callIt.Inputs.Add(new BlockInput { Value = "4" });
        r.S.Scripts.Add(Script(0, 0, B("start"), callIt));
        var endless = Block.Create("call", "endless"); endless.Inputs.Add(new BlockInput { Value = "4" });
        r.S.Scripts.Add(Script(0, 0, Block.Create("define", "endless"), B("changevar", "deep", 1), endless.Clone()));
        r.S.Scripts.Add(Script(0, 0, B("start"), endless));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("listadd", 5, "list"), B("listadd", 7, "list"), B("listins", 6, 2, "list"), B("listadd", 8, "list"), B("listdel", 1, "list"),
            B("listset", 1, "list", 9), B("listadd", B("listfind", 8, "list"), "out"), B("listadd", B("listlen", "list"), "out"), B("listadd", B("listget", 99, "list"), "out"),
            B("listadd", B("listhas", "list", 7), "out")));
        r.Go(8);
        Check("blocks: fast custom block finishes within one frame", r.Var(2) == 10 + 500);
        r.Go(80);
        Check($"blocks: broadcast and wait ({r.Var(0)})", r.Var(0) == 123);
        Check("blocks: clones copy their own variables and can be deleted", r.Var(1) == 1 + 2 + 3 + 4 + 5);
        Check("blocks: endless recursion ends the script, not the game", r.Var(3) > 5 && !r.M.Crashed(out _));
        Check("blocks: lists", r.List(0).SequenceEqual(new double[] { 9, 7, 8 }) && r.List(1).SequenceEqual(new double[] { 3, 3, 0, 1 }));

        // Buttons and stylus
        r = new Rig("a", "x", "tap", "held", "up", "y", "sx", "sy");
        r.S.Screen = 1; r.S.X = 40; r.S.Y = 30;
        r.S.Scripts.Add(Script(0, 0, B("onkey", "A"), B("changevar", "a", 1)));
        r.S.Scripts.Add(Script(0, 0, B("onkey", "X"), B("changevar", "x", 1)));
        r.S.Scripts.Add(Script(0, 0, B("onkeyup", "A"), B("changevar", "up", 1)));
        r.S.Scripts.Add(Script(0, 0, B("ontap"), B("changevar", "tap", 1), B("setvar", "sx", B("touchx")), B("setvar", "sy", B("touchy"))));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("if", B("key", "left"), new[] { B("changevar", "held", 1) }) })));
        r.Go(20);
        r.M.Buttons = 1 << NdsMachine.KeyA | 1 << NdsMachine.KeyX; r.Go(6);
        r.M.Buttons = 1 << NdsMachine.KeyLeft; r.Go(20);
        r.M.Buttons = 0; r.Go(6);
        r.M.TouchX = 20; r.M.TouchY = 20; r.M.TouchDown = true; r.Go(6); r.M.TouchDown = false; r.Go(6);
        double missed = r.Var(2);
        r.M.TouchX = 168; r.M.TouchY = 66; r.M.TouchDown = true; r.Go(10); r.M.TouchDown = false; r.Go(6);
        Check($"blocks: A and X presses, and letting go ({r.Var(0)}, {r.Var(1)}, {r.Var(4)})", r.Var(0) == 1 && r.Var(1) == 1 && r.Var(4) == 1);
        Check("blocks: button held down", r.Var(3) is >= 8 and <= 12);
        Check("blocks: tapping a sprite", missed == 0 && r.Var(2) == 1 && Near(r.Var(6), 40, 1) && Near(r.Var(7), 30, 1));

        // Looks: pixels on the screen
        r = new Rig("v");
        r.P.Backdrops[0].Color = 0x00FF00;
        r.S.Rotation = 0;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("wait", 0.2), B("setsize", 200), B("wait", 0.3), B("backdrop", "top", "field"), B("setsize", 100), B("toscreen", "bottom"), B("wait", 0.3), B("hide")));
        r.Go(14);
        uint orange = NPalette.FromBgr555(TestGraphics.HeroColors[2]);
        Check("blocks: backdrop color and sprite drawn", r.Pixel(0, 5, 5) == 0xFF00FF00 && r.Pixel(0, 128, 95) == orange && r.Pixel(0, 128 + 26, 96) == 0xFF00FF00);
        r.Go(12);
        Check("blocks: bigger sprite covers more", r.Pixel(0, 128 - 18, 96 + 8) == orange && r.Pixel(0, 128, 96 + 12) != 0xFF00FF00);
        r.Go(22);
        Check("blocks: backdrop picture, other screen", r.Pixel(0, 5, 185) != 0xFF00FF00 && r.Pixel(0, 128, 95) != orange && r.Pixel(1, 128, 95) == orange);
        r.Go(20);
        Check("blocks: hide", r.Pixel(1, 128, 95) == 0xFF00FF00);

        // Sound
        r = new Rig();
        r.S.Scripts.Add(Script(0, 0, B("start"), B("wait", 0.3), B("playsound", "collect"), B("wait", 1), B("note", 69, 0.5)));
        var buf = new short[1 << 18];
        r.Go(20); r.M.TakeAudio(buf);
        (int Peak, double Hz) Listen(int frames)
        {
            r.Go(frames);
            int n = r.M.TakeAudio(buf), peak = 0, cross = 0;
            for (int i = 2; i < n; i += 2) { peak = Math.Max(peak, Math.Abs((int)buf[i])); if (buf[i] > 0 != buf[i - 2] > 0) cross++; }
            return (peak, cross / 2.0 / (n / 2.0 / NdsMachine.SampleRate));
        }
        var quiet = Listen(1);
        var ding = Listen(20);
        Listen(54);
        var note = Listen(12);
        Check($"blocks: start sound (peak {ding.Peak})", quiet.Peak == 0 && ding.Peak > 1500);
        Check($"blocks: play note 69 is 440 Hz (measured {note.Hz:0})", Near(note.Hz, 440, 25));
    }

#if DEBUG
    const int Limit = 3000; // the unoptimized build is several times slower
#else
    const int Limit = 700;
#endif

    // ================================================================ whole games

    static void Games(Action<string, bool> Check, string dir)
    {
        var p = StarCatcher();
        var copy = GameProject.FromBytes(p.ToBytes());
        Check("game: project file round trip", copy.ToBytes().SequenceEqual(p.ToBytes()) && copy.Sprites.Count == p.Sprites.Count);
        var built = GameBuilder.Build(copy);
        Check("game: example builds without warnings", built.Warnings.Count == 0);
        var rom = new NdsRom(built.Rom);
        Check("game: the .nds opens in the Files tab", rom.GameTitle.StartsWith("STARCATCHER") && rom.Arm9Size > 0x1000);
        var m = new NdsMachine();
        m.Boot(built.Rom);
        for (int i = 0; i < 400; i++) m.RunFrame();
        Check("game: runs", !m.Crashed(out _) && m.FrameCount >= 399);
        uint[] a, b;
        lock (m.Screens) a = m.Screens.ToArray();
        m.Buttons = 1 << NdsMachine.KeyRight;
        for (int i = 0; i < 20; i++) m.RunFrame();
        lock (m.Screens) b = m.Screens.ToArray();
        Check("game: moves when played", a.Zip(b).Count(x => x.First != x.Second) > 300);
        m.Buttons = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) m.RunFrame();
        Check($"game: fast enough ({sw.ElapsedMilliseconds} ms per DS second)", sw.ElapsedMilliseconds < Limit);
        // As busy as it gets: 62 clones, each with its own forever loop, checking for touches.
        var busy = new Rig("frames", "hits");
        busy.P.FramesPerSecond = 60;
        busy.S.Scripts.Add(Script(0, 0, B("start"), B("repeat", 62, new[] { B("goto", B("random", -100, 100), B("random", -80, 80)), B("point", B("random", -180, 180)), B("clone", "myself") }),
            B("setvar", "frames", 0), B("forever", new[] { B("changevar", "frames", 1) })));
        busy.S.Scripts.Add(Script(0, 0, B("onclone"), B("forever", new[] { B("move", 2), B("bounce"), B("if", B("touching", "Hero"), new[] { B("changevar", "hits", 1) }) })));
        busy.Go(100);
        double f0 = busy.Var(0);
        sw.Restart();
        busy.Go(120);
        double fps = (busy.Var(0) - f0) / 2;
        Check($"game: 62 busy clones run at {fps:0} of 60 fps ({sw.ElapsedMilliseconds / 2} ms per DS second)", fps >= 15 && busy.Var(1) > 0 && !busy.M.Crashed(out _));
        // Found on a real DS: started from a flashcard menu that leaves the speakers off and memory set up differently.
        foreach (var (name, game) in new[] { ("Star Catcher", built.Rom), ("Coin Island", GameBuilder.Build(CoinIsland()).Rom) })
        {
            (uint[] Picture, int Loud) Play(bool messy, bool dsi = false, bool ready = false)
            {
                var d = new NdsMachine { MessyBoot = messy, DsiBoot = dsi, DsiChipReady = ready };
                d.Boot(game);
                var buf = new short[65536];
                int loud = 0;
                // Things fall at random places, so it can take a while until one is caught and makes a sound.
                for (int i = 0; i < 300 || (loud == 0 && i < 3600); i++)
                {
                    d.Buttons = i % 40 is > 20 and < 30 ? 1 << NdsMachine.KeyA : 0;
                    d.RunFrame();
                    int n = d.TakeAudio(buf);
                    for (int k = 0; k < n; k++) loud = Math.Max(loud, Math.Abs((int)buf[k]));
                }
                lock (d.Screens) return (d.Screens.ToArray(), loud);
            }
            var (clean, l1) = Play(false);
            var (messy, l2) = Play(true);
            Check($"game: {name} has sound on a DSi that starts in its own sound mode", Play(true, true).Loud > 1000);
            Check($"game: {name} has sound on a DSi whose menu already chose DS sound", Play(true, true, true).Loud > 1000);
            Check($"game: {name} has sound and picture from a flashcard menu too (loudness {l1}, {l2})", l1 > 1000 && l2 > 1000 && messy.Distinct().Count() > 10 && clean.Distinct().Count() > 10);
        }
        foreach (var (dsi, ready) in new[] { (false, false), (true, false), (true, true) })
        {
            var t = new NdsMachine { MessyBoot = true, DsiBoot = dsi, DsiChipReady = ready };
            t.Boot(GameBuilder.SoundTest());
            var buf = new short[65536];
            int Press(int keys)
            {
                int loud = 0;
                t.Buttons = keys;
                for (int i = 0; i < 80; i++)
                {
                    if (i == 10) t.Buttons = 0;
                    t.RunFrame();
                    int n = t.TakeAudio(buf);
                    for (int k = 0; k < n; k++) loud = Math.Max(loud, Math.Abs((int)buf[k]));
                }
                return loud;
            }
            int quiet = Press(0), y1 = 0; if (!dsi || ready) y1 = Press(1 << NdsMachine.KeyY);
            int a1 = Press(1 << NdsMachine.KeyA), b1 = Press(1 << NdsMachine.KeyB), x1 = Press(1 << NdsMachine.KeyX), y2 = Press(1 << NdsMachine.KeyY);
            SelfTestEmu.SaveScreens(t, Path.Combine(dir, ready ? "soundtest_dsi2.png" : dsi ? "soundtest_dsi.png" : "soundtest_ds.png"));
            Check($"sound test on a {(ready ? "DSi (DS sound)" : dsi ? "DSi" : "DS")}: {quiet}, A {a1}, B {b1}, X {x1}, Y {y1} {y2}", quiet == 0 && (a1 > 1000) == (!dsi || ready) && (y1 > 1000) == (!dsi || ready) && y2 > 1000 && b1 > 1000 && x1 > 1000 && !t.Crashed(out _));
        }
        bool damaged = false;
        try { GameProject.FromBytes(new byte[] { 1, 2, 3 }); } catch (InvalidDataException) { damaged = true; }
        Check("game: damaged project is refused", damaged);
    }
}
