using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Library.Art;

namespace NitroBlocks.Library;

/// <summary>One look of a library sprite.</summary>
public sealed record LibraryLook(string Name, Action<Art> Draw);

/// <summary>
/// A ready-made sprite in the library: its pictures (looks) and no code. Size is the costume's width and height in
/// pixels (64 for characters, 32 for small things); every look is drawn by code on the 64 grid (see Art).
/// </summary>
public sealed record LibrarySprite(string Name, string Category, int Size, double Outline, IReadOnlyList<LibraryLook> Looks)
{
    Img[]? _made;
    public Img Picture(int look) => (_made ??= new Img[Looks.Count])[look] ??= Art.Render(Size, Size, Looks[look].Draw, Outline);

    /// <summary>The costume named like "Cat walk 1" (one look) or all of them, for a new sprite.</summary>
    public Costume MakeCostume(int look) => Costume.From(Looks.Count == 1 ? Name : Looks[look].Name, Picture(look));
    public Sprite MakeSprite() => new() { Name = Name, Costumes = Looks.Select((l, i) => Costume.From(l.Name, Picture(i))).ToList() };
}

/// <summary>
/// The library of 2D sprites: original NitroBlocks characters and things, drawn by code (nothing in it comes from another
/// program). Each sprite has one or more looks (costumes) and no code, so people can add them and give them their own.
/// </summary>
public static class SpriteLibrary
{
    public static readonly string[] Categories = { "Animals", "People", "Fantasy", "Food", "Sports", "Music", "Things", "Letters" };

    static IReadOnlyList<LibrarySprite>? _all;
    public static IReadOnlyList<LibrarySprite> All => _all ??= Make();

    static LibrarySprite S(string name, string cat, int size, params (string, Action<Art>)[] looks) =>
        new(name, cat, size, size >= 64 ? 2.6 : 3.8, looks.Select(l => new LibraryLook(l.Item1, l.Item2)).ToList());
    static LibrarySprite One(string name, string cat, Action<Art> draw, int size = 32) => S(name, cat, size, (name, draw));

    static List<LibrarySprite> Make()
    {
        var l = new List<LibrarySprite>
        {
            // ------------------------------------------------ Animals
            S("Cat", "Animals", 64, ("Cat walk 1", a => Cat(a, 0)), ("Cat walk 2", a => Cat(a, 1)), ("Cat sit", a => CatSit(a))),
            S("Dog", "Animals", 64, ("Dog walk 1", a => Dog(a, 0, false)), ("Dog walk 2", a => Dog(a, 1, false)), ("Dog bark", a => Dog(a, 0, true))),
            S("Bird", "Animals", 64, ("Bird wings up", a => Bird(a, true)), ("Bird wings down", a => Bird(a, false))),
            S("Fish", "Animals", 64, ("Fish swim 1", a => Fish(a, 0)), ("Fish swim 2", a => Fish(a, 1))),
            S("Frog", "Animals", 64, ("Frog sit", a => Frog(a, false)), ("Frog jump", a => Frog(a, true))),
            S("Bunny", "Animals", 64, ("Bunny sit", a => Bunny(a, false)), ("Bunny hop", a => Bunny(a, true))),
            S("Bee", "Animals", 64, ("Bee buzz 1", a => Bee(a, 0)), ("Bee buzz 2", a => Bee(a, 1))),
            S("Penguin", "Animals", 64, ("Penguin stand", a => Penguin(a, false)), ("Penguin wave", a => Penguin(a, true))),
            S("Turtle", "Animals", 64, ("Turtle walk", a => Turtle(a, false)), ("Turtle hide", a => Turtle(a, true))),
            S("Owl", "Animals", 64, ("Owl", a => Owl(a, false)), ("Owl blink", a => Owl(a, true))),
            S("Snail", "Animals", 64, ("Snail", a => Snail(a))),
            S("Mouse", "Animals", 64, ("Mouse", a => Mouse(a))),

            // ------------------------------------------------ People (original NitroBlocks characters)
            S("Juno", "People", 64, Kid("Juno", Juno)),
            S("Tavi", "People", 64, Kid("Tavi", Tavi)),
            S("Rosa", "People", 64, Kid("Rosa", Rosa)),
            S("Ollie", "People", 64, Kid("Ollie", Ollie)),
            S("Knight", "People", 64, ("Knight stand", a => Knight(a, false)), ("Knight sword up", a => Knight(a, true))),
            S("Astronaut", "People", 64, ("Astronaut stand", a => Astronaut(a, false)), ("Astronaut float", a => Astronaut(a, true))),

            // ------------------------------------------------ Fantasy
            S("Dragon", "Fantasy", 64, ("Dragon fly 1", a => Dragon(a, true)), ("Dragon fly 2", a => Dragon(a, false))),
            S("Ghost", "Fantasy", 64, ("Ghost float 1", a => Ghost(a, 0)), ("Ghost float 2", a => Ghost(a, 1)), ("Ghost boo", a => Ghost(a, 2))),
            S("Slime", "Fantasy", 64, ("Slime", a => Slime(a, false)), ("Slime squish", a => Slime(a, true))),
            S("Robot", "Fantasy", 64, ("Robot", a => Robot(a, false)), ("Robot light", a => Robot(a, true))),
            S("Flying Saucer", "Fantasy", 64, ("Saucer lights 1", a => Saucer(a, 0)), ("Saucer lights 2", a => Saucer(a, 1))),
            S("Wizard", "Fantasy", 64, ("Wizard", a => Wizard(a, false)), ("Wizard spell", a => Wizard(a, true))),
            S("Fuzzy Monster", "Fantasy", 64, ("Monster", a => Monster(a, false)), ("Monster roar", a => Monster(a, true))),

            // ------------------------------------------------ Food
            One("Apple", "Food", Apple), One("Banana", "Food", Banana), One("Cherries", "Food", Cherries),
            One("Cake", "Food", Cake), One("Donut", "Food", Donut), One("Pizza", "Food", Pizza),
            One("Carrot", "Food", Carrot), One("Ice Cream", "Food", IceCream), One("Cookie", "Food", Cookie), One("Watermelon", "Food", Watermelon),

            // ------------------------------------------------ Sports
            One("Soccer Ball", "Sports", SoccerBall), One("Basketball", "Sports", Basketball), One("Tennis Ball", "Sports", TennisBall),
            One("Baseball", "Sports", Baseball), One("Trophy", "Sports", Trophy, 64),
            S("Flag", "Sports", 64, ("Flag 1", a => Flag(a, 0)), ("Flag 2", a => Flag(a, 1))),

            // ------------------------------------------------ Music
            One("Drum", "Music", Drum, 64), One("Guitar", "Music", Guitar, 64), One("Music Note", "Music", Note),
            One("Keyboard", "Music", Keyboard, 64), One("Trumpet", "Music", Trumpet, 64), One("Microphone", "Music", Microphone),

            // ------------------------------------------------ Things
            One("Star", "Things", Star), One("Heart", "Things", Heart),
            S("Coin", "Things", 32, ("Coin 1", a => Coin(a, 0)), ("Coin 2", a => Coin(a, 1)), ("Coin 3", a => Coin(a, 2)), ("Coin 4", a => Coin(a, 1))),
            One("Gem", "Things", Gem), One("Key", "Things", Key),
            S("Chest", "Things", 64, ("Chest closed", a => Chest(a, false)), ("Chest open", a => Chest(a, true))),
            S("Rocket", "Things", 64, ("Rocket", a => Rocket(a, 0)), ("Rocket fire 1", a => Rocket(a, 1)), ("Rocket fire 2", a => Rocket(a, 2))),
            One("Car", "Things", Car, 64), One("Tree", "Things", Tree, 64), One("Flower", "Things", Flower),
            One("Cloud", "Things", Cloud, 64), One("Sun", "Things", Sun, 64), One("Moon", "Things", Moon),
            One("Rock", "Things", Rock), One("Mushroom", "Things", Mushroom),
            S("Bomb", "Things", 32, ("Bomb 1", a => Bomb(a, 0)), ("Bomb 2", a => Bomb(a, 1))),
            S("Arrow", "Things", 32, ("Arrow right", a => Arrow(a, 0)), ("Arrow down", a => Arrow(a, 90)), ("Arrow left", a => Arrow(a, 180)), ("Arrow up", a => Arrow(a, 270))),
            S("Button", "Things", 32, ("Button up", a => Button(a, false)), ("Button pressed", a => Button(a, true))),
            S("Door", "Things", 64, ("Door closed", a => Door(a, false)), ("Door open", a => Door(a, true))),
            One("Balloon", "Things", Balloon), One("Gift", "Things", Gift), One("Lightning", "Things", Lightning),
            S("Fire", "Things", 32, ("Fire 1", a => Fire(a, 0)), ("Fire 2", a => Fire(a, 1))),
            One("Crate", "Things", Crate), One("Bricks", "Things", Bricks), One("Spikes", "Things", Spikes),
            S("Portal", "Things", 64, ("Portal 1", a => Portal(a, 0)), ("Portal 2", a => Portal(a, 1))),
        };
        // ------------------------------------------------ Letters and numbers: a round tile each
        uint[] tiles = { 0xE8503A, 0xF29A38, 0xE6C229, 0x58B848, 0x2EA8C8, 0x4A78E0, 0x8A5AD8, 0xD8509A };
        int n = 0;
        foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
        {
            uint tile = tiles[n++ % tiles.Length];
            l.Add(One((char.IsDigit(c) ? "Number " : "Letter ") + c, "Letters", a => { a.Rect(4, 4, 56, 56, 14, tile); a.Shine(14, 11, 4, 2.5); a.Text(c.ToString(), 40, 0xFFFFFF, 32, 34); }));
        }
        return l;
    }

