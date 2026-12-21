using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NitroBlocks.Services;

namespace NitroBlocks;

public partial class App : Application
{
    /// <summary>While the tests run nobody can answer a question box: "save?" is answered No and written down here, so the test can't wait forever.</summary>
    internal static bool Testing;
    internal static readonly List<string> Unanswered = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        HighlightingSetup.Register();
        Theme.WatchWindows();
        WheelOnSliders();

        bool telling = false;
        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            if (AppSettings.ReadOnly) { Console.Error.WriteLine(ex.Exception); Shutdown(3); return; } // a test run
            if (telling) return; // one box at a time: an error while drawing comes back again and again
            telling = true;
            MessageBox.Show(ex.Exception.ToString(), "NitroBlocks Studio - unexpected error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            telling = false;
        };

        // Command line: files to open, plus test-only flags --screenshot <png> and --select <tab index>.
        string? screenshot = null;
        int? select = null;
        string? romSelect = null;
        bool romFolders = false;
        string? imageSelect = null;
        (string Kind, string File)? convert = null;
        string? romOpen = null;
        bool emuRun = false;
        string? soundPart = null; // a sound to show with a part picked, for screenshots
        int page = 0, sprite = -1;
        string? category = null;
        bool showCode = false;
        (string Program, string Place)? code = null; // --code arm9 <address, name or ->
        double wait = 1.5;
        string? look = null; // --look Dark:Scale=120:ToolIconSize=24, for pictures of the settings; "later:" changes them after the window opened
        int settingsPage = -1, guide = -1;
        bool exampleMod = false, new3D = false;
        int players = 1; // --players 3: that many DSes run the game
        string? finder = null, debugger = null;
        var files = new List<string>();
        for (int i = 0; i < e.Args.Length; i++)
        {
            var a = e.Args[i];
            if (a == "--selftest" && i + 1 < e.Args.Length)
            {
                AppSettings.ReadOnly = true;
                Testing = true;
                ShutdownMode = ShutdownMode.OnExplicitShutdown; // closing the test window mustn't end the app with "all fine"
                bool ok = SelfTest.Run(e.Args[++i]);
                Shutdown(ok ? 0 : 1);
                return;
            }
            if (a == "--debugtest" && i + 1 < e.Args.Length)
            {
                // --debugtest <log>: only the memory finder's and debugger's tests.
                AppSettings.ReadOnly = true;
                Testing = true;
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                using var log = new System.IO.StreamWriter(e.Args[i + 1]) { AutoFlush = true };
                if (Array.IndexOf(e.Args, "--look") is var wear and >= 0) Wear(e.Args[wear + 1]);
                try { if (e.Args.Contains("--arranged")) SelfTestGame.Arranged((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--touch")) SelfTestGame.Touch((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--loud")) SelfTestGame.Loud((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--controls")) SelfTestGame.Controls((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--models")) SelfTestGame.Uploads((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), System.IO.Directory.CreateTempSubdirectory("nbtest").FullName); else if (e.Args.Contains("--flicker")) SelfTestGame.Flicker((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--rotate")) SelfTestGame.Rotations((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--sizes")) SelfTestGame.Sizes((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--card")) SelfTestGame.MemoryCards((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--words")) { foreach (int n in new[] { 1, 2, 3 }) foreach (double h in new[] { 0.002, 0.01 }) SelfTestGame.SpokenWords((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), Environment.GetEnvironmentVariable("NB_WORDS") ?? "", n, h); } else if (e.Args.Contains("--mic")) SelfTestGame.Microphone((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--folder")) SelfTestGame.CardFolders((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--explorer")) SelfTestGame.ExplorerApp((name, ok) => { log.WriteLine((ok ? "PASS  " : "FAIL  ") + name); log.Flush(); }); else if (e.Args.Contains("--newgames")) SelfTestGame.NewBlockGames((name, ok) => { log.WriteLine((ok ? "PASS  " : "FAIL  ") + name); log.Flush(); }); else if (e.Args.Contains("--together")) SelfTestGame.Together((name, ok) => { log.WriteLine((ok ? "PASS  " : "FAIL  ") + name); log.Flush(); }); else if (e.Args.Contains("--console")) SelfTestGame.Console((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--finish")) SelfTestGame.Finish((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--net")) SelfTestGame.Net((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--mods")) SelfTestGame.Mods((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--addons")) SelfTestGame.Addons((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--worlds")) SelfTestGame.Worlds((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--anim")) SelfTestGame.Animations((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--workbench")) SelfTestGame.Workbench((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--big")) SelfTestGame.BigCostumes((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--sense")) SelfTestGame.Sensing((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--blocks")) SelfTestGame.AllBlocks((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--musicpic")) SelfTestGame.MusicPictureGame((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--musicpic") + 1]); else if (e.Args.Contains("--island")) SelfTestGame.IslandForTest((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--bones")) SelfTestGame.Bones((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--kinds")) SelfTestGame.SpriteKinds((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--picfiles")) SelfTestGame.PictureFiles((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--picfiles") + 1]); else if (e.Args.Contains("--room8")) SelfTestGame.Room8Probe((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--room8") + 1], int.Parse(e.Args[Array.IndexOf(e.Args, "--room8") + 2])); else if (e.Args.Contains("--library")) SelfTestLibrary.Run((name, ok) => { log.WriteLine((ok ? "PASS  " : "FAIL  ") + name); log.Flush(); }); else if (e.Args.Contains("--community")) SelfTestCommunity.Run((name, ok) => { log.WriteLine((ok ? "PASS  " : "FAIL  ") + name); log.Flush(); }); else if (e.Args.Contains("--rallyblocks")) SelfTestGame.RallyBlocks((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--rally")) SelfTestGame.Rally((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), int.Parse(e.Args[Array.IndexOf(e.Args, "--rally") + 1])); else if (e.Args.Contains("--everything")) SelfTestGame.EverythingGame((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--sections")) SelfTestGame.Sections((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--stream")) SelfTestGame.Streaming((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--explorer-music")) SelfTestGame.ExplorerMusic((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--explorer-music") + 1], e.Args[Array.IndexOf(e.Args, "--explorer-music") + 2]); else if (e.Args.Contains("--music-covers")) SelfTestGame.MusicCovers((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--music-covers") + 1]); else if (e.Args.Contains("--music")) SelfTestGame.Music((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name), e.Args[Array.IndexOf(e.Args, "--music") + 1]); else if (e.Args.Contains("--explorer-profile")) SelfTestGame.ExplorerProfile((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--explorer-speed")) { SelfTestGame.ExplorerSpeed((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); SelfTestGame.ExplorerSpeedInApp((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); } else if (e.Args.Contains("--live")) SelfTestGame.Live((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else if (e.Args.Contains("--pictures")) SelfTestGame.Pictures((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); else SelfTestGame.Debugging((name, ok) => log.WriteLine((ok ? "PASS  " : "FAIL  ") + name)); } catch (Exception ex) { log.WriteLine(ex); }
                Shutdown(0);
                return;
            }
            if (a == "--codetest" && i + 1 < e.Args.Length)
            {
                // Only the code viewer's tests, with the pseudocode of everything that went wrong.
                Environment.SetEnvironmentVariable("NB_CODELOG", e.Args[++i]);
                int bad = 0;
                var lines = new List<string>();
                try { SelfTestCode.Run((name, ok) => { lines.Add((ok ? "ok   " : "FAIL ") + name); if (!ok) bad++; }); }
                catch (Exception x) { lines.Add("FAIL " + x); bad++; }
                System.IO.File.WriteAllLines(e.Args[i] + ".txt", lines);
                Shutdown(bad);
                return;
            }
            if (a == "--picture-window" && i + 3 < e.Args.Length)
            {
                // --picture-window <picture> <use> <png>: a picture of the window that asks about pictures.
                AppSettings.ReadOnly = true;
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int at = Array.IndexOf(e.Args, "--look");
                if (at >= 0) Wear(e.Args[at + 1]);
                new MainWindow(); // sets up colors
                if (e.Args[i + 1] == "ball") System.IO.File.WriteAllBytes(e.Args[i + 1] = System.IO.Path.GetTempFileName(), SelfTestGame.BallGif(24));
                var pick = new NitroBlocks.Views.PicturePick(NitroBlocks.Converters.ImageLoader.Load(e.Args[i + 1]), Enum.Parse<NitroBlocks.Views.PictureUse>(e.Args[i + 2], true), null, 131072 * 4);
                if (pick.Use == NitroBlocks.Views.PictureUse.Costume) { pick.SetCrop(0, 10, pick.Width * 0.8, pick.Height - 10); pick.SetCenterAt(0.5, 1); }
                var w2 = new NitroBlocks.Views.PictureWindow(null, pick, "ball.gif", 2, 131072) { ShowActivated = false };
                w2.Show();
                var png = e.Args[i + 3];
                var t2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                t2.Tick += (_, _) => { t2.Stop(); SaveScreenshot(w2, png); Shutdown(0); };
                t2.Start();
                return;
            }
            if (a == "--make-test-rom" && i + 1 < e.Args.Length)
            {
                System.IO.File.WriteAllBytes(e.Args[++i], TestRom.Build());
                Shutdown(0);
                return;
            }
            if (a == "--make-example-mod" && i + 1 < e.Args.Length)
            {
                // --make-example-mod <folder>: the finished game and the mod for it.
                var (game, mod) = SampleGames.ExampleMod();
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(e.Args[i + 1], "Star Catcher.nds"), game);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(e.Args[i + 1], "Star Catcher Cheats.nbmod"), mod.ToBytes());
                Shutdown(0);
                return;
            }
            if (a == "--make-sample-game" && i + 1 < e.Args.Length)
            {
                // --make-sample-game <name.nbgame>: writes the example project and the .nds it builds.
                var game = e.Args.Contains("--first") ? SampleGames.BalloonBlaster() : e.Args.Contains("--paint") ? SampleGames.PaintPad() : e.Args.Contains("--race") ? SampleGames.StarRace() : e.Args.Contains("--hills") ? SampleGames.PlanetHills() : e.Args.Contains("--3d") ? SampleGames.CoinIsland() : SampleGames.StarCatcher();
                System.IO.File.WriteAllBytes(e.Args[i + 1], game.Respace().ToBytes());
                System.IO.File.WriteAllBytes(System.IO.Path.ChangeExtension(e.Args[i + 1], ".nds"), NitroBlocks.Game.GameBuilder.Build(game).Rom);
                Shutdown(0);
                return;
            }
            if (a == "--make-samples" && i + 1 < e.Args.Length)
            {
                // --make-samples <folder>: every example in a folder of its own.
                SampleGames.WriteAll(e.Args[i + 1]);
                Shutdown(0);
                return;
            }
            if (a == "--library-sounds" && i + 1 < e.Args.Length) { NitroBlocks.Library.LibrarySheet.WriteSounds(e.Args[i + 1]); Shutdown(0); return; }
            if (a == "--library-sheet" && i + 1 < e.Args.Length) { NitroBlocks.Library.LibrarySheet.Write(e.Args[i + 1], i + 2 < e.Args.Length ? e.Args[i + 2] : null); Shutdown(0); return; }
            if (a == "--make-testing-games" && i + 1 < e.Args.Length) { TestGames.WriteAll(e.Args[i + 1]); Shutdown(0); return; }
            if (a == "--make-sound-test" && i + 1 < e.Args.Length) { System.IO.File.WriteAllBytes(e.Args[++i], NitroBlocks.Game.GameBuilder.SoundTest()); Shutdown(0); return; }
            if (a == "--make-sample-models" && i + 1 < e.Args.Length) { SampleModels.Write(e.Args[++i]); Shutdown(0); return; }
            if (a == "--model-dialog" && i + 2 < e.Args.Length) { ModelDialogPicture(e.Args[i + 1], e.Args[i + 2]); return; }
            if (a == "--model-check" && i + 2 < e.Args.Length) { SelfTestGame.ModelCheck(e.Args[i + 1], e.Args[i + 2]); Shutdown(0); return; }
            if (a == "--loud-check" && i + 2 < e.Args.Length) { SelfTestGame.LoudCheck(e.Args[i + 1], e.Args.Skip(i + 2)); Shutdown(0); return; }
            if (a == "--model-sheet" && i + 1 < e.Args.Length) { SelfTestGame.ModelSheet(e.Args[++i]); Shutdown(0); return; }
            if (a == "--emu-shot" && i + 3 < e.Args.Length)
            {
                // --emu-shot <rom> <png> <frames>: run a game headless and save both screens.
                // NB_MESSY=1 starts it like a flashcard menu does; NB_KEYS holds buttons down (for hearing sounds).
                var m = new NitroBlocks.Nds.Emu.NdsMachine { MessyBoot = Environment.GetEnvironmentVariable("NB_MESSY") == "1", DsiBoot = Environment.GetEnvironmentVariable("NB_DSI") == "1", DsiMode = Environment.GetEnvironmentVariable("NB_DSI") == "2" };
                m.Boot(System.IO.File.ReadAllBytes(e.Args[i + 1]));
                int frames = int.Parse(e.Args[i + 3]);
                int.TryParse(Environment.GetEnvironmentVariable("NB_KEYS"), out int held);
                var sound = new short[65536];
                int loud = 0;
                for (int f = 0; f < frames; f++)
                {
                    m.Buttons = f % 40 < 20 ? held : 0;
                    m.RunFrame();
                    int n = m.TakeAudio(sound);
                    for (int k = 0; k < n; k++) loud = Math.Max(loud, Math.Abs((int)sound[k]));
                }
                SelfTestEmu.SaveScreens(m, e.Args[i + 2]);
                System.IO.File.WriteAllText(e.Args[i + 2] + ".txt", $"loudest sound: {loud} of 32767");
                Shutdown(m.Crashed(out _) ? 2 : 0);
                return;
            }
            if (a == "--emu-run") emuRun = true;
            else if (a == "--look" && i + 1 < e.Args.Length) look = e.Args[++i];
            else if (a == "--settings" && i + 1 < e.Args.Length) settingsPage = int.Parse(e.Args[++i]);
            else if (a == "--new-3d") new3D = true;
            else if (a == "--example-mod") exampleMod = true;
            else if (a == "--guide" && i + 1 < e.Args.Length) guide = int.Parse(e.Args[++i]);
            else if (a == "--finder" && i + 1 < e.Args.Length) finder = e.Args[++i];
            else if (a == "--debugger" && i + 1 < e.Args.Length) debugger = e.Args[++i];
            else if (a == "--code" && i + 2 < e.Args.Length) { code = (e.Args[i + 1], e.Args[i + 2]); i += 2; }
            else if (a == "--sound-part" && i + 1 < e.Args.Length) soundPart = e.Args[++i];
            else if (a == "--page" && i + 1 < e.Args.Length) page = int.Parse(e.Args[++i]);
            else if (a == "--sprite" && i + 1 < e.Args.Length) sprite = int.Parse(e.Args[++i]);
            else if (a == "--show-code") showCode = true;
            else if (a == "--category" && i + 1 < e.Args.Length) category = e.Args[++i];
            else if (a == "--screenshot" && i + 1 < e.Args.Length) screenshot = e.Args[++i];
            else if (a == "--select" && i + 1 < e.Args.Length && int.TryParse(e.Args[++i], out var s)) select = s;
            else if (a == "--rom-select" && i + 1 < e.Args.Length) romSelect = e.Args[++i];
            else if (a == "--rom-folders") romFolders = true;
            else if (a == "--image-select" && i + 1 < e.Args.Length) imageSelect = e.Args[++i];
            else if (a == "--convert" && i + 2 < e.Args.Length) { convert = (e.Args[i + 1], e.Args[i + 2]); i += 2; }
            else if (a == "--rom-open" && i + 1 < e.Args.Length) romOpen = e.Args[++i];
            else if (a == "--players" && i + 1 < e.Args.Length) int.TryParse(e.Args[++i], out players);
            else if (a == "--wait" && i + 1 < e.Args.Length && double.TryParse(e.Args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)) wait = w;
            else files.Add(a);
        }

