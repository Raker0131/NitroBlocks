using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>Stage 6 self-tests: the ARM CPUs, BIOS calls, hardware and the demo game running.</summary>
static class SelfTestEmu
{
    const uint Out = 0x02100000;

    /// <summary>A minimal game image: the given ARM9 code and an ARM7 that does nothing.</summary>
    public static byte[] MiniRom(byte[] arm9, byte[]? arm7 = null)
    {
        if (arm7 == null)
        {
            var a7 = new ArmAsm(0x02380000);
            var l = a7.Here(); a7.B(l);
            arm7 = a7.ToArray();
        }
        int arm9At = 0x200, arm7At = (arm9At + arm9.Length + 0x1FF) & ~0x1FF;
        var rom = new byte[(arm7At + arm7.Length + 0x1FF) & ~0x1FF];
        System.Text.Encoding.ASCII.GetBytes("NBTEST").CopyTo(rom, 0);
        Bin.SetU32(rom, 0x20, (uint)arm9At); Bin.SetU32(rom, 0x24, 0x02000000); Bin.SetU32(rom, 0x28, 0x02000000); Bin.SetU32(rom, 0x2C, (uint)arm9.Length);
        Bin.SetU32(rom, 0x30, (uint)arm7At); Bin.SetU32(rom, 0x34, 0x02380000); Bin.SetU32(rom, 0x38, 0x02380000); Bin.SetU32(rom, 0x3C, (uint)arm7.Length);
        arm9.CopyTo(rom, arm9At);
        arm7.CopyTo(rom, arm7At);
        return rom;
    }

