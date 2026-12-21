using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Library;

namespace NitroBlocks.Services;

/// <summary>
/// The sprite and sound libraries, and recording a sound. The recording is fed by a made-up microphone (a tone made
/// here), so the test never turns on the PC's real microphone, and library sounds are "played" into the test, not the
/// speakers.
/// </summary>
static class SelfTestLibrary
{
    /// <summary>A pretend microphone: a 330 Hz hum that gets louder, in 30 ms pieces, like a real one.</summary>
    sealed class FakeMic : ISoundInput
    {
        public static int Made, Open;
        System.Threading.Timer? _timer;
        long _at;
        public int Rate => 22050;
        public event Action<short[]>? Heard;
        public FakeMic() { Made++; }
        public void Start()
        {
            Open++;
            _timer = new System.Threading.Timer(_ =>
            {
                var s = new short[Rate * 30 / 1000];
                for (int i = 0; i < s.Length; i++, _at++) s[i] = (short)(Math.Sin(_at * 2 * Math.PI * 330 / Rate) * 12000 * Math.Min(1, 0.3 + (_at % Rate) / (double)Rate));
                Heard?.Invoke(s);
            }, null, 0, 30);
        }
        public void Stop() { _timer?.Dispose(); _timer = null; }
        public void Dispose() { if (_timer != null) Open--; Stop(); }
    }