        if (screenshot != null) AppSettings.ReadOnly = true;

        Window? picture = null;
        if (look != null && !look.StartsWith("later:")) Wear(look);
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
        win.OpenFiles(files);
        if (!AppSettings.ReadOnly) win.StartRecovery();
        if (select is int idx) win.SelectTab(idx);
        if (romSelect != null) win.SelectRomFile(romSelect, romFolders);
        if (imageSelect != null) win.SelectImage(imageSelect);
        if (romOpen != null) win.OpenRomFile(romOpen);
        if (sprite >= 0) win.BlockGame.Select(win.BlockGame.Project.Sprites[sprite]);
        if (page > 0) win.BlockGame.GameView.ShowPage(page);
        if (soundPart != null)
        {
            win.BlockGame.GameView.SoundPage.TryUpload(new[] { soundPart });
            var ed = win.BlockGame.GameView.SoundPage.Editor;
            ed.Copy();
            int n = win.BlockGame.Project.Sounds[^1].Audio.Length;
            ed.Wave.Pick(n / 4, n / 2);
        }
        if (category != null) win.Palette.ShowCategory(category);
        if (showCode) win.BlockGame.ShowCode();
        if (new3D) win.NewGame3D();
        if (exampleMod) win.OpenExampleMod();
        if (guide >= 0) { var g = win.OpenGuide(); g.Show(guide); picture = g; }
        if (emuRun) win.RunGame();
        for (int n = 1; n < players; n++) picture = win.AddPlayer();
        if (settingsPage >= 0) { var sw = win.OpenSettings(); sw.ShowPage(settingsPage); picture = sw; }
        if (look?.StartsWith("later:") == true) win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { Wear(look[6..]); win.ApplySettings(); });
        if (finder != null) ShowFinder(win, finder);
        if (debugger != null) ShowDebugger(win, debugger);
        if (code is { } cd) ShowCode(win, cd.Program, cd.Place);
        if (convert is { } cv)
        {
            var view = win.OpenConverter().ConverterView;
            view.SetKind(Enum.Parse<NitroBlocks.Views.ConvertKind>(cv.Kind, true));
            if (cv.File != "-") view.LoadFile(cv.File);
            _ = view.Run();
        }

        if (screenshot != null)
        {
            picture ??= win;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                SaveScreenshot(picture, screenshot);
                Shutdown();
            };
            timer.Start();
        }
    }

    /// <summary>Changes settings by name, like Dark:Scale=120.</summary>
    static void Wear(string look)
    {
        foreach (var part in look.Split(':'))
        {
            var kv = part.Split('=');
            if (kv.Length == 1) { AppSettings.Current.Look = kv[0]; continue; }
            var p = typeof(AppSettings).GetProperty(kv[0])!;
            p.SetValue(AppSettings.Current, Convert.ChangeType(kv[1], p.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Opens the Memory Finder and searches for a number ("-": only opens it).</summary>
    static async void ShowFinder(MainWindow win, string number)
    {
        var f = win.OpenFinder().Finder;
        await System.Threading.Tasks.Task.Delay(1500);
        if (number == "-") return;
        f.TestSearch(win.Emulator.Symbols != null ? NitroBlocks.Nds.Emu.NumberKind.Block : NitroBlocks.Nds.Emu.NumberKind.Byte, NitroBlocks.Nds.Emu.Compare.Equals, number);
        if (f.Searching.Results(1) is { Count: > 0 } r) f.Add(r[0].Address, f.Searching.Kind, "Lives");
    }

    /// <summary>Opens the debugger and stops at a function, or when a variable changes ("=name").</summary>
    static async void ShowDebugger(MainWindow win, string place)
    {
        var d = win.OpenDebugger().Debugger;
        await System.Threading.Tasks.Task.Delay(1200);
        if (place == "-") return;
        if (place[0] != '=') { await d.StopAt(place); return; }
        var v = win.Emulator.Symbols!.Values.First(v => v.Name == place[1..]);
        d.Watch(v.Address, 4, v.Name);
        await System.Threading.Tasks.Task.Delay(500);
        win.Emulator.Debug!.Watches[0].Stop = true;
    }

    static async void ShowCode(MainWindow win, string program, string place)
    {
        if (win.OpenCode(program)?.Viewer is not { } v) return;
        while (v.At == 0 || v.Busy) await System.Threading.Tasks.Task.Delay(20);
        if (place != "-") v.GoTo(place);
        await System.Threading.Tasks.Task.Delay(600);
        if (Environment.GetEnvironmentVariable("NB_CLICK") is { Length: > 0 } line) v.ClickLine(line);
    }

    /// <summary>Opens the model window for a file, waits for it to convert and saves a picture of it.</summary>
    async void ModelDialogPicture(string model, string png)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var d = new NitroBlocks.Views.ModelImportDialog(null, NitroBlocks.Converters.ModelLoader.Load(model), System.IO.Path.GetFileName(model)) { ShowActivated = false };
        d.Show();
        await d.Convert();
        await System.Threading.Tasks.Task.Delay(700);
        SaveScreenshot(d, png);
        Shutdown(0);
    }

    /// <summary>
    /// A slider that was clicked turns with the mouse wheel: up makes it bigger, down smaller. Without a click the wheel
    /// still scrolls the page, so nothing changes by accident.
    /// </summary>
    internal static void WheelOnSliders() => EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Slider), UIElement.PreviewMouseWheelEvent,
        new System.Windows.Input.MouseWheelEventHandler((o, e) =>
        {
            if (o is not System.Windows.Controls.Slider s || !s.IsKeyboardFocusWithin || !s.IsEnabled || e.Handled) return;
            double step = s.IsSnapToTickEnabled && s.TickFrequency > 0 ? s.TickFrequency : s.SmallChange > 0 ? s.SmallChange : (s.Maximum - s.Minimum) / 100;
            if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0) step = Math.Max(step, s.LargeChange);
            s.Value = Math.Clamp(s.Value + Math.Sign(e.Delta) * step, s.Minimum, s.Maximum);
            e.Handled = true;
        }));

    static void SaveScreenshot(Window win, string path)
    {
        var root = (FrameworkElement)win.Content;
        var dpi = VisualTreeHelper.GetDpi(win);
        double k = root.LayoutTransform.Value.M11;
        var rtb = new RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * k * dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight * k * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }
}
