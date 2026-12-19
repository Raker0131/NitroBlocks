using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>
/// A small real DS program (ARM9 + ARM7 machine code built with <see cref="ArmAsm"/>): walk the hero with the D-pad,
/// touch the bottom screen to move a second hero there, press A to beep. Used by the test ROM and the self-test.
/// </summary>
public static class EmuDemo
{
    public const uint Arm9Base = 0x02000000, Arm7Base = 0x02380000;
    /// <summary>Main-memory word where the ARM7 leaves the touch position for the ARM9 (x | y &lt;&lt; 16 | 0x80000000 when touched).</summary>
    public const uint TouchMail = 0x02200000;
    /// <summary>Main-memory words the ARM9 updates every frame: frame counter, hero x, hero y (for tests).</summary>
    public const uint Status = 0x02200010;
    public const int StartX = 112, StartY = 80;

    static byte[] Pack4(byte[] indices)
    {
        var o = new byte[indices.Length / 2];
        for (int i = 0; i < o.Length; i++) o[i] = (byte)((indices[i * 2] & 15) | ((indices[i * 2 + 1] & 15) << 4));
        return o;
    }

    static byte[] Halves(IReadOnlyList<ushort> v)
    {
        var o = new byte[v.Count * 2];
        for (int i = 0; i < v.Count; i++) { o[i * 2] = (byte)v[i]; o[i * 2 + 1] = (byte)(v[i] >> 8); }
        return o;
    }

    const int R0 = 0, R1 = 1, R2 = 2, R3 = 3, R4 = 4, R5 = 5, R6 = 6, R7 = 7, R8 = 8, R9 = 9, R10 = 10, R11 = 11, R12 = 12;

    /// <summary>The interrupt handler both CPUs use: acknowledge, and tell the BIOS's wait call what happened.</summary>
    static void IrqHandler(ArmAsm a, uint flagsAddress)
    {
        a.Mov(R0, 0x04000000);
        a.Add(R0, R0, 0x200);
        a.Ldr(R1, R0, 0x14);  // IF
        a.Ldr(R2, R0, 0x10);  // IE
        a.And(R1, R1, Op2.R(R2));
        a.Str(R1, R0, 0x14);  // acknowledge
        a.LoadConst(R2, flagsAddress);
        a.Ldr(R3, R2);
        a.Orr(R3, R3, Op2.R(R1));
        a.Str(R3, R2);
        a.Ret();
    }

    /// <summary>Waits until the serial bus has finished sending a byte.</summary>
    static void Wait(ArmAsm a, int io, int temp)
    {
        var again = a.Here();
        a.Ldrh(temp, io, 0);
        a.Tst(temp, 0x80);
        a.B(again, Cond.NE);
    }

    static void Copy(ArmAsm a, Label src, uint dst, int bytes)
    {
        a.LoadAddress(R0, src);
        a.LoadConst(R1, dst);
        a.LoadConst(R2, (uint)(bytes / 2)); // CpuSet: halfword count
        a.Swi(0x0B);
    }

