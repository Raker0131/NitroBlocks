using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for playing together: several emulated DSes that only know each other through their wireless chips.</summary>
static partial class SelfTestGame
{
    /// <summary>A few DSes near each other, running picture by picture.</summary>
    sealed class Room
    {
        public readonly WirelessAir Air = new();
        public readonly List<NdsMachine> All = new();
        public BuildResult Built;
        readonly Dictionary<NdsMachine, LiveGame> _runs = new();

        public Room(GameProject p) => Built = GameBuilder.Build(p);

        public NdsMachine Add(int id, Action<NdsMachine>? how = null, bool join = true)
        {
            var m = new NdsMachine { PlayerId = id, Nickname = "DS " + (char)('A' + id), AudioEnabled = false };
            how?.Invoke(m);
            m.Boot(Built.Rom);
            if (join) Air.Join(m);
            All.Add(m);
            _runs[m] = Built.Symbols!.Live!;
            return m;
        }

        public void Remove(NdsMachine m) { Air.Leave(m); All.Remove(m); }

        public Room Go(int frames) { for (int f = 0; f < frames; f++) foreach (var m in All) m.RunFrame(); return this; }

        public double Var(NdsMachine m, string name)
        {
            var g = _runs[m];
            return Peek(m, g.Map.Variables[g.Variables[g.Project.Variables.FindIndex(v => v.Name == name)]].Address) / 4096.0;
        }
        public string Vars(string name) => string.Join(" ", All.Select(m => Var(m, name)));
        public int Global(NdsMachine m, string name, int at = 0) => Peek(m, _runs[m].Var(name) + (uint)at * 4);
        /// <summary>A word of a sprite (the original, not a clone).</summary>
        public double Of(NdsMachine m, int sprite, int word) => Peek(m, (uint)Peek(m, _runs[m].Var("orig") + (uint)sprite * 4) + (uint)word * 4) / 4096.0;
        static int Peek(NdsMachine m, uint a) => (int)NdsMachine.R32(m.MainRam, (int)(a & 0x3FFFFC));

        /// <summary>Puts changed blocks into every DS, like the Run panel does.</summary>
        public bool Change(GameProject p)
        {
            var built = GameBuilder.Build(p);
            var now = built.Symbols!.Live!;
            for (int i = 0; i < All.Count; i++)
            {
                var m = All[i];
                if (LiveSwap.Prepare(built.Rom, now) is not { } ready) return false;
                var old = _runs[m];
                for (int k = 0; !LiveSwap.Resting(m, old); k++) { if (k > 100) return false; LiveSwap.Hold(m, old); m.RunFrame(); }
                LiveSwap.Move(m, old, ready, now);
                _runs.Remove(m);
                _runs[ready] = now;
                All[i] = ready;
            }
            Built = built;
            return true;
        }
    }

    static GameProject NetGame(int most = 8)
    {
        var p = Starter();
        foreach (var v in new[] { "me", "count", "joins", "leaves", "who", "sum", "got", "from", "shared", "told", "last", "wrong", "lead" }) p.Variables.Add(new Variable { Name = v });
        p.Messages = new() { "hit", "go", "hello" };
        var s = p.Sprites[1];
        s.Scripts.Add(Script(0, 0, B("start"), B("netstart", most), B("netshare"), B("forever", new[]
        {
            B("setvar", "me", B("netme")), B("setvar", "count", B("netcount")),
            B("setvar", "lead", B("add", B("netlead"), 0)),
            B("setvar", "shared", B("add", B("netget", "3", 1), B("netget", "3", 2))),
            B("netset", "3", B("mul", B("netme"), 11)),
        })));
        s.Scripts.Add(Script(0, 0, B("netevent", "joins"), B("changevar", "joins", 1), B("setvar", "who", B("netfrom"))));
        s.Scripts.Add(Script(0, 0, B("netevent", "leaves"), B("changevar", "leaves", 1), B("setvar", "who", B("netfrom"))));
        s.Scripts.Add(Script(0, 0, B("receive", "hit"), B("changevar", "got", 1), B("changevar", "sum", B("netval")), B("setvar", "from", B("netfrom"))));
        s.Scripts.Add(Script(0, 0, B("receive", "hello"), B("changevar", "told", 1),
            // numbers from one DS have to come in the order they were sent
            B("if", B("not", B("eq", B("netval"), B("add", Var("last"), 1))), new[] { B("changevar", "wrong", 1) }), B("setvar", "last", B("netval"))));
        return p;
    }

