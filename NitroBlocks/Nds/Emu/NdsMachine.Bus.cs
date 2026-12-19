namespace NitroBlocks.Nds.Emu;

public sealed partial class NdsMachine
{
    // ================================================================ ARM9 memory map

    sealed class Bus9 : IArmBus
    {
        readonly NdsMachine m;
        public Bus9(NdsMachine machine) => m = machine;

        bool InItcm(uint a) => a < m.Cp15.ItcmSize && m.Cp15.ItcmOn;
        bool InDtcm(uint a) => (a & m.Cp15.DtcmMask) == m.Cp15.DtcmBase && m.Cp15.DtcmOn;

        int SharedOffset(uint a) => m.WramCnt switch
        {
            0 => (int)(a & 0x7FFF),
            1 => 0x4000 + (int)(a & 0x3FFF),
            2 => (int)(a & 0x3FFF),
            _ => -1,
        };

        public byte Read8(uint a)
        {
            if (InItcm(a)) return m.Itcm[a & 0x7FFF];
            if (InDtcm(a)) return m.Dtcm[a & 0x3FFF];
            switch (a >> 24)
            {
                case 2: return m.MainRam[a & m._ramMask];
                case 3: { int o = SharedOffset(a); return o < 0 ? (byte)0 : m.SharedWram[o]; }
                case 4: return m.Io9Read8(a);
                case 5: return m.Palette[a & 0x7FF];
                case 6: return m.Vram.Read8Arm9(a);
                case 7: return m.Oam[a & 0x7FF];
                case 8: case 9: case 10: return 0xFF;
                case 0xFF: return a >= 0xFFFF0000 ? m.Bios9[a & 0xFFF] : (byte)0;
                default: return 0;
            }
        }

        public ushort Read16(uint a)
        {
            a &= ~1u;
            if (InItcm(a)) return R16(m.Itcm, (int)(a & 0x7FFE));
            if (InDtcm(a)) return R16(m.Dtcm, (int)(a & 0x3FFE));
            switch (a >> 24)
            {
                case 2: return R16(m.MainRam, (int)(a & m._ramMask & ~1u));
                case 3: { int o = SharedOffset(a); return o < 0 ? (ushort)0 : R16(m.SharedWram, o); }
                case 4: return m.Io9Read16(a);
                case 5: return R16(m.Palette, (int)(a & 0x7FE));
                case 6: return m.Vram.Read16Arm9(a);
                case 7: return R16(m.Oam, (int)(a & 0x7FE));
                case 8: case 9: case 10: return 0xFFFF;
                case 0xFF: return a >= 0xFFFF0000 ? R16(m.Bios9, (int)(a & 0xFFE)) : (ushort)0;
                default: return 0;
            }
        }

        public uint Read32(uint a)
        {
            a &= ~3u;
            if (InItcm(a)) return R32(m.Itcm, (int)(a & 0x7FFC));
            if (InDtcm(a)) return R32(m.Dtcm, (int)(a & 0x3FFC));
            switch (a >> 24)
            {
                case 2: return R32(m.MainRam, (int)(a & m._ramMask & ~3u));
                case 3: { int o = SharedOffset(a); return o < 0 ? 0 : R32(m.SharedWram, o); }
                case 4: return m.Io9Read32(a);
                case 5: return R32(m.Palette, (int)(a & 0x7FC));
                case 6: return (uint)(m.Vram.Read16Arm9(a) | (m.Vram.Read16Arm9(a + 2) << 16));
                case 7: return R32(m.Oam, (int)(a & 0x7FC));
                case 8: case 9: case 10: return 0xFFFFFFFF;
                case 0xFF: return a >= 0xFFFF0000 ? R32(m.Bios9, (int)(a & 0xFFC)) : 0;
                default: return 0;
            }
        }

        public void Write8(uint a, byte v)
        {
            if (InItcm(a)) { m.Itcm[a & 0x7FFF] = v; return; }
            if (InDtcm(a)) { m.Dtcm[a & 0x3FFF] = v; return; }
            switch (a >> 24)
            {
                case 2: m.MainRam[a & m._ramMask] = v; return;
                case 3: { int o = SharedOffset(a); if (o >= 0) m.SharedWram[o] = v; return; }
                case 4: m.Io9Write8(a, v); return;
                // 8-bit writes to palette, VRAM and OAM are ignored on the ARM9.
            }
        }

