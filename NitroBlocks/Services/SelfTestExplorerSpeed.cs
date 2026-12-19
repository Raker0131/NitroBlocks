using System.Diagnostics;
using System.IO;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

static partial class SelfTestGame
{
    /// <summary>How long the File Explorer takes to answer: pictures of the DS (1/60 s each) from a button to the new screen.</summary>
    public static void ExplorerSpeed(Action<string, bool> Check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "nbspeed" + Environment.ProcessId);
        foreach (var d in new[] { "Books", "Music" }) Directory.CreateDirectory(Path.Combine(dir, d));
        for (int i = 1; i < 40; i++) File.WriteAllText(Path.Combine(dir, $"note {i:00}.txt"), "Note " + i);
        for (int i = 1; i < 30; i++) File.WriteAllText(Path.Combine(dir, "Books", $"book {i:00}.txt"), "Book " + i);
        try
        {
            var sw = Stopwatch.StartNew();
            var built = GameBuilder.Build(TestGames.Explorer().Respace());
            long buildMs = sw.ElapsedMilliseconds;
            sw.Restart();
            GameBuilder.Build(TestGames.Explorer().Respace());
            long build2 = sw.ElapsedMilliseconds;
            var card = new MemoryCard(64L << 20);
            FatDisk.Format(card, true).Fill(dir);
            var m = new NdsMachine { Card = card };
            m.Boot(built.Rom);
            var map = built.Symbols!.Live!.Map;
            int V(string name) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(v => v.Name == name).Address - 0x02000000)) >> 12;
            string Row(int screen, int row) => new string(Enumerable.Range(0, 32).Select(col =>
            {
                int c = (NdsMachine.R16(m.MainRam, (int)(map.Variables["smap"].Address - 0x02000000) + (screen * 768 + row * 32 + col) * 2) & 0x3FF) - 64;
                return c is >= 32 and < 127 ? (char)c : ' ';
            }).ToArray()).Trim();
            var watch = new Stopwatch();
            int frames = 0;
            void Go(int n) { watch.Start(); for (int i = 0; i < n; i++) { m.RunFrame(); frames++; } watch.Stop(); }
            // The screens, to see when they change.
            long Look() { lock (m.Screens) { long h = 17; for (int i = 0; i < m.Screens.Length; i += 3) h = h * 31 + m.Screens[i]; return h; } }
            // Frames from pressing until the screens have changed and stay the same for 10 pictures.
            int Until(Action press)
            {
                long before = Look();
                press();
                int changed = -1, last = -1;
                long seen = before;
                for (int f = 1; f < 600; f++)
                {
                    Go(1);
                    if (f == 4) { m.Buttons = 0; m.TouchDown = false; }
                    long now = Look();
                    if (now != seen) { seen = now; last = f; if (changed < 0) changed = f; }
                    if (last > 0 && f - last >= 10) return last;
                }
                return 999;
            }
            int boot = Until(() => { });
            Go(100);
            int down = Until(() => m.Buttons = 1 << 7);
            int up = Until(() => m.Buttons = 1 << 6);
            Shot(m, "speed-1-after-up");
            int open = Until(() => m.Buttons = 1 << 0);
            Shot(m, "speed-2-opened");
            int back = Until(() => m.Buttons = 1 << 1);
            int down2 = Until(() => m.Buttons = 1 << 7);
            double ms = watch.Elapsed.TotalMilliseconds / frames;
            Check($"explorer speed: 1/60 s pictures until it shows: down {down}, up {up}, open a folder {open}, back {back}, down again {down2}; the emulator takes {ms:0.0} ms for each; building it takes {buildMs} ms ({build2} ms the second time); from turning on to the list: {boot}", true);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The same in the program's window: the game runs in the emulator next to its blocks, like when a person tries it.</summary>
    public static void ExplorerSpeedInApp(Action<string, bool> Check)
    {
        // The emulator's memory card is a folder of the settings: something to look at in it (only in a test's own settings).
        string cardDir = CardFolder.For(1);
        bool mine = Environment.GetEnvironmentVariable("NB_SETTINGS") is { Length: > 0 };
        if (mine)
        {
            Directory.CreateDirectory(Path.Combine(cardDir, "Books"));
            for (int i = 1; i < 40; i++) File.WriteAllText(Path.Combine(cardDir, $"note {i:00}.txt"), "Note " + i);
            for (int i = 1; i < 30; i++) File.WriteAllText(Path.Combine(cardDir, "Books", $"book {i:00}.txt"), "Book " + i);
        }
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1400, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            tab.Load(TestGames.Explorer().Respace(), null);
            win.Tabs.SelectedItem = tab;
            Pump();
            win.Emulator.FlagForTest();
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 5) Pump();
            var m = win.Emulator.Machine!;
            Shot(m, "inapp-start");
            Check($"explorer in the window: card in it: {m.Card != null}, {m.FrameCount} frames in 5 s", true);
            long Look() { lock (m.Screens) { long h = 17; for (int i = 0; i < m.Screens.Length; i += 3) h = h * 31 + m.Screens[i]; return h; } }
            var times = new List<string>();
            foreach (var (name, key) in new[] { ("down", 7), ("down", 7), ("up", 6), ("open", 0), ("back", 1), ("down", 7) })
            {
                long before = Look(), seen = before;
                long frames0 = m.FrameCount;
                win.Emulator.KeysForTest(1 << key);
                var t = Stopwatch.StartNew();
                double last = -1;
                while (t.Elapsed.TotalSeconds < 4)
                {
                    Pump();
                    if (t.Elapsed.TotalMilliseconds > 70) win.Emulator.KeysForTest(0);
                    long now = Look();
                    if (now != seen) { seen = now; last = t.Elapsed.TotalMilliseconds; }
                    if (last >= 0 && t.Elapsed.TotalMilliseconds - last > 500) break;
                }
                win.Emulator.KeysForTest(0);
                times.Add($"{name} {last:0} ms ({m.FrameCount - frames0} frames in {t.Elapsed.TotalMilliseconds:0} ms)");
                var pause = Stopwatch.StartNew();
                while (pause.Elapsed.TotalMilliseconds < 400) Pump();
            }
            Check("explorer in the window: " + string.Join("; ", times), true);
        }
        finally { win.Close(); }
    }

    /// <summary>
    /// Counts for every function of a game what a real DS spends on it: instructions (with the instruction cache on, about one
    /// cycle each) and reads and writes of main memory (about 18 cycles each, with the data cache off) and of video memory and
    /// the hardware (about 10). The emulator itself counts 2 or 3 for all of them, which is why games feel faster in it.
    /// </summary>
    internal sealed class Profiler : IArmBus
    {
        readonly IArmBus _bus;
        readonly ArmCpu _cpu;
        readonly uint[] _starts;
        readonly string[] _names;
        public readonly Dictionary<string, (long Ins, long Main, long Io)> Per = new();
        public bool On;
        public string? Watch;
        public readonly Dictionary<uint, int> Seen = new(), Sp = new();
        public Profiler(ArmCpu cpu, Dictionary<uint, string> functions)
        {
            _cpu = cpu; _bus = cpu.Bus;
            var sorted = functions.OrderBy(f => f.Key).ToArray();
            _starts = sorted.Select(f => f.Key).ToArray(); _names = sorted.Select(f => f.Value).ToArray();
        }
        string Where(uint pc) { int i = Array.BinarySearch(_starts, pc); if (i < 0) i = ~i - 1; return i < 0 ? "?" : _names[i]; }
        void Count(uint a, bool fetch)
        {
            if (!On) return;
            uint pc = _cpu.Pc;
            var name = Where(pc);
            var (ins, main, io) = Per.GetValueOrDefault(name);
            if (fetch) { ins++; if (name == Watch) Sp[(_cpu.R[13] & ~0xFFFu) | 1] = Sp.GetValueOrDefault((_cpu.R[13] & ~0xFFFu) | 1) + 1; }
            else if (a >> 24 == 2) { main++; if (name == Watch) { Seen[a & ~0xFFu] = Seen.GetValueOrDefault(a & ~0xFFu) + 1; Sp[_cpu.R[13] & ~0xFFFu] = Sp.GetValueOrDefault(_cpu.R[13] & ~0xFFFu) + 1; } }
            else if (a >> 24 is 4 or 5 or 6 or 7) io++;
            Per[name] = (ins, main, io);
        }
        public long Cycles(string name) => Per.TryGetValue(name, out var c) ? c.Ins + c.Main * 18 + c.Io * 10 : 0;
        public long Total => Per.Keys.Sum(Cycles);
        public byte Read8(uint a) { Count(a, false); return _bus.Read8(a); }
        public ushort Read16(uint a) { Count(a, a == _cpu.Pc); return _bus.Read16(a); }
        public uint Read32(uint a) { Count(a, a == _cpu.Pc); return _bus.Read32(a); }
        public void Write8(uint a, byte v) { Count(a, false); _bus.Write8(a, v); }
        public void Write16(uint a, ushort v) { Count(a, false); _bus.Write16(a, v); }
        public void Write32(uint a, uint v) { Count(a, false); _bus.Write32(a, v); }
    }

    /// <summary>Where a real DS spends its time when the File Explorer goes down one line.</summary>
    public static void ExplorerProfile(Action<string, bool> Check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "nbprof" + Environment.ProcessId);
        Directory.CreateDirectory(Path.Combine(dir, "Books"));
        for (int i = 1; i < 40; i++) File.WriteAllText(Path.Combine(dir, $"note {i:00}.txt"), "Note " + i);
        try
        {
            var built = GameBuilder.Build(TestGames.Explorer().Respace());
            var card = new MemoryCard(64L << 20);
            FatDisk.Format(card, true).Fill(dir);
            var m = new NdsMachine { Card = card };
            m.Boot(built.Rom);
            for (int i = 0; i < 200; i++) m.RunFrame();
            int G(string n) => built.Symbols!.Live!.Map.Variables.TryGetValue(n, out var v) ? (int)NdsMachine.R32(m.MainRam, (int)(v.Address - 0x02000000)) : -999;
            Check($"explorer card: freecount {G("freecount")}, percluster {G("percluster")}, clusters {G("clusters")}, wide32 {G("wide32")}, cardstate {G("cardstate")}", true);
            var prof = new Profiler(m.Arm9, built.Symbols!.Functions9);
            m.Arm9.Bus = prof;
            foreach (var (what, key) in new[] { ("down", 7), ("open a folder", 0) })
            {
                prof.Per.Clear();
                prof.On = true;
                m.Buttons = 1 << key;
                for (int i = 0; i < 40; i++) { m.RunFrame(); if (i == 4) m.Buttons = 0; }
                prof.On = false;
                // Without the waiting: the time is in what the game does, not in sleeping until the next picture.
                var top = prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).OrderByDescending(prof.Cycles).Take(14)
                    .Select(k => $"{k} {prof.Cycles(k) / 67000.0:0.0} ms ({prof.Per[k].Ins / 1000}k ins, {prof.Per[k].Main / 1000}k main, {prof.Per[k].Io / 1000}k io)");
                long busy = prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).Sum(prof.Cycles);
                Check($"explorer profile, {what}: about {busy / 67000.0:0} ms on a real DS. " + string.Join("; ", top), true);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
