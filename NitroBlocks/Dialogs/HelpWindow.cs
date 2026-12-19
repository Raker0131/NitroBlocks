using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NitroBlocks.Dialogs;

/// <summary>Short guides for everything NitroBlocks can do.</summary>
public sealed class HelpWindow : Window
{
    /// <summary>Title, then lines. "# " starts a small heading, "1. " a step, "- " a point.</summary>
    static readonly (string Title, string Text)[] Topics =
    {
        ("Make your first game", """
            Your game is in the Game tab. It starts empty: one Stage and no sprites.
            # Steps
            1. Click the + at the bottom to add a sprite: draw one, or upload a picture.
            2. Drag "when game starts" from Events into the empty space.
            3. Put a "forever" block under it, and "move 2 steps" inside that.
            4. Press Run (F5). The game plays on the right.
            # Good to know
            - Change blocks while the game runs: the running game changes too.
            - Right-click a block to turn it into a related one ("change x by" into "set x to"), to write a comment on it, or to copy or delete it. Ctrl+Z undoes anything.
            - File > Example Games has finished games to take apart.
            - Build (Ctrl+B) saves your game as a .nds file.
            """),
        ("Two screens and the stylus", """
            The DS has two screens. Every sprite starts on one of them, and you pick which in the box at the bottom left.
            - Positions go from -128 (left) to 127 (right) and from -96 (bottom) to 95 (top) on each screen.
            - Only the bottom screen feels the stylus. In the emulator, the mouse is the stylus.
            - The blocks in Two Screens move sprites from one screen to the other.
            - Click the Stage (right of the sprites): its Backdrops tab has a picture for each screen.
            """),
        ("Games in 3D", """
            File > New 3D Game starts an empty game with the 3D blocks in view.
            - "turn into 3D" makes a sprite a 3D thing. Pick one of the built-in models, or upload your own on the Models page (.fbx, .glb, .gltf, .obj or .stl).
            - "rotate X", "rotate Y" and "rotate Z" turn a 3D sprite in all three ways: X nods back and forth, Y spins it around, Z leans it to the side. Y is the same as its direction.
            - The Document button above the 3D blocks shows how to use each one, with pictures.
            - The camera can follow a sprite, look through its eyes, or stand anywhere.
            - The DS draws about 2,000 triangles at once. The Budget page shows how many your game uses.
            - Only one screen is 3D. The other one can show text, sprites and the pen.
            """),
        ("Games for more players", """
            With the Multiplayer blocks, DSes near each other play together without the internet.
            # Steps
            1. Put "look for other players" under "when game starts". DSes with the same game find each other by themselves, and each gets its own player number.
            2. In your own sprite, use "share this sprite with the others" once.
            3. Make a second sprite for the other player. In a forever block: "look like (your sprite) of player 2". To work on both DSes, use the other one's number: 3 minus "my player number".
            4. Press Run, then the button with two people under the screens. It opens a second DS. Up to 4 fit on your PC.
            # Things everybody should know about
            - "tell all players" starts "when I receive" on every DS, also on your own. It can take a number along.
            - "set my shared number" is for points and lives. The others can read it any time.
            - Variables and normal broadcasts stay on one DS.
            - Let only one DS decide where enemies or prizes go: "am I the first player?" is true on just one. Then tell the others.
            # On real DSes
            - Every DS needs its own copy of the game, and it has to be the same version. Sending the game to a DS without one (Download Play) only works for games signed by Nintendo.
            - Up to 8 players, if they're close to each other.
            - Tested with a DSi and a DSi XL playing together.
            - File > Example Games > Multiplayer > Star Race is a game to learn from.
            """),
        ("Saving, files and books", """
            # Save the game
            - "save game in slot 1" writes all variables and lists onto the memory card, "load game from slot 1" gets them back.
            - "save number as" keeps one number under a name, like a high score.
            # Files
            - The Files blocks go through folders, read text files and books, and make, copy, rename and delete files.
            - "open text file" with 30 letters per line is for reading. Use 0 when you want to change the text.
            - File > Example Games > Apps > File Explorer is a whole app made with these blocks.
            # In the emulator
            - The button with the memory card under the screens has "Open the memory card folder". That folder on your PC is the memory card. Put files in before the game starts.
            # On a real DS
            - Start the game from the SD card of a DSi, or from a flashcard. Saves go into a folder called NitroBlocks.
            - Make a copy of your SD card on your PC first. Files that a game deletes are gone for good.
            - A running game with these blocks can't be changed while it runs. Press Run again.
            """),
        ("Microphone", """
            # Microphone
            - "loudness", "blowing into the microphone?" and "pitch" tell what it hears. Sounds can be recorded, played faster or slower, and saved as .wav.
            - It can learn up to 8 sounds, like a word or a clap: "learn the next sound I hear", two or three times each. Then "when I hear sound 1" starts. It knows the sounds you taught it, not every word there is.
            # In the emulator
            - The button with the memory card under the screens says if games may use your PC's microphone.
            """),
        ("Upload files and choose their size", """
            Every picture, sound and 3D model you upload opens in its own editor first.
            # Room in the game
            - Type how many KB or MB it may take and press Enter, or drag the slider. NitroBlocks finds the best quality that fits.
            - You see or hear the result before you add it.
            # What gets smaller
            - Backdrops get fewer pixels, but still fill the whole screen. Costumes get smaller; "set size to" makes them big again.
            - Sounds get duller. Cutting off a part you don't need saves room without that.
            - 3D models get fewer polygons and smaller pictures.
            # Change it later
            - Use "Crop, turn, size…" for pictures, "Quality and size…" for sounds and "Change size and looks…" for models.
            - Backdrops and sounds can get their full quality back. Costumes and models can't: upload the file again for that.
            # How much fits
            - All costumes together: 128 KB. Backdrops, sounds, models and blocks together: 3 MB. The Budget page shows what takes the most.
            """),
        ("Open and change a DS game", """
            Open your own copy of a game with Ctrl+R. NitroBlocks never changes the file until you save it.
            - The Files tab shows every file in the game. Double-click one to open it: text, sounds, or bytes.
            - The Images tab shows the pictures it found. You can save them, or put your own in their place.
            - Save with another name, so you keep the original.
            - To share what you changed, use Build > Export Mod Patch. Never share the game itself.
            """),
        ("Mods made of blocks", """
            File > New Mod of the Open Game makes a tab with blocks that run inside another game.
            # Keep a number the same
            1. Run the game and open the Memory Finder (Ctrl+M).
            2. Search for the number you see, like your coins. Play until it changes, then search for the new number. Do that until one place is left.
            3. Double-click that place to add it to My finds, then pick "Make a mod block" in its ... menu.
            4. Press Run on the mod's page.
            # Change the game's code
            1. Open the Code Viewer (Ctrl+E) and find the function that does it. "What changes this?" in the Memory Finder shows which code writes a number.
            2. Right-click a line and pick "Make a mod block".
            # Good to know
            - File > Example Games > Mods > Star Catcher Cheats is a small mod to learn from.
            - Other versions of a game, like the European one, have other addresses.
            - Mods were tested with homebrew and with games made here. Big commercial games may do things NitroBlocks doesn't expect.
            """),
        ("Patch files", """
            A patch has only the differences between a game and its changed version. It's the normal way to share a mod.
            # Make one
            - Build > Export Mod Patch, or the share button on a mod's page.
            - BPS is the best choice: it checks that people use it on the right game. xdelta works everywhere too. IPS is for old programs and small games.
            # Use one
            - Build > Apply a Mod Patch, or drop the file on the window. It works with .bps, .xdelta, .ips and .ups.
            - The result is saved as a new file. Your game stays the way it was.
            """),
        ("Convert files", """
            Tools > Convert Files for DS turns pictures, animations, fonts, sounds and 3D models into files that DS homebrew can use.
            - In your own block games you don't need this: just upload the file on the Costumes, Backdrops, Sounds or Models page.
            - An animated GIF becomes one costume for each of its pictures.
            """),
        ("Play on a real DS", """
            1. Make your game with Build (Ctrl+B).
            2. Copy the .nds file to the memory card of a flashcard, or to a DSi or 3DS that can run homebrew (with TWiLight Menu++).
            3. Start it from the menu there.
            - Tested on a real DSi and a DSi XL. If something is different on your DS, that's a bug worth reporting.
            """),
        ("Keys", """
            # In the emulator
            - Arrow keys: D-pad. Z: A. X: B. A: Y. S: X. Q: L. W: R.
            - Enter: Start. Backspace: Select. Mouse: stylus.
            - Player 2, when there is one: I J K L: D-pad. U: A. O: B. Y: X. P: Y.
            - These are the keys from the start. You can change all of them: View > Settings > Controls.
            # With a controller
            - Connect it with a cable or Bluetooth, and play. The D-pad and the left stick are the D-pad.
            - View > Settings > Controls shows if it's connected, and lets you choose what every button does.
            - A second controller plays as player 2.
            # Everywhere
            - F5 runs, F6 pauses, Shift+F5 stops. Ctrl+B builds.
            - Ctrl+R opens a DS game. Ctrl+O opens any file. Ctrl+S saves.
            - Ctrl+M: Memory Finder. Ctrl+E: Code Viewer. Ctrl+Shift+D: Debugger.
            - Ctrl+F finds blocks, text or bytes. Ctrl and the mouse wheel zooms.
            """),
    };