        public void Write16(uint a, ushort v)
        {
            a &= ~1u;
            if (InItcm(a)) { W16(m.Itcm, (int)(a & 0x7FFE), v); return; }
            if (InDtcm(a)) { W16(m.Dtcm, (int)(a & 0x3FFE), v); return; }
            switch (a >> 24)
            {
                case 2: W16(m.MainRam, (int)(a & m._ramMask & ~1u), v); return;
                case 3: { int o = SharedOffset(a); if (o >= 0) W16(m.SharedWram, o, v); return; }
                case 4: m.Io9Write16(a, v); return;
                case 5: W16(m.Palette, (int)(a & 0x7FE), v); return;
                case 6: m.Vram.Write16Arm9(a, v); return;
                case 7: W16(m.Oam, (int)(a & 0x7FE), v); return;
            }
        }

        public void Write32(uint a, uint v)
        {
            a &= ~3u;
            if (InItcm(a)) { W32(m.Itcm, (int)(a & 0x7FFC), v); return; }
            if (InDtcm(a)) { W32(m.Dtcm, (int)(a & 0x3FFC), v); return; }
            switch (a >> 24)
            {
                case 2: W32(m.MainRam, (int)(a & m._ramMask & ~3u), v); return;
                case 3: { int o = SharedOffset(a); if (o >= 0) W32(m.SharedWram, o, v); return; }
                case 4: m.Io9Write32(a, v); return;
                case 5: W32(m.Palette, (int)(a & 0x7FC), v); return;
                case 6: m.Vram.Write16Arm9(a, (ushort)v); m.Vram.Write16Arm9(a + 2, (ushort)(v >> 16)); return;
                case 7: W32(m.Oam, (int)(a & 0x7FC), v); return;
            }
        }
    }

    // ================================================================ ARM7 memory map

    sealed class Bus7 : IArmBus
    {
        readonly NdsMachine m;
        public Bus7(NdsMachine machine) => m = machine;

        (byte[] Mem, int Off) Wram(uint a)
        {
            if (a >= 0x03800000) return (m.Wram7, (int)(a & 0xFFFF));
            return m.WramCnt switch
            {
                0 => (m.Wram7, (int)(a & 0xFFFF)),
                1 => (m.SharedWram, (int)(a & 0x3FFF)),
                2 => (m.SharedWram, 0x4000 + (int)(a & 0x3FFF)),
                _ => (m.SharedWram, (int)(a & 0x7FFF)),
            };
        }

        public byte Read8(uint a)
        {
            switch (a >> 24)
            {
                case 0: return a < 0x4000 ? m.Bios7[a] : (byte)0;
                case 2: return m.MainRam[a & m._ramMask];
                case 3: { var (mem, o) = Wram(a); return mem[o]; }
                case 4: return m.Io7Read8(a);
                case 6: return m.Vram.Read8Arm7(a);
                case 8: case 9: case 10: return 0xFF;
                default: return 0;
            }
        }

        public ushort Read16(uint a)
        {
            a &= ~1u;
            switch (a >> 24)
            {
                case 0: return a < 0x4000 ? R16(m.Bios7, (int)a) : (ushort)0;
                case 2: return R16(m.MainRam, (int)(a & m._ramMask & ~1u));
                case 3: { var (mem, o) = Wram(a); return R16(mem, o); }
                case 4: return m.Io7Read16(a);
                case 6: return m.Vram.Read16Arm7(a);
                case 8: case 9: case 10: return 0xFFFF;
                default: return 0;
            }
        }

        public uint Read32(uint a)
        {
            a &= ~3u;
            switch (a >> 24)
            {
                case 0: return a < 0x4000 ? R32(m.Bios7, (int)a) : 0;
                case 2: return R32(m.MainRam, (int)(a & m._ramMask & ~3u));
                case 3: { var (mem, o) = Wram(a); return R32(mem, o); }
                case 4: return m.Io7Read32(a);
                case 6: return (uint)(m.Vram.Read16Arm7(a) | (m.Vram.Read16Arm7(a + 2) << 16));
                case 8: case 9: case 10: return 0xFFFFFFFF;
                default: return 0;
            }
        }

        public void Write8(uint a, byte v)
        {
            switch (a >> 24)
            {
                case 2: m.MainRam[a & m._ramMask] = v; return;
                case 3: { var (mem, o) = Wram(a); mem[o] = v; return; }
                case 4: m.Io7Write8(a, v); return;
                case 6: m.Vram.Write8Arm7(a, v); return;
            }
        }

