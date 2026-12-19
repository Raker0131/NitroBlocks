using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

static partial class SelfTestGame
{
    /// <summary>A costume bigger than one DS sprite (64×64): made of pieces that move, turn, grow and flip together.</summary>
    /// <summary>A game with no scripts at all runs, and the emulator can look at it (it crashed: "threadmain" wasn't in it).</summary>
    internal static void EmptyGame(Action<string, bool> Check)
    {
        var r = new Rig();
        foreach (var sp in r.P.Sprites) sp.Scripts.Clear();
        string? error = null;
        bool without = false, resting = false;
        try
        {
            r.Go(10);
            var live = r.Built.Symbols!.Live!;
            without = !live.Map.Functions.ContainsKey("threadmain");
            for (int i = 0; i < 5; i++) { r.Go(1); resting |= LiveSwap.Resting(r.M, live); LiveSwap.Running(r.M, live); }
        }
        catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
        Check($"a new game with no scripts yet runs, and the emulator follows it ({error ?? "no crash"}; it has no script part: {without}, looked at while resting: {resting})", error == null && without && resting && !r.M.Crashed(out _));
    }

    /// <summary>Worlds were taken out: no Worlds blocks, and a game saved with worlds opens with all its sprites together.</summary>
    internal static void NoWorlds(Action<string, bool> Check)
    {
        var old = SampleGames.WorldHopper();
        int sprites = old.Sprites.Count;
        var back = GameProject.FromBytes(old.ToBytes());
        bool together = back.Worlds.Count == 0 && back.Sprites.All(s => s.World == null) && back.Sprites.Count == sprites;
        bool noBlocks = !BlockDefs.Categories(false).Contains(BlockDefs.Worlds) && !BlockDocs.All.Any(d => d.Title == "Worlds");
        bool builds = true;
        try { GameBuilder.Build(back); } catch (BuildError) { builds = false; }
        Check($"no worlds: no Worlds blocks or document, and an old game with 4 worlds opens with all {back.Sprites.Count - 1} sprites together and builds", together && noBlocks && builds);
    }

