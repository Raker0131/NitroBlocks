using System.Numerics;
using System.IO;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>
/// One game to try everything on a real console: a menu with ten rooms. Up, down and A (or a tap) open a room;
/// holding Select for a moment goes back to the menu (the game starts over).
/// </summary>
public static partial class TestGames
{
    static readonly string[] Rooms =
    {
        "Buttons and touch", "Sounds and notes", "Microphone", "2D sprites, effects", "3D, bones, gravity",
        "Sections, model loading", "Memory card", "Music and pictures", "This console", "Two consoles",
    };

    static Block InRoom(int n) => B("eq", Var("room"), n);

    /// <summary>A person with bones and two animations: waving, and walking.</summary>
    static GameModel WavingPerson()
    {
        var m = SelfTestGame.TestPerson("person").Model;
        var rig = m.Rig!;
        int Bn(string name) => rig.Find(name);
        // A key turns a bone; it stays where it is on the bone it hangs on.
        BoneKey K(int frame, string bone, float x, float z) => new(frame, Quaternion.CreateFromYawPitchRoll(0, x * MathF.PI / 180, z * MathF.PI / 180), rig.Bones[Bn(bone)].T);
        void Key(Animation a, string bone, int frame, float x, float z) => a.SetKey(Bn(bone), K(frame, bone, x, z));
        // Waving: the right arm goes up beside the head, the hand goes left and right three times, and the arm comes down again.
        var wave = new Animation { Name = "wave", Length = 60, Loop = false };
        foreach (var (f, up, hand) in new[] { (0, 0f, 0f), (12, 160f, 0f), (20, 160f, 35f), (28, 160f, -25f), (36, 160f, 35f), (44, 160f, -25f), (50, 160f, 0f), (60, 0f, 0f) })
        {
            Key(wave, "upper arm R", f, 0, -up);
            Key(wave, "forearm R", f, 0, -hand);
        }
        var walk = new Animation { Name = "walk", Length = 30, Loop = true };
        // Walking: each leg swings forward and back, the arm on the other side with it; the knee bends while the leg comes forward.
        foreach (var (bone, sign) in new[] { ("thigh L", 1f), ("thigh R", -1f), ("upper arm R", 1f), ("upper arm L", -1f) })
            foreach (var (f, a) in new[] { (0, 28f), (15, -28f), (30, 28f) }) Key(walk, bone, f, a * sign, 0);
        foreach (var (shin, at) in new[] { ("shin L", 0), ("shin R", 15) })
            foreach (var (f, a) in new[] { (0, 0f), (8, 40f), (15, 0f), (30, 0f) }) Key(walk, shin, (f + at) % 31 == 31 ? 30 : Math.Min(30, f + at), a, 0);
        rig.Animations.Add(wave);
        rig.Animations.Add(walk);
        return GameModel.From(m, "person", m.Faces.Count);
    }