        public void Write16(uint a, ushort v)
        {
            a &= ~1u;
            switch (a >> 24)
            {
                case 2: W16(m.MainRam, (int)(a & m._ramMask & ~1u), v); return;
                case 3: { var (mem, o) = Wram(a); W16(mem, o, v); return; }
                case 4: m.Io7Write16(a, v); return;
                case 6: m.Vram.Write16Arm7(a, v); return;
            }
        }

        public void Write32(uint a, uint v)
        {
            a &= ~3u;
            switch (a >> 24)
            {
                case 2: W32(m.MainRam, (int)(a & m._ramMask & ~3u), v); return;
                case 3: { var (mem, o) = Wram(a); W32(mem, o, v); return; }
                case 4: m.Io7Write32(a, v); return;
                case 6: m.Vram.Write16Arm7(a, (ushort)v); m.Vram.Write16Arm7(a + 2, (ushort)(v >> 16)); return;
            }
        }
    }

    // ================================================================ registers shared by both CPUs

    /// <summary>Registers both CPUs have their own copy of. Returns null if <paramref name="off"/> isn't one.</summary>
    ushort? CommonRead16(CpuState s, uint off)
    {
        switch (off)
        {
            case 0x004: return s.DispStat;
            case 0x006: return (ushort)Line;
            case >= 0x0B0 and < 0x0E0:
            {
                int ch = (int)(off - 0xB0) / 12, r = (int)(off - 0xB0) % 12;
                var d = s.Dmas[ch];
                return r switch { 8 => (ushort)d.Count, 10 => d.Cnt, _ => (ushort)0 };
            }
            case >= 0x100 and < 0x110:
            {
                var t = s.Timers[(off - 0x100) / 4];
                return (off & 2) == 0 ? (ushort)t.Counter : t.Control;
            }
            case 0x130: return KeyInput;
            case 0x132: return s.KeyCnt;
            case 0x180: return IpcSyncRead(s);
            case 0x184: return IpcFifoCntRead(s);
            case 0x1A0: return AuxSpiCnt;
            case 0x1A2: return AuxSpiData;
            case 0x1A4: return (ushort)RomCtrl;
            case 0x1A6: return (ushort)(RomCtrl >> 16);
            case 0x208: return (ushort)s.IME;
            case 0x210: return (ushort)s.IE;
            case 0x212: return (ushort)(s.IE >> 16);
            case 0x214: return (ushort)s.IF;
            case 0x216: return (ushort)(s.IF >> 16);
            case 0x300: return s.PostFlg;
            default: return null;
        }
    }

    bool CommonWrite16(CpuState s, uint off, ushort v)
    {
        switch (off)
        {
            case 0x004: s.DispStat = (ushort)((s.DispStat & 7) | (v & 0xFFB8)); return true;
            case 0x006: return true;
            case >= 0x0B0 and < 0x0E0:
            {
                int ch = (int)(off - 0xB0) / 12, r = (int)(off - 0xB0) % 12;
                var d = s.Dmas[ch];
                switch (r)
                {
                    case 0: d.Src = (d.Src & 0xFFFF0000) | v; break;
                    case 2: d.Src = (d.Src & 0xFFFF) | ((uint)v << 16); break;
                    case 4: d.Dst = (d.Dst & 0xFFFF0000) | v; break;
                    case 6: d.Dst = (d.Dst & 0xFFFF) | ((uint)v << 16); break;
                    case 8: d.Count = v; break;
                    default: WriteDmaControl(s, ch, v); break;
                }
                return true;
            }
            case >= 0x100 and < 0x110:
            {
                int i = (int)(off - 0x100) / 4;
                if ((off & 2) == 0) s.Timers[i].Reload = v; else WriteTimerControl(s, i, v);
                return true;
            }
            case 0x130: return true;
            case 0x132: s.KeyCnt = v; return true;
            case 0x180: IpcSyncWrite(s, v); return true;
            case 0x184: IpcFifoCntWrite(s, v); return true;
            case 0x1A0: AuxSpiCnt = v; return true;
            case 0x1A2: AuxSpiWrite((byte)v); return true;
            case 0x1A4: RomCtrlWrite((RomCtrl & 0xFFFF0000) | v, s); return true;
            case 0x1A6: RomCtrlWrite((RomCtrl & 0xFFFF) | ((uint)v << 16), s); return true;
            case >= 0x1A8 and < 0x1B0: CardCmd[off - 0x1A8] = (byte)v; CardCmd[off - 0x1A8 + 1] = (byte)(v >> 8); return true;
            case 0x208: s.IME = (uint)(v & 1); UpdateIrq(s); return true;
            case 0x210: s.IE = (s.IE & 0xFFFF0000) | v; UpdateIrq(s); return true;
            case 0x212: s.IE = (s.IE & 0xFFFF) | ((uint)v << 16); UpdateIrq(s); return true;
            case 0x214: s.IF &= ~(uint)v; UpdateIrq(s); return true;
            case 0x216: s.IF &= ~((uint)v << 16); UpdateIrq(s); return true;
            case 0x300: s.PostFlg = (byte)((s.PostFlg & 1) | (v & 1)); return true;
            default: return false;
        }
    }

