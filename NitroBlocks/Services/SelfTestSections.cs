using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

public static partial class TestGames
{
    /// <summary>
    /// Two sections: "Level 1" has the night backdrop, "Level 2" the field backdrop, a sound and (with 3D) a planet.
    /// They're loaded one after the other, shown, played, and unloaded again. sections: false keeps everything in memory, to compare.
    /// </summary>
    internal static GameProject Sections(bool with3D, bool sections = true)
    {
        var p = New("Sections test", 60, new[] { "a", "b", "c", "d", "e", "f", "pmid", "p3", "p5", "step", "done" });
        p.Sounds.Add(Sound("tone", 1.5, _ => 440, _ => 0.8));
        if (sections)
        {
            p.Backdrops[1] = p.Backdrops[1].InSection("Level 1");
            p.Backdrops[2] = p.Backdrops[2].InSection("Level 2");
            p.Sounds[0] = p.Sounds[0].InSection("Level 2");
        }
        if (with3D)
        {
            p.Models.Add(BigPlanet().InSection(sections ? "Level 2" : null));
            var s = Thing(p, "Planet", 0, Costume.From("dot", Target()));
            On(s, B("start"), B("tomodel", "big planet"), B("goto3", 0, 10, 50));
        }
        Block Step(int n) => B("setvar", "step", n);
        On(p.Stage, All(B("start"), B("backdrop", "top", "night"), B("wait", 0.3), Set("a", B("secin", "Level 1")), Step(1), B("wait", 0.3),
            B("secloadwait", "Level 1"), Set("b", B("secin", "Level 1")), B("wait", 0.2), Step(2), B("wait", 0.3),
            B("secload", "Level 2"), B("until", B("secin", "Level 2"), new[] { If(And(B("gt", B("secpct", "Level 2"), 0), B("lt", B("secpct", "Level 2"), 100)), Set("pmid", B("secpct", "Level 2"))) }),
            Set("c", B("secin", "Level 2")), B("backdrop", "top", "field"), B("wait", 0.2), Set("p3", B("polys3")), Step(3), B("playsound", "tone"), B("wait", 0.5), Step(4),
            B("secfree", "Level 1"), B("secfree", "Level 2"), B("wait", 0.2), Set("d", B("secin", "Level 1")), Set("e", B("secin", "Level 2")), Set("p5", B("polys3")),
            Step(5), B("playsound", "tone"), B("wait", 0.5), Set("done", 1), Forever(B("wait", 0))));
        return p;
    }

    /// <summary>For a real DSi: two sections, loaded and unloaded with the buttons, with how long it took and how much memory is left.</summary>
    static GameProject SectionsTest()
    {
        var p = New("18 Sections Test", 60, new[] { "ms" });
        p.Sounds.Add(Sound("low", 1, _ => 330, t => 0.8 * (1 - t)).InSection("Level 1"));
        p.Sounds.Add(Sound("high", 1, _ => 660, t => 0.8 * (1 - t)).InSection("Level 2"));
        p.Backdrops[1] = p.Backdrops[1].InSection("Level 1");
        p.Backdrops[2] = p.Backdrops[2].InSection("Level 2");
        p.Models.Add(BigPlanet().InSection("Level 2"));
        Block[] Load(string level, string backdrop, string sound) => All(B("resettimer"), Line("bottom", 23, "Loading ", level, "..."), B("secloadwait", level),
            IfElse(B("secin", level), All(Set("ms", Near(B("mul", B("timer"), 1000))), Line("bottom", 23, level, " loaded in ", Var("ms"), " ms"), B("backdrop", "top", backdrop), B("playsound", sound)),
                new[] { Line("bottom", 23, "Not found on the memory card!") }));
        On(p.Stage, All(B("start"), B("backdrop", "top", "dark"), Lines("bottom", 1, 1, "SECTIONS TEST", "Level 1: night sky, low beep.", "Level 2: field, planet, high", "beep. Both stay on the SD card", "until a button loads them.", "A: load Level 1   B: Level 2", "X: unload both"),
            Forever(Line("bottom", 16, "Level 1: ", Near(B("secpct", "Level 1")), " %"), Line("bottom", 18, "Level 2: ", Near(B("secpct", "Level 2")), " %"), Line("bottom", 20, "Free: ", B("ramleft"), " KB"))));
        On(p.Stage, All(B("onkey", "A"), Load("Level 1", "night", "low")));
        On(p.Stage, All(B("onkey", "B"), Load("Level 2", "field", "high")));
        On(p.Stage, B("onkey", "X"), B("secfree", "Level 1"), B("secfree", "Level 2"), B("backdrop", "top", "dark"), Line("bottom", 23, "Both unloaded."));
        var s = Thing(p, "Planet", 0, Costume.From("dot", Target()));
        On(s, B("start"), B("tomodel", "big planet"), B("goto3", 0, 10, 50), Forever(B("turnright", 1)));
        return p;
    }
}

