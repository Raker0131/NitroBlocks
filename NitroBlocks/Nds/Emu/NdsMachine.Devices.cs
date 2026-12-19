using System.Text;

namespace NitroBlocks.Nds.Emu;

public sealed partial class NdsMachine
{
    // ================================================================ game card

    public uint RomCtrl;
    public readonly byte[] CardCmd = new byte[8];
    public ushort AuxSpiCnt, AuxSpiData;
    public const uint ChipId = 0x00001FC2;
    uint _cardAddr;
    int _cardLeft;
    bool _cardReady;
    byte _cardCommand;
    CpuState _cardOwner = null!;

    void RomCtrlWrite(uint v, CpuState s)
    {
        bool start = (v & 0x80000000) != 0 && (RomCtrl & 0x80000000) == 0;
        RomCtrl = (RomCtrl & 0x00800000) | (v & 0xFF7FFFFF);
        if (!start) return;
        _cardOwner = s;
        int bs = (int)((RomCtrl >> 24) & 7);
        _cardLeft = bs == 0 ? 0 : bs == 7 ? 4 : 0x100 << bs;
        _cardCommand = CardCmd[0];
        _cardAddr = (uint)((CardCmd[1] << 24) | (CardCmd[2] << 16) | (CardCmd[3] << 8) | CardCmd[4]);
        if (_cardCommand == 0xB7 && _cardAddr < 0x8000) _cardAddr = 0x8000 + (_cardAddr & 0x1FF);
        if (_cardLeft == 0) { CardDone(); return; }
        _cardReady = true;
        RomCtrl |= 0x00800000;
        RunCardDmas(s);
    }

    uint CardRead()
    {
        if (!_cardReady) return 0xFFFFFFFF;
        uint v;
        switch (_cardCommand)
        {
            case 0xB7:
            case 0x00:
            {
                uint a = _cardCommand == 0x00 ? _cardAddr & 0xFFF : _cardAddr;
                v = a + 3 < Rom.Length ? R32(Rom, (int)a) : 0xFFFFFFFF;
                if (_cardCommand == 0xB7) _cardAddr = (_cardAddr & ~0xFFFu) | ((_cardAddr + 4) & 0xFFF); // reads stay in a 4 KB page
                else _cardAddr += 4;
                break;
            }
            case 0xB8: case 0x90: case 0x1C: v = ChipId; break;
            default: v = 0xFFFFFFFF; break;
        }
        _cardLeft -= 4;
        if (_cardLeft <= 0) CardDone();
        return v;
    }

    void CardDone()
    {
        _cardReady = false;
        RomCtrl &= 0x7F7FFFFF;
        if ((AuxSpiCnt & 0x4000) != 0) Raise(_cardOwner ?? S9, IrqCard);
    }

    void RunCardDmas(CpuState s)
    {
        int timing = s.IsArm9 ? 5 : 2;
        for (int guard = 0; guard < 0x10000 && _cardReady; guard++)
        {
            var d = s.Dmas.FirstOrDefault(x => x.On && DmaTiming(s, x) == timing);
            if (d == null) return;
            RunDma(s, d);
        }
    }

    // ---------------------------------------------------------------- save memory (flash, 512 KB)

    public byte[] Save = NewSave();
    public bool SaveDirty;
    static byte[] NewSave() { var b = new byte[0x80000]; Array.Fill(b, (byte)0xFF); return b; }
    int _saveStep;
    byte _saveCmd;
    uint _saveAddr;
    bool _saveWriteEnable;

