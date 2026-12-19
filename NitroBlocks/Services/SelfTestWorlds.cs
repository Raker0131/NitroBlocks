using System.Windows;
using NitroBlocks.Dialogs;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

static partial class SelfTestGame
{
    /// <summary>A game with a menu, a loading screen and a level: each world with its own costumes, and its own sprites that start again.</summary>
    static GameProject WorldsGame(bool worlds = true)
    {
        var r = new Rig("here", "visits", "pct", "hud", "most");
        var p = r.P;
        if (worlds) p.Worlds.AddRange(new[] { "Menu", "Loading", "Level 1" });
        var hud = p.Sprites[1];
        hud.X = -100; hud.Y = 60;
        hud.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "hud", 1) })));

        // 24 different 64×64 costumes are 96 KB: two sprites like that don't fit in 128 KB together, but in two worlds they do.
        Sprite Big(string name, uint color, string? world)
        {
            var s = new Sprite { Name = name, World = worlds ? world : null };
            s.Costumes.Add(Costume.From("first", Fill(64, 64, (_, _) => color)));
            for (int i = 1; i < 24; i++) { int k = i; s.Costumes.Add(Costume.From("c" + i, Fill(64, 64, (x, y) => 0xFF000000 | (uint)(x * 977 + y * 7919 + k * 104729 + (int)color)))); }
            p.Sprites.Add(s);
            return s;
        }
        var menu = Big("Button", 0xFF2040FF, "Menu");
        menu.Scripts.Add(Script(0, 0, B("onworld", "Menu"), B("setvar", "here", 1), B("changevar", "visits", 1), B("wait", 0.5), B("loadingworld", "Loading", 1), B("goworld", "Level 1")));
        var spin = new Sprite { Name = "Spinner", World = worlds ? "Loading" : null, Costumes = { Costume.From("spin", Fill(32, 32, (_, _) => 0xFF20E040)) } };
        spin.Scripts.Add(Script(0, 0, B("onworld", "Loading"), B("setvar", "here", 2), B("forever", new[] { B("turnright", 15), B("setvar", "pct", B("loadingpct")), B("setvar", "most", B("loadingnext")) })));
        p.Sprites.Add(spin);
        var boss = Big("Boss", 0xFFFF2020, "Level 1");
        boss.Scripts.Add(Script(0, 0, B("onworld", "Level 1"), B("setvar", "here", 3), B("clone", "myself"), B("wait", 1), B("noloading"), B("goworld", "Menu")));
        return p;
    }

    public static void Worlds(Action<string, bool> Check)
    {
        // ---- building
        var p = WorldsGame();
        var built = GameBuilder.Build(p);
        string per = string.Join(", ", built.WorldCostumeBytes.Select(x => $"{x.Key} {x.Value / 1024} KB"));
        string? without = null;
        try { GameBuilder.Build(WorldsGame(false)); } catch (BuildError e) { without = e.Message; }
        Check($"worlds: each world has its own 128 KB of costumes ({per}; shared {built.SharedCostumeBytes / 1024} KB), and the same sprites without worlds don't fit ({without?.Split('\n')[0]})",
            built.WorldCostumeBytes["Menu"] > 96 * 1024 && built.WorldCostumeBytes["Level 1"] > 96 * 1024 && built.WorldCostumeBytes["Loading"] < 16 * 1024 && without != null && without.Contains("128 KB"));
        Check("worlds: a game with worlds restarts when it's changed (it can't change while it runs)", built.Symbols!.Live!.Stays);

        // ---- running
        var r = new Rig();
        r.P.Sprites.Clear(); r.P.Sprites.AddRange(p.Sprites); r.P.Variables.Clear(); r.P.Variables.AddRange(p.Variables); r.P.Worlds.AddRange(p.Worlds); r.P.Lists.Clear(); r.P.Lists.AddRange(p.Lists);
        double V(string n) => r.Var(r.P.Variables.FindIndex(v => v.Name == n));
        // The middle of the top screen: blue button, green spinner or red boss.
        string Color() { uint c = r.Pixel(0, 128, 96); int R = (int)(c >> 16 & 255), G = (int)(c >> 8 & 255), Bl = (int)(c & 255); return R > 150 && G < 100 ? "red" : Bl > 150 && R < 100 ? "blue" : G > 150 && R < 100 ? "green" : $"{c:X6}"; }
        r.Go(15);
        var a = (here: V("here"), visits: V("visits"), color: Color(), hud: V("hud"));
        r.Go(45);
        var b = (here: V("here"), pct: V("pct"), next: V("most"), color: Color());
        r.Go(60);
        var c = (here: V("here"), color: Color());
        r.Go(45);
        var d = (here: V("here"), visits: V("visits"), color: Color(), hud: V("hud"));
        Check($"worlds: the game starts in the first world ({a.here}, {a.color})", a.here == 1 && a.visits == 1 && a.color == "blue");
        Check($"worlds: the loading screen shows its own sprite and how far it is ({b.here}, {b.color}, {b.pct}%, for world {b.next})", b.here == 2 && b.color == "green" && b.pct is > 20 and < 80 && b.next == 3);
        Check($"worlds: then the level, with its own costumes in the picture memory ({c.here}, {c.color})", c.here == 3 && c.color == "red");
        Check($"worlds: back in the menu it starts again, and a sprite in every world kept going (here {d.here}, visits {d.visits}, {d.color}; hud {a.hud} → {d.hud})", d.here == 1 && d.visits == 2 && d.color == "blue" && d.hud > a.hud + 60);
        TestPicture(r, "worlds-level");

        // ---- the example: title, A, loading screen, meadow; walking right into the door goes to the cave
        {
            var hop = SampleGames.WorldHopper();
            var hb = GameBuilder.Build(hop);
            var m = new Nds.Emu.NdsMachine();
            m.Boot(hb.Rom);
            var live = hb.Symbols!.Live!;
            int World() => (int)Nds.Emu.NdsMachine.R32(m.MainRam, (int)(live.Var("world") & 0x3FFFFF));
            void Run(int frames, int keys = 0) { m.Buttons = keys; for (int i = 0; i < frames; i++) m.RunFrame(); }
            Run(40);
            int w0 = World();
            Run(10, 1 << Nds.Emu.NdsMachine.KeyA); Run(5);
            int w1 = World();
            Run(110);
            int w2 = World();
            Run(150, 1 << Nds.Emu.NdsMachine.KeyRight);
            Run(100);
            int w3 = World();
            var shot = new Rig(); shot.M = m;
            TestPicture(shot, "world-hopper-cave");
            Check($"example World Hopper: title ({w0}), A shows the loading screen ({w1}), then the meadow ({w2}); walking into the door leads to the cave ({w3})", w0 == 0 && w1 == 1 && w2 == 2 && w3 == 3);
        }

        // ---- the busy measure means something: a game that counts a lot is busier than one that doesn't
        double Busy(int count)
        {
            var g = new Rig("v");
            // A block that runs without screen refresh does all its counting in one picture.
            g.S.Blocks.Add(new CustomBlock { Name = "work", Fast = true });
            g.S.Scripts.Add(Script(0, 300, Block.Create("define", "work"), B("repeat", count, new[] { B("changevar", "v", 1), B("move", 1), B("turnright", 1) })));
            g.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { Block.Create("call", "work") })));
            g.Go(30);
            double sum = 0;
            for (int i = 0; i < 60; i++) { g.M.RunFrame(); sum += g.M.Busy9; }
            return sum / 60;
        }
        double light = Busy(1), heavy = Busy(600), tooMuch = Busy(5000);
        Check($"budget: the busy measure grows with the work ({light * 100:0}%, {heavy * 100:0}%, {tooMuch * 100:0}%)", light < 0.15 && heavy > light + 0.1 && heavy < 0.8 && tooMuch > 0.9);

        // ---- in the editor: menus, renaming and the budget window
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            tab.Load(WorldsGame(), null);
            var choices = BlockCompiler.Choices(tab.Project, tab.Project.Sprites[2], "world");
            Check($"worlds: the world menu lists them ({string.Join(", ", choices)})", choices.SequenceEqual(new[] { "Menu", "Loading", "Level 1" }));
            tab.Edit(() => { tab.Project.Worlds[2] = "Castle"; foreach (var s in tab.Project.Sprites) if (s.World == "Level 1") s.World = "Castle"; tab.Project.RenameInBlocks("Level 1", "Castle", new[] { "world" }); });
            bool renamed = tab.Project.Sprites.SelectMany(s => s.AllBlocks()).Count(x => x.Inputs.Any(i => i.Value == "Castle")) == 2;
            tab.MoveWorld("Castle", -2);
            Check($"worlds: renamed in every block, and moved to the front ({string.Join(", ", tab.Project.Worlds)})", renamed && tab.Project.Worlds[0] == "Castle");
            tab.DeleteWorld("Loading", ask: false);
            Check("worlds: a deleted world's sprites stay, in every world", tab.Project.Worlds.Count == 2 && tab.Project.Sprites.Single(s => s.Name == "Spinner").World == null);
            tab.Undo(); tab.Undo(); tab.Undo();

            win.BlockGame.GameView.ShowPage(0);
            var pal = tab.GameView.Palette;
            pal.SearchForTest("world");
            var ops = pal.OpsForTest.ToList();
            pal.SearchForTest("");
            Check($"worlds: the blocks are there ({string.Join(",", ops)})", new[] { "onworld", "goworld", "loadingworld", "loadingpct" }.All(ops.Contains));

            var budget = BudgetWindow.Open(win, tab);
            bool opened = budget.IsVisible;
            (budget.Left, budget.Top) = (-4000, -3000);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!budget.BuiltForTest && clock.ElapsedMilliseconds < 15000) Pump();
            // Running: how busy the DS is in each world.
            bool ran = win.RunGame();
            clock.Restart();
            while (win.Emulator.Busy.Count < 3 && clock.ElapsedMilliseconds < 12000) Pump();
            var busy = win.Emulator.Busy.OrderBy(x => x.Key).Select(x => $"{x.Key}: {x.Value.Average * 100:0}%/{x.Value.Most * 100:0}%").ToList();
            Check($"budget: how busy the DS is, measured in each world while the game runs ({string.Join(", ", busy)})", ran && win.Emulator.Busy.Count >= 2 && win.Emulator.Busy.All(x => x.Key is >= 0 and < 3 && x.Value.Average is > 0 and < 0.9 && x.Value.Most >= x.Value.Average));
            var bars = budget.BarsForTest();
            string Bars(string n) => string.Join(" | ", bars.Where(x => x.Name == n).Select(x => x.Text));
            budget.UpdateLayout(); Pump(); budget.UpdateLayout();
            TestPicture((FrameworkElement)budget.Content, "budget-window");
            Check($"budget: memory ({Bars("Memory")}), costumes for each world ({Bars("Costumes")}), sprites ({Bars("Sprites")})",
                opened && bars.Count(x => x.Name == "Costumes") == 3 && bars.Count(x => x.Name == "Sprites") == 3 && Bars("Memory").EndsWith("of 3 MB") && bars.Where(x => x.Name == "Costumes").Max(x => x.Part) > 0.7);
            Check($"budget: the busy bars show it ({string.Join(" | ", bars.Where(x => x.Name == "DS busy").Select(x => x.Text))})", bars.Count(x => x.Name == "DS busy") >= 2);
            win.Emulator.Stop();
            budget.Close();
        }
        finally
        {
            win.BlockGame.Load(FirstGame(), null); // nothing left to ask about saving
            win.Close();
        }
    }

    static void Pump()
    {
        var f = new System.Windows.Threading.DispatcherFrame();
        var t = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(20), System.Windows.Threading.DispatcherPriority.Background, (_, _) => f.Continue = false, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        System.Windows.Threading.Dispatcher.PushFrame(f);
        t.Stop();
    }

    static void TestPicture(Rig r, string name)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is not { Length: > 0 } dir) return;
        var px = new uint[256 * 384];
        lock (r.M.Screens) Array.Copy(r.M.Screens, px, px.Length);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name + ".png"), GameProject.ToPng(new Img(256, 384, px.Select(x => 0xFF000000 | x).ToArray())));
    }
}
