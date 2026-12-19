using System.Windows;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for putting changed blocks into a running game.</summary>
static partial class SelfTestGame
{
    /// <summary>A running game that can be changed while it runs.</summary>
    sealed class LiveRig
    {
        public GameProject P;
        public LiveGame G;
        public NdsMachine M = new();
        public Sprite S => P.Sprites[1];
        public int Waited;
        public long Slowest;

        public LiveRig(GameProject p)
        {
            P = p;
            var b = GameBuilder.Build(p);
            G = b.Symbols!.Live!;
            M.Clock = () => new DateTime(2026, 5, 6, 7, 8, 9);
            M.Boot(b.Rom);
        }

        public LiveRig Go(int frames) { for (int i = 0; i < frames; i++) M.RunFrame(); return this; }

        public LiveRig Change(Action<GameProject> edit)
        {
            P = P.Copy();
            edit(P);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var b = GameBuilder.Build(P);
            var ready = LiveSwap.Prepare(b.Rom, b.Symbols!.Live!) ?? throw new InvalidOperationException("the changed game didn't get ready");
            Slowest = Math.Max(Slowest, clock.ElapsedMilliseconds);
            for (Waited = 0; !LiveSwap.Resting(M, G); Waited++)
            {
                if (Waited > 180) throw new InvalidOperationException("the running game never rests");
                LiveSwap.Hold(M, G);
                M.RunFrame();
            }
            LiveSwap.Move(M, G, ready, b.Symbols.Live!);
            (M, G) = (ready, b.Symbols.Live!);
            return this;
        }

        uint At(uint a) => NdsMachine.R32(M.MainRam, (int)(a & 0x3FFFFF));
        public double Var(string name) => (int)At(G.Var(G.Variables[G.Project.Variables.FindIndex(v => v.Name == name)])) / 4096.0;
        public double[] List(int l) { uint a = G.Var(G.Lists[l]); return Enumerable.Range(1, (int)At(a)).Select(i => (int)At(a + (uint)i * 4) / 4096.0).ToArray(); }
        public int Word(int sprite, int word) => At(G.Var("orig") + (uint)sprite * 4) is var o and not 0 ? (int)At(o + (uint)word * 4) : 0;
        public double X(int sprite = 1) => Word(sprite, 2) / 4096.0;
        public double Y(int sprite = 1) => Word(sprite, 3) / 4096.0;
        public int Copies(int sprite) => Enumerable.Range(0, 64).Count(i => At(G.Var("objs") + (uint)(i * G.Stride * 4)) != 0 && At(G.Var("objs") + (uint)(i * G.Stride * 4 + 4)) == sprite);
        public int Threads => Enumerable.Range(0, 64).Count(i => At(G.Var("th") + (uint)(i * 32 + 12)) != 0);

        /// <summary>Everything that matters in the game: what all sprites and variables are, whatever their place in memory.</summary>
        public string State()
        {
            var o = new System.Text.StringBuilder();
            for (int i = 0; i < 64; i++)
            {
                uint a = G.Var("objs") + (uint)(i * G.Stride * 4);
                if (At(a) == 0) continue;
                o.Append(i).Append(':');
                for (uint k = 1; k < GameBuilder.OwnVariables; k++) o.Append((int)At(a + k * 4)).Append(' ');
                for (int k = 0; k < P.Sprites[(int)At(a + 4)].Variables.Count; k++) o.Append((int)At(a + (uint)(GameBuilder.OwnVariables + k) * 4)).Append(' ');
            }
            foreach (var v in P.Variables) if (v.Name != "extra") o.Append(v.Name).Append('=').Append(Var(v.Name)).Append(' ');
            o.Append(At(G.Var("rng"))).Append(' ').Append(Threads);
            return o.ToString();
        }
    }

    public static void Live(Action<string, bool> Check)
    {
        LiveExact(Check);
        LiveEdits(Check);
        LiveSounds(Check);
        RunningBlocks(Check);
        LiveWindow(Check);
    }