    internal static GameProject Everything1()
    {
        var p = New("20 Test Everything", 60, new[]
        {
            "room", "pick", "row", "held", "cover",
            "up ok", "down ok", "left ok", "right ok", "A ok", "B ok", "X ok", "Y ok", "L ok", "R ok", "Start ok", "Select ok", "working",
            "music on", "note", "loudest", "busy", "learned",
            "pictures", "now", "balls", "i",
            "model", "foggy", "walking",
            "ms",
            "step", "bad", "starts", "gold",
            "loading", "barlen", "bari",
            "closed",
            "other", "sent", "answers", "waiting", "lost times", "slowest",
        }, "room 1", "room 2", "room 3", "room 4", "room 5", "room 6", "room 7", "room 8", "room 9", "room 10", "music bar", "ping", "pong", "pressed");
        p.Lists.Add("numbers");
        p.Backdrops.Add(new Backdrop { Name = "sky", Png = GameProject.ToPng(Night()) }.InSection("Level 1"));
        p.Backdrops.Add(new Backdrop { Name = "meadow", Png = GameProject.ToPng(Field()) }.InSection("Level 2"));
        p.Sounds.Add(Good()); p.Sounds.Add(Crash()); p.Sounds.Add(Tick()); p.Sounds.Add(Win()); p.Sounds.Add(Music());
        p.Sounds.Add(Sound("chime", 0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => 0.3 * Math.Min(1, (0.9 - t) * 3)));
        p.Sounds.Add(Sound("low", 1, _ => 330, t => 0.8 * (1 - t)).InSection("Level 1"));
        p.Sounds.Add(Sound("high", 1, _ => 660, t => 0.8 * (1 - t)).InSection("Level 2"));
        p.Models.Add(BigPlanet());
        p.Models.Add(WavingPerson());
        var st = p.Stage;

        // Something that happens in one room only.
        void Key(int room, string key, params Block[] then) => On(st, All(B("onkey", key), If(InRoom(room), then)));
        void KeyUp(int room, string key, params Block[] then) => On(st, All(B("onkeyup", key), If(InRoom(room), then)));
        Block[] Title(string name, params string[] help) => All(B("cleartext", "top"), B("cleartext", "bottom"), B("textcolor", "top", "white"),
            Text("top", 1, 1, name), Text("top", 1, 23, "Hold SELECT: back to the menu"), Lines("bottom", 1, 1, help));
        Block Said(object what) => Line("top", 21, what);

        // ================================================================ the menu
        // The > in front of the room that's picked, and none in front of the others.
        Block Mark(string what, string at) => B("write", what, "bottom", -120, B("sub", 88, B("mul", 16, Var(at))));
        Block[] Marker() => new[] { If(B("not", B("eq", Var("held"), Var("pick"))), Mark(" ", "held"), Set("held", Var("pick"))), Mark(">", "pick") };
        On(st, All(B("start"), Set("room", 0), Set("pick", 1), B("backdrop", "top", "dark"), B("backdrop", "bottom", "dark"),
            Lines("top", 1, 2, "TEST EVERYTHING", "Everything NitroBlocks can do,", "in ten rooms.", "Up, down: pick  A or tap: go in", "Hold SELECT in a room to come", "back here.", "Rooms 6 and 8 need a DSi.", "Room 8: Test.mp3 and Test.bmp", "in the SD card's top folder.", "Room 10: a second DS."),
            Rooms.Select((r, i) => Text("bottom", 3, 3 + i * 2, $"{i + 1}  {r}")).ToArray(), Text("bottom", 1, 1, "PICK A ROOM"), Set("held", 1),
            B("until", B("not", InRoom(0)), new[]
            {
                Marker()[0], Marker()[1],
                If(B("key", "down"), If(B("lt", Var("pick"), Rooms.Length), Change("pick", 1)), B("playsound", "tick"), B("waituntil", B("not", B("key", "down")))),
                If(B("key", "up"), If(B("gt", Var("pick"), 1), Change("pick", -1)), B("playsound", "tick"), B("waituntil", B("not", B("key", "up")))),
                If(B("touchdown"), Set("row", B("math", "floor", B("div", B("sub", 96, B("touchy")), 8))),
                    If(And(B("gt", Var("row"), 2), B("lt", Var("row"), 3 + Rooms.Length * 2)), Set("pick", B("math", "floor", B("div", B("sub", Var("row"), 1), 2))),
                        Marker()[0], Marker()[1], B("waituntil", B("not", B("touchdown"))), Set("room", Var("pick")))),
                If(B("key", "A"), B("waituntil", B("not", B("key", "A"))), Set("room", Var("pick"))),
            }),
            B("playsound", "good"),
            Rooms.Select((_, i) => If(InRoom(i + 1), B("broadcast", $"room {i + 1}"))).ToArray()));
        // Holding Select: everything stops, and the game starts over at the menu.
        On(st, B("start"), Forever(B("waituntil", B("key", "Select")), B("resettimer"), B("waituntil", B("or", B("not", B("key", "Select")), B("gt", B("timer"), 0.8))),
            If(And(B("key", "Select"), B("not", InRoom(0))), B("musicstop"), B("stopsounds"), B("recstop"), B("netstop"), B("restart"))));

        // ================================================================ 1 buttons and touch
        string[] keys = { "up", "down", "left", "right", "A", "B", "X", "Y", "L", "R", "Start", "Select" };
        On(st, All(B("receive", "room 1"), Title("1 BUTTONS AND TOUCH", "", "", "", "", "", "", "", "", "", "", "", "", "", "Draw here with the stylus.", "L and R together: erase."),
            Lines("top", 1, 3, "Press and let go of every", "button. Each one says HELD only", "while you hold it."),
            keys.Select((k, i) => Text("top", i < 6 ? 2 : 17, 9 + i % 6 * 2, k)).ToArray(),
            keys.Select((_, i) => Text("top", i < 6 ? 9 : 24, 9 + i % 6 * 2, "...")).ToArray(),
            B("waituntil", B("gt", Var("working"), 11)), B("playsound", "win"), B("textcolor", "top", "green"), Text("top", 1, 21, "GOOD! All 12 buttons work.")));
        for (int k = 0; k < keys.Length; k++)
        {
            int c = k < 6 ? 9 : 24, r = 9 + k % 6 * 2;
            Key(1, keys[k], Text("top", c, r, "HELD"), B("playsound", "tick"));
            KeyUp(1, keys[k], Text("top", c, r, "ok  "), If(B("eq", Var(keys[k] + " ok"), 0), Set(keys[k] + " ok", 1), Change("working", 1)));
        }
        var pen = Thing(p, "Pen", 1, Costume.From("dot", Box(3, 3, 0xFFD23C)));
        pen.Visible = false;
        On(pen, B("receive", "room 1"), B("setpensize", 2), B("pencolor", "#FFD23C"), Forever(
            IfElse(B("touchdown"), new[] { B("goto", B("touchx"), B("touchy")), B("pendown") }, new[] { B("penup") }),
            If(And(B("key", "L"), B("key", "R")), B("penclear"))));

        // ================================================================ 2 sounds and notes
        Block ShowVolume() => Line("top", 19, "Volume: ", B("round", B("volume")), " %");
        On(st, All(B("receive", "room 2"), Title("2 SOUNDS AND NOTES", "A: one sound", "B: music on and off", "X: loud crash", "Y: eight sounds at once", "L: a scale of notes", "Up, down: volume", "", "", "Tap and slide down here:", "left is low, right is high"),
            Set("music on", 0), Set("note", 60), Lines("top", 1, 4, "Music and X together should", "not crackle."), ShowVolume(),
            Forever(If(B("touchdown"), Set("note", B("round", B("add", 66, B("div", B("touchx"), 7)))), B("note", Var("note"), 0.12), Line("top", 15, "Note ", Var("note")), B("wait", 0.1)))));
        Key(2, "A", B("playsound", "good"));
        Key(2, "B", IfElse(B("eq", Var("music on"), 0), new[] { Set("music on", 1), B("playloop", "music") }, new[] { Set("music on", 0), B("stopsound", "music") }));
        Key(2, "X", B("playsound", "crash"));
        Key(2, "Y", B("repeat", 8, new[] { B("playsound", "chime"), B("wait", 0.07) }));
        Key(2, "L", new[] { 60, 62, 64, 65, 67, 69, 71, 72 }.SelectMany(n => new[] { B("note", n, 0.2), B("wait", 0.2) }).ToArray());
        Key(2, "up", If(B("lt", B("volume"), 95), B("changevolume", 10)), ShowVolume());
        Key(2, "down", If(B("gt", B("volume"), 5), B("changevolume", -10)), ShowVolume());

        // ================================================================ 3 microphone
        On(st, All(B("receive", "room 3"), Title("3 MICROPHONE", "A: record 3 seconds", "B: play it", "X: play it like a squirrel", "Y: play it like a giant", "", "L: teach it sound 1", "R: teach it sound 2", "(make the sound twice each;", "then make it again)"),
            Set("loudest", 0), Set("busy", 0), Set("learned", 0), B("forget"),
            Forever(If(Is("busy", 0),
                Line("top", 4, "Loudness: ", Near(B("loudness"))), If(B("gt", B("loudness"), Var("loudest")), Set("loudest", B("loudness"))), Line("top", 6, "Loudest: ", Near(Var("loudest"))),
                IfElse(B("blowing"), new[] { Line("top", 8, "Blowing: YES") }, new[] { Line("top", 8, "Blowing: no") }),
                Line("top", 10, "Pitch: ", Near(B("pitch")), " Hz"), Line("top", 12, "Piano key: ", Near(B("pitchnote")))), B("wait", 0.1))));
        Key(3, "A", If(Is("busy", 0), Set("busy", 1), Said("RECORDING... say something"), B("recwait", 1, 3), Said("Recorded."), Set("busy", 0)));
        foreach (var (key, speed) in new[] { ("B", 100), ("X", 190), ("Y", 60) })
            Key(3, key, If(Is("busy", 0), Set("busy", 1), Said("Playing"), B("recplaywait", 1, speed), Said("Done"), Set("busy", 0)));
        foreach (var (key, n) in new[] { ("L", 1), ("R", 2) })
            Key(3, key, If(Is("busy", 0), Set("busy", 1), B("repeat", 2, new[] { Said($"Make sound {n} now"), n == 1 ? B("teach", 1) : B("teach", 2), B("playsound", "tick"), B("wait", 0.7) }),
                Said("Learned. Make it again."), Set("learned", 1), Set("busy", 0)));
        for (int i = 1; i <= 2; i++)
            On(st, B("onheard", i), If(And(InRoom(3), Is("learned", 1)), Line("top", 16, "That was sound " + i), Line("top", 18, "Sure: ", Near(B("heardsure")), " %")));
        var bar = Thing(p, "Loud bar", 0, Costume.From("bar", Box(8, 8, 0x40C878)));
        bar.Visible = false;
        On(bar, B("receive", "room 3"), B("show"), Forever(B("goto", B("sub", B("mul", 2.2, B("loudness")), 112), -50)));

        // ================================================================ 4 2D sprites and effects
        On(st, All(B("receive", "room 4"), B("backdrop", "top", "field"), Title("4 2D SPRITES, EFFECTS", "A: fade away and back", "B: turn, big and small", "X: colors swapped", "Y: rainbow spiral (pen)", "L: screen dark and back", "R: big squares and back", "Up: backdrop zoom", "Down: a dashed border", "Left: backdrop scrolls", "Right: 30 bouncing balls", "Start: all effects off"),
            Set("pictures", 0), Forever(B("resettimer"), Set("pictures", 0), B("waituntil", B("gt", B("timer"), 0.99)), Line("top", 3, "Pictures a second: ", B("round", B("div", Var("pictures"), B("timer")))), Line("top", 5, "Balls: ", Var("balls")))));
        On(st, B("receive", "room 4"), Forever(Change("pictures", 1)));
        var star = Thing(p, "Star", 0, Costume.From("star", Star()), Costume.From("face", Racer(0x4C97FF)));
        star.Rotation = 0; star.Visible = false;
        void StarKey(string key, params Block[] then) => On(star, All(B("onkey", key), If(InRoom(4), then)));
        On(star, B("receive", "room 4"), B("goto", 0, -20), B("show"));
        StarKey("A", B("repeat", 20, new[] { B("changeghost", 5) }), B("repeat", 20, new[] { B("changeghost", -5) }), B("setghost", 0));
        StarKey("B", B("repeat", 30, new[] { B("turnright", 6), B("changesize", 5) }), B("repeat", 30, new[] { B("turnright", 6), B("changesize", -5) }), B("point", 90), B("setsize", 100));
        StarKey("X", B("costume", "face"), B("swapcolor", "#4C97FF", "#FF70C0"), B("wait", 1), B("colorsback"), B("costume", "star"));
        StarKey("Y", B("penclear"), B("penup"), B("goto", 0, -20), B("setpensize", 3), B("setpen", "color", 0), B("setpen", "saturation", 100), B("setpen", "brightness", 100), B("pendown"), Set("i", 0),
            B("repeat", 100, new[] { Change("i", 1), B("turnright", 15), B("move", B("div", Var("i"), 5)), B("changepen", "color", 1) }), B("penup"), B("wait", 1), B("penclear"), B("goto", 0, -20), B("point", 90));
        Key(4, "L", B("glideeffect", "brightness", "top", -100, 0.8), B("glideeffect", "brightness", "top", 0, 0.8));
        Key(4, "R", B("glideeffect", "pixelate", "top", 100, 0.8), B("glideeffect", "pixelate", "top", 0, 0.8));
        Key(4, "up", B("glideeffect", "backdrop zoom", "top", 300, 0.8), B("glideeffect", "backdrop zoom", "top", 100, 0.8));
        Key(4, "down", B("border", "top", 8, "dashed", "#FF0000", "#FFFFFF"), B("wait", 1), B("border", "top", 0, "solid", "#FF0000", "#FFFFFF"));
        Key(4, "left", B("repeat", 120, new[] { B("changeeffect", "backdrop scroll", "top", 1) }));
        Key(4, "Start", B("cleareffects"));
        var ball = Thing(p, "Ball", 0, Costume.From("red", Racer(0xFF5A4E)), Costume.From("blue", Racer(0x4C97FF)), Costume.From("green", Racer(0x4FCB7B)));
        ball.Visible = false; ball.Rotation = 0;
        On(ball, All(B("onkey", "right"), If(And(InRoom(4), B("lt", Var("balls"), 30)), B("repeat", 30, new[] { B("gotoplace", "random position"), B("point", B("random", -180, 180)), B("nextcostume"), B("clone", "myself"), Change("balls", 1) }))));
        On(ball, B("onclone"), B("show"), Forever(B("move", 3), B("turnright", 3), B("bounce")));

        // ================================================================ 5 3D, bones and gravity
        string[] models = { "robot", "cube", "ball", "house", "tree", "coin", "flag", "ramp" };
        On(st, All(B("receive", "room 5"), B("backdrop", "top", "night"), Title("5 3D, BONES, GRAVITY", "D-pad, L, R: turn the model", "A: another model", "B: the person waves", "X: fog on and off", "Y: the person walks or stops", "Start: drop a ball (gravity)", "", "Red cube nods (X), green", "spins (Y), blue leans (Z)."),
            Set("foggy", 0), Set("walking", 0), Forever(Line("bottom", 21, "Polygons: ", B("polys3")), B("wait", 0.2))));
        Key(5, "X", IfElse(B("eq", Var("foggy"), 0), new[] { Set("foggy", 1), B("fog3", "near", "light blue") }, new[] { Set("foggy", 0), B("fog3", "no", "white") }));
        var main = Thing(p, "Model", 0, Costume.From("crate", Crate()));
        main.Visible = false;
        Block Turn(string op, string less, string more) => IfElse(B("key", more), new[] { B(op, 4) }, new[] { If(B("key", less), B(op, -4)) });
        On(main, All(B("receive", "room 5"), Set("model", 0), B("tomodel", models[0]), B("goto3", -25, 22, 0), B("setrot3", 0, 160, 0), B("camgo", 0, 45, -110), B("camaim", 0, 24, 0), B("show"),
            Forever(Turn("tilt3", "down", "up"), Turn("spin3", "left", "right"), Turn("roll3", "L", "R"))));
        On(main, All(B("onkey", "A"), If(InRoom(5), All(Set("model", B("mod", B("add", Var("model"), 1), models.Length)), models.Select((m, i) => If(B("eq", Var("model"), i), B("tomodel", m))).ToArray()))));
        foreach (var (name, x, color, op) in new[] { ("X", -45, "red", "tilt3"), ("Y", 0, "green", "spin3"), ("Z", 45, "blue", "roll3") })
        {
            var t = Thing(p, "Turns " + name, 0, Costume.From("crate", Crate()));
            t.Visible = false;
            On(t, B("receive", "room 5"), B("tomodel", "cube"), B("setsize", 50), B("color3", color), B("goto3", x, 66, 30), B("show"), Forever(B(op, 3)));
        }
        var ground = Thing(p, "Ground", 0, Costume.From("grass", Grass()));
        ground.Visible = false;
        On(ground, B("receive", "room 5"), B("tomodel", "ground"), B("goto3", 0, 0, 0), B("skin3", "grass"), B("tiles3", 12), B("solid", "on"), B("show"));
        var person = Thing(p, "Person", 0, Costume.From("crate", Crate()));
        person.Visible = false;
        On(person, B("receive", "room 5"), B("tomodel", "person"), B("goto3", 35, 25, 0), B("standon", 0), B("setrot3", 0, 180, 0), B("show"));
        On(person, All(B("onkey", "B"), If(InRoom(5), B("playanimwait", "wave"), If(Is("walking", 1), B("playanim", "walk")))));
        On(person, All(B("onkey", "Y"), If(InRoom(5), IfElse(Is("walking", 0), new[] { Set("walking", 1), B("playanim", "walk") }, new[] { Set("walking", 0), B("stopanim") }))));
        var drop = Thing(p, "Dropper", 0, Costume.From("crate", Crate()));
        drop.Visible = false;
        On(drop, B("receive", "room 5"), B("tomodel", "ball"), B("setsize", 40), B("color3", "yellow"));
        On(drop, All(B("onkey", "Start"), If(InRoom(5), B("goto3", B("random", -40, 40), 120, B("random", 0, 40)), B("clone", "myself"))));
        On(drop, B("onclone"), B("show"), B("gravity", "on"), B("wait", 6), B("deleteclone"));

        // ================================================================ 6 sections and model loading
        Block[] LoadSection(string level, string backdrop, string sound) => All(B("resettimer"), Said("Loading " + level + "..."), B("secloadwait", level),
            IfElse(B("secin", level), All(Set("ms", Near(B("mul", B("timer"), 1000))), Said(Join(level, " loaded in ", Var("ms"), " ms")), B("backdrop", "top", backdrop), B("playsound", sound)),
                new[] { Said("Not found on the memory card!") }));
        Block[] LoadModel(Block load) => All(B("resettimer"), Said("Loading the planet..."), load,
            IfElse(B("worked"), All(B("waituntil", B("or", B("ramin", "big planet"), B("gt", B("timer"), 10))), Set("ms", Near(B("mul", B("timer"), 1000))),
                    IfElse(B("ramin", "big planet"), new[] { Said(Join("Planet loaded in ", Var("ms"), " ms")) }, new[] { Said("It didn't come in.") })),
                new[] { Said("Not found on the memory card!") }));
        On(st, All(B("receive", "room 6"), B("backdrop", "top", "dark"), Title("6 SECTIONS, MODEL LOADING", "Sections stay on the SD card", "until they're loaded:", "A: Level 1 (sky, low beep)", "B: Level 2 (meadow, high beep)", "X: unload both", "", "The planet is loaded while", "the game goes on:", "Y: the whole planet", "L: a small one (5 KB at most)", "R: take it out"),
            Forever(Line("top", 3, "Level 1: ", Near(B("secpct", "Level 1")), " %   Level 2: ", Near(B("secpct", "Level 2")), " %"),
                Line("top", 5, "Planet: ", B("polys3"), " polygons"), Line("top", 7, "Free for models: ", B("ramleft"), " KB"), B("wait", 0.1))));
        Key(6, "A", LoadSection("Level 1", "sky", "low"));
        Key(6, "B", LoadSection("Level 2", "meadow", "high"));
        Key(6, "X", B("secfree", "Level 1"), B("secfree", "Level 2"), B("backdrop", "top", "dark"), Said("Both unloaded."));
        Key(6, "Y", LoadModel(B("ramload", "big planet")));
        Key(6, "L", LoadModel(B("ramloadsize", "big planet", 5, "KB")));
        Key(6, "R", B("ramfree", "big planet"), Said("Taken out."));
        var planet = Thing(p, "Planet", 0, Costume.From("dot", Target()));
        planet.Visible = false;
        On(planet, B("receive", "room 6"), B("tomodel", "big planet"), B("camgo", 0, 60, -150), B("goto3", 0, 10, 50), B("show"), Forever(B("turnright", 1)));

        // ================================================================ 7 memory card
        const string Dir = "/NitroBlocks test/";
        int row = 3;
        Block[] Step(string name, Block[] work, Block good)
        {
            int at = row; row += 2;
            return All(Text("top", 1, at, name), work, IfElse(good, new[] { Text("top", 26, at, "ok") }, new[] { Text("top", 26, at, "BAD"), Change("bad", 1) }), B("wait", 0.1));
        }
        On(st, All(B("receive", "room 7"), Title("7 MEMORY CARD"), Set("bad", 0),
            Set("starts", B("add", B("kept", "starts"), 1)), B("keep", Var("starts"), "starts"),
            Text("bottom", 1, 3, Join("Room 7 opened ", Var("starts"), " times so far.")),
            Lines("bottom", 1, 6, "The number must go up by 1", "every time, also after turning", "the console off.", "", "On your PC the card has a new", "folder \"NitroBlocks test\"", "with One.txt in it."),
            IfElse(B("not", B("cardhere")), new[] { Said("No memory card was found."), B("playsound", "crash") }, All(
                Step("Folder", All(B("makefolder", Dir), B("openfolder", Dir)), B("contains", B("foldername"), "NitroBlocks test")),
                Step("Write a file", All(B("newtext"), B("addline", "first line"), B("addline", Join("gold: ", 25)), B("savetext", "One.txt")), And(B("worked"), B("fileexists", "One.txt"))),
                Step("Read it again", All(B("newtext"), B("opentext", "One.txt", 0)), And(B("contains", B("readline", 2), "gold: 25"), B("eq", B("textlines"), 2))),
                Step("Copy, rename", All(B("deletefile", "Two.txt"), B("copyfile", "One.txt", "Three.txt"), B("renamefile", "Three.txt", "Two.txt")), And(B("fileexists", "Two.txt"), B("not", B("fileexists", "Three.txt")))),
                Step("100 lines", All(B("deletefile", "Long.txt"), Set("i", 0), B("repeat", 100, new[] { Change("i", 1), B("addtofile", Join("line ", Var("i")), "Long.txt") }), B("opentext", "Long.txt", 0)), And(B("eq", B("textlines"), 100), B("contains", B("readline", 100), "line 100"))),
                Step("Delete", All(B("deletefile", "Two.txt"), B("deletefile", "Long.txt")), B("not", B("or", B("fileexists", "Two.txt"), B("fileexists", "Long.txt")))),
                Step("Save the game", All(Set("gold", 77), B("listclear", "numbers"), B("listadd", 12, "numbers"), B("savegame", 1), Set("gold", 0), B("listclear", "numbers"), B("loadgame", 1)), And(B("eq", Var("gold"), 77), B("eq", B("listget", 1, "numbers"), 12))),
                new[] { IfElse(B("eq", Var("bad"), 0), new[] { B("playsound", "win"), B("textcolor", "top", "green"), Said("GOOD! The memory card works.") }, new[] { B("playsound", "crash"), B("textcolor", "top", "orange"), Said(Join(Var("bad"), " steps went wrong.")) }) }))));

        // ================================================================ 8 music and pictures
        On(st, All(B("receive", "room 8"), Title("8 MUSIC AND PICTURES", "Needs a DSi. In the SD card's", "top folder: Test.mp3, and", "Test.png, Test.jpg or Test.bmp.", "A: play the music", "B: pause, go on", "X: stop it", "Y: show its album cover", "L: show the Test picture", "R: this help again", "(Pictures: bottom screen. Big", "photos are faster with B first.)"),
            Set("loading", 0), Forever(Line("top", 19, "Time ", Near(B("musictime")), " of ", Near(B("musiclength")), " secs"),
                IfElse(B("musicplaying"), new[] { Line("top", 20, "Playing: yes") }, new[] { Line("top", 20, "Playing: no") }), B("wait", 0.1))));
        Key(8, "A", If(Is("loading", 0), Set("loading", 1), B("pichide", "bottom"), B("cleartext", "top"), Text("top", 1, 1, "8 MUSIC AND PICTURES"), Text("top", 1, 23, "Hold SELECT: back to the menu"),
            Said("Getting the music ready..."), B("broadcast", "music bar"), B("musicplay", TestMusic), Set("loading", 0),
            // The cover first, with the music paused: then it has the whole DSi (a song takes most of it while it plays).
            IfElse(B("worked"), All(B("musicpause"), Line("top", 3, "Name: ", B("musicinfo", "name")), Line("top", 5, "Artist: ", B("musicinfo", "artist")), Line("top", 7, "Album: ", B("musicinfo", "album")),
                    Said("Getting the album cover..."), B("musicshowart", "bottom"), Set("cover", B("worked")), B("musicresume"),
                    IfElse(Is("cover", 1), new[] { Said("The music plays.") }, new[] { Said("The music plays. It has no cover.") })),
                new[] { Said("No Test.mp3, or not a DSi.") })));
        // The loading bar: 20 boxes, a # for every 5 %.
        On(st, B("receive", "music bar"), B("until", Is("loading", 0), new[]
        {
            Line("top", 17, "[--------------------] ", Near(B("musicloaded")), " %"),
            Set("barlen", B("math", "floor", B("div", B("musicloaded"), 5))), Set("bari", 0),
            B("repeat", Var("barlen"), new[] { B("write", "#", "top", B("add", -128 + 2 * 8, B("mul", 8, Var("bari"))), 96 - 17 * 8), Change("bari", 1) }),
            B("wait", 0),
        }), Line("top", 17, ""));
        Key(8, "B", IfElse(B("musicplaying"), new[] { B("musicpause"), Said("Paused.") }, new[] { B("musicresume"), Said("Goes on.") }));
        Key(8, "X", B("musicstop"), Said("Stopped."));
        Key(8, "Y", Said("Making the picture..."), B("cleartext", "bottom"), B("musicshowart", "bottom"),
            IfElse(B("worked"), new[] { Said("That's the album cover.") }, new[] { IfElse(B("gt", B("musiclength"), 0), new[] { Said("It has no cover picture.") }, new[] { Said("Press A for the music first.") }) }));
        // Pictures go on the bottom screen: in this game the top one shows the 3D, which hides them.
        // Whichever of the three is there.
        Key(8, "L", Said("Opening the picture..."), B("cleartext", "bottom"), B("picshow", "/Test.png", "bottom"),
            IfElse(B("worked"), new[] { Said("That's Test.png.") }, new[] { B("picshow", "/Test.jpg", "bottom"),
                IfElse(B("worked"), new[] { Said("That's Test.jpg.") }, new[] { B("picshow", "/Test.bmp", "bottom"),
                    IfElse(B("worked"), new[] { Said("That's Test.bmp.") }, new[] { Said("No Test.png/jpg/bmp, or no DSi.") }) }) }));
        Key(8, "R", B("pichide", "bottom"), B("broadcast", "room 8"));

        // ================================================================ 9 this console
        On(st, All(B("receive", "room 9"), Title("9 THIS CONSOLE"), Set("closed", 0), Forever(All(
            Line("top", 3, "Owner: ", B("infotext", "owner's name")),
            Line("top", 5, B("infotext", "owner's message")),
            Line("top", 7, "Birthday: ", B("infotext", "birthday")),
            Line("top", 9, "Color: ", B("infotext", "favorite color")),
            Line("top", 11, "Language: ", B("infotext", "language")),
            Line("top", 13, "Console: ", B("infotext", "kind of console")),
            Line("top", 15, B("infotext", "wireless address")),
            Line("bottom", 1, "Battery: ", B("infonumber", "battery %"), " %"),
            Line("bottom", 3, "Volume: ", B("infonumber", "volume %"), " %"),
            IfElse(B("charging"), new[] { Line("bottom", 5, "Charger: plugged in") }, new[] { Line("bottom", 5, "Charger: not plugged in") }),
            Line("bottom", 8, B("datetext", "weekday")),
            Line("bottom", 10, B("datetext", "date (December 31, 2026)")),
            Line("bottom", 12, B("datetext", "time with seconds")),
            Line("bottom", 15, "Free for models: ", B("ramleft"), " KB"),
            Line("bottom", 18, "Closed and opened: ", Var("closed"), " times"),
            If(B("lidclosed"), B("waituntil", B("not", B("lidclosed"))), Change("closed", 1)),
            B("wait", 0.1)))));

        // ================================================================ 10 two consoles
        On(st, B("start"), Set("other", 0), Forever(If(InRoom(10),
            IfElse(And(B("nethere", 1), B("not", B("eq", B("netme"), 1))), new[] { Set("other", 1) },
                new[] { IfElse(And(B("nethere", 2), B("not", B("eq", B("netme"), 2))), new[] { Set("other", 2) }, new[] { Set("other", 0) }) })), B("wait", 0)));
        On(st, All(B("receive", "room 10"), Title("10 TWO CONSOLES", "Open room 10 on both DSis.", "", "Press A, B, X or Y, and move", "the stylus. The other DSi", "should show it right away.", "", "Yellow: you  Blue: the other"),
            Set("sent", 0), Set("answers", 0), Set("ms", 0), Set("slowest", 0), Set("waiting", 0), Set("lost times", 0), B("netstart", 2), Forever(
            Line("top", 3, "I am number ", B("netme")),
            IfElse(Alone(), new[] { Line("top", 5, "Looking for the other DSi...") }, new[] { Line("top", 5, "Connected with: ", B("netname", Var("other"))) }),
            Line("top", 8, "Messages sent: ", Var("sent")), Line("top", 10, "Answers back: ", Var("answers")),
            Line("top", 12, "There and back: ", B("round", Var("ms")), " ms"), Line("top", 14, "Slowest: ", B("round", Var("slowest")), " ms"),
            Line("top", 16, "Connection lost: ", Var("lost times"), " times"), B("wait", 0.1))));
        On(st, B("receive", "room 10"), Forever(
            IfElse(Alone(), new[] { If(B("eq", Var("waiting"), 1), Set("waiting", 0), Change("sent", -1)) }, new[]
            {
                If(B("eq", Var("waiting"), 0), Set("waiting", 1), Change("sent", 1), B("resettimer"), B("nettellnum", "ping", Var("sent"))),
                B("waituntil", B("or", B("eq", Var("waiting"), 0), Alone())),
            }), B("wait", 0.25)));
        On(st, B("receive", "ping"), If(FromOther(), B("nettellnum", "pong", B("netval"))));
        On(st, B("receive", "pong"), If(And(FromOther(), B("eq", B("netval"), Var("sent"))),
            Set("ms", B("mul", B("timer"), 1000)), If(B("gt", Var("ms"), Var("slowest")), Set("slowest", Var("ms"))), Change("answers", 1), Set("waiting", 0)));
        On(st, B("netevent", "joins"), If(InRoom(10), B("playsound", "good")));
        On(st, B("netevent", "leaves"), If(InRoom(10), B("playsound", "crash"), Change("lost times", 1)));
        int pressed = 0;
        foreach (var k in new[] { "A", "B", "X", "Y" }) Key(10, k, B("nettellnum", "pressed", ++pressed));
        On(st, B("receive", "pressed"), If(FromOther(), B("playsound", "tick"), Line("top", 19, "The other pressed ", B("letter", B("netval"), "ABXY"), "!"), B("wait", 1), Line("top", 19, "")));
        var mine = Thing(p, "Mine", 1, Costume.From("mine", Racer(0xFFD23C)));
        mine.Visible = false;
        On(mine, B("receive", "room 10"), B("goto", 0, -60), B("show"), B("netshare"), B("waituntil", B("gt", B("netme"), 0)), B("goto", B("sub", B("mul", B("netme"), 80), 120), -60), Forever(If(B("touchdown"), B("goto", B("touchx"), B("touchy")))));
        var their = Thing(p, "Theirs", 1, Costume.From("theirs", Racer(0x4C97FF)));
        their.Visible = false;
        On(their, B("receive", "room 10"), Forever(B("netcopy", "Mine", Var("other"))));
        return p;
    }
}