    public static byte[] Arm9()
    {
        var a = new ArmAsm(Arm9Base);
        var field = new Label("fieldTiles"); var fieldMap = new Label("fieldMap"); var fieldPal = new Label("fieldPal");
        var hero = new Label("heroTiles"); var heroPal = new Label("heroPal");
        var irq = new Label("irq"); var loop = new Label("loop");

        // A DS or flashcard menu can leave memory set up in any way, so set up everything that's needed.
        Game.GameBuilder.Setup9(a);
        a.LoadConst(ArmAsm.SP, 0x03002F7C);
        a.Poke16(0x04000304, 0x820F);      // screens and drawing chips on
        // Video memory: A = top backgrounds, B = top sprites, C = bottom backgrounds, D = bottom sprites.
        a.Poke8(0x04000240, 0x81); a.Poke8(0x04000241, 0x82); a.Poke8(0x04000242, 0x84); a.Poke8(0x04000243, 0x84);
        a.Poke32(0x04000000, 0x00011110); // top: mode 0, BG0 + sprites, 1D sprite tiles
        a.Poke32(0x04001000, 0x00011010); // bottom: sprites only
        a.Poke16(0x04000008, 0x1F00);     // BG0: tiles at 0, map at 0xF800
        Copy(a, fieldPal, 0x05000000, TestGraphics.FieldColors.Length * 2);
        Copy(a, heroPal, 0x05000200, TestGraphics.HeroColors.Length * 2);
        Copy(a, heroPal, 0x05000600, TestGraphics.HeroColors.Length * 2);
        a.Poke16(0x05000400, 0x4C63);     // bottom backdrop: dark blue
        var fieldTiles = Pack4(NTiles.Parse(TestGraphics.FieldNcgr()).Indices);
        var heroTiles = Pack4(NTiles.Parse(TestGraphics.HeroNcgr()).Indices);
        Copy(a, field, 0x06000000, fieldTiles.Length);
        Copy(a, fieldMap, 0x0600F800, 32 * 24 * 2);
        Copy(a, hero, 0x06400000, heroTiles.Length);
        Copy(a, hero, 0x06600000, heroTiles.Length);
        // Hide every sprite on both screens.
        a.LoadConst(R0, 0x07000000);
        a.Mov(R1, 0x200);
        a.Mov(R2, 256);
        var hide = a.Here("hide");
        a.StrhPost(R1, R0, 8);
        a.Sub(R2, R2, 1, s: true);
        a.B(hide, Cond.NE);

        // Interrupts: VBlank, through the BIOS's dispatcher.
        a.LoadAddress(R0, irq);
        a.LoadConst(R1, 0x03003FFC);
        a.Str(R0, R1);
        a.Poke32(0x04000210, 1);           // IE = VBlank
        a.Poke16(0x04000004, 8);           // DISPSTAT: VBlank interrupt on
        a.Poke16(0x04000184, 0x8008);      // IPC FIFO on
        a.Poke32(0x04000208, 1);           // IME
        a.Mov(R4, StartX); a.Mov(R5, StartY); a.Mov(R6, 0); a.Mov(R8, 0); a.Mov(R11, 0);

        a.Mark(loop);
        a.Swi(0x05);                       // VBlankIntrWait
        a.Add(R11, R11, 1);
        a.LoadConst(R10, 0x04000000);
        a.Add(R0, R10, 0x100);
        a.Ldrh(R0, R0, 0x30);              // KEYINPUT (0 = pressed)
        a.Mvn(R0, Op2.R(R0));
        a.LoadConst(R1, 0x3FF);
        a.And(R0, R0, Op2.R(R1));
        a.Tst(R0, 0x10); a.Add(R4, R4, 2, Cond.NE);   // right
        a.Tst(R0, 0x20); a.Sub(R4, R4, 2, Cond.NE);   // left
        a.Tst(R0, 0x40); a.Sub(R5, R5, 2, Cond.NE);   // up
        a.Tst(R0, 0x80); a.Add(R5, R5, 2, Cond.NE);   // down
        a.Cmp(R4, 0); a.Mov(R4, 0, Cond.LT);
        a.Cmp(R5, 0); a.Mov(R5, 0, Cond.LT);
        a.Cmp(R4, 224); a.Mov(R4, 224, Cond.GT);
        a.Cmp(R5, 160); a.Mov(R5, 160, Cond.GT);
        a.Tst(R0, 0xF0); a.Add(R6, R6, 1, Cond.NE);   // walking animation
        // A newly pressed: ask the ARM7 for a beep.
        a.Bic(R1, R0, Op2.R(R8));
        a.Mov(R8, Op2.R(R0));
        a.Tst(R1, 1);
        a.Add(R2, R10, 0x100, Cond.NE);
        a.Mov(R3, 1, Cond.NE);
        a.Str(R3, R2, 0x88, Cond.NE);      // IPC FIFO send
        // Top hero sprite.
        a.Mov(R1, Op2.R(R6, Shift.LSR, 3));
        a.And(R1, R1, 1);
        a.Mov(R1, Op2.R(R1, Shift.LSL, 4)); // tile 0 or 16
        a.LoadConst(R2, 0x07000000);
        a.And(R3, R5, 0xFF);
        a.Strh(R3, R2, 0);                 // attr0: y
        a.Mov(R3, Op2.R(R4));
        a.Orr(R3, R3, 0x8000);             // 32×32
        a.Strh(R3, R2, 2);
        a.Strh(R1, R2, 4);
        // Bottom: the blue hero where the stylus is.
        a.LoadConst(R7, TouchMail);
        a.Ldr(R0, R7);
        a.LoadConst(R2, 0x07000400);
        a.Tst(R0, 0x80000000);
        a.Mov(R3, 0x200, Cond.EQ);
        a.Strh(R3, R2, 0, Cond.EQ);
        a.Mov(R3, Op2.R(R0, Shift.LSR, 16), Cond.NE);
        a.And(R3, R3, 0xFF, Cond.NE);
        a.Sub(R3, R3, 16, Cond.NE);
        a.And(R3, R3, 0xFF, Cond.NE);
        a.Strh(R3, R2, 0, Cond.NE);
        a.LoadConst(R1, 0x1FF);
        a.And(R3, R0, Op2.R(R1));
        a.Sub(R3, R3, 16);
        a.And(R3, R3, Op2.R(R1));
        a.Orr(R3, R3, 0x8000);
        a.Strh(R3, R2, 2);
        a.Mov(R3, 0x1000);                 // palette row 1 (blue)
        a.Strh(R3, R2, 4);
        // Status for tests.
        a.LoadConst(R7, Status);
        a.Str(R11, R7, 0); a.Str(R4, R7, 4); a.Str(R5, R7, 8);
        a.B(loop);
        a.Pool();

        a.Mark(irq);
        IrqHandler(a, 0x03003FF8);
        a.Pool();

        a.Align(4); a.Mark(fieldPal); a.Bytes(Halves(TestGraphics.FieldColors));
        a.Align(4); a.Mark(heroPal); a.Bytes(Halves(TestGraphics.HeroColors));
        a.Align(4); a.Mark(fieldMap); a.Bytes(Halves(TestGraphics.FieldMap()));
        a.Align(4); a.Mark(field); a.Bytes(fieldTiles);
        a.Align(4); a.Mark(hero); a.Bytes(heroTiles);
        a.Align(4);
        return a.ToArray();
    }

