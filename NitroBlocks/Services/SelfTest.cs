using System.IO;
using System.Text;
using NitroBlocks.Controls;
using NitroBlocks.Documents;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Runs with --selftest: checks the core editing and saving logic and writes a report.</summary>
public static class SelfTest
{
    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch { return true; }
    }

    public static bool Run(string reportPath)
    {
        var log = new StringBuilder();
        int failed = 0;
        var live = Environment.GetEnvironmentVariable("NB_LIVE");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // NB_CLAIMS: several test programs run at the same time, and each one takes the next part nobody has taken yet.
        var claims = Environment.GetEnvironmentVariable("NB_CLAIMS");
        bool Take(string part)
        {
            if (claims == null) return true;
            try { using (new FileStream(Path.Combine(claims, part), FileMode.CreateNew)) { } return true; }
            catch (IOException) { return false; }
        }
        bool quiet = false;
        void Check(string name, bool ok)
        {
            if (quiet) return;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}");
            if (!ok) failed++;
            // Every line right away, so a test that never ends can be found.
            if (live != null) File.AppendAllText(live, $"{clock.Elapsed.TotalSeconds,6:0.0}  {(ok ? "PASS" : "FAIL")}  {name}\n");
        }

        var dir = Path.Combine(Path.GetTempPath(), "nitroblocks-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // The first checks make things the later ones use, so every program does them; only one of them counts them.
            bool basics = Take("basics");
            quiet = !basics;
            var settings = new AppSettings();

            // Text: UTF-8 with BOM + CRLF survives an edit and a save.
            var textPath = Path.Combine(dir, "a.c");
            File.WriteAllBytes(textPath, Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("int x;\r\nint y; // é\r\n")).ToArray());
            var data = File.ReadAllBytes(textPath);
            Check("text file detected as text", !FileSniffer.LooksBinary(textPath, data));
            var t = TextDocumentTab.FromFile(textPath, data, settings);
            Check("encoding detected as UTF-8-BOM", t.StatusEncoding == "UTF-8-BOM");
            Check("line endings detected as CRLF", t.Eol == "\r\n");
            Check("C syntax colors chosen", t.Editor.SyntaxHighlighting?.Name == "C++");
            Check("new tab is not modified", !t.IsModified);
            t.Editor.Document.Insert(0, "// hi\r\n");
            Check("edit marks tab modified", t.IsModified);
            t.Editor.Undo();
            Check("undo back to saved state clears modified", !t.IsModified);
            t.Editor.Document.Insert(0, "// hi\r\n");
            t.Save(textPath);
            Check("save clears modified", !t.IsModified);
            var saved = File.ReadAllBytes(textPath);
            Check("BOM kept on save", saved.Length > 3 && saved[0] == 0xEF && saved[1] == 0xBB && saved[2] == 0xBF);
            Check("content saved", Encoding.UTF8.GetString(saved, 3, saved.Length - 3) == "// hi\r\nint x;\r\nint y; // é\r\n");
            t.ConvertEol("\n");
            t.Save(textPath);
            Check("EOL conversion to LF saved", !Encoding.UTF8.GetString(File.ReadAllBytes(textPath)).Contains('\r'));

            // Encodings
            Check("Shift-JIS available", TextEncodings.ShiftJis.CodePage == 932);
            var (latin, latinEnc) = FileSniffer.DecodeText(new byte[] { 0x63, 0x61, 0x66, 0xE9 });
            Check("invalid UTF-8 falls back to ANSI", latinEnc.CodePage == 1252 && latin == "café");

            // Binary detection
            Check(".nds opens in hex", FileSniffer.LooksBinary("x.nds", Encoding.ASCII.GetBytes("hello")));
            Check("zero bytes open in hex", FileSniffer.LooksBinary("x.dat2", new byte[] { 1, 0, 2 }));

            // Hex editing
            var binPath = Path.Combine(dir, "b.bin");
            File.WriteAllBytes(binPath, new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 });
            var h = new HexDocumentTab(binPath, File.ReadAllBytes(binPath));
            h.Hex.WriteBytes(1, new byte[] { 0xAA, 0xBB });
            Check("hex write marks modified", h.IsModified);
            Check("hex write changes bytes", h.Hex.Data[1] == 0xAA && h.Hex.Data[2] == 0xBB);
            h.Hex.Undo();
            Check("hex undo restores bytes", h.Hex.Data[1] == 0x11 && h.Hex.Data[2] == 0x22);
            Check("hex undo clears modified", !h.IsModified);
            h.Hex.Redo();
            Check("hex redo", h.Hex.Data[1] == 0xAA);
            h.Hex.WriteBytes(5, new byte[] { 1, 2, 3 });
            Check("hex write never grows the file", h.Hex.Length == 6 && h.Hex.Data[5] == 1);
            h.Save(binPath);
            Check("hex save", File.ReadAllBytes(binPath).SequenceEqual(new byte[] { 0x00, 0xAA, 0xBB, 0x33, 0x44, 0x01 }));
            Check("hex save clears modified", !h.IsModified);
            Check("hex find", h.Hex.Find(new byte[] { 0x33, 0x44 }, true) && h.Hex.SelectionStart == 3 && h.Hex.SelectionLength == 2);
            Check("parse hex text", HexView.ParseHex("FF 0x00,1a")?.SequenceEqual(new byte[] { 0xFF, 0x00, 0x1A }) == true);
            Check("non-hex text is not parsed as hex", HexView.ParseHex("hello") == null);

            // ---------------- Stage 2: LZ compression
            var rnd = new Random(42);
            var mixed = new byte[100_000];
            for (int i = 0; i < mixed.Length; i++) mixed[i] = i % 7000 < 3500 ? (byte)rnd.Next(256) : (byte)(i % 13);
            var runs = new byte[200_000];
            Array.Fill(runs, (byte)0x41, 1000, 150_000);
            foreach (var lzType in new[] { LzType.Lz10, LzType.Lz11 })
            {
                foreach (var (label, sample) in new[] { ("mixed", mixed), ("long runs", runs), ("tiny", new byte[] { 1, 2, 3 }) })
                {
                    var packed = Lz.Compress(sample, lzType);
                    Check($"{lzType} round trip ({label})", Lz.Decompress(packed).SequenceEqual(sample));
                }
            }
            Check("LZ11 packs long runs well", Lz.Compress(runs, LzType.Lz11).Length < 2000);
            Check("LZ detection finds LZ10", Lz.Detect(Lz.Compress(mixed, LzType.Lz10)) == LzType.Lz10);
            Check("LZ detection ignores plain data", Lz.Detect(mixed) == LzType.None);

            // ---------------- Stage 2: ROM reading
            var romBytes = TestRom.Build();
            var rom = new NdsRom(romBytes);
            Check("ROM game code", rom.GameCode == "NBTE");
            Check("ROM header title", rom.GameTitle == "NBLOCKSTEST");
            Check("ROM header checksum valid", rom.HeaderCrcOk);
            Check("ROM file count", rom.FileCount == 17);
            Check("ROM named files", rom.NamedFiles.Count == 16);
            Check("ROM folders", rom.Root.Dirs.Select(d => d.Name).SequenceEqual(new[] { "gfx", "sound", "models" }));
            Check("ROM file path", rom.NamedFiles.Any(f => f.Path == "gfx/tiles.ncgr"));
            Check("ROM overlay found", rom.Overlays.Count == 1 && rom.Overlays[0].FileId == 0);
            Check("ROM banner title", rom.Banner?.EnglishTitle.StartsWith("NitroBlocks Test") == true);
            Check("ROM banner icon has pixels", rom.Banner?.IconBgra.Any(b => b != 0) == true);

            FntFile F(string path) => rom.NamedFiles.First(f => f.Path == path);
            FileTypeInfo T(string path) => FileTypes.Detect(F(path).Name, rom.FileSpan(F(path).Id));
            Check("type: text file", T("readme.txt").Category == FileCategory.Text);
            Check("type: NARC archive", T("pack.narc").IsNarc);
            Check("type: packed message text", T("story.bin").Compression == LzType.Lz10 && T("story.bin").Category == FileCategory.Text);
            Check("type: tile graphics", T("gfx/tiles.ncgr").Category == FileCategory.Graphics);
            Check("type: sound archive", T("sound/sound_data.sdat").Category == FileCategory.Sound);
            Check("type: 3D model", T("models/hero.nsbmd").Category == FileCategory.Models3D);
            Check("bad file rejected", Throws(() => new NdsRom(new byte[0x300])));

            // ---------------- Stage 3: pictures
            static ushort Tex0Color(int r, int g, int b) => (ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));
            Check("DS color white", NPalette.FromBgr555(0x7FFF) == 0xFFFFFFFFu);
            Check("DS color red", NPalette.FromBgr555(0x001F) == 0xFFFF0000u);
            Check("DS color round trip", NPalette.ToBgr555(NPalette.FromBgr555(0x1234 & 0x7FFF)) == (0x1234 & 0x7FFF));
            var heroPal = NPalette.Parse(TestGraphics.HeroNclr());
            Check("palette parsed", heroPal.Colors.Length == 32 && heroPal.Colors[2] == NPalette.FromBgr555(TestGraphics.HeroColors[2]));
            var heroTiles = NTiles.Parse(TestGraphics.HeroNcgr());
            Check("tiles parsed (16 colors)", heroTiles.TileCount == 32 && !heroTiles.Bpp8 && heroTiles.DefaultWidthTiles == 4);
            var packTest = new byte[64]; rnd.NextBytes(packTest);
            var unpacked4 = NTiles.Unpack(packTest, false);
            Check("4-bit pixels unpack and pack", unpacked4.Length == 128 && NTiles.Pack(unpacked4, false).SequenceEqual(packTest));

            var cells = NCells.Parse(TestGraphics.HeroNcer());
            Check("sprite frames parsed", cells.Cells.Count == 3 && cells.Cells[2].Oams.Count == 2 && cells.Cells[2].Oams[1].HFlip);
            Check("sprite part size and place", cells.Cells[0].Oams[0] is { Width: 32, Height: 32, X: -16, Y: -16, Tile: 0 } && cells.Cells[1].Oams[0].Tile == 16);
            bool spriteOk = true;
            for (int f = 0; f < 2; f++)
            {
                var img = GfxRender.Cell(cells.Cells[f], cells, heroTiles, heroPal);
                if (img.Width != 32 || img.Height != 32) { spriteOk = false; break; }
                for (int y = 0; y < 32 && spriteOk; y++)
                    for (int x = 0; x < 32; x++)
                    {
                        int want = TestGraphics.Hero(x, y, f);
                        uint expect = want == 0 ? 0u : NPalette.FromBgr555(TestGraphics.HeroColors[want]);
                        if (img.Pixels[y * 32 + x] != expect) { spriteOk = false; break; }
                    }
            }
            Check("sprite frames drawn pixel-exact", spriteOk);
            var pairImg = GfxRender.Cell(cells.Cells[2], cells, heroTiles, heroPal);
            Check("multi-part sprite size", pairImg.Width == 64 && pairImg.Height == 32);
            Check("flipped sprite part mirrored with its own colors",
                pairImg.Pixels[10 * 64 + 32 + 31 - 8] == NPalette.FromBgr555(TestGraphics.HeroColors[16 + 2]) &&
                pairImg.Pixels[10 * 64 + 8] == NPalette.FromBgr555(TestGraphics.HeroColors[2]));

            var fieldTiles = NTiles.Parse(TestGraphics.FieldNcgr());
            var fieldPal = NPalette.Parse(TestGraphics.FieldNclr());
            var screen = NScreen.Parse(TestGraphics.FieldNscr());
            Check("background map parsed", screen.Width == 256 && screen.Height == 192 && screen.Map.Length == 32 * 24);
            var bg = GfxRender.Screen(screen, fieldTiles, fieldPal, true);
            uint Px(int x, int y) => bg.Pixels[y * 256 + x];
            bool flipsOk = true;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    uint tl = Px(208 + x, 16 + y);
                    if (Px(223 - x, 16 + y) != tl || Px(208 + x, 31 - y) != tl || Px(223 - x, 31 - y) != tl) flipsOk = false;
                }
            Check("background tile flips", flipsOk && Px(215, 23) == fieldPal.Colors[9]);
            Check("background colors", Px(0, 0) == fieldPal.Colors[1] && Px(5, 18 * 8 + 1) is var dirt && (dirt == fieldPal.Colors[5] || dirt == fieldPal.Colors[6]));

            var texFile = TestGraphics.TexturePack();
            var tex = Tex0.Find(texFile);
            Check("3D texture pack found", tex != null && tex.Textures.Select(t => t.Name).SequenceEqual(TestGraphics.TextureNames) && tex.Palettes.Count == 6);
            if (tex != null)
            {
                Check("texture formats read", tex.Textures.Select(t => t.Format).SequenceEqual(new[] { 3, 1, 7, 2, 4, 6, 5 }));
                Check("texture picks its own palette", tex.DefaultPalette(0) == 0 && tex.DefaultPalette(1) == 1 && tex.DefaultPalette(3) == 2 && tex.DefaultPalette(6) == 5);
                var checker = tex.Decode(0, 0);
                Check("16-color texture", checker.Width == 32 && checker.Pixels[1 * 32 + 1] == NPalette.FromBgr555(Tex0Color(240, 240, 240)) && checker.Pixels[1 * 32 + 9] == NPalette.FromBgr555(Tex0Color(60, 60, 200)));
                var glass = tex.Decode(1, 1);
                Check("A3I5 see-through levels", glass.Pixels[0] >> 24 == 255 && glass.Pixels[31 * 32] >> 24 == 0 && (glass.Pixels[16 * 32] >> 24) is > 0 and < 255);
                var rainbow = tex.Decode(2, -1);
                Check("direct color texture", rainbow.Width == 32 && rainbow.Height == 16 && rainbow.Pixels[0] == 0 && rainbow.Pixels[8 * 32 + 8] >> 24 == 255);
                var stripes = tex.Decode(3, 2);
                Check("4-color texture with see-through color 0", stripes.Pixels[0] == 0 && stripes.Pixels[4] == NPalette.FromBgr555(Tex0Color(250, 60, 60)));
                var plasma = tex.Decode(4, 3);
                Check("256-color texture", plasma.Pixels[5] == NPalette.FromBgr555(Tex0Color(40, 120, 215)));
                var smoke = tex.Decode(5, 4);
                Check("A5I3 texture", smoke.Pixels[8 * 16 + 8] >> 24 == 255 && smoke.Pixels[0] >> 24 == 0);
                var stone = tex.Decode(6, 5);
                Check("4×4 compressed mode 0 (see-through 4th color)", stone.Pixels[0] == NPalette.FromBgr555(Tex0Color(80, 80, 80)) && stone.Pixels[3] == 0);
                Check("4×4 compressed mode 1 (blended)", stone.Pixels[4 + 2] >> 24 == 255 && stone.Pixels[4 + 3] == 0 && stone.Pixels[4 + 2] != stone.Pixels[4]);
                Check("4×4 compressed mode 2 (4 colors)", stone.Pixels[8 + 3] == NPalette.FromBgr555(Tex0Color(240, 240, 60)));
                Check("4×4 compressed mode 3 (blends)", stone.Pixels[12 + 2] >> 24 == 255 && stone.Pixels[12 + 2] != stone.Pixels[12] && stone.Pixels[12 + 2] != stone.Pixels[12 + 1]);
            }

            var scanRom = new NdsRom(TestRom.Build());
            var renderer = new Images.ImageRenderer(scanRom);
            var found = Images.ImageScanner.Scan(scanRom, renderer, null, CancellationToken.None);
            Images.ImageItem? Find(string name) => found.FirstOrDefault(i => i.Name == name);
            Check("scan finds the game icon", found.Any(i => i.Kind == Images.ImageKind.Icon));
            Check("scan finds sprite with its tiles and palette",
                Find("hero.ncer") is { Kind: Images.ImageKind.Sprite } h1 && h1.TilesSource?.Name == "hero.ncgr" && h1.PaletteSource?.Name == "hero.nclr");
            Check("scan finds background inside packed file",
                Find("field.nscr") is { Kind: Images.ImageKind.Background } f1 && f1.TilesSource is UnpackedSource && f1.PaletteSource?.Name == "field.nclr");
            Check("scan pairs loose tile sheet", Find("tiles.ncgr")?.PaletteSource?.Name == "palette.nclr");
            Check("scan looks inside NARC archives", found.Count(i => i.Source is NarcMemberSource) == 2);
            Check("scan lists every 3D texture", found.Count(i => i.Kind == Images.ImageKind.Texture) == 7);
            int renderFails = 0;
            foreach (var it in found) { try { renderer.Render(it); } catch { renderFails++; } }
            Check("every picture draws", renderFails == 0 && found.Count == 1 + 8 + 2 + 7 + 1);
            var bgItem = Find("field.nscr")!;
            Check("picture drawn through the scanner matches", renderer.Render(bgItem).Pixels.SequenceEqual(bg.Pixels));
            var heroItem = Find("hero.ncer")!;
            heroItem.Frame = 2;
            Check("sprite frame choice", renderer.Render(heroItem).Width == 64 && heroItem.FrameCount == 3);
            var grayItem = Find("tiles.ncgr")!;
            grayItem.UseGrayscale = true;
            var gray = renderer.Render(grayItem);
            uint g1 = gray.Pixels[1];
            Check("grayscale palette option", (g1 & 0xFF) == ((g1 >> 8) & 0xFF) && (g1 & 0xFF) == ((g1 >> 16) & 0xFF) && g1 >> 24 == 255);

            var pngPath = Path.Combine(dir, "field.png");
            Images.ImageRenderer.SavePng(bg, pngPath);
            var decoded = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(pngPath), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var back = new uint[256 * 192];
            new System.Windows.Media.Imaging.FormatConvertedBitmap(decoded, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(back, 256 * 4, 0);
            Check("PNG export keeps every pixel", decoded.PixelWidth == 256 && decoded.PixelHeight == 192 && back.SequenceEqual(bg.Pixels));

            quiet = false;
            // ---------------- Stage 4: converting
            if (Take("01 SelfTestConvert.Run")) SelfTestConvert.Run(Check, bg, rnd, dir);

            // ---------------- Stage 5: sound, music and text
            if (Take("02 SelfTestSound.Run")) SelfTestSound.Run(Check, rom, dir);

            // ---------------- Stage 6: emulator
            if (Take("03 SelfTestEmu.Run")) SelfTestEmu.Run(Check, dir);

            // ---------------- Stage 7: games from blocks
            if (Take("04 SelfTestGame.Run")) SelfTestGame.Run(Check, dir);
            if (Take("05 SelfTestEditor.Run")) SelfTestEditor.Run(Check);

            // ---------------- Stage 10: reading code
            if (Take("06 SelfTestCode.Run")) SelfTestCode.Run(Check);
            if (Take("07 SelfTestLook.Run")) SelfTestLook.Run(Check);

            // ---------------- Stage 11: memory and debugging
            if (Take("08 SelfTestGame.Debugging")) SelfTestGame.Debugging(Check);

            // ---------------- choosing parts and centers of pictures, GIFs
            if (Take("09 SelfTestGame.Pictures")) SelfTestGame.Pictures(Check);
            if (Take("10 SelfTestGame.Sizes")) SelfTestGame.Sizes(Check);
            if (Take("11 SelfTestGame.Live")) SelfTestGame.Live(Check);
            if (Take("12 SelfTestGame.Addons")) SelfTestGame.Addons(Check);
            if (Take("13 SelfTestGame.Animations")) SelfTestGame.Animations(Check);
            if (Take("14 SelfTestGame.Workbench")) SelfTestGame.Workbench(Check);
            if (Take("15 SelfTestGame.SpriteKinds")) SelfTestGame.SpriteKinds(Check);
            if (Take("16 SelfTestGame.Bones")) SelfTestGame.Bones(Check);
            if (Take("17 SelfTestGame.BigCostumes")) SelfTestGame.BigCostumes(Check);
            if (Take("18 SelfTestGame.Sensing")) SelfTestGame.Sensing(Check);
            if (Take("19 SelfTestGame.Net")) SelfTestGame.Net(Check);
            if (Take("20 SelfTestGame.Loud")) SelfTestGame.Loud(Check);
            if (Take("21 SelfTestGame.Touch")) SelfTestGame.Touch(Check);
            if (Take("22 SelfTestGame.MemoryCards")) SelfTestGame.MemoryCards(Check);
            if (Take("23 SelfTestGame.CardFolders")) SelfTestGame.CardFolders(Check);
            if (Take("24 SelfTestGame.ExplorerApp")) SelfTestGame.ExplorerApp(Check);
            // Music files: made by a PC's MP3 encoders (ffmpeg), which the program doesn't have. NB_MP3 is the folder with them.
            if (Environment.GetEnvironmentVariable("NB_MP3") is { Length: > 0 } mp3 && Directory.Exists(mp3))
            {
                if (Take("25 SelfTestGame.Music")) SelfTestGame.Music(Check, Path.Combine(mp3, "mp3t"));
                if (Take("26 SelfTestGame.MusicCovers")) SelfTestGame.MusicCovers(Check, Path.Combine(mp3, "art"));
                if (Take("27 SelfTestGame.ExplorerMusic")) SelfTestGame.ExplorerMusic(Check, Path.Combine(mp3, "art", "long1.mp3"), Path.Combine(mp3, "art", "short2.mp3"));
                if (Take("40 SelfTestGame.PictureFiles")) SelfTestGame.PictureFiles(Check, Path.Combine(mp3, "picfiles"));
                if (Take("28 SelfTestGame.MusicPictureGame")) SelfTestGame.MusicPictureGame(Check, Path.Combine(mp3, "art", "long1.mp3"));
            }
            else Check("music files: skipped, there's no folder of test MP3s (NB_MP3)", true);
            if (Take("29 SelfTestGame.Streaming")) SelfTestGame.Streaming(Check);
            if (Take("30 SelfTestGame.Sections")) SelfTestGame.Sections(Check);
            if (Take("41 SelfTestGame.Rally")) SelfTestGame.Rally(Check);
            if (Take("42 SelfTestCommunity.Run")) SelfTestCommunity.Run(Check);
            if (Take("43 SelfTestLibrary.Run")) SelfTestLibrary.Run(Check);
            if (Take("31 SelfTestGame.EverythingGame")) SelfTestGame.EverythingGame(Check);
            if (Take("32 SelfTestGame.NewBlockGames")) SelfTestGame.NewBlockGames(Check);
            if (Take("33 SelfTestGame.Together")) SelfTestGame.Together(Check);
            if (Take("34 SelfTestGame.Console")) SelfTestGame.Console(Check);
            if (Take("35 SelfTestGame.Microphone")) SelfTestGame.Microphone(Check);
            if (Take("36 SelfTestGame.Arranged")) SelfTestGame.Arranged(Check);
            if (Take("37 SelfTestGame.Controls")) SelfTestGame.Controls(Check);

            // ---------------- Stage 12: mods and patches
            if (Take("38 SelfTestGame.Mods")) SelfTestGame.Mods(Check);

            // ---------------- Stage 13: examples, guide, spare copies
            if (Take("39 SelfTestGame.Finish")) SelfTestGame.Finish(Check);
            // The last checks again in every program, counted in one.
            quiet = !basics;

            // ---------------- Stage 2: editing inside the ROM
            var readme = F("readme.txt");
            var readmeStart = rom.GetFat(readme.Id).Start;
            var shorter = Encoding.ASCII.GetBytes("Short!");
            new RomFileSource(rom, readme.Id, readme.Name, readme.Path).Write(shorter);
            Check("smaller file written in place", rom.GetFat(readme.Id).Start == readmeStart && rom.ReadFile(readme.Id).SequenceEqual(shorter));
            Check("ROM marked modified", rom.IsModified);

            var pack = F("pack.narc");
            var packSrc = new RomFileSource(rom, pack.Id, pack.Name, pack.Path);
            Check("NARC member read", Encoding.ASCII.GetString(new NarcMemberSource(packSrc, 2, "2").Read()) == "Item list: Potion, Ether, Star");
            var bigMember = new byte[5000];
            rnd.NextBytes(bigMember);
            var oldPackStart = rom.GetFat(pack.Id).Start;
            var oldSize = rom.Data.Length;
            new NarcMemberSource(packSrc, 2, "2").Write(bigMember);
            Check("bigger file moved to the end", rom.GetFat(pack.Id).Start > oldPackStart && rom.Data.Length > oldSize);
            Check("NARC member written", new NarcMemberSource(packSrc, 2, "2").Read().SequenceEqual(bigMember));
            Check("other NARC members untouched", Bin.Magic(new NarcMemberSource(packSrc, 0, "0").Read(), "RGCN"));

            var story = F("story.bin");
            var storySrc = new UnpackedSource(new RomFileSource(rom, story.Id, story.Name, story.Path), LzType.Lz10);
            var newStory = Encoding.ASCII.GetBytes("MESGbmg1 The end.");
            storySrc.Write(newStory);
            Check("packed file saved and repacked", storySrc.Read().SequenceEqual(newStory) && Lz.Detect(rom.FileSpan(story.Id)) == LzType.Lz10);

            Check("header checksum fixed after edits", rom.HeaderCrcOk);
            var romPath = Path.Combine(dir, "edited.nds");
            rom.Save(romPath);
            Check("ROM save clears modified", !rom.IsModified);
            var reloaded = NdsRom.Load(romPath);
            var tiles = reloaded.NamedFiles.First(f => f.Path == "gfx/tiles.ncgr");
            Check("reloaded ROM keeps untouched files", Bin.Magic(reloaded.FileSpan(tiles.Id), "RGCN") && reloaded.FileSpan(tiles.Id).Length == TestGraphics.RainbowNcgr().Length);
            Check("reloaded ROM keeps edits", reloaded.ReadFile(reloaded.NamedFiles.First(f => f.Name == "readme.txt").Id).SequenceEqual(shorter));
            Check("reloaded ROM overlay intact", reloaded.Overlays.Count == 1 && reloaded.FileSpan(0).Length == 0x300);

            var arm9 = new RomRegionSource(reloaded, RegionKind.Arm9, "arm9.bin");
            int biggerSize = (int)((reloaded.Arm9Size + 0x1000) & ~0x1FFu);
            var biggerArm9 = new byte[biggerSize];
            arm9.Write(biggerArm9);
            Check("bigger arm9 relocated", reloaded.Arm9Size == biggerSize && reloaded.ReadRegion(RegionKind.Arm9).Length == biggerSize);
            Check("file table can't be replaced", Throws(() => new RomRegionSource(reloaded, RegionKind.Fat, "fat.bin").Write(new byte[8])));
            quiet = false; // every program says it for itself
            Check($"tests: no question box came up that nobody could answer ({(App.Unanswered.Count == 0 ? "none" : string.Join("; ", App.Unanswered))})", App.Unanswered.Count == 0);
        }
        catch (Exception ex)
        {
            log.AppendLine("CRASH  " + ex);
            failed++;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        int passed = log.ToString().Split('\n').Count(l => l.StartsWith("PASS"));
        log.AppendLine(failed == 0 ? $"ALL PASSED ({passed} checks)" : $"{failed} FAILED, {passed} passed");
        File.WriteAllText(reportPath, log.ToString());
        return failed == 0;
    }
}