static partial class SelfTestGame
{
    /// <summary>The Test Everything game: it builds without warnings, starts at the menu, and every room opens and goes back to the menu.</summary>
    public static void EverythingGame(Action<string, bool> Check)
    {
        var p = TestGames.Everything().First(g => g.Game.Title.StartsWith("20 ")).Game;
        p.AddBuiltInModels();
        var built = GameBuilder.Build(p.Respace());
        Check($"test everything: it builds ({built.Rom.Length / 1024} KB, {built.MemoryBytes / 1024} KB in memory, warnings: {string.Join(" ", built.Warnings)})", built.Warnings.Count == 0);
        var m = new NdsMachine { Card = new CardFolder(null, built.Rom).Card, DsiMode = true, DsiChipReady = true, Argv = "sd:/" + CardFolder.GamePath };
        m.Boot(built.Rom);
        int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
        void Go(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
        void Press(int bit, int after = 10) { m.Buttons = 1 << bit; Go(5); m.Buttons = 0; Go(after); }
        Go(150);
        Shot(m, "everything-00 menu");
        int vblAtMenu = V("pick");
        var opened = new List<string>();
        for (int room = 1; room <= 10; room++)
        {
            for (int i = 1; i < room; i++) Press(7);
            Press(0, 100);
            int was = V("room");
            Shot(m, $"everything-{room:00} room");
            if (room == 5)
            {
                if (Environment.GetEnvironmentVariable("NB_ANIMPICS") != null)
                {
                    Press(1, 0); for (int f = 0; f < 64; f += 4) { Shot(m, $"anim-wave-{f:00}"); Go(4); } Go(30);
                    Press(11, 0); for (int f = 0; f < 36; f += 3) { Shot(m, $"anim-walk-{f:00}"); Go(3); } Press(11, 30);
                }
                Press(11, 60); Press(1, 20); Press(3, 60); Shot(m, "everything-05b walking, waving, ball");
            }
            if (room == 4) { Press(4, 60); Shot(m, "everything-04b balls"); }
            m.Buttons = 1 << 2; Go(70); m.Buttons = 0; Go(40);
            opened.Add($"{room}:{was}->{V("room")}");
        }
        Check($"test everything: every room opens with A and holding Select goes back to the menu ({string.Join(" ", opened)})", opened.Select((o, i) => o == $"{i + 1}:{i + 1}->0").All(x => x));

        // Room 8 with a Test.png on the card (and no Test.jpg or Test.bmp): L shows it.
        string dir = Path.Combine(Path.GetTempPath(), "nbevery" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "Test.png"), GameProject.ToPng(SampleGames.Field()));
            var card = new MemoryCard(64L << 20);
            FatDisk.Format(card, true).Fill(dir);
            m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
            m.Boot(built.Rom);
            Go(150);
            for (int i = 1; i < 8; i++) Press(7);
            Press(0, 100);
            int before; lock (m.Screens) before = m.Screens.Skip(256 * 192).Take(256 * 192).Distinct().Count();
            Press(9, 0);
            int f = 0, colors = 0;
            while (f < 900) { Go(10); f += 10; lock (m.Screens) colors = m.Screens.Skip(256 * 192).Take(256 * 192).Distinct().Count(); if (colors > 10) break; }
            Go(30);
            Shot(m, "everything-08b Test.png");
            lock (m.Screens) colors = m.Screens.Skip(256 * 192).Take(256 * 192).Distinct().Count();
            Check($"test everything: room 8 shows Test.png with L on the bottom screen ({before} colors there before, {colors} after {f} pictures)", V("room") == 8 && colors > 10 && !m.Crashed(out _));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Room 8 like a person: A (the music), then L (the picture), with the files of dir on the card. Says every second what goes on.</summary>
    public static void Room8Probe(Action<string, bool> Check, string dir, int seconds)
    {
        var built = GameBuilder.Build(TestGames.Everything1().Respace());
        var card = new MemoryCard(256L << 20);
        FatDisk.Format(card, true).Fill(dir);
        var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
        if (int.TryParse(Environment.GetEnvironmentVariable("NB_EIGHTHS"), out int e8)) m.Arm9Eighths = e8;
        m.Boot(built.Rom);
        int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
        int Raw(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000));
        void Go(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
        void Press(int bit, int after = 10) { m.Buttons = 1 << bit; Go(5); m.Buttons = 0; Go(after); }
        string Has(string v)
        {
            var at = built.Symbols!.Data9.FirstOrDefault(x => x.Value == v).Key;
            return at != 0 ? ((int)NdsMachine.R32(m.MainRam, (int)(at - 0x02000000))).ToString() : "-";
        }
        void Log(string what) => Check($"room8 {what}: loading {V("loading")} mstate {Has("mstate")} mwrite {Has("mwrite")} mout {Has("mout")} mlate {Has("mlate")} mpicbytes {Has("mpicbytes")} jbusy {Has("jbusy")} jcover {Has("jcover")} crashed {m.Crashed(out _)}", true);
        Go(150);
        for (int i = 1; i < 8; i++) Press(7);
        Press(0, 30);
        Log("room 8 open");
        Press(0, 0);
        for (int s = 1; s <= seconds; s++)
        {
            Profiler? prof = s == 20 && Environment.GetEnvironmentVariable("NB_PROF8") != null ? new Profiler(m.Arm9, built.Symbols!.Functions9) : null;
            if (prof != null) { m.Arm9.Bus = prof; prof.On = true; }
            Go(60);
            if (prof != null)
            {
                prof.On = false;
                Check("room8 PROFILE 1 s while loading: " + string.Join(" | ", prof.Per.OrderByDescending(k => prof.Cycles(k.Key)).Take(16).Select(k => $"{k.Key} {prof.Cycles(k.Key) / 67000} ms ({k.Value.Ins / 1000}k ins)")), true);
            }
            Log($"A + {s} s"); if (s % 5 == 0) Shot(m, $"room8-A-{s:00}");
        }
        Press(9, 0);
        for (int s = 1; s <= seconds; s++) { Go(60); Log($"L + {s} s"); if (s % 5 == 0) Shot(m, $"room8-L-{s:00}"); }
    }
}
