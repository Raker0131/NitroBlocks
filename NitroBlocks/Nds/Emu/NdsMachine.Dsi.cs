using System.Text;

namespace NitroBlocks.Nds.Emu;

/// <summary>What only a DSi has, when a game was started the DSi's way: more memory, its card slot, and the chips on its inner serial bus.</summary>
public sealed partial class NdsMachine
{
    /// <summary>Starts the game like an SD card menu on a DSi does: 16 MB of memory, and the DSi's own hardware is there.</summary>
    public bool DsiMode;
    /// <summary>The card in the slot (on a DSi), or in the flashcard (on a DS).</summary>
    public MemoryCard? Card;
    /// <summary>For tests: a DSi where a game isn't allowed to use the extra hardware.</summary>
    public bool DsiLocked;
    uint _ramMask = 0x3FFFFF;

    /// <summary>Games that use the DSi's bigger memory have this in an unused corner of their file.</summary>
    public const int DsiMarkAt = 0x3F00;
    public static readonly byte[] DsiMark = Encoding.ASCII.GetBytes("NBDSi");
    public static bool WantsDsi(byte[] rom) => rom.Length > DsiMarkAt + 8 && rom.AsSpan(DsiMarkAt, DsiMark.Length).SequenceEqual(DsiMark);

    void BootDsi()
    {
        if (DsiMode)
        {
            DsiBoot = true;
            MainRam = new byte[0x1000000];
            _ramMask = 0xFFFFFF;
        }
        _sd = new SdSlot(this);
    }

    // ================================================================ the DSi's settings: which extras are switched on

    ushort _clk9 = 0x187;

    ushort Dsi9Read(uint off)
    {
        if (!DsiMode) return 0;
        return off switch
        {
            0x4000 => 1, 0x4004 => _clk9, 0x4008 => 0xF00F, 0x400A => (ushort)(DsiLocked ? 0 : 0x8307), 0x4010 => 1,
            _ => 0,
        };
    }

    void Dsi9Write(uint off, ushort v)
    {
        if (!DsiMode || DsiLocked) return;
        if (off == 0x4004) _clk9 = v;
    }

    ushort Dsi7Read(uint off)
    {
        if (off == 0x4700) return _sndEx;
        if (!DsiMode) return 0;
        switch (off)
        {
            case 0x4000: return 0x0101;
            case 0x4004: return 0x187;
            case 0x4008: return 0xFB06;
            case 0x400A: return (ushort)(DsiLocked ? 0 : 0x93FF);
            case 0x4500: return (ushort)(_i2cData | _i2cCnt << 8);
            case >= 0x4800 and < 0x4A00: return DsiLocked ? (ushort)0 : _sd!.Read(off - 0x4800);
            default: return 0;
        }
    }

    void Dsi7Write(uint off, ushort v)
    {
        if (off == 0x4700) { if (DsiBoot) _sndEx = (ushort)(v & 0xE00F); return; }
        if (!DsiMode || DsiLocked) return;
        if (off is >= 0x4800 and < 0x4A00) _sd!.Write(off - 0x4800, v);
    }

    bool Dsi7Write8(uint off, byte v)
    {
        if (!DsiMode || DsiLocked) return true;
        if (off == 0x4500) _i2cData = v; else I2cControl(v);
        return true;
    }

    // ================================================================ the inner serial bus

    byte _i2cData, _i2cCnt, _powerReg;
    int _i2cDevice = -1, _i2cStep;
    bool _i2cReading;
    readonly byte[] _powerRegs = new byte[256];
    /// <summary>The battery from 0 to 15, and if the charger is plugged in.</summary>
    public int Battery = 12;
    public bool Charging;
    /// <summary>The volume buttons, 0 to 31.</summary>
    public int VolumeButtons = 20;
    void I2cControl(byte v)
    {
        bool ack = true;
        if ((v & 0x80) == 0) { _i2cCnt = (byte)(v & 0x7F); return; }
        if ((v & 2) != 0)
        {
            _i2cDevice = _i2cData & 0xFE;
            _i2cReading = (_i2cData & 1) != 0;
            _i2cStep = 0;
            ack = _i2cDevice == 0x4A;
        }
        else if ((v & 0x20) != 0) _i2cData = _i2cDevice == 0x4A ? PowerRead() : (byte)0xFF;
        else if (_i2cReading) ack = false;
        else if (_i2cDevice == 0x4A) { if (_i2cStep++ == 0) _powerReg = _i2cData; else _powerRegs[_powerReg++] = _i2cData; }
        else ack = false;
        if ((v & 1) != 0) _i2cDevice = -1;
        _i2cCnt = (byte)((v & 0x6F) | (ack ? 0x10 : 0));
    }