    /// <summary>Where every script is while the game runs: in loops, in "if", and inside a block of its own.</summary>
    static void RunningBlocks(Action<string, bool> Check)
    {
        var r = new Rig("v", "w");
        var c = new CustomBlock { Name = "rest" };
        r.S.Blocks.Add(c);
        r.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "v", 1), B("wait", 0.5) })));
        r.S.Scripts.Add(Script(300, 0, B("start"), B("setvar", "w", 1), B("if", B("eq", 1, 1), new[] { B("repeat", 3, new[] { B("say", "hi"), Block.Create("call", "rest") }) })));
        r.S.Scripts.Add(Script(0, 400, Block.Create("define", "rest"), B("wait", 30)));
        r.S.Scripts.Add(Script(0, 600, B("onkey", "A"), B("changevar", "w", 1)));
        r.Go(40);
        var live = r.Built.Symbols!.Live!;
        var at = LiveSwap.Running(r.M, live);
        string Name(int[] p)
        {
            var list = r.P.Sprites[p[0]].Scripts[p[1]].Blocks;
            Block? b = null;
            for (int i = 2; i < p.Length; i += 2) { b = list[p[i]]; if (i + 1 < p.Length) list = b.Inside[p[i + 1]]; }
            return $"{p[1]}:{b?.Op}";
        }
        var names = at.Select(Name).OrderBy(x => x).ToList();
        Check($"running blocks: every script, at its block ({string.Join(", ", names)})", names.SequenceEqual(new[] { "0:wait", "1:call", "2:wait" }));
        bool clean = !r.Built.Code.Contains("//@");
        Check("running blocks: the code has no marks left in it", clean);
    }

    /// <summary>A game that moves to another machine again and again has to go on exactly like one that doesn't.</summary>
    static void LiveExact(Action<string, bool> Check)
    {
        var games = new (string Name, GameProject P, int Frames, int Every)[]
        {
            ("Star Catcher", StarCatcher(), 700, 41), ("Paint Pad", PaintPad(), 260, 37), ("First 3D", First3D(), 160, 29), ("Balloon Blaster", BalloonBlaster(), 260, 41), ("Coin Island", CoinIsland(), 260, 43), ("Planet Hills", PlanetHills(), 160, 31),
        };
        foreach (var (name, p, frames, every) in games)
        {
            static int Keys(int i) => (i / 50 % 5) switch { 1 => 1 << NdsMachine.KeyRight, 2 => 1 << NdsMachine.KeyLeft | 1 << NdsMachine.KeyA, 3 => 1 << NdsMachine.KeyUp, 4 => 1 << NdsMachine.KeyX, _ => 0 };
            // In Paint Pad the stylus draws lines, so the drawing has to move along too.
            void Touch(LiveRig r, int i)
            {
                if (name != "Paint Pad") return;
                (r.M.TouchDown, r.M.TouchX, r.M.TouchY) = (i > 25 && i % 60 < 45, 30 + i % 60 * 4, 20 + i / 60 * 25);
            }
            static uint[] Bottom(LiveRig r) { lock (r.M.Screens) return r.M.Screens.Skip(49152).Take(49152).ToArray(); }
            var still = new LiveRig(p.Copy());
            var states = new string[frames];
            for (int i = 0; i < frames; i++) { still.M.Buttons = Keys(i); Touch(still, i); still.Go(1); if (i % 5 == 0) states[i] = still.State(); }
            foreach (bool other in new[] { false, true })
            {
                var moves = new LiveRig(p.Copy());
                int swaps = 0, wrong = -1, extra = 0;
                string a = "", b = "";
                for (int i = 0; i < frames && wrong < 0; i++)
                {
                    moves.M.Buttons = Keys(i);
                    Touch(moves, i);
                    moves.Go(1);
                    if (i > 20 && i % every == 0 && LiveSwap.Resting(moves.M, moves.G))
                    {
                        // With other things in memory everything has another address; scripts mustn't notice.
                        moves.Change(q =>
                        {
                            if (!other) return;
                            foreach (var s in q.Sprites.Where((_, n) => n % 2 == extra % 2)) s.Variables.Add(new Variable { Name = FreshExtra(s) });
                            q.Variables.Insert(0, new Variable { Name = "extra" });
                            q.Backdrops.Insert(0, new Backdrop { Name = "more" + extra, Color = 0x102030 });
                            q.TopBackdrop++; q.BottomBackdrop++;
                            q.Sprites[^1].Scripts.Insert(0, Script(0, 0, B("receive", "none such"), B("repeat", 2 + extra, new[] { B("move", 1) })));
                            extra++;
                        });
                        swaps++;
                        if (other) foreach (var s in moves.P.Sprites) s.Variables.RemoveAll(v => v.Name.StartsWith("extra"));
                        moves.P.Variables.RemoveAll(v => v.Name == "extra");
                    }
                    if (moves.M.Crashed(out _)) wrong = i;
                    if (i % 5 != 0 || other) continue;
                    if ((a = states[i]) != (b = moves.State())) wrong = i;
                }
                if (other && wrong < 0) { (a, b) = (still.Summary(), moves.Summary()); if (a != b) wrong = frames; }
                if (name == "Paint Pad")
                {
                    uint[] one = Bottom(still), two = Bottom(moves);
                    int drawn = one.Count(c => (c & 0xFFFFFF) != 0xFFFFFF), differ = one.Where((c, n) => c != two[n]).Count();
                    Check($"live: the drawing stays{(other ? " with everything somewhere else in memory" : "")} ({drawn} points, {differ} different)", drawn > 4000 && differ == 0);
                }
                Check($"live: {name} goes on exactly the same{(other ? " with everything somewhere else in memory" : "")} ({swaps} times, {moves.Slowest} ms at most)" + (wrong >= 0 ? $" NOT at {wrong}: {Difference(a, b)}" : ""), wrong < 0 && swaps >= 4);
            }
        }
    }

    static string FreshExtra(Sprite s) => "extra" + s.Variables.Count;
    static string Summary(this LiveRig r) => string.Join(" ", r.P.Variables.Where(v => v.Name != "extra").Select(v => $"{v.Name}={r.Var(v.Name)}")) + " " + string.Join(" ", Enumerable.Range(1, r.P.Sprites.Count - 1).Select(i => $"{r.X(i):0.##},{r.Y(i):0.##}x{r.Copies(i)}")) + " " + r.Threads;
    static string Difference(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        i = Math.Max(0, i - 60);
        string Part(string s) => s.Substring(Math.Min(i, s.Length), Math.Min(140, Math.Max(0, s.Length - i)));
        return $"[{Part(a)}] / [{Part(b)}]";
    }

    static GameProject LiveGameWith(params string[] variables)
    {
        var p = Starter();
        foreach (var v in variables) p.Variables.Add(new Variable { Name = v });
        p.Messages = new() { "go" };
        return p;
    }

    static Block In(GameProject p, int script, params int[] path)
    {
        var l = p.Sprites[1].Scripts[script].Blocks;
        for (int i = 0; i < path.Length - 1; i++) l = l[path[i]].Inside[0];
        return l[path[^1]];
    }

    static void LiveEdits(Action<string, bool> Check)
    {
        // A number in a loop, while another script counts.
        var p = LiveGameWith("count", "other");
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("setvar", "count", 0), B("forever", new[] { B("changevar", "count", 1) })));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "other", 1) })));
        var r = new LiveRig(p).Go(60);
        double c0 = r.Var("count"), o0 = r.Var("other");
        r.Change(q => In(q, 0, 2, 0).Inputs[1].Value = "100");
        Check("live: nothing is lost at the moment of the change", r.Var("count") == c0 && r.Var("other") == o0 && c0 > 10);
        r.Go(20);
        Check($"live: a changed number counts right away ({r.Var("count") - c0} and {r.Var("other") - o0})", r.Var("count") - c0 is >= 900 and <= 1100 && r.Var("other") - o0 is >= 9 and <= 11);

        // Blocks added to and taken out of a loop.
        r.Change(q => In(q, 0, 2).Inside[0].Insert(0, B("sety", 33)));
        double x = r.X(); c0 = r.Var("count");
        r.Go(6);
        Check("live: a block added to a loop", r.Y() == 33 && r.Var("count") > c0 && r.X() == x);
        r.Change(q => In(q, 0, 2).Inside[0].RemoveAt(1)).Go(4);
        c0 = r.Var("count");
        r.Go(20);
        Check("live: a block taken out of a loop", r.Var("count") == c0 && r.Var("other") > o0);

        // Above the loop: the script has to run from the top to show it.
        r.Change(q => In(q, 0, 1).Inputs[1].Value = "7").Go(6);
        Check("live: a change above the loop runs the script again", r.Var("count") == 7 && r.Var("other") > o0 + 10);

        // A whole new script, and deleting one.
        r.Change(q => q.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "count", 5) })))).Go(20);
        Check($"live: a new script starts ({r.Var("count")})", r.Var("count") is >= 50 and <= 60);
        r.Change(q => q.Sprites[1].Scripts.RemoveAt(1)).Go(4);
        o0 = r.Var("other"); c0 = r.Var("count");
        r.Go(20);
        Check("live: a deleted script stops", r.Var("other") == o0 && r.Var("count") > c0);

        // A finished script that gets more blocks, and the loop pulled off again.
        r = new LiveRig(LiveGameWith("v"));
        r.Change(q => q.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("goto", 12, 34)))).Go(6);
        Check("live: a first script in an empty game", r.X() == 12 && r.Y() == 34);
        r.Change(q => q.Sprites[1].Scripts[0].Blocks.Add(B("forever", new[] { B("changevar", "v", 1) }))).Go(20);
        Check("live: a finished script runs again when it gets more blocks", r.Var("v") >= 8);
        r.Change(q => q.Sprites[1].Scripts[0].Blocks.RemoveAt(2)).Go(4);
        c0 = r.Var("v"); r.Go(10);
        Check("live: a loop pulled off its script stops", r.Var("v") == c0 && r.Threads == 0);

        // In the middle of a wait in two repeats, with a custom block around it.
        p = LiveGameWith("inner", "outer", "done");
        p.Sprites[1].Blocks.Add(new CustomBlock { Name = "work", Inputs = { new CustomInput { Name = "step" } } });
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("repeat", 3, new[] { B("changevar", "outer", 1), Call("work", 2) }), B("setvar", "done", 1)));
        p.Sprites[1].Scripts.Add(Script(0, 0, Block.Create("define", "work"), B("repeat", 4, new[] { B("wait", 0.1), B("changevar", "inner", Block.Create("arg", "step")) })));
        for (int when = 8; when <= 92; when += 7)
        {
            r = new LiveRig(p.Copy()).Go(when);
            r.Change(q => { q.Variables.Insert(0, new Variable { Name = "more" }); q.Sprites[1].Scripts[1].Blocks[1].Inside[0].Insert(0, B("turnright", 1)); });
            r.Go(140);
            if (r.Var("inner") != 24 || r.Var("outer") != 3 || r.Var("done") != 1 || when == 92)
            {
                Check($"live: repeats and a custom block keep their place ({r.Var("inner")} {r.Var("outer")} {r.Var("done")} at {when})", r.Var("inner") == 24 && r.Var("outer") == 3 && r.Var("done") == 1);
                break;
            }
        }
        // The block where a script waits is deleted: it goes on in the same loop.
        p = LiveGameWith("turns", "before");
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("changevar", "before", 1), B("forever", new[] { B("changevar", "turns", 1), B("wait", 5) })));
        r = new LiveRig(p).Go(60);
        r.Change(q => In(q, 0, 2).Inside[0].RemoveAt(1)).Go(20);
        Check($"live: deleting the block a script waits at ({r.Var("turns")})", r.Var("turns") is >= 10 and <= 12 && r.Var("before") == 1);

        // Clones, own variables, a new one among them, and renaming.
        p = LiveGameWith("sum");
        p.Sprites[1].Variables.Add(new Variable { Name = "mine" });
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("repeat", 5, new[] { B("changevar", "mine", 1), B("clone", "myself") })));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("onclone"), B("forever", new[] { B("wait", 0.2), B("changevar", "sum", Var("mine")) })));
        r = new LiveRig(p).Go(60);
        c0 = r.Var("sum");
        r.Change(q => { for (int i = 0; i < 3; i++) q.Sprites[1].Variables.Insert(0, new Variable { Name = "new" + i }); q.Lists.Add("things"); }).Go(60);
        double d1 = r.Var("sum") - c0;
        Check($"live: clones stay and keep their own variables ({r.Copies(1)} copies, {c0}, {d1})", r.Copies(1) == 6 && d1 is >= 45 and <= 90);
        c0 = r.Var("sum");
        r.Change(q => { q.RenameInBlocks("mine", "ours", new[] { "variable" }, "var", q.Sprites[1]); q.Sprites[1].Variables[3].Name = "ours"; q.RenameInBlocks("sum", "total", new[] { "variable" }, "var"); q.Variables[0].Name = "total"; });
        Check("live: renamed variables keep their numbers", r.Var("total") == c0);
        r.Go(60);
        Check("live: renaming doesn't start anything again", r.Var("total") - c0 is >= 45 and <= 90 && r.Copies(1) == 6);
        r.Change(q => In(q, 1, 1, 0).Inputs[0].Value = "0.05").Go(10);
        c0 = r.Var("total"); r.Go(60);
        Check($"live: a change in what clones do ({r.Var("total") - c0})", r.Var("total") - c0 >= 15 * 12);

        // The sprite's panel, a new sprite, a deleted one, the order of sprites.
        p = LiveGameWith("v");
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "v", 1) })));
        r = new LiveRig(p).Go(30);
        r.Change(q => { q.Sprites[1].X = 40; q.Sprites[1].Size = 50; q.Sprites[1].Direction = 0; }).Go(4);
        Check("live: the sprite's panel", r.X() == 40 && r.Word(1, 5) == 50 * 4096 && r.Word(1, 4) == 0 && r.Var("v") > 10);
        c0 = r.Var("v");
        r.Change(q => q.Sprites.Insert(1, new Sprite { Name = "New", X = -50, Y = 5, Costumes = q.Sprites[1].Costumes.ToList(), Scripts = { Script(0, 0, B("start"), B("forever", new[] { B("changex", 1) })) } })).Go(20);
        Check($"live: a new sprite, and the old one stays itself ({r.X(1)} {r.X(2)})", r.X(1) is > -45 and < -30 && r.Y(1) == 5 && r.X(2) == 40 && r.Var("v") > c0);
        r.Change(q => q.Sprites.RemoveAt(1)).Go(10);
        Check("live: a deleted sprite is gone", r.Copies(1) == 1 && r.Copies(2) == 0 && r.X(1) == 40 && r.Threads == 1);

        // Costumes and backdrops, by name.
        p = LiveGameWith();
        p.Sprites[1].Costumes = new() { Costume.From("a", Fill(8, 8, (_, _) => 0xFFFF0000)), Costume.From("b", Fill(8, 8, (_, _) => 0xFF00FF00)) };
        (p.Sprites[1].X, p.Sprites[1].Y) = (0, 0);
        p.Backdrops.Add(new Backdrop { Name = "night", Color = 0x000080 });
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("costume", "b"), B("backdrop", "top", "night")));
        r = new LiveRig(p).Go(30);
        uint Pixel(int px, int py) { lock (r.M.Screens) return Enumerable.Range(0, 3).Aggregate(0u, (o, i) => o | ((r.M.Screens[py * 256 + px] >> (i * 8) & 0xFF) switch { > 200 => 0xF8u, > 80 => 0x80u, _ => 0u }) << (i * 8)); }
        Check("live: before the costumes change", Pixel(128, 96) == 0x00F800 && Pixel(10, 100) == 0x000080);
        r.Change(q => { q.Sprites[1].Costumes.Insert(0, Costume.From("c", Fill(8, 8, (_, _) => 0xFF0000FF))); q.Backdrops.Insert(0, new Backdrop { Name = "day", Color = 0xFFFFFF }); q.TopBackdrop++; q.BottomBackdrop++; });
        bool flash = false;
        for (int i = 0; i < 10; i++) { r.Go(1); flash |= Pixel(128, 96) != 0x00F800 || Pixel(10, 100) != 0x000080; }
        Check("live: costume and backdrop stay when others are added, without a flash", !flash);
        r.Change(q => q.Sprites[1].Costumes[2] = Costume.From("b", Fill(8, 8, (_, _) => 0xFFF8F800))).Go(10);
        Check($"live: a repainted costume ({Pixel(128, 96):X6})", Pixel(128, 96) == 0xF8F800);
        r.Change(q => q.TopBackdrop = 0).Go(6);
        Check("live: another backdrop picked to start with", Pixel(10, 100) == 0xF8F8F8);

        // 2D becomes 3D and back, in the middle of it all.
        p = LiveGameWith("v");
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "v", 1) })));
        r = new LiveRig(p).Go(30);
        c0 = r.Var("v");
        r.Change(q => q.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube")))).Go(20);
        Check("live: a sprite turns into a 3D model", r.Word(1, 16) == 1 && r.Var("v") > c0 && !r.M.Crashed(out _));
        r.Change(q => q.Sprites[1].Scripts[1].Blocks[1].Inputs[0].Value = Models3D.Names.First(n => n != "cube")).Go(20);
        Check("live: another model", r.Word(1, 16) == 1 && !r.M.Crashed(out _));
        r.Change(q => q.Sprites[1].Scripts.RemoveAt(1)).Go(20);
        Check("live: flat again", r.Word(1, 16) == 0 && r.Word(1, 4) == 90 * 4096 && r.Var("v") > c0 + 20 && !r.M.Crashed(out _));

        // Broadcast and wait, 60 pictures a second, and a game that's too slow to ever rest.
        p = LiveGameWith("done", "slow");
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("broadcastwait", "go"), B("setvar", "done", 1)));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("receive", "go"), B("wait", 1)));
        r = new LiveRig(p).Go(30);
        r.Change(q => { q.FramesPerSecond = 60; q.Variables.Insert(0, new Variable { Name = "a" }); q.Sprites[1].Variables.Add(new Variable { Name = "b" }); });
        r.Go(20); bool early = r.Var("done") != 0; r.Go(40);
        Check("live: broadcast and wait still waits for the same script", !early && r.Var("done") == 1);
        p = LiveGameWith("slow");
        p.Sprites[1].Blocks.Add(new CustomBlock { Name = "busy", Fast = true });
        p.Sprites[1].Scripts.Add(Script(0, 0, Block.Create("define", "busy"), B("repeat", 60000, new[] { B("changevar", "slow", 0.001) })));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { Call("busy") })));
        r = new LiveRig(p).Go(60);
        r.Change(q => q.Sprites[1].Scripts[1].Blocks[1].Inside[0].Add(B("setx", 77))).Go(90);
        Check($"live: a game that's very busy (waited {r.Waited} pictures)", r.X() == 77);
    }

    static Block Call(string name, params object[] inputs)
    {
        var b = Block.Create("call", name);
        foreach (var i in inputs) b.Inputs.Add(i is Block x ? new BlockInput { Block = x } : new BlockInput { Value = i.ToString()! });
        return b;
    }

    static void LiveSounds(Action<string, bool> Check)
    {
        static GameSound Tone(string name, double hz, double seconds) => new()
        {
            Name = name,
            Wav = AudioTools.ToWav(new Audio(new[] { Enumerable.Range(0, (int)(seconds * 16000)).Select(i => (short)(Math.Sin(i * hz * 2 * Math.PI / 16000) * 12000)).ToArray() }, 16000)),
        };
        static double Pitch(LiveRig r, int frames)
        {
            var all = new List<short>(); var part = new short[4096];
            while (r.M.TakeAudio(part) > 0) { }
            for (int i = 0; i < frames; i++) { r.Go(1); for (int n; (n = r.M.TakeAudio(part)) > 0;) all.AddRange(part.Take(n)); }
            int cross = 0; short was = 0;
            for (int i = 0; i < all.Count; i += 2) { if (was < 0 && all[i] > 300) cross++; if (Math.Abs((int)all[i]) > 300) was = all[i]; } // not the noise around 0
            return cross / (all.Count / 2.0 / NdsMachine.SampleRate);
        }
        var p = LiveGameWith("v");
        p.Sounds.Add(Tone("music", 440, 2));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("playloop", "music"), B("forever", new[] { B("changevar", "v", 1) })));
        var r = new LiveRig(p).Go(30);
        double a = Pitch(r, 30);
        r.Change(q => { q.Sounds.Insert(0, Tone("ping", 1000, 1)); In(q, 0, 2).Inside[0].Add(B("changex", 0)); q.Sprites[1].Scripts.Add(Script(0, 0, B("receive", "go"), B("playsound", "ping"))); });
        double b = Pitch(r, 30);
        Check($"live: music plays on ({a:0} Hz, {b:0} Hz)", Math.Abs(a - 440) < 15 && Math.Abs(b - 440) < 15);
        r.Change(q => q.Sounds[1] = Tone("music", 660, 2));
        double c = Pitch(r, 30);
        Check($"live: changed music is heard ({c:0} Hz)", Math.Abs(c - 660) < 20);
        r.Change(q => q.Sprites[1].Scripts[0].Blocks.RemoveAt(1));
        Check($"live: deleted music stops ({Pitch(r, 30):0} Hz)", Pitch(r, 30) < 1);
    }

    /// <summary>The whole way: changing blocks on the Code page while the game runs beside it.</summary>
    static void LiveWindow(Action<string, bool> Check)
    {
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        void Wait(Func<bool> until, int most = 8000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && clock.ElapsedMilliseconds < most)
            {
                var f = new DispatcherFrame();
                var t = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) => f.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(f);
                t.Stop();
            }
        }
        try
        {
            win.Show();
            var tab = win.BlockGame;
            var p = LiveGameWith("v");
            p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "v", 1) })));
            p.Lists.Add("scores");
            p.Stage.Scripts.Add(Script(0, 0, B("start"), B("listadd", 7, "scores"), B("listadd", 2.5, "scores")));
            tab.Load(p, null);
            var emu = win.Emulator;
            Check("live window: the game starts", win.RunGame() && emu.Symbols?.Live != null);
            Wait(() => tab.GameView.Canvas.RunningForTest.Scripts > 0, 3000);
            tab.Select(tab.Project.Sprites[1]);
            Wait(() => tab.GameView.Canvas.RunningForTest.Blocks > 0, 3000);
            var running = tab.GameView.Canvas.RunningForTest;
            TestPicture(tab.GameView.Canvas, "running-blocks");
            Check($"live window: the running script glows, and its block is marked ({running})", running == (1, 1));

            // The variables window
            var watch = win.OpenWatcher();
            (watch.Left, watch.Top) = (-4000, -3000);
            string Shown(string name) => watch.Shown.FirstOrDefault(x => x.Name == name).Value ?? "";
            Wait(() => Shown("v").Length > 0 && Shown("2") == "2.5", 3000);
            string a = Shown("v");
            Wait(() => Shown("v") != a, 1000);
            bool lit = watch.Shown.Any(x => x.Name == "v" && x.Lit);
            string names = string.Join(", ", watch.Shown.Select(x => $"{x.Name}={x.Value}"));
            TestPicture((FrameworkElement)watch.Content, "variables-window");
            Check($"variables window: shows everything and what changes ({names})", double.TryParse(Shown("v"), System.Globalization.CultureInfo.InvariantCulture, out double v1) && v1 > double.Parse(a, System.Globalization.CultureInfo.InvariantCulture) && lit
                && Shown("length") == "2" && Shown("1") == "7" && Shown("2") == "2.5" && Shown("x position").Length > 0 && Shown("direction") == "90");
            watch.Set("v", "5000");
            Wait(() => V() >= 5000, 1000);
            Check($"variables window: a number typed in changes the game ({V()})", V() >= 5000 && V() < 5100);
            watch.Set("v", "20");
            Wait(() => V() < 100, 1000);
            watch.Close();
            double V() => emu.Machine is { } m && emu.Symbols?.Live is { } g ? (int)NdsMachine.R32(m.MainRam, (int)(g.Var(g.Variables[0]) & 0x3FFFFF)) / 4096.0 : -1;
            Wait(() => V() > 15);
            var first = emu.Machine;
            double before = V();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            tab.Edit(() => tab.Project.Sprites[1].Scripts[0].Blocks[1].Inside[0][0].Inputs[1].Value = "1000");
            Wait(() => V() > 1000);
            Check($"live window: a change shows in {clock.ElapsedMilliseconds} ms ({before} → {V()})", V() > 1000 && V() % 1000 >= before && emu.Machine != first && emu.IsRunning && clock.ElapsedMilliseconds < 4000);

            var second = emu.Machine;
            tab.Edit(() => tab.Project.Sprites[1].Scripts[0].X += 50);
            tab.Select(tab.Project.Stage);
            Wait(() => false, 1200);
            Check("live window: moving blocks around changes nothing in the game", emu.Machine == second);

            tab.Undo(); tab.Undo();
            Wait(() => emu.Machine != second);
            Wait(() => false, 200);
            double now = V(); Wait(() => false, 400);
            Check($"live window: undo goes into the game as well ({V() - now})", emu.Machine != second && V() - now is > 2 and < 60);

            // Too big for a DS: the game goes on, and it says why.
            var third = emu.Machine;
            tab.Edit(() => { for (int i = 0; i < 40; i++) tab.Project.Sprites[1].Costumes.Add(Costume.From("big" + i, Fill(64, 64, (x, y) => 0xFF000000 | (uint)(x * 4 + y * 1024 + i * 70000)))); });
            Wait(() => false, 2500);
            now = V(); Wait(() => false, 300);
            Check("live window: a change that can't be built leaves the game running", emu.Machine == third && emu.IsRunning && V() > now);
            tab.Undo();
            Wait(() => false, 1500);

            // Paused: the change waits for Run or goes in right away, and the game doesn't start by itself.
            emu.Pause();
            var fourth = emu.Machine;
            tab.Edit(() => tab.Project.Sprites[1].Scripts[0].Blocks[1].Inside[0][0].Inputs[1].Value = "5000");
            Wait(() => emu.Machine != fourth, 2500);
            bool paused = !emu.IsRunning;
            now = V();
            emu.Resume();
            Wait(() => V() >= now + 5000);
            Check("live window: a paused game stays paused, and has the change afterwards", paused && V() >= now + 5000);

            // Next picture: paused, one click runs one picture, and the blocks still show where the game is.
            emu.Pause();
            Wait(() => false, 300);
            double s0 = V();
            var seen = new List<double>();
            for (int k = 0; k < 3; k++) { emu.Step(); Wait(() => false, 150); seen.Add((V() - s0) / 5000); }
            double stepped = V() - s0;
            Wait(() => tab.GameView.Canvas.RunningForTest.Blocks > 0, 1000);
            Check($"next picture: 3 clicks run 3 pictures ({string.Join(" ", seen)}), the game stays paused, and the blocks still glow ({tab.GameView.Canvas.RunningForTest})", stepped == 15000 && !emu.IsRunning && tab.GameView.Canvas.RunningForTest.Blocks > 0);
            emu.Resume();

            // A variable that's held still in the memory finder stays held, wherever it is now.
            win.OpenFinder().Finder.Hold("v", 42 * 4096);
            var held = emu.Machine;
            tab.Edit(() => tab.Project.Variables.Add(new Variable { Name = "w" }));
            tab.Edit(() => tab.Project.Sprites[1].Scripts[0].Blocks[1].Inside[0].Add(B("changevar", "w", 1)));
            Wait(() => emu.Machine != held);
            Wait(() => false, 300);
            Check($"live window: a held variable stays held ({V()})", emu.Machine != held && Math.Abs(V() - 42) < 1 || V() == 5042);

            // Another game is opened: the running one has nothing to do with it.
            var fifth = emu.Machine;
            tab.Load(LiveGameWith("other"), null);
            tab.Edit(() => tab.Project.Sprites[1].X = 5);
            Wait(() => false, 1200);
            Check("live window: opening another game leaves the running one alone", emu.Machine == fifth);
            emu.Stop();
        }
        finally { win.BlockGame.Load(Blank("done"), null); win.Close(); }
    }
}
