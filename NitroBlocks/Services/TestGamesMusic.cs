using NitroBlocks.Game;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

public static partial class TestGames
{
    public const string TestMusic = "/Test.mp3", TestPicture = "/Test.bmp";

    /// <summary>For a real DSi: every music block and the picture blocks, one button each. Test.mp3 and Test.bmp go into the SD card's top folder.</summary>
    internal static GameProject MusicPictureTest()
    {
        var p = New("19 Music and Pictures Test", 60, new[] { "ok" });
        Block Said(string what) => Line("bottom", 23, what);
        On(p.Stage, All(B("start"), B("backdrop", "top", "dark"),
            Lines("bottom", 1, 1, "MUSIC AND PICTURES TEST", "Needs Test.mp3 and Test.bmp", "in the SD card's top folder.", "A: play music  B: pause/go on", "X: stop the music", "Y: show the music's picture", "L: show Test.bmp", "R: show the backdrop again"),
            Forever(Line("bottom", 17, "Time ", Near(B("musictime")), " of ", Near(B("musiclength")), " secs"),
                IfElse(B("musicplaying"), new[] { Line("bottom", 19, "Playing: yes") }, new[] { Line("bottom", 19, "Playing: no") }))));
        On(p.Stage, All(B("onkey", "A"), Said("Starting the music..."), B("musicplay", TestMusic),
            IfElse(B("worked"), All(Said("The music plays."), Line("top", 1, "Name: ", B("musicinfo", "name")), Line("top", 3, "Artist: ", B("musicinfo", "artist")), Line("top", 5, "Album: ", B("musicinfo", "album"))),
                new[] { Said("No Test.mp3, or not a DSi.") })));
        On(p.Stage, All(B("onkey", "B"), IfElse(B("musicplaying"), new[] { B("musicpause"), Said("Paused.") }, new[] { B("musicresume"), Said("Goes on.") })));
        On(p.Stage, All(B("onkey", "X"), B("musicstop"), Said("Stopped.")));
        On(p.Stage, All(B("onkey", "Y"), Said("Making the picture..."), B("cleartext", "top"), B("musicshowart", "top"),
            IfElse(B("worked"), new[] { Said("That's the album cover.") }, new[] { IfElse(B("gt", B("musiclength"), 0),
                new[] { Said("Its cover isn't a .jpg, or none.") }, new[] { Said("Press A for the music first.") }) })));
        On(p.Stage, All(B("onkey", "L"), Said("Opening Test.bmp..."), B("cleartext", "top"), B("picshow", TestPicture, "top"),
            IfElse(B("worked"), new[] { Said("That's Test.bmp.") }, new[] { Said("No Test.bmp, or not a DSi.") })));
        On(p.Stage, All(B("onkey", "R"), B("pichide", "top"), Said("The backdrop is back.")));
        return p;
    }
}