static partial class SelfTestGame
{
    /// <summary>Sections: backdrops, sounds and models that stay in the game's file until "load section" loads them.</summary>
    public static void Sections(Action<string, bool> Check)
    {
        var whole = GameBuilder.Build(TestGames.Sections(true, false).Respace());
        foreach (bool with3D in new[] { true, false })
        {
            var built = GameBuilder.Build(TestGames.Sections(with3D).Respace());
            string kind = with3D ? "with a 3D model" : "without 3D";
            if (with3D)
                Check($"sections: the backdrops, the sound and the model are in the file, not in the game's memory ({built.MemoryBytes / 1024} KB, {whole.MemoryBytes / 1024} KB when they're in no section)",
                    whole.MemoryBytes - built.MemoryBytes > 2 * 48 * 1024 + 30 * 1024 && built.Items.Count(i => i.InFile) == 4 && CardFolder.HasModels(built.Rom));
            var m = new NdsMachine { Card = new CardFolder(null, built.Rom).Card, DsiMode = true, DsiChipReady = true, Argv = "sd:/" + CardFolder.GamePath };
            m.Boot(built.Rom);
            int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
            var heard = new short[4096];
            var loud = new double[6];
            var colors = new int[6];
            int TopColors() { lock (m.Screens) return m.Screens.Take(256 * 192).Distinct().Count(); }
            int frames = 0;
            while (frames < 1500 && V("done") == 0)
            {
                m.RunFrame(); frames++;
                int step = Math.Clamp(V("step"), 0, 5);
                int got;
                while ((got = m.TakeAudio(heard)) > 0) for (int k = 0; k < got; k++) loud[step] = Math.Max(loud[step], Math.Abs((int)heard[k]));
                if (colors[step] == 0 && step > 0) { colors[step] = TopColors(); if (with3D) Shot(m, $"sections-{step}"); }
            }
            Check($"sections {kind}: a backdrop shows its plain color until its section is loaded ({colors[1]} colors on the top screen), then its picture ({colors[2]} colors); \"loaded?\" said {V("a")} and then {V("b")}",
                V("a") == 0 && V("b") == 1 && colors[1] <= 2 && colors[2] > 5);
            Check($"sections {kind}: the second section comes in while the game goes on ({V("pmid")} % seen on the way), its backdrop ({colors[3]} colors){(with3D ? $" and model ({V("p3")} polygons)" : "")} show, its sound plays (loudest {loud[3]:0})",
                V("c") == 1 && V("pmid") > 0 && colors[3] > 5 && loud[3] > 1000 && (!with3D || V("p3") > 500));
            Check($"sections {kind}: after unloading, \"loaded?\" says no ({V("d")}, {V("e")}), its sound doesn't play (loudest {loud[5]:0} while it was unloaded){(with3D ? $" and the model is gone ({V("p5")} polygons)" : "")}",
                V("done") == 1 && V("d") == 0 && V("e") == 0 && loud[5] < 300 && (!with3D || V("p5") == 0));
        }

        // The testing game for a real DSi: A loads Level 1, B Level 2, X unloads both.
        var test = TestGames.Everything().First(g => g.Game.Title.StartsWith("18 ")).Game;
        var tb = GameBuilder.Build(test.Respace());
        var tm = new NdsMachine { Card = new CardFolder(null, tb.Rom).Card, DsiMode = true, DsiChipReady = true, Argv = "sd:/" + CardFolder.GamePath };
        tm.Boot(tb.Rom);
        int Ms() => (int)NdsMachine.R32(tm.MainRam, (int)(tb.Symbols!.Values.First(x => x.Name == "ms").Address - 0x02000000)) >> 12;
        void Go(int n) { for (int i = 0; i < n; i++) tm.RunFrame(); }
        void Press(int bit) { tm.Buttons = 1 << bit; Go(4); tm.Buttons = 0; Go(90); }
        Go(60);
        Shot(tm, "sections-test-1 started");
        Press(0);
        int one = Ms();
        Shot(tm, "sections-test-2 A pressed");
        Press(1);
        int two = Ms();
        Shot(tm, "sections-test-3 B pressed");
        Press(10);
        Shot(tm, "sections-test-4 X pressed");
        SectionMenus(Check);
        Check($"sections: testing game 18 loads Level 1 with A ({one} ms) and Level 2 with B ({two} ms)", one > 0 && two > 0 && tb.Warnings.Count == 0);
    }

