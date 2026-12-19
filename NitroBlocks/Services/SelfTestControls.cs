using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>Self-tests: choosing keys and controller buttons, and playing with them.</summary>
static partial class SelfTestGame
{
    public static void Controls(Action<string, bool> Check)
    {
        static int B1(string n) => PlayKeys.Buttons.First(b => b.Name == n).Bit;
        static uint P(params PadButton[] b) => b.Aggregate(0u, (m, x) => m | 1u << (int)x);

        // ---- keys
        var s = new AppSettings();
        PlayKeys.Use(s);
        var first = new[] { (Key.Up, "Up"), (Key.Down, "Down"), (Key.Left, "Left"), (Key.Right, "Right"), (Key.Z, "A"), (Key.X, "B"), (Key.S, "X"), (Key.A, "Y"), (Key.Q, "L"), (Key.W, "R"), (Key.Enter, "Start"), (Key.Back, "Select"), (Key.RightShift, "Select") };
        Check("keys: from the start they are the same as before", first.All(k => PlayKeys.Bit(k.Item1, 1) == B1(k.Item2)) && PlayKeys.Bit(Key.U, 2) == B1("A") && PlayKeys.Bit(Key.U, 1) < 0 && PlayKeys.Bit(Key.F5, 1) < 0);
        PlayKeys.SetKey(s, 1, "A", Key.Space);
        PlayKeys.SetKey(s, 1, "B", Key.Enter);
        PlayKeys.Use(s);
        Check("keys: a new key works, the old one doesn't anymore", PlayKeys.Bit(Key.Space, 1) == B1("A") && PlayKeys.Bit(Key.Z, 1) < 0);
        Check("keys: taking a key from another button swaps them", PlayKeys.Bit(Key.Enter, 1) == B1("B") && PlayKeys.Bit(Key.X, 1) == B1("Start"));
        PlayKeys.SetKey(s, 1, "Y", Key.U);
        PlayKeys.Use(s);
        Check("keys: also with player 2's keys", PlayKeys.Bit(Key.U, 1) == B1("Y") && PlayKeys.Bit(Key.A, 2) == B1("A"));
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(s))!;
        Check("keys: are still there after saving and loading", PlayKeys.Help(copy, 1) == PlayKeys.Help(s, 1) && PlayKeys.Help(copy, 1).Contains("Space = A") && PlayKeys.Help(copy, 1) != PlayKeys.Help(new AppSettings(), 1));
        copy.PlayKeys["1A"] = "Nonsense,99999,,F5"; copy.PlayPad["A"] = "Nonsense,77"; copy.PlayKeys["1B"] = null!;
        PlayKeys.Use(copy);
        Check("keys: nonsense in the settings file does no harm", PlayKeys.KeysOf(copy, 1, "A").Length == 0 && PlayKeys.PadOf(copy, "A").Length == 0 && PlayKeys.KeysOf(copy, 1, "B")[0] == Key.X);

