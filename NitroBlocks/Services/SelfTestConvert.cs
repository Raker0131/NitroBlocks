using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Converters;
using NitroBlocks.Images;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Stage 4 self-tests: the converter and Replace with Picture.</summary>
static class SelfTestConvert
{
    static Img Solid(int w, int h, Func<int, int, uint> f)
    {
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = f(x, y);
        return new Img(w, h, px);
    }

    static uint Ds(int r, int g, int b) => NPalette.FromBgr555((ushort)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10)));

    static bool Same(Img a, Img b) => a.Width == b.Width && a.Height == b.Height && a.Pixels.SequenceEqual(b.Pixels);

    static Img FlipH(Img a) => Solid(a.Width, a.Height, (x, y) => a.Pixels[y * a.Width + a.Width - 1 - x]);

    public static void Run(Action<string, bool> Check, Img fieldBg, Random rnd, string dir)
    {
        // ---------- colors
        var few = new[] { Ds(255, 0, 0), Ds(0, 128, 255), Ds(40, 200, 40), Ds(250, 250, 250) };
        var fewImg = Solid(32, 16, (x, y) => few[(x / 4 + y) % 4]);
        var pal = Quantizer.BuildPalette(new[] { fewImg }, 15);
        Check("few colors kept exactly", pal.Length == 4 && few.All(c => pal.Contains(Quantizer.To555(c))));
        var mapped = Quantizer.Map(fewImg, pal, false, false);
        Check("few colors map back exactly", Enumerable.Range(0, fewImg.Pixels.Length).All(i => NPalette.FromBgr555(pal[mapped[i]]) == fewImg.Pixels[i]));
        Check("DS color rounding is stable", Enumerable.Range(0, 32768).All(c => Quantizer.To555(NPalette.FromBgr555((ushort)c)) == c));
        var grad = Solid(128, 32, (x, y) => 0xFF000000u | (uint)(x * 2 << 16) | (uint)(y * 8 << 8) | (uint)(255 - x * 2));
        var gpal = Quantizer.BuildPalette(new[] { grad }, 15);
        var gIdx = Quantizer.Map(grad, gpal, true, false);
        Check("many colors reduced to 15", gpal.Length == 15 && gIdx.All(i => i < 15));
        double avgErr = Enumerable.Range(0, grad.Pixels.Length).Average(i => Quantizer.Distance(gpal[Quantizer.Map(grad, gpal, false, false)[i]], Quantizer.To555(grad.Pixels[i])));
        Check($"color reduction is close (average difference {avgErr:0.0})", avgErr < 60);

        // ---------- backgrounds
        var bgResult = DsConverter.Background(fieldBg, "field", false, false, true);
        var bgTiles = NTiles.Parse(bgResult.Files.First(f => f.Name == "field.ncgr").Data);
        Check("background converts pixel-exact", Same(bgResult.Preview[0], fieldBg));
        Check("background reuses repeated and mirrored tiles", bgTiles.TileCount == 7 && bgResult.Warnings.Count == 0);
        var noFlip = DsConverter.Background(fieldBg, "field", false, false, false);
        Check("mirrored tiles only reused when asked", NTiles.Parse(noFlip.Files[0].Data).TileCount == 10 && Same(noFlip.Preview[0], fieldBg));
        var bpp8 = DsConverter.Background(fieldBg, "f8", true, false, true);
        Check("256-color background", NTiles.Parse(bpp8.Files[0].Data).Bpp8 && Same(bpp8.Preview[0], fieldBg));
        var noise = Solid(512, 512, (x, y) => 0xFF000000u | (uint)rnd.Next(0x1000000));
        Check("too-detailed background warns", DsConverter.Background(noise, "n", false, false, true).Warnings.Any(w => w.Contains("1,024")));

        // ---------- sprites
        bool coverOk = true;
        foreach (var (w, h) in new[] { (8, 8), (40, 24), (48, 48), (64, 64), (128, 72), (24, 136) })
        {
            var pieces = DsConverter.CoverWithOams(w, h);
            var hit = new int[w * h];
            foreach (var (px, py, pw, ph) in pieces)
                for (int y = py; y < py + ph; y++)
                    for (int x = px; x < px + pw; x++)
                        if (x < w && y < h) hit[y * w + x]++; else coverOk = false;
            coverOk &= hit.All(n => n == 1);
        }
        Check("sprite pieces cover each frame exactly once", coverOk && DsConverter.CoverWithOams(64, 64).Count == 1 && DsConverter.CoverWithOams(40, 24).Count == 4);

        var heroCells = NCells.Parse(TestGraphics.HeroNcer());
        var heroT = NTiles.Parse(TestGraphics.HeroNcgr());
        var heroP = NPalette.Parse(TestGraphics.HeroNclr());
        var f0 = GfxRender.Cell(heroCells.Cells[0], heroCells, heroT, heroP);
        var f1 = GfxRender.Cell(heroCells.Cells[1], heroCells, heroT, heroP);
        var sprite = DsConverter.Sprite(new[] { new Frame(f0, 100), new Frame(f1, 250) }, "walk", false, false);
        Check("sprite frames convert pixel-exact", sprite.Preview.Count == 2 && Same(sprite.Preview[0], f0) && Same(sprite.Preview[1], f1));
        var anim = NAnim.Parse(sprite.Files.First(f => f.Name == "walk.nanr").Data);
        Check("animation timing saved", anim.Sequences.Count == 1 && anim.Sequences[0].Frames.Select(f => (f.Cell, f.Duration)).SequenceEqual(new[] { (0, 6), (1, 15) }));
        var twice = DsConverter.Sprite(new[] { new Frame(f0, 100), new Frame(f0, 100) }, "same", false, false);
        Check("identical frames share their tiles", NTiles.Parse(twice.Files[0].Data).TileCount == 16);
        var odd = Solid(40, 24, (x, y) => x < 3 ? 0u : few[(x + y) % 4]);
        var oddSprite = DsConverter.Sprite(new[] { new Frame(odd, 100) }, "odd", true, false);
        Check("odd-sized 256-color sprite", Same(oddSprite.Preview[0], odd) && oddSprite.Files.Count == 3);
        var nanr = NAnim.Parse(TestGraphics.HeroNanr());
        Check("animation file read", nanr.Sequences.Count == 2 && nanr.Sequences[0].Frames.Count == 2 && nanr.Sequences[1].PlayMode == 1 && nanr.Sequences[1].Frames[0] == new NAnimFrame(2, 30));

        // ---------- loading pictures
        var gifEnc = new GifBitmapEncoder();
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            gifEnc.Frames.Add(BitmapFrame.Create(ImageRenderer.ToBitmap(Solid(16, 16, (x, y) => x == kk * 5 ? 0xFFFF0000u : 0xFFFFFFFFu))));
        }
        var gifStream = new MemoryStream();
        gifEnc.Save(gifStream);
        var gifFrames = ImageLoader.Load(gifStream.ToArray());
        Check("GIF frames loaded", gifFrames.Count == 3 && gifFrames.All(f => f.Image.Width == 16) && gifFrames[1].Image.Pixels[5] == 0xFFFF0000u && gifFrames[1].Image.Pixels[0] != 0xFFFF0000u);
        var strip = Solid(96, 32, (x, y) => few[x / 32]);
        var cut = ImageLoader.Split(strip, 32, 32, 80);
        Check("sprite strip cut into frames", cut.Count == 3 && cut[2].Image.Pixels[0] == few[2] && cut.All(f => f.DelayMs == 80));
        var big = ImageLoader.Fit(Solid(200, 100, (x, y) => few[x / 100]), 64, 64, FitMode.FitInside, false);
        Check("fit inside keeps the whole picture", big.Width == 64 && big.Pixels[0] == 0 && big.Pixels[32 * 64 + 1] == few[0] && big.Pixels[32 * 64 + 62] == few[1]);

        // ---------- textures (every format)
        var tex7 = Solid(32, 16, (x, y) => x < 4 ? 0u : Ds(x * 8, y * 16, 100));
        Check("texture: all colors", Same(DsConverter.Texture(tex7, "t7", 7, false).Preview[0], tex7));
        var tex3 = Solid(16, 16, (x, y) => few[(x + y) % 4]);
        Check("texture: 16 colors", Same(DsConverter.Texture(tex3, "t3", 3, false).Preview[0], tex3));
        var tex3c = Solid(16, 16, (x, y) => x == y ? 0u : few[(x / 4) % 4]);
        Check("texture: 16 colors with see-through", Same(DsConverter.Texture(tex3c, "t3c", 3, false).Preview[0], tex3c));
        Check("texture: 4 colors", Same(DsConverter.Texture(tex3, "t2", 2, false).Preview[0], tex3));
        var tex4 = Solid(32, 32, (x, y) => Ds(x * 8, (y % 8) * 32, 64)); // exactly 256 colors
        Check("texture: 256 colors", Same(DsConverter.Texture(tex4, "t4", 4, false).Preview[0], tex4));
        var glass = Solid(16, 16, (x, y) => ((uint)(y * 17) << 24) | (few[x % 4] & 0xFFFFFF));
        var glassBack = DsConverter.Texture(glass, "g", 1, false).Preview[0];
        Check("texture: see-through 8 levels", Enumerable.Range(0, 256).All(i =>
            (glassBack.Pixels[i] >> 24) == (uint)(Math.Round((glass.Pixels[i] >> 24) * 7 / 255.0) * 255 / 7) &&
            (glassBack.Pixels[i] & 0xFFFFFF) == (glass.Pixels[i] & 0xFFFFFF)));
        var smokeBack = DsConverter.Texture(glass, "s", 6, false).Preview[0];
        Check("texture: see-through 32 levels", Enumerable.Range(0, 256).All(i => (smokeBack.Pixels[i] >> 24) == (uint)(Math.Round((glass.Pixels[i] >> 24) * 31 / 255.0) * 255 / 31)));
        var blocks = Solid(16, 16, (x, y) => (x / 4 + y / 4) % 3 == 0 ? (x % 2 == 0 ? few[0] : few[1]) : (x / 4) == 1 && y < 4 ? (x == 5 ? 0u : few[2]) : few[3]);
        var comp = DsConverter.Texture(blocks, "c", 5, false);
        Check("texture: 4×4 compressed (exact for simple blocks)", Same(comp.Preview[0], blocks));
        var photo = Solid(32, 32, (x, y) => Ds(x * 8, y * 8, (x + y) * 4));
        var compPhoto = DsConverter.Texture(photo, "p", 5, false).Preview[0];
        double err4 = Enumerable.Range(0, photo.Pixels.Length).Average(i => Quantizer.Distance(Quantizer.To555(photo.Pixels[i]), Quantizer.To555(compPhoto.Pixels[i])));
        Check("texture: 4×4 compressed close for smooth pictures", err4 < 6);
        Check("texture size must be 8…1024", Throws(() => TextureEncoder.Encode(Solid(20, 16, (x, y) => 0xFF000000u), 3, false)));

        // ---------- fonts
        var digits = TestGraphics.DigitFont();
        var parsed = NFont.Parse(digits.Build());
        Check("font saved and read back", parsed.Glyphs.Count == 11 && parsed.Map['7'] == 7 && parsed.CellWidth == 3 && parsed.CellHeight == 5 &&
                                          Enumerable.Range(0, 11).All(g => parsed.Glyphs[g].Levels.SequenceEqual(digits.Glyphs[g].Levels) && parsed.Glyphs[g].Advance == digits.Glyphs[g].Advance));
        var text = parsed.RenderText("10");
        Check("font draws text", text.Width == 10 && text.Height == 5 && text.Pixels[0 * 10 + 1] != 0 && text.Pixels[0 * 10 + 0] == 0 && text.Pixels[4 + 0] != 0);
        var made = FontMaker.Make(new FontFamily("Segoe UI"), 12, false, 1, FontMaker.Codes(0, ""));
        bool allInk = Enumerable.Range('!', '~' - '!' + 1).All(c => made.GlyphFor(c)!.Levels.Any(v => v > 0));
        Check("font made from Windows font: every letter has pixels", made.Map.Count == 95 && allInk);
        Check("font letters have real widths", made.GlyphFor('W')!.Advance > made.GlyphFor('i')!.Advance && made.GlyphFor(' ')!.Width == 0 && made.GlyphFor(' ')!.Advance > 0);
        var smooth = FontMaker.Make(new FontFamily("Segoe UI"), 16, true, 2, FontMaker.Codes(3, "Hi!"));
        var smoothBack = NFont.Parse(smooth.Build());
        Check("smooth 4-shade font round trip", smoothBack.Bpp == 2 && smoothBack.Map.Count == 5 &&
                                                smoothBack.Glyphs.Select(g => g.Levels).Zip(smooth.Glyphs.Select(g => g.Levels)).All(p => p.First.SequenceEqual(p.Second)) &&
                                                smooth.Glyphs.Any(g => g.Levels.Any(v => v is 1 or 2)));

        // ---------- Replace with Picture (into a real test ROM)
        var rom = new NdsRom(TestRom.Build());
        var renderer = new ImageRenderer(rom);
        var items = ImageScanner.Scan(rom, renderer, null, CancellationToken.None);
        ImageItem Item(string name) => items.First(i => i.Name == name);

        var field = Item("field.nscr");
        var flipped = FlipH(fieldBg);
        var rep = Replacer.Replace(field, renderer, flipped, false, items);
        renderer.Clear();
        var fieldBack = renderer.Render(field);
        int diff = Enumerable.Range(0, flipped.Pixels.Length).Count(i => fieldBack.Pixels[i] != flipped.Pixels[i]);
        int firstDiff = Enumerable.Range(0, flipped.Pixels.Length).FirstOrDefault(i => fieldBack.Pixels[i] != flipped.Pixels[i], -1);
        Check($"replace background (mirrored picture) [{diff} px differ, first at {firstDiff % 256},{firstDiff / 256}: {(firstDiff >= 0 ? fieldBack.Pixels[firstDiff].ToString("X8") + " vs " + flipped.Pixels[firstDiff].ToString("X8") : "")}; warnings {rep.Warnings.Count}]",
            diff == 0 && rep.Warnings.Count == 0);
        Check("replaced background stays packed", Lz.Detect(rom.FileSpan(rom.NamedFiles.First(f => f.Name == "field.ncgr").Id)) == LzType.Lz10);

        var hero = Item("hero.ncer");
        hero.Frame = 0;
        Replacer.Replace(hero, renderer, f1, false, items);
        renderer.Clear();
        hero.Frame = 0;
        var heroFrame0 = renderer.Render(hero);
        hero.Frame = 1;
        Check("replace sprite frame", Same(heroFrame0, f1) && Same(renderer.Render(hero), f1));

        var sheet = Item("tiles.ncgr");
        var sheetImg = renderer.Render(sheet);
        var reversed = FlipH(sheetImg);
        Replacer.Replace(sheet, renderer, reversed, false, items);
        renderer.Clear();
        Check("replace tile sheet", Same(renderer.Render(sheet), reversed));

        var checker = Item("checker");
        var newTex = Solid(32, 32, (x, y) => few[(x / 8 + y / 8) % 3]);
        var texRep = Replacer.Replace(checker, renderer, newTex, false, items);
        renderer.Clear();
        Check("replace 3D texture with new colors", Same(renderer.Render(checker), newTex) && texRep.Notes.Any(n => n.Contains("new colors")));
        var stone = Item("stone");
        var stoneImg = Solid(16, 16, (x, y) => few[(x / 4) % 2 + (y / 8) * 2]);
        Replacer.Replace(stone, renderer, stoneImg, false, items);
        renderer.Clear();
        Check("replace 4×4 compressed texture", Same(renderer.Render(stone), stoneImg));
        var bigPic = Solid(64, 64, (x, y) => few[(x / 16 + y / 16) % 3]);
        var resized = Replacer.Replace(Item("plasma"), renderer, bigPic, false, items);
        Check("replace resizes and says so", resized.Notes.Any(n => n.Contains("64×64 to 32×32")));

        var iconPic = Solid(32, 32, (x, y) => x < 2 ? 0u : few[(x / 8 + y / 8) % 4]);
        Replacer.Replace(Item("Game icon"), renderer, iconPic, false, items);
        var banner = rom.Banner!;
        var iconBack = new uint[32 * 32];
        Buffer.BlockCopy(banner.IconBgra, 0, iconBack, 0, iconBack.Length * 4);
        var bannerBytes = rom.ReadRegion(RegionKind.Banner);
        Check("replace game icon", iconBack.SequenceEqual(iconPic.Pixels) && Bin.U16(bannerBytes, 2) == Crc16.Compute(bannerBytes, 0x20, 0x820));

        var path = Path.Combine(dir, "replaced.nds");
        rom.Save(path);
        var reloaded = NdsRom.Load(path);
        var r2 = new ImageRenderer(reloaded);
        var items2 = ImageScanner.Scan(reloaded, r2, null, CancellationToken.None);
        Check("replaced pictures saved in the ROM",
            reloaded.HeaderCrcOk &&
            Same(r2.Render(items2.First(i => i.Name == "field.nscr")), flipped) &&
            Same(r2.Render(items2.First(i => i.Name == "checker")), newTex) &&
            Same(r2.Render(items2.First(i => i.Name == "tiles.ncgr")), reversed));
        Check("font shows in Images tab", items2.FirstOrDefault(i => i.Name == "digits.nftr") is { Kind: ImageKind.Font } fi && r2.Render(fi).Width > 0);
        Check("sprite animation found", items2.First(i => i.Name == "hero.ncer").AnimSource?.Name == "hero.nanr");
    }

    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch { return true; }
    }
}
