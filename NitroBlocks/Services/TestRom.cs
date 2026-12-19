using System.Text;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Builds a small, valid-looking .nds file for self-tests and screenshots. Not a playable game.</summary>
public static class TestRom
{
    public const string ReadmeText = "Hello from NitroBlocks Studio!\r\nThis is a generated test ROM.\r\n";
    public const string StoryText = "Once upon a time, a tiny DS game was opened in NitroBlocks Studio. ";

    public static byte[] Build()
    {
        byte[] Magic(string m, int size, byte fill)
        {
            var b = new byte[size];
            Array.Fill(b, fill);
            Encoding.ASCII.GetBytes(m).CopyTo(b, 0);
            return b;
        }

        var narc = new Narc();
        narc.Files.Add(TestGraphics.RainbowNcgr());
        narc.Files.Add(TestGraphics.RainbowNclr());
        narc.Files.Add(Encoding.ASCII.GetBytes("Item list: Potion, Ether, Star"));


        // (directory index, name, data). Directory 0 = root.
        var dirs = new[] { "", "gfx", "sound", "models" };
        var files = new List<(int Dir, string Name, byte[] Data)>
        {
            (0, "readme.txt", Encoding.ASCII.GetBytes(ReadmeText)),
            (0, "pack.narc", narc.Build()),
            (0, "story.bin", Lz.Compress(TestSound.StoryBmg(), LzType.Lz10)),
            (0, "digits.nftr", TestGraphics.DigitFont().Build()),
            (1, "hero.ncer", TestGraphics.HeroNcer()),
            (1, "hero.nanr", TestGraphics.HeroNanr()),
            (1, "hero.ncgr", TestGraphics.HeroNcgr()),
            (1, "hero.nclr", TestGraphics.HeroNclr()),
            (1, "field.nscr", TestGraphics.FieldNscr()),
            (1, "field.ncgr", Lz.Compress(TestGraphics.FieldNcgr(), LzType.Lz10)),
            (1, "field.nclr", TestGraphics.FieldNclr()),
            (1, "tiles.ncgr", TestGraphics.RainbowNcgr()),
            (1, "palette.nclr", TestGraphics.RainbowNclr()),
            (2, "sound_data.sdat", TestSound.Sdat()),
            (3, "hero.nsbmd", Magic("BMD0", 384, 0x66)),
            (3, "hero_tex.nsbtx", TestGraphics.TexturePack()),
        };
        files = files.OrderBy(f => f.Dir).ToList(); // ids must be contiguous per folder

        // ---- file name table
        const int OverlayCount = 1;
        var sub = new List<byte>[dirs.Length];
        var firstId = new int[dirs.Length];
        int nextId = OverlayCount;
        for (int d = 0; d < dirs.Length; d++)
        {
            sub[d] = new List<byte>();
            firstId[d] = nextId;
            foreach (var f in files.Where(f => f.Dir == d))
            {
                sub[d].Add((byte)f.Name.Length);
                sub[d].AddRange(Encoding.ASCII.GetBytes(f.Name));
                nextId++;
            }
            if (d == 0)
                for (int c = 1; c < dirs.Length; c++)
                {
                    sub[0].Add((byte)(0x80 | dirs[c].Length));
                    sub[0].AddRange(Encoding.ASCII.GetBytes(dirs[c]));
                    sub[0].Add((byte)c); sub[0].Add(0xF0);
                }
            sub[d].Add(0);
        }
        var fnt = new List<byte>();
        int subOffset = dirs.Length * 8;
        for (int d = 0; d < dirs.Length; d++)
        {
            fnt.AddRange(BitConverter.GetBytes((uint)subOffset));
            fnt.AddRange(BitConverter.GetBytes((ushort)firstId[d]));
            fnt.AddRange(BitConverter.GetBytes((ushort)(d == 0 ? dirs.Length : 0xF000)));
            subOffset += sub[d].Count;
        }
        foreach (var s in sub) fnt.AddRange(s);

        // ---- layout
        var rom = new List<byte>(new byte[0x4000]);
        uint Append(byte[] data, uint align = 0x200)
        {
            while (rom.Count % align != 0) rom.Add(0xFF);
            uint at = (uint)rom.Count;
            rom.AddRange(data);
            return at;
        }

        // Real program code: a little playable demo (see EmuDemo).
        var arm9 = EmuDemo.Arm9();
        var arm7 = EmuDemo.Arm7();
        var overlayCode = new byte[0x300];
        for (int i = 0; i < overlayCode.Length; i += 4) { overlayCode[i + 2] = 0xA0; overlayCode[i + 3] = 0xE1; }

        uint arm9At = (uint)rom.Count; rom.AddRange(arm9);
        uint arm7At = Append(arm7);
        var y9 = new byte[32];
        BitConverter.GetBytes(0u).CopyTo(y9, 0);          // overlay id
        BitConverter.GetBytes(0x02100000u).CopyTo(y9, 4); // RAM address
        BitConverter.GetBytes((uint)overlayCode.Length).CopyTo(y9, 8);
        BitConverter.GetBytes(0u).CopyTo(y9, 0x18);       // file id 0
        uint y9At = Append(y9);
        uint fntAt = Append(fnt.ToArray());
        int totalFiles = OverlayCount + files.Count;
        uint fatAt = Append(new byte[totalFiles * 8]);
        uint bannerAt = Append(BuildBanner());

        var fat = new (uint, uint)[totalFiles];
        uint ovAt = Append(overlayCode);
        fat[0] = (ovAt, ovAt + (uint)overlayCode.Length);
        for (int i = 0; i < files.Count; i++)
        {
            uint at = Append(files[i].Data);
            fat[OverlayCount + i] = (at, at + (uint)files[i].Data.Length);
        }
        uint used = (uint)rom.Count;
        while (rom.Count % 0x200 != 0) rom.Add(0xFF);

        var o = rom.ToArray();
        for (int i = 0; i < totalFiles; i++)
        {
            Bin.SetU32(o, fatAt + i * 8, fat[i].Item1);
            Bin.SetU32(o, fatAt + i * 8 + 4, fat[i].Item2);
        }

        // ---- header
        Encoding.ASCII.GetBytes("NBLOCKSTEST").CopyTo(o, 0);
        Encoding.ASCII.GetBytes("NBTE").CopyTo(o, 0x0C);
        Encoding.ASCII.GetBytes("01").CopyTo(o, 0x10);
        o[0x12] = 0;
        byte cap = 0;
        while ((0x20000L << cap) < o.Length) cap++;
        o[0x14] = cap;
        Bin.SetU32(o, 0x20, arm9At); Bin.SetU32(o, 0x24, EmuDemo.Arm9Base); Bin.SetU32(o, 0x28, EmuDemo.Arm9Base); Bin.SetU32(o, 0x2C, (uint)arm9.Length);
        Bin.SetU32(o, 0x30, arm7At); Bin.SetU32(o, 0x34, EmuDemo.Arm7Base); Bin.SetU32(o, 0x38, EmuDemo.Arm7Base); Bin.SetU32(o, 0x3C, (uint)arm7.Length);
        Bin.SetU32(o, 0x40, fntAt); Bin.SetU32(o, 0x44, (uint)fnt.Count);
        Bin.SetU32(o, 0x48, fatAt); Bin.SetU32(o, 0x4C, (uint)(totalFiles * 8));
        Bin.SetU32(o, 0x50, y9At); Bin.SetU32(o, 0x54, 32);
        Bin.SetU32(o, 0x68, bannerAt);
        Bin.SetU32(o, 0x80, used);
        Bin.SetU32(o, 0x84, 0x4000);
        Bin.SetU16(o, 0x15E, Crc16.Compute(o, 0, 0x15E));
        return o;
    }