    /// <summary>The Section menu on backdrop, sound and model cards, in a real window.</summary>
    static void SectionMenus(Action<string, bool> Check)
    {
        var win = new NitroBlocks.MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1400, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            tab.Load(TestGames.Everything().First(g => g.Game.Title.StartsWith("18 ")).Game, null);
            var view = tab.GameView;
            tab.Select(tab.Project.Stage);
            view.ShowPage(1);
            win.UpdateLayout(); Pump();
            var page = view.BackdropPage;
            page.Refresh(0); Pump();
            var menu = page.SectionMenuForTest(0)!;
            var names = menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => (string)m.Header).ToList();
            Check($"sections: a backdrop's right-click menu has Section with {string.Join(", ", names)}", names.SequenceEqual(new[] { "None (always in memory)", "Level 1", "Level 2", "New section…" }));
            void Click(string header) => menu.Items.OfType<System.Windows.Controls.MenuItem>().First(m => (string)m.Header == header).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Click("Level 2"); Pump();
            string into = tab.Project.Backdrops[0].Section ?? "none", card = page.CardInfoForTest(0);
            menu = page.SectionMenuForTest(0)!;
            bool ticked = menu.Items.OfType<System.Windows.Controls.MenuItem>().First(m => (string)m.Header == "Level 2").IsChecked;
            Click("None (always in memory)"); Pump();
            string back = tab.Project.Backdrops[0].Section ?? "none";
            tab.Undo(); Pump();
            string undone = tab.Project.Backdrops[0].Section ?? "none";
            Check($"sections: picking Level 2 puts the backdrop in it (\"{into}\", the card says \"{card}\", ticked: {ticked}), None takes it out (\"{back}\"), Undo puts it back (\"{undone}\")",
                into == "Level 2" && card.StartsWith("Level 2 · ") && ticked && back == "none" && undone == "Level 2");
            view.ShowPage(3); win.UpdateLayout(); Pump();
            view.SoundPage.Refresh(0); Pump();
            var sm = view.SoundPage.SectionMenuForTest(0);
            view.ShowPage(4); win.UpdateLayout(); Pump();
            view.ModelsPage.Refresh(0); Pump();
            var mm = view.ModelsPage.SectionMenuForTest(0);
            Check($"sections: sounds and 3D models have the Section menu too (sound: {sm != null}, model: {mm != null}); the sound \"{tab.Project.Sounds[0].Name}\" says \"{view.SoundPage.CardInfoForTest(0)}\"", sm != null && mm != null && view.SoundPage.CardInfoForTest(0).StartsWith("Level 1"));
            // The Budget page while game 18 runs: what's loaded, how busy the DS is, and what's on the screens.
            var built20 = GameBuilder.Build(tab.Project.Respace());
            var tm = new NdsMachine { Card = new CardFolder(null, built20.Rom).Card, DsiMode = true, DsiChipReady = true, Argv = "sd:/" + CardFolder.GamePath };
            tm.Boot(built20.Rom);
            void Go(int n) { for (int i = 0; i < n; i++) tm.RunFrame(); }
            var budget = view.BudgetPage;
            view.ShowPage(5); win.UpdateLayout(); Pump();
            budget.TestMachine = tm;
            budget.Refresh();
            Go(60); budget.LiveForTest(); Pump();
            string before = budget.LiveTextForTest;
            tm.Buttons = 2; Go(4); tm.Buttons = 0; Go(90);
            budget.LiveForTest(); Pump();
            string after = budget.LiveTextForTest;
            TestPicture(budget, "sections-budget-live");
            tm.Buttons = 1 << 10; Go(4); tm.Buttons = 0; Go(30);
            budget.LiveForTest(); Pump();
            string freed = budget.LiveTextForTest;
            budget.TestMachine = null;
            Check($"sections: the Budget page shows what's loaded while the game runs (before: {before}) (after B: {after}) (after X: {freed})",
                before.Contains("Nothing is loaded") && after.Contains("Level 2: backdrops and sounds") && after.Contains("big planet (in Level 2) whole") && after.Contains("top field") && freed.Contains("Nothing is loaded") && after.Contains("%"));
            tab.Load(Starter(), null);
        }
        finally { win.Close(); }
    }
}