        // ---- controllers
        s = new AppSettings();
        PlayKeys.Use(s);
        Check("controller: same places as on a DS", PlayKeys.FromPad(P(PadButton.East)) == 1 << B1("A") && PlayKeys.FromPad(P(PadButton.South)) == 1 << B1("B") && PlayKeys.FromPad(P(PadButton.L2, PadButton.Start)) == (1 << B1("L") | 1 << B1("Start")));
        Check("controller: the stick is the D-pad too", PlayKeys.FromPad(P(PadButton.StickUp, PadButton.StickLeft)) == (1 << B1("Up") | 1 << B1("Left")));
        PlayKeys.SameLetters(s);
        PlayKeys.Use(s);
        Check("controller: same letters", PlayKeys.FromPad(P(PadButton.South)) == 1 << B1("A") && PlayKeys.FromPad(P(PadButton.West)) == 1 << B1("X"));
        PlayKeys.SetPad(s, "R", PadButton.StickUp);
        PlayKeys.Use(s);
        Check("controller: the stick can be something else", PlayKeys.FromPad(P(PadButton.StickUp)) == 1 << B1("R") && PlayKeys.FromPad(P(PadButton.StickDown)) == 1 << B1("Down"));
        Check("controller: Xbox buttons, triggers and sticks are read", GamePads.FromXInput(0x1000 | 1, 255, 10, 0, 0, 0, 0) == P(PadButton.South, PadButton.Up, PadButton.L2) && GamePads.FromXInput(0, 0, 0, 30000, 0, 0, -30000) == P(PadButton.StickRight, PadButton.RightDown)
            && GamePads.FromXInput(0, 0, 0, 23000, 23000, 0, 0) == P(PadButton.StickRight, PadButton.StickUp) && GamePads.FromXInput(0, 0, 0, 6000, -7000, 2000, 0) == 0);
        var ps = new GamePad { Id = "j0 x", Kind = PadKind.PlayStation };
        Check("controller: a stick that was never in the middle doesn't count", GamePads.FromJoystick(ps, 0, 65535, 0, 0) == 0);
        Check("controller: PlayStation buttons, D-pad and stick are read", GamePads.FromJoystick(ps, 2 | 512, 4500, 32767, 32767) == P(PadButton.South, PadButton.Start, PadButton.Up, PadButton.Right) && GamePads.FromJoystick(ps, 0, 65535, 0, 32767) == P(PadButton.StickLeft) && GamePads.FromJoystick(ps, 0, 0, 32767, 65535) == P(PadButton.Up, PadButton.StickDown));
        Check("controller: an Xbox one isn't counted twice", GamePads.XboxIds(@"\\?\HID#VID_045E&PID_028E&IG_00#8&1") == (0x45E, 0x28E) && GamePads.XboxIds(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}&VID&0002045e&PID&02e0&IG_00#9") == (0x45E, 0x2E0) && GamePads.XboxIds(@"\\?\HID#VID_054C&PID_09CC&MI_03#8") == null);

        // ---- the real windows
        var cur = AppSettings.Current;
        cur.ResetLook();
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--look") is > 0 and var at) cur.Look = Environment.GetCommandLineArgs()[at + 1];
        var one = new GamePad { Id = "t1", Kind = PadKind.Xbox };
        var two = new GamePad { Id = "t2", Kind = PadKind.PlayStation };
        void Wait(Func<bool>? until = null, int most = 3000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var f = new DispatcherFrame();
                var t = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Background, (_, _) => f.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(f);
                t.Stop();
            }
            while (until != null && !until() && clock.ElapsedMilliseconds < most);
        }
        GamePads.Pretend();
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            win.Show();
            Wait();
            win.BlockGame.Load(SampleGames.FirstGame(), null);
            var emu = win.Emulator;
            var set = win.OpenSettings();
            set.ShowKeys();
            Wait();
            Check("settings: keys and controller buttons are shown", set.Shown("A", 0) == "Z" && set.Shown("A", 1) == "B" && set.Shown("Start", 0) == "Enter" && set.Shown("A", 2) == "U" && set.Shown("L", 2) == "–" && set.PadLine.StartsWith("No controller"));
            TestPicture((FrameworkElement)set.Content, "controls-none");
            set.Pick("A", 0);
            Check("settings: it says that it waits for a key", set.Shown("A", 0) == "Press a key…");
            set.TakeKey(Key.Tab);
            Check("settings: keys that Windows needs are refused", set.Shown("A", 0) == "Press a key…");
            set.TakeKey(Key.Escape);
            Check("settings: Esc changes nothing and closes nothing", set.Shown("A", 0) == "Z" && set.IsVisible);
            set.Pick("A", 0);
            set.TakeKey(Key.Space);
            Wait();
            Check("settings: the new key shows up there and under the emulator", set.Shown("A", 0) == "Space" && emu.KeysHelp.Text.Contains("Space = A") && !set.TakeKey(Key.G));
            GamePads.Pretend(one);
            Wait();
            Check("settings: a controller that's plugged in shows up by itself", set.PadLine.StartsWith("Xbox controller connected") && emu.KeysHelp.Text.Contains("Xbox controller connected"));
            set.Pick("X", 1);
            TestPicture((FrameworkElement)set.Content, "controls-wait");
            one.Pressed = P(PadButton.R1);
            set.WatchNow();
            one.Pressed = 0;
            Wait();
            Check("settings: pressing a controller button chooses it", set.Shown("X", 1) == "RB" && set.Shown("R", 1) == "RT");
            one.Pressed = P(PadButton.StickUp, PadButton.East);
            set.WatchNow();
            Check("settings: what you press lights up", set.Lit("Up", 1) && set.Lit("A", 1) && !set.Lit("B", 1));
            GamePads.Pretend(one, two);
            Wait();
            TestPicture((FrameworkElement)set.Content, "controls-two");
            one.Pressed = 0;

            // ---- playing
            Check("controls: the game starts", win.RunGame());
            Wait(() => emu.Machine != null);
            var second = win.AddPlayer()!;
            Wait(() => second.View.Machine != null);
            int Now(Views.EmulatorView v) => v.Machine?.Buttons ?? -1;
            one.Pressed = P(PadButton.East);
            two.Pressed = P(PadButton.Left);
            Wait(() => Now(emu) != 0 && Now(second.View) != 0);
            Check($"controls: every controller plays on its own DS ({Now(emu)}, {Now(second.View)})", Now(emu) == 1 << B1("A") && Now(second.View) == 1 << B1("Left"));
            one.Pressed = two.Pressed = 0;
            Wait(() => Now(emu) == 0 && Now(second.View) == 0);
            Check("controls: and lets go", Now(emu) == 0 && Now(second.View) == 0);
            void Send(Key k, RoutedEvent e) => emu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(emu)!, 0, k) { RoutedEvent = e });
            foreach (var (k, want, whose) in new[] { (Key.Space, "A", 1), (Key.Z, "", 1), (Key.U, "A", 2) })
            {
                foreach (var v in new[] { UIElement.PreviewKeyDownEvent, UIElement.KeyDownEvent }) Send(k, v);
                var v1 = whose == 1 ? emu : second.View;
                int bit = want == "" ? 0 : 1 << B1(want);
                Wait(() => want != "" && Now(v1) == bit, want == "" ? 1 : 3000);
                Wait(); Wait();
                Check($"controls: {PlayKeys.Name(k)} is {(want == "" ? "nothing anymore" : want + (whose == 2 ? " for player 2" : ""))}", Now(v1) == bit && Now(whose == 1 ? second.View : emu) == 0);
                foreach (var v in new[] { UIElement.PreviewKeyUpEvent, UIElement.KeyUpEvent }) Send(k, v);
                Wait(() => Now(v1) == 0);
            }
            set.Reset();
            Wait();
            Check("settings: back to how it was at first", set.Shown("A", 0) == "Z" && set.Shown("X", 1) == "Y" && PlayKeys.Bit(Key.Z, 1) == B1("A"));
            set.Close();
            second.Close();
            emu.Stop();
        }
        finally
        {
            win.BlockGame.Load(SampleGames.FirstGame(), null);
            win.Close();
            GamePads.Pretend(null);
            cur.ResetLook();
            PlayKeys.Use(cur);
        }
    }
}