    // ================================================================ Animals

    static void Cat(Art a, int f)
    {
        uint fur = 0xF4A340, far = Shade(fur, 0.78);
        int s = f == 0 ? 4 : -4;
        a.Tube("M14,36 Q3,30 7,15", 4, fur);
        a.Rect(16 - s, 42, 6, 14, 3, far); a.Rect(37 + s, 42, 6, 14, 3, far);
        a.Ell(29, 38, 17, 10, fur);
        a.Line("M22,29 Q24,33 22,37", 2.2, far); a.Line("M28,28 Q30,33 28,37", 2.2, far);
        a.Rect(21 + s, 43, 6, 14, 3, fur); a.Rect(41 - s, 43, 6, 14, 3, fur);
        CatHead(a, 47, 26, fur);
    }

    static void CatHead(Art a, double x, double y, uint fur)
    {
        a.Shape($"M{x - 10},{y - 4} L{x - 9},{y - 16} L{x - 2},{y - 9} Z", fur);
        a.Shape($"M{x + 1},{y - 10} L{x + 8},{y - 17} L{x + 10},{y - 4} Z", fur);
        a.Ell(x, y, 12, 10.5, fur);
        a.Shape($"M{x - 8},{y - 7} L{x - 7.5},{y - 13} L{x - 4},{y - 9} Z", 0xF6A8B8, false);
        a.Shape($"M{x + 3},{y - 9} L{x + 7},{y - 13} L{x + 8},{y - 7} Z", 0xF6A8B8, false);
        a.Eye(x - 4, y - 1, 3, 0.5); a.Eye(x + 5, y - 1, 3, 0.5);
        a.Shape($"M{x - 1},{y + 4} L{x + 2},{y + 4} L{x + 0.5},{y + 6} Z", 0xE86A8A, false);
        a.Line($"M{x - 3},{y + 7} Q{x + 0.5},{y + 9} {x + 4},{y + 7}", 1.6);
        a.Line($"M{x - 15},{y + 3} L{x - 7},{y + 4} M{x + 16},{y + 3} L{x + 8},{y + 4}", 1.2);
    }

    static void CatSit(Art a)
    {
        uint fur = 0xF4A340, far = Shade(fur, 0.78);
        a.Tube("M42,54 Q56,54 54,38", 4, fur);
        a.Ell(32, 44, 14, 14, fur);
        a.Ell(32, 47, 8, 9, Shade(fur, 1.45), false);
        a.Rect(23, 46, 6, 12, 3, fur); a.Rect(35, 46, 6, 12, 3, fur);
        a.Line("M21,38 Q23,42 21,45 M43,38 Q41,42 43,45", 2.2, far);
        CatHead(a, 32, 22, fur);
    }

    static void Dog(Art a, int f, bool bark)
    {
        uint fur = 0xB97A4A, far = Shade(fur, 0.78), light = Shade(fur, 1.5);
        int s = f == 0 ? 4 : -4;
        a.Tube("M13,34 Q5,28 9,19", 4, fur);
        a.Rect(16 - s, 42, 6, 14, 3, far); a.Rect(36 + s, 42, 6, 14, 3, far);
        a.Ell(28, 38, 17, 10, fur);
        a.Ell(20, 34, 6, 5, far, false);
        a.Rect(21 + s, 43, 6, 14, 3, fur); a.Rect(40 - s, 43, 6, 14, 3, fur);
        a.Ell(45, 25, 11, 10, fur);
        a.Ell(54, 30, 8, bark ? 4 : 5.5, light);
        if (bark) a.Shape("M48,33 L61,33 Q58,40 50,38 Z", 0x8A2A3A);
        a.Ell(61, 27.5, 2.6, 2.2, Ink, false);
        a.Shape("M37,17 Q31,22 35,34 Q42,31 42,20 Z", far);
        a.Eye(48, 22, 3, 0.6);
        a.Rect(34, 31, 14, 4, 2, 0xE04848);
    }

    static void Bird(Art a, bool up)
    {
        uint blue = 0x4FA8E8;
        string wl = up ? "M20,34 Q6,24 8,12 Q18,20 24,30 Z" : "M20,36 Q6,44 8,54 Q18,46 24,40 Z";
        string wr = up ? "M44,34 Q58,24 56,12 Q46,20 40,30 Z" : "M44,36 Q58,44 56,54 Q46,46 40,40 Z";
        a.Shape(wl, Shade(blue, 0.8)); a.Shape(wr, Shade(blue, 0.8));
        a.Line("M27,50 L25,58 M37,50 L39,58", 2.4, 0xF29A38);
        a.Shape("M30,20 Q32,12 36,16", blue);
        a.Ell(32, 36, 15, 15, blue);
        a.Ell(32, 42, 9, 7, Shade(blue, 1.6), false);
        a.Eye(26, 31, 3.6); a.Eye(38, 31, 3.6);
        a.Shape("M28.5,36 L35.5,36 L32,41 Z", 0xF29A38);
    }