    internal static void BigCostumes(Action<string, bool> Check)
    {
        EmptyGame(Check);
        NoWorlds(Check);
        // 160 × 120, in four colors: red top left, green top right, blue bottom left, yellow bottom right.
        var big = Fill(160, 120, (x, y) => x < 80 ? (y < 60 ? 0xFFFF2020u : 0xFF2040FFu) : (y < 60 ? 0xFF20C020u : 0xFFFFE020u));
        Check($"big costumes: a 160 × 120 costume takes {GameBuilder.CostumeBytes(160, 120) / 1024} KB (six square pieces)", GameBuilder.CostumeBytes(160, 120) == 24576);

        Rig Run(params Block[] script)
        {
            var r = new Rig("w");
            r.S.Costumes.Clear();
            r.S.Costumes.Add(Costume.From("big", big));
            r.S.Rotation = 0;
            r.S.Scripts.Add(Script(0, 0, new[] { B("start") }.Concat(script).ToArray()));
            return r.Go(12);
        }
        static char Kind(uint p)
        {
            int r = (int)(p >> 16 & 255), g = (int)(p >> 8 & 255), b = (int)(p & 255);
            return r > 180 && g > 180 && b > 180 ? 'w' : r > 180 && g > 160 ? 'y' : r > 180 ? 'r' : g > 140 && b < 120 ? 'g' : b > 180 ? 'b' : '?';
        }
        string At(Rig r, params (int X, int Y)[] places) => string.Concat(places.Select(p => Kind(r.Pixel(0, p.X, p.Y))));
        int Seen(Rig r) => Enumerable.Range(0, 256 * 192).Count(i => Kind(r.Pixel(0, i % 256, i / 256)) != 'w');
        (int, int)[] corners = { (88, 66), (168, 66), (88, 126), (168, 126) };

        var plain = Run();
        TestShot(plain, "big-costume");
        int all = Seen(plain);
        Check($"big costumes: drawn whole on the DS, every part in its place ({At(plain, corners)}: red green blue yellow), {all} of 19200 pixels",
            At(plain, corners) == "rgby" && Math.Abs(all - 19200) < 300 && !plain.M.Crashed(out _));

        var turned = Run(B("point", 180));
        TestShot(turned, "big-costume-turned");
        string t = At(turned, (98, 56), (158, 56), (98, 136), (158, 136));
        int tn = Seen(turned);
        Check($"big costumes: turned a quarter, the pieces turn together ({t}: blue red yellow green), {tn} pixels, no gaps", t == "bryg" && Math.Abs(tn - 19200) < 10);

        // At a crooked angle, and bigger: no holes between the pieces (in every row, nothing white between its first and last colored pixel).
        var crooked = Run(B("point", 120), B("setsize", 120));
        TestShot(crooked, "big-costume-crooked");
        int holes = 0;
        for (int y = 0; y < 192; y++)
        {
            var row = Enumerable.Range(0, 256).Select(x => Kind(crooked.Pixel(0, x, y)) != 'w').ToList();
            int a = row.IndexOf(true), b = row.LastIndexOf(true);
            if (a >= 0) holes += row.Skip(a).Take(b - a + 1).Count(on => !on);
        }
        int cn = Seen(crooked);
        Check($"big costumes: turned 30° and at size 120 it has no holes between the pieces ({holes} white pixels inside, {cn} of about 27648 pixels)", holes == 0 && Math.Abs(cn - 27648) < 700);

        var small = Run(B("setsize", 50));
        string sm = At(small, (108, 81), (148, 81), (108, 111), (148, 111));
        int sn = Seen(small);
        Check($"big costumes: at size 50 it's half as wide and high ({sm}, {sn} of 4800 pixels)", sm == "rgby" && Math.Abs(sn - 4800) < 300);

        var flipped = Run(B("rotation", "left-right"), B("point", -90));
        string f = At(flipped, corners);
        Check($"big costumes: looking left, it's mirrored ({f}: green red yellow blue)", f == "gryb");

        var stamped = Run(B("stamp"), B("hide"));
        int st = Seen(stamped);
        Check($"big costumes: stamp puts all of it on the screen ({At(stamped, corners)}, {st} pixels)", At(stamped, corners) == "rgby" && Math.Abs(st - 19200) < 600);

        var measured = Run(B("setvar", "w", B("costumewh", "width", "big")));
        Check($"big costumes: its width is all of it ({measured.Var(0)})", measured.Var(0) == 160);

        // Uploading: the size slider goes from 8 up to the picture's own size, and the costume keeps it.
        var pick = new NitroBlocks.Views.PicturePick(new List<NitroBlocks.Converters.Frame> { new(Fill(200, 150, (x, y) => 0xFF2040FFu), 0) }, NitroBlocks.Views.PictureUse.Costume);
        var (w0, h0) = pick.OutSize;
        pick.Size = 999;
        var (w1, h1) = pick.OutSize;
        pick.Size = 1;
        var (w2, h2) = pick.OutSize;
        var (least, most) = pick.Range;
        Check($"big costumes: uploading a 200 × 150 picture, it starts at its own size ({w0} × {h0}), goes no bigger ({w1} × {h1}), down to {w2} × {h2}; {least}..{most} bytes",
            (w0, h0) == (200, 150) && (w1, h1) == (200, 150) && w2 >= 1 && w2 <= 8 && most == GameBuilder.CostumeBytes(200, 150) && pick.MostSize == 200);
        pick.Size = 200;
        var up = pick.Made(0);
        var hugeRig = new Rig("w");
        hugeRig.S.Costumes.Clear();
        hugeRig.S.Costumes.Add(Costume.From("upload", up));
        hugeRig.S.Scripts.Add(Script(0, 0, B("start")));
        hugeRig.Go(8);
        int hn = Seen(hugeRig);
        Check($"big costumes: the uploaded 200 × 150 costume is that big on the DS ({hn} of 30000 pixels)", Math.Abs(hn - 30000) < 300);
        var huge = new NitroBlocks.Views.PicturePick(new List<NitroBlocks.Converters.Frame> { new(Fill(600, 300, (x, y) => 0xFF2040FFu), 0) }, NitroBlocks.Views.PictureUse.Costume);
        Check($"big costumes: a 600 × 300 picture can be at most {huge.MostSize} (256 × 128) on the DS", huge.MostSize == GameBuilder.Biggest && huge.OutSize == (256, 128));
    }
}