    byte PowerRead()
    {
        byte r = _powerReg switch { 0x00 => 0x35, 0x20 => (byte)((Battery & 15) | (Charging ? 0x80 : 0)), 0x40 => (byte)VolumeButtons, _ => _powerRegs[_powerReg] };
        _powerReg++;
        return r;
    }

    // ================================================================ the memory card slot

    SdSlot? _sd;

    /// <summary>The SD controller, and a card that only answers when it's woken up in the right order.</summary>
    sealed class SdSlot
    {
        readonly NdsMachine _m;
        public SdSlot(NdsMachine m) => _m = m;
        ushort _cmd, _stat0 = 0x0080, _stat1 = 0x2080, _mask0 = 0x031D, _mask1 = 0x837F, _clock = 0x20, _option = 0x40EE, _stop, _count = 1, _length = 512;
        ushort _irq32, _length32, _count32, _ctl = 0x1012, _port, _high, _low;
        uint _arg;
        readonly ushort[] _answer = new ushort[8];
        readonly byte[] _buf = new byte[512];
        bool _app, _ready, _selected, _reading, _writing, _fast;
        int _asked, _left, _at, _busy;
        long _block;

        public ushort Read(uint reg)
        {
            switch (reg)
            {
                case 0x00: return _cmd;
                case 0x02: return _port;
                case 0x04: return (ushort)_arg;
                case 0x06: return (ushort)(_arg >> 16);
                case 0x08: return _stop;
                case 0x0A: return _count;
                case >= 0x0C and < 0x1C: return _answer[(reg - 0x0C) / 2];
                case 0x1C: return (ushort)(_stat0 | (_m.Card != null ? 0x20 : 0));
                case 0x1E: if (_busy > 0 && --_busy == 0) _stat1 &= 0xBFFF; return _stat1;
                case 0x20: return _mask0;
                case 0x22: return _mask1;
                case 0x24: return _clock;
                case 0x26: return _length;
                case 0x28: return _option;
                case 0xD8: return _ctl;
                case 0x100: return (ushort)((_irq32 & 0xFCFF) | (_reading && _left > 0 && _at == 0 ? 0x100 : 0) | (_writing && _left > 0 && _at == 0 ? 0 : 0x200));
                case 0x104: return _length32;
                case 0x108: return _count32;
                case 0x10C: { uint v = Take(); _high = (ushort)(v >> 16); return (ushort)v; }
                case 0x10E: return _high;
                default: return 0;
            }
        }

        public void Write(uint reg, ushort v)
        {
            switch (reg)
            {
                case 0x00: _cmd = v; Command(); return;
                case 0x02: _port = v; return;
                case 0x04: _arg = (_arg & 0xFFFF0000) | v; return;
                case 0x06: _arg = (_arg & 0xFFFF) | ((uint)v << 16); return;
                case 0x08: _stop = v; return;
                case 0x0A: _count = v; return;
                case 0x1C: _stat0 &= (ushort)(v | 0x80); return;
                case 0x1E: _stat1 &= (ushort)(v | 0x6080); return;
                case 0x20: _mask0 = v; return;
                case 0x22: _mask1 = v; return;
                case 0x24: _clock = v; return;
                case 0x26: _length = v; return;
                case 0x28: _option = v; return;
                case 0xD8: _ctl = v; return;
                case 0x100: _irq32 = v; return;
                case 0x104: _length32 = v; return;
                case 0x108: _count32 = v; return;
                case 0x10C: _low = v; return;
                case 0x10E: Give((uint)(_low | (v << 16))); return;
            }
        }

        uint Take()
        {
            if (!_reading || _left <= 0) return 0;
            uint v = R32(_buf, _at);
            _at += 4;
            if (_at == 512) { _at = 0; _left--; _block++; if (_left > 0) Load(); else Done(); }
            return v;
        }

        void Give(uint v)
        {
            if (!_writing || _left <= 0) return;
            W32(_buf, _at, v);
            _at += 4;
            if (_at < 512) return;
            _at = 0;
            if (!_m.Card!.Write(_block, _buf)) { Failed(); return; }
            _left--; _block++;
            if (_left == 0) Done();
        }

        void Load() { if (!_m.Card!.Read(_block, _buf)) Failed(); }
        void Failed() { _reading = _writing = false; _left = 0; _stat1 = (ushort)((_stat1 | 2) & 0xBFFF); _busy = 0; }
        void Done() { _reading = _writing = false; _stat0 |= 4; _busy = 3; }
        void Reply(uint r) { _answer[0] = (ushort)r; _answer[1] = (ushort)(r >> 16); _stat0 |= 1; }

