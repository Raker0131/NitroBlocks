using NitroBlocks.Nds;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Stage 8 self-tests: the 3D chip, the built-in models, the 3D blocks and the 3D example game.</summary>
static partial class SelfTestGame
{
    static void ThreeD(Action<string, bool> Check)
    {
        Chip(Check);
        Models(Check);
        Blocks3D(Check);
        Island(Check);
        FirstPerson(Check);
    }

    // ================================================================ the 3D chip by itself

    static void Chip(Action<string, bool> Check)
    {
        Vram vram = null!;
        Gpu3D g = null!;
        void P(int cmd, params uint[] v) { if (v.Length == 0) g.WritePort((uint)(0x400 + cmd * 4), 0); foreach (var x in v) g.WritePort((uint)(0x400 + cmd * 4), x); }
        void New(ushort control = 0x9)
        {
            vram = new Vram();
            g = new Gpu3D(vram) { Control = control };
            g.WriteReg(0x354, 0x7FFF);
            P(0x10, 0); P(0x15); P(0x10, 2); P(0x15);
            P(0x60, 0xBFFF0000);
        }
        static uint V10(double x, double y, double z) => (uint)((int)(x * 64) & 1023) | (uint)((int)(y * 64) & 1023) << 10 | (uint)((int)(z * 64) & 1023) << 20;
        void Square(double half, double z, int color, bool front = true, uint attr = 0x1F0080)
        {
            P(0x29, attr); P(0x40, 1); P(0x20, (uint)color);
            var c = new[] { (-half, -half), (half, -half), (half, half), (-half, half) };
            foreach (var (x, y) in front ? c : c.Reverse()) P(0x24, V10(x, y, z));
        }
        var line = new int[256];
        void Show(uint mode = 0) { P(0x50, mode); g.VBlank(); g.Draw(); }
        int At(int x, int y) { g.CopyLine(y, 0, line); return line[x]; }
        const int red = 31, green = 31 << 5, blue = 31 << 10, solid = 31 << 16;

        New();
        Square(0.5, 0, red); Show();
        Check("3D: square in the right place", At(128, 96) == (red | solid) && At(66, 50) == (red | solid) && At(60, 96) == -1 && At(128, 44) == -1 && At(190, 142) == (red | solid) && At(194, 96) == -1);
        Square(0.5, 0, red, false); Show();
        Check("3D: back sides are hidden", At(128, 96) == -1);
        Square(0.5, 0, red, false, 0x1F0040); Show();
        Check("3D: or shown if asked", At(128, 96) == (red | solid));
        Square(0.25, -0.5, green); Square(0.5, 0.5, red); Show();
        Check("3D: near covers far, whatever the order", At(128, 96) == (green | solid) && At(70, 96) == (red | solid));
        Square(3, 0, blue); Show();
        Check("3D: cut off at the screen's edges", At(0, 0) == (blue | solid) && At(255, 191) == (blue | solid) && g.PolygonCount == 1);
        Square(0.5, 0.2, red); Square(0.5, 0, blue, true, 0x010F0080); Show();
        int mix = At(128, 96);
        Check("3D: see-through surfaces mix", (mix & 31) is 14 or 15 or 16 && ((mix >> 10) & 31) is 14 or 15 or 16 && mix >> 16 == 31);
        Square(0.5, 0, blue, true, 0x010F0080); Show();
        Check("3D: see-through over nothing keeps its alpha", At(128, 96) >> 16 == 15);

        // The same square through the packed command queue.
        New();
        foreach (var w in new uint[] { 0x24204029, 0x1F0080, 1, red, V10(-0.5, -0.5, 0), 0x00242424, V10(0.5, -0.5, 0), V10(0.5, 0.5, 0), V10(-0.5, 0.5, 0), 0x00000050, 0 }) g.WriteFifo(w);
        g.VBlank(); g.Draw();
        Check("3D: packed commands", At(128, 96) == (red | solid) && g.PolygonCount == 1);

        // Matrices
        New();
        P(0x1C, 0x800, 0, 0); P(0x11); P(0x1B, 0x2000, 0x2000, 0x1000);
        uint sx = g.Read32(0x640), tx = g.Read32(0x640 + 48);
        P(0x12, 1);
        Check("3D: moving, scaling, push and pop", sx == 0x2000 && tx == 0x800 && g.Read32(0x640) == 0x1000 && g.Read32(0x640 + 48) == 0x800 && ((g.Status >> 8) & 31) == 0);
        P(0x71, 0x1000, 0);
        Check("3D: position test", g.Read32(0x620) == 0x1800 && g.Read32(0x62C) == 0x1000);
        P(0x70, 0x0000_0000, 0x1000_0000, 0x1000_1000); bool seen = (g.Status & 2) != 0;
        P(0x70, 0x0000_4000, 0x1000_0000, 0x1000_1000);
        Check("3D: box test", seen && (g.Status & 2) == 0);

        // Light from the viewer's side
        New();
        P(0x30, 0x7FFF); P(0x31, 0); P(0x32, (uint)(-511 & 1023) << 20); P(0x33, 0x7FFF);
        P(0x29, 0x1F0081); P(0x40, 0);
        P(0x21, 511u << 20); P(0x24, V10(-0.9, -0.9, 0)); P(0x24, V10(0.9, -0.9, 0)); P(0x21, 511u); P(0x24, V10(0, 0.9, 0));
        Show();
        int bright = At(128, 180) & 31, dark = At(128, 14) & 31;
        Check($"3D: light ({bright} facing it, {dark} sideways)", bright > 24 && dark < 6);

        // Textures: 16 colors, see-through color 0, repeated twice
        New();
        vram.SetCnt(0, 0x80); vram.SetCnt(5, 0x80);
        for (uint i = 0; i < 16; i++) vram.Write16Arm9(0x06800000 + i * 2, (ushort)((i & 1) == 0 ? 0x1111 : 0x0000)); // 8x8: left half 1, right half 0
        vram.Write16Arm9(0x06890002, green);
        vram.SetCnt(0, 0x83); vram.SetCnt(5, 0x83);
        P(0x2A, 3u << 26 | 1u << 29 | 1u << 16); P(0x2B, 0);
        P(0x29, 0x1F0080); P(0x40, 1); P(0x20, 0x7FFF);
        P(0x22, 0); P(0x24, V10(-1, -1, 0)); P(0x22, 256); P(0x24, V10(1, -1, 0)); P(0x22, 256 | 128u << 16); P(0x24, V10(1, 1, 0)); P(0x22, 128u << 16); P(0x24, V10(-1, 1, 0));
        Show();
        Check("3D: textures repeat and can have holes", At(10, 96) == (green | solid) && At(100, 96) == -1 && At(140, 96) == (green | solid) && At(230, 96) == -1);

        // Fog
        New(0x89);
        g.WriteReg(0x358, 0x7FFF); g.WriteReg(0x35A, 31);
        g.WriteReg(0x35C, 0x2000);
        for (uint i = 0; i < 32; i += 2) g.WriteReg(0x360 + i, 0x7F7F);
        g.WriteReg(0x360, 0x7F00);
        Square(0.5, -0.9, red, true, 0x1F8080); Show();
        int near = At(128, 96);
        Square(0.5, 0.9, red, true, 0x1F8080); Show();
        Check("3D: fog covers far things only", near == (red | solid) && At(128, 96) == (0x7FFF | solid));
        New();
        for (int i = 0; i < 2100; i++) Square(0.1, 0, red);
        Show();
        Check("3D: 1536 squares fill the chip's memory, like the real one", g.PolygonCount == 1536 && g.RamFull);
    }

