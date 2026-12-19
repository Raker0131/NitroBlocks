using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Testing games 13 to 18 for the blocks about the console itself, and two small apps that use the same blocks.</summary>
public static partial class TestGames
{
    /// <summary>Writes something over what was there before, up to the end of the line.</summary>
    static Block Line(string screen, int row, params object[] parts) => Text(screen, 1, row, Join(parts.Append("                              ").ToArray()));
    static Block Near(object n) => B("round", n);
    static Block Verdict(Block good, string yes, string no) => IfElse(good, new[] { B("textcolor", "top", "green"), Line("top", 22, yes) }, new[] { B("textcolor", "top", "orange"), Line("top", 22, no) });

    static GameProject ThisConsole()
    {
        var p = New("13 This Console", 60, new[] { "closed" });
        On(p.Stage, All(B("start"), Set("closed", 0), Lines("top", 1, 1, "THIS CONSOLE", "Is everything here right?"), Forever(All(
            Line("top", 6, "Owner: ", B("infotext", "owner's name")),
            Line("top", 8, B("infotext", "owner's message")),
            Line("top", 10, "Birthday: ", B("infotext", "birthday")),
            Line("top", 12, "Color: ", B("infotext", "favorite color")),
            Line("top", 14, "Language: ", B("infotext", "language")),
            Line("bottom", 1, "Console: ", B("infotext", "kind of console")),
            Line("bottom", 3, B("infotext", "wireless address")),
            Line("bottom", 6, "Battery: ", B("infonumber", "battery %"), " %"),
            Line("bottom", 8, "Volume: ", B("infonumber", "volume %"), " %"),
            IfElse(B("charging"), new[] { Line("bottom", 10, "Charger: plugged in") }, new[] { Line("bottom", 10, "Charger: not plugged in") }),
            Line("bottom", 13, B("datetext", "weekday")),
            Line("bottom", 15, B("datetext", "date (December 31, 2026)")),
            Line("bottom", 17, B("datetext", "time with seconds")),
            Line("bottom", 20, "Closed and opened: ", Var("closed"), " times"),
            If(B("lidclosed"), B("waituntil", B("not", B("lidclosed"))), Change("closed", 1)),
            B("wait", 0.1)))));
        return p;
    }

    /// <summary>Uses files in a folder of its own, and says which step went wrong.</summary>
    static GameProject CardTest()
    {
        const string Dir = "/NitroBlocks test/";
        var p = New("14 Memory Card Test", 60, new[] { "step", "bad", "starts", "gold", "i", "right" });
        p.Lists.Add("numbers");
        p.Sounds.Add(Win()); p.Sounds.Add(Crash());
        int row = 4;
        Block[] Step(string name, Block[] work, Block good)
        {
            int at = row; row += 2;
            return All(Text("top", 1, at, name), work, IfElse(good, new[] { Text("top", 26, at, "ok") }, new[] { Text("top", 26, at, "BAD"), Change("bad", 1) }), B("wait", 0.1));
        }
        On(p.Stage, All(B("start"), Set("bad", 0), Lines("top", 1, 1, "MEMORY CARD TEST"),
            If(B("not", B("cardhere")), Text("top", 1, 4, "No memory card was found."), B("playsound", "crash"), B("stop", "this script")),
            Step("Folder", All(B("makefolder", Dir), B("openfolder", Dir)), B("contains", B("foldername"), "NitroBlocks test")),
            Step("Write a file", All(B("newtext"), B("addline", "first line"), B("addline", Join("gold: ", 25)), B("savetext", "One.txt")), And(B("worked"), B("fileexists", "One.txt"))),
            Step("Read it again", All(B("newtext"), B("opentext", "One.txt", 0)), And(B("contains", B("readline", 2), "gold: 25"), B("eq", B("textlines"), 2))),
            Step("Copy, rename", All(B("deletefile", "Two.txt"), B("copyfile", "One.txt", "Three.txt"), B("renamefile", "Three.txt", "Two.txt")), And(B("fileexists", "Two.txt"), B("not", B("fileexists", "Three.txt")))),
            Step("100 lines", All(B("deletefile", "Long.txt"), Set("i", 0), B("repeat", 100, new[] { Change("i", 1), B("addtofile", Join("line ", Var("i")), "Long.txt") }), B("opentext", "Long.txt", 0)), And(B("eq", B("textlines"), 100), B("contains", B("readline", 100), "line 100"))),
            Step("Delete", All(B("deletefile", "Two.txt"), B("deletefile", "Long.txt")), B("not", B("or", B("fileexists", "Two.txt"), B("fileexists", "Long.txt")))),
            Step("Save the game", All(Set("gold", 77), B("listclear", "numbers"), B("listadd", 12, "numbers"), B("savegame", 1), Set("gold", 0), B("listclear", "numbers"), B("loadgame", 1)), And(B("eq", Var("gold"), 77), B("eq", B("listget", 1, "numbers"), 12))),
            Set("starts", B("add", B("kept", "starts"), 1)), B("keep", Var("starts"), "starts"),
            Text("bottom", 1, 2, Join("Started ", Var("starts"), " times so far.")),
            Lines("bottom", 1, 5, "Turn the console off and start", "this again. The number has to", "go up by 1 every time.", "", "Then look at the card on your", "PC. There's a new folder called", "\"NitroBlocks test\" with the", "file One.txt in it."),
            IfElse(B("eq", Var("bad"), 0), new[] { B("playsound", "win"), B("textcolor", "top", "green"), Text("top", 1, 20, "GOOD! The memory card works.") }, new[] { B("playsound", "crash"), B("textcolor", "top", "orange"), Text("top", 1, 20, Join(Var("bad"), " steps went wrong.")) })));
        return p;
    }