    readonly ListBox _list = new() { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(6, 10, 6, 10) };
    readonly StackPanel _text = new() { Margin = new Thickness(26, 18, 26, 26), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };

    public HelpWindow()
    {
        Theme.DressEarly(this);
        Title = "Guide";
        Width = 860;
        Height = 580;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _list.Background = Theme.Tone(0xF9F9FB);
        _list.BorderBrush = Theme.Tone(0xD4D8E0);
        foreach (var (title, _) in Topics) _list.Items.Add(new ListBoxItem { Content = title, Padding = new Thickness(10, 7, 10, 7) });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _text, Background = Theme.Tone(0xFFFFFF) };
        _list.SelectionChanged += (_, _) => { Fill(_list.SelectedIndex); scroll.ScrollToTop(); };
        var grid = new Grid { ColumnDefinitions = { new() { Width = new GridLength(215) }, new() } };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(_list);
        grid.Children.Add(scroll);
        Content = grid;
        _list.SelectedIndex = 0;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    public void Show(int topic) => _list.SelectedIndex = topic;
    internal static int Count => Topics.Length;

    void Fill(int topic)
    {
        if (topic < 0) return;
        _text.Children.Clear();
        _text.Children.Add(new TextBlock { Text = Topics[topic].Title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        foreach (var raw in Topics[topic].Text.Split('\n'))
        {
            var line = raw.Trim('\r', ' ');
            if (line.Length == 0) continue;
            if (line.StartsWith("# ")) { _text.Children.Add(new TextBlock { Text = line[2..], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4), Foreground = Theme.MainInk }); continue; }
            int dot = line.IndexOf(". ");
            bool step = dot == 1 && char.IsDigit(line[0]), point = line.StartsWith("- ");
            if (!step && !point) { _text.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), LineHeight = 20 }); continue; }
            var mark = new TextBlock { Text = step ? line[..2] : "•", Width = 22, Foreground = Theme.Tone(0x60667A), LineHeight = 20 };
            DockPanel.SetDock(mark, Dock.Left);
            _text.Children.Add(new DockPanel { Margin = new Thickness(0, 3, 0, 3), Children = { mark, new TextBlock { Text = line[(step ? 3 : 2)..], TextWrapping = TextWrapping.Wrap, LineHeight = 20 } } });
        }
    }
}