    static void Pump(int ms = 0)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var f = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => f.Continue = false));
            Dispatcher.PushFrame(f);
            if (ms > 0) System.Threading.Thread.Sleep(5);
        } while (clock.ElapsedMilliseconds < ms);
    }

    public static void Run(Action<string, bool> Check)
    {
        // ---------------- the pictures: every look, drawn and ready for the DS
        var sprites = SpriteLibrary.All;
        int looks = sprites.Sum(s => s.Looks.Count);
        var bad = new List<string>();
        foreach (var s in sprites)
            for (int i = 0; i < s.Looks.Count; i++)
            {
                var img = s.Picture(i);
                int solid = img.Pixels.Count(p => p >> 24 == 0xFF), clear = img.Pixels.Count(p => p >> 24 == 0), colors = img.Pixels.Where(p => p >> 24 != 0).Distinct().Count();
                if (img.Width != s.Size || img.Height != s.Size || solid + clear != img.Pixels.Length || solid < img.Pixels.Length / 10 || colors < 3) bad.Add($"{s.Looks[i].Name} ({img.Width}x{img.Height}, {solid} solid, {colors} colors)");
            }
        var cats = SpriteLibrary.Categories.Select(c => (c, sprites.Count(s => s.Category == c))).ToList();
        Check($"library: {sprites.Count} sprites with {looks} costumes in {string.Join(", ", cats.Select(c => $"{c.c} {c.Item2}"))}; every picture is 32 or 64 square, solid or see-through, with color ({(bad.Count == 0 ? "all" : string.Join("; ", bad.Take(5)))})",
            sprites.Count >= 90 && looks >= 150 && cats.All(c => c.Item2 >= 6) && bad.Count == 0);
        var spriteNames = sprites.Select(s => s.Name).ToList();
        var lookNames = sprites.SelectMany(s => s.Looks.Count > 1 ? s.Looks.Select(l => l.Name) : new[] { s.Name }).ToList();
        Check($"library: the {spriteNames.Count} sprite names are all different, so are the {lookNames.Count} costume names, and animated ones have a different picture for each step",
            spriteNames.Distinct().Count() == spriteNames.Count && lookNames.Distinct().Count() == lookNames.Count && sprites.Where(s => s.Looks.Count > 1).All(s => Enumerable.Range(1, s.Looks.Count - 1).All(i => !s.Picture(i).Pixels.SequenceEqual(s.Picture(i - 1).Pixels))));
        // The same picture every time (drawn by code, not by chance), whatever language Windows is set to.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        bool same;
        try { same = Art.Render(64, 64, a => a.Shape("M10.5,10 L54.5,10 L32,54.5 Z", 0xE04848)).Pixels.Count(p => p != 0) > 600; }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        Check("library: pictures draw the same with a German Windows (where 10,5 means 10.5)", same);

        // ---------------- the sounds
        var sounds = SoundLibrary.All;
        var badSounds = new List<string>();
        foreach (var s in sounds)
        {
            var a = s.Audio;
            var x = a.Channels[0];
            double peak = x.Max(v => Math.Abs((int)v)) / 32768.0;
            if (a.Channels.Length != 1 || a.Rate > 22050 || a.Length < a.Rate / 50 || s.Seconds > 12 || peak < 0.3 || peak > 0.95 || Math.Abs((int)x[0]) > 400 || Math.Abs((int)x[^1]) > 400 || x.Any(v => v == short.MinValue)) badSounds.Add($"{s.Name} ({s.Seconds:0.00} s, peak {peak:0.00}, starts {x[0]})");
        }
        var scats = SoundLibrary.Categories.Select(c => (c, sounds.Count(s => s.Category == c))).ToList();
        long kb = sounds.Sum(s => (long)GameSound.BytesAt(s.Audio, s.Rate)) / 1024;
        Check($"library: {sounds.Count} sounds in {string.Join(", ", scats.Select(c => $"{c.c} {c.Item2}"))} ({kb} KB in a game if all were used); every one is mono, up to 22,050 a second and 12 s, loud enough, and starts and ends quietly ({(badSounds.Count == 0 ? "all" : string.Join("; ", badSounds.Take(5)))})",
            sounds.Count >= 90 && scats.All(c => c.Item2 >= 6) && badSounds.Count == 0 && sounds.Select(s => s.Name).Distinct().Count() == sounds.Count);
        var notes = new[] { "Piano C", "Piano D", "Piano E", "Piano G", "Piano C2" }.Select(n => Pitch(sounds.First(s => s.Name == n).Audio)).ToArray();
        Check($"library: the piano notes are in tune: {string.Join(", ", notes.Select(f => $"{f:0} Hz"))} (C 262, D 294, E 330, G 392, high C 523)",
            Near(notes[0], 261.6) && Near(notes[1], 293.7) && Near(notes[2], 329.6) && Near(notes[3], 392) && Near(notes[4], 523.3));

        // ---------------- choosing from the library, in the Studio
        var played = new List<string>();
        LibraryWindow.PlayHook = a => played.Add(a.Length.ToString());
        RecordWindow.FakeInput = () => new FakeMic();
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1400, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            tab.Load(SampleGames.Starter(), null);
            win.Tabs.SelectedItem = tab;
            var view = tab.GameView;
            Pump();
            int before = tab.Project.Sprites.Count;

            // The add-sprite menu has the library first.
            view.HoverAddSpriteForTest(); Pump();
            var menu = view.AddSpriteMenuForTest!;
            var items = menu.Items.OfType<MenuItem>().Where(i => i.IsEnabled).Select(i => (string)i.Header).ToList();
            var fromLibrary = menu.Items.OfType<MenuItem>().First(i => i.Header as string == "Choose from the library…");
            menu.IsOpen = false;
            Check($"library: the add-sprite menu has \"Choose from the library…\" first under 2D sprite ({string.Join(" | ", items.Take(3))})", items.FirstOrDefault() == "Choose from the library…");

            string seen = "";
            LibraryWindow.Shown = w =>
            {
                int all = w.TilesForTest;
                w.CategoryForTest("Animals"); Pump();
                int animals = w.TilesForTest;
                w.CategoryForTest("All");
                w.SearchForTest("do"); Pump();
                var found = w.NamesForTest;
                w.SearchForTest(""); Pump();
                SelfTestCommunity.Picture(w, "library-sprites");
                w.SearchForTest("zzz"); Pump();
                int none = w.TilesForTest;
                w.SearchForTest(""); w.CategoryForTest("Animals"); Pump();
                w.HoverForTest(0, 1); Pump();
                SelfTestCommunity.Picture(w, "library-sprites-animals");
                seen = $"{all} tiles, Animals {animals}, \"do\" finds {string.Join("/", found)}, \"zzz\" {none}";
                w.ChooseForTest("Dog");
            };
            fromLibrary.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            var dog = tab.Project.Sprites.LastOrDefault();
            Check($"library: Choose a Sprite shows every sprite ({seen}) and adds Dog with its {dog?.Costumes.Count} costumes ({string.Join(", ", dog?.Costumes.Select(c => c.Name) ?? [])}), no code, picked, on the Costumes page",
                seen.StartsWith($"{sprites.Count} tiles, Animals {sprites.Count(s => s.Category == "Animals")}, \"do\" finds Dog/Donut/Door") && seen.EndsWith("\"zzz\" 0")
                && tab.Project.Sprites.Count == before + 1 && dog?.Name == "Dog" && dog.Costumes.Select(c => c.Name).SequenceEqual(new[] { "Dog walk 1", "Dog walk 2", "Dog bark" }) && dog.Scripts.Count == 0
                && tab.Sprite == dog && view.PageForTest == 1);

            // A costume for the sprite that's picked.
            var ways = view.CostumePage.WaysForTest;
            LibraryWindow.Shown = w => { w.CategoryForTest("Things"); Pump(); SelfTestCommunity.Picture(w, "library-costumes"); w.ChooseForTest("Star"); };
            view.CostumePage.WayForTest("Choose from the library…"); Pump();
            Check($"library: the Costumes page's add button has it too ({string.Join(" | ", ways)}), and Star becomes Dog's 4th costume ({string.Join(", ", dog!.Costumes.Select(c => c.Name))})",
                ways.FirstOrDefault() == "Choose from the library…" && dog.Costumes.Count == 4 && dog.Costumes[3].Name == "Star" && dog.Costumes[3].Image.Width == 32);
            tab.Undo(); Pump();
            tab.Undo(); Pump();
            Check($"library: undo takes the costume, then the sprite, away again ({tab.Project.Sprites.Count} sprites)", tab.Project.Sprites.Count == before);

            // Closing it adds nothing.
            LibraryWindow.Shown = w => w.Close();
            view.CostumePage.WayForTest("Choose from the library…"); Pump();
            Check($"library: closing the window adds nothing ({tab.Sprite.Costumes.Count} costumes)", tab.Sprite.Costumes.Count == SampleGames.Starter().Sprites[1].Costumes.Count);

            // ---------------- sounds from the library
            var soundWays = view.SoundPage.WaysForTest;
            int sBefore = tab.Project.Sounds.Count;
            string sseen = "";
            LibraryWindow.Shown = w =>
            {
                w.CategoryForTest("Drums"); Pump();
                int drums = w.TilesForTest;
                w.PlayForTest("Kick");
                w.PlayForTest("Kick");   // the second click stops it
                w.PlayForTest("Coin");
                w.CategoryForTest("All"); Pump();
                SelfTestCommunity.Picture(w, "library-sounds");
                sseen = $"Drums {drums}, played {played.Count}";
                w.ChooseForTest("Power Up");
            };
            view.SoundPage.WayForTest("Choose from the library…"); Pump();
            var added = tab.Project.Sounds.LastOrDefault();
            Check($"library: the Sounds page has \"Choose from the library…\" and \"Record a sound…\" ({string.Join(" | ", soundWays)}); a sound plays from its tile ({sseen}) and Power Up is added ({added?.Name}, {added?.Audio.Seconds:0.00} s)",
                soundWays.Take(2).SequenceEqual(new[] { "Choose from the library…", "Record a sound…" }) && sseen == $"Drums {sounds.Count(s => s.Category == "Drums")}, played 2"
                && tab.Project.Sounds.Count == sBefore + 1 && added?.Name == "Power Up" && added.Audio.Length > 0);

            // ---------------- recording (with the pretend microphone)
            FakeMic.Made = 0;
            string r1 = "", r2 = "", r3 = "", r4 = "";
            double meter = 0;
            int heard1 = 0;
            RecordWindow.Shown = w =>
            {
                Pump(150); w.UpdateForTest();
                meter = w.MeterForTest;
                r1 = string.Join("/", w.ButtonsForTest) + " · " + w.SayForTest;
                // Too short: nothing to keep.
                w.RecordForTest(); w.StopForTest();
                r2 = string.Join("/", w.ButtonsForTest) + " · " + w.SayForTest;
                // A real one, 1.2 s, then again (Re-record), 1 s.
                w.RecordForTest(); Pump(600); w.UpdateForTest();
                SelfTestCommunity.Picture(w, "record-recording");
                Pump(600);
                w.StopForTest();
                heard1 = w.HeardForTest;
                r3 = string.Join("/", w.ButtonsForTest);
                w.RerecordForTest();
                w.RecordForTest(); Pump(1000); w.StopForTest();
                int heard = w.HeardForTest;
                w.CutForTest(0.25, 0.75);
                w.DragHandleForTest(true, 0.2);
                Pump();
                SelfTestCommunity.Picture(w, "record-trim");
                r4 = $"{heard}";
                w.SaveForTest();
            };
            view.SoundPage.WayForTest("Record a sound…"); Pump();
            var rec = tab.Project.Sounds.LastOrDefault();
            int got = int.Parse(r4 == "" ? "0" : r4);
            double want = got * 0.55;
            Check($"record: the window opens on the pretend microphone ({FakeMic.Made} made, none of the PC's), the bar shows the sound ({meter:0.00}) and there's a Record button ({r1})",
                FakeMic.Made == 1 && meter > 0.2 && r1.StartsWith("Record · "));
            Check($"record: stopping straight away keeps nothing ({r2})", r2.StartsWith("Record · That was too short"));
            Check($"record: after 1.2 s ({heard1} samples) it shows Play, Re-record and Save ({r3})", heard1 > 22050 && heard1 < 22050 * 2 && r3 == "Play/Re-record/Save");
            Check($"record: Re-record, 1 s ({got} samples), handles moved to 20 %–75 %: the sound added is that part ({rec?.Name}, {rec?.Audio.Length} samples, about {want:0}), mono, 22,050 a second",
                rec?.Name == "recording" && rec.Audio.Channels.Length == 1 && rec.Audio.Rate == 22050 && Math.Abs(rec.Audio.Length - want) < 200 && got > 18000);
            Check($"record: the microphone is closed again when the window closes ({FakeMic.Open} open)", FakeMic.Open == 0);

            // The game builds with the library's things in it.
            tab.Load(SampleGames.Starter(), null); Pump();
            var p = tab.Project;
            foreach (var n in new[] { "Cat", "Juno", "Coin", "Dragon" }) p.Sprites.Add(sprites.First(s => s.Name == n).MakeSprite());
            foreach (var n in new[] { "Jump", "Coin", "Happy Loop" }) p.Sounds.Add(sounds.First(s => s.Name == n).MakeSound());
            var built = GameBuilder.Build(p);
            Check($"library: a game with Cat, Juno, Coin, Dragon and three library sounds builds ({built.Rom.Length / 1024} KB, {built.Warnings.Count} warnings)", built.Rom.Length > 0 && built.Warnings.Count == 0);
            tab.Load(SampleGames.Starter(), null);
        }
        finally
        {
            LibraryWindow.Shown = null; LibraryWindow.PlayHook = null;
            RecordWindow.Shown = null; RecordWindow.FakeInput = null;
            win.Close();
        }
    }

    static bool Near(double f, double want) => Math.Abs(f / want - 1) < 0.02;

    /// <summary>The note's pitch, from how far apart its repeats are (autocorrelation), in the first part of it.</summary>
    static double Pitch(Audio a)
    {
        var x = a.Channels[0];
        int n = Math.Min(x.Length, a.Rate / 4), lo = a.Rate / 1000, hi = a.Rate / 100;
        var c = new double[hi + 1];
        for (int lag = lo; lag <= hi; lag++)
            for (int i = 0; i + lag < n; i++) c[lag] += x[i] * (double)x[i + lag];
        // The first repeat that's nearly as strong as the strongest (later ones are the same note an octave down).
        double most = c.Skip(lo).Max();
        for (int lag = lo + 1; lag < hi; lag++)
            if (c[lag] > most * 0.85 && c[lag] >= c[lag - 1] && c[lag] >= c[lag + 1])
            {
                double d = c[lag - 1] - 2 * c[lag] + c[lag + 1], shift = d == 0 ? 0 : 0.5 * (c[lag - 1] - c[lag + 1]) / d;
                return a.Rate / (lag + shift);
            }
        return 0;
    }
}