    // ================================================================ ARM9 registers

    ushort Io9Read16(uint a)
    {
        if (a >= 0x04100000)
        {
            if (a == 0x04100000) return (ushort)IpcReceive(S9);
            if (a == 0x04100010) return (ushort)CardRead();
            return 0;
        }
        uint off = a & 0xFFFFFF;
        if (CommonRead16(S9, off) is { } c) return c;
        if (off is >= 0x4000 and < 0x5000) return Dsi9Read(off);
        switch (off)
        {
            case < 0x70 when off != 0x60 && off != 0x64 && off != 0x66: return EngineA.Read16((int)off);
            case 0x060: return Gpu3D.Control;
            case 0x064: return (ushort)DispCapCnt;
            case 0x066: return (ushort)(DispCapCnt >> 16);
            case >= 0x0E0 and < 0x0F0: return (ushort)(S9.Dmas[(off - 0xE0) / 4].Fill >> (int)((off & 2) * 8));
            case 0x204: return ExMemCnt;
            case >= 0x240 and < 0x24A: return (ushort)(Io9Read8(a) | (Io9Read8(a + 1) << 8));
            case 0x280: return _divCnt;
            case >= 0x290 and < 0x2B0: return R16(_math, (int)(off - 0x280));
            case 0x2B0: return _sqrtCnt;
            case >= 0x2B4 and < 0x2C0: return R16(_math, (int)(off - 0x280));
            case 0x304: return PowCnt1;
            case >= 0x600 and < 0x6A4: return Gpu3D.Read16(off);
            case >= 0x1000 and < 0x1070: return EngineB.Read16((int)(off - 0x1000));
            default: return 0;
        }
    }

    uint Io9Read32(uint a)
    {
        if (a == 0x04100000) return IpcReceive(S9);
        if (a == 0x04100010) return CardRead();
        if ((a & 0xFFFFF0) == DriverPort) return _driver[(a >> 2) & 3];
        return (uint)(Io9Read16(a) | (Io9Read16(a + 2) << 16));
    }

    byte Io9Read8(uint a)
    {
        uint off = a & 0xFFFFFF;
        if (off >= 0x240 && off < 0x24A) return off == 0x247 ? WramCnt : off < 0x247 ? Vram.Cnt[off - 0x240] : Vram.Cnt[off - 0x241];
        if (off == 0x1A2 || off == 0x1A3) return off == 0x1A2 ? (byte)AuxSpiData : (byte)0;
        if (off >= 0x1A8 && off < 0x1B0) return CardCmd[off - 0x1A8];
        ushort h = Io9Read16(a & ~1u);
        return (byte)((a & 1) != 0 ? h >> 8 : h);
    }

    void Io9Write16(uint a, ushort v)
    {
        uint off = a & 0xFFFFFF;
        if (a >= 0x04100000) return;
        if (CommonWrite16(S9, off, v)) return;
        switch (off)
        {
            case < 0x70 when off != 0x60 && off != 0x64 && off != 0x66: EngineA.Write16((int)off, v); return;
            case 0x060: Gpu3D.Control = (ushort)(v & 0x4FFF); return;
            case >= 0x330 and < 0x3C0: Gpu3D.WriteReg(off, v); return;
            case 0x600: Gpu3D.WriteStatus((Gpu3D.Status & 0xC0000000) | v); return;
            case 0x602: Gpu3D.WriteStatus((uint)v << 16); CheckGxIrq(); return;
            case 0x064: DispCapCnt = (DispCapCnt & 0xFFFF0000) | v; return;
            case 0x066: DispCapCnt = (DispCapCnt & 0xFFFF) | ((uint)v << 16); return;
            case >= 0x0E0 and < 0x0F0:
            {
                var d = S9.Dmas[(off - 0xE0) / 4];
                d.Fill = (off & 2) == 0 ? (d.Fill & 0xFFFF0000) | v : (d.Fill & 0xFFFF) | ((uint)v << 16);
                return;
            }
            case 0x204: ExMemCnt = (ushort)((ExMemCnt & 0x6000) | (v & 0x9FFF)); return;
            case >= 0x240 and < 0x24A: Io9Write8(a, (byte)v); Io9Write8(a + 1, (byte)(v >> 8)); return;
            case 0x280: _divCnt = (ushort)((_divCnt & 0x4000) | (v & 3)); DoDivide(); return;
            case >= 0x290 and < 0x2A0: W16(_math, (int)(off - 0x280), v); DoDivide(); return;
            case 0x2B0: _sqrtCnt = (ushort)(v & 1); DoSqrt(); return;
            case >= 0x2B8 and < 0x2C0: W16(_math, (int)(off - 0x280), v); DoSqrt(); return;
            case 0x304: PowCnt1 = (ushort)(v & 0x820F); return;
            case >= 0x1000 and < 0x1070: EngineB.Write16((int)(off - 0x1000), v); return;
            case >= 0x4000 and < 0x5000: Dsi9Write(off, v); return;
        }
    }

