using System.IO;
using System.Windows;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for stage 13: the newest example, the guide, and spare copies of unsaved games.</summary>
static partial class SelfTestGame
{
    public static void Finish(Action<string, bool> Check)
    {
        // ---- Paint Pad
        var built = GameBuilder.Build(PaintPad());
        var m = new NdsMachine();
        m.Boot(built.Rom);
        void Run(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
        uint Pixel(int x, int y) { lock (m.Screens) return m.Screens[49152 + y * 256 + x] & 0xFFFFFF; }
        static bool Blue(uint c) => (c & 255) > 200 && (c >> 16 & 255) < 80;
        static bool Red(uint c) => (c & 255) < 60 && (c >> 8 & 255) < 60 && (c >> 16 & 255) > 200;
        void Draw(int x0, int x1, int y) { m.TouchDown = true; m.TouchY = y; for (int x = x0; x <= x1; x += 4) { m.TouchX = x; Run(2); } m.TouchDown = false; Run(4); }
        Run(60);
        uint paper = Pixel(100, 60);
        Draw(40, 200, 60);
        bool blue = Blue(Pixel(100, 60)) && Pixel(100, 80) == paper;
        m.TouchX = 28; m.TouchY = 178; m.TouchDown = true; Run(4); m.TouchDown = false; Run(20);
        Draw(40, 200, 100);
        bool red = Red(Pixel(100, 100)) && Blue(Pixel(100, 60));
        m.Buttons = 1 << NdsMachine.KeyB; Run(4); m.Buttons = 0; Run(4);
        Check($"examples: Paint Pad draws, changes color and starts again ({paper:X} {blue} {red})", built.Warnings.Count == 0 && blue && red && Pixel(100, 100) == paper && Pixel(100, 60) == paper && !m.Crashed(out _));

        // ---- the guide
        var guide = new Dialogs.HelpWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        guide.Show();
        for (int i = 0; i < Dialogs.HelpWindow.Count; i++) { guide.Show(i); guide.UpdateLayout(); }
        guide.Close();
        Check("guide: every page opens", true);

        // ---- spare copies
        var was = MainWindow.RecoveryDir;
        MainWindow.RecoveryDir = Path.Combine(Path.GetTempPath(), "nb_spares_" + Environment.ProcessId);
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            win.Show();
            win.BlockGame.Load(FirstGame(), null);
            win.KeepSpares();
            string[] Files() => Directory.Exists(MainWindow.RecoveryDir) ? Directory.GetFiles(MainWindow.RecoveryDir, "*.nbgame") : Array.Empty<string>();
            bool none = Files().Length == 0;
            win.BlockGame.Edit(() => win.BlockGame.Project.Title = "Unsaved");
            win.KeepSpares();
            var one = Files();
            win.BlockGame.Edit(() => win.BlockGame.Project.Title = "Unsaved 2");
            win.KeepSpares();
            Check("spare copies: one for each unsaved game", none && one.Length == 1 && Files().SequenceEqual(one) && GameProject.FromBytes(File.ReadAllBytes(one[0])).Title == "Unsaved 2" && MainWindow.LeftSpares().Count == 0);
            // Another run that isn't there any more left one.
            var left = Path.Combine(MainWindow.RecoveryDir, "999999999_test.nbgame");
            File.Copy(one[0], left);
            bool found = MainWindow.LeftSpares().SequenceEqual(new[] { left });
            win.BlockGame.Load(FirstGame(), null);
            win.KeepSpares();
            bool gone = Files().SequenceEqual(new[] { left });
            bool back = win.Recover(GameProject.FromBytes(File.ReadAllBytes(left)), "") && win.BlockGame.Project.Title == "Unsaved 2" && win.BlockGame.IsModified;
            Check("spare copies: found again, and gone after saving", found && gone && back);
        }
        finally
        {
            win.BlockGame.Load(FirstGame(), null);
            win.Close();
            try { Directory.Delete(MainWindow.RecoveryDir, true); } catch (IOException) { }
            MainWindow.RecoveryDir = was;
        }
    }
}