    public static void Net(Action<string, bool> Check)
    {
        Finding(Check);
        Telling(Check);
        Copying(Check);
        NetLive(Check);
        Consoles(Check);
        Race(Check);
        Windows(Check);
    }

    /// <summary>The example game, played by three DSes that walk to the star.</summary>
    static void Race(Action<string, bool> Check)
    {
        var r = new Room(StarRace());
        for (int i = 0; i < 3; i++) r.Add(i);
        double most = 0;
        bool won = false, agree = true;
        int stars = 0; double place = -1;
        for (int f = 0; f < 60 * 120 && !won; f++)
        {
            foreach (var m in r.All)
            {
                double dx = r.Of(m, 3, 2) - r.Of(m, 1, 2), dy = r.Of(m, 3, 3) - r.Of(m, 1, 3);
                int keys = 0;
                if (r.Of(m, 3, 7) != 0)
                {
                    if (dx > 2) keys |= 1 << NdsMachine.KeyRight; else if (dx < -2) keys |= 1 << NdsMachine.KeyLeft;
                    if (dy > 2) keys |= 1 << NdsMachine.KeyUp; else if (dy < -2) keys |= 1 << NdsMachine.KeyDown;
                }
                m.Buttons = keys;
            }
            r.Go(1);
            if (r.Var(r.All[0], "place") is var now && now != place) { place = now; stars++; }
            most = Math.Max(most, r.All.Max(m => r.Var(m, "points")));
            won = r.All.All(m => r.Var(m, "game over") == 1);
            // everybody sees the others' points
            if (f % 60 == 0 && f > 400) foreach (var m in r.All) foreach (var o in r.All) if (Math.Abs(r.Global(m, "netst") == 3 && o != m ? Shared(r, m, (int)r.Global(o, "netno")) - r.Var(o, "points") : 0) > 1) agree = false;
            if (f == 700) { Save(r.All[0], "race_a"); Save(r.All[1], "race_b"); }
        }
        Check($"Star Race: three players, somebody gets 10 stars and everybody hears it (most {most}, {stars} stars, {r.Vars("points")}; {r.Built.Warnings.Count} warnings)", won && most == 10 && stars >= 8 && r.Built.Warnings.Count == 0);
        Check("Star Race: everybody knows everybody's points", agree);
        foreach (var m in r.All) m.Buttons = 0;
        // Everybody goes back to 0. After that, a new star can land right on somebody standing still, and that counts.
        bool over = false, lucky = true;
        for (int f = 0; f < 60 * 5; f++)
        {
            var before = r.All.Select(m => r.Var(m, "points")).ToArray();
            var near = r.All.Select(m => Math.Abs(r.Of(m, 3, 2) - r.Of(m, 1, 2)) < 40 && Math.Abs(r.Of(m, 3, 3) - r.Of(m, 1, 3)) < 40).ToArray();
            r.Go(1);
            over |= r.Vars("points") == "0 0 0" && r.Vars("game over") == "0 0 0";
            for (int i = 0; i < 3; i++) if (over && r.Var(r.All[i], "points") > before[i] && !near[i]) lucky = false;
        }
        Check($"Star Race: then it starts over ({r.Vars("points")}{(lucky ? "" : ", a point without a star")})", over && lucky && r.Of(r.All[0], 3, 7) != 0 && !r.All[0].Crashed(out _));
    }