    void Io9Write32(uint a, uint v)
    {
        uint off = a & 0xFFFFFF;
        if (off == 0x188) { IpcSend(S9, v); return; }
        if ((off & 0xFFFFF0) == DriverPort) { DriverWrite(off, v); return; }
        if (off >= 0x400 && off < 0x440) { Gpu3D.WriteFifo(v); return; }
        if (off >= 0x440 && off < 0x600) { Gpu3D.WritePort(off, v); return; }
        if (off == 0x600) { Gpu3D.WriteStatus(v); CheckGxIrq(); return; }
        Io9Write16(a, (ushort)v);
        Io9Write16(a + 2, (ushort)(v >> 16));
    }

    void Io9Write8(uint a, byte v)
    {
        uint off = a & 0xFFFFFF;
        switch (off)
        {
            case >= 0x240 and < 0x24A:
                if (off == 0x247) { WramCnt = (byte)(v & 3); return; }
                Vram.SetCnt(off < 0x247 ? (int)(off - 0x240) : (int)(off - 0x241), v);
                return;
            case 0x1A2: AuxSpiWrite(v); return;
            case 0x1A3: return;
            case >= 0x1A8 and < 0x1B0: CardCmd[off - 0x1A8] = v; return;
            case 0x208: S9.IME = (uint)(v & 1); UpdateIrq(S9); return;
            case >= 0x214 and < 0x218: S9.IF &= ~((uint)v << (int)((off - 0x214) * 8)); UpdateIrq(S9); return;
            case 0x300: S9.PostFlg = (byte)((S9.PostFlg & 1) | (v & 1)); return;
        }
        ushort cur = Raw16(S9, off & ~1u);
        ushort merged = (off & 1) != 0 ? (ushort)((cur & 0xFF) | (v << 8)) : (ushort)((cur & 0xFF00) | v);
        Io9Write16(a & ~1u, merged);
    }

    /// <summary>A register's stored value, for combining an 8-bit write with the other byte.</summary>
    ushort Raw16(CpuState s, uint off)
    {
        if (s.IsArm9 && off < 0x70) return EngineA.Reg[off >> 1];
        if (s.IsArm9 && off >= 0x330 && off < 0x3C0) return Gpu3D.RawReg(off);
        if (s.IsArm9 && off >= 0x1000 && off < 0x1070) return EngineB.Reg[(off - 0x1000) >> 1];
        if (off >= 0xB0 && off < 0xE0)
        {
            int ch = (int)(off - 0xB0) / 12, r = (int)(off - 0xB0) % 12;
            var d = s.Dmas[ch];
            return r switch { 0 => (ushort)d.Src, 2 => (ushort)(d.Src >> 16), 4 => (ushort)d.Dst, 6 => (ushort)(d.Dst >> 16), 8 => (ushort)d.Count, _ => d.Cnt };
        }
        if (off >= 0x100 && off < 0x110) { var t = s.Timers[(off - 0x100) / 4]; return (off & 2) == 0 ? t.Reload : t.Control; }
        return s.IsArm9 ? Io9Read16(0x04000000 | off) : Io7Read16(0x04000000 | off);
    }

    // ================================================================ ARM7 registers