    static void Fish(Art a, int f)
    {
        uint c = 0xFF8A3D;
        a.Shape(f == 0 ? "M16,32 L3,21 L5,43 Z" : "M16,32 L6,23 L3,40 Z", Shade(c, 0.85));
        a.Shape("M26,22 Q32,12 42,21 Z", Shade(c, 0.85));
        a.Ell(32, 33, 19, 13, c);
        a.Line("M27,22 Q24,33 27,44 M33,21 Q30,33 33,45", 3, 0xFFFFFF);
        a.Eye(42, 30, 3.6, 0.5);
        a.Line("M49,37 Q46,39 49,40", 1.8);
        a.Shape(f == 0 ? "M31,40 L26,48 L35,44 Z" : "M31,40 L28,49 L36,45 Z", Shade(c, 0.85));
    }

    static void Frog(Art a, bool jump)
    {
        uint g = 0x6CC24A, d = Shade(g, 0.78);
        if (jump)
        {
            a.Tube("M22,46 L14,58", 6, d); a.Tube("M42,46 L50,58", 6, d);
            a.Ell(32, 36, 14, 16, g);
            a.Tube("M22,32 L10,20", 5, g); a.Tube("M42,32 L54,20", 5, g);
            a.Ell(32, 22, 15, 10, g);
            a.Ell(24, 14, 6, 6, g); a.Ell(40, 14, 6, 6, g);
            a.Eye(24, 14, 3.8, 0, -0.4); a.Eye(40, 14, 3.8, 0, -0.4);
            a.Ell(32, 27, 6, 4, 0xD04060);
            return;
        }
        a.Ell(14, 52, 8, 5, d); a.Ell(50, 52, 8, 5, d);
        a.Ell(32, 44, 18, 12, g);
        a.Ell(32, 47, 11, 7, Shade(g, 1.5), false);
        a.Ell(32, 32, 17, 11, g);
        a.Ell(22, 22, 7, 7, g); a.Ell(42, 22, 7, 7, g);
        a.Eye(22, 22, 4.2); a.Eye(42, 22, 4.2);
        a.Line("M21,34 Q32,40 43,34", 2.2);
        a.Ell(18, 33, 3, 2, 0xF08AA0, false); a.Ell(46, 33, 3, 2, 0xF08AA0, false);
    }

    static void Bunny(Art a, bool hop)
    {
        uint w = 0xF4F0EC, pink = 0xF6A8B8;
        int up = hop ? -5 : 0;
        if (hop) { a.Ell(22, 26 + up, 5, 13, w); a.Ell(42, 26 + up, 5, 13, w); }
        else { a.Ell(25, 14, 5, 13, w); a.Ell(39, 14, 5, 13, w); a.Ell(25, 15, 2.2, 9, pink, false); a.Ell(39, 15, 2.2, 9, pink, false); }
        a.Ell(32, 48 + up, 12, 11, w);
        if (hop) { a.Ell(24, 60 + up, 4, 6, w); a.Ell(40, 60 + up, 4, 6, w); }
        else { a.Ell(23, 57, 6, 4, w); a.Ell(41, 57, 6, 4, w); }
        a.Ell(32, 32 + up, 13, 12, w);
        a.Eye(27, 30 + up, 3); a.Eye(37, 30 + up, 3);
        a.Ell(32, 36 + up, 2, 1.5, pink, false);
        a.Line($"M29,39 Q32,41 35,39", 1.6);
        a.Ell(24, 36 + up, 2.5, 1.8, pink, false); a.Ell(40, 36 + up, 2.5, 1.8, pink, false);
    }

    static void Bee(Art a, int f)
    {
        uint y = 0xF7D23E, wing = 0xDDF2FF;
        if (f == 0) { a.Ell(25, 18, 7, 10, wing); a.Ell(37, 18, 7, 10, wing); }
        else { a.Ell(20, 24, 10, 6, wing); a.Ell(42, 24, 10, 6, wing); }
        a.Shape("M10,36 L4,38 L10,40 Z", Ink);
        a.Ell(30, 37, 19, 13, y);
        a.Shape("M23,25 Q19,37 23,49 L28,50 Q24,37 28,24 Z", Ink, false);
        a.Shape("M33,24 Q29,37 33,50 L38,49 Q34,37 38,25 Z", Ink, false);
        a.Line("M30,24 A19,13 0 1 1 30.1,24", 2.6);
        a.Eye(44, 34, 3.4, 0.4);
        a.Line("M44,42 Q46,44 48,42", 1.6);
        a.Line("M42,25 Q44,16 48,14 M46,26 Q50,18 54,17", 1.8);
    }

    static void Penguin(Art a, bool wave)
    {
        uint body = 0x2E3648;
        a.Ell(25, 58, 6, 3, 0xF29A38); a.Ell(39, 58, 6, 3, 0xF29A38);
        if (wave) a.Shape("M44,32 Q56,20 58,12 Q60,22 48,40 Z", body); else a.Shape("M45,30 Q54,42 50,52 Q44,46 44,36 Z", body);
        a.Shape("M19,30 Q10,42 14,52 Q20,46 20,36 Z", body);
        a.Ell(32, 36, 14, 21, body);
        a.Ell(32, 41, 9, 15, 0xFFFFFF, false);
        a.Ell(32, 24, 10, 8, 0xFFFFFF, false);
        a.Eye(28, 23, 3); a.Eye(36, 23, 3);
        a.Shape("M29,28 L35,28 L32,33 Z", 0xF29A38);
    }

    static void Turtle(Art a, bool hide)
    {
        uint g = 0x8CCB5E, shell = 0x3F8F4A;
        if (!hide)
        {
            a.Rect(14, 42, 8, 12, 4, g); a.Rect(40, 42, 8, 12, 4, g);
            a.Shape("M8,44 L2,46 L8,48 Z", g);
            a.Ell(53, 38, 9, 8, g);
            a.Eye(55, 35, 2.8, 0.5);
            a.Line("M55,42 Q58,43 61,41", 1.6);
        }
        a.Shape("M6,46 Q8,18 32,18 Q56,18 58,46 Z", shell);
        a.Shape("M24,26 L32,22 L40,26 L38,36 L26,36 Z", Shade(shell, 1.35), false);
        a.Line("M14,40 L26,36 M50,40 L38,36 M32,22 L32,20", 2, Shade(shell, 0.7));
        a.Rect(4, 44, 56, 6, 3, Shade(shell, 0.8));
    }

    static void Owl(Art a, bool blink)
    {
        uint b = 0x9A6A42, light = 0xE8D2B0;
        a.Shape("M18,14 L22,24 L14,24 Z M46,14 L50,24 L42,24 Z", b);
        a.Ell(32, 36, 18, 22, b);
        a.Ell(32, 44, 11, 12, light, false);
        a.Line("M27,40 Q29,42 31,40 M33,44 Q35,46 37,44 M27,48 Q29,50 31,48", 1.6, Shade(b, 0.7));
        a.Ell(24, 28, 8, 8, light); a.Ell(40, 28, 8, 8, light);
        if (blink) { a.Happy(24, 29, 4); a.Happy(40, 29, 4); }
        else { a.Eye(24, 28, 5); a.Eye(40, 28, 5); }
        a.Shape("M29,34 L35,34 L32,40 Z", 0xF29A38);
        a.Line("M24,58 L22,62 M28,58 L28,62 M36,58 L36,62 M40,58 L42,62", 2.2, 0xF29A38);
    }

    static void Snail(Art a)
    {
        uint body = 0xB9D68A, shell = 0xD8884A;
        a.Shape("M6,52 Q6,44 20,44 L50,44 Q58,44 60,36 L62,52 Z", body);
        a.Line("M52,38 L50,26 M58,36 L60,24", 2.2);
        a.Ell(50, 25, 2.5, 2.5, Ink, false); a.Ell(60, 23, 2.5, 2.5, Ink, false);
        a.Ell(30, 34, 16, 16, shell);
        a.Line("M30,34 m0,0 a3,3 0 1 1 3,3 a6,6 0 1 1 -6,-6 a10,10 0 1 1 10,10", 2.4, Shade(shell, 0.65));
        a.Line("M55,46 Q57,48 59,46", 1.5);
    }

