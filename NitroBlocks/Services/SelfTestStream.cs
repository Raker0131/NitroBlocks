using System.IO;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

public static partial class TestGames
{
    /// <summary>A textured planet of about 1,000 polygons, like an uploaded model.</summary>
    internal static GameModel BigPlanet()
    {
        var planet = ModelLoader.Gltf(SampleModels.Glb(SampleModels.Ball(64, 48), GameProject.ToPng(SampleModels.Planet())), _ => null).Clean();
        return GameModel.From(ModelConverter.Convert(planet, new() { Size = 60, Polygons = 1000 }), "big planet", planet.Tris.Count);
    }

    /// <summary>
    /// A planet that stays in the game's file: first a small version is loaded, then it's taken out, then the whole one comes in.
    /// stream: false makes the same game with the planet in memory all the time, to compare.
    /// </summary>
    internal static GameProject Streaming(bool stream = true)
    {
        var p = New("Model streaming test", 60, new[] { "a", "b", "c", "d", "e", "f", "p1", "p0", "p2", "ok", "step", "done", "frames1", "frames2" });
        p.Models.Add(BigPlanet());
        var s = Thing(p, "Planet", 0, Costume.From("dot", Target()));
        Block Wait(int step, string v) => B("waituntil", B("or", B("ramin", "big planet"), B("gt", B("timer"), 4)));
        if (!stream) { On(s, B("start"), B("tomodel", "big planet"), B("goto3", 0, 10, 50), B("setvar", "done", 1)); return p; }
        On(s, B("start"), B("tomodel", "big planet"), B("goto3", 0, 10, 50), B("wait", 0.1),
            B("setvar", "a", B("ramin", "big planet")), B("setvar", "p0", B("polys3")), B("setvar", "b", B("ramleft")),
            B("resettimer"), B("ramloadsize", "big planet", 5, "KB"), B("setvar", "ok", B("worked")), Wait(1, "c"),
            B("setvar", "frames1", B("timer")), B("setvar", "c", B("ramin", "big planet")), B("wait", 0.1),
            B("setvar", "p1", B("polys3")), B("setvar", "d", B("ramleft")), B("setvar", "step", 1), B("wait", 0.3),
            B("ramfree", "big planet"), B("wait", 0.1), B("setvar", "e", B("ramin", "big planet")), B("setvar", "f", B("polys3")),
            B("resettimer"), B("ramload", "big planet"), Wait(2, "x"), B("setvar", "frames2", B("timer")), B("wait", 0.1),
            B("setvar", "p2", B("polys3")), B("setvar", "step", 2), B("wait", 0.3), B("setvar", "done", 1), Forever(B("wait", 0)));
        return p;
    }

    /// <summary>For a real DSi: the planet comes from the game's file on the SD card. A small version, the whole one, or out.</summary>
    static GameProject ModelLoadingTest()
    {
        var p = New("17 Model Loading Test", 60, new[] { "ms" });
        p.Models.Add(BigPlanet());
        Block[] Timed(Block load) => All(B("resettimer"), Line("bottom", 23, "Loading..."), load,
            IfElse(B("worked"), All(B("waituntil", B("or", B("ramin", "big planet"), B("gt", B("timer"), 10))), Set("ms", Near(B("mul", B("timer"), 1000))),
                    IfElse(B("ramin", "big planet"), new[] { Line("bottom", 23, "Loaded in ", Var("ms"), " ms") }, new[] { Line("bottom", 23, "It didn't come in.") })),
                new[] { Line("bottom", 23, "Not found on the memory card!") }));
        On(p.Stage, All(B("start"), Lines("bottom", 1, 1, "MODEL LOADING TEST", "The planet stays in this game's", "file until a button loads it.", "", "A: small (at most 5 KB)", "B: the whole planet", "X: take it out"),
            Forever(Line("bottom", 16, "In memory: ", B("ramin", "big planet")), Line("bottom", 18, "Polygons: ", B("polys3")), Line("bottom", 20, "Free: ", B("ramleft"), " KB"))));
        On(p.Stage, All(B("onkey", "A"), Timed(B("ramloadsize", "big planet", 5, "KB"))));
        On(p.Stage, All(B("onkey", "B"), Timed(B("ramload", "big planet"))));
        On(p.Stage, B("onkey", "X"), B("ramfree", "big planet"), Line("bottom", 23, "Taken out."));
        var s = Thing(p, "Planet", 0, Costume.From("dot", Target()));
        On(s, B("start"), B("tomodel", "big planet"), B("goto3", 0, 10, 50), Forever(B("turnright", 1)));
        return p;
    }
}

