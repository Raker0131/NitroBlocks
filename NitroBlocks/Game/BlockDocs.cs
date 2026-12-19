using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Game;

/// <summary>How to use each 3D block, for the Document window. Every block in the list has to be in here (a test looks).</summary>
public static partial class BlockDocs
{
    /// <param name="What">What it does.</param>
    /// <param name="How">How to use it, one tip per line.</param>
    /// <param name="Example">A small script that uses it.</param>
    public sealed record Doc(string Op, string What, string How, params Block[] Example);

    static Block Start => B("start");
    static Block Forever(params Block[] inside) => B("forever", inside);
    static Block If(Block question, params Block[] inside) => B("if", question, inside);
    static Block Key(string key) => B("key", key);

    public static readonly (string Title, string Text, Doc[] Blocks)[] ThreeD =
    {
        ("Start here", "Make a sprite 3D first. All the other blocks work after that.", new Doc[]
        {
            new("tomodel", "Turns this sprite into a 3D model.", "Put it under \"when game starts\".\nPick a model in the menu. Your own models from the Models page are in there too.\nThe first time, it makes the sprite face away from you.",
                Start, B("tomodel", "robot"), B("goto3", 0, 10, 0)),
            new("to2d", "Turns it back into a flat sprite with its costume.", "Use it when a 3D character should become a normal picture again.",
                Start, B("tomodel", "robot"), B("wait", 2), B("to2d")),
        }),
        ("Place and move", "x is right, y is up and z is further away from you. A cube is 20 wide.", new Doc[]
        {
            new("goto3", "Puts the sprite at a place, right away.", "Type x (right), y (up) and z (further away).\nThe place is the middle of the model, so a cube with y 10 stands on the ground.",
                Start, B("tomodel", "cube"), B("goto3", 40, 10, 60)),
            new("changez", "Moves it further away or closer.", "Above 0 moves it away from you, below 0 moves it closer.\nFor x and y, use \"change x by\" and \"change y by\" from Motion.",
                Start, B("tomodel", "ball"), B("repeat", 20, new[] { B("changez", 5) })),
            new("setz", "Sets how far away it is, and leaves x and y alone.", "0 is the middle of your world.",
                Start, B("tomodel", "ball"), B("setz", 80)),
            new("standon", "Moves it up or down until its feet are at this height.", "Use 0 to put something on the ground without working out its y.",
                Start, B("tomodel", "tree"), B("goto3", 30, 0, 50), B("standon", 0)),
            new("glide3", "Moves it smoothly to a place.", "Type how many seconds it takes, then x, y and z.\nThe next block waits until it's there.",
                Start, B("tomodel", "spaceship"), Forever(B("glide3", 2, -50, 30, 50), B("glide3", 2, 50, 30, 50))),
            new("fly3", "Moves it forward, and also up or down when it's tipped.", "Tip it with \"rotate X\" first. \"move\" from Motion stays at the same height, this one doesn't.",
                Start, B("tomodel", "spaceship"), B("tilt3", 20), B("repeat", 30, new[] { B("fly3", 2) })),
            new("zpos", "Tells you how far away it is.", "Put it in a block that has room for a number.",
                Start, B("tomodel", "ball"), Forever(B("changez", 1), If(B("gt", B("zpos"), 100), B("setz", 0)))),
        }),
        ("Rotation", "There are three ways to rotate, called X, Y and Z. The colored line is what it rotates around, and the arrow shows which way numbers above 0 go. Numbers below 0 go the other way. You see the robot from behind, like in your game.", new Doc[]
        {
            new("tilt3", "X tips it backward and forward, like nodding yes.", "Above 0 lifts the front, below 0 lowers it.\nPut it in a forever block to make it flip over and over.",
                Start, B("tomodel", "robot"), Forever(B("tilt3", 5))),
            new("spin3", "Y spins it around, like shaking your head no.", "Above 0 turns it to its right, below 0 to its left.\nThis is the same as its direction, so \"move\" goes the way it looks afterwards.",
                Start, B("tomodel", "robot"), Forever(B("spin3", 5))),
            new("roll3", "Z leans it to the side, like a plane in a curve.", "Above 0 leans it to its right, below 0 to its left.",
                Start, B("tomodel", "robot"), Forever(B("roll3", 5))),
            new("setrot3", "Sets X, Y and Z at the same time.", "0, 0, 0 stands straight and faces away from you.\nDrag the sliders under the picture to find the numbers you need.",
                Start, B("tomodel", "robot"), B("setrot3", 0, 180, 0)),
            new("rotis", "Tells you how far it's rotated.", "Pick X, Y or Z in the menu. You get a number from -179 to 180.",
                Start, B("tomodel", "spaceship"), Forever(If(B("lt", B("rotis", "X"), 45), B("tilt3", 1)))),
        }),
        ("Gravity and jumping", "Turn gravity on for characters, and solid on for the things they stand on.", new Doc[]
        {
            new("gravity", "Makes the sprite fall and land on solid things.", "Turn it on for your character.\nYou also need something solid under it to land on.\nWith gravity it can't walk through walls.",
                Start, B("tomodel", "robot"), B("goto3", 0, 60, 0), B("gravity", "on")),
            new("solid", "Makes the sprite something others can stand on and bump into.", "Turn it on for the ground, walls, ramps and boxes.",
                Start, B("tomodel", "ground"), B("goto3", 0, 0, 0), B("solid", "on")),
            new("jump3", "Makes it jump.", "Only works while it stands on something, and only with gravity on.\n10 jumps as high as two and a half cubes.",
                Start, B("tomodel", "robot"), B("gravity", "on"), Forever(Services.SampleGames.DpadWalk(3).Append(If(Key("A"), B("jump3", 10))).ToArray())),
            new("onground", "Yes while it stands on something.", "Put it in an \"if\" or a \"wait until\". It only works with gravity on.",
                Start, B("tomodel", "robot"), B("gravity", "on"), B("waituntil", B("onground")), B("say", "I landed!")),
            new("atwall", "Yes while it bumps into a wall.", "Good for enemies that turn around at a wall. It only works with gravity on.",
                Start, B("tomodel", "robot"), B("gravity", "on"), Forever(B("move", 2), If(B("atwall"), B("spin3", 180)))),
            new("gravityforce", "Sets how strongly everything falls.", "1 is normal, 0.3 feels like the Moon. It's the same for all sprites.",
                Start, B("gravityforce", 0.3)),
        }),
        ("Colors and shape", "Change how a 3D model looks.", new Doc[]
        {
            new("color3", "Paints the model in one color.", "Pick \"its own colors\" to get the old colors back.",
                Start, B("tomodel", "car"), B("color3", "blue")),
            new("rgb3", "Paints it in a color you mix yourself.", "Each number goes from 0 to 100. All at 100 is white, all at 0 is black.",
                Start, B("tomodel", "car"), B("rgb3", 100, 50, 0)),
            new("skin3", "Puts one of this sprite's costumes on the model.", "Draw a pattern on the Costumes page, then pick it here.\nPick \"nothing\" to take it off.\nModels you uploaded keep their own pictures.",
                Start, B("tomodel", "cube"), B("skin3", "my pattern")),
            new("tiles3", "Repeats the costume on the model instead of stretching it.", "Use it after \"wrap costume\", for big things like the ground.",
                Start, B("tomodel", "ground"), B("skin3", "my pattern"), B("tiles3", 8)),
            new("stretch3", "Makes it wider, taller or longer.", "100 is normal, 200 is twice as big, 50 is half.",
                Start, B("tomodel", "cube"), B("stretch3", 300, 50, 100)),
        }),
        ("Characters that move", "Characters with bones (an FBX file with a skeleton, like from Mixamo) can play animations. Make and change them in the Models tab.", new Doc[]
        {
            new("playanim", "Plays an animation over and over.", "The sprite has to be a character with bones: upload one in the Models tab and turn the sprite into it.\nIt keeps playing until another animation starts or \"stop animation\".",
                Start, B("tomodel", "hero"), B("playanim", "walk")),
            new("playanimonce", "Plays an animation one time.", "It stays at its last picture, like a character that sat down.",
                Start, B("tomodel", "hero"), B("playanimonce", "wave")),
            new("playanimwait", "Plays an animation one time and waits until it's done.", "Good for a jump or an attack: the next block starts when it's over.",
                Start, B("tomodel", "hero"), Forever(If(Key("A"), B("playanimwait", "jump")))),
            new("stopanim", "Stops the animation.", "The character stands the way it was made.",
                Start, B("tomodel", "hero"), B("playanim", "walk"), B("wait", 2), B("stopanim")),
            new("animspeed", "Plays animations faster or slower.", "100 is normal, 50 half as fast, 200 twice as fast. 0 holds it still.",
                Start, B("tomodel", "hero"), B("playanim", "walk"), B("animspeed", 50)),
            new("animplaying", "Is an animation playing?", "False when none was started, after \"stop animation\", and when one that plays once is over.",
                Start, B("tomodel", "hero"), B("playanimonce", "wave"), B("waituntil", B("not", B("animplaying"))), B("say", "Hello!")),
            new("animframe", "Which picture of the animation is showing.", "1 is the first picture, 30 is one second in. It's 0 when no animation is playing.",
                Start, B("tomodel", "hero"), B("playanim", "walk"), Forever(B("say", B("animframe")))),
        }),
        ("First person", "See the world through the eyes of your character.", new Doc[]
        {
            new("eyes3", "Puts the camera in this sprite's head.", "The number is how high the eyes are above its feet.\nYou don't see the sprite itself any more.\n\"camera follows me\" goes back to seeing it from outside.",
                Start, B("tomodel", "robot"), B("gravity", "on"), B("eyes3", 25)),
            new("fps3", "Walk and look around, like in a first-person game.", "It has to be in a forever block, after \"first person\".\nThe D-pad walks. In the menu, pick what the player looks around with.",
                Start, B("tomodel", "robot"), B("gravity", "on"), B("eyes3", 25), Forever(B("fps3", 3, "the stylus", 100))),
            new("aimed3", "Yes when this sprite is in the middle of the screen and nothing solid is in front of it.", "Put it in the thing you aim at, like an enemy or a coin, not in the player.",
                Start, B("tomodel", "robot"), Forever(If(B("and", B("aimed3"), Key("R")), B("hide")))),
        }),
        ("Camera", "The camera decides what you see on the 3D screen.", new Doc[]
        {
            new("camfollow", "The camera goes along with this sprite.", "\"staying behind me\" turns with the sprite, \"looking one way\" doesn't.\nDistance is how far behind it is, height is how far above.",
                Start, B("tomodel", "car"), B("camfollow", "staying behind me", 90, 50), Forever(Services.SampleGames.DpadWalk(3))),
            new("camlook", "Turns the camera to this sprite.", "The camera stays where it is. Put it in a forever block to keep looking at something that moves.",
                Start, B("tomodel", "spaceship"), Forever(B("fly3", 1), B("camlook"))),
            new("camgo", "Puts the camera at a place, right away.", "A z below 0 is closer to you. The camera stops following.",
                Start, B("camgo", 0, 60, -150), B("camaim", 0, 10, 0)),
            new("camglide", "Moves the camera smoothly to a place.", "Type the seconds first. Good for showing your level at the start.",
                Start, B("camgo", -100, 60, -150), B("camglide", 3, 100, 60, -150)),
            new("cammove", "Moves the camera a few steps.", "Pick a way in the menu. Forward is where the camera looks.",
                Start, Forever(If(Key("up"), B("cammove", 5, "forward")), If(Key("down"), B("cammove", 5, "back")))),
            new("camaim", "Turns the camera to a place.", "Use it after \"put camera at\".",
                Start, B("camgo", 80, 60, -100), B("camaim", 0, 10, 0)),
            new("camturn", "Turns the camera to the side.", "Above 0 turns right, below 0 turns left. While it follows a sprite, it swings around it.",
                Start, Forever(If(Key("R"), B("camturn", 3)), If(Key("L"), B("camturn", -3)))),
            new("camtiltby", "Makes the camera look further up or down.", "Above 0 looks up, below 0 looks down.",
                Start, Forever(If(Key("X"), B("camtiltby", 2)), If(Key("B"), B("camtiltby", -2)))),
            new("camdir", "Sets where the camera looks with two numbers.", "Direction 0 looks away from you, 90 looks right.\nA tilt below 0 looks down.",
                Start, B("camgo", 0, 100, -150), B("camdir", 0, -30)),
            new("camzoom", "Zooms in or out.", "60 is normal. Smaller numbers zoom in, bigger ones show more.",
                Start, Forever(B("ifelse", Key("L"), new[] { B("camzoom", 25) }, new[] { B("camzoom", 60) }))),
            new("camfly", "Lets you fly the camera around with the buttons.", "It has to be in a forever block. Good for looking at a level while you make it.\nThe D-pad flies, and L and R go down and up.",
                Start, Forever(B("camfly", 4, "the stylus"))),
            new("camis", "Tells you where the camera is and how it looks.", "Pick what you want to know in the menu.",
                Start, Forever(If(B("lt", B("camis", "y position"), 10), B("cammove", 5, "up")))),
            new("camdirnow", "Tells you which way the camera looks.", "Use it to make a sprite look the same way.",
                Start, B("tomodel", "robot"), Forever(B("point", B("camdirnow")))),
        }),
        ("Light and fog", "These change the whole 3D world, so you only need them in one sprite or in the Stage.", new Doc[]
        {
            new("sun3", "Sets where the light comes from.", "Height 90 is straight above, 0 is at the side.",
                Start, B("sun3", -140, 50)),
            new("bright3", "Makes the whole world lighter or darker.", "100 is normal. Use 30 for the night.",
                Start, B("bright3", 30)),
            new("fog3", "Softly hides things that are far away.", "Pick how near the fog is, and its color. Pick \"no\" to turn it off.\nThe fog also covers the backdrop of the 3D screen.",
                Start, B("fog3", "medium", "light blue")),
            new("polys3", "Tells you how many polygons the DS draws now.", "The DS can draw 2,048 at once. When something disappears, look here first.",
                Start, Forever(B("write", B("polys3"), "bottom", 0, 0))),
        }),
        ("Models from the game's file", "Like big games on a disc: models that are named in these blocks stay in the game's .nds file on the memory card, and only take memory while they're loaded. So a game can have many more models than fit in memory at once: load what's near, take out what's far away.\nStudio also makes simpler versions of each of these models (about half, a quarter... of the size), so you can choose how much memory one may take.\nThe game has to be on the memory card, like when it's started from an SD card menu.", new Doc[]
        {
            new("ramload", "Starts loading a model from the game's file.", "The game goes on while it comes in (about 16 KB every picture). Sprites that wear the model are invisible until it's there.",
                Start, B("tomodel", "robot"), B("ramload", "robot"), B("waituntil", B("ramin", "robot")), B("say", "Here I am!")),
            new("ramloadsize", "Loads the best version of a model that fits in this much memory.", "With 100 KB you get the whole model if it's smaller, or the biggest simpler one that fits. Load it again with more to make it better.",
                Start, B("tomodel", "robot"), B("ramloadsize", "robot", 20, "KB")),
            new("ramfree", "Takes a model out of memory.", "It stays in the game's file and can be loaded again. Sprites that wear it become invisible.",
                Start, B("ramload", "robot"), B("wait", 10), B("ramfree", "robot")),
            new("ramin", "Is the model loaded?", "False while it's still coming in, and when it couldn't be found on the memory card.",
                Start, B("ramload", "robot"), B("waituntil", B("ramin", "robot"))),
            new("ramleft", "How much memory is still free for models, in KB.", "About 7,000 KB on a DSi. On a DS only what the game leaves free.",
                Start, Forever(B("write", B("ramleft"), "bottom", 0, 0))),
        }),
    };
}