    static void Mouse(Art a)
    {
        uint g = 0xA8A8B4, pink = 0xF6A8B8;
        a.Tube("M12,44 Q2,40 6,28", 2.2, pink);
        a.Ell(28, 44, 16, 11, g);
        a.Ell(40, 24, 8, 8, g); a.Ell(40, 24, 4.5, 4.5, pink, false);
        a.Ell(46, 36, 12, 10, g);
        a.Eye(48, 33, 3, 0.5);
        a.Ell(58, 38, 2.6, 2.2, pink);
        a.Line("M52,42 L62,40 M52,43 L61,45", 1.2);
        a.Ell(22, 55, 4, 2.5, pink); a.Ell(36, 55, 4, 2.5, pink);
    }

    // ================================================================ People

    sealed record KidLook(uint Skin, uint Hair, uint Shirt, uint Pants, uint Shoes, Action<Art> Hairdo, Action<Art>? Hat = null);

    static readonly KidLook Juno = new(0xF6C9A0, 0xE8742C, 0x2EA8A0, 0x3A4A8A, 0xE04848,
        a => { a.Shape("M19,20 Q18,6 32,6 Q46,6 45,20 Q40,12 32,13 Q24,12 19,20 Z", 0xE8742C); a.Ell(18, 24, 4, 7, 0xE8742C); a.Ell(46, 24, 4, 7, 0xE8742C); });
    static readonly KidLook Tavi = new(0x9A643E, 0x2A1E1A, 0xF2C230, 0x3E8A4A, 0x3A3A4A,
        a => a.Shape("M20,18 Q20,8 32,8 Q44,8 44,18 Q38,14 32,14 Q26,14 20,18 Z", 0x2A1E1A),
        a => { a.Shape("M19,16 Q19,5 32,5 Q45,5 45,16 Z", 0xD8403A); a.Rect(36, 13, 16, 4, 2, 0xD8403A); });

    static readonly KidLook Rosa = new(0xD8A070, 0x3A2420, 0x9A5AD8, 0x2E3A5A, 0xF2F2F2,
        a => { a.Ell(45, 12, 6, 6, 0x3A2420); a.Tube("M47,14 Q54,22 50,32", 5, 0x3A2420); a.Shape("M19,20 Q18,7 32,7 Q46,7 45,20 Q38,12 30,14 Q24,15 19,20 Z", 0x3A2420); a.Ell(44, 10, 2.5, 2.5, 0xF2C230); });
    static readonly KidLook Ollie = new(0xF8D8B8, 0xF2D060, 0x3EA858, 0x8A6A4A, 0x5A3A2A,
        a => a.Shape("M19,19 Q17,6 30,7 Q36,3 40,8 Q47,9 45,19 L42,14 L38,17 L34,13 L29,17 L25,13 L22,17 Z", 0xF2D060),
        a => { a.Ell(27, 21, 4.4, 4.4, 0xFFFFFF, false); a.Ell(37, 21, 4.4, 4.4, 0xFFFFFF, false); a.Line("M22.6,21 A4.4,4.4 0 1 1 31.4,21 A4.4,4.4 0 1 1 22.6,21 M32.6,21 A4.4,4.4 0 1 1 41.4,21 A4.4,4.4 0 1 1 32.6,21 M31.4,21 L32.6,21", 1.6); });

    /// <summary>A kid's looks: stand, walk 1, walk 2, jump, wave. Arms and legs are lines from the shoulders and hips.</summary>
    static (string, Action<Art>)[] Kid(string n, KidLook k)
    {
        return new (string, Action<Art>)[]
        {
            ($"{n} stand", a => Person(a, k, "M27,47 L26,58", "M37,47 L38,58", "M24,35 L20,46", "M40,35 L44,46", false)),
            ($"{n} walk 1", a => Person(a, k, "M27,47 L21,57", "M37,47 L42,57", "M24,35 L28,46", "M40,35 L36,46", false)),
            ($"{n} walk 2", a => Person(a, k, "M27,47 L31,58", "M37,47 L33,58", "M24,35 L18,44", "M40,35 L46,44", false)),
            ($"{n} jump", a => Person(a, k, "M27,47 L20,53", "M37,47 L44,53", "M24,35 L16,24", "M40,35 L48,24", true)),
            ($"{n} wave", a => Person(a, k, "M27,47 L26,58", "M37,47 L38,58", "M24,35 L20,46", "M40,35 L48,22", true)),
        };
    }

    static void Person(Art a, KidLook k, string legL, string legR, string armL, string armR, bool smile)
    {
        a.Tube(legL, 5, k.Pants); a.Tube(legR, 5, k.Pants);
        Foot(a, legL, k.Shoes); Foot(a, legR, k.Shoes);
        a.Rect(23, 31, 18, 17, 6, k.Shirt);
        a.Tube(armL, 4.2, k.Shirt); a.Tube(armR, 4.2, k.Shirt);
        Hand(a, armL, k.Skin); Hand(a, armR, k.Skin);
        a.Ell(32, 20, 12, 12, k.Skin);
        k.Hairdo(a);
        k.Hat?.Invoke(a);
        a.Eye(27, 21, 2.6); a.Eye(37, 21, 2.6);
        a.Line(smile ? "M27,26 Q32,31 37,26" : "M28,27 Q32,29 36,27", 1.6);
        a.Ell(23.5, 25, 2, 1.4, 0xF08A8A, false); a.Ell(40.5, 25, 2, 1.4, 0xF08A8A, false);
    }

