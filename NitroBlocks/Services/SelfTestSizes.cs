using System.Windows;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for choosing how much room uploaded pictures, sounds and 3D models take.</summary>
static partial class SelfTestGame
{
    public static void Sizes(Action<string, bool> Check)
    {
        Check("size box: understands KB and MB", RoomPicker.Read("12", false) == 12288 && RoomPicker.Read("1,5", true) == 1572864 && RoomPicker.Read(" 2 MB", false) == 2097152 && RoomPicker.Read("300kb", true) == 307200 && RoomPicker.Read("512 bytes", false) == 512
            && RoomPicker.Read("big", false) == null && RoomPicker.Read("-3", false) == null && RoomPicker.Read("0", false) == null);

        // ---- backdrops
        var photo = Fill(256, 192, (x, y) => 0xFF000000 | (uint)(x / 32 * 36) << 16 | (uint)(y / 24 * 36) << 8 | ((x / 16 + y / 16) % 2 == 0 ? 0xC0u : 0x20u));
        int plain = 0;
        foreach (int wide in Backdrop.Widths)
        {
            var pick = new PicturePick(new() { new(photo, 100) }, PictureUse.Backdrop);
            pick.FitInto(Backdrop.BytesAt(wide) + 10);
            var r = new Rig();
            r.P.Backdrops.Clear();
            r.P.Backdrops.Add(new Backdrop { Name = "photo", Png = GameProject.ToPng(photo), Detail = pick.Detail });
            r.P.TopBackdrop = r.P.BottomBackdrop = 0;
            r.P.Sprites[1].Costumes = new() { Costume.From("c", Fill(8, 8, (_, _) => 0u)) };
            r.Go(20);
            var seen = pick.Seen(0);
            int off = 0;
            for (int s = 0; s < 2; s++) for (int i = 0; i < 49152; i++) if (!IsColor(r.Pixel(s, i % 256, i / 256), seen.Pixels[i], 24)) off++;
            int bytes = r.Built.Items.Single(i => i.Kind == "Backdrop").Bytes;
            if (wide == 256) plain = r.Built.MemoryBytes;
            Check($"backdrop: {wide} wide fills the screen like the window shows it, and takes {RoomPicker.Words(bytes)} ({off} pixels differ)", pick.Detail == wide && bytes == Backdrop.BytesAt(wide) && off < 500 && Math.Abs(plain - r.Built.MemoryBytes - (Backdrop.BytesAt(256) - bytes)) < 2500 && !r.M.Crashed(out _));
        }
        // A smaller one in an animation: the game keeps its speed.
        {
            var r = new Rig("n");
            r.P.Backdrops.Clear();
            for (int i = 0; i < 4; i++) { uint c = 0xFF000000 | 0x3F3F3Fu * (uint)i; r.P.Backdrops.Add(new Backdrop { Name = "b" + i, Png = GameProject.ToPng(Fill(256, 192, (x, _) => x < 200 ? c : 0xFFFF0000)), Detail = 192 }); }
            r.P.TopBackdrop = 0;
            r.P.Stage.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("playbackdrops", "b0", "b3", "top", 0.5) })));
            r.P.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "n", 1) })));
            r.Go(20);
            double before = r.Var(0);
            r.Go(120);
            Check($"backdrop: an animation of smaller ones ({r.Var(0) - before:0} steps in 2 seconds)", r.Var(0) - before is >= 50 and <= 62);
        }

        // ---- costumes and GIFs
        var big = new PicturePick(new() { new(Fill(300, 300, (x, _) => x < 150 ? 0xFFFF0000u : 0xFF0000FFu), 100) }, PictureUse.Costume);
        big.FitInto(1024);
        bool one = big.OutSize == (32, 32) && big.Bytes == 1024;
        big.FitInto(1);
        bool tiny = big.OutSize == (8, 8) && big.Bytes == big.Range.Least;
        big.FitInto(big.Range.Most);
        Check("costume: as big as fits into the room", one && tiny && big.OutSize == (256, 256) && big.Bytes == GameBuilder.CostumeBytes(256, 256));
        var gif = new PicturePick(Enumerable.Range(0, 20).Select(i => new Converters.Frame(Fill(100, 100, (x, _) => x < i * 5 ? 0xFFFF0000u : 0xFF0000FFu), 50)).ToList(), PictureUse.Costume);
        int all = gif.Bytes;
        gif.FitInto(20 * 1024);
        bool shrunk = gif.Count == 20 && gif.OutSize == (32, 32);
        gif.FitInto(5 * 1024);
        bool fewer = gif.Count == 5 && gif.Bytes <= 5 * 1024;
        gif.FitInto(all);
        Check("costume: a GIF gets smaller first, then shorter, and comes back", all == 20 * GameBuilder.CostumeBytes(100, 100) && shrunk && fewer && gif.Count == 20 && gif.Bytes == all);
        var long1 = new PicturePick(Enumerable.Range(0, 10).Select(_ => new Converters.Frame(photo, 50)).ToList(), PictureUse.Backdrop);
        long1.FitInto(100 * 1024);
        bool small = long1.Count == 10 && long1.Detail == 96 && long1.Bytes <= 100 * 1024;
        long1.FitInto(10 * 1024);
        Check("backdrop: a GIF too", small && long1.Count == 2 && long1.Bytes <= 10 * 1024);

        // ---- sounds
        var tone = new Audio(new[] { Enumerable.Range(0, 64000).Select(i => (short)(Math.Sin(i * 2 * Math.PI * 500 / 32000) * 12000)).ToArray() }, 32000);
        bool fits = true, most = true;
        foreach (int kb in new[] { 4, 5, 8, 13, 20, 31, 40 })
        {
            int rate = SoundWindow.RateFor(tone, kb * 1024), b = GameSound.BytesAt(tone, rate);
            fits &= b <= kb * 1024 || rate == GameSound.LeastRate;
            most &= rate == GameSound.MostRate || b > kb * 1024 - 8;
        }
        Check("sound: the best quality that fits", fits && most && SoundWindow.RateFor(tone, 1) == GameSound.LeastRate);
        foreach (int rate in new[] { 0, 4000, 9137, 32000 })
        {
            var r = new Rig();
            var s = new GameSound { Name = "tone", Wav = AudioTools.ToWav(tone), Rate = rate };
            r.P.Sounds.Clear();
            r.P.Sounds.Add(s);
            r.S.Scripts.Add(Script(0, 0, B("start"), B("playsound", "tone")));
            r.Go(30);
            int bytes = r.Built.Items.Single(i => i.Kind == "Sound").Bytes;
            // Listen to it: how often does it go up through the middle in a second?
            var heard = Heard(r, 60);
            Check($"sound: {GameSound.RateIn(tone, rate)} samples a second take {RoomPicker.Words(bytes)} and play at the right height ({heard:0} Hz)", Math.Abs(bytes - s.GameBytes) <= 4 && Math.Abs(heard - 500) < 12);
        }
        var g = Starter();
        g.Sounds.Add(new GameSound { Name = "s", Wav = AudioTools.ToWav(tone), Rate = 8000 });
        g.Backdrops.Add(new Backdrop { Name = "p", Png = GameProject.ToPng(photo), Detail = 128 });
        var back = GameProject.FromBytes(g.ToBytes());
        Check("sizes: saved with the game, and the full quality too", back.Sounds[^1].Rate == 8000 && back.Sounds[^1].Audio.Length == 64000 && back.Backdrops[^1].Wide == 128 && back.Backdrops[^1].Image!.Pixels.SequenceEqual(photo.Pixels) && back.Copy().Sounds[^1].Rate == 8000);

        // ---- 3D models
        var ball = ModelLoader.Stl(SampleModels.Stl(SampleModels.Ball(60, 40))).Clean();
        ball.Materials[0].Image = Fill(128, 128, (x, y) => 0xFF000000 | (uint)(x * 2) << 16 | (uint)(y * 2) << 8 | (uint)((x ^ y) & 255));
        for (int i = 0; i < ball.Tris.Count; i++) { var t = ball.Tris[i]; t.Ta = new(0, 0); t.Tb = new(1, 0); t.Tc = new(0, 1); ball.Tris[i] = t; }
        foreach (var shape in new[] { SolidShape.Box, SolidShape.Exact })
        {
            var o = new ModelOptions { Solid = shape };
            int least = GameModel.BytesOf(ModelConverter.Convert(ball, o with { Polygons = 20, TextureSize = 16 })); // it can't get smaller than this
            var made = new[] { 12, 25, 50, 90 }.Select(kb => (Kb: kb, Got: ModelConverter.FitInto(ball, o, kb * 1024))).Select(m => (m.Kb, Bytes: GameModel.BytesOf(m.Got.Model), m.Got.Model.Faces.Count)).ToList();
            Check($"model: fits into the room ({string.Join(", ", made.Select(m => $"{m.Kb} KB: {RoomPicker.Words(m.Bytes)} with {m.Count}"))})", made.All(m => m.Bytes <= Math.Max(m.Kb * 1024, least)) && made.Zip(made.Skip(1)).All(p => p.Second.Bytes > p.First.Bytes && p.Second.Count >= p.First.Count) && made.All(m => m.Bytes > m.Kb * 1024 * 0.6 || m.Count >= 1300));
        }
        var first = ModelConverter.Convert(ball, new ModelOptions { Polygons = 400, Size = 60 });
        var again = ModelConverter.Convert(ModelConverter.Back(first), new ModelOptions { Polygons = first.Faces.Count + 400, Size = Math.Max(first.HalfX, Math.Max(first.HalfY, first.HalfZ)) * 2 });
        var (a1, a2) = (new ModelRenderer(first).Draw(150, 20), new ModelRenderer(again).Draw(150, 20));
        int differ = a1.Pixels.Zip(a2.Pixels).Count(p => !IsColor(p.First, p.Second, 40) || p.First >> 24 != p.Second >> 24);
        Check($"model: opened again it looks and stands the same ({first.Faces.Count} and {again.Faces.Count} polygons, {differ} pixels differ)", Math.Abs(first.Faces.Count - again.Faces.Count) < 60 && differ < 1500 && Near(first.HalfY, again.HalfY, 0.1));

        Flicker(Check);
        Standing(Check);
        SizeWindows(Check, tone, ball, photo);
    }

    /// <summary>Animations of backdrops: every picture on the screen has to be a whole one, never the top of one and the rest of another.</summary>
    public static void Flicker(Action<string, bool> Check)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 } folder)
        {
            // A film of a small animation, to look at.
            var r = new Rig();
            r.P.Backdrops.Clear();
            for (int i = 0; i < 8; i++)
            {
                double cx = 128 + 70 * Math.Cos(i * Math.PI / 4), cy = 96 + 45 * Math.Sin(i * Math.PI / 4);
                r.P.Backdrops.Add(new Backdrop { Name = "b" + i, Detail = 64, Png = GameProject.ToPng(Fill(256, 192, (x, y) => Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) is var d && d < 42 ? (d < 30 ? 0xFFFFC030 : 0xFFD05020) : y > 150 ? 0xFF3A9A50 : 0xFF90C8F0)) });
            }
            r.P.TopBackdrop = r.P.BottomBackdrop = 0;
            r.P.Sprites[1].Costumes = new() { Costume.From("c", Fill(8, 8, (_, _) => 0u)) };
            r.P.Stage.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("nextbackdrop", "bottom"), B("wait", 0.05) })));
            r.Go(40);
            for (int f = 0; f < 32; f++) { r.Go(1); System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, $"film-{f:00}.png"), GameProject.ToPng(Fill(256, 192, (x, y) => r.Pixel(1, x, y) | 0xFF000000))); }
        }
        var colors = new uint[] { 0xFFF80000, 0xFF00F800, 0xFF0000F8, 0xFFF8F800 };
        foreach (var kind in new[] { "plain", "pen", "3D", "scroll", "zoom", "busy" })
        {
            var said = new List<string>();
            int torn = 0, least = int.MaxValue;
            foreach (int fps in new[] { 30, 60 })
                foreach (int wide in Backdrop.Widths)
                {
                    var r = new Rig();
                    r.P.FramesPerSecond = fps;
                    r.P.Backdrops.Clear();
                    for (int i = 0; i < 4; i++) { uint c = colors[i]; r.P.Backdrops.Add(new Backdrop { Name = "b" + i, Png = GameProject.ToPng(Fill(256, 192, (_, _) => c)), Detail = wide }); }
                    r.P.TopBackdrop = r.P.BottomBackdrop = 0;
                    r.P.Sprites[1].Costumes = new() { Costume.From("c", Fill(8, 8, (_, _) => 0u)) };
                    foreach (var screen in new[] { "top", "bottom" }) r.P.Stage.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("nextbackdrop", screen), B("wait", 0.05) })));
                    if (kind == "pen") r.S.Scripts.Add(Script(0, 0, B("start"), B("goto", 300, 300), B("pendown")));
                    if (kind == "3D") r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("goto3", 0, 0, -9000)));
                    if (kind is "scroll" or "zoom") foreach (var screen in new[] { "top", "bottom" }) r.P.Stage.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { kind == "scroll" ? B("changeeffect", "backdrop scroll", screen, 3) : B("seteffect", "backdrop zoom", screen, 250) })));
                    // A game with so much to do that it can't keep up.
                    if (kind == "busy")
                    {
                        r.S.Blocks.Add(new CustomBlock { Name = "work", Fast = true });
                        r.S.Scripts.Add(Script(0, 0, Block.Create("define", "work"), B("repeat", 130000, new[] { B("changevar", "n", 1) })));
                        r.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { Block.Create("call", "work") })));
                    }
                    if (kind == "busy") r.P.Variables.Add(new Variable { Name = "n" });
                    r.Go(30);
                    int cut = 0, changes = 0;
                    var last = new uint[2];
                    for (int f = 0; f < 90; f++)
                    {
                        r.Go(1);
                        for (int s = 0; s < 2; s++)
                        {
                            uint first = r.Pixel(s, 128, 0);
                            for (int y = 0; y < 192; y++) if (!IsColor(r.Pixel(s, 250, y), first, 24) || !IsColor(r.Pixel(s, 128, y), first, 24) || !IsColor(r.Pixel(s, 40, y), first, 24)) { cut++; break; }
                            if (first != last[s]) { changes++; last[s] = first; }
                        }
                    }
                    torn += cut;
                    least = Math.Min(least, changes);
                    if (cut > 0) said.Add($"{wide} wide at {fps}: {cut}");
                }
            Check($"animation, {kind}: no picture is cut ({torn} of 2520 are; at least {least} changes{(said.Count > 0 ? "; " + string.Join(", ", said) : "")})", torn == 0 && (kind == "busy" ? least is >= 8 and < 40 : least >= 40));
        }
    }

    /// <summary>The three ways to turn a model.</summary>
    static void Standing(Action<string, bool> Check)
    {
        // An arrow-like thing: 1 wide, 2 high, 4 long, with one corner pulled out so every way it can stand is different.
        var src = new SourceModel { Materials = { new SourceMaterial() } };
        foreach (var (x, y, z) in new[] { (0, 0, 0), (1, 0, 0), (0, 2, 0), (0, 0, 4) }) src.Positions.Add(new(x, y, z));
        foreach (var (a, b, c) in new[] { (0, 2, 1), (0, 1, 3), (0, 3, 2), (1, 2, 3) }) src.Tris.Add(new() { A = a, B = b, C = c });
        string How(System.Numerics.Matrix4x4 stand)
        {
            var m = ModelConverter.Convert(src, new ModelOptions { Size = 40, Stand = stand });
            return string.Join(" ", m.Faces.SelectMany(f => f.P).Select(p => $"{p.X:0},{p.Y:0},{p.Z:0}".Replace("-0", "0")).Distinct().OrderBy(s => s, StringComparer.Ordinal));
        }
        string Box(System.Numerics.Matrix4x4 stand) { var m = ModelConverter.Convert(src, new ModelOptions { Size = 40, Stand = stand }); return $"{m.HalfX * 2:0} {m.HalfY * 2:0} {m.HalfZ * 2:0}"; }
        var i = System.Numerics.Matrix4x4.Identity;
        var once = new[] { 0, 1, 2 }.Select(w => Box(ModelConverter.Quarter(i, w))).ToList();
        Check($"model: turn, tip over and roll are three different ways ({Box(i)}: {string.Join(", ", once)})", Box(i) == "10 20 40" && once.SequenceEqual(new[] { "40 20 10", "10 40 20", "20 10 40" }));
        Check("model: four quarters are a whole turn", new[] { 0, 1, 2 }.All(w => How(Enumerable.Range(0, 4).Aggregate(i, (m, _) => ModelConverter.Quarter(m, w))) == How(i)));
        var seen = new HashSet<System.Numerics.Matrix4x4> { i };
        var todo = new Queue<System.Numerics.Matrix4x4>(seen);
        while (todo.TryDequeue(out var m)) for (int w = 0; w < 3; w++) { var n = ModelConverter.Quarter(m, w); for (int k = 0; k < 1; k++) if (seen.Add(n)) todo.Enqueue(n); }
        int ways = seen.Select(How).Distinct().Count();
        Check($"model: it can stand in all {ways} ways there are", seen.Count == 24 && ways == 24);
        Check("model: turn and tip over do the same as before", How(ModelConverter.Quarter(i, 0)) == Old(1, 0) && How(ModelConverter.Quarter(i, 1)) == Old(0, 1));
        string Old(int turn, int tip) { var m = ModelConverter.Convert(src, new ModelOptions { Size = 40, Turn = turn, Tip = tip }); return string.Join(" ", m.Faces.SelectMany(f => f.P).Select(p => $"{p.X:0},{p.Y:0},{p.Z:0}".Replace("-0", "0")).Distinct().OrderBy(s => s, StringComparer.Ordinal)); }
    }

    /// <summary>How high the sound is that the game plays now, in Hz.</summary>
    static double Heard(Rig r, int frames)
    {
        var l = new List<short>();
        var part = new short[8192];
        while (r.M.TakeAudio(part) > 0) { }
        for (int i = 0; i < frames; i++) { r.M.RunFrame(); for (int n; (n = r.M.TakeAudio(part)) > 0;) l.AddRange(part.Take(n)); }
        var left = l.Where((_, i) => i % 2 == 0).ToList();
        int ups = 0;
        bool low = false;
        foreach (var v in left) { if (v < -400) low = true; else if (v > 400 && low) { ups++; low = false; } }
        return ups * 32768.0 / Math.Max(1, left.Count);
    }

    static void SizeWindows(Action<string, bool> Check, Audio tone, SourceModel ball, Img photo)
    {
        static T Off<T>(T w) where T : Window { (w.Left, w.Top, w.WindowStartupLocation, w.ShowActivated) = (-4000, -4000, WindowStartupLocation.Manual, false); w.Show(); return w; }
        void Wait(Func<bool> until)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && clock.ElapsedMilliseconds < 30000)
            {
                var f = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => f.Continue = false));
                Dispatcher.PushFrame(f);
                System.Threading.Thread.Sleep(5);
            }
        }
        var s = Off(new SoundWindow(null, tone, "tone", room: 2_000_000));
        bool start = s.Rate == 22050;
        s.Takes.TypeForTest("10");
        int rate = s.Rate;
        bool typed = GameSound.BytesAt(tone, rate) is > 10230 and <= 10240;
        TestPicture((FrameworkElement)s.Content, "size-sound");
        s.Editor.Wave.Pick(32000, 64000);
        s.Editor.DeletePart();
        bool half = s.Sound.Length == 32000 && s.Rate == rate;
        s.Takes.TypeForTest("0.01 MB");
        bool better = s.Rate > rate * 1.9;
        s.Editor.Wave.Pick(0, 8000);
        var made = s.Made();
        Check("sound window: type a size, cut it, type again", start && typed && half && better && made.Count == 1 && made[0].GameBytes <= 10486 && made[0].Audio.Length == 32000);
        s.Takes.TypeForTest("nonsense");
        bool same = s.Takes.ForTest.Box != "nonsense";
        s.Takes.TypeForTest("900");
        Check("sound window: more than it can use", same && s.Rate == 32000 && s.Takes.ForTest.Left.Contains("the most"));
        s.Close();

        var p = new PicturePick(new() { new(photo, 100) }, PictureUse.Backdrop);
        var pw = Off(new PictureWindow(null, p, "photo.png", room: 10 * 1024));
        bool warned = pw.Takes.ForTest.Left.Contains('⚠');
        pw.Takes.TypeForTest("13");
        TestPicture((FrameworkElement)pw.Content, "size-backdrop");
        bool at128 = p.Detail == 128 && pw.Takes.ForTest.Box == "12.4";
        pw.Takes.SlideForTest(0);
        Check($"picture window: type a size or drag the slider ({pw.Takes.ForTest.Box})", warned && at128 && p.Detail == 64 && !pw.Takes.ForTest.Left.Contains('⚠'));
        pw.Close();
        var c = Off(new PictureWindow(null, new PicturePick(new() { new(photo, 100) }, PictureUse.Costume), "hero.png", room: 100 * 1024));
        c.Takes.TypeForTest("1");
        TestPicture((FrameworkElement)c.Content, "size-costume");
        Check($"picture window: a costume of 1 KB ({c.Pick.OutSize})", c.Pick.Bytes <= 1024 && c.Pick.OutSize.W > 20);
        c.Close();

        var d = Off(new ModelImportDialog(null, ball, "ball.stl", room: 2_000_000));
        Wait(() => !d.Busy);
        d.Takes.TypeForTest("30");
        Wait(() => !d.Busy);
        System.Threading.Thread.Sleep(50);
        TestPicture((FrameworkElement)d.Content, "size-model");
        int bytes = d.Model is { } m ? GameModel.BytesOf(m) : 0;
        Check($"model window: type a size ({RoomPicker.Words(bytes)}, the box says {d.Takes.ForTest.Box})", bytes is > 18000 and <= 30720);
        var had = d.Model!;
        d.Close();
        var d2 = Off(new ModelImportDialog(null, ModelConverter.Back(had), "ball", had, 2_000_000));
        Wait(() => !d2.Busy);
        bool as_is = d2.Model is { } n && Math.Abs(GameModel.BytesOf(n) - bytes) < bytes * 0.12;
        d2.Takes.TypeForTest("10");
        Wait(() => !d2.Busy);
        Check($"model window: smaller later ({RoomPicker.Words(GameModel.BytesOf(d2.Model!))})", as_is && GameModel.BytesOf(d2.Model!) <= 10240);
        d2.Close();

        var car = Models3D.Find("car")!;
        var d3 = Off(new ModelImportDialog(null, ModelConverter.Back(car), "car.glb", room: 2_000_000));
        Wait(() => !d3.Busy);
        var (w0, h0, l0) = (d3.Model!.HalfX, d3.Model.HalfY, d3.Model.HalfZ);
        TestPicture((FrameworkElement)d3.Content, "stand-0");
        foreach (int way in new[] { 0, 1, 2 })
        {
            d3.RotateForTest(way);
            Wait(() => !d3.Busy);
            TestPicture((FrameworkElement)d3.Content, $"stand-{way + 1}");
            if (way < 2) { for (int k = 0; k < 3; k++) d3.RotateForTest(way); Wait(() => !d3.Busy); }
        }
        Check("model window: Roll lays a car on its side", Near(d3.Model!.HalfX, h0, 0.1) && Near(d3.Model.HalfY, w0, 0.1) && Near(d3.Model.HalfZ, l0, 0.1));
        d3.Close();

        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            tab.Load(Starter(), null);
            tab.GameView.ShowPage(2);
            win.UpdateLayout();
            p.FitInto(13 * 1024);
            tab.GameView.BackdropPage.Put(new[] { ("photo", p, false, 0) });
            int at = tab.Project.Backdrops.Count - 1;
            bool put = tab.Project.Backdrops[at].Wide == 128;
            TestPicture(win, "size-page-backdrops");
            tab.GameView.ShowPage(3);
            tab.GameView.SoundPage.Put(made);
            win.UpdateLayout();
            TestPicture(win, "size-page-sounds");
            int rateNow = tab.Project.Sounds[^1].GameRate;
            tab.GameView.SoundPage.Editor.Effect(SoundEffect.Louder);
            Check("pages: the size stays when something else is changed", put && tab.Project.Sounds[^1].GameRate == rateNow && rateNow == made[0].GameRate && tab.Project.Backdrops[at].Wide == 128);
            tab.Undo(); tab.Undo(); tab.Undo();
            Check("pages: undo", tab.Project.Backdrops.All(b => b.Name != "photo"));
        }
        finally { win.BlockGame.Load(FirstGame(), null); win.Close(); }
    }
}