        void Command()
        {
            int c = _cmd & 63;
            bool app = _app;
            _app = false;
            _busy = 3;
            _stat1 |= 0x4000;
            // The clock has to be on, and slow until the card has told its address.
            if (_m.Card is not { } card || (_clock & 0x100) == 0 || (!_fast && (_clock & 0xFF) < 0x20)) { _stat1 |= 0x40; return; }
            switch (c)
            {
                case 0: _ready = _selected = _fast = false; _asked = 0; return;
                case 8: if (card.Big) Reply(_arg); else _stat1 |= 0x40; return;
                case 55: _app = true; Reply(0x120); return;
                case 41 when app:
                    if (++_asked > 4) _ready = true;
                    Reply((_ready ? 0x80000000 : 0) | 0x00FF8000 | (_ready && card.Big && (_arg & 0x40000000) != 0 ? 0x40000000u : 0));
                    return;
                case 2 when _ready: Reply(0x12345678); return;
                case 3 when _ready: _fast = true; Reply(0xB37A0500); return;
                case 9 when _arg >> 16 == 0xB37A: Reply(0); return;
                case 7: _selected = _arg >> 16 == 0xB37A; Reply(0x700); return;
                case 6 or 42 when app && _selected: Reply(0x920); return;
                case 13 or 16 when _selected: Reply(0x900); return;
                case 18 or 25 when _selected:
                    Reply(0x900);
                    if ((_stop & 0x100) == 0 || _count == 0 || _count != _count32 || _length32 != 512 || (_irq32 & 2) == 0 || (_ctl & 2) == 0) { Failed(); return; }
                    if (!card.Big && _arg % 512 != 0) { Failed(); return; }
                    _block = card.Big ? _arg : _arg / 512;
                    _left = _count; _at = 0; _busy = 0;
                    _reading = c == 18; _writing = c == 25;
                    if (_reading) Load();
                    return;
                default: _stat1 |= 0x40; return;
            }
        }
    }

    // ================================================================ a driver for the card, like a flashcard's menu puts into games

    const uint DriverPort = 0x00FFF200;
    readonly uint[] _driver = new uint[4];
    /// <summary>The game had room for a driver and got one.</summary>
    public bool DriverInstalled { get; private set; }

    void InstallDriver(uint ram, uint size)
    {
        if (Card == null || DsiMode) return;
        int from = (int)(ram & _ramMask);
        for (int i = from; i + 0x200 < from + size; i += 4)
        {
            if (R32(MainRam, i) != 0xBF8DA5ED || MainRam[i + 4] != ' ' || MainRam[i + 5] != 'C' || MainRam[i + 11] != 0) continue;
            uint own = 0x02000000 + (uint)i;
            if (MainRam[i + 0x0F] < 9 || R32(MainRam, i + 0x40) != own) return; // no room, or it doesn't say where it is
            var a = new ArmAsm(own + 0x80);
            uint yes = a.Address;
            a.Mov(0, 1);
            a.Ret();
            uint Job(uint op)
            {
                uint at = a.Address;
                a.Push(4, ArmAsm.LR);
                // Real ones need quite some room on the stack.
                a.Sub(ArmAsm.SP, ArmAsm.SP, 0x600);
                a.Str(0, ArmAsm.SP, 0);
                a.LoadConst(3, 0x04000000 | DriverPort);
                a.Str(0, 3, 0); a.Str(1, 3, 4); a.Str(2, 3, 8);
                a.LoadConst(4, op); a.Str(4, 3, 12);
                a.Ldr(0, 3, 12);
                a.Add(ArmAsm.SP, ArmAsm.SP, 0x600);
                a.Mvn(1, 0); a.Mvn(2, 0); a.Mvn(3, 0);
                a.Pop(4, ArmAsm.PC);
                a.Pool();
                return at;
            }
            uint read = Job(1), write = Job(2);
            Encoding.ASCII.GetBytes("NitroBlocks test card\0").CopyTo(MainRam, i + 0x10);
            W32(MainRam, i + 0x60, 0x5242494E); W32(MainRam, i + 0x64, 0x23);
            uint[] f = { yes, yes, read, write, yes, yes };
            for (int k = 0; k < 6; k++) W32(MainRam, i + 0x68 + k * 4, f[k]);
            a.ToArray().CopyTo(MainRam, i + 0x80);
            DriverInstalled = true;
            return;
        }
    }

    void DriverWrite(uint off, uint v)
    {
        _driver[(off - DriverPort) / 4] = v;
        if (off - DriverPort != 12) return;
        bool ok = false;
        int n = (int)_driver[1];
        // The slot has to belong to the ARM9.
        if (Card != null && (ExMemCnt & 0x800) == 0 && n is > 0 and <= 256)
        {
            var b = new byte[n * 512];
            if (v == 1) { ok = Card.Read(_driver[0], b); if (ok) for (int i = 0; i < b.Length; i++) _raw9.Write8(_driver[2] + (uint)i, b[i]); }
            if (v == 2) { for (int i = 0; i < b.Length; i++) b[i] = _raw9.Read8(_driver[2] + (uint)i); ok = Card.Write(_driver[0], b); }
        }
        _driver[3] = ok ? 1u : 0;
    }
}