    static byte[] BuildBanner()
    {
        var b = new byte[0x840];
        Bin.SetU16(b, 0, 1);
        // Icon: an orange block with a darker border on a transparent background.
        for (int tile = 0; tile < 16; tile++)
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x += 2)
                {
                    int px = (tile % 4) * 8 + x, py = (tile / 4) * 8 + y;
                    int Color(int cx, int cy)
                    {
                        if (cx < 3 || cx > 28 || cy < 3 || cy > 28) return 0;
                        if (cx < 6 || cx > 25 || cy < 6 || cy > 25) return 2;
                        return (cx / 4 + cy / 4) % 2 == 0 ? 1 : 3;
                    }
                    b[0x20 + tile * 32 + y * 4 + x / 2] = (byte)(Color(px, py) | (Color(px + 1, py) << 4));
                }
        ushort Rgb(int r, int g, int bl) => (ushort)((r >> 3) | ((g >> 3) << 5) | ((bl >> 3) << 10));
        Bin.SetU16(b, 0x220 + 2, Rgb(0xF5, 0x9E, 0x2A));
        Bin.SetU16(b, 0x220 + 4, Rgb(0x8A, 0x4B, 0x08));
        Bin.SetU16(b, 0x220 + 6, Rgb(0xFF, 0xD2, 0x7A));
        var title = Encoding.Unicode.GetBytes("NitroBlocks Test\nSample ROM\nNitroBlocks Studio");
        for (int lang = 0; lang < 6; lang++) title.CopyTo(b, 0x240 + lang * 0x100);
        Bin.SetU16(b, 2, Crc16.Compute(b, 0x20, 0x820));
        return b;
    }
}