    // ================================================================ the models

    static void Models(Action<string, bool> Check)
    {
        var bad = new List<string>();
        foreach (var name in Models3D.Names)
        {
            var m = Models3D.Find(name)!;
            var list = m.DrawingList(out double scale);
            if (m.PolygonCount is 0 or > 160 || scale <= 0 || list.Length % 4 != 0) bad.Add(name);
            if (m.Faces.Any(f => f.P.Length is < 3 or > 4 || f.N.Any(n => Math.Abs(n.Length() - 1) > 0.01))) bad.Add(name + " (shape)");
        }
        Check($"models: {Models3D.Names.Count} built in, all small" + (bad.Count > 0 ? " - not: " + string.Join(", ", bad) : ""), bad.Count == 0 && Models3D.Names.Count >= 16);
        // Closed shapes must have every side facing out: their signed volume is then close to what it should be.
        double Volume(string n) => Models3D.Find(n)!.Faces.Sum(f => Enumerable.Range(1, f.P.Length - 2).Sum(i => System.Numerics.Vector3.Dot(f.P[0], System.Numerics.Vector3.Cross(f.P[i], f.P[i + 1])) / 6.0));
        Check("models: all sides face out", Near(Volume("cube"), 8000, 1) && Near(Volume("ramp"), 4000, 1) && Volume("ball") is > 3000 and < 4189 && Volume("cylinder") is > 5800 and < 6284
            && Near(Volume("pyramid"), 8000 / 3.0, 1) && Volume("cone") is > 1900 and < 2095 && Volume("donut") > 1400);
    }

    // ================================================================ the blocks