    /// <summary>Saves both screens (top above bottom) as a PNG.</summary>
    public static void SaveScreens(NdsMachine m, string path)
    {
        var px = new uint[256 * 384];
        lock (m.Screens) Array.Copy(m.Screens, px, px.Length);
        var bmp = BitmapSource.Create(256, 384, 96, 96, PixelFormats.Bgra32, null, px, 256 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }

    static uint Rgb(ushort bgr555)
    {
        int r = bgr555 & 31, g = (bgr555 >> 5) & 31, b = (bgr555 >> 10) & 31;
        return 0xFF000000u | (uint)((r << 3 | r >> 2) << 16 | (g << 3 | g >> 2) << 8 | (b << 3 | b >> 2));
    }

    public static void Run(Action<string, bool> Check, string dir)
    {
        CpuTests(Check);
        DemoTests(Check, dir);
    }

    static void CpuTests(Action<string, bool> Check)
    {
        var lzData = Enumerable.Range(0, 600).Select(i => (byte)(i % 37 < 20 ? 'A' + i % 5 : i)).ToArray();
        var lz = Lz.Compress(lzData, LzType.Lz10);
        var crcData = Enumerable.Range(0, 100).Select(i => (byte)(i * 7)).ToArray();

        var a = new ArmAsm(0x02000000);
        var thumb = new Label("thumb"); var lzL = new Label("lz"); var crcL = new Label("crc"); var end = new Label("end");
        a.LoadConst(11, Out);
        // 0: flags from an overflowing add
        a.Mov(0, 0x80000000);
        a.Add(1, 0, Op2.R(0), s: true);
        a.Mrs(2);
        a.Mov(2, Op2.R(2, Shift.LSR, 28));
        a.Str(2, 11, 0x00);
        // 4/8: 64-bit multiply
        a.Mvn(3, 0); a.Mov(4, 2);
        a.Umull(5, 6, 3, 4);
        a.Str(5, 11, 0x04); a.Str(6, 11, 0x08);
        // C: count leading zeros
        a.Mov(5, 0x10000);
        a.Clz(6, 5);
        a.Str(6, 11, 0x0C);
        // 10/14: BIOS divide
        a.Mvn(0, 6);            // -7
        a.Mov(1, 2);
        a.Swi(0x09);
        a.Str(0, 11, 0x10); a.Str(1, 11, 0x14);
        // 18: BIOS square root
        a.LoadConst(0, 1000000);
        a.Swi(0x0D);
        a.Str(0, 11, 0x18);
        // 1C/20: hardware divider
        a.LoadConst(10, 0x04000280);
        a.Mov(0, 0); a.Str(0, 10, 0);              // 32/32 mode
        a.Mov(0, 100); a.Str(0, 10, 0x10);
        a.Mov(0, 7); a.Str(0, 10, 0x18); a.Mov(0, 0); a.Str(0, 10, 0x1C);
        a.Ldr(0, 10, 0x20); a.Str(0, 11, 0x1C);
        a.Ldr(0, 10, 0x28); a.Str(0, 11, 0x20);
        // 24: hardware square root
        a.LoadConst(0, 144); a.Str(0, 10, 0x38); a.Mov(0, 0); a.Str(0, 10, 0x3C);
        a.Ldr(0, 10, 0x34); a.Str(0, 11, 0x24);
        // 28/2C: a Thumb function
        a.BlxThumb(thumb);
        a.Str(0, 11, 0x28); a.Str(1, 11, 0x2C);
        // 30..3C: store-multiple and load-multiple
        a.Mov(0, 1); a.Mov(1, 2); a.Mov(2, 3); a.Mov(3, 4);
        a.Add(9, 11, 0x30);
        a.Stmia(9, true, 0, 1, 2, 3);
        a.Sub(9, 9, 16);
        a.Ldmia(9, false, 4, 5, 6, 7);
        a.Add(4, 4, Op2.R(7));                     // 1 + 4
        a.Str(4, 11, 0x40);
        // DMA: copy 0x30..0x3C to 0x50..0x5C
        a.LoadConst(10, 0x040000D4);
        a.Add(0, 11, 0x30); a.Str(0, 10, 0);
        a.Add(0, 11, 0x50); a.Str(0, 10, 4);
        a.LoadConst(0, 0x84000004); a.Str(0, 10, 8);
        // LZ77 unpack to Out+0x100
        a.LoadAddress(0, lzL);
        a.Add(1, 11, 0x100);
        a.Swi(0x11);
        // CRC
        a.LoadConst(0, 0xFFFF);
        a.LoadAddress(1, crcL);
        a.Mov(2, crcData.Length);
        a.Swi(0x0E);
        a.Str(0, 11, 0x60);
        // timer 0 counting
        a.LoadConst(10, 0x04000100);
        a.Mov(0, 0x800000); a.Str(0, 10, 0);       // reload 0, start, prescaler 1
        a.Mov(0, 200);
        var spin = a.Here("spin");
        a.Sub(0, 0, 1, s: true);
        a.B(spin, Cond.NE);
        a.Ldrh(0, 10, 0);
        a.Str(0, 11, 0x64);
        a.Mov(0, 0x600);
        a.Add(0, 0, 0xD);
        a.Str(0, 11, 0x68);                        // "done" marker
        a.Mark(end);
        a.B(end);
        a.Pool();
        a.Align(4);
        a.Mark(thumb);
        a.T(0x2005);  // mov r0, #5
        a.T(0x3007);  // add r0, #7
        a.T(0x0081);  // lsl r1, r0, #2
        a.T(0x4770);  // bx lr
        a.Align(4);
        a.Mark(lzL); a.Bytes(lz); a.Align(4);
        a.Mark(crcL); a.Bytes(crcData); a.Align(4);

        var m = new NdsMachine();
        m.Boot(MiniRom(a.ToArray()));
        m.RunFrame();
        uint W(int o) => NdsMachine.R32(m.MainRam, (int)(Out - 0x02000000) + o);
        Check($"emu: program ran to the end (ARM9 at {m.Arm9.Pc:X8}, thumb {m.Arm9.Thumb}, r0 {m.Arm9.R[0]:X}, lr {m.Arm9.R[14]:X8})", W(0x68) == 0x60D);
        Check("emu: add sets zero, carry and overflow flags", W(0x00) == 0x7);
        Check("emu: 64-bit multiply", W(0x04) == 0xFFFFFFFE && W(0x08) == 1);
        Check("emu: count leading zeros", W(0x0C) == 15);
        Check("emu: BIOS divide", (int)W(0x10) == -3 && (int)W(0x14) == -1);
        Check("emu: BIOS square root", W(0x18) == 1000);
        Check("emu: hardware divider", W(0x1C) == 14 && W(0x20) == 2);
        Check("emu: hardware square root", W(0x24) == 12);
        Check("emu: ARM calls Thumb and back", W(0x28) == 12 && W(0x2C) == 48);
        Check("emu: store/load multiple", W(0x30) == 1 && W(0x3C) == 4 && W(0x40) == 5);
        Check("emu: DMA copy", W(0x50) == 1 && W(0x54) == 2 && W(0x58) == 3 && W(0x5C) == 4);
        Check("emu: BIOS LZ77 unpack", m.MainRam.AsSpan(0x100100, lzData.Length).SequenceEqual(lzData));
        Check("emu: BIOS CRC16", W(0x60) == NdsMachine.Crc16Bios(0xFFFF, crcData, 0, crcData.Length));
        Check("emu: timer counts", W(0x64) > 200 && W(0x64) < 5000);
        Check("emu: no crash", !m.Crashed(out _));
    }

    static void DemoTests(Action<string, bool> Check, string dir)
    {
        DemoTests((n, ok) => Check(n, ok), dir, false);
        // Found on a real DS: some menus leave the fast memory elsewhere and the speakers off.
        DemoTests((n, ok) => Check("from a flashcard menu: " + n, ok), dir, true);
        DemoTests((n, ok) => Check("on a DSi from an SD card menu: " + n, ok), dir, true, true);
    }

    static void DemoTests(Action<string, bool> Check, string dir, bool messy, bool dsi = false)
    {
        var m = new NdsMachine { MessyBoot = messy, DsiBoot = dsi };
        m.Boot(TestRom.Build());
        long early = 0;
        for (int i = 0; i < 30; i++) { m.RunFrame(); if (i == 9) early = m.Arm7.Instructions; }
        uint St(int o) => NdsMachine.R32(m.MainRam, (int)(EmuDemo.Status - 0x02000000) + o);
        Check("demo: game loop runs once per frame", St(0) >= 28 && St(0) <= 31);
        Check("demo: both CPUs alive", !m.Crashed(out _) && m.Arm9.Instructions > 1000 && m.Arm7.Instructions - early >= 20 * 10);
        uint[] px = new uint[256 * 384];
        lock (m.Screens) Array.Copy(m.Screens, px, px.Length);
        uint sky = Rgb(TestGraphics.FieldColors[1]);
        Check("demo: field background drawn", px[10 * 256 + 10] == sky || px[10 * 256 + 10] == Rgb(TestGraphics.FieldColors[0]) || px.Take(256 * 100).Count(p => p == sky) > 5000);
        int heroCx = EmuDemo.StartX + 16, heroCy = EmuDemo.StartY + 16;
        Check("demo: hero sprite drawn", px[heroCy * 256 + heroCx] == Rgb(TestGraphics.HeroColors[2]));
        Check("demo: bottom screen backdrop", px[256 * 192 + 100 * 256 + 5] == Rgb(0x4C63));

        m.Buttons = 1 << NdsMachine.KeyRight;
        for (int i = 0; i < 20; i++) m.RunFrame();
        m.Buttons = 0;
        m.RunFrame();
        Check("demo: D-pad walks the hero", St(4) == EmuDemo.StartX + 40);

        m.TouchDown = true; m.TouchX = 100; m.TouchY = 120;
        m.RunFrame(); m.RunFrame(); m.RunFrame();
        lock (m.Screens) Array.Copy(m.Screens, px, px.Length);
        uint blue = Rgb(TestGraphics.HeroColors[16 + 2]);
        Check("demo: touch moves the bottom hero", px[256 * 192 + 120 * 256 + 100] == blue);
        uint mail = NdsMachine.R32(m.MainRam, (int)(EmuDemo.TouchMail - 0x02000000));
        Check($"demo: touch position is about right ({mail & 0x1FF}, {(mail >> 16) & 0xFF} for 100, 120)", Math.Abs((int)(mail & 0x1FF) - 100) <= 6 && Math.Abs((int)((mail >> 16) & 0xFF) - 120) <= 6);
        SaveScreens(m, Path.Combine(dir, "emu_demo.png"));
        m.TouchDown = false;

        var buf = new short[65536];
        m.TakeAudio(buf);
        m.Buttons = 1 << NdsMachine.KeyA;
        m.RunFrame(); m.RunFrame(); m.RunFrame(); m.RunFrame();
        m.Buttons = 0;
        int n = m.TakeAudio(buf);
        int peak = 0, crossings = 0, first = -1, last = 0;
        for (int i = 2; i < n; i += 2)
        {
            if (buf[i] == 0) continue;
            if (first < 0) first = i;
            last = i;
            peak = Math.Max(peak, Math.Abs((int)buf[i]));
            if ((buf[i] > 0) != (buf[i - 2] > 0) && buf[i - 2] != 0) crossings++;
        }
        double seconds = Math.Max(1, last - first) / 2.0 / NdsMachine.SampleRate;
        double hz = crossings / 2.0 / seconds;
        Check("demo: A button beeps through the sound chip", peak > 3000);
        Check("demo: beep pitch is about 880 Hz", hz > 780 && hz < 980);
        for (int i = 0; i < 15; i++) m.RunFrame();
        n = m.TakeAudio(buf);
        Check("demo: beep stops", buf.Skip(n - 2000).Take(2000).All(s => s == 0));

        // Speed: one second of DS time should take well under a second here.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) m.RunFrame();
        Check($"demo: full speed ({sw.ElapsedMilliseconds} ms per DS second)", sw.ElapsedMilliseconds < 1000);

        // Save memory
        m.Save[5] = 0x42;
        Check("emu: firmware user settings CRC", NdsMachine.Crc16Bios(0xFFFF, NdsMachine.MakeFirmware(), 0x3FE00, 0x70) == NdsMachine.R16(NdsMachine.MakeFirmware(), 0x3FE72));
    }
}