    static (double X, double Y) End(string d)
    {
        var p = d.Split(' ').Last().TrimStart('L').Split(',');
        return (double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture));
    }
    static void Foot(Art a, string leg, uint c) { var (x, y) = End(leg); a.Ell(x + 1.5, y + 1, 4.5, 3, c); }
    static void Hand(Art a, string arm, uint c) { var (x, y) = End(arm); a.Ell(x, y, 3, 3, c); }

    static void Knight(Art a, bool up)
    {
        uint steel = 0xB8C0CC, d = Shade(steel, 0.75);
        a.Tube("M27,46 L26,58", 6, d); a.Tube("M37,46 L38,58", 6, d);
        a.Ell(27, 59, 5, 3, d); a.Ell(39, 59, 5, 3, d);
        if (up) { a.Tube("M48,30 L50,4", 3.5, 0xE8ECF2); a.Rect(43, 28, 12, 4, 2, 0xC89A3A); }
        else { a.Tube("M50,40 L58,16", 3.5, 0xE8ECF2); a.Rect(45, 38, 11, 4, 2, 0xC89A3A); }
        a.Rect(22, 30, 20, 18, 5, steel);
        a.Shape("M28,32 L36,32 L36,40 L32,44 L28,40 Z", 0x4A78E0, false);
        a.Tube("M23,34 L17,44", 5, d); a.Tube(up ? "M41,34 L48,30" : "M41,34 L49,40", 5, d);
        a.Ell(32, 18, 12, 12, steel);
        a.Rect(23, 16, 18, 6, 2, Ink, false);
        a.Line("M27,19 L37,19", 1.4, 0x6A7080);
        a.Shape("M30,6 Q34,0 40,4 Q36,6 34,9 Z", 0xE04848);
    }

    static void Astronaut(Art a, bool fl)
    {
        uint suit = 0xF2F4F8, d = 0xC8CDD8;
        a.Rect(19, 30, 8, 16, 3, d);
        a.Tube(fl ? "M28,47 L22,56" : "M28,47 L27,58", 6, suit); a.Tube(fl ? "M36,47 L44,55" : "M36,47 L37,58", 6, suit);
        a.Rect(22, 30, 20, 19, 6, suit);
        a.Rect(28, 35, 8, 6, 2, 0xE04848);
        a.Tube(fl ? "M24,34 L14,24" : "M24,34 L19,45", 5, suit); a.Tube(fl ? "M40,34 L50,24" : "M40,34 L45,45", 5, suit);
        a.Ell(32, 19, 14, 13, suit);
        a.Ell(32, 20, 10, 8, 0x3A6AB0);
        a.Shine(28, 17, 3, 2);
    }

    // ================================================================ Fantasy

    static void Dragon(Art a, bool up)
    {
        uint g = 0x58B848, d = Shade(g, 0.72), belly = 0xF2D88A;
        a.Shape(up ? "M24,30 L14,6 L36,22 Z" : "M24,34 L10,48 L34,40 Z", d);
        a.Tube("M14,40 Q4,40 4,30", 4, g);
        a.Shape("M3,30 L1,24 L7,28 Z", d);
        a.Ell(28, 38, 15, 10, g);
        a.Ell(30, 42, 10, 5, belly, false);
        a.Rect(20, 44, 6, 10, 3, g); a.Rect(32, 44, 6, 10, 3, g);
        a.Shape(up ? "M30,28 L46,4 L44,28 Z" : "M30,32 L52,44 L40,40 Z", g);
        a.Ell(46, 26, 11, 9, g);
        a.Ell(55, 30, 6, 4.5, g);
        a.Shape("M40,18 L38,10 L44,16 Z M47,17 L48,9 L51,17 Z", belly);
        a.Eye(47, 24, 3, 0.6);
        a.Ell(58, 28, 1, 1, Ink, false);
    }

    static void Ghost(Art a, int f)
    {
        string bottom = f == 1 ? "L50,54 Q46,50 42,56 Q38,50 34,56 Q30,50 26,56 Q22,50 18,56 Q16,52 14,54" : "L50,56 Q46,52 42,56 Q38,52 34,56 Q30,52 26,56 Q22,52 18,56 Q16,54 14,56";
        a.Shape($"M14,30 Q14,8 32,8 Q50,8 50,30 {bottom} Z", 0xF4F6FC);
        a.Shine(24, 16, 4, 3);
        if (f == 2) { a.Ell(25, 26, 3.5, 4.5, Ink, false); a.Ell(39, 26, 3.5, 4.5, Ink, false); a.Ell(32, 38, 5, 6, Ink, false); }
        else { a.Eye(26, 26, 3.6); a.Eye(38, 26, 3.6); a.Ell(32, 36, 3, 2.4, Ink, false); }
        a.Ell(21, 32, 2.4, 1.6, 0xF6A8B8, false); a.Ell(43, 32, 2.4, 1.6, 0xF6A8B8, false);
    }

    static void Slime(Art a, bool squish)
    {
        uint g = 0x5CD08A;
        if (squish) a.Shape("M4,56 Q4,34 32,32 Q60,34 60,56 Z", g);
        else a.Shape("M10,56 Q8,20 32,16 Q56,20 54,56 Z", g);
        a.Shine(squish ? 18 : 22, squish ? 40 : 28, 4, 3);
        int y = squish ? 44 : 36;
        a.Eye(25, y, 3.4); a.Eye(39, y, 3.4);
        a.Line($"M28,{y + 7} Q32,{y + 10} 36,{y + 7}", 1.8);
    }

    static void Robot(Art a, bool light)
    {
        uint m = 0x8AA4C0, d = Shade(m, 0.75);
        a.Rect(24, 50, 6, 10, 2, d); a.Rect(34, 50, 6, 10, 2, d);
        a.Tube("M18,36 L12,46", 4, d); a.Tube("M46,36 L52,46", 4, d);
        a.Rect(18, 32, 28, 20, 4, m);
        a.Ell(26, 42, 3, 3, 0xE04848); a.Ell(34, 42, 3, 3, 0xF2C230); a.Rect(39, 39, 4, 6, 1, 0x58B848);
        a.Line("M32,12 L32,6", 2.2);
        a.Ell(32, 5, 3, 3, light ? 0xFF5050u : 0x7A3030u);
        a.Rect(16, 12, 32, 20, 6, m);
        a.Rect(20, 16, 24, 12, 4, 0x24304A);
        a.Ell(26, 22, 3, 3, light ? 0x7AF0FFu : 0x3A90B0u, false); a.Ell(38, 22, 3, 3, light ? 0x7AF0FFu : 0x3A90B0u, false);
        a.Rect(12, 18, 4, 8, 2, d); a.Rect(48, 18, 4, 8, 2, d);
    }

    static void Saucer(Art a, int f)
    {
        a.Ell(32, 24, 12, 11, 0xA8E4F8);
        a.Shine(28, 20, 3, 2);
        a.Ell(32, 34, 28, 9, 0x9AA4B8);
        a.Ell(32, 31, 20, 4, Shade(0x9AA4B8, 1.3), false);
        uint[] c = { 0xFF5050, 0xF2C230, 0x58D070 };
        for (int i = 0; i < 5; i++) a.Ell(12 + i * 10, 36, 2.6, 2.6, c[(i + f) % 3]);
        a.Shape("M24,42 L40,42 L46,60 L18,60 Z", 0xFFF3A0, false);
    }

    static void Wizard(Art a, bool spell)
    {
        uint robe = 0x6A4AC8, d = Shade(robe, 0.75);
        a.Shape("M18,58 L26,30 L38,30 L46,58 Z", robe);
        a.Tube(spell ? "M40,36 L50,26" : "M40,36 L44,46", 4.5, robe);
        a.Tube(spell ? "M50,26 L58,14" : "M44,46 L50,36", 2.4, 0x8A5A30);
        if (spell) { a.Shape("M58,6 L60,11 L65,12 L61,15 L62,20 L58,17 L54,20 L55,15 L51,12 L56,11 Z", 0xF2D02E); }
        a.Ell(32, 24, 9, 9, 0xF6C9A0);
        a.Shape("M23,26 Q32,46 41,26 Q32,30 23,26 Z", 0xF4F4F4);
        a.Eye(29, 22, 2.2); a.Eye(35, 22, 2.2);
        a.Shape("M18,18 L46,18 L36,14 L30,0 L26,14 Z", d);
        a.Shape("M31,8 L32,10 L34,10.5 L32.5,12 L33,14 L31,13 L29,14 L29.5,12 L28,10.5 L30,10 Z", 0xF2D02E, false);
    }

    static void Monster(Art a, bool roar)
    {
        uint p = 0x9A5AD8;
        var sb = new System.Text.StringBuilder("M");
        for (int i = 0; i < 28; i++)
        {
            double t = i * Math.PI * 2 / 28, r = i % 2 == 0 ? 22 : 18.5;
            sb.Append($"{(32 + Math.Cos(t) * r).ToString(System.Globalization.CultureInfo.InvariantCulture)},{(34 + Math.Sin(t) * r * 0.95).ToString(System.Globalization.CultureInfo.InvariantCulture)} L");
        }
        a.Shape(sb.ToString().TrimEnd(' ', 'L') + " Z", p);
        a.Rect(22, 50, 6, 10, 3, Shade(p, 0.75)); a.Rect(36, 50, 6, 10, 3, Shade(p, 0.75));
        a.Eye(32, 26, 8, 0, 0.2);
        if (roar) { a.Shape("M21,38 L43,38 Q40,50 32,50 Q24,50 21,38 Z", 0x5A1A3A); a.Shape("M24,38 L27,43 L30,38 Z M34,38 L37,43 L40,38 Z", 0xFFFFFF, false); }
        else { a.Line("M24,40 Q32,46 40,40", 2.2); a.Shape("M27,41 L29,45 L31,42 Z", 0xFFFFFF, false); }
        a.Shape("M18,14 L14,4 L24,12 Z M46,14 L50,4 L40,12 Z", 0xF2D88A);
    }

    // ================================================================ Food

    static void Apple(Art a)
    {
        a.Line("M32,16 Q32,8 36,4", 3.4, 0x7A4A28);
        a.Shape("M34,12 Q44,4 50,10 Q42,16 34,12 Z", 0x58B848);
        a.Shape("M32,18 Q20,10 11,22 Q4,36 14,50 Q22,60 32,54 Q42,60 50,50 Q60,36 53,22 Q44,10 32,18 Z", 0xE8403A);
        a.Shine(20, 26, 4, 6);
    }

    static void Banana(Art a) { a.Shape("M10,14 Q8,46 40,56 Q56,58 58,50 Q36,48 22,30 Q18,20 16,12 Z", 0xF5D33A); a.Line("M16,22 Q20,42 44,52", 2, 0xC8A020); a.Rect(10, 8, 7, 8, 2, 0x7A5A28); }
    static void Cherries(Art a) { a.Line("M22,40 Q26,20 40,8 M44,42 Q42,22 40,8", 3.4, 0x58B848); a.Ell(20, 46, 12, 12, 0xD02040); a.Ell(44, 46, 12, 12, 0xD02040); a.Shine(16, 42, 3, 3); a.Shine(40, 42, 3, 3); }
    static void Cake(Art a) { a.Shape("M8,40 L56,40 L56,58 L8,58 Z", 0xF6D8B0); a.Shape("M8,40 L56,40 L56,48 L8,48 Z", 0xF08AB0); a.Shape("M8,36 Q14,28 32,28 Q50,28 56,36 L56,42 Q50,46 44,42 Q38,46 32,42 Q26,46 20,42 Q14,46 8,42 Z", 0xFFFFFF); a.Ell(32, 22, 6, 6, 0xE8203A); a.Line("M32,16 Q34,10 38,8", 2, 0x58B848); }
    static void Donut(Art a) { a.Ell(32, 34, 26, 22, 0xD89A5A); a.Shape("M8,30 Q10,12 32,12 Q54,12 56,30 Q52,40 44,36 Q36,44 28,38 Q18,44 12,38 Z", 0xF08AB0); a.Ell(32, 30, 8, 6, 0xFFFFFF); a.Line("M18,24 L22,22 M42,20 L46,22 M30,18 L33,17 M48,30 L50,33 M14,32 L16,30", 2.4, 0x4AA8E8); }
    static void Pizza(Art a) { a.Shape("M8,10 Q32,2 56,10 L32,60 Z", 0xF5C040); a.Shape("M6,8 Q32,-2 58,8 L56,14 Q32,6 8,14 Z", 0xD8904A); a.Ell(26, 22, 5, 5, 0xD03838); a.Ell(40, 26, 5, 5, 0xD03838); a.Ell(32, 40, 4.5, 4.5, 0xD03838); }
    static void Carrot(Art a) { a.Shape("M36,14 Q48,4 58,8 Q50,14 44,18 Z M34,16 Q36,2 46,2 Q44,10 40,18 Z", 0x58B848); a.Shape("M30,14 Q46,16 44,26 L12,58 Q6,58 6,52 L32,18 Z", 0xF28A2A); a.Line("M24,32 L30,34 M18,42 L24,44", 2, 0xC86A1A); }
    static void IceCream(Art a) { a.Shape("M18,30 L46,30 L32,60 Z", 0xE8B06A); a.Line("M24,36 L38,48 M40,34 L28,48", 1.6, 0xB88040); a.Ell(32, 22, 15, 13, 0xF6B8D0); a.Ell(32, 10, 5, 5, 0xE8203A); a.Shine(26, 18, 3, 3); }
    static void Cookie(Art a) { a.Ell(32, 32, 26, 26, 0xD8A060); foreach (var (x, y) in new[] { (22, 22), (40, 18), (34, 34), (20, 42), (44, 44), (30, 50) }) a.Ell(x, y, 3.5, 3, 0x5A3A22, false); }
    static void Watermelon(Art a) { a.Shape("M4,20 L60,20 Q60,58 32,58 Q4,58 4,20 Z", 0x3E9A48); a.Shape("M9,20 L55,20 Q55,52 32,52 Q9,52 9,20 Z", 0xF04858, false); foreach (var (x, y) in new[] { (20, 28), (32, 30), (44, 28), (26, 40), (38, 40) }) a.Ell(x, y, 2, 3, Ink, false); }

    // ================================================================ Sports

    static void SoccerBall(Art a) { a.Ell(32, 32, 27, 27, 0xFFFFFF); a.Shape("M32,22 L41,28 L38,39 L26,39 L23,28 Z", Ink, false); a.Line("M32,22 L32,6 M41,28 L56,24 M38,39 L46,52 M26,39 L18,52 M23,28 L8,24", 2.4); }
    static void Basketball(Art a) { a.Ell(32, 32, 27, 27, 0xF0802A); a.Line("M32,5 L32,59 M5,32 L59,32 M14,12 Q26,32 14,52 M50,12 Q38,32 50,52", 2.4); }
    static void TennisBall(Art a) { a.Ell(32, 32, 26, 26, 0xD8F040); a.Line("M10,18 Q30,32 10,46 M54,18 Q34,32 54,46", 3, 0xFFFFFF); }
    static void Baseball(Art a) { a.Ell(32, 32, 26, 26, 0xFAF8F2); a.Line("M16,12 Q26,32 16,52 M48,12 Q38,32 48,52", 2.2, 0xD03838); }
    static void Trophy(Art a) { a.Tube("M18,16 Q6,16 8,26 Q10,34 22,34 M46,16 Q58,16 56,26 Q54,34 42,34", 3, 0xF2C230); a.Shape("M16,10 L48,10 Q48,40 32,42 Q16,40 16,10 Z", 0xF2C230); a.Shine(23, 18, 2.5, 6); a.Rect(28, 42, 8, 8, 1, 0xD8A020); a.Rect(18, 50, 28, 8, 3, 0x7A4A28); }
    static void Flag(Art a, int f) { a.Tube("M14,6 L14,60", 3, 0xC8CDD8); a.Shape(f == 0 ? "M16,8 Q30,2 40,8 Q50,14 58,8 L58,32 Q50,38 40,32 Q30,26 16,32 Z" : "M16,8 Q28,14 40,8 Q52,2 58,10 L58,34 Q52,26 40,32 Q28,38 16,32 Z", 0xE04848); a.Ell(14, 6, 3, 3, 0xF2C230); }

    // ================================================================ Music

    static void Drum(Art a) { a.Shape("M10,22 L54,22 L54,50 Q32,60 10,50 Z", 0xE04848); a.Line("M10,26 L22,48 L32,26 L42,48 L54,26", 2, 0xF2D88A); a.Ell(32, 22, 22, 8, 0xF4F0E8); a.Tube("M40,14 L56,2", 2.4, 0xC89A5A); a.Ell(57, 2, 3, 3, 0xF4F0E8); }
    static void Guitar(Art a) { a.Tube("M36,28 L56,6", 5, 0x8A5A30); a.Rect(52, 2, 8, 8, 2, 0x5A3A22); a.Ell(22, 46, 14, 13, 0xD8843A); a.Ell(32, 32, 10, 9, 0xD8843A); a.Ell(26, 40, 5, 5, 0x3A2A1A); a.Line("M20,50 L56,6", 1, 0xF4F0E8); }
    static void Note(Art a) { a.Tube("M26,48 L26,10 L50,4 L50,40", 3, Ink); a.Ell(19, 48, 9, 7, Ink); a.Ell(43, 42, 9, 7, Ink); a.Tube("M26,16 L50,10", 5, Ink); }
    static void Keyboard(Art a) { a.Rect(4, 20, 56, 26, 4, 0x3A3A4A); for (int i = 0; i < 8; i++) a.Rect(7 + i * 6.25, 30, 6, 14, 1, 0xFFFFFF); foreach (int i in new[] { 0, 1, 3, 4, 5 }) a.Rect(11 + i * 6.25, 30, 3.6, 8, 1, Ink, false); a.Ell(12, 25, 2, 2, 0xE04848, false); a.Ell(18, 25, 2, 2, 0x58B848, false); }
    static void Trumpet(Art a) { a.Shape("M6,26 L40,26 L58,14 L58,46 L40,34 L6,34 Z", 0xF2C230); a.Rect(20, 14, 4, 12, 1, 0xD8A020); a.Rect(27, 14, 4, 12, 1, 0xD8A020); a.Rect(34, 14, 4, 12, 1, 0xD8A020); a.Tube("M14,34 Q14,46 30,46 L38,40", 3, 0xD8A020); }
    static void Microphone(Art a) { a.Tube("M32,40 L32,58", 4, 0x5A5A6A); a.Ell(32, 22, 14, 18, 0x9AA4B8); a.Line("M22,14 L42,14 M20,22 L44,22 M22,30 L42,30", 1.8, Shade(0x9AA4B8, 0.7)); a.Rect(20, 56, 24, 5, 2, 0x5A5A6A); }

    // ================================================================ Things

    static void Star(Art a) { a.Shape("M32,3 L40,23 L61,24 L44,37 L50,58 L32,46 L14,58 L20,37 L3,24 L24,23 Z", 0xF5D33A); a.Eye(26, 30, 3); a.Eye(38, 30, 3); a.Line("M28,38 Q32,41 36,38", 2); }
    static void Heart(Art a) { a.Shape("M32,58 Q4,38 6,20 Q8,6 20,6 Q28,6 32,16 Q36,6 44,6 Q56,6 58,20 Q60,38 32,58 Z", 0xE8304A); a.Shine(18, 18, 5, 4); }
    static void Coin(Art a, int f)
    {
        double rx = f switch { 0 => 26, 1 => 15, _ => 5 };
        a.Ell(32, 32, rx, 27, 0xF2C230);
        if (f < 2) { a.Ell(32, 32, rx * 0.68, 19, Shade(0xF2C230, 1.25), false); a.Rect(32 - rx * 0.12, 20, rx * 0.24, 24, 2, 0xD8A020, false); }
    }
    static void Gem(Art a) { a.Shape("M16,8 L48,8 L60,24 L32,58 L4,24 Z", 0x3AC8E8); a.Line("M4,24 L60,24 M16,8 L24,24 L32,8 L40,24 L48,8 M24,24 L32,58 L40,24", 2, Shade(0x3AC8E8, 0.7)); a.Shine(18, 16, 3, 2); }
    static void Key(Art a) { a.Ell(18, 32, 13, 13, 0xF2C230); a.Ell(18, 32, 5, 5, 0x2A2A34, false); a.Rect(28, 28, 32, 8, 2, 0xF2C230); a.Rect(46, 36, 6, 10, 1, 0xF2C230); a.Rect(54, 36, 6, 7, 1, 0xF2C230); }
    static void Chest(Art a, bool open)
    {
        uint wood = 0xA8642E, gold = 0xF2C230;
        if (open) { a.Shape("M8,24 L56,24 L52,6 L12,6 Z", Shade(wood, 1.15)); a.Ell(32, 30, 18, 6, gold); a.Shine(26, 28, 3, 1.5); }
        a.Rect(8, 28, 48, 28, 4, wood);
        if (!open) a.Shape("M8,30 Q8,10 32,10 Q56,10 56,30 Z", Shade(wood, 1.15));
        a.Rect(28, open ? 30 : 24, 8, 12, 2, gold);
        a.Line("M8,40 L56,40", 2, Shade(wood, 0.7));
    }
    static void Rocket(Art a, int f)
    {
        if (f > 0) { a.Shape(f == 1 ? "M24,48 L32,64 L40,48 Z" : "M22,48 L32,60 L42,48 Z", 0xF28A2A); a.Shape(f == 1 ? "M28,48 L32,58 L36,48 Z" : "M27,48 L32,55 L37,48 Z", 0xF5D33A, false); }
        a.Shape("M18,40 L10,52 L22,48 Z M46,40 L54,52 L42,48 Z", 0xE04848);
        a.Shape("M32,2 Q46,14 44,48 L20,48 Q18,14 32,2 Z", 0xF0F2F6);
        a.Shape("M32,2 Q40,8 42,16 L22,16 Q24,8 32,2 Z", 0xE04848);
        a.Ell(32, 28, 6, 6, 0x4AA8E8);
        a.Rect(28, 46, 8, 4, 1, 0x7A8090);
    }
    static void Car(Art a) { a.Shape("M4,44 L4,34 Q6,28 14,28 L20,18 Q22,14 28,14 L42,14 Q48,14 50,20 L54,28 Q60,30 60,36 L60,44 Z", 0x3A8AE0); a.Shape("M23,20 L30,20 L30,28 L18,28 Z M34,20 L44,20 L48,28 L34,28 Z", 0xC8EEFF); a.Ell(18, 46, 7, 7, 0x2A2A34); a.Ell(46, 46, 7, 7, 0x2A2A34); a.Ell(18, 46, 3, 3, 0xC8CDD8, false); a.Ell(46, 46, 3, 3, 0xC8CDD8, false); a.Ell(58, 34, 2, 2, 0xF5D33A); }
    static void Tree(Art a) { a.Rect(27, 38, 10, 22, 2, 0x8A5A30); a.Ell(32, 26, 22, 18, 0x4AAA48); a.Ell(20, 30, 12, 10, 0x4AAA48); a.Ell(44, 30, 12, 10, 0x4AAA48); a.Ell(32, 22, 16, 13, 0x5ABE52, false); a.Ell(24, 22, 2.5, 2.5, 0xE04848, false); a.Ell(40, 30, 2.5, 2.5, 0xE04848, false); }
    static void Flower(Art a) { a.Tube("M32,36 L32,60", 3, 0x58B848); a.Shape("M32,48 Q44,40 50,46 Q42,54 32,52 Z", 0x58B848); for (int i = 0; i < 5; i++) { double t = i * Math.PI * 2 / 5 - Math.PI / 2; a.Ell(32 + Math.Cos(t) * 12, 22 + Math.Sin(t) * 12, 8, 8, 0xF06AA0); } a.Ell(32, 22, 8, 8, 0xF5D33A); }
    static void Cloud(Art a) { a.Ell(20, 38, 12, 10, 0xFFFFFF); a.Ell(44, 38, 13, 11, 0xFFFFFF); a.Ell(32, 28, 15, 13, 0xFFFFFF); a.Rect(12, 36, 42, 12, 6, 0xFFFFFF); a.Ell(32, 28, 13, 11, 0xFFFFFF, false); a.Rect(14, 36, 38, 10, 5, 0xFFFFFF, false); }
    static void Sun(Art a) { for (int i = 0; i < 12; i++) { double t = i * Math.PI / 6; a.Tube($"M{32 + Math.Cos(t) * 20:0.0},{32 + Math.Sin(t) * 20:0.0} L{32 + Math.Cos(t) * 29:0.0},{32 + Math.Sin(t) * 29:0.0}", 3, 0xF5B82E); } a.Ell(32, 32, 17, 17, 0xF5D33A); a.Happy(26, 30, 3); a.Happy(38, 30, 3); a.Line("M26,37 Q32,42 38,37", 2); }
    static void Moon(Art a) { a.Shape("M40,4 Q14,10 14,34 Q16,58 44,60 Q24,48 24,32 Q24,14 40,4 Z", 0xF5E08A); a.Ell(24, 26, 2.5, 2.5, Shade(0xF5E08A, 0.8), false); a.Ell(22, 42, 3, 3, Shade(0xF5E08A, 0.8), false); }
    static void Rock(Art a) { a.Shape("M6,54 L10,30 L24,14 L42,16 L56,30 L60,54 Z", 0x9A9AA8); a.Line("M24,14 L28,32 L42,16 M28,32 L10,40", 2, 0x74748A); a.Shine(20, 24, 3, 2); }
    static void Mushroom(Art a) { a.Rect(22, 32, 20, 24, 6, 0xF4EEDC); a.Shape("M4,36 Q4,6 32,6 Q60,6 60,36 Z", 0xE04848); foreach (var (x, y, r) in new[] { (20.0, 18.0, 5.0), (40.0, 14.0, 4.0), (48.0, 28.0, 4.0), (30.0, 28.0, 3.0) }) a.Ell(x, y, r, r, 0xFFFFFF, false); a.Eye(27, 42, 2.4); a.Eye(37, 42, 2.4); }
    static void Bomb(Art a, int f) { a.Ell(28, 38, 22, 22, 0x2A2A34); a.Shine(20, 30, 4, 4); a.Rect(36, 12, 10, 8, 2, 0x5A5A6A); a.Line("M44,12 Q48,4 54,6", 2.4, 0xC89A5A); a.Shape(f == 0 ? "M54,6 L58,0 L58,8 L64,6 L58,12 Z" : "M54,6 L60,2 L58,8 L62,10 L56,12 Z", 0xF28A2A); }
    static void Arrow(Art a, int angle)
    {
        string d = angle switch
        {
            0 => "M6,24 L36,24 L36,10 L60,32 L36,54 L36,40 L6,40 Z",
            90 => "M24,6 L24,36 L10,36 L32,60 L54,36 L40,36 L40,6 Z",
            180 => "M58,24 L28,24 L28,10 L4,32 L28,54 L28,40 L58,40 Z",
            _ => "M24,58 L24,28 L10,28 L32,4 L54,28 L40,28 L40,58 Z",
        };
        a.Shape(d, 0xE8406A);
    }
    static void Button(Art a, bool down) { a.Rect(6, 34, 52, 22, 6, 0x5A5A6A); a.Ell(32, down ? 36 : 28, 20, down ? 8 : 14, 0xE04848); a.Shine(26, down ? 34 : 22, 5, 3); }
    static void Door(Art a, bool open)
    {
        a.Rect(12, 4, 40, 58, 6, 0x6A4A30);
        if (open) { a.Rect(16, 8, 32, 54, 3, 0x1A1A24, false); a.Shape("M48,8 L58,4 L58,62 L48,62 Z", 0xA8642E); }
        else { a.Rect(16, 8, 32, 54, 3, 0xA8642E); a.Line("M22,14 L42,14 L42,30 L22,30 Z M22,36 L42,36 L42,56 L22,56 Z", 1.8, Shade(0xA8642E, 0.7)); a.Ell(42, 34, 3, 3, 0xF2C230); }
    }
    static void Balloon(Art a) { a.Line("M32,46 Q26,54 32,62", 1.6); a.Shape("M32,48 L28,52 L36,52 Z", 0xE8406A); a.Ell(32, 26, 18, 22, 0xE8406A); a.Shine(24, 16, 4, 6); }
    static void Gift(Art a) { a.Rect(8, 26, 48, 32, 3, 0x4A78E0); a.Rect(4, 18, 56, 10, 3, 0x5A8AF0); a.Rect(28, 18, 8, 40, 1, 0xF5D33A); a.Shape("M32,18 Q16,2 12,14 Q16,20 32,18 Z M32,18 Q48,2 52,14 Q48,20 32,18 Z", 0xF5D33A); }
    static void Lightning(Art a) => a.Shape("M38,2 L12,36 L30,36 L22,62 L52,24 L34,24 L44,2 Z", 0xF5D33A);
    static void Fire(Art a, int f)
    {
        a.Shape(f == 0 ? "M32,2 Q40,16 48,22 Q58,34 52,48 Q46,60 32,60 Q18,60 12,48 Q6,34 18,24 Q20,34 26,34 Q22,16 32,2 Z" : "M30,4 Q44,14 50,24 Q58,38 50,50 Q44,60 32,60 Q18,60 12,48 Q8,38 16,28 Q22,36 28,32 Q24,18 30,4 Z", 0xF26A2A);
        a.Shape(f == 0 ? "M32,26 Q42,38 40,48 Q38,56 32,56 Q24,56 24,48 Q24,40 32,26 Z" : "M30,28 Q42,38 40,48 Q38,56 32,56 Q24,56 24,48 Q26,40 30,28 Z", 0xF5D33A, false);
    }
    static void Crate(Art a) { a.Rect(4, 4, 56, 56, 3, 0xC88A4A); a.Rect(10, 10, 44, 44, 2, Shade(0xC88A4A, 1.12)); a.Line("M10,10 L54,54 M54,10 L10,54", 4, Shade(0xC88A4A, 0.72)); }
    static void Bricks(Art a) { a.Rect(2, 2, 60, 60, 2, 0xC8583A); a.Line("M2,22 L62,22 M2,42 L62,42 M22,2 L22,22 M46,2 L46,22 M12,22 L12,42 M36,22 L36,42 M56,22 L56,42 M22,42 L22,62 M46,42 L46,62", 3, 0xE8D8C8); }
    static void Spikes(Art a) { a.Rect(2, 50, 60, 12, 2, 0x5A5A6A); for (int i = 0; i < 4; i++) a.Shape($"M{2 + i * 15},50 L{9.5 + i * 15},12 L{17 + i * 15},50 Z", 0xC8CDD8); }
    static void Portal(Art a, int f)
    {
        uint[] c = f == 0 ? new uint[] { 0x8A5AD8, 0x4AA8E8, 0xC8A8F8 } : new uint[] { 0x4AA8E8, 0xC8A8F8, 0x8A5AD8 };
        a.Ell(32, 32, 22, 29, c[0]); a.Ell(32, 32, 16, 22, c[1], false); a.Ell(32, 32, 10, 14, c[2], false); a.Ell(32, 32, 4, 6, 0xFFFFFF, false);
    }
}