    /// <summary>The blocks that rotate a 3D sprite around X, Y and Z.</summary>
    public static void Rotations(Action<string, bool> Check)
    {
        var r = new Rig("x", "y", "z", "x2", "y2", "z2", "other", "old", "dir");
        Block[] Note(string a, string b, string c) => new[] { B("setvar", a, B("rotis", "X")), B("setvar", b, B("rotis", "Y")), B("setvar", c, B("rotis", "Z")) };
        r.S.Scripts.Add(Script(0, 0, new[] { B("start"), B("tomodel", "car"), B("tilt3", 20), B("spin3", 30), B("roll3", 40), B("tilt3", 5) }.Concat(Note("x", "y", "z"))
            .Append(B("setrot3", 190, -45, 360)).Concat(Note("x2", "y2", "z2")).Concat(new[] { B("settilt", 12, 13), B("setvar", "old", B("add", B("tiltpos"), B("rotis", "Z"))), B("setvar", "dir", B("dir")) }).ToArray()));
        r.Go(30);
        Check($"rotate: X, Y and Z each have their own ({r.Var(0)}, {r.Var(1)}, {r.Var(2)})", Near(r.Var(0), 25) && Near(r.Var(1), 30) && Near(r.Var(2), 40));
        Check($"rotate: all three at once ({r.Var(3)}, {r.Var(4)}, {r.Var(5)})", Near(r.Var(3), -170) && Near(r.Var(4), -45) && Near(r.Var(5), 0));
        Check("rotate: the blocks of older games still work", Near(r.Var(7), 25) && Near(r.Var(8), -45) && r.Built.Warnings.Count == 0);

        // How it looks in the game: a car seen from behind.
        Img Look(params Block[] turn)
        {
            var g = new Rig();
            g.P.Backdrops.Clear();
            g.P.Backdrops.Add(new Backdrop { Name = "sky", Png = GameProject.ToPng(Fill(256, 192, (_, _) => 0xFF8CC8F0)) });
            g.P.TopBackdrop = g.P.BottomBackdrop = 0;
            g.S.Scripts.Add(Script(0, 0, new[] { B("start"), B("tomodel", "car"), B("goto3", 0, 0, 0), B("camgo", 0, 22, -62), B("camaim", 0, 0, 0) }.Concat(turn).ToArray()));
            g.Go(30);
            return Fill(256, 192, (x, y) => g.Pixel(0, x, y) | 0xFF000000);
        }
        var looks = new[] { ("0", Look()), ("X", Look(B("repeat", 5, new[] { B("tilt3", 10) }))), ("Y", Look(B("repeat", 5, new[] { B("spin3", 10) }))), ("Z", Look(B("repeat", 5, new[] { B("roll3", 10) }))), ("XYZ", Look(B("setrot3", 50, 50, 50))) };
        if (Environment.GetEnvironmentVariable("NB_PICS") is { } folder) foreach (var (n, i) in looks) System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, $"rotate-{n}.png"), GameProject.ToPng(i));
        int Differ(Img a, Img b) => a.Pixels.Zip(b.Pixels).Count(p => p.First != p.Second);
        int least = looks.SelectMany((a, i) => looks.Skip(i + 1).Select(b => Differ(a.Item2, b.Item2))).Min();
        // The blocks as they stand in the list, one under the other.
        var shown = new Sprite { Name = "Car", Costumes = { r.S.Costumes[0] }, Scripts = { Script(30, 30, B("start"), B("tomodel", "car"), B("goto3", 0, 10, 0), B("setrot3", 0, 0, 0), B("forever", new[] { B("tilt3", 15), B("spin3", 15), B("roll3", 15), B("setvar", "angle", B("rotis", "X")) })) } };
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        try
        {
            var g = Starter();
            g.Variables.Add(new Variable { Name = "angle" });
            g.Sprites[1] = shown;
            win.BlockGame.Load(g, null);
            win.UpdateLayout();
            TestPicture(win, "rotate-blocks");
            Document(Check, win);
        }
        finally { win.BlockGame.Load(FirstGame(), null); win.Close(); }
        Check($"rotate: every way looks different in the game (at least {least} pixels)", least > 400);
    }

    /// <summary>The Document button above the 3D blocks, and the window it opens.</summary>
    static void Document(Action<string, bool> Check, MainWindow win)
    {
        var ops = BlockDefs.All.Where(d => d.Category == BlockDefs.ThreeD && !BlockDefs.Retired.Contains(d.Op)).Select(d => d.Op).ToList();
        var others = BlockDocs.Others.SelectMany(p => p.Blocks).Select(d => d.Op).ToList();
        win.Palette.ShowCategory(BlockDefs.ThreeD);
        win.UpdateLayout();
        TestPicture(win, "document-button");
        void Click() => win.Palette.DocumentForTest!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Click();
        var w = win.OwnedWindows.OfType<Dialogs.DocumentWindow>().Single();
        (w.WindowStartupLocation, w.Left, w.Top) = (System.Windows.WindowStartupLocation.Manual, -4000, -4000);
        Click();
        Check("document: the button opens it once", win.OwnedWindows.OfType<Dialogs.DocumentWindow>().Count() == 1);
        var missing = ops.Except(w.OpsForTest).Concat(w.OpsForTest.Except(ops).Except(others)).ToList();
        Check($"document: all {ops.Count} 3D blocks are in it{(missing.Count > 0 ? " - not: " + string.Join(", ", missing) : "")}", missing.Count == 0 && ops.Count > 40);
        var parts = new List<int>();
        for (int i = 0; i < BlockDocs.ThreeD.Length; i++) { w.PartForTest = i; w.UpdateLayout(); parts.Add(w.PartForTest); w.RotateForTest(50); TestPicture((System.Windows.FrameworkElement)w.Content, $"document-{i}"); }
        Check($"document: the list on the left goes to each part ({string.Join(" ", parts)})", parts.SequenceEqual(Enumerable.Range(0, BlockDocs.ThreeD.Length)));
        w.ShowBlock("setrot3");
        var tried = w.SlideForTest(-30, 120, 45);
        TestPicture((System.Windows.FrameworkElement)w.Content, "document-try");
        Check("document: the sliders rotate the picture", tried[0] == -30 && tried[1] == 120 && tried[2] == 45 && w.PictureForTest(1)[1] == 50);
        if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 })
        {
            w.ShowBlock("tilt3");
            for (int i = 0; i < 24; i++) { w.RotateForTest(i * 15); TestPicture((System.Windows.FrameworkElement)w.Content, $"document-turn-{i:00}"); }
        }
        w.Close();
        Click();
        Check("document: opens again after closing", win.OwnedWindows.OfType<Dialogs.DocumentWindow>().Count() == 1);
        win.OwnedWindows.OfType<Dialogs.DocumentWindow>().Single().Close();

        // Every example is a working script.
        var bad = new List<string>();
        foreach (var d in BlockDocs.All.SelectMany(p => p.Blocks).Where(d => !BlockDocs.ModOnly.Contains(BlockDefs.Find(d.Op)!.Category)))
        {
            static bool Has(Block b, string op) => b.Op == op || b.Inputs.Any(i => i.Block != null && Has(i.Block, op)) || b.Inside.Any(m => m.Any(x => Has(x, op)));
            var r = new Rig();
            r.P.Models.Add(TestCharacter("hero", "walk", "wave", "jump")); // for the animation blocks' examples
            // What the other examples use: worlds, a message, a variable and another sprite.
            r.P.Worlds.AddRange(new[] { "Forest", "Cave" });
            r.P.Messages.Add("jump");
            r.P.Backdrops.Add(new Backdrop { Name = "castle", Color = 0x808080, Section = "Level 2" });
            r.P.Sounds.Add(new GameSound { Name = "level 1 music", Wav = Tone(0.2, _ => 440, _ => 0.5), Section = "Level 1" });
            r.P.Variables.Add(new Variable { Name = "score" });
            r.P.Sprites.Add(new Sprite { Name = "Coin", Costumes = { Costume.From("coin", Fill(8, 8, (_, _) => 0xFFFFD700u)) } });
            r.S.Costumes.Add(Costume.From("my pattern", Fill(16, 16, (x, y) => (x / 4 + y / 4) % 2 == 0 ? 0xFFFF8000u : 0xFFFFFFFFu)));
            r.S.Scripts.Add(new Script { Blocks = d.Example.Select(b => b.Clone()).ToList() });
            r.P.AddBuiltInModels(); // the built-in models it uses are in the game's Models, like in an opened game
            r.Go(20);
            if (r.Built.Warnings.Count > 0) bad.Add($"{d.Op}: {r.Built.Warnings[0]}");
            else if (r.M.Crashed(out _)) bad.Add(d.Op + " crashes");
            else if (!d.Example.Any(b => Has(b, d.Op))) bad.Add(d.Op + " isn't in its example");
            for (int n = 0; n < d.Example.Length; n++) if (!Menus(d.Example[n])) bad.Add(d.Op + ": a menu has no such choice");
            bool Menus(Block b) => b.Def.Slots.Select((s, i) => s.Kind != SlotKind.Menu || BlockCompiler.Choices(r.P, r.S, s.Menu).Contains(b.Inputs[i].Value)).All(x => x)
                && b.Inputs.All(i => i.Block == null || Menus(i.Block)) && b.Inside.All(m => m.All(Menus));
        }
        Check($"document: every example works in a game{(bad.Count > 0 ? " - " + string.Join("; ", bad.Distinct()) : "")}", bad.Count == 0);

        // The pictures rotate like the game does: the same robot, seen the same way, in both.
        var robot = new ModelRenderer(Models3D.Find("robot")!);
        double worst = 1;
        var scores = new List<string>();
        bool right = true;
        foreach (var (x, y, z) in new[] { (0, 0, 0), (50, 0, 0), (-50, 0, 0), (0, 50, 0), (0, -50, 0), (0, 0, 50), (0, 0, -50), (40, 60, -70) })
        {
            var r = new Rig();
            r.P.Backdrops.Clear();
            r.P.Backdrops.Add(new Backdrop { Name = "b", Png = GameProject.ToPng(Fill(256, 192, (_, _) => 0xFFFF00FF)) });
            r.P.TopBackdrop = r.P.BottomBackdrop = 0;
            r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "robot"), B("goto3", 0, 0, 0), B("camgo", 0, 24, -66), B("camaim", 0, 0, 0), B("setrot3", x, y, z)));
            r.Go(20);
            var game = Shape(i => !IsColor(r.Pixel(0, i % 256, i / 256), 0xFFFF00FF, 24));
            double Like(double a, double b, double c) { var mine = robot.Draw(0, 20, 1, ModelRenderer.Pose(a, b, c)); return Same(game, Shape(i => mine.Pixels[i] >> 24 != 0)); }
            // The camera in the game is a bit closer, so it's never exactly the same. Rotated the other way it has to fit worse.
            double good = Like(x, y, z), other = x == 0 && y == 0 && z == 0 ? 0 : Like(-x, -y, -z);
            worst = Math.Min(worst, good);
            right &= good > other;
            scores.Add($"{x},{y},{z}: {good * 100:0} not {other * 100:0}");
        }
        Check($"document: the pictures rotate the same way as the game ({string.Join("; ", scores)})", worst > 0.85 && right);

        // A shape, made 48 × 48 so its size in the picture doesn't matter.
        static bool[] Shape(Func<int, bool> on)
        {
            var at = Enumerable.Range(0, 49152).Where(on).ToList();
            if (at.Count == 0) return new bool[2304];
            int x0 = at.Min(i => i % 256), y0 = at.Min(i => i / 256), size = Math.Max(at.Max(i => i % 256) - x0, at.Max(i => i / 256) - y0) + 1;
            return Enumerable.Range(0, 2304).Select(i => { int x = x0 + (i % 48) * size / 48, y = y0 + (i / 48) * size / 48; return x < 256 && y < 192 && on(y * 256 + x); }).ToArray();
        }
        static double Same(bool[] a, bool[] b) => (double)a.Zip(b).Count(p => p.First && p.Second) / Math.Max(1, a.Zip(b).Count(p => p.First || p.Second));
    }

    static void Blocks3D(Action<string, bool> Check)
    {
        Rotations(Check);

        var r = new Rig("a", "b", "c", "d", "e", "f");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 10, 20, 30), B("move", 10), B("setvar", "a", B("zpos")), B("point", 90), B("move", 5), B("setvar", "b", B("xpos")),
            B("goto3", 0, 0, 0), B("setvar", "c", B("distance", "Other")), B("pointat", "Other"), B("setvar", "d", B("dir")),
            B("settilt", 30, 0), B("point", 0), B("fly3", 10), B("setvar", "e", B("ypos")), B("glide3", 0.3, 7, 8, 9), B("setvar", "f", B("add", B("xpos"), B("add", B("ypos"), B("zpos"))))));
        Extra(r, "Other", B("tomodel", "cube"), B("goto3", 30, 40, 30), B("wait", 99)).Scripts.Reverse();
        r.P.Sprites.Reverse(1, 2); // "Other" goes first, so it's in place in time
        r.Go(60);
        Check("3D blocks: move and turn", Near(r.Var(0), 40) && Near(r.Var(1), 15));
        Check($"3D blocks: distance and point towards ({r.Var(2):0.##}, {r.Var(3):0.##})", Near(r.Var(2), Math.Sqrt(3400), 0.1) && Near(r.Var(3), 45, 0.1));
        Check("3D blocks: fly and glide", Near(r.Var(4), 5, 0.05) && Near(r.Var(5), 24));

        // Falling, landing, jumping
        r = new Rig("y", "top", "ground", "z", "wall", "x");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 0, 60, 0), B("gravity", "on"), B("wait", 1), B("setvar", "y", B("ypos")), B("setvar", "ground", B("onground")),
            B("jump3", 10), B("repeat", 30, new[] { B("if", B("gt", B("ypos"), Var("top")), new[] { B("setvar", "top", B("ypos")) }) }),
            B("repeat", 60, new[] { B("move", 2) }), B("setvar", "z", B("zpos")), B("setvar", "wall", B("atwall"))));
        Extra(r, "Floor", B("tomodel", "ground"), B("goto3", 0, 0, 0), B("solid", "on"));
        Extra(r, "Wall", B("tomodel", "cube"), B("goto3", 0, 10, 60), B("solid", "on"));
        r.Go(260);
        Check($"3D blocks: falls and lands ({r.Var(0):0.##})", r.Var(0) == 10 && r.Var(2) == 1);
        Check($"3D blocks: jump 10 reaches {r.Var(1) - 10:0.#} high", r.Var(1) - 10 is > 40 and < 55);
        Check($"3D blocks: a wall stops you (at z {r.Var(3):0.#})", r.Var(3) is > 38 and < 44 && r.Var(4) == 1);

        // Up a ramp, onto what's behind it; and a turned ramp sideways
        foreach (int turn in new[] { 0, 90 })
        {
            r = new Rig("y", "far");
            r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "robot"), B("goto3", 0, 0, 0), B("standon", 0), B("point", turn), B("gravity", "on"), B("wait", 0.3),
                B("repeat", 45, new[] { B("move", 2) }), B("wait", 0.3), B("setvar", "y", B("ypos")), B("setvar", "far", turn == 0 ? B("zpos") : B("xpos"))));
            Extra(r, "Floor", B("tomodel", "ground"), B("goto3", 0, 0, 0), B("solid", "on"));
            Extra(r, "Ramp", B("tomodel", "ramp"), B("goto3", turn == 0 ? 0 : 40, 10, turn == 0 ? 40 : 0), B("point", turn), B("stretch3", 200, 100, 200), B("solid", "on"));
            Extra(r, "Box", B("tomodel", "cube"), B("goto3", turn == 0 ? 0 : 80, 10, turn == 0 ? 80 : 0), B("stretch3", 200, 100, 200), B("solid", "on"));
            r.Go(160);
            Check($"3D blocks: walks up a ramp{(turn == 0 ? "" : " that's turned")} (at height {r.Var(0):0.#}, {r.Var(1):0.#} along)", Near(r.Var(0), 20 + Models3D.Find("robot")!.HalfY, 0.2) && Near(r.Var(1), 90, 0.5));
        }

        // Riding a moving platform, touching, size
        r = new Rig("x", "y", "touch", "no", "ball");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 0, 35, 0), B("gravity", "on"), B("wait", 2), B("setvar", "x", B("xpos")), B("setvar", "y", B("ypos")),
            B("setvar", "touch", B("touching", "Lift")), B("setvar", "no", B("touching", "Ball")), B("goto", 205, 40), B("setvar", "ball", B("touching", "Ball"))));
        Extra(r, "Lift", B("tomodel", "cube"), B("goto3", 0, 0, 0), B("setsize", 200), B("solid", "on"), B("wait", 0.5), B("glide3", 1, 50, 30, 0));
        Extra(r, "Ball", B("tomodel", "ball"), B("goto3", 220, 40, 0));
        r.Go(180);
        Check($"3D blocks: rides a moving platform ({r.Var(0):0.#}, {r.Var(1):0.#})", Near(r.Var(0), 50, 0.2) && Near(r.Var(1), 60, 0.2));
        Check("3D blocks: touching", r.Var(2) == 1 && r.Var(3) == 0 && r.Var(4) == 1);

        // D-pad, and how the camera and colors look
        r = new Rig("x", "z", "dir", "polys");
        r.P.Backdrops[0].Color = 0x00FF00;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 0, 0, 0), B("color3", "red"), B("camgo", -100, 0, 0), B("camdir", 90, 0), B("wait", 0.2), B("setvar", "polys", B("polys3")),
            B("forever", DpadWalk(2).Concat(new[] { B("setvar", "x", B("xpos")), B("setvar", "z", B("zpos")), B("setvar", "dir", B("dir")) }).ToArray())));
        r.Go(30);
        uint c = r.Pixel(0, 128, 96);
        Check($"3D blocks: camera, color, and the backdrop as sky ({c:X})", (c >> 16 & 255) > 80 && (c & 255) < 60 && r.Pixel(0, 100, 96) == 0xFF00FF00 && r.Pixel(0, 128, 76) == 0xFF00FF00 && r.Pixel(0, 144, 96) != 0xFF00FF00);
        Check("3D blocks: polygons on the screen", r.Var(3) == 6);
        r.M.Buttons = 1 << NdsMachine.KeyUp; r.Go(20); double ahead = r.Var(0);
        r.M.Buttons = 1 << NdsMachine.KeyRight; r.Go(20);
        Check($"3D blocks: D-pad walks the way the camera looks ({r.Var(0):0.#}, {r.Var(1):0.#})", ahead is > 14 and < 26 && Near(r.Var(0), ahead, 4) && r.Var(1) is < -14 and > -26);
        r.M.Buttons = 0;

        // Wrapping a costume, fog, ghost, turning back to 2D
        r = new Rig("v");
        r.P.Backdrops[0].Color = 0x0000FF;
        r.S.Costumes.Add(Costume.From("green", new Nds.Img(16, 16, Enumerable.Repeat(0xFF00FF00u, 256).ToArray())));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 0, 0, 0), B("camgo", 0, 0, -60), B("camdir", 0, 0), B("sun3", 180, 0), B("skin3", "green"), B("wait", 0.2),
            B("setghost", 50), B("wait", 0.2), B("setghost", 0), B("fog3", "near", "white"), B("goto3", 0, 0, 600), B("setsize", 800), B("wait", 0.2), B("to2d"), B("goto", 0, 0), B("setsize", 100), B("fog3", "no", "white")));
        r.Go(13);
        uint wrapped = r.Pixel(0, 128, 96);
        r.Go(12);
        uint ghost = r.Pixel(0, 128, 96);
        r.Go(13);
        uint foggy = r.Pixel(0, 128, 96), sky = r.Pixel(0, 3, 3);
        r.Go(20);
        Check($"3D blocks: wrapped costume ({wrapped:X})", (wrapped >> 8 & 255) > 180 && (wrapped & 255) < 40);
        Check($"3D blocks: ghost ({ghost:X})", (ghost >> 8 & 255) is > 70 and < 170 && (ghost & 255) is > 70 and < 190);
        Check($"3D blocks: fog ({foggy:X}, {sky:X})", foggy == 0xFFFFFFFF && sky == 0xFFFFFFFF);
        Check("3D blocks: back to 2D", r.Pixel(0, 128, 95) == Bgra(TestGraphics.HeroColors[2]) && r.Pixel(0, 3, 3) == 0xFF0000FF);
    }

    static Sprite Extra(Rig r, string name, params Block[] script)
    {
        var s = new Sprite { Name = name, Costumes = { r.S.Costumes[0] } };
        s.Scripts.Add(Script(0, 0, script.Prepend(B("start")).ToArray()));
        r.P.Sprites.Add(s);
        return s;
    }

    /// <summary>The camera blocks and first-person controls.</summary>
    static void FirstPerson(Action<string, bool> Check)
    {
        var r = new Rig("x", "y", "z", "dir", "tilt", "gx", "gz", "aim", "aim2");
        Block[] Note() => new[] { B("setvar", "x", B("camis", "x position")), B("setvar", "y", B("camis", "y position")), B("setvar", "z", B("camis", "z position")), B("setvar", "dir", B("camis", "direction")), B("setvar", "tilt", B("camis", "tilt")) };
        r.S.Scripts.Add(Script(0, 0, new[] { B("start"), B("tomodel", "cube"), B("goto3", 200, 10, 0), B("camgo", 0, 10, 0), B("camaim", 100, 110, 0) }.Concat(Note()).Append(B("wait", 0.5))
            .Concat(new[] { B("camdir", 90, 0), B("cammove", 10, "forward"), B("cammove", 4, "left"), B("cammove", 3, "up"), B("camtiltby", -20) }).Concat(Note()).Append(B("wait", 0.5))
            .Concat(new[] { B("camglide", 0.3, 1, 2, 3), B("setvar", "gx", B("camis", "x position")), B("setvar", "gz", B("camis", "z position")), B("camlook"), B("wait", 0.1), B("setvar", "aim", B("aimed3")), B("camturn", 30), B("wait", 0.1), B("setvar", "aim2", B("aimed3")) }).ToArray()));
        r.Go(15);
        Check($"camera: point at a place ({r.Var(3):0.#}, {r.Var(4):0.#})", Near(r.Var(3), 90, 0.1) && Near(r.Var(4), 45, 0.2));
        r.Go(30);
        Check($"camera: move, rise and tilt ({r.Var(0):0.#}, {r.Var(1):0.#}, {r.Var(2):0.#}, {r.Var(4):0.#})", Near(r.Var(0), 10, 0.1) && Near(r.Var(1), 13, 0.1) && Near(r.Var(2), 4, 0.1) && Near(r.Var(4), -20, 0.1));
        r.Go(60);
        Check("camera: glide", r.Var(5) == 1 && r.Var(6) == 3);
        Check("camera: knows when it points at a sprite", r.Var(7) == 1 && r.Var(8) == 0);

        // Walking in first person, with each way of looking around.
        Rig Fps(string with)
        {
            var f = new Rig("x", "z", "dir", "tilt", "eye", "aim");
            f.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "robot"), B("goto3", 0, 0, 0), B("standon", 0), B("gravity", "on"), B("eyes3", 25),
                B("forever", new[] { B("fps3", 2, with, 100), B("setvar", "x", B("xpos")), B("setvar", "z", B("zpos")), B("setvar", "dir", B("dir")), B("setvar", "tilt", B("camis", "tilt")), B("setvar", "eye", B("camis", "y position")) })));
            Extra(f, "Floor", B("tomodel", "ground"), B("goto3", 0, 0, 0), B("solid", "on"));
            Extra(f, "Target", B("tomodel", "ball"), B("goto3", 0, 25, 120), B("forever", new[] { B("setvar", "aim", B("aimed3")) }));
            return f;
        }
        r = Fps("the stylus");
        r.Go(30);
        Check($"first person: eyes 25 above the ground ({r.Var(4):0.#})", Near(r.Var(4), 25, 0.5) && r.Var(5) == 1);
        Check("first person: my own body isn't in the way", r.M.Gpu3D.PolygonCount < 60);
        r.M.Buttons = 1 << NdsMachine.KeyUp; r.Go(20);
        double z = r.Var(1);
        r.M.Buttons = 1 << NdsMachine.KeyRight; r.Go(20);
        r.M.Buttons = 0; r.Go(4);
        Check($"first person: walk and step sideways ({r.Var(0):0.#}, {r.Var(1):0.#})", z is > 14 and < 26 && r.Var(0) is > 14 and < 26 && Near(r.Var(2), 0));
        r.M.TouchX = 100; r.M.TouchY = 90; r.M.TouchDown = true; r.Go(8);
        double before = r.Var(2);
        for (int i = 0; i < 10; i++) { r.M.TouchX += 5; r.M.TouchY -= 2; r.Go(2); }
        r.Go(4);
        r.M.TouchDown = false; r.Go(8);
        double turned = r.Var(2), tilted = r.Var(3);
        r.M.TouchX = 20; r.M.TouchY = 20; r.M.TouchDown = true; r.Go(8);
        r.M.TouchDown = false; r.Go(4);
        Check($"first person: dragging the stylus looks around ({turned:0.#}, {tilted:0.#})", before == 0 && Near(turned, 30, 1) && Near(tilted, 12, 1) && Near(r.Var(2), turned) && Near(r.Var(3), tilted));
        r.M.Buttons = 1 << NdsMachine.KeyUp; double x0 = r.Var(0), z0 = r.Var(1); r.Go(20);
        Check("first person: walks where you look", Near(Math.Atan2(r.Var(0) - x0, r.Var(1) - z0) * 180 / Math.PI, turned, 2));
        r = Fps("the A B X Y buttons");
        r.Go(20); r.M.Buttons = 1 << NdsMachine.KeyA | 1 << NdsMachine.KeyX; r.Go(20); r.M.Buttons = 0; r.Go(4);
        Check($"first person: look with A B X Y ({r.Var(2):0.#}, {r.Var(3):0.#})", r.Var(2) is > 20 and < 40 && r.Var(3) is > 12 and < 28);
        r = Fps("D-pad left and right");
        r.Go(20); r.M.Buttons = 1 << NdsMachine.KeyLeft | 1 << NdsMachine.KeyR; r.Go(20); r.M.Buttons = 0; r.Go(4);
        Check($"first person: turn with the D-pad ({r.Var(2):0.#})", r.Var(2) is < -20 and > -45 && r.Var(0) > 8);

        // A wall in front hides the target; flying the camera; a sprite without a model.
        r = Fps("the stylus");
        Extra(r, "Wall", B("tomodel", "cube"), B("goto3", 0, 20, 60), B("setsize", 200), B("solid", "on"), B("wait", 0.5), B("goto3", 60, 20, 60), B("wait", 99));
        r.Go(20); bool hidden = r.Var(5) == 0; r.Go(40);
        Check("first person: can't aim through walls", hidden && r.Var(5) == 1);
        r = new Rig("x", "y", "z");
        r.P.Stage.Scripts.Add(Script(0, 0, B("start"), B("camgo", 0, 0, 0), B("camdir", 90, 0), B("forever", new[] { B("camfly", 2, "the A B X Y buttons"), B("setvar", "x", B("camis", "x position")), B("setvar", "y", B("camis", "y position")) })));
        r.Go(10); r.M.Buttons = 1 << NdsMachine.KeyUp | 1 << NdsMachine.KeyR; r.Go(20);
        Check($"camera: fly around with the buttons ({r.Var(0):0.#}, {r.Var(1):0.#})", r.Var(0) is > 14 and < 26 && r.Var(1) is > 14 and < 26);
        r = new Rig("y");
        r.S.Scripts.Add(Script(0, 0, B("start"), B("goto", 0, 0), B("eyes3", 20), B("wait", 0.2), B("setvar", "y", B("camis", "y position")), B("camfollow", "staying behind me", 90, 50), B("wait", 1)));
        r.Go(30);
        Check("first person: works without a model too", r.Var(0) == 20 && r.Built.Warnings.Count == 0);

        // The example, played to the end: the player turns to each balloon and shoots.
        var p = BalloonBlaster();
        var built = GameBuilder.Build(p);
        Check("first person example: builds without warnings" + string.Concat(built.Warnings.Select(w => " - " + w)), built.Warnings.Count == 0);
        var m = new NdsMachine();
        m.Boot(built.Rom);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) m.RunFrame();
        Check($"first person example: fast enough ({m.Gpu3D.PolygonCount} polygons, {sw.ElapsedMilliseconds} ms per DS second)", !m.Crashed(out _) && m.Gpu3D.PolygonCount > 100 && sw.ElapsedMilliseconds < Limit);
        if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 } dir) SelfTestEmu.SaveScreens(m, System.IO.Path.Combine(dir, "firstperson.png"));
        // Balloons on the ground are behind boxes from some places, so look from up high, over everything.
        var play = new List<Block> { B("start"), B("setvar", "popped", 0), B("wait", 0.5), B("camgo", 0, 140, -20) };
        foreach (var put in p.Sprites.First(s => s.Name == "Balloon").Scripts[0].Blocks.Where(b => b.Op == "goto3"))
            play.AddRange(new[] { B("camaim", double.Parse(put.Inputs[0].Value), double.Parse(put.Inputs[1].Value) + 4, double.Parse(put.Inputs[2].Value)), B("wait", 0.1), B("broadcast", "shoot"), B("wait", 0.2) });
        p.Sprites[1].Scripts[0] = Script(0, 0, play.ToArray());
        m = new NdsMachine();
        m.Boot(GameBuilder.Build(p).Rom);
        int at = (int)(GameBuilder.LastArm9BssEnd - 0x02000000) - 8;
        for (int i = 0; i < 420; i++) m.RunFrame();
        Check($"first person example: all balloons can be popped ({NdsMachine.R32(m.MainRam, at) / 4096} of 10)", NdsMachine.R32(m.MainRam, at) == 10 * 4096);
    }

    static uint Bgra(ushort c) => Nds.NPalette.FromBgr555(c);

    // ================================================================ the example game

    internal static void IslandForTest(Action<string, bool> Check) => Island(Check);

    static void Island(Action<string, bool> Check)
    {
        // At the start, "button held?" sees only the buttons really held (the engine used to say all of them, for one frame).
        var held = new Rig("any held", "up held");
        held.S.Scripts.Add(Script(0, 0, B("start"), B("if", B("key", "any"), new[] { B("changevar", "any held", 1) }), B("if", B("key", "up"), new[] { B("changevar", "up held", 1) })));
        held.Go(20);
        var held2 = new Rig("any held");
        held2.S.Scripts.Add(Script(0, 0, B("start"), B("if", B("key", "up"), new[] { B("changevar", "any held", 1) })));
        held2.Built = GameBuilder.Build(held2.P); held2.M = new NdsMachine { Buttons = 1 << NdsMachine.KeyUp }; held2.M.Boot(held2.Built.Rom); held2.Go(20);
        Check($"buttons: when the game starts, \"button held?\" is false for buttons nobody holds ({held.Var(0)}, {held.Var(1)}) and true for one held from the start ({held2.Var(0)})",
            held.Var(0) == 0 && held.Var(1) == 0 && held2.Var(0) == 1);

        var built = GameBuilder.Build(CoinIsland());
        Check("3D game: example builds without warnings" + string.Concat(built.Warnings.Select(w => " - " + w)), built.Warnings.Count == 0);
        Check("3D game: the 3D starter builds", GameBuilder.Build(First3D()).Warnings.Count == 0);
        var m = new NdsMachine();
        m.Boot(built.Rom);
        for (int i = 0; i < 120; i++) m.RunFrame();
        uint[] a, b;
        lock (m.Screens) a = m.Screens.Take(49152).ToArray();
        m.Buttons = 1 << NdsMachine.KeyUp;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) m.RunFrame();
        long ms = sw.ElapsedMilliseconds;
        lock (m.Screens) b = m.Screens.Take(49152).ToArray();
        Check($"3D game: runs and moves ({m.Gpu3D.PolygonCount} polygons, {ms} ms per DS second)", !m.Crashed(out _) && m.Gpu3D.PolygonCount > 150 && a.Zip(b).Count(x => x.First != x.Second) > 8000 && ms < Limit);
        Check("3D game: many colors on the screen", b.Distinct().Count() > 40);
        Check("3D game: can be finished by walking and jumping", Finish());
        if (_stuck.Length > 0) Check("3D game: the route ended with " + _stuck, false);
        // Every model together.
        var all = new Rig();
        all.S.Scripts.Add(Script(0, 0, Models3D.Names.SelectMany(n => new[] { B("tomodel", n), B("goto3", B("random", -60, 60), B("random", 0, 60), B("random", 0, 200)), B("clone", "myself") }).Prepend(B("start")).ToArray()));
        all.Go(60);
        Check($"3D game: all {Models3D.Names.Count} models together ({all.M.Gpu3D.PolygonCount} polygons)", !all.M.Crashed(out _) && all.M.Gpu3D.PolygonCount > 300);
    }

    /// <summary>Plays the example from start to flag: the robot's own script is replaced by a route, with the same speed and jump a player has.</summary>
    static bool Finish()
    {
        var p = CoinIsland();
        var bot = new List<Block> { B("start"), B("tomodel", "robot"), B("goto3", 0, 0, -150), B("standon", 5), B("gravity", "on"), B("wait", 0.5) };
        double x = 0, z = -150;
        void Go(double tx, double tz, bool jump = false)
        {
            double d = Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z));
            bot.Add(B("point", Math.Round(Math.Atan2(tx - x, tz - z) * 180 / Math.PI, 3)));
            if (jump) bot.Add(B("jump3", 9.5));
            int n = (int)Math.Ceiling(d / 3);
            bot.Add(B("repeat", n, new[] { B("move", Math.Round(d / n, 4)) }));
            if (jump) bot.Add(B("wait", 0.6));
            x = tx; z = tz;
        }
        Go(0, -60); Go(0, 40); Go(0, -60); Go(60, -120); Go(-60, -130); Go(-120, -110);
        Go(-60, -95); Go(-60, -60, true); Go(-60, -40, true); Go(-84, -20, true); Go(-110, 10, true);
        Go(-110, -60); bot.Add(B("wait", 1)); Go(20, -90); Go(90, -85); Go(90, 80);
        bot.Add(B("waituntil", B("gt", B("of", "x position", "Lift"), 89.9))); Go(90, 125);
        bot.Add(B("waituntil", B("lt", B("of", "x position", "Lift"), 0.1))); x = 0; z = 125;
        Go(-60, 130);
        p.Sprites[1].Scripts[0] = Script(0, 0, bot.ToArray());
        p.Variables.Add(new Variable { Name = "won" });
        p.Stage.Scripts.Add(Script(0, 0, B("receive", "you win"), B("setvar", "won", 1)));
        var m = new NdsMachine();
        m.Boot(GameBuilder.Build(p).Rom);
        int at = (int)(GameBuilder.LastArm9BssEnd - 0x02000000) - 16; // two variables, each with its "shown" flag
        for (int i = 0; i < 60 * 60 && !m.Crashed(out _); i++) { m.RunFrame(); if (NdsMachine.R32(m.MainRam, at + 8) == 4096) return true; }
        _stuck = $"coins {NdsMachine.R32(m.MainRam, at) / 4096}";
        if (Environment.GetEnvironmentVariable("NB_SHOT") is { Length: > 0 } png) SelfTestEmu.SaveScreens(m, png);
        return false;
    }
    static string _stuck = "";

    /// <summary>A picture of every built-in model, for checking them by eye.</summary>
    public static void ModelSheet(string folder)
    {
        var names = Models3D.Names.ToList();
        for (int page = 0; page * 6 < names.Count; page++)
        {
            var p = Starter();
            p.Backdrops[0].Color = 0x405070;
            for (int i = 0; i < 6 && page * 6 + i < names.Count; i++)
            {
                var name = names[page * 6 + i];
                var m = Models3D.Find(name)!;
                var s = i == 0 ? p.Sprites[1] : new Sprite { Name = name };
                if (i > 0) { s.Costumes.Add(p.Sprites[1].Costumes[0]); p.Sprites.Add(s); }
                s.Scripts.Add(Script(0, 0, B("start"), B("camgo", 0, 45, -150), B("camdir", 0, -17), B("tomodel", name), B("goto3", (i % 3 - 1) * 62, i < 3 ? 42 : -18, 0), B("setsize", 2400 / m.Radius), B("point", 150)));
            }
            var rom = new NdsMachine();
            rom.Boot(GameBuilder.Build(p).Rom);
            for (int f = 0; f < 30; f++) rom.RunFrame();
            SelfTestEmu.SaveScreens(rom, System.IO.Path.Combine(folder, $"models{page}.png"));
        }
    }
}