static partial class SelfTestGame
{
    /// <summary>Models that stay in the game's file until a block loads them ("load model into memory").</summary>
    public static void Streaming(Action<string, bool> Check)
    {
        var built = GameBuilder.Build(TestGames.Streaming().Respace());
        var plain = GameBuilder.Build(TestGames.Streaming(false).Respace());
        var rom = built.Rom;
        var sizes = GameBuilder.StreamSizes(TestGames.Streaming().FindModel("big planet")!);
        var list = sizes[0].DrawingList(out _, _ => default, out int fullPolys);
        Check($"streaming: the .nds ends with the models and a last block that says so ({rom.Length / 1024} KB, models start at {Bin.U32(rom, rom.Length - 500) / 1024} KB)", CardFolder.HasModels(rom) && Bin.U32(rom, rom.Length - 500) < rom.Length);
        Check($"streaming: the model is made in {sizes.Count} sizes ({string.Join(", ", sizes.Select(x => x.Faces.Count + " polygons"))})", sizes.Count >= 4 && sizes.Zip(sizes.Skip(1)).All(z => z.First.Faces.Count > z.Second.Faces.Count));
        // The game's code and data (what the DS loads into memory) don't have the model's drawing list; the end of the file does.
        int at9 = (int)Bin.U32(rom, 0x20), len9 = (int)Bin.U32(rom, 0x2C), start = (int)Bin.U32(rom, rom.Length - 500);
        var piece = list.AsSpan(64, 256).ToArray();
        int inPlain = plain.Rom.AsSpan((int)Bin.U32(plain.Rom, 0x20), (int)Bin.U32(plain.Rom, 0x2C)).IndexOf(piece);
        Check($"streaming: the model ({list.Length / 1024} KB) is only in the file, not in the game's memory (in memory: {rom.AsSpan(at9, len9).IndexOf(piece) >= 0}; in the file: {rom.AsSpan(start).IndexOf(piece) >= 0}; in memory without these blocks: {inPlain >= 0})",
            rom.AsSpan(at9, len9).IndexOf(piece) < 0 && rom.AsSpan(start).IndexOf(piece) >= 0 && inPlain >= 0);
        Check("streaming: the Budget page lists it as in the game file", built.Items.Any(i => i.InFile && i.Name == "big planet"));

        string dir = Path.Combine(Path.GetTempPath(), "nbstream" + Environment.ProcessId);
        try
        {
            foreach (var (how, dsi) in new[] { ("as Studio's emulator starts it", true), ("from /roms/nds/ without being told where it is", true), ("on a DS (not a DSi)", false), ("when it isn't on the card", true), ("when another version of it is on the card", true) })
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                MemoryCard card;
                string? argv = null;
                if (how.StartsWith("as Studio"))
                {
                    card = new CardFolder(null, rom).Card;
                    argv = "sd:/" + CardFolder.GamePath;
                }
                else
                {
                    card = new MemoryCard(64L << 20);
                    if (!how.StartsWith("when it isn't"))
                    {
                        Directory.CreateDirectory(Path.Combine(dir, "roms", "nds"));
                        var other = how.StartsWith("when another") ? GameBuilder.Build(Changed(TestGames.Streaming()).Respace()).Rom : rom;
                        File.WriteAllBytes(Path.Combine(dir, "roms", "nds", "My game.nds"), other);
                    }
                    File.WriteAllText(Path.Combine(dir, "notes.txt"), "hello");
                    FatDisk.Format(card, true).Fill(dir);
                }
                var m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi, Argv = argv };
                m.Boot(rom);
                int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
                int R(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000));
                int frames = 0;
                bool shot1 = false;
                while (frames < 1200 && V("done") == 0)
                {
                    m.RunFrame(); frames++;
                    if (!shot1 && V("step") == 1 && how.StartsWith("as Studio")) { for (int i = 0; i < 5; i++) m.RunFrame(); Shot(m, "stream-1 small version (at most 5 KB)"); shot1 = true; }
                }
                if (how.StartsWith("as Studio")) Shot(m, "stream-2 whole model");
                string seen = $"in memory before {V("a")}, polygons {V("p0")}; small: in {V("c")}, {V("p1")} polygons, worked {V("ok")}; taken out: in {V("e")}, polygons {V("f")}; whole: {V("p2")} polygons; {V("b")} KB free before, {V("d")} after; loading took {R("frames1") * 1000 / 4096} and {R("frames2") * 1000 / 4096} ms";
                if (how.StartsWith("when"))
                {
                    Check($"streaming {how}: nothing is loaded and \"did it work?\" says no ({seen})", V("done") == 1 && V("c") == 0 && V("ok") == 0 && V("p1") == 0 && V("p2") == 0);
                    continue;
                }
                int small = sizes.Last(x => (x.DrawingList(out _, _ => default, out _).Length + 511 & ~511) <= 5 * 1024 || x == sizes[^1]).Faces.Count;
                Check($"streaming {how}: invisible until it's loaded, the 5 KB version is smaller, out again, then the whole one ({seen})",
                    V("done") == 1 && V("a") == 0 && V("p0") == 0 && V("c") == 1 && V("ok") == 1 && V("p1") > 0 && V("p1") < V("p2") * 0.6 && V("e") == 0 && V("f") == 0 && V("p2") >= fullPolys * 0.9 && V("d") < V("b"));
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        // The testing game for a real DSi: B loads the whole planet, A the small one, X takes it out.
        var test = TestGames.Everything().First(g => g.Game.Title.StartsWith("17 ")).Game;
        var tb = GameBuilder.Build(test.Respace());
        var tm = new NdsMachine { Card = new CardFolder(null, tb.Rom).Card, DsiMode = true, DsiChipReady = true, Argv = "sd:/" + CardFolder.GamePath };
        tm.Boot(tb.Rom);
        int Ms() => (int)NdsMachine.R32(tm.MainRam, (int)(tb.Symbols!.Values.First(x => x.Name == "ms").Address - 0x02000000)) >> 12;
        void Go(int n) { for (int i = 0; i < n; i++) tm.RunFrame(); }
        void Press(int bit) { tm.Buttons = 1 << bit; Go(4); tm.Buttons = 0; Go(60); }
        Go(60);
        Shot(tm, "stream-3 testing game 17, nothing loaded");
        Press(1);
        int whole = Ms();
        Shot(tm, "stream-4 testing game 17, B pressed");
        Press(10);
        Press(0);
        int smallMs = Ms();
        Shot(tm, "stream-5 testing game 17, X then A pressed");
        Check($"streaming: testing game 17 loads the whole planet with B ({whole} ms), takes it out with X and loads the small one with A ({smallMs} ms)", whole > 0 && smallMs > 0 && tb.Warnings.Count == 0);
    }

    static GameProject Changed(GameProject p) { p.Title += " 2"; return p; }
}
