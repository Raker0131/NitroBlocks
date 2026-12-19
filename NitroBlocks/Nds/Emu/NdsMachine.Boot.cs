using System.IO;
namespace NitroBlocks.Nds.Emu;

public sealed partial class NdsMachine
{
    /// <summary>Where the stand-in BIOS loops when the game crashes (undefined instruction, abort…).</summary>
    public uint CrashLoop9, CrashLoop7;

    /// <summary>
    /// For tests: starts the way some flashcard menus do, with the fast memory elsewhere, the speakers off and leftovers everywhere.
    /// A game that sets up everything it needs runs the same either way.
    /// </summary>
    public bool MessyBoot;

    /// <summary>
    /// For tests: a DSi whose sound and touch chip is still in the DSi's own mode, as after starting a game from an SD card menu.
    /// DS sound and the DS way of reading the touch screen only work after the game has switched the chip over.
    /// </summary>
    public bool DsiBoot;

    /// <summary>For tests, with <see cref="DsiBoot"/>: the menu has already switched the sound and touch chip to the DS way.</summary>
    public bool DsiChipReady;

    /// <summary>The file name a menu tells the game it was started from (libnds' argv), or null.</summary>
    public string? Argv;

    /// <summary>Loads a game and starts it the way the DS does after its boot menu.</summary>
    public void Boot(byte[] rom, byte[]? save = null)
    {
        if (rom.Length < 0x200) throw new InvalidDataException("This file is too small to be a DS game.");
        Rom = rom;
        if (save != null) Save = save.Length >= 0x80000 ? save : save.Concat(Enumerable.Repeat((byte)0xFF, 0x80000 - save.Length)).ToArray();
        Firmware = MakeFirmware(Nickname, player: PlayerId, oldRadio: OldRadio);
        BuildBios();

        uint arm9Off = R32(rom, 0x20), arm9Entry = R32(rom, 0x24), arm9Ram = R32(rom, 0x28), arm9Size = R32(rom, 0x2C);
        uint arm7Off = R32(rom, 0x30), arm7Entry = R32(rom, 0x34), arm7Ram = R32(rom, 0x38), arm7Size = R32(rom, 0x3C);
        if (arm9Off + arm9Size > rom.Length || arm7Off + arm7Size > rom.Length || arm9Size > 0x3BFE00 || arm7Size > 0x3BFE00)
            throw new InvalidDataException("This game's header points outside the file. It may be damaged or not a DS game.");

        BootDsi();
        Cp15.Set(0x0005707D, 0x0300000A, 0x00000020);
        WramCnt = 3;

        // What the DS's boot code leaves in main memory.
        for (int i = 0; i < 0x170; i++) MainRam[0x3FFE00 + i] = rom[i];
        W32(MainRam, 0x3FF800, ChipId); W32(MainRam, 0x3FF804, ChipId);
        W16(MainRam, 0x3FF808, R16(rom, 0x15E)); W16(MainRam, 0x3FF80A, R16(rom, 0x6C));
        W16(MainRam, 0x3FF850, 0x5835);
        W32(MainRam, 0x3FFC00, ChipId); W32(MainRam, 0x3FFC04, ChipId);
        W16(MainRam, 0x3FFC10, 0x5835); W16(MainRam, 0x3FFC30, 0xFFFF); W16(MainRam, 0x3FFC40, 1);
        // A DSi has more memory in its own mode, so what a DS finds at 0x027FFC80 is somewhere else there.
        if (!DsiBoot) Array.Copy(Firmware, 0x3FE00, MainRam, 0x3FFC80, 0x70);

        for (uint i = 0; i < arm9Size; i++) Arm9.Bus.Write8(arm9Ram + i, rom[arm9Off + i]);
        for (uint i = 0; i < arm7Size; i++) Arm7.Bus.Write8(arm7Ram + i, rom[arm7Off + i]);

        InstallDriver(arm9Ram, arm9Size);
        if (Argv != null)
        {
            // Like the homebrew menus: the name goes right behind the game's code, and 0x02FFFE70 says where it is.
            uint at = (arm9Ram + arm9Size + 3) & ~3u;
            var name = System.Text.Encoding.ASCII.GetBytes(Argv + "\0");
            for (int i = 0; i < name.Length; i++) Arm9.Bus.Write8(at + (uint)i, name[i]);
            foreach (int place in new[] { 0x3FFE70, 0xFFFE70 })
            {
                if (place + 16 > MainRam.Length) continue;
                W32(MainRam, place, 0x5F617267); W32(MainRam, place + 4, at); W32(MainRam, place + 8, (uint)name.Length); W32(MainRam, place + 12, 1);
            }
        }

        Arm9.SetCpsr(ArmCpu.ModeSvc | 0xC0); Arm9.R[13] = 0x03003FC0;
        Arm9.SetCpsr(ArmCpu.ModeIrq | 0xC0); Arm9.R[13] = 0x03003F80;
        Arm9.SetCpsr(ArmCpu.ModeSys | 0xC0); Arm9.R[13] = 0x03002F7C;
        Arm9.SetCpsr(ArmCpu.ModeSys);
        Arm9.R[12] = Arm9.R[14] = arm9Entry;
        Arm9.Jump(arm9Entry);

        Arm7.SetCpsr(ArmCpu.ModeSvc | 0xC0); Arm7.R[13] = 0x0380FFC0;
        Arm7.SetCpsr(ArmCpu.ModeIrq | 0xC0); Arm7.R[13] = 0x0380FF80;
        Arm7.SetCpsr(ArmCpu.ModeSys | 0xC0); Arm7.R[13] = 0x0380FD80;
        Arm7.SetCpsr(ArmCpu.ModeSys);
        Arm7.R[12] = Arm7.R[14] = arm7Entry;
        Arm7.Jump(arm7Entry);

        S9.PostFlg = 1; S7.PostFlg = 1;
        PowCnt1 = 0x820F;
        _soundBias = 0x200;
        RomCtrl = 0x00586000;
        Line = 0;
        if (DsiBoot) { _codecTwl = !DsiChipReady; _sndEx = (ushort)(DsiChipReady ? 0x800F : 0x8000); _codecBank = 3; }
        if (!MessyBoot) return;
        Cp15.Set(0x0005707D, 0x027C000A, 0x00000020);
        Arm9.SetCpsr(ArmCpu.ModeSvc | 0xC0); Arm9.R[13] = 0x027C3FC0;
        Arm9.SetCpsr(ArmCpu.ModeIrq | 0xC0); Arm9.R[13] = 0x027C3F80;
        Arm9.SetCpsr(ArmCpu.ModeSys); Arm9.R[13] = 0x027C2F7C;
        PowCnt1 = 1;
        PowCnt2 = 0;
        ExMemCnt = 0xE880; // the card slot belongs to the ARM7
        _soundBias = 0;
        _pmRegs[0] = 0x0E;
        for (int i = 0x3FE000; i < 0x3FE400; i++) MainRam[i] = 0xA5;
        Array.Fill(Dtcm, (byte)0xA5);
    }

