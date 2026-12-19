using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NitroBlocks.Game;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

static partial class SelfTestGame
{
    /// <summary>
    /// The sprite area (wheel, direction dial, the Stage card, dragging sprites), the green flag, the New button, deleting the last
    /// 3D model, the sound's handles, sliders with the wheel, and the Document for every block Scratch doesn't have.
    /// </summary>
    internal static void Workbench(Action<string, bool> Check)
    {
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1400, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;

            // ---- the New button in the shortcuts makes a block game (the game isn't changed, so nothing asks to save)
            tab.Load(FirstGame(), null);
            win.Tabs.SelectedIndex = win.Tabs.Items.Count - 1;
            win.NewGameButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Check($"workbench: the New button in the shortcuts starts a new block game ({tab.Project.Title}, {tab.Project.Sprites.Count - 1} sprites, Game tab in front: {win.Tabs.SelectedItem == tab})",
                win.Tabs.SelectedItem == tab && tab.Project.Sprites.Sum(s => s.Scripts.Count) == 0);

            // ---- a game with two sprites and a model
            var p = Starter();
            p.Sprites.Add(new Sprite { Name = "Coin", X = 40, Costumes = { Costume.From("coin", Fill(8, 8, (_, _) => 0xFFFFD700u)) } });
            p.Models.Add(TestCharacter());
            tab.Load(p, null);
            var view = tab.GameView;
            view.ShowPage(0);
            tab.Select(tab.Project.Sprites[1]);
            win.UpdateLayout(); Pump();

            // The wheel over a clicked box: 3 up, 1 down, and it's one step for Undo.
            double x0 = tab.Sprite.X;
            view.WheelForTest("x", 3);
            double x1 = tab.Sprite.X;
            view.WheelForTest("size", -2);
            double size = tab.Sprite.Size;
            tab.Undo(); Pump();
            Check($"workbench: the mouse wheel changes x ({x0} → {x1}) and size (100 → {size}), and Undo takes one turn back at a time (size {tab.Sprite.Size})",
                x1 == x0 + 3 && size == 98 && tab.Sprite.Size == 100 && tab.Sprite.X == x1);

            // The direction dial and how the picture turns.
            var dial = view.DialForTest;
            dial.Open(tab.Sprite.Direction, tab.Sprite.Rotation);
            dial.TurnForTest(-45);
            dial.StyleClickForTest(2);
            Pump();
            TestPicture(dial.ContentForTest, "direction-dial");
            dial.Close();
            Check($"workbench: the direction's dial turns the sprite ({tab.Sprite.Direction}) and picks how the picture turns ({tab.Sprite.Rotation}: don't rotate)", tab.Sprite.Direction == -45 && tab.Sprite.Rotation == 2);

            // Anywhere on the Stage card picks the Stage.
            view.ClickStageCardForTest();
            Pump();
            Check($"workbench: clicking anywhere on the Stage card picks the Stage ({tab.Sprite.Name}, Code page {view.PagesForTest.Page == 0})", tab.Sprite == tab.Project.Stage && view.PagesForTest.Page == 0);

            // Dragging the first sprite after the second: it starts in front now, and stays picked.
            tab.Select(tab.Project.Sprites[1]);
            win.UpdateLayout(); Pump();
            view.DragSpriteForTest(0, 1);
            Pump();
            var order = string.Join(", ", tab.Project.Sprites.Skip(1).Select(s => s.Name));
            Check($"workbench: dragging a sprite puts it somewhere else in the list ({order}), still picked ({tab.Sprite.Name})", order == "Coin, Hero" && tab.Sprite.Name == "Hero" && tab.Project.Sprites[0] == tab.Project.Stage);
            TestPicture(view, "sprite-area-new");

            // The emulator's flag, pause and stop.
            var flags = win.Emulator.FlagButtonsForTest;
            Check($"workbench: the green flag, pause and stop are over the DS screens (flag shown {flags.Flag}, pause and stop only while a game runs: {flags.Pause}, {flags.Stop})", flags.Flag && !flags.Pause && !flags.Stop);

            // The last 3D model can be deleted too.
            view.ShowPage(4);
            var models = view.ModelsPage;
            models.Refresh(0);
            win.UpdateLayout(); Pump();
            var trash = models.TrashForTest.First();
            bool shown = trash.Visibility == Visibility.Visible;
            trash.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Check($"workbench: the only 3D model has a delete button and it deletes it (button shown: {shown}, models left: {tab.Project.Models.Count})", shown && tab.Project.Models.Count == 0);

            // Handles on the picked part of a sound.
            view.ShowPage(3);
            view.SoundPage.Refresh(0);
            win.UpdateLayout(); Pump();
            var wave = view.SoundPage.Editor.Wave;
            int n = tab.Project.Sounds[0].Audio.Length;
            wave.Pick(n / 4, n / 2);
            Pump();
            TestPicture(wave, "sound-handles");
            wave.Press(wave.ActualWidth / 2, false);
            wave.DragTo(wave.ActualWidth * 0.75);
            wave.Release(wave.ActualWidth * 0.75);
            Check($"workbench: a picked part of a sound has handles, and dragging its edge makes it longer ({n / 4}–{n / 2} → {wave.From}–{wave.To})", wave.HandlesShownForTest && wave.From == n / 4 && Math.Abs(wave.To - n * 3 / 4) < n / 50);
            view.ShowPage(0);

            // Any slider that was clicked turns with the wheel.
            var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, SmallChange = 1 };
            var host = new Window { Content = slider, Width = 200, Height = 80, Left = -4000, Top = -4000, ShowInTaskbar = false, ShowActivated = false };
            host.Show();
            slider.Focus();
            slider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            slider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            double up = slider.Value;
            slider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            host.Close();
            Check($"workbench: a clicked slider turns with the mouse wheel (50 → {up} → {slider.Value})", up == 52 && slider.Value == 51);

