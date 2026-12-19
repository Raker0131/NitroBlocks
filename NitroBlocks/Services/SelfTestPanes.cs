using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace NitroBlocks.Services;

/// <summary>Self-tests: the window opens the way it was closed.</summary>
static partial class SelfTestGame
{
    public static void Arranged(Action<string, bool> Check)
    {
        static void Wait(double seconds = 0.1)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer(TimeSpan.FromSeconds(seconds), DispatcherPriority.Background, (_, _) => f.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(f);
            t.Stop();
        }
        static void Drag(GridSplitter s, double x, double y)
        {
            s.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            s.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
            s.RaiseEvent(new DragCompletedEventArgs(x, y, false) { RoutedEvent = Thumb.DragCompletedEvent });
            s.UpdateLayout();
        }
        var cur = AppSettings.Current;
        cur.ResetLook();
        MainWindow? win = null;
        MainWindow Open() { win = new MainWindow { ShowInTaskbar = false, ShowActivated = cur.WindowFilled }; win.Show(); Wait(0.5); return win; }
        // Closing writes the file and the next start reads it: the same as here, without touching the real file.
        void Close()
        {
            win!.BlockGame.Load(SampleGames.FirstGame(), null);
            win.Close();
            var file = System.Text.Json.JsonSerializer.Serialize(cur);
            (cur.Window, cur.WindowFilled, cur.Panes) = (null, false, new());
            var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(file)!.Checked();
            (cur.Window, cur.WindowFilled, cur.Panes) = (back.Window, back.WindowFilled, back.Panes);
            win = null;
        }
        static double Palette(MainWindow w) => w.BlockGame.GameView.Palette.ActualWidth;
        static double Strip(MainWindow w) => ((Grid)w.BlockGame.GameView.StripBar.Parent).RowDefinitions[2].ActualHeight;
        Panes.InTests = true;
        (cur.Window, cur.WindowFilled, cur.Panes) = (null, false, new());
        try
        {
            var w = Open();
            double first = w.ColRight.ActualWidth, blocks = Palette(w);
            Check($"arranged: the first time everything is like before ({w.ActualWidth:0} wide, emulator {first:0})", w.WindowState == WindowState.Normal && Math.Abs(first - 330) < 1 && Math.Abs(blocks - 292) < 1);
            var area = SystemParameters.WorkArea;
            (w.Left, w.Top, w.Width, w.Height) = (area.Left + 37, area.Top + 21, 1010, 640);
            Wait(0.2);
            Drag(w.SplitRight, -60, 0);
            Drag(SelfTestLook.Inside<GridSplitter>(w.BlockGame.GameView).First(s => s.IsVisible), -50, 0);
            double right = w.ColRight.ActualWidth, left = Palette(w);
            Check($"arranged: the bars can be dragged ({first:0} to {right:0}, {blocks:0} to {left:0})", right > first + 20 && left < blocks - 20);
            double strip0 = Strip(w);
            Drag(w.BlockGame.GameView.StripBar, 0, -35);
            Wait(0.2);
            double strip1 = Strip(w);
            Drag(w.BlockGame.GameView.StripBar, 0, 2000);
            Wait(0.2);
            double least = Strip(w);
            Drag(w.BlockGame.GameView.StripBar, 0, -2000);
            Wait(0.2);
            double most = Strip(w), code = ((Grid)w.BlockGame.GameView.StripBar.Parent).RowDefinitions[0].ActualHeight;
            Drag(w.BlockGame.GameView.StripBar, 0, most - strip1);
            Wait(0.2);
            Check($"arranged: the bar above the sprites and the Stage makes them taller ({strip0:0} to {strip1:0}), no smaller than {least:0} and no taller than {most:0} (the code keeps {code:0})",
                Math.Abs(strip0 - NitroBlocks.Views.GameView.StripHeight) < 1 && strip1 > strip0 + 30 && least >= 149 && least < 160 && code >= 119 && most > strip1);
            Close();

            w = Open();
            Check($"arranged: opens at the same place and as big ({w.Left:0}, {w.Top:0}, {w.ActualWidth:0} x {w.ActualHeight:0})", Math.Abs(w.Left - area.Left - 37) < 2 && Math.Abs(w.Top - area.Top - 21) < 2 && Math.Abs(w.ActualWidth - 1010) < 2 && Math.Abs(w.ActualHeight - 640) < 2);
            Check($"arranged: emulator and blocks are as wide as before ({w.ColRight.ActualWidth:0}, {Palette(w):0}), the sprites and the Stage as tall ({Strip(w):0})", Math.Abs(w.ColRight.ActualWidth - right) < 1 && Math.Abs(Palette(w) - left) < 1 && Math.Abs(Strip(w) - strip1) < 2);
            TestPicture((FrameworkElement)w.Content, "arranged-small");
            w.WindowState = WindowState.Maximized;
            Wait(0.5);
            Drag(w.SplitRight, -400, 0);
            double wide = w.ColRight.ActualWidth, full = w.ActualWidth;
            Close();

            w = Open();
            Check($"arranged: fills the whole screen again ({w.ActualWidth:0} wide), with the emulator at {w.ColRight.ActualWidth:0}", w.WindowState == WindowState.Maximized && Math.Abs(w.ActualWidth - full) < 2 && Math.Abs(w.ColRight.ActualWidth - wide) < 1);
            TestPicture((FrameworkElement)w.Content, "arranged-full");
            w.WindowState = WindowState.Normal;
            Wait(0.5);
            Check($"arranged: and gets as small as it was before that ({w.Left:0}, {w.Top:0}, {w.ActualWidth:0} x {w.ActualHeight:0})", Math.Abs(w.ActualWidth - 1010) < 2 && Math.Abs(w.ActualHeight - 640) < 2 && Math.Abs(w.Left - area.Left - 37) < 2);
            Check($"arranged: a wide emulator leaves room for the rest of a small window ({w.ColRight.ActualWidth:0})", w.ColRight.ActualWidth + 320 <= w.ActualWidth && w.MainArea.ActualWidth <= w.ActualWidth && w.ColRight.Width.Value == wide);
            TestPicture((FrameworkElement)w.Content, "arranged-narrow");
            w.WindowState = WindowState.Maximized;
            Wait(0.4);
            Check($"arranged: and it's wide again on the whole screen ({w.ColRight.ActualWidth:0})", Math.Abs(w.ColRight.ActualWidth - wide) < 1);
            w.WindowState = WindowState.Minimized;
            Wait(0.4);
            Close();
            w = Open();
            Check("arranged: closed while it was minimized: opens the way it was before that", w.WindowState == WindowState.Maximized);
            w.WindowState = WindowState.Normal;
            Wait(0.4);

            // ---- the other pages
            w.OpenConverter();
            Wait(0.3);
            var bar = SelfTestLook.Inside<GridSplitter>(w.OpenConverter().ConverterView).First();
            var grid = (Grid)bar.Parent;
            Drag(bar, 45, 0);
            double conv = grid.ColumnDefinitions[0].ActualWidth;
            Close();
            w = Open();
            var view = w.OpenConverter().ConverterView;
            Wait(0.3);
            Check($"arranged: bars on other pages too ({((Grid)SelfTestLook.Inside<GridSplitter>(view).First().Parent).ColumnDefinitions[0].ActualWidth:0})", Math.Abs(((Grid)SelfTestLook.Inside<GridSplitter>(view).First().Parent).ColumnDefinitions[0].ActualWidth - conv) < 1 && conv > 340);
            cur.ResetLook();
            Check("arranged: setting the settings back leaves this alone", cur.Window != null && cur.Panes.Count == 4);
            Close();

            // Two parts that share the room.
            Grid Shares()
            {
                var g = new Grid { Width = 300, Height = 405, RowDefinitions = { new() { Height = new GridLength(1.2, GridUnitType.Star) }, new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) } } };
                var s = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows };
                Grid.SetRow(s, 1);
                g.Children.Add(s);
                Panes.Remember(g, "test", rows: true);
                g.Measure(new Size(300, 405)); g.Arrange(new Rect(0, 0, 300, 405)); g.UpdateLayout();
                return g;
            }
            var one = Shares();
            Drag((GridSplitter)one.Children[0], 0, 80);
            double high = one.RowDefinitions[0].ActualHeight;
            Check($"arranged: parts that share the room keep their shares ({high:0}, {Shares().RowDefinitions[0].ActualHeight:0})", high > 280 && Math.Abs(Shares().RowDefinitions[0].ActualHeight - high) < 1 && one.RowDefinitions[2].Height.Value == 1);

            // ---- things that could go wrong
            cur.Window = new double[] { -30000, 9000, 1200, 700 };
            w = Open();
            Check($"arranged: its screen isn't there anymore: opens on the main one ({w.Left:0}, {w.Top:0})", Panes.Reachable(new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight)) && Math.Abs(w.ActualWidth - 1200) < 2);
            Close();
            var odd = new AppSettings { Window = new double[] { 5 }, Panes = new() { ["emulator"] = new[] { -5.0 }, ["blocks"] = null!, ["code"] = new[] { double.NaN } } }.Checked();
            (cur.Window, cur.WindowFilled, cur.Panes) = (odd.Window, false, odd.Panes);
            w = Open();
            Check("arranged: nonsense in the settings file does no harm", Math.Abs(w.ColRight.ActualWidth - 330) < 1 && Math.Abs(Palette(w) - 292) < 1);
            Close();
        }
        finally
        {
            Panes.InTests = false;
            if (win != null) { win.BlockGame.Load(SampleGames.FirstGame(), null); win.Close(); }
            (cur.Window, cur.WindowFilled, cur.Panes) = (null, false, new());
            cur.ResetLook();
        }
    }
}