    void AuxSpiWrite(byte v)
    {
        if ((AuxSpiCnt & 0x2000) == 0) { AuxSpiData = 0; return; }
        byte outB = 0xFF;
        if (_saveStep == 0)
        {
            _saveCmd = v;
            _saveAddr = 0;
            switch (v)
            {
                case 0x06: _saveWriteEnable = true; break;
                case 0x04: _saveWriteEnable = false; break;
            }
            _saveStep = 1;
        }
        else
        {
            switch (_saveCmd)
            {
                case 0x05: outB = (byte)(_saveWriteEnable ? 2 : 0); break;
                case 0x9F: outB = _saveStep switch { 1 => 0x20, 2 => 0x40, _ => 0x13 }; break;
                case 0x03: case 0x0B: case 0x02: case 0x0A: case 0xD8: case 0xDB:
                {
                    int addrBytes = 3;
                    if (_saveStep <= addrBytes) { _saveAddr = (_saveAddr << 8) | v; outB = 0; }
                    else if (_saveCmd == 0x0B && _saveStep == addrBytes + 1) outB = 0; // dummy byte
                    else if (_saveCmd is 0x03 or 0x0B) { outB = Save[_saveAddr % (uint)Save.Length]; _saveAddr++; }
                    else if (_saveCmd is 0x02 or 0x0A && _saveWriteEnable)
                    {
                        uint a = _saveAddr % (uint)Save.Length;
                        Save[a] = _saveCmd == 0x02 ? (byte)(Save[a] & v) : v;
                        _saveAddr++;
                        SaveDirty = true;
                    }
                    if ((_saveCmd is 0xD8 or 0xDB) && _saveStep == addrBytes && _saveWriteEnable)
                    {
                        int size = _saveCmd == 0xD8 ? 0x10000 : 0x100;
                        uint start = (_saveAddr % (uint)Save.Length) & ~(uint)(size - 1);
                        Array.Fill(Save, (byte)0xFF, (int)start, Math.Min(size, Save.Length - (int)start));
                        SaveDirty = true;
                    }
                    break;
                }
            }
            _saveStep++;
        }
        AuxSpiData = outB;
        if ((AuxSpiCnt & 0x40) == 0) { _saveStep = 0; if (_saveCmd is 0x02 or 0x0A or 0xD8 or 0xDB) _saveWriteEnable = false; }
    }

    // ================================================================ SPI: power, firmware, touch screen

    public ushort SpiCnt, SpiData;
    public byte[] Firmware = Array.Empty<byte>();
    int _spiStep;
    byte _spiCmd;
    uint _fwAddr;
    readonly byte[] _pmRegs = { 0x0D, 0x00, 0x01, 0x00, 0x03 };
    int _tscShift;

    void SpiRelease() { _spiStep = 0; }

    // ---- a DSi's sound and touch chip in its own mode: pages of registers, two or more bytes at a time
    bool _codecTwl;
    ushort _sndEx;
    int _codecBank, _codecReg;
    readonly Dictionary<(int, int), byte> _codec = new();
    /// <summary>Everything written to the DSi's chip while it was in its own mode: page, register, value.</summary>
    public readonly List<(int Bank, int Reg, byte Value)> CodecWrites = new();
    public bool CodecInDsiMode => _codecTwl;

    byte CodecWrite(byte v)
    {
        if (_spiStep == 0) { _spiCmd = v; _codecReg = v >> 1; return 0; }
        int reg = _codecReg++;
        if ((_spiCmd & 1) != 0) return _codec.GetValueOrDefault((_codecBank, reg));
        if (reg == (_codecBank == 0xFF ? 0x7F : 0)) { _codecBank = v; return 0; }
        CodecWrites.Add((_codecBank, reg, v));
        _codec[(_codecBank, reg)] = v;
        if (_codecBank == 0xFF && reg == 5 && v == 0) _codecTwl = false;
        return 0;
    }

    void SpiWrite(byte v)
    {
        if ((SpiCnt & 0x8000) == 0) return;
        int device = (SpiCnt >> 8) & 3;
        byte outB = 0;
        switch (device)
        {
            case 0: // power management
                if (_spiStep == 0) { _spiCmd = v; outB = 0; }
                else
                {
                    int reg = _spiCmd & 7;
                    if ((_spiCmd & 0x80) != 0) outB = reg < _pmRegs.Length ? _pmRegs[reg] : (byte)0;
                    else if (reg < _pmRegs.Length) _pmRegs[reg] = v;
                }
                break;
            case 1: // firmware flash
                if (_spiStep == 0) { _spiCmd = v; _fwAddr = 0; }
                else if (_spiCmd == 0x03 || _spiCmd == 0x0B)
                {
                    if (_spiStep <= 3) _fwAddr = (_fwAddr << 8) | v;
                    else if (_spiCmd == 0x0B && _spiStep == 4) { }
                    else { outB = Firmware.Length > 0 ? Firmware[_fwAddr % (uint)Firmware.Length] : (byte)0xFF; _fwAddr++; }
                }
                else if (_spiCmd == 0x05) outB = 0;
                else if (_spiCmd == 0x9F) outB = _spiStep switch { 1 => 0x20, 2 => 0x40, _ => 0x12 };
                break;
            case 2 when _codecTwl:
                outB = CodecWrite(v);
                break;
            case 2: // touch screen controller
                outB = (byte)(_tscShift >> 8);
                _tscShift = (_tscShift << 8) & 0xFFFF;
                if ((v & 0x80) != 0) _tscShift = TouchValue((v >> 4) & 7) << 3;
                break;
        }
        SpiData = outB;
        _spiStep++;
        if ((SpiCnt & 0x800) == 0) _spiStep = 0; // chip select released after this byte
        if ((SpiCnt & 0x4000) != 0) Raise(S7, IrqSpi);
    }