    ushort Io7Read16(uint a)
    {
        if (a >= 0x04800000) return Wifi.Read(a);
        if (a >= 0x04100000)
        {
            if (a == 0x04100000) return (ushort)IpcReceive(S7);
            if (a == 0x04100010) return (ushort)CardRead();
            return 0;
        }
        uint off = a & 0xFFFFFF;
        if (CommonRead16(S7, off) is { } c) return c;
        switch (off)
        {
            case 0x134: return 0x8000;
            case 0x136: return _codecTwl ? (ushort)(ExtKeyIn & ~0x40) : ExtKeyIn;
            case 0x138: return RtcRead();
            case 0x1C0: return SpiCnt;
            case 0x1C2: return SpiData;
            case 0x204: return ExMemCnt;
            case 0x240: return (ushort)(Vram.Arm7Stat | (WramCnt << 8));
            case 0x304: return PowCnt2;
            case >= 0x400 and < 0x520: return SoundRead16(off);
            case >= 0x4000 and < 0x5000: return Dsi7Read(off);
            default: return 0;
        }
    }

    uint Io7Read32(uint a)
    {
        if (a == 0x04100000) return IpcReceive(S7);
        if (a == 0x04100010) return CardRead();
        uint off = a & 0xFFFFFF;
        if (off >= 0x400 && off < 0x520) return SoundRead32(off);
        return (uint)(Io7Read16(a) | (Io7Read16(a + 2) << 16));
    }

    byte Io7Read8(uint a)
    {
        uint off = a & 0xFFFFFF;
        switch (off)
        {
            case 0x138: return (byte)RtcRead();
            case 0x1C2: return (byte)SpiData;
            case 0x1A2: return (byte)AuxSpiData;
            case 0x240: return Vram.Arm7Stat;
            case 0x241: return WramCnt;
            case >= 0x1A8 and < 0x1B0: return CardCmd[off - 0x1A8];
            case >= 0x400 and < 0x520: return SoundRead8(off);
        }
        ushort h = Io7Read16(a & ~1u);
        return (byte)((a & 1) != 0 ? h >> 8 : h);
    }

    void Io7Write16(uint a, ushort v)
    {
        if (a >= 0x04800000) { Wifi.Write(a, v); return; }
        if (a >= 0x04100000) return;
        uint off = a & 0xFFFFFF;
        if (CommonWrite16(S7, off, v)) return;
        switch (off)
        {
            case 0x138: RtcWrite((byte)v); return;
            case 0x1C0: SpiCnt = (ushort)((SpiCnt & 0x80) | (v & 0xCF03)); if ((SpiCnt & 0x8000) == 0) SpiRelease(); return;
            case 0x1C2: SpiWrite((byte)v); return;
            case 0x204: ExMemCnt = (ushort)((ExMemCnt & 0xFF80) | (v & 0x7F)); return;
            case 0x304: PowCnt2 = (ushort)(v & 3); return;
            case >= 0x4000 and < 0x5000: Dsi7Write(off, v); return;
            case >= 0x400 and < 0x520: SoundWrite16(off, v); return;
        }
    }

    void Io7Write32(uint a, uint v)
    {
        uint off = a & 0xFFFFFF;
        if (off == 0x188) { IpcSend(S7, v); return; }
        if (off >= 0x400 && off < 0x520) { SoundWrite32(off, v); return; }
        Io7Write16(a, (ushort)v);
        Io7Write16(a + 2, (ushort)(v >> 16));
    }

    void Io7Write8(uint a, byte v)
    {
        uint off = a & 0xFFFFFF;
        switch (off)
        {
            case 0x138: RtcWrite(v); return;
            case 0x1C2: SpiWrite(v); return;
            case 0x1A2: AuxSpiWrite(v); return;
            case 0x1A3: return;
            case >= 0x1A8 and < 0x1B0: CardCmd[off - 0x1A8] = v; return;
            case 0x208: S7.IME = (uint)(v & 1); UpdateIrq(S7); return;
            case >= 0x214 and < 0x218: S7.IF &= ~((uint)v << (int)((off - 0x214) * 8)); UpdateIrq(S7); return;
            case 0x300: S7.PostFlg = (byte)((S7.PostFlg & 1) | (v & 1)); return;
            case 0x301:
                if ((v & 0xC0) == 0x80 || (v & 0xC0) == 0xC0) Halt(S7);
                return;
            case >= 0x400 and < 0x520: SoundWrite8(off, v); return;
            case 0x4500 or 0x4501 when Dsi7Write8(off, v): return;
        }
        ushort cur = Raw16(S7, off & ~1u);
        ushort merged = (off & 1) != 0 ? (ushort)((cur & 0xFF) | (v << 8)) : (ushort)((cur & 0xFF00) | v);
        Io7Write16(a & ~1u, merged);
    }
}
