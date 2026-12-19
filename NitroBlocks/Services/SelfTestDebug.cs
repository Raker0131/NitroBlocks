using System.IO;
using System.Windows;
using System.Windows.Threading;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Stage 11 self-tests: finding numbers in memory, and stopping a game and walking through its code.</summary>
static partial class SelfTestGame
{
    public static void Debugging(Action<string, bool> Check)
    {
        Searching(Check);
        Finds(Check);
        Walking(Check);
        Pages(Check);
    }

    static void Searching(Action<string, bool> Check)
    {
        Check("memory: typed numbers", NumberKind.Byte.Parse("255") == 255 && NumberKind.Byte.Parse("-1") == 255 && NumberKind.Byte.Parse("256") == null && NumberKind.Half.Parse("0x1F") == 31 && NumberKind.Word.Parse("-5") == 0xFFFFFFFB && NumberKind.Word.Parse("abc") == null
            && NumberKind.Word.Parse("1.5") == null && NumberKind.Block.Parse("1.5") == 6144 && NumberKind.Block.Text(6144) == "1.5" && NumberKind.Block.Parse("-2") == unchecked((uint)-8192) && NumberKind.Word.Text(0xFFFFFFFB) == "-5");

        var r = new Rig("lives", "coins");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("setvar", "lives", 37), B("setvar", "coins", 0), B("wait", 0.5), B("changevar", "lives", -1), B("wait", 0.5), B("changevar", "lives", -1), B("setvar", "coins", 250)));
        r.Go(15);
        var lives = r.Built.Symbols!.Values.First(v => v.Name == "lives").Address;
        var s = new MemorySearch();
        s.Search(r.M, NumberKind.Block, Compare.Equals, NumberKind.Block.Parse("37")!.Value);
        int first = s.Count;
        r.Go(30);
        s.Search(r.M, NumberKind.Block, Compare.Equals, NumberKind.Block.Parse("36")!.Value);
        int second = s.Count;
        var found = s.Results(10);
        Check($"memory: finds a game's variable in two searches ({first}, {second})", first >= 1 && second == 1 && found[0].Address == lives);
        s.Search(r.M, NumberKind.Block, Compare.Equals, 12345 * 4096);
        int none = s.Count;
        s.Undo();
        Check("memory: undo brings the last places back", none == 0 && s.Count == 1 && !s.CanUndo && s.Results(10)[0].Address == lives);
        r.Go(30);
        s.Search(r.M, NumberKind.Block, Compare.ChangedBy, NumberKind.Block.Parse("-1")!.Value);
        Check("memory: changed by", s.Count == 1);
        s.Clear();
        s.Search(r.M, NumberKind.Byte, Compare.Unknown);
        int all = s.Count;
        s.Search(r.M, NumberKind.Byte, Compare.Same);
        Check($"memory: starting without knowing the number ({all:N0} places)", all > 0x400000 && s.Count == all);
        s.Search(r.M, NumberKind.Byte, Compare.Changed);
        Check("memory: nothing changed while the game stood still", s.Count == 0);

        // Changing it, and holding it still.
        r.M.Poke(lives, 99 * 4096, 4);
        Check("memory: changing a number", r.Var(0) == 99 && r.M.Peek(lives, 4) == 99 * 4096);
        r.M.Poke(0x02200001, 0xAABB, 2); r.M.Poke(0x02200005, 0x11223344, 4);
        Check("memory: places that don't line up", r.M.Peek(0x02200001, 2) == 0xAABB && r.M.Peek(0x02200002) == 0xAA && r.M.Peek(0x02200005, 4) == 0x11223344);
        r.M.Poke(0x06200001, 0x5A); r.M.Poke(0x05000003, 0x12);
        Check("memory: one byte of picture memory", r.M.Peek(0x05000003) == 0x12);
    }

    static void Finds(Action<string, bool> Check)
    {
        var i = new MemoryItem { Address = 0x02012345, Kind = NumberKind.Byte };
        Check("finds: Action Replay codes", i.CheatCode(9) == "22012345 00000009" && new MemoryItem { Address = 0x02000802, Kind = NumberKind.Half }.CheatCode(999) == "12000802 000003E7"
            && new MemoryItem { Address = 0x02000804, Kind = NumberKind.Word }.CheatCode(0xFFFFFFFF) == "02000804 FFFFFFFF" && new MemoryItem { Address = 0x027E0000, Kind = NumberKind.Word }.CheatCode(1) == "027E0000 00000001"
            && new MemoryItem { Address = 0x02000802, Kind = NumberKind.Word }.CheatCode(1) == null && new MemoryItem { Address = 0x03000000 }.CheatCode(1) == null);

        bool was = AppSettings.ReadOnly;
        var path = Path.Combine(Path.GetTempPath(), "nitroblocks-finds-" + Guid.NewGuid().ToString("N"), "game.json");
        try
        {
            AppSettings.ReadOnly = false; // only writes to the file above
            var list = new MemoryList(path);
            list.Items.Add(new MemoryItem { Address = 0x02000100, Kind = NumberKind.Half, Name = "Coins", Frozen = true, Keep = 5 });
            list.Changed();
            var back = new MemoryList(path);
            Check("finds: saved and opened again, not held", back.Items.Count == 1 && back.Items[0] is { Address: 0x02000100, Kind: NumberKind.Half, Name: "Coins", Frozen: false });
            File.WriteAllText(path, "{ broken");
            Check("finds: a damaged file doesn't matter, and is kept", new MemoryList(path).Items.Count == 0 && File.Exists(path + ".damaged"));
        }
        finally { AppSettings.ReadOnly = was; try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch (IOException) { } }

        var m = RunCode("int n;\nvoid main() { while (1) n = n + 1; }", 2);
        var hold = new MemoryList();
        uint at = Enumerable.Range(0, 0x400).Select(k => 0x02300000u + (uint)k * 4).First(a => m.Peek(a, 4) != 0);
        hold.Items.Add(new MemoryItem { Address = at, Kind = NumberKind.Word, Frozen = true, Keep = 7 });
        hold.Changed();
        m.RunFrame(); bool ran = m.Peek(at, 4) > 7;
        hold.Apply(m);
        Check("finds: holding puts the number back after a frame", ran && m.Peek(at, 4) == 7);
    }

    /// <summary>Runs a machine on its own thread, like the emulator does, and waits for it to stop.</summary>
    sealed class Stepper : IDisposable
    {
        public readonly NdsMachine M;
        public readonly Debugger D;
        readonly Thread _thread;
        readonly AutoResetEvent _stopped = new(false);
        volatile bool _quit;
        public StopInfo? Last;

        public Stepper(byte[] rom)
        {
            M = new NdsMachine { AudioEnabled = false };
            M.Boot(rom);
            D = new Debugger(M);
            D.Stopped += i => { Last = i; _stopped.Set(); };
            _thread = new Thread(() => { while (!_quit) M.RunFrame(); }) { IsBackground = true };
        }
        public void Start() => _thread.Start();
        public bool Wait(int ms = 5000) => _stopped.WaitOne(ms);
        public bool Step(StepKind k) { D.Go(k); return Wait(); }
        public bool End() { _quit = true; D.Release(); return _thread.Join(3000); }
        public void Dispose() => End();
    }

    static void Walking(Action<string, bool> Check)
    {
        const string src = """
            int total; int rounds; int other;
            int add(int a, int b) { int c; c = a + b; other = other + 1; return c; }
            void round() { total = add(total, 2); rounds = rounds + 1; }
            void main() { while (1) { round(); } }
            """;
        var c = new NitroC(true, 0x02300000);
        c.Add(src);
        var rom = SelfTestEmu.MiniRom(c.Compile(0x02000000, "main", 0x03002F7C));
        var names = c.Names().Functions.ToDictionary(p => p.Value, p => p.Key);
        uint add = names["add"], round = names["round"], main = names["main"], total = c.AddressOf("total")!.Value;
        var starts = names.Values.OrderBy(a => a).ToArray();
        uint Of(uint a) => starts.LastOrDefault(x => x <= a);

        using (var t = new Stepper(rom))
        {
            var b = new Breakpoint(true, add);
            t.D.Add(b);
            t.Start();
            bool hit = t.Wait();
            Check("debugger: stops at a breakpoint, before doing it", hit && t.Last is { Why: StopWhy.Breakpoint, Arm9: true } && t.M.Arm9.Pc == add && t.M.Peek(total, 4) == 0 && t.D.IsStopped);
            var calls = Debugger.Calls(t.M, true, Of);
            Check($"debugger: who called it ({string.Join(" ", calls.Select(a => a.ToString("X")))})", calls.Count >= 3 && calls[0] == add && Of(calls[1]) == round && Of(calls[2]) == main);
            t.D.Go();
            Check("debugger: continuing stops there the next time", t.Wait() && t.M.Arm9.Pc == add && t.M.Peek(total, 4) == 2 && b.Hits == 2);

            uint pc = t.M.Arm9.Pc;
            bool one = t.Step(StepKind.Into);
            Check("debugger: one step does one instruction", one && t.Last!.Why == StopWhy.Step && t.M.Arm9.Pc == pc + 4);
            bool o = t.Step(StepKind.Out);
            Check("debugger: step out goes back to the caller", o && Of(t.M.Arm9.Pc) == round && t.M.Arm9.Pc == calls[1] + 4);
            // To the next call, then over it.
            b.On = false; t.D.Refresh();
            t.D.Go(StepKind.None, true, calls[1]);
            bool there = t.Wait() && t.M.Arm9.Pc == calls[1];
            uint before = t.M.Peek(total, 4);
            bool over = t.Step(StepKind.Over) && t.M.Arm9.Pc == calls[1] + 4;
            Check("debugger: run to a place, then step over a call", there && over && t.M.Peek(c.AddressOf("other")!.Value, 4) == before / 2 + 1);
            t.D.Go(StepKind.None, true, calls[1]);
            t.Wait();
            Check("debugger: step into a call", t.Step(StepKind.Into) && t.M.Arm9.Pc == add);
            t.D.Go();
            Thread.Sleep(60);
            bool running = !t.D.IsStopped;
            t.D.Break();
            Check("debugger: pause stops it anywhere", running && t.Wait() && t.Last!.Why == StopWhy.Paused);

            // Who changes it?
            var w = new WatchPoint(total, 4);
            t.D.Add(w);
            t.D.Go();
            for (int k = 0; k < 200 && w.Found().Sum(x => x.Count) < 50; k++) Thread.Sleep(10);
            var who = w.Found();
            Check("debugger: finds the code that changes a number", who.Count == 1 && Of(who[0].At) == round && who[0].Count >= 50 && who[0].Write);
            w.Stop = true;
            bool changed = t.Wait();
            Check("debugger: stops when a number changes", changed && t.Last is { Why: StopWhy.Watch } i && i.New == i.Old + 2 && i.At == who[0].At && t.M.Arm9.Pc == who[0].At + 4);
            t.D.Remove(w);
            Check("debugger: costs nothing when it isn't used", !t.D.Active || t.D.IsStopped);
            t.D.Go();
            Thread.Sleep(40);
            Check("debugger: goes on afterwards", !t.D.IsStopped && !t.D.Active);
            t.D.Break(); t.Wait();
            Check("debugger: a game can be closed while it's stopped", t.End());
        }

        // Interrupts don't get in the way of stepping through a block game.
        var r = new Rig("n");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "n", 1) })));
        var built = GameBuilder.Build(r.P);
        using (var t = new Stepper(built.Rom))
        {
            uint n = built.Symbols!.Values.First(v => v.Name == "n").Address;
            var w = new WatchPoint(n, 4) { Stop = true };
            t.D.Add(w);
            t.Start();
            bool hit = t.Wait();
            string fn = built.Symbols.Functions9.Where(f => f.Key <= t.Last!.At).MaxBy(f => f.Key).Value;
            Check($"debugger: a block game's variable is changed by its script ({fn})", hit && t.M.Peek(n, 4) == 4096);
            t.D.Remove(w);
            bool ok = true;
            int steps = 0;
            for (; steps < 3000 && ok; steps++) { ok = t.Step(StepKind.Into); if (t.M.Arm9.Mode == 0x12) break; }
            Check($"debugger: {steps} steps without falling into an interrupt", ok && steps == 3000);
            bool outs = true;
            for (int k = 0; k < 3 && outs; k++) outs = t.Step(StepKind.Over);
            Check("debugger: steps over in a block game", outs);
        }
    }

    // ================================================================ the two pages

    static bool Until(Func<bool> done, int ms = 8000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > ms) return false;
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
        return true;
    }

    static void Pages(Action<string, bool> Check)
    {
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            win.Show();
            var p = Starter();
            p.Variables.Add(new Variable { Name = "lives" });
            p.Variables.Add(new Variable { Name = "coins" });
            p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("setvar", "lives", 37), B("forever", new[] { B("changevar", "coins", 1), B("move", 1), B("wait", 0.1) })));
            win.BlockGame.Load(p, null);
            var find = win.OpenFinder().Finder;
            Check("memory page: says when no game is running", find.Message.StartsWith("No game is running"));
            Check("debugger page: says when no game is running", win.OpenDebugger().Debugger.Message.StartsWith("No game is running"));
            find.TestSearch(NumberKind.Byte, Compare.Equals, "3");
            win.SelectTab(0);
            Check("memory page: opening it twice shows the same tab", win.RunGame() && win.OpenFinder().Finder == find);
            var emu = win.Emulator;
            Check("memory page: shows the game's own numbers", find.Message == "" && find.Linked.Any(i => i.Name == "lives") && find.Linked.Any(i => i.Link!.Group == "Hero"));
            var lives = find.Linked.First(i => i.Name == "lives"); var coins = find.Linked.First(i => i.Name == "coins");
            Until(() => lives.Read(emu.Machine!) == 37 * 4096);
            find.TestSearch(NumberKind.Block, Compare.Equals, "nope");
            Check("memory page: explains numbers it can't read", find.Message.Contains("isn't a number") && !find.Searching.Started);
            find.TestSearch(NumberKind.Block, Compare.Equals, "37");
            Check("memory page: finds a number", find.Message == "" && find.Searching.Count >= 1 && find.Searching.Results(50).Any(x => x.Address == lives.Where(emu.Machine!)));
            find.TestType(lives, "12");
            Check("memory page: changes a number", Until(() => emu.Machine!.Peek(lives.Where(emu.Machine), 4) == 12 * 4096));
            var x = find.Linked.First(i => i.Link!.Group == "Hero" && i.Name == "x position");
            find.TestType(x, null, true);
            uint held = x.Keep;
            long f0 = emu.Machine!.FrameCount;
            Until(() => emu.Machine.FrameCount > f0 + 30);
            emu.Pause();
            Until(() => !emu.IsRunning); Thread.Sleep(60);
            Check("memory page: holds a sprite in place", x.Read(emu.Machine) == held && coins.Read(emu.Machine) > 0);
            find.TestType(x, null, false);
            find.Add(0x02000000, NumberKind.Word);
            Check("memory page: keeps a place", find.List.Items.Count == 1);
            find.Hex.GoTo(0x02200000);
            uint old = emu.Machine.Peek(0x02200000);
            find.Hex.TypeDigit(0xA); find.Hex.TypeDigit(5);
            Check("memory page: typing in memory changes it", emu.Machine.Peek(0x02200000) == 0xA5 && find.Hex.Picked == 0x02200001);
            emu.Machine.Poke(0x02200000, old);
            emu.Resume();

            // ---- the debugger
            var dbg = win.OpenDebugger().Debugger;
            dbg.Watch(coins.Where(emu.Machine), 4, "coins");
            bool seen = Until(() => dbg.WatchesText.Contains('×'));
            Check($"debugger page: shows who changes a number", seen && dbg.WatchesText.Contains("coins"));
            uint at = emu.Debug!.Watches[0].Found()[0].At;
            string place = emu.Symbols!.Functions9.Where(f => f.Key <= at).MaxBy(f => f.Key).Value;
            Check($"debugger page: with the name of the script ({place}; {at:X}; {dbg.WatchesText.Replace("\n"," | ")})", dbg.WatchesText.Contains(place));
            emu.Debug.Watches[0].Stop = true;
            bool stopped = Until(() => !emu.IsRunning && dbg.ArrowLine > 0 && dbg.CallsText.Contains(place));
            Check($"debugger page: stops when it changes, and says who did it [{dbg.Message}] [{dbg.CallsText}]", stopped && dbg.Message.Contains("changed coins from") && dbg.Message.StartsWith(place + " (a script of Hero)"));
            Check("debugger page: shows the code, where it is and the registers", dbg.PseudoText.Contains(place) && dbg.MachineText.Contains("bl") && dbg.PseudoArrow > 0 && dbg.RegsText.Contains("r0") && dbg.RegsText.Contains("pc"));
            Check("debugger page: says when nothing called it", dbg.CallsText.Contains("starts this script itself"));
            emu.Debug.Remove(emu.Debug.Watches[0]);
            var mv = dbg.StopAt("movesteps");
            Until(() => mv.IsCompleted);
            emu.Resume();
            Check("debugger page: shows who called it", Until(() => !emu.IsRunning && dbg.CallsText.Contains("from " + place)) && dbg.CallsText.StartsWith("movesteps"));
            dbg.Step(StepKind.Out);
            Until(() => !emu.IsRunning && dbg.CallsText.StartsWith(place));
            emu.Debug.Remove(emu.Debug.Breakpoints[0]);
            int line = dbg.ArrowLine;
            uint pc = emu.Machine.Arm9.Pc;
            dbg.Step(StepKind.Over);
            Check("debugger page: steps to the next line", Until(() => !emu.IsRunning && emu.Machine.Arm9.Pc != pc && dbg.ArrowLine > 0 && dbg.ArrowLine != line));
            dbg.SetReg(7, 1234);
            Check("debugger page: changes a register", emu.Machine.Arm9.R[7] == 1234 && dbg.RegsText.Contains("000004D2"));

            // A dot in the pseudocode makes one in the machine code, and the other way around.
            dbg.ClickDot(false, dbg.ArrowLine);
            bool both = dbg.Dots == 1 && dbg.PseudoDots == 1 && emu.Debug.Breakpoints.Count == 1;
            dbg.ClickDot(true, dbg.PseudoArrow);
            Check("debugger page: dots in both kinds of code", both && emu.Debug.Breakpoints.Count == 0 && dbg.Dots == 0);
            var go = dbg.StopAt(place);
            Until(() => go.IsCompleted);
            Check("debugger page: stops at a name", go.Result && emu.Debug.Breakpoints.Count == 1 && emu.Symbols.Functions9[emu.Debug.Breakpoints[0].Address] == place);
            var bad = dbg.GoTo("nothing_like_this");
            Until(() => bad.IsCompleted);
            Check("debugger page: explains names it doesn't know", !bad.Result && dbg.Message.Contains("isn't an address"));

            // The same game again keeps its dots; they're gone when the page is closed.
            win.SelectTab(0);
            emu.Stop();
            win.RunGame();
            Check("debugger page: dots stay when the game is started again", emu.Debug!.Breakpoints.Count == 1);
            Check("debugger page: comes forward when the game stops", Until(() => !emu.IsRunning && win.Tabs.SelectedItem is DebuggerTab && dbg.Message.StartsWith("Stopped in " + place)));
            win.CloseTab((DocumentBase)win.Tabs.SelectedItem);
            Check("debugger page: closing it lets the game go on", Until(() => emu.IsRunning) && emu.Debug.Breakpoints.Count == 0 && !emu.Debug.IsStopped);
            emu.Stop();
            Check("memory page: says when the game has stopped", find.Message.StartsWith("No game is running"));
        }
        finally { win.Emulator.Stop(); win.Close(); }
    }
}