            // The Document: every block of the categories Scratch doesn't have is in it, and each such category has a button.
            string[] newKinds = { BlockDefs.Buttons, BlockDefs.Touch, BlockDefs.Screens, BlockDefs.LooksPlus, BlockDefs.Effects, BlockDefs.Multiplayer,
                BlockDefs.Saves, BlockDefs.Files, BlockDefs.Mic, BlockDefs.Console, BlockDefs.ModEvents, BlockDefs.Memory, BlockDefs.GameCode };
            var documented = BlockDocs.All.SelectMany(d => d.Blocks).Select(d => d.Op).ToList();
            var missing = BlockDefs.All.Where(d => newKinds.Contains(d.Category) && !BlockDefs.Retired.Contains(d.Op)).Select(d => d.Op).Except(documented).ToList();
            var twice = documented.GroupBy(o => o).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            win.Palette.ShowCategory(BlockDefs.Buttons);

            // ---- the block list: Scratch's Control and Sensing blocks are there, and reporters have check boxes to show them on the screen
            win.UpdateLayout(); Pump();
            var ops = win.Palette.OpsForTest.ToList();
            string[] wanted = { "wait", "repeat", "forever", "if", "ifelse", "waituntil", "until", "while", "stop", "onclone", "clone", "deleteclone",
                "touching", "touchcolor", "colortouch", "distance", "ask", "answer", "dragmode", "timer", "resettimer", "now", "days2000", "username" };
            var notThere = wanted.Except(ops).ToList();
            Check($"block list: Control and Sensing have Scratch's blocks, \"when I start as a clone\" too ({wanted.Length - notThere.Count} of {wanted.Length}{(notThere.Count > 0 ? ", not: " + string.Join(", ", notThere) : "")}), and no Worlds blocks",
                notThere.Count == 0 && !ops.Contains("goworld") && !ops.Contains("onworld"));
            string[] boxes = { "xpos", "ypos", "dir", "costumeno", "size", "volume", "timer", "answer", "days2000", "username", "loudness" };
            var noBox = boxes.Where(o => win.Palette.WatchBoxForTest(o) == null).ToList();
            var volume = win.Palette.WatchBoxForTest("volume")!;
            volume.IsChecked = true;
            volume.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            bool added = tab.Project.Watches.Any(w => w.Op == "volume");
            tab.Undo(); Pump();
            bool undone = !tab.Project.Watches.Any(w => w.Op == "volume");
            var xbox = win.Palette.WatchBoxForTest("xpos")!;
            xbox.IsChecked = true;
            xbox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            bool forSprite = tab.Project.Watches.Any(w => w.Op == "xpos" && w.Sprite == tab.Sprite.Name);
            Check($"check boxes: {boxes.Length - noBox.Count} of {boxes.Length} values have one{(noBox.Count > 0 ? ", not: " + string.Join(", ", noBox) : "")}; ticking volume shows it ({added}), undo takes it back ({undone}); x position is for {tab.Sprite.Name} ({forSprite})",
                noBox.Count == 0 && added && undone && forSprite && win.Palette.WatchBoxForTest("wait") == null && win.Palette.WatchBoxForTest("touching") == null);
            win.UpdateLayout();
            var buttons = win.Palette.DocumentsForTest;
            var noButton = BlockDefs.Categories(false).Where(c => c != BlockDefs.ThreeD && BlockDocs.Has(c) && !buttons.ContainsKey(c)).ToList();
            Check($"document: all {documented.Count} blocks Scratch doesn't have are in it{(missing.Count > 0 ? " - not: " + string.Join(", ", missing) : "")}{(twice.Count > 0 ? " - twice: " + string.Join(", ", twice) : "")}, and each of their categories has a Document button{(noButton.Count > 0 ? " - not: " + string.Join(", ", noButton) : "")}",
                missing.Count == 0 && twice.Count == 0 && noButton.Count == 0 && documented.Count > 200);
            buttons[BlockDefs.Files].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var w = win.OwnedWindows.OfType<Dialogs.DocumentWindow>().Single();
            (w.WindowStartupLocation, w.Left, w.Top) = (WindowStartupLocation.Manual, -4000, -4000);
            w.UpdateLayout(); Pump();
            TestPicture((FrameworkElement)w.Content, "document-files");
            Check($"document: the Files button opens it at the Files blocks (part {w.PartForTest}: {BlockDocs.All.ElementAtOrDefault(w.PartForTest).Title})", BlockDocs.All.ElementAtOrDefault(w.PartForTest).Title == "Files");
            w.Close();
            Document(Check, win);
            tab.Load(FirstGame(), null);
        }
        finally { win.Close(); }
    }
}