    /// <summary>NitroBlocks' tiny BIOS: exception vectors and the interrupt dispatcher. BIOS calls are done in C# (see <see cref="Swi"/>).</summary>
    void BuildBios()
    {
        byte[] Make(bool arm9, out uint crash)
        {
            uint baseAddr = arm9 ? 0xFFFF0000 : 0;
            var a = new ArmAsm(baseAddr);
            var crashL = new Label("crash");
            var irq = new Label("irq");
            a.B(crashL);                    // 00 reset
            a.B(crashL);                    // 04 undefined instruction
            a.B(crashL);                    // 08 SWI (handled in C#)
            a.B(crashL);                    // 0C prefetch abort
            a.B(crashL);                    // 10 data abort
            a.B(crashL);                    // 14 reserved
            a.B(irq);                       // 18 IRQ
            a.B(crashL);                    // 1C FIQ
            a.Mark(irq);
            a.Push(0, 1, 2, 3, 12, ArmAsm.LR);
            if (arm9)
            {
                a.Mrc(15, 0, 0, 9, 1, 0);   // DTCM setting
                a.Mov(0, Op2.R(0, Shift.LSR, 12));
                a.Mov(0, Op2.R(0, Shift.LSL, 12));
                a.Add(0, 0, 0x4000);
            }
            else a.Mov(0, 0x04000000);
            a.Add(ArmAsm.LR, ArmAsm.PC, 0);
            a.Ldr(ArmAsm.PC, 0, -4);        // the game's handler address, just below DTCM end / 0x04000000
            a.Pop(0, 1, 2, 3, 12, ArmAsm.LR);
            a.Sub(ArmAsm.PC, ArmAsm.LR, 4, s: true);
            a.Mark(crashL);
            var self = a.Here("loop");
            a.B(self);
            crash = a.AddressOf(self);
            return a.ToArray();
        }
        var b9 = Make(true, out CrashLoop9);
        var b7 = Make(false, out CrashLoop7);
        b9.CopyTo(Bios9, 0);
        b7.CopyTo(Bios7, 0);
    }