    static double Shared(Room r, NdsMachine m, int player) => r.Global(m, "pkt", player * 80 + 30) / 4096.0;
    static void Save(NdsMachine m, string name) { if (Environment.GetEnvironmentVariable("NB_SHOTS") is { Length: > 0 } at) SelfTestEmu.SaveScreens(m, System.IO.Path.Combine(at, name + ".png")); }

    /// <summary>The windows for other players.</summary>
    static void Windows(Action<string, bool> Check)
    {
        var win = new MainWindow { ShowActivated = false };
        try
        {
            win.Show();
            win.BlockGame.Load(NetGame(), null);
            var w = win.AddPlayer();
            var emu = win.Emulator;
            Check("players: adding one starts the game", w != null && emu.HasGame && w.View.HasGame && w.Number == 2 && win.Players.Count == 1);
            int State(EmulatorView v) => (int)v.Machine!.Peek(v.Symbols!.Live!.Var("netst"), 4);
            double Number(EmulatorView v, string name) { var g = v.Symbols!.Live!; return (int)v.Machine!.Peek(g.Map.Variables[g.Variables[g.Project.Variables.FindIndex(x => x.Name == name)]].Address, 4) / 4096.0; }
            Check("players: the two windows find each other", Until(() => Number(emu, "count") == 2 && Number(w!.View, "count") == 2, 15000));
            var third = win.AddPlayer(); win.AddPlayer();
            Check("players: four at most", win.AddPlayer() == null && win.Players.Count == 3 && Until(() => Number(emu, "count") == 4, 15000));
            emu.Pause();
            Check("players: pausing pauses everybody", win.Players.All(x => !x.View.IsRunning));
            emu.Resume();
            Check("players: and they go on together", win.Players.All(x => x.View.IsRunning));
            w!.SecondKey(System.Windows.Input.Key.J, true);
            Check("players: player 2's own keys", Until(() => (w.View.Machine!.Buttons & 1 << NdsMachine.KeyLeft) != 0) && !w.SecondKey(System.Windows.Input.Key.G, true));
            w.SecondKey(System.Windows.Input.Key.J, false);
            // Changed blocks go everywhere.
            var tab = win.BlockGame;
            tab.Edit(() => tab.Project.Sprites[1].Scripts.Add(Script(0, 400, B("start"), B("setvar", "told", 77))));
            Check("players: changed blocks reach every DS", Until(() => Number(emu, "told") == 77 && win.Players.All(x => Number(x.View, "told") == 77), 20000));
            Check($"players: and they're still together ({Number(emu, "count")})", Number(emu, "count") == 4 && win.Players.All(x => State(x.View) == 3) && Number(emu, "leaves") == 0);
            third!.Close();
            Check("players: closing a window is like turning that DS off", Until(() => Number(emu, "count") == 3, 15000) && win.Players.Count == 2);
            emu.Stop();
            Check("players: stopping stops everybody", win.Players.All(x => !x.View.HasGame));
            win.RunGame();
            Check("players: running again starts everybody", win.Players.All(x => x.View.HasGame) && Until(() => Number(emu, "count") == 3, 15000));
            win.BlockGame.Load(FirstGame(), null);
        }
        finally { win.Emulator.Stop(); win.Close(); }
        Check("players: their windows close with the main one", win.Players.Count == 0);
    }