    // Touch calibration stored in the generated firmware: ADC (0x2A0,0x380) = pixel (32,32), ADC (0xD60,0xCA0) = pixel (224,160). About like a real one, but on purpose not what the game engine takes when it finds no settings.
    const int CalAdcX1 = 0x2A0, CalAdcY1 = 0x380, CalScrX1 = 32, CalScrY1 = 32, CalAdcX2 = 0xD60, CalAdcY2 = 0xCA0, CalScrX2 = 224, CalScrY2 = 160;

    /// <summary>What the microphone hears at a moment (in seconds since the start): -1 to 1.</summary>
    public Func<double, double>? Mic;
    /// <summary>The last picture in which the game listened to the microphone.</summary>
    public long MicUsed = -1000;
    public bool MicOn => (_pmRegs[2] & 1) != 0;

    int TouchValue(int channel)
    {
        switch (channel)
        {
            case 1: return TouchDown ? CalAdcY1 + (TouchY - CalScrY1) * (CalAdcY2 - CalAdcY1) / (CalScrY2 - CalScrY1) : 0xFFF;
            case 5: return TouchDown ? CalAdcX1 + (TouchX + ((FrameCount & 1) == 0 ? TouchShake : -TouchShake) - CalScrX1) * (CalAdcX2 - CalAdcX1) / (CalScrX2 - CalScrX1) : 0;
            case 3: return TouchDown ? 0x200 : 0;   // pressure Z1
            case 4: return TouchDown ? 0xC00 : 0xFFF; // pressure Z2
            case 6:                                 // the microphone, after the amplifier in the power chip
            {
                if (Mic == null || (_pmRegs[2] & 1) == 0) return 0x800;
                MicUsed = FrameCount;
                return Math.Clamp(0x800 + (int)(Mic(Time / BusClock) * 2047 * (0.125 * (1 << (_pmRegs[3] & 3)))), 0, 0xFFF);
            }
            case 0: case 7: return 0x340;           // temperature
            default: return 0x800;
        }
    }

    /// <summary>NitroBlocks' own firmware data: no Nintendo code, just settings that games read (name, language, touch calibration).</summary>
    public static byte[] MakeFirmware(string nickname = "NitroBlocks", int language = 1, int player = 0, bool oldRadio = false)
    {
        var fw = new byte[0x40000];
        Array.Fill(fw, (byte)0xFF);
        Array.Clear(fw, 0, 0x200);
        fw[0x1D] = 0xFF;                    // console type: DS
        W16(fw, 0x20, 0x3FE00 / 8);         // user settings offset
        W16(fw, 0x22, 0x0000);
        Encoding.ASCII.GetBytes("MAC").CopyTo(fw, 0x08);
        var u = new byte[0x100];
        W16(u, 0x00, 5);
        u[0x02] = 11;                       // favorite color: blue
        u[0x03] = 1; u[0x04] = 1;           // birthday
        var name = nickname.Length > 10 ? nickname[..10] : nickname;
        Encoding.Unicode.GetBytes(name).CopyTo(u, 0x06);
        W16(u, 0x1A, (ushort)name.Length);
        var msg = "Made with NitroBlocks";
        Encoding.Unicode.GetBytes(msg).CopyTo(u, 0x1C);
        W16(u, 0x50, (ushort)msg.Length);
        W16(u, 0x58, CalAdcX1); W16(u, 0x5A, CalAdcY1); u[0x5C] = CalScrX1; u[0x5D] = CalScrY1;
        W16(u, 0x5E, CalAdcX2); W16(u, 0x60, CalAdcY2); u[0x62] = CalScrX2; u[0x63] = CalScrY2;
        W16(u, 0x64, (ushort)((language & 7) | (3 << 4)));
        u[0x66] = (byte)(DateTime.Now.Year - 2000);
        W16(u, 0x68, 1);
        W16(u, 0x72, Crc16Bios(0xFFFF, u, 0, 0x70)); // 0x70 counts how often they were saved
        u.CopyTo(fw, 0x3FE00);
        u.CopyTo(fw, 0x3FF00);
        AddRadioSettings(fw, player, oldRadio);
        return fw;
    }