    public bool Crashed(out string who)
    {
        who = Arm9.Pc == CrashLoop9 ? "ARM9" : Arm7.Pc == CrashLoop7 ? "ARM7" : "";
        return who.Length > 0;
    }

    // ================================================================ BIOS calls

    uint IntrFlagsAddress(CpuState s) => s.IsArm9 ? Cp15.DtcmBase + 0x3FF8 : 0x0380FFF8;

    bool Swi(CpuState s, ArmCpu c, int n)
    {
        var bus = c.Bus;
        switch (n)
        {
            case 0x00: return true;
            case 0x03: c.Cycles += (long)c.R[0] * (s.IsArm9 ? 4 : 4); return true;
            case 0x04: IntrWait(s, c, c.R[0] != 0, c.R[1]); return true;
            case 0x05: IntrWait(s, c, true, 1); return true;
            case 0x06: Halt(s); return true;
            case 0x07: if (!s.IsArm9) Halt(s); return true;
            case 0x08: if (!s.IsArm9) _soundBias = (ushort)(c.R[0] != 0 ? 0x200 : 0); return true;
            case 0x09:
            {
                int num = (int)c.R[0], den = (int)c.R[1];
                int q, r;
                if (den == 0) { q = num < 0 ? -1 : 1; r = num; }
                else if (num == int.MinValue && den == -1) { q = int.MinValue; r = 0; }
                else { q = num / den; r = num % den; }
                c.R[0] = (uint)q; c.R[1] = (uint)r; c.R[3] = (uint)Math.Abs((long)q);
                c.Cycles += 20;
                return true;
            }
            case 0x0B: CpuSet(c, false); return true;
            case 0x0C: CpuSet(c, true); return true;
            case 0x0D:
            {
                uint v = c.R[0];
                uint r = (uint)Math.Sqrt(v);
                while ((ulong)r * r > v) r--;
                while ((ulong)(r + 1) * (r + 1) <= v) r++;
                c.R[0] = r;
                return true;
            }
            case 0x0E:
            {
                uint crc = c.R[0] & 0xFFFF, addr = c.R[1], len = c.R[2];
                for (uint i = 0; i < len; i++)
                {
                    crc ^= bus.Read8(addr + i);
                    for (int j = 0; j < 8; j++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
                }
                c.R[0] = crc;
                c.Cycles += len * 2;
                return true;
            }
            case 0x0F: c.R[0] = 0; return true;
            case 0x10: BitUnPack(c); return true;
            case 0x11: Decompress(c, Lz77, false); return true;
            case 0x12: Decompress(c, Lz77, true); return true;
            case 0x13: Decompress(c, Huffman, false); return true;
            case 0x14: Decompress(c, RunLength, false); return true;
            case 0x15: Decompress(c, RunLength, true); return true;
            case 0x16: case 0x17: Decompress(c, d => Diff(d, false), n == 0x17); return true;
            case 0x18: Decompress(c, d => Diff(d, true), true); return true;
            case 0x1A: c.R[0] = (uint)(int)Math.Round(Math.Sin((c.R[0] & 0x3F) * Math.PI / 128) * 0x8000) & 0xFFFF; return true;
            case 0x1B: c.R[0] = (uint)Math.Round((Math.Pow(2, Math.Min(c.R[0], 767u) / 768.0) - 1) * 0x10000) & 0xFFFF; return true;
            case 0x1C:
            {
                uint i = Math.Min(c.R[0], 723u);
                double db = (i - 723.0) / 10.0;
                c.R[0] = (uint)Math.Round(127 * Math.Pow(10, db / 20));
                return true;
            }
            case 0x1F: s.PostFlg = (byte)(c.R[0] & 1); return true;
            default: return true;
        }
    }

    void IntrWait(CpuState s, ArmCpu c, bool discard, uint mask)
    {
        uint at = IntrFlagsAddress(s);
        // The DSi's own BIOS has a bug: on the ARM7 this call only looks at the DSi's extra interrupts, so waiting
        // for the screen never ends.
        if (DsiBoot && !s.IsArm9) { at = 0x0380FFC0; mask = 0; }
        var bus = c.Bus;
        if (!s.Waiting && discard) bus.Write32(at, bus.Read32(at) & ~mask);
        uint flags = bus.Read32(at);
        if ((flags & mask) != 0)
        {
            bus.Write32(at, flags & ~mask);
            s.Waiting = false;
            return;
        }
        // Not yet: sleep, and run this BIOS call again after the next interrupt has been handled.
        s.Waiting = true;
        s.IME = 1;
        UpdateIrq(s);
        c.RepeatInstruction();
        Halt(s);
    }

    void CpuSet(ArmCpu c, bool fast)
    {
        var bus = c.Bus;
        uint src = c.R[0], dst = c.R[1], ctl = c.R[2];
        uint count = ctl & 0x1FFFFF;
        bool fill = (ctl & (1 << 24)) != 0;
        bool words = fast || (ctl & (1 << 26)) != 0;
        if (fast) count = (count + 7) & ~7u;
        if (words)
        {
            uint v = bus.Read32(src & ~3u);
            for (uint i = 0; i < count; i++)
            {
                if (!fill) v = bus.Read32((src + i * 4) & ~3u);
                bus.Write32((dst + i * 4) & ~3u, v);
            }
        }
        else
        {
            ushort v = bus.Read16(src & ~1u);
            for (uint i = 0; i < count; i++)
            {
                if (!fill) v = bus.Read16((src + i * 2) & ~1u);
                bus.Write16((dst + i * 2) & ~1u, v);
            }
        }
        c.Cycles += count * 2;
    }

    void BitUnPack(ArmCpu c)
    {
        var bus = c.Bus;
        uint src = c.R[0], dst = c.R[1], info = c.R[2];
        int len = bus.Read16(info), sw = bus.Read8(info + 2), dw = bus.Read8(info + 3);
        uint offsetWord = bus.Read32(info + 4);
        uint offset = offsetWord & 0x7FFFFFFF;
        bool zeroToo = (offsetWord & 0x80000000) != 0;
        uint outWord = 0;
        int outBits = 0;
        for (int i = 0; i < len; i++)
        {
            byte b = bus.Read8(src + (uint)i);
            for (int bit = 0; bit < 8; bit += sw)
            {
                uint v = (uint)((b >> bit) & ((1 << sw) - 1));
                if (v != 0 || zeroToo) v += offset;
                outWord |= (v & (dw == 32 ? 0xFFFFFFFF : (1u << dw) - 1)) << outBits;
                outBits += dw;
                if (outBits >= 32) { bus.Write32(dst, outWord); dst += 4; outWord = 0; outBits = 0; }
            }
        }
    }

    void Decompress(ArmCpu c, Func<Func<uint, byte>, byte[]> unpack, bool halfwords)
    {
        var bus = c.Bus;
        uint src = c.R[0], dst = c.R[1];
        byte Rd(uint i) => bus.Read8(src + i);
        var data = unpack(Rd);
        if (halfwords)
        {
            for (int i = 0; i + 1 < data.Length; i += 2) bus.Write16(dst + (uint)i, (ushort)(data[i] | (data[i + 1] << 8)));
            if ((data.Length & 1) != 0) bus.Write16(dst + (uint)data.Length - 1, data[^1]);
        }
        else for (int i = 0; i < data.Length; i++) bus.Write8(dst + (uint)i, data[i]);
        c.Cycles += data.Length;
    }

    static int Size(Func<uint, byte> r) => r(1) | (r(2) << 8) | (r(3) << 16);

    static byte[] Lz77(Func<uint, byte> r)
    {
        int size = Size(r);
        var o = new byte[size];
        uint p = 4;
        int n = 0;
        bool lz11 = r(0) == 0x11;
        while (n < size)
        {
            byte flags = r(p++);
            for (int bit = 7; bit >= 0 && n < size; bit--)
            {
                if ((flags & (1 << bit)) == 0) { o[n++] = r(p++); continue; }
                int len, disp;
                if (!lz11)
                {
                    int b1 = r(p++), b2 = r(p++);
                    len = (b1 >> 4) + 3;
                    disp = (((b1 & 15) << 8) | b2) + 1;
                }
                else
                {
                    int b1 = r(p++);
                    int ind = b1 >> 4;
                    if (ind == 0) { int b2 = r(p++), b3 = r(p++); len = (((b1 & 15) << 4) | (b2 >> 4)) + 0x11; disp = (((b2 & 15) << 8) | b3) + 1; }
                    else if (ind == 1) { int b2 = r(p++), b3 = r(p++), b4 = r(p++); len = (((b1 & 15) << 12) | (b2 << 4) | (b3 >> 4)) + 0x111; disp = (((b3 & 15) << 8) | b4) + 1; }
                    else { int b2 = r(p++); len = ind + 1; disp = (((b1 & 15) << 8) | b2) + 1; }
                }
                for (int k = 0; k < len && n < size; k++) { o[n] = n - disp >= 0 ? o[n - disp] : (byte)0; n++; }
            }
        }
        return o;
    }

    static byte[] RunLength(Func<uint, byte> r)
    {
        int size = Size(r);
        var o = new byte[size];
        uint p = 4;
        int n = 0;
        while (n < size)
        {
            byte f = r(p++);
            if ((f & 0x80) != 0) { int len = (f & 0x7F) + 3; byte v = r(p++); for (int k = 0; k < len && n < size; k++) o[n++] = v; }
            else { int len = (f & 0x7F) + 1; for (int k = 0; k < len && n < size; k++) o[n++] = r(p++); }
        }
        return o;
    }

    static byte[] Huffman(Func<uint, byte> r)
    {
        int size = Size(r);
        int bits = r(0) & 15;
        var o = new byte[size];
        uint treeSize = (uint)(r(4) + 1) * 2;
        uint tree = 5, data = 4 + treeSize;
        int n = 0;
        uint outWord = 0;
        int outBits = 0;
        uint node = tree;
        int nodeVal = r(tree);
        _ = nodeVal;
        uint cur = tree;
        int curByte = r(cur);
        while (n < size)
        {
            uint word = (uint)(r(data) | (r(data + 1) << 8) | (r(data + 2) << 16) | (r(data + 3) << 24));
            data += 4;
            for (int i = 31; i >= 0 && n < size; i--)
            {
                int bit = (int)((word >> i) & 1);
                int offset = curByte & 0x3F;
                uint childBase = (cur & ~1u) + (uint)(offset * 2) + 2;
                uint child = childBase + (uint)bit;
                bool leaf = (curByte & (bit == 0 ? 0x80 : 0x40)) != 0;
                if (leaf)
                {
                    outWord |= (uint)r(child) << outBits;
                    outBits += bits;
                    if (outBits == 8 || (bits == 8 && outBits == 8))
                    {
                        o[n++] = (byte)outWord;
                        outWord = 0; outBits = 0;
                    }
                    cur = tree;
                    curByte = r(cur);
                }
                else
                {
                    cur = child;
                    curByte = r(cur);
                }
            }
        }
        _ = node;
        return o;
    }

    static byte[] Diff(Func<uint, byte> r, bool sixteen)
    {
        int size = Size(r);
        var o = new byte[size];
        if (!sixteen)
        {
            byte acc = 0;
            for (int i = 0; i < size; i++) { acc += r(4 + (uint)i); o[i] = acc; }
        }
        else
        {
            ushort acc = 0;
            for (int i = 0; i + 1 < size; i += 2)
            {
                acc += (ushort)(r(4 + (uint)i) | (r(5 + (uint)i) << 8));
                o[i] = (byte)acc; o[i + 1] = (byte)(acc >> 8);
            }
        }
        return o;
    }
}
