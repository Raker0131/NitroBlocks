using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;

namespace NitroBlocks.Services;

/// <summary>Checks the Settings window, the dark look and empty new games.</summary>
public static class SelfTestLook
{
    static void Wait()
    {
        for (int i = 0; i < 3; i++) Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Saves a picture when NB_PICS is a folder, and says how bright the thing is on average (0 to 1).</summary>
    static double Brightness(FrameworkElement e, string name)
    {
        int w = Math.Max(1, (int)e.ActualWidth), h = Math.Max(1, (int)e.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(e);
        if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 } dir)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = System.IO.File.Create(System.IO.Path.Combine(dir, name + ".png"));
            enc.Save(f);
        }
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        return px.Where((_, i) => i % 4 != 3).Average(b => (double)b) / 255;
    }

    internal static IEnumerable<T> Inside<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var k = VisualTreeHelper.GetChild(d, i);
            if (k is T t) yield return t;
            foreach (var x in Inside<T>(k)) yield return x;
        }
    }

    static FrameworkElement? OpenPopup(DependencyObject owner) => Inside<Popup>(owner).FirstOrDefault(p => p.IsOpen)?.Child as FrameworkElement;

    public static void Run(Action<string, bool> Check)
    {
        // ---- empty games
        var blank = SampleGames.Blank("My Game");
        Check("new game: has no sprites, blocks, costumes or sounds", blank.Sprites.Count == 1 && blank.Stage.Scripts.Count == 0 && blank.Stage.Costumes.Count == 0 && blank.Sounds.Count == 0 && blank.Models.Count == 0 && blank.Backdrops.Count == 1);
        var built = GameBuilder.Build(blank);
        Check("new game: an empty game can be built", built.Rom.Length > 0x4000 && built.Warnings.Count == 0);
        var back = GameProject.FromBytes(blank.ToBytes());
        Check("new game: an empty game can be saved and opened", back.Sprites.Count == 1 && back.Title == "My Game");

        // ---- settings
        var s = AppSettings.Current;
        s.ResetLook();
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        SettingsWindow? settings = null;
        try
        {
            win.Show();
            Wait();
            var root = (FrameworkElement)win.Content;
            Check("new game: the app starts with an empty game", win.BlockGame.Project.Sprites.Count == 1 && win.BlockGame.Sprite == win.BlockGame.Project.Stage);
            for (int p = 0; p <= 6; p++) { win.BlockGame.GameView.ShowPage(p); Wait(); }
            win.BlockGame.AddSprite(new Sprite { Name = "Sprite1", Costumes = { Costume.From("costume", Views.CostumesPanel.Blank(16, 16, 0xFF00FF00)) } });
            Check("new game: the first sprite gets picked", win.BlockGame.Project.Sprites.Count == 2 && win.BlockGame.Sprite.Name == "Sprite1" && GameBuilder.Build(win.BlockGame.Project).Warnings.Count == 0);
            win.BlockGame.Load(SampleGames.Blank("My Game"), null);
            win.NewGame3D();
            Wait();
            Check("new 3D game: is empty too", win.BlockGame.Project is { Title: "My 3D Game", Sprites.Count: 1 });
            win.BlockGame.GameView.ShowPage(0);

            double light = Brightness(root, "light");
            settings = win.OpenSettings();
            settings.ShowActivated = false;
            Check("settings: opening it twice shows the same window", win.OpenSettings() == settings);
            for (int p = 0; p < settings.PageCount; p++) { settings.ShowPage(p); Wait(); }
            settings.ShowPage(1);
            Wait();
            s.Look = "Dark";
            win.ApplySettings();
            Wait();
            double dark = Brightness(root, "dark"), dialog = Brightness((FrameworkElement)settings.Content, "settings-dark");
            Check($"dark look: the window turns dark while it's open ({light:0.00} to {dark:0.00})", light > 0.6 && dark < 0.3);
            Check($"dark look: the settings window turns dark too ({dialog:0.00})", dialog < 0.3);
            win.SelectTab(3);
            Wait();
            var text = win.Tabs.SelectedItem as TextDocumentTab;
            Check("dark look: tabs that weren't showing turned dark too", text != null && text.Editor.Background == Theme.Paper && text.Editor.Foreground is SolidColorBrush { Color.R: > 180 });

            // Menus and lists open in windows of their own.
            var menu = Inside<Menu>(root).First();
            var file = (MenuItem)menu.Items[0];
            file.IsSubmenuOpen = true;
            Wait();
            var popup = OpenPopup(file);
            Check("dark look: menus are dark and have all their rows", popup != null && Brightness(popup, "menu") < 0.35 && popup.ActualHeight > 250);
            file.IsSubmenuOpen = false;
            win.SelectTab(0);
            Wait();
            var box = Inside<ComboBox>(win.BlockGame.GameView).First(c => c.IsEnabled && c.IsVisible);
            box.IsDropDownOpen = true;
            Wait();
            popup = OpenPopup(box);
            Check("dark look: lists that fold out are dark", popup != null && Brightness(popup, "combo") < 0.35);
            box.IsDropDownOpen = false;

            // A question in the dark look: press its buttons.
            MessageBoxResult Answer(MessageBoxButton buttons, string press)
            {
                win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    var q = Application.Current.Windows.OfType<Window>().First(w => w.Title == "Question");
                    Brightness((FrameworkElement)q.Content, "question");
                    if (press == "") { q.Close(); return; }
                    Inside<Button>(q).First(b => (string)b.Content == press).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                });
                return MessageBox.Show(win, "Save changes to \"My Game\"?", "Question", buttons, MessageBoxImage.None);
            }
            Check("dark look: questions give the right answer", Answer(MessageBoxButton.YesNoCancel, "Yes") == MessageBoxResult.Yes && Answer(MessageBoxButton.YesNoCancel, "No") == MessageBoxResult.No
                && Answer(MessageBoxButton.YesNoCancel, "") == MessageBoxResult.Cancel && Answer(MessageBoxButton.YesNo, "") == MessageBoxResult.No && Answer(MessageBoxButton.OKCancel, "OK") == MessageBoxResult.OK);

            // Sizes
            double Bar() => win.Shortcuts.ActualHeight;
            double Tab() => Inside<TabItem>(win.Tabs).First().ActualHeight;
            double bar = Bar(), tab = Tab();
            s.ToolIconSize = 32; s.TabSize = 20; s.TextSize = 20; s.Scale = 120;
            win.ApplySettings();
            Wait();
            Check("sizes: shortcut icons get bigger", Bar() > bar + 10);
            Check("sizes: tabs get bigger", Tab() > tab + 8);
            Check("sizes: text gets bigger", text!.Editor.FontSize == 20);
            Check("sizes: everything gets bigger", Math.Abs(root.LayoutTransform.Value.M11 - 1.2) < 0.001);
            Check("sizes: page buttons can still be clicked", win.BlockGame.GameView.PageButtonsFree);

            s.ShowToolbar = s.ShowStatusBar = s.ShowBlocksPanel = s.ShowEmulatorPanel = s.LineNumbers = false;
            win.ApplySettings();
            Wait();
            Check("show and hide: every part can be hidden", !win.Shortcuts.IsVisible && !win.BottomBar.IsVisible && !win.Palette.IsVisible && !win.RightPanel.IsVisible);
            bool gone = !text.Editor.TextArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Editing.LineNumberMargin>().Any();
            s.LineNumbers = true;
            win.ApplySettings();
            Check("text editor: line numbers can be turned off and on", gone && text.Editor.TextArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Editing.LineNumberMargin>().Count() == 1);

            s.RecentFiles.Add("x");
            settings.Reset();
            Wait();
            Check($"settings: back to how it was ({Brightness(root, "reset"):0.00})", !Theme.Dark && s.Scale == 100 && s.RecentFiles.Contains("x") && win.Palette.IsVisible && Math.Abs(Brightness(root, "reset") - light) < 0.1 && Math.Abs(Bar() - bar) < 1);
            s.RecentFiles.Remove("x");
        }
        finally
        {
            s.ResetLook();
            settings?.Close();
            win.BlockGame.Load(SampleGames.Blank("My Game"), null);
            win.Close();
            Theme.Apply(s);
        }
    }
}
