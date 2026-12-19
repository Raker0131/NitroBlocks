using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for choosing a picture's part and center, and for animated GIFs.</summary>
static partial class SelfTestGame
{
    static Img Fill(int w, int h, Func<int, int, uint> f)
    {
        var p = new uint[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) p[y * w + x] = f(x, y);
        return new Img(w, h, p);
    }

    /// <summary>Eight frames, a red ball moving to the right over nothing.</summary>
    public static byte[] BallGif(int frames = 8, int w = 160, int h = 120)
    {
        var enc = new GifBitmapEncoder();
        for (int k = 0; k < frames; k++)
        {
            double cx = 20 + (w - 40.0) * k / Math.Max(1, frames - 1), cy = h / 2.0;
            enc.Frames.Add(BitmapFrame.Create(ImageRenderer.ToBitmap(Fill(w, h, (x, y) => (x - cx) * (x - cx) + (y - cy) * (y - cy) < 300 ? 0xFFE02020 : y > h - 12 ? 0xFF30A040 : 0xFFA0D0F0))));
        }
        var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public static void Pictures(Action<string, bool> Check)
    {
        const uint red = 0xFFFF0000, green = 0xFF00FF00, blue = 0xFF0000FF, white = 0xFFFFFFFF;

        // ---- the center, in a running game
        Rig Standing((int, int)? center, params Block[] then)
        {
            var r = new Rig("a", "b", "c", "d");
            r.S.Costumes.Clear();
            r.S.Costumes.Add(Costume.From("post", Fill(16, 32, (x, _) => x < 8 ? red : green), center));
            r.S.Rotation = 0;
            r.S.Scripts.Add(Script(0, 0, new[] { B("start"), B("goto", 0, 0) }.Concat(then).ToArray()));
            return r.Go(12);
        }
        uint R(uint c) => Bgra(Quantizer.To555(c));
        var m = Standing(null);
        Check("center: the middle when nothing was picked", m.Pixel(0, 124, 82) == R(red) && m.Pixel(0, 132, 110) == R(green) && m.Pixel(0, 124, 78) == white && m.S.Costumes[0].CenterX == null);
        m = Standing((8, 32));
        Check("center: at the feet, the sprite stands on its position", m.Pixel(0, 124, 66) == R(red) && m.Pixel(0, 132, 94) == R(green) && m.Pixel(0, 124, 98) == white);
        m = Standing((8, 32), B("turnright", 90));
        Check("center: turning goes around it", m.Pixel(0, 130, 92) == R(red) && m.Pixel(0, 156, 100) == R(green) && m.Pixel(0, 124, 82) == white && m.Pixel(0, 164, 96) == white);
        m = Standing((8, 32), B("setsize", 200));
        Check("center: growing starts from it", m.Pixel(0, 116, 36) == R(red) && m.Pixel(0, 140, 92) == R(green) && m.Pixel(0, 128, 100) == white);
        m = Standing((0, 16), B("rotation", "left-right"), B("point", -90));
        Check("center: mirroring flips over it", m.Pixel(0, 126, 96) == R(red) && m.Pixel(0, 114, 96) == R(green) && m.Pixel(0, 132, 96) == white);
        EdgeTest(Check);

        // Saved with the game.
        var c = Costume.From("x", Fill(10, 10, (_, _) => red), (2, 9));
        var p = Starter(); p.Sprites[1].Costumes.Add(c);
        var back = GameProject.FromBytes(p.ToBytes()).Sprites[1].Costumes;
        Check("center: saved with the game", back[^1].Center == (2, 9) && back[0].CenterX == null && !System.Text.Encoding.UTF8.GetString(Starter().ToBytes()).Contains("CenterX"));

        // ---- playing costumes
        var play = new Rig("n", "t", "after");
        play.S.Costumes.Clear();
        foreach (var (name, color) in new[] { ("one", red), ("two", green), ("three", blue), ("four", white) }) play.S.Costumes.Add(Costume.From(name, Fill(16, 16, (_, _) => color)));
        play.S.Scripts.Add(Script(0, 0, B("start"), B("playcostumes", "two", "four", 0.6), B("setvar", "t", B("timer")), B("setvar", "after", B("costumeno")), B("playcostumes", "three", "one", 0.3), B("setvar", "n", B("costumeno"))));
        var seen = new List<uint>();
        play.Go(1);
        for (int i = 0; i < 80; i++) { play.Go(1); uint px = play.Pixel(0, 128, 96); if (seen.Count == 0 || seen[^1] != px) seen.Add(px); }
        int g0 = seen.IndexOf(R(green));
        Check($"animation: costumes in order and in time ({play.Var(1):0.00} s)", g0 >= 0 && seen.Count >= g0 + 5 && seen[g0 + 1] == R(blue) && Near(play.Var(1), 0.6, 0.08) && play.Var(2) == 4);
        Check("animation: backwards too", play.Var(0) == 1 && seen[^1] == R(red) && seen[^2] == R(green));

        // ---- choosing a part
        var corner = Fill(40, 20, (x, y) => x < 20 ? y < 10 ? red : green : y < 10 ? blue : 0u);
        PicturePick One(Img i, PictureUse use, double? shape = null) => new(new List<Frame> { new(i, 100) }, use, shape);
        var k = One(corner, PictureUse.Costume);
        Check("picture: nothing changes by itself", k.OutSize == (40, 20) && k.Made(0).Pixels.SequenceEqual(corner.Pixels) && k.MadeCenter == null && !k.Moves);
        k.SetCenter(0, 20);
        k.TurnRight();
        var t = k.Made(0);
        Check("picture: a quarter turn", t.Width == 20 && t.Height == 40 && t.Pixels[19] == red && t.Pixels[0] == green && t.Pixels[39 * 20 + 19] == blue && t.Pixels[39 * 20] == 0 && k.MadeCenter == (0, 0));
        k.Flip();
        t = k.Made(0);
        Check("picture: mirrored after turning", t.Pixels[0] == red && t.Pixels[19] == green && t.Pixels[39 * 20] == blue && k.MadeCenter == (20, 0));
        k.TurnRight(); k.Flip();
        Check("picture: turns and flips come back to the start", k.Made(0).Pixels.SequenceEqual(corner.Pixels) && k.MadeCenter == (0, 20));
        k.MiddleCenter();
        k.SetCrop(20, 0, 20, 10);
        Check("picture: a part of it", k.OutSize == (20, 10) && k.Made(0).Pixels.All(x => x == blue) && k.MadeCenter == null);
        k.SetCenter(20, 10); k.Size = 40;
        Check("picture: bigger, and the center goes along", k.OutSize == (40, 20) && k.MadeCenter == (0, 20));
        var framed = One(Fill(50, 50, (x, y) => x is >= 10 and < 30 && y is >= 20 and < 25 ? red : 0u), PictureUse.Costume);
        framed.TurnRight();
        Check("picture: cuts off empty edges, turned too", framed.Trim() && framed.OutSize == (5, 20) && framed.Made(0).Pixels.All(x => x == red) && !One(Fill(9, 9, (_, _) => red), PictureUse.Costume).Trim());
        var photo = One(Fill(1000, 500, (x, _) => x < 500 ? red : blue), PictureUse.Backdrop);
        bool middle = photo.Crop.Height == 500 && photo.Crop.Width == 667;
        photo.SetCrop(0, 0, 480, 360);
        Check("picture: a backdrop's part", middle && photo.Made(0) is { Width: 256, Height: 192 } bd && bd.Pixels.All(x => x == red));
        photo.All();
        Check("picture: the whole picture on a backdrop, with edges", photo.Crop.Width == 1000 && photo.Crop.Height == 750 && photo.Made(0).Pixels[0] == 0 && photo.Made(0).Pixels[96 * 256] == red);

        // ---- GIFs
        var gif = ImageLoader.Load(BallGif());
        var a = new PicturePick(gif, PictureUse.Costume, null, 128 * 1024);
        Check("gif: every frame fits", a.Moves && a.Count == 8 && Near(a.Seconds, 0.8) && a.OutSize == (64, 48));
        a.SetCount(4);
        Check("gif: fewer pictures, spread out", Enumerable.Range(0, 4).Select(a.Source).SequenceEqual(new[] { 0, 2, 4, 6 }));
        Check("gif: only what fits the memory", new PicturePick(gif, PictureUse.Costume, null, 12 * 1024).Count == 3 && new PicturePick(gif, PictureUse.Costume, null, 0).Count == 1 && !new PicturePick(gif, PictureUse.Icon).Moves);

        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            win.Show();
            var tab = win.BlockGame;
            tab.Load(Blank("Gif"), null);
            tab.GameView.AddPicture("ball", a, true);
            var s = tab.Sprite;
            Check("gif: becomes a sprite that plays by itself", s.Name == "ball" && s.Costumes.Count == 4 && s.Costumes.Select(x => x.Name).Distinct().Count() == 4 && s.Scripts.Count == 1 && s.Scripts[0].Blocks[1].Inside[0][0] is { Op: "playcostumes" } b && b.Inputs[0].Value == "ball" && b.Inputs[1].Value == s.Costumes[3].Name && b.Inputs[2].Value == "0.8");
            tab.GameView.BackdropPage.Put(new[] { ("sky", new PicturePick(gif, PictureUse.Backdrop, null, 2_000_000), true, 1) });
            Check("gif: becomes a moving backdrop", tab.Project.Backdrops.Count == 9 && tab.Project.BottomBackdrop == 1 && tab.Project.Stage.Scripts.Count == 1);
            var built = GameBuilder.Build(tab.Project);
            var run = new Nds.Emu.NdsMachine { AudioEnabled = false };
            run.Boot(built.Rom);
            var top = new HashSet<int>(); var bottom = new HashSet<int>();
            int Hash(int at) { var h = new HashCode(); lock (run.Screens) for (int i = 0; i < 49152; i += 7) h.Add(run.Screens[at + i]); return h.ToHashCode(); }
            for (int i = 0; i < 70; i++) { run.RunFrame(); if (i < 15) continue; top.Add(Hash(0)); bottom.Add(Hash(49152)); }
            Check($"gif: both play in the game ({top.Count} and {bottom.Count} pictures)", built.Warnings.Count == 0 && top.Count == 4 && bottom.Count is >= 7 and <= 9);
            tab.Undo(); tab.Undo();
            Check("gif: undo takes it all away", tab.Project.Sprites.Count == 1 && tab.Project.Backdrops.Count == 1);

            // The costume page: painting, flipping and copying keep the center.
            tab.AddSprite(new Sprite { Name = "Post", Costumes = { Costume.From("post", Fill(16, 32, (x, _) => x < 8 ? red : green), (4, 32)) } });
            tab.GameView.ShowPage(1);
            win.UpdateLayout();
            static IEnumerable<System.Windows.Controls.Button> Buttons(DependencyObject d)
            {
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                {
                    var kid = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
                    if (kid is System.Windows.Controls.Button b) yield return b;
                    foreach (var x in Buttons(kid)) yield return x;
                }
            }
            var flip = Buttons(tab.GameView.CostumePage).First(b => b.Tag as string == "Flip Horizontal");
            flip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var post = tab.Sprite.Costumes[0];
            Check("costume page: flipping takes the center along", post.Center == (12, 32) && post.Image.Pixels[0] == green && post.Image.Pixels[15] == red);

            // ---- the paint program
            {
                tab.AddSprite(new Sprite { Name = "Paint", Costumes = { Costume.From("canvas", Fill(32, 32, (_, _) => 0)) } });
                var pen = tab.GameView.CostumePage.Paint;
                win.UpdateLayout();
                const uint pink = 0xFFE070C8, sea = 0xFF2880E0;
                Img Now() => tab.Sprite.Costumes[0].Image;
                uint At(int x, int y) => Now().Pixels[y * 32 + x] >> 24 == 0 ? 0 : Now().Pixels[y * 32 + x];
                int Count(uint c) => Now().Pixels.Count(p => p == c);
                pen.FillColor = pink & 0xFFFFFF; pen.OutlineColor = sea & 0xFFFFFF;
                pen.Use(PaintTool.Brush); pen.Number = 1;
                pen.Drag((1, 1), (5, 1));
                Check("paint: the brush uses the fill color", Count(pink) == 5 && At(1, 1) == pink && At(5, 1) == pink);
                pen.Use(PaintTool.Square); pen.Number = 2;
                pen.Drag((10, 10), (19, 19));
                Check("paint: a box has an edge and an inside", Count(sea) == 64 && At(11, 11) == sea && At(12, 12) == pink && Count(pink) == 41);
                tab.Undo();
                pen.Use(PaintTool.Circle); pen.Number = 1;
                pen.Drag((10, 10), (21, 14), true);
                Check("paint: Shift makes a circle round", At(10, 10) == 0 && At(10, 16) == sea && At(21, 15) == sea && At(16, 21) == sea && At(16, 16) == pink && At(16, 23) == 0);
                pen.OutlineColor = null;
                pen.Use(PaintTool.Square); pen.Drag((0, 28), (3, 31));
                Check("paint: no outline", At(0, 28) == pink && At(3, 31) == pink);
                pen.Pick(0, 28, 4, 4);
                pen.Drag((1, 29), (11, 29));
                Check("paint: what's picked can be moved", At(0, 28) == 0 && At(10, 28) == pink && At(13, 31) == pink && pen.Picked is { X: 10, Y: 28, Width: 4 });
                // Over something else and away again: that comes wall.
                uint under = At(16, 16);
                pen.Drag((11, 29), (17, 17)); pen.Drag((17, 17), (2, 4));
                Check("paint: what was under it comes back", At(16, 16) == under && At(10, 16) == sea && At(1, 3) == pink);
                pen.Copy();
                pen.DeletePart();
                Check("paint: deleting the picked part", pen.Picked == null && At(1, 3) == 0);
                pen.FillColor = 0x30A848; pen.Use(PaintTool.Fill); pen.Drag((16, 16), (16, 16));
                int had = Count(pink);
                pen.Paste();
                Check("paint: pasting puts it in the middle, picked", pen.Picked is { X: 14, Y: 14, Width: 4, Height: 4 } && Count(pink) == had + 16);
                tab.Undo();
                Check("paint: undo lets go of it", pen.Picked == null && Count(pink) == had);
                pen.FillColor = null; pen.Use(PaintTool.Fill); pen.Drag((16, 16), (16, 16));
                Check("paint: filling with no color makes a hole", At(16, 16) == 0 && At(10, 16) == sea);
                pen.Use(PaintTool.Pick); pen.Drag((10, 16), (10, 16));
                Check("paint: taking a color from the picture", pen.FillColor == (sea & 0xFFFFFF) && pen.Tool == PaintTool.Fill);
                pen.Use(PaintTool.Text); pen.Number = 12;
                int blues = Count(sea);
                pen.Write("Hi", 1, 1);
                Check("paint: text becomes pixels", Count(sea) > blues + 10 && pen.Picked is { X: 1, Y: 1 } && Now().Pixels.All(p => p >> 24 is 0 or 255));
                pen.Use(PaintTool.Brush);
                var was = Now();
                pen.Flip(true);
                Check("paint: upside down", Enumerable.Range(0, 32).All(x => Now().Pixels[x] == was.Pixels[31 * 32 + x]));
                double z = pen.Zoom;
                pen.ZoomBy(true); double closer = pen.Zoom; pen.ZoomBy(false);
                Check($"paint: zooming ({z}, {closer}, {pen.Zoom})", closer > z && pen.Zoom < closer);

                // A plain backdrop becomes a picture, and the picked part stays while it's moved.
                tab.GameView.ShowPage(2);
                win.UpdateLayout();
                var wall = tab.GameView.BackdropPage.Paint;
                wall.FillColor = 0x2880E0; wall.OutlineColor = null;
                wall.Use(PaintTool.Square); wall.Drag((0, 0), (9, 9));
                wall.Pick(0, 0, 10, 10); wall.Drag((5, 5), (105, 55));
                var pic = tab.Project.Backdrops[0].Image;
                Check("paint: backdrops too", pic != null && pic.Pixels[50 * 256 + 100] == sea && pic.Pixels[59 * 256 + 109] == sea && wall.Picked is { X: 100, Y: 50 });
            }

            // ---- the main color
            {
                foreach (var dark in new[] { "Light", "Dark" })
                    for (int i = 0; i < 60; i++)
                    {
                        var set = new AppSettings { Look = dark, MainColor = $"#{ColorPicker.FromHsv(i / 60.0, i % 3 / 2.0, i % 5 / 4.0):X6}" };
                        Theme.Apply(set);
                        if (Theme.Contrast(Theme.Main.Color, Theme.OnMain.Color) < 2 || Theme.Contrast(Theme.MainInk.Color, Theme.Dark ? System.Windows.Media.Color.FromRgb(0x1E, 0x1E, 0x1E) : System.Windows.Media.Colors.White) < 3) Check($"main color: {set.MainColor} can be read in {dark}", false);
                    }
                Theme.Apply(AppSettings.Current);
                Check("main color: words on it can always be read", true);
                bool same = true;
                for (int i = 0; i < 500; i++) { uint rgb = (uint)(i * 33554 + i * 7) & 0xFFFFFF; var (h, sat, v) = ColorPicker.ToHsv(rgb); if (ColorPicker.FromHsv(h, sat, v) != rgb) same = false; }
                Check("main color: the sliders give back the same color", same);
                Check("main color: old settings", new AppSettings { Accent = "#FFA200" }.Checked() is { MainColor: "#FF4C4C", Accent: null } && new AppSettings { Accent = "#2F86E8" }.Checked().MainColor == "#2F86E8" && new AppSettings { MainColor = "nonsense" }.Checked().MainColor == "#FF4C4C");
            }

            // ---- deleting a sound that's playing (a silent one, so the test makes no noise)
            byte[] Quiet(int rate) => AudioTools.ToWav(new Audio(new[] { new short[rate * 20] }, rate));
            void Sounds()
            {
                var g = Blank("Sounds");
                g.Sounds.Add(new GameSound { Name = "long", Wav = Quiet(8000) });
                g.Sounds.Add(new GameSound { Name = "other", Wav = Quiet(11025) });
                tab.Load(g, null);
                tab.GameView.ShowPage(3);
                win.UpdateLayout();
                tab.GameView.SoundPage.Refresh(0);
                tab.GameView.SoundPage.Play();
            }
            bool speakers = true;
            try { Sounds(); } catch (NAudio.MmException) { speakers = false; } // a computer without sound
            if (speakers)
            {
                bool before = AudioPlayer.IsPlaying;
                tab.GameView.SoundPage.Remove(1);
                Check("sounds: deleting another sound lets this one play on", before && AudioPlayer.IsPlaying);
                tab.GameView.SoundPage.Remove(0);
                Check("sounds: deleting the sound that's playing stops it", !AudioPlayer.IsPlaying && tab.Project.Sounds.Count == 0);
                Sounds();
                before = AudioPlayer.IsPlaying;
                tab.Load(Blank("Next"), null);
                Until(() => !AudioPlayer.IsPlaying);
                Check("sounds: opening another game stops it", before && !AudioPlayer.IsPlaying);
            }

            // ---- the sound editor
            Audio Snd(params short[] s) => new(new[] { s }, 8000);
            short[] Fx(Audio a, SoundEffect fx, int from, int to) => SoundEdits.Apply(a, fx, from, to).Sound.Channels[0];
            var five = Snd(1000, 2000, 3000, 4000, 5000);
            Check("sound effects: louder, softer, mute and backwards change only the part", Fx(five, SoundEffect.Louder, 1, 3).SequenceEqual(new short[] { 1000, 2500, 3750, 4000, 5000 }) && Fx(five, SoundEffect.Softer, 4, 5).SequenceEqual(new short[] { 1000, 2000, 3000, 4000, 4000 })
                && Fx(five, SoundEffect.Mute, 0, 2).SequenceEqual(new short[] { 0, 0, 3000, 4000, 5000 }) && Fx(five, SoundEffect.Reverse, 1, 5).SequenceEqual(new short[] { 1000, 5000, 4000, 3000, 2000 }) && five.Channels[0][1] == 2000);
            Check("sound effects: louder doesn't wrap around", Fx(Snd(30000, -30000), SoundEffect.Louder, 0, 2).SequenceEqual(new short[] { 32767, -32768 }));
            var flat = Snd(Enumerable.Repeat((short)8000, 101).ToArray());
            Check("sound effects: fades", Fx(flat, SoundEffect.FadeIn, 0, 101) is var fi && fi[0] == 0 && fi[50] == 4000 && fi[100] == 8000 && Fx(flat, SoundEffect.FadeOut, 0, 101) is var fo && fo[0] == 8000 && fo[50] == 4000 && fo[100] == 0);
            var tone = Snd(Enumerable.Range(0, 8000).Select(i => (short)(10000 * Math.Sin(2 * Math.PI * 200 * i / 8000))).ToArray());
            int Ups(short[] s) => Enumerable.Range(1, s.Length - 1).Count(i => s[i - 1] < 0 && s[i] >= 0);
            var fast = SoundEdits.Apply(tone, SoundEffect.Faster, 0, 8000); var slow = SoundEdits.Apply(tone, SoundEffect.Slower, 4000, 8000);
            Check("sound effects: faster and slower", fast.Sound.Length == 6400 && fast.End == 6400 && Math.Abs(Ups(fast.Sound.Channels[0]) - Ups(tone.Channels[0])) <= 1 && slow.Sound.Length == 9000 && slow.End == 9000);
            var robot = Fx(tone, SoundEffect.Robot, 0, 8000);
            Check("sound effects: robot is as loud as before, but different", robot.Length == 8000 && Math.Abs(robot.Max(x => Math.Abs((int)x)) - 10000) < 100 && !robot.SequenceEqual(tone.Channels[0]));
            var echo = Fx(Snd(new short[] { 20000 }.Concat(new short[99]).ToArray()), SoundEffect.Echo, 0, 100);
            Check("sound effects: echo", echo.Length == 6100 && echo[0] == 20000 && echo[2000] == 9000 && echo[4000] == 4050 && echo[6000] is 1822 or 1823 && echo[1000] == 0);
            {
                var g = Blank("Edit");
                g.Sounds.Add(new GameSound { Name = "voice", Wav = AudioTools.ToWav(tone) });
                g.Sounds.Add(new GameSound { Name = "other", Wav = Quiet(8000) });
                tab.Load(g, null);
                tab.GameView.ShowPage(3);
                win.UpdateLayout();
                var page = tab.GameView.SoundPage;
                page.Refresh(0);
                win.UpdateLayout();
                var ed = page.Editor; var wave = ed.Wave;
                int Len() => tab.Project.Sounds[0].Audio.Length;
                bool Same() => tab.Project.Sounds[0].Audio.Channels[0].SequenceEqual(tone.Channels[0]);
                double wide = wave.ActualWidth;
                wave.Press(wide * .75); wave.DragTo(wide * .25);
                Check($"sound editor: dragging picks a part ({wave.From}-{wave.To} of {Len()})", wide > 200 && wave.From is > 1980 and < 2020 && wave.To is > 5980 and < 6020);
                wave.Release(wide * .25);
                bool kept = wave.To - wave.From > 3900;
                wave.Press(wide * .5); wave.DragTo(wide * .5 + 2); wave.Release(wide * .5 + 2);
                Check("sound editor: the part stays picked after dragging, and when it's clicked", kept && wave.To - wave.From > 3900);
                wave.Press(wide * .9); wave.Release(wide * .9);
                Check("sound editor: a click next to the part picks nothing", wave.From == -1 && wave.To == -1);
                wave.Press(wide * .4); wave.Release(wide * .4);
                Check("sound editor: a click picks the whole sound", wave.From == 0 && wave.To == 8000);
                // This event goes to each element by itself, so the window gets it with the button as its source.
                void ClickInWindow(UIElement on) => win.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = on });
                ClickInWindow(Buttons(ed).First());
                bool still = wave.To == 8000;
                ClickInWindow(wave);
                still &= wave.To == 8000;
                ClickInWindow(ed);
                Check("sound editor: a click off the wave picks nothing, but buttons keep it", still && wave.From == -1);
                wave.Pick(2000, 6000);
                ed.Copy(); ed.DeletePart();
                Check("sound editor: deletes the part", Len() == 4000 && wave.From == 2000 && wave.To == 2000);
                ed.Paste();
                Check("sound editor: pastes it back where it was", wave.To - wave.From == 4000 && Same());
                tab.Undo();
                bool undone = Len() == 4000;
                tab.Undo();
                bool twice = Same();
                tab.Redo();
                Check("sound editor: undo and redo", undone && twice && Len() == 4000);
                tab.Undo();
                wave.Clear();
                var idle = new List<SoundEffect>();
                foreach (var fx in Enum.GetValues<SoundEffect>())
                {
                    ed.Effect(fx);
                    if (Same()) idle.Add(fx);
                    tab.Undo();
                    if (!Same()) idle.Add(fx);
                }
                Check("sound editor: every effect changes the sound, and undo takes it back " + string.Join(", ", idle), idle.Count == 0);
                page.Refresh(1);
                wave.Pick(5, 50);
                page.Refresh(0);
                Check("sound editor: another sound starts with nothing picked", wave.From == -1 && wave.To == -1);
                if (speakers)
                {
                    // Silent from here on.
                    ed.Effect(SoundEffect.Mute);
                    wave.Pick(1000, 8000); ed.Play();
                    bool on = ed.Playing && AudioPlayer.IsPlaying;
                    ed.Effect(SoundEffect.Faster);
                    Check("sound editor: editing stops the sound", on && !ed.Playing && !AudioPlayer.IsPlaying);
                    ed.Play(); page.Refresh(1);
                    Check("sound editor: picking another sound stops this one", !ed.Playing && !AudioPlayer.IsPlaying);
                    page.Refresh(0); ed.Play();
                    Until(() => !ed.Playing);
                    Check("sound editor: the play button comes back at the end", !ed.Playing && wave.Head == -1);
                }
                wave.Pick(0, Len()); ed.DeletePart();
                Check("sound editor: deleting everything takes the sound away", tab.Project.Sounds.Count == 1 && tab.Project.Sounds[0].Name == "other");
                tab.Undo();
                Check("sound editor: and undo brings it back", tab.Project.Sounds.Count == 2);
            }

