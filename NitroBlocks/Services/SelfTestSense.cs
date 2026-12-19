using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

static partial class SelfTestGame
{
    /// <summary>
    /// The Scratch blocks added from the Control and Sensing lists (while, touching color, color is touching color, days since 2000,
    /// username, set drag mode) and values shown on the screen with their check boxes.
    /// </summary>
    internal static void Sensing(Action<string, bool> Check)
    {
        static Costume Square(string name, int size, Func<int, int, uint> f) => Costume.From(name, Fill(size, size, f));
        // v is 1 when it's true and 2 when it isn't, after a few pictures.
        static Block[] Test(Block b) => new[] { B("start"), B("forever", new[] { B("ifelse", b, new[] { B("setvar", "v", 1) }, new[] { B("setvar", "v", 2) }) }) };

        Rig Game(uint backdrop, Action<Rig>? more, params Block[] script)
        {
            var r = new Rig("v");
            r.P.Backdrops[0].Color = backdrop;
            r.S.Costumes.Clear();
            r.S.Costumes.Add(Square("me", 16, (x, _) => x < 8 ? 0xFF2040FFu : 0xFFFFE020u)); // blue on the left, yellow on the right
            r.S.Scripts.Add(Script(0, 0, script));
            more?.Invoke(r);
            return r.Go(10);
        }
        void Wall(Rig r, int x, uint color) => r.P.Sprites.Add(new Sprite { Name = "Wall", X = x, Costumes = { Square("wall", 16, (_, _) => color) } });

        // ---- touching color
        var onRed = Game(0xFF0000, null, Test(B("touchcolor", "#FF0000")));
        var onWhite = Game(0xFFFFFF, null, Test(B("touchcolor", "#FF0000")));
        Check($"touching color: on a red backdrop it's touching red ({onRed.Var(0)}), on a white one it isn't ({onWhite.Var(0)})", onRed.Var(0) == 1 && onWhite.Var(0) == 2 && !onRed.M.Crashed(out _));
        var onWall = Game(0xFFFFFF, r => Wall(r, 10, 0xFF20C020), Test(B("touchcolor", "#20C020")));
        var offWall = Game(0xFFFFFF, r => Wall(r, 40, 0xFF20C020), Test(B("touchcolor", "#20C020")));
        Check($"touching color: another sprite's color counts where they overlap ({onWall.Var(0)}), not when it's away ({offWall.Var(0)})", onWall.Var(0) == 1 && offWall.Var(0) == 2);
        var turned = Game(0xFFFFFF, r => Wall(r, 14, 0xFF20C020), Test(B("touchcolor", "#20C020")).Take(1).Append(B("point", 45)).Concat(Test(B("touchcolor", "#20C020")).Skip(1)).ToArray());
        Check($"touching color: turned, it still sees the color by its corner ({turned.Var(0)})", turned.Var(0) == 1);
        var pen = Game(0xFFFFFF, null, B("start"), B("hide"), B("pencolor", "#20C020"), B("setpensize", 6), B("goto", -40, 0), B("pendown"), B("goto", 40, 0), B("penup"), B("goto", 0, 0), B("show"),
            B("forever", new[] { B("ifelse", B("touchcolor", "#20C020"), new[] { B("setvar", "v", 1) }, new[] { B("setvar", "v", 2) }) }));
        Check($"touching color: a pen line counts too ({pen.Var(0)})", pen.Var(0) == 1);

        // ---- color is touching color: only the yellow right half is on the wall
        var yellowOn = Game(0xFFFFFF, r => Wall(r, 14, 0xFF20C020), Test(B("colortouch", "#FFE020", "#20C020")));
        var blueOn = Game(0xFFFFFF, r => Wall(r, 14, 0xFF20C020), Test(B("colortouch", "#2040FF", "#20C020")));
        Check($"color is touching color: the yellow half is on the green wall ({yellowOn.Var(0)}) and the blue half isn't ({blueOn.Var(0)})", yellowOn.Var(0) == 1 && blueOn.Var(0) == 2);

        // ---- while
        var loop = Game(0xFFFFFF, null, B("start"), B("while", B("lt", B("xpos"), 50), new[] { B("changex", 10) }), B("setvar", "v", B("xpos")));
        loop.Go(30);
        Check($"while: goes on as long as it's true (x position {loop.Var(0)})", loop.Var(0) == 50);

        // ---- days since 2000 and username
        var clock = Game(0xFFFFFF, null, B("start"), B("forever", new[] { B("setvar", "v", B("days2000")) }));
        double days = (DateTime.Now - new DateTime(2000, 1, 1)).TotalDays;
        Check($"days since 2000: {clock.Var(0):0.00} (this computer says {days:0.00})", Math.Abs(clock.Var(0) - days) < 1.1);
        var name = Game(0xFFFFFF, null, B("start"), B("setvar", "v", B("textlen", B("username"))), B("if", B("contains", B("username"), "Nitro"), new[] { B("changevar", "v", 100) }));
        Check($"username: the name in the DS's settings (\"NitroBlock\": {name.Var(0) - 100} letters, has \"Nitro\": {name.Var(0) > 100})", name.Var(0) == 110);

        // ---- set drag mode: on the touch screen, a draggable sprite follows the stylus, another one doesn't
        var drag = new Rig("v");
        drag.S.Screen = 1;
        drag.S.Costumes.Clear();
        drag.S.Costumes.Add(Square("me", 16, (_, _) => 0xFF2040FFu));
        drag.S.Scripts.Add(Script(0, 0, B("start"), B("dragmode", "1")));
        drag.P.Sprites.Add(new Sprite { Name = "Fixed", Screen = 1, X = -80, Costumes = { Square("f", 16, (_, _) => 0xFF20C020u) } });
        drag.Go(6);
        drag.M.TouchX = 130; drag.M.TouchY = 98; drag.M.TouchDown = true; drag.Go(3);
        for (int i = 0; i < 10; i++) { drag.M.TouchX += 3; drag.M.TouchY += 2; drag.Go(1); }
        drag.Go(3);
        drag.M.TouchDown = false; drag.Go(3);
        var (dx, dy) = (drag.ObjWord(1, 2) / 4096.0, drag.ObjWord(1, 3) / 4096.0);
        drag.M.TouchX = 48; drag.M.TouchY = 96; drag.M.TouchDown = true; drag.Go(3);
        for (int i = 0; i < 10; i++) { drag.M.TouchX += 3; drag.Go(1); }
        drag.M.TouchDown = false; drag.Go(3);
        double fx = drag.ObjWord(2, 2) / 4096.0;
        Check($"set drag mode: the stylus drags a draggable sprite (now at {dx:0}, {dy:0}; it moved 30 right and 20 down) and not another one ({fx:0})", dx == 30 && dy == -20 && fx == -80);

        // ---- check boxes: the shown values are on the screen
        var shown = new Rig("v");
        shown.S.X = 25;
        shown.P.Watches.Add(new Watch { Op = "volume" });
        shown.P.Watches.Add(new Watch { Op = "xpos", Sprite = shown.S.Name });
        shown.P.Watches.Add(new Watch { Op = "now", Menu = { "year" } });
        shown.S.Scripts.Add(Script(0, 0, B("start"), B("glide", 0.1, 30, 0)));
        shown.Go(30);
        TestShot(shown, "watches");
        var rows = Enumerable.Range(1, 3).Select(row => shown.TextRow(0, row).Trim()).ToList();
        Check($"check boxes: shown values on the screen: \"{string.Join("\" \"", rows)}\"",
            rows[0].StartsWith("volume") && rows[0].EndsWith("100") && rows[1].StartsWith(shown.S.Name + ": x position") && rows[1].EndsWith("30") && rows[2].EndsWith(DateTime.Now.Year.ToString()));
        var none = new Rig("v");
        none.S.Scripts.Add(Script(0, 0, B("start")));
        none.Go(10);
        Check($"check boxes: nothing ticked, nothing shown (\"{none.TextRow(0, 1).Trim()}\")", none.TextRow(0, 1).Trim().Length == 0);
        var mic = new Rig("v");
        mic.P.Watches.Add(new Watch { Op = "loudness" });
        Check("check boxes: a shown \"loudness\" puts the microphone part in the game", mic.Go(4).Built.Symbols!.Live!.Map.Functions.ContainsKey("loudness"));
    }
}