    public static ushort Crc16Bios(ushort crc, byte[] d, int start, int length)
    {
        uint c = crc;
        for (int i = start; i < start + length; i++)
        {
            c ^= d[i];
            for (int j = 0; j < 8; j++) c = (c & 1) != 0 ? (c >> 1) ^ 0xA001 : c >> 1;
        }
        return (ushort)c;
    }

    // ================================================================ real-time clock

    byte _rtcReg;
    int _rtcBits;
    byte _rtcCmd;
    bool _rtcHaveCmd;
    readonly List<byte> _rtcOut = new();
    int _rtcOutBit;
    int _rtcInByte, _rtcInBits;
    byte _rtcStatus1 = 0x02; // 24-hour mode
    byte _rtcDataBit;
    public TimeSpan ClockOffset = TimeSpan.Zero;

    ushort RtcRead() => (ushort)((_rtcReg & 0xF6) | _rtcDataBit);

    void RtcWrite(byte v)
    {
        bool csWas = (_rtcReg & 4) != 0, sckWas = (_rtcReg & 2) != 0;
        _rtcReg = v;
        bool cs = (v & 4) != 0, sck = (v & 2) != 0;
        if (!cs)
        {
            _rtcBits = 0; _rtcHaveCmd = false; _rtcOut.Clear(); _rtcOutBit = 0; _rtcInBits = 0;
            return;
        }
        if (!csWas) return;
        if (!sckWas && sck)
        {
            bool output = (v & 0x10) != 0;
            if (!_rtcHaveCmd)
            {
                // Command byte: most significant bit first.
                _rtcCmd = (byte)((_rtcCmd << 1) | (v & 1));
                if (++_rtcBits == 8)
                {
                    _rtcHaveCmd = true;
                    // Nintendo's command format is 0110 ccc r; some software sends it reversed.
                    byte cmd = _rtcCmd;
                    if ((cmd & 0xF0) != 0x60) cmd = Reverse(cmd);
                    _rtcCmd = cmd;
                    if ((cmd & 1) != 0) PrepareRtcRead((cmd >> 1) & 7);
                }
            }
            else if (output)
            {
                _rtcInByte |= (v & 1) << _rtcInBits;
                if (++_rtcInBits == 8)
                {
                    if (((_rtcCmd >> 1) & 7) == 0) _rtcStatus1 = (byte)((_rtcStatus1 & 0xF0) | (_rtcInByte & 0x0E));
                    _rtcInBits = 0; _rtcInByte = 0;
                }
            }
            else
            {
                int byteIdx = _rtcOutBit / 8;
                _rtcDataBit = (byte)(byteIdx < _rtcOut.Count ? (_rtcOut[byteIdx] >> (_rtcOutBit % 8)) & 1 : 0);
                _rtcOutBit++;
            }
        }
    }

    static byte Reverse(byte b)
    {
        byte r = 0;
        for (int i = 0; i < 8; i++) if ((b & (1 << i)) != 0) r |= (byte)(0x80 >> i);
        return r;
    }

    static byte Bcd(int v) => (byte)(((v / 10) << 4) | (v % 10));

    void PrepareRtcRead(int cmd)
    {
        _rtcOut.Clear();
        _rtcOutBit = 0;
        var now = Clock() + ClockOffset;
        bool h24 = (_rtcStatus1 & 2) != 0;
        byte Hour() { int h = now.Hour; if (!h24) h %= 12; return (byte)(Bcd(h) | (now.Hour >= 12 ? 0x40 : 0)); }
        switch (cmd)
        {
            case 0: _rtcOut.Add(_rtcStatus1); break;
            case 4: _rtcOut.Add(0); break;
            case 2:
                _rtcOut.AddRange(new[] { Bcd(now.Year % 100), Bcd(now.Month), Bcd(now.Day), (byte)now.DayOfWeek, Hour(), Bcd(now.Minute), Bcd(now.Second) });
                break;
            case 6: _rtcOut.AddRange(new[] { Hour(), Bcd(now.Minute), Bcd(now.Second) }); break;
            default: _rtcOut.Add(0); break;
        }
    }
}