    static GameProject MicTest()
    {
        var p = New("15 Microphone Test", 60, new[] { "loudest", "busy" });
        On(p.Stage, All(B("start"), Set("loudest", 0), Set("busy", 0), Lines("top", 1, 1, "MICROPHONE TEST", "", "Be quiet: a low number.", "Talk: it goes up.", "Blow, whistle, sing a note."),
            Lines("bottom", 1, 14, "A  record 3 seconds", "B  play it", "X  play it like a squirrel", "Y  play it like a giant"), Forever(If(Is("busy", 0), All(
                Line("top", 13, "Loudness: ", Near(B("loudness"))), If(B("gt", B("loudness"), Var("loudest")), Set("loudest", B("loudness"))), Line("top", 15, "Loudest: ", Near(Var("loudest"))),
                IfElse(B("blowing"), new[] { Line("top", 17, "Blowing: YES") }, new[] { Line("top", 17, "Blowing: no") }),
                Line("top", 19, "Pitch: ", Near(B("pitch")), " Hz"), Line("top", 21, "Piano key: ", Near(B("pitchnote"))))), B("wait", 0.1))));
        On(p.Stage, All(B("onkey", "A"), If(Is("busy", 0), All(Set("busy", 1), Line("bottom", 11, "RECORDING... say something"), B("recwait", 1, 3), Line("bottom", 11, "Recorded ", B("recsecs", 1), " seconds"), Set("busy", 0)))));
        foreach (var (key, speed) in new[] { ("B", 100), ("X", 190), ("Y", 60) })
            On(p.Stage, B("onkey", key), If(Is("busy", 0), Set("busy", 1), Line("bottom", 11, "Playing"), B("recplaywait", 1, speed), Line("bottom", 11, "Done"), Set("busy", 0)));
        var bar = Thing(p, "Bar", 1, Costume.From("bar", Box(8, 8, 0x40C878)));
        On(bar, B("start"), Forever(B("goto", B("sub", B("mul", 2.2, B("loudness")), 112), 50)));
        return p;
    }

    static GameProject Learning()
    {
        var p = New("16 Learning Sounds", 60, new[] { "which", "ready", "right" });
        p.Sounds.Add(Tick());
        On(p.Stage, All(B("start"), Set("ready", 0), Lines("top", 1, 1, "LEARNING SOUNDS", "It learns 3 sounds from you:", "words, a clap, a whistle...", "Every one is asked for twice."), B("forget"), B("wait", 1),
            Set("which", 1), B("repeat", 3, All(
                B("repeat", 2, All(Line("bottom", 3, "Make sound ", Var("which"), " now"), Choose(new[]
                {
                    (Is("which", 1), new[] { B("teach", 1) }), (Is("which", 2), new[] { B("teach", 2) }),
                }, B("teach", 3)), B("playsound", "tick"), Line("bottom", 3, "Thank you!"), B("wait", 1))), Change("which", 1))),
            Line("bottom", 3, "Now make any of them again"), Set("ready", 1)));
        for (int i = 1; i <= 3; i++)
            On(p.Stage, B("onheard", i), If(Is("ready", 1), Line("top", 12, "That was sound " + i), Line("top", 14, "Sure: ", Near(B("heardsure")), " %")));
        On(p.Stage, B("onkey", "Select"), B("restart"));
        return p;
    }

    /// <summary>Records, and plays it back at the height that the stylus says.</summary>
    internal static GameProject VoiceChanger()
    {
        var p = New("Voice Changer", 60, new[] { "speed", "recording", "has one" });
        p.Author = "NitroBlocks";
        On(p.Stage, All(B("start"), Set("speed", 100), Set("recording", 0), Set("has one", 0), Lines("top", 1, 2, "VOICE CHANGER", "", "Hold A and say something.", "Let go, and you hear it.", "", "Stylus: giant or squirrel", "B: again", "X: save it as Voice.wav"),
            Text("bottom", 1, 12, "giant"), Text("bottom", 23, 12, "squirrel"),
            Forever(If(B("touchdown"), Set("speed", B("add", 120, B("mul", 0.7, B("touchx"))))), Line("bottom", 2, "Speed: ", Near(Var("speed")), " %"), IfElse(Is("recording", 1), new[] { Line("top", 21, "RECORDING") }, new[] { Line("top", 21, "Loudness: ", Near(B("loudness"))) }))));
        On(p.Stage, B("onkey", "A"), B("stopsounds"), Set("recording", 1), B("recstart", 1));
        On(p.Stage, B("onkeyup", "A"), B("recstop"), Set("recording", 0), Set("has one", 1), B("wait", 0.1), B("recplay", 1, Var("speed")));
        On(p.Stage, B("onkey", "B"), If(Is("has one", 1), B("stopsounds"), B("recplay", 1, Var("speed"))));
        On(p.Stage, B("onkey", "X"), If(Is("has one", 1), B("recsave", 1, "Voice.wav"), IfElse(B("worked"), new[] { Text("bottom", 1, 21, "Saved.       ") }, new[] { Text("bottom", 1, 21, "Didn't work.") })));
        var knob = Thing(p, "Knob", 1, Costume.From("knob", Target()));
        On(knob, B("start"), Forever(B("goto", B("div", B("sub", Var("speed"), 120), 0.7), -20)));
        return p;
    }
}