    static void Finding(Action<string, bool> Check)
    {
        var r = new Room(NetGame());
        var a = r.Add(0);
        r.Go(240);
        Check($"together: alone you're player 1 ({r.Vars("me")}, {r.Vars("count")})", r.Var(a, "me") == 1 && r.Var(a, "count") == 1 && r.Var(a, "lead") == 1 && r.Built.Warnings.Count == 0);
        var b = r.Add(1);
        r.Go(260);
        Check($"together: a second DS joins ({r.Vars("me")}, {r.Vars("count")}, joins {r.Vars("joins")}, who {r.Vars("who")})", r.Vars("me") == "1 2" && r.Vars("count") == "2 2" && r.Vars("joins") == "1 1" && r.Vars("who") == "2 1" && r.Vars("lead") == "1 0");
        Check($"together: shared numbers ({r.Vars("shared")})", r.Vars("shared") == "33 33");
        Check($"together: packets go both ways ({a.Wifi.PacketsIn}/{a.Wifi.PacketsOut}, {b.Wifi.PacketsIn}/{b.Wifi.PacketsOut}, {a.Wifi.PacketsDropped} dropped)", a.Wifi.PacketsIn > 70 && b.Wifi.PacketsIn > 70 && a.Wifi.PacketsDropped == 0);
        r.Remove(a);
        r.Go(240);
        Check($"together: player 1 is gone ({r.Vars("count")}, {r.Vars("leaves")}, who {r.Vars("who")})", r.Var(b, "count") == 1 && r.Var(b, "leaves") == 1 && r.Var(b, "who") == 1 && r.Var(b, "me") == 2 && r.Var(b, "lead") == 1);
        r.Air.Join(a); r.All.Insert(0, a);
        r.Go(120);
        Check($"together: back in reach ({r.Vars("me")}, {r.Vars("count")})", r.Vars("me") == "1 2" && r.Vars("count") == "2 2");

        // Everybody turns the game on at the same moment, up to as many as fit.
        r = new Room(NetGame());
        for (int i = 0; i < 8; i++) r.Add(i);
        r.Go(500);
        Check($"together: eight at once get different numbers ({r.Vars("me")}; {r.Vars("count")})", r.All.Select(m => r.Var(m, "me")).OrderBy(x => x).SequenceEqual(Enumerable.Range(1, 8).Select(x => (double)x)) && r.All.All(m => r.Var(m, "count") == 8) && r.All.Count(m => r.Var(m, "lead") == 1) == 1);
        r = new Room(NetGame(2));
        for (int i = 0; i < 3; i++) r.Add(i);
        r.Go(400);
        Check($"together: a third one doesn't fit in a game for two ({r.Vars("me")}; {r.Vars("count")})", r.All.Count(m => r.Var(m, "me") == 0) == 1 && r.All.Where(m => r.Var(m, "me") > 0).All(m => r.Var(m, "count") == 2));
        var gone = r.All.First(m => r.Var(m, "me") == 1);
        r.Remove(gone);
        r.Go(400);
        Check($"together: it gets in when a place is free ({r.Vars("me")})", r.All.Select(m => r.Var(m, "me")).OrderBy(x => x).SequenceEqual(new[] { 1.0, 2 }));

        // Two pairs that played apart come together: both have a player 1.
        r = new Room(NetGame());
        var other = new WirelessAir();
        var one = r.Add(0); var two = r.Add(1, join: false); other.Join(two);
        r.Go(300);
        bool apart = r.Vars("me") == "1 1";
        r.Air.Join(two);
        r.Go(300);
        Check($"together: two player 1s meet, and one of them gets another number ({r.Vars("me")})", apart && r.All.Select(m => r.Var(m, "me")).OrderBy(x => x).SequenceEqual(new[] { 1.0, 2 }) && r.All.All(m => r.Var(m, "count") == 2));

        // Another game nearby doesn't disturb.
        var q = NetGame(); q.Title = "Something else";
        var stranger = new NdsMachine { PlayerId = 5 };
        stranger.Boot(GameBuilder.Build(q).Rom);
        r.Air.Join(stranger);
        for (int f = 0; f < 300; f++) { stranger.RunFrame(); r.Go(1); }
        Check($"together: another game isn't a player ({r.Vars("count")})", r.Vars("count") == "2 2");

        // Stop, and start again.
        var p = NetGame();
        p.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "B"), B("netstop")));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "A"), B("netstart", 4)));
        r = new Room(p);
        a = r.Add(0); b = r.Add(1);
        r.Go(300);
        void Press(NdsMachine m, int key) { m.Buttons = 1 << key; r.Go(6); m.Buttons = 0; r.Go(6); }
        Press(b, NdsMachine.KeyB);
        r.Go(30);
        Check($"together: \"stop playing together\" is heard right away ({r.Vars("count")}; {r.Vars("leaves")})", r.Vars("count") == "1 0" && r.Var(a, "leaves") == 1 && (b.PowCnt2 & 2) == 0);
        Press(b, NdsMachine.KeyA);
        r.Go(300);
        Check($"together: and looking again finds them again ({r.Vars("me")}; {r.Vars("count")})", r.Vars("count") == "2 2" && (r.Vars("me") is "1 2" or "2 1"));
    }

    static void Telling(Action<string, bool> Check)
    {
        foreach (double loss in new[] { 0, 0.4 })
        {
            var p = NetGame();
            // Thirty numbered messages as fast as they go, and a plain one.
            p.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "A"), B("netset", "1", 0), B("repeat", 30, new[] { B("changevar", "lead", 0), B("nettellnum", "hello", B("add", Var("last"), 1)) })));
            p.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "X"), B("nettellnum", "hit", 2.5)));
            var r = new Room(p);
            r.Air.Loss = loss;
            for (int i = 0; i < 4; i++) r.Add(i);
            r.Go(450);
            string how = loss > 0 ? " although 4 of 10 packets get lost" : "";
            Check($"messages: four players{how} ({r.Vars("me")}; {r.Vars("count")})", r.All.All(m => r.Var(m, "count") == 4));
            var from = r.All[2];
            double number = r.Var(from, "me");
            from.Buttons = 1 << NdsMachine.KeyX; r.Go(5); from.Buttons = 0; r.Go(60);
            Check($"messages: with a number, on every DS{how} ({r.Vars("got")}; {r.Vars("sum")}; from {r.Vars("from")})", r.All.All(m => r.Var(m, "got") == 1 && r.Var(m, "sum") == 2.5 && r.Var(m, "from") == number));
            from.Buttons = 1 << NdsMachine.KeyA; r.Go(5); from.Buttons = 0; r.Go(loss > 0 ? 900 : 300);
            Check($"messages: thirty in a row, all there and in order{how} ({r.Vars("told")}; wrong {r.Vars("wrong")}; last {r.Vars("last")})", r.All.All(m => r.Var(m, "told") == 30 && r.Var(m, "wrong") == 0));
            // Everybody tells at the same moment.
            foreach (var m in r.All) m.Buttons = 1 << NdsMachine.KeyX;
            r.Go(5);
            foreach (var m in r.All) m.Buttons = 0;
            r.Go(120);
            Check($"messages: everybody at once{how} ({r.Vars("got")}; {r.Vars("sum")})", r.All.All(m => r.Var(m, "got") == 5 && r.Var(m, "sum") == 12.5));
        }
        // Somebody who comes later doesn't hear old messages again.
        var g = NetGame();
        g.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "X"), B("nettellnum", "hit", 1)));
        var room = new Room(g);
        var first = room.Add(0);
        room.Go(200);
        for (int i = 0; i < 12; i++) { first.Buttons = 1 << NdsMachine.KeyX; room.Go(4); first.Buttons = 0; room.Go(4); }
        // Everybody answers everybody: an answer mustn't stop the scripts of one that comes in the same picture.
        var talk = new Room(TestGames.Everything().Single(g => g.Game.Title.StartsWith("9 ")).Game);
        for (int i = 0; i < 2; i++) talk.Add(i);
        talk.Go(1500);
        Check($"messages: answers that cross each other all arrive ({talk.Vars("answers")} of {talk.Vars("sent")})", talk.All.All(m => talk.Var(m, "answers") > 40 && talk.Var(m, "sent") - talk.Var(m, "answers") <= 1));
        Check($"messages: alone they still work ({room.Vars("got")})", room.Var(first, "got") == 12);
        room.Add(1);
        room.Go(300);
        bool quiet = room.Var(room.All[1], "got") == 0;
        first.Buttons = 1 << NdsMachine.KeyX; room.Go(4); first.Buttons = 0; room.Go(30);
        Check($"messages: a late player only hears new ones ({room.Vars("got")})", quiet && room.Vars("got") == "13 1");
    }

    static void Copying(Action<string, bool> Check)
    {
        var p = NetGame();
        var hero = p.Sprites[1];
        hero.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("if", B("key", "right"), new[] { B("point", 45), B("changex", 3), B("setsize", 150), B("nextcostume") }), B("if", B("key", "up"), new[] { B("toscreen", "bottom") }) })));
        var friend = new Sprite { Name = "Friend", X = 5, Y = 5, Costumes = hero.Costumes.ToList() };
        friend.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("netcopy", hero.Name, B("sub", 3, B("netme"))) })));
        p.Sprites.Add(friend);
        var names = new Sprite { Name = "Names", Costumes = hero.Costumes.ToList(), Visible = false };
        names.Scripts.Add(Script(0, 0, B("start"), B("netwait", 2), B("wait", 0.2), B("write", B("join", B("netname", 1), B("join", "+", B("netname", 2))), "bottom", -60, 0), B("setvar", "told", B("textlen", B("netname", 2)))));
        p.Sprites.Add(names);
        var r = new Room(p);
        var a = r.Add(0);
        r.Go(260);
        bool hidden = r.Of(a, 2, 7) == 0;
        var b = r.Add(1);
        r.Go(300);
        b.Buttons = 1 << NdsMachine.KeyRight; r.Go(31); b.Buttons = 0; r.Go(10);
        bool Same(int word) => r.Of(a, 2, word) == r.Of(b, 1, word);
        Check($"sprites: the other one's, on my screen ({r.Of(b, 1, 2)} {r.Of(a, 2, 2)}, direction {r.Of(a, 2, 4)}, size {r.Of(a, 2, 5)}, hidden before: {hidden})",
            hidden && r.Of(b, 1, 2) > 20 && new[] { 2, 3, 4, 5, 6, 7, 9, 17 }.All(Same) && r.Of(a, 2, 5) == 150 && r.Of(a, 1, 2) != r.Of(b, 1, 2));
        b.Buttons = 1 << NdsMachine.KeyUp; r.Go(6); b.Buttons = 0; r.Go(10);
        Check("sprites: also on the other screen", Same(9) && r.Of(a, 2, 9) > 0);
        Check($"names: from the DS's own settings ({r.Vars("told")})", r.Vars("told") == "4 4");
        r.Remove(b);
        r.Go(240);
        Check("sprites: gone when the player is gone", r.Of(a, 2, 7) == 0);
    }

    static void NetLive(Action<string, bool> Check)
    {
        var p = NetGame();
        p.Sprites[1].Scripts.Add(Script(0, 0, B("onkey", "X"), B("nettellnum", "hit", 1)));
        var r = new Room(p);
        r.Add(0); r.Add(1);
        r.Go(300);
        r.All[0].Buttons = 1 << NdsMachine.KeyX; r.Go(5); r.All[0].Buttons = 0; r.Go(20);
        var q = p.Copy();
        q.Sprites[1].Scripts[^1].Blocks[1].Inputs[1].Value = "10";
        bool good = r.Change(q);
        r.Go(30);
        Check($"live: a change goes into both DSes and they stay together ({r.Vars("me")}; {r.Vars("count")}; leaves {r.Vars("leaves")})", good && (r.Vars("me") is "1 2" or "2 1") && r.Vars("count") == "2 2" && r.Vars("leaves") == "0 0" && r.Vars("joins") == "1 1");
        r.All[1].Buttons = 1 << NdsMachine.KeyX; r.Go(5); r.All[1].Buttons = 0; r.Go(20);
        Check($"live: messages go on with the new blocks ({r.Vars("sum")})", r.Vars("sum") == "11 11");

        // A game that didn't have any of these blocks gets them while it runs, and loses them again.
        var plain = Starter();
        plain.Variables.Add(new Variable { Name = "count" });
        var with = plain.Copy();
        with.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("netstart", 4), B("forever", new[] { B("setvar", "count", B("netcount")) })));
        r = new Room(plain);
        r.Add(0); r.Add(1);
        r.Go(60);
        good = r.Change(with);
        r.Go(300);
        Check($"live: the first multiplayer blocks start working ({r.Vars("count")})", good && r.Vars("count") == "2 2");
        good = r.Change(plain);
        r.Go(60);
        good &= r.Change(with);
        r.Go(300);
        Check($"live: taken out and put back in ({r.Vars("count")})", good && r.Vars("count") == "2 2");
    }

    static void Consoles(Action<string, bool> Check)
    {
        var r = new Room(NetGame());
        r.Add(0, m => m.OldRadio = true);
        r.Add(1, m => m.DsiBoot = true);
        r.Add(2, m => m.MessyBoot = true);
        r.Add(3, m => { m.DsiBoot = true; m.MessyBoot = true; m.DsiChipReady = true; });
        r.Go(500);
        Check($"together: the first DS's radio, a DSi, and flashcard menus ({r.Vars("me")}; {r.Vars("count")})", r.All.All(m => r.Var(m, "count") == 4) && r.All.Select(m => r.Var(m, "me")).Distinct().Count() == 4);
        var old = new Room(NetGame());
        old.Add(0, m => m.OldRadio = true); old.Add(1, m => m.OldRadio = true);
        old.Go(300);
        Check($"together: two of the first DS ({old.Vars("me")}, channel {old.All[0].Wifi.Channel()})", old.Vars("count") == "2 2");
        // Together with 3D and the pen.
        var deep = NetGame();
        deep.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 5, 6, 7), B("setrot3", -50, 45, 120)));
        var copy = new Sprite { Name = "Other", Costumes = deep.Sprites[1].Costumes.ToList() };
        copy.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("pendown"), B("penup"), B("forever", new[] { B("netcopy", "Hero", B("sub", 3, B("netme"))) })));
        deep.Sprites.Add(copy);
        var world = new Room(deep);
        world.Add(0); world.Add(1);
        world.Go(300);
        Check($"together: in a 3D game with the pen ({world.Vars("count")}; z {world.Of(world.All[0], 2, 17)})", world.Vars("count") == "2 2" && world.Of(world.All[0], 2, 17) == 7);
        Check($"together: the other player's X, Y and Z rotation ({world.Of(world.All[0], 2, 18)}, {world.Of(world.All[0], 2, 4)}, {world.Of(world.All[0], 2, 19)})", world.All.All(m => world.Of(m, 2, 18) == -50 && world.Of(m, 2, 4) == 45 && world.Of(m, 2, 19) == 120));
        // At 60 pictures a second.
        var p = NetGame(); p.FramesPerSecond = 60;
        var fast = new Room(p);
        for (int i = 0; i < 6; i++) fast.Add(i);
        fast.Go(400);
        Check($"together: six at 60 pictures a second ({fast.Vars("count")})", fast.All.All(m => fast.Var(m, "count") == 6));
        // No wireless settings in the console: the game still runs.
        var none = new Room(NetGame());
        var bad = none.Add(0);
        Array.Fill(bad.Firmware, (byte)0xFF, 0x40, 0x100);
        none.Go(200);
        Check($"together: without wireless the game runs alone ({none.Vars("me")})", none.Vars("me") == "0" && none.Vars("count") == "0" && !bad.Crashed(out _));
    }
}