    /// <summary>Beep tone: 880 Hz square wave on channel 8.</summary>
    public const ushort BeepTimer = 0xF6B3;

    public static byte[] Arm7()
    {
        var a = new ArmAsm(Arm7Base);
        var loop = new Label("loop"); var tsc = new Label("readTouch");
        var noTouch = new Label("noTouch"); var fifo = new Label("fifo"); var noMsg = new Label("noMsg"); var done = new Label("done"); var power = new Label("power"); var codec = new Label("codec"); var send = new Label("send"); var ds = new Label("ds");

        Game.GameBuilder.Setup7(a);
        a.LoadConst(ArmAsm.SP, 0x0380FD80);
        // On a DSi, first switch the sound and touch chip to the DS way of working.
        a.LoadConst(R0, 0x04004700); a.Ldrh(R4, R0, 0); a.Cmp(R4, 0); a.B(ds, Cond.EQ);
        foreach (var (reg, v) in new[] { (0, 1), (0x26, 0xA7), (0x27, 0xA7), (0x2E, 3), (0x21, 0x20), (0x22, 0xF0), (0x22, 0x70), (0, 0), (0x52, 0x80), (0x51, 0), (0, 3), (3, 0), (2, 0x98), (0, 0xFF), (5, 0) })
        {
            a.Mov(R0, (uint)reg << 1); a.Mov(R1, (uint)v); a.Bl(codec);
        }
        a.LoadConst(R0, 0x04004700); a.And(R4, R4, 0x2000); a.LoadConst(R1, 0x8008); a.Orr(R4, R4, Op2.R(R1)); a.Strh(R4, R0, 0);
        a.Mark(ds);
        // Speakers: the power chip's amplifier on and not muted, then the mixer.
        a.Mov(R0, 0x80); a.Mov(R1, 0); a.Bl(power);
        a.And(R1, R0, 0x3C); a.Orr(R1, R1, 1);
        a.Mov(R0, 0); a.Bl(power);
        a.Poke16(0x04000304, 1);
        a.Poke16(0x04000504, 0x200);
        a.Poke32(0x04000208, 0);           // no interrupt handler: WaitScreen7 looks at the flag itself
        a.Poke16(0x04000004, 8);
        a.Poke32(0x04000210, 1);
        a.Poke16(0x04000184, 0x8008);
        a.Poke16(0x04000500, 0x807F);      // sound on, full volume
        a.Mov(R9, 0);

        a.Mark(loop);
        Game.GameBuilder.WaitScreen7(a);
        a.LoadConst(R10, 0x04000000);
        a.Add(R0, R10, 0x100);
        a.Ldrh(R0, R0, 0x36);              // EXTKEYIN: bit 6 = 0 while touching
        a.Tst(R0, 0x40);
        a.B(noTouch, Cond.NE);
        a.Mov(R0, 0xD0); a.Bl(tsc); a.Mov(R4, Op2.R(R0)); // X
        a.Mov(R0, 0x90); a.Bl(tsc); a.Mov(R5, Op2.R(R0)); // Y
        // How most touch screens are: a pixel is 13.8 steps wide and 19.5 high. Only games made of blocks read the console's own settings.
        a.LoadConst(R1, 4745); a.LoadConst(R2, unchecked((uint)-1390423)); a.Mla(R0, R4, R1, R2);
        a.Mov(R4, Op2.R(R0, Shift.ASR, 16), s: true); a.Mov(R4, 0, Cond.MI);
        a.LoadConst(R1, 3367); a.LoadConst(R2, unchecked((uint)-636852)); a.Mla(R0, R5, R1, R2);
        a.Mov(R5, Op2.R(R0, Shift.ASR, 16), s: true); a.Mov(R5, 0, Cond.MI);
        a.LoadConst(R1, 0x1FF);
        a.And(R4, R4, Op2.R(R1));
        a.And(R5, R5, 0xFF);
        a.Orr(R0, R4, Op2.R(R5, Shift.LSL, 16));
        a.Orr(R0, R0, 0x80000000);
        a.B(fifo);
        a.Mark(noTouch);
        a.Mov(R0, 0);
        a.Mark(fifo);
        a.LoadConst(R1, TouchMail);
        a.Str(R0, R1);
        a.Add(R1, R10, 0x100);
        a.Ldrh(R0, R1, 0x84);
        a.Tst(R0, 0x100);                  // receive queue empty?
        a.B(noMsg, Cond.NE);
        a.LoadConst(R1, 0x04100000);
        a.Ldr(R0, R1);
        a.LoadConst(R1, 0x04000480);
        a.LoadConst(R0, BeepTimer);
        a.Strh(R0, R1, 8);
        a.LoadConst(R0, 0xE340007F);       // start, square wave 50%, pan centre, volume 127
        a.Str(R0, R1);
        a.Mov(R9, 10);
        a.Mark(noMsg);
        a.Cmp(R9, 0);
        a.B(done, Cond.EQ);
        a.Sub(R9, R9, 1, s: true);
        a.LoadConst(R1, 0x04000480, Cond.EQ);
        a.Mov(R0, 0, Cond.EQ);
        a.Str(R0, R1, 0, Cond.EQ);
        a.Mark(done);
        a.B(loop);
        a.Pool();

        // r0 = touch controller command; returns the 12-bit reading.
        a.Mark(tsc);
        a.LoadConst(R3, 0x040001C0);
        a.LoadConst(R1, 0x8A01);
        a.Strh(R1, R3, 0);
        a.Strh(R0, R3, 2);
        Wait(a, R3, R1);
        a.Mov(R1, 0);
        a.Strh(R1, R3, 2);
        Wait(a, R3, R1);
        a.Ldrh(R2, R3, 2);
        a.And(R2, R2, 0x7F);
        a.LoadConst(R1, 0x8201);
        a.Strh(R1, R3, 0);
        a.Mov(R1, 0);
        a.Strh(R1, R3, 2);
        Wait(a, R3, R1);
        a.Ldrh(R1, R3, 2);
        a.Mov(R0, Op2.R(R2, Shift.LSL, 5));
        a.Orr(R0, R0, Op2.R(R1, Shift.LSR, 3));
        a.Mov(R1, 0);
        a.Strh(R1, R3, 0);
        a.Ret();
        a.Pool();

        // r0 = power chip register (0x80 + register to read), r1 = value; returns what it answered.
        a.Mark(power);
        a.LoadConst(R2, 0x8802);
        a.B(send);
        a.Mark(codec);                     // r0 = DSi sound chip register * 2, r1 = value
        a.LoadConst(R2, 0x8A01);
        a.Mark(send);
        a.LoadConst(R3, 0x040001C0);
        a.Strh(R2, R3, 0);
        a.Mov(R12, Op2.R(R2));
        a.Strh(R0, R3, 2);
        Wait(a, R3, R2);
        a.Bic(R2, R12, 0x800);
        a.Strh(R2, R3, 0);
        a.Strh(R1, R3, 2);
        Wait(a, R3, R2);
        a.Ldrh(R0, R3, 2);
        a.And(R0, R0, 0xFF);
        a.Mov(R1, 0);
        a.Strh(R1, R3, 0);
        a.Ret();
        a.Pool();

        a.Pool();
        return a.ToArray();
    }
}