            // ---- the window
            var w = new PictureWindow(null, new PicturePick(gif, PictureUse.Costume, null, 100_000), "ball.gif", 2, 100_000) { ShowActivated = false, Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual };
            w.Show();
            Until(() => w.IsLoaded);
            w.UpdateLayout();
            var view = w.Part;
            var size = view.RenderSize;
            double scale = Math.Min((size.Width - 40) / 160, (size.Height - 40) / 120);
            Point V(double x, double y) => new((size.Width - 160 * scale) / 2 + x * scale, (size.Height - 120 * scale) / 2 + y * scale);
            view.Press(V(80, 60)); view.Drag(V(30, 110));
            Check("picture window: dragging the marker moves the center", w.Pick.Center == (30, 110) && w.Pick.Crop == new Int32Rect(0, 0, 160, 120));
            view.Press(V(160, 120)); view.Drag(V(100, 100));
            Check("picture window: dragging a corner makes the box smaller", w.Pick.Crop == new Int32Rect(0, 0, 100, 100) && w.Pick.OutSize == (64, 64));
            view.Press(V(60, 50)); view.Drag(V(90, 60));
            Check("picture window: dragging inside moves the box", w.Pick.Crop == new Int32Rect(30, 10, 100, 100));
            view.Press(V(10, 10)); view.Drag(V(50, 40));
            Check("picture window: dragging outside makes a new box", w.Pick.Crop == new Int32Rect(10, 10, 40, 30));
            w.Close();
        }
        finally { win.BlockGame.Load(Blank("My Game"), null); win.Close(); } // nothing to save, so closing doesn't ask
    }

    /// <summary>Touching and the edges use the picture's real place.</summary>
    static void EdgeTest(Action<string, bool> Check)
    {
        var r = new Rig("high", "low");
        r.S.Costumes.Clear();
        r.S.Costumes.Add(Costume.From("post", Fill(16, 32, (_, _) => 0xFFFF0000), (8, 32)));
        r.S.Scripts.Add(Script(0, 0, B("start"),
            B("goto", 0, -90), new Block { Op = "if", Inputs = { new BlockInput { Block = B("touching", "edge") } }, Inside = { new() { B("setvar", "low", 1) } } },
            B("goto", 0, 70), new Block { Op = "if", Inputs = { new BlockInput { Block = B("touching", "edge") } }, Inside = { new() { B("setvar", "high", 1) } } }));
        r.Go(15);
        Check("center: the edge is touched by the picture, not the center", r.Var(0) == 1 && r.Var(1) == 0);
    }
}
