namespace NitroBlocks.Nds.Emu;

public sealed partial class NdsMachine
{
    sealed class Channel
    {
        public uint Cnt, Sad, Len;
        public ushort Tmr, Pnt;
        public bool Playing;
        public double Pos;            // in samples
        public int Format => (int)((Cnt >> 29) & 3);
        public int Repeat => (int)((Cnt >> 27) & 3);
        // ADPCM decoding
        public int AdpcmSample, AdpcmIndex, AdpcmDecoded;
        public int LoopSample, LoopIndex;
        public bool LoopSaved;
        public int Current;
        // PSG / noise
        public int Lfsr = 0x7FFF;
        public int Phase;
        public double PhaseFrac;
    }

    readonly Channel[] _ch = Enumerable.Range(0, 16).Select(_ => new Channel()).ToArray();
    ushort _soundCnt, _soundBias = 0x200;
    readonly byte[] _soundRaw = new byte[0x120];
    double _sampleClock;
    const double CyclesPerSample = BusClock / SampleRate;

    /// <summary>Stereo samples made since the last <see cref="TakeAudio"/> (left, right, left, right…).</summary>
    readonly List<short> _audio = new(4096);
    public bool AudioEnabled = true;

    void InitSpu() { }

    public int TakeAudio(short[] dst)
    {
        lock (_audio)
        {
            int n = Math.Min(dst.Length, _audio.Count);
            _audio.CopyTo(0, dst, 0, n);
            _audio.RemoveRange(0, n);
            return n;
        }
    }

    public int AudioWaiting { get { lock (_audio) return _audio.Count; } }

    // ---------------------------------------------------------------- registers

    byte SoundRead8(uint off) => off < 0x520 ? SoundRawByte(off) : (byte)0;

    byte SoundRawByte(uint off)
    {
        if (off >= 0x500) return off switch
        {
            0x500 => (byte)_soundCnt, 0x501 => (byte)(_soundCnt >> 8),
            0x504 => (byte)_soundBias, 0x505 => (byte)(_soundBias >> 8),
            _ => _soundRaw[off - 0x400],
        };
        var c = _ch[(off - 0x400) >> 4];
        int r = (int)(off & 15);
        if (r < 4) return (byte)((c.Cnt & ~0x80000000u | (c.Playing ? 0x80000000u : 0)) >> (r * 8));
        return 0;
    }

    ushort SoundRead16(uint off) => (ushort)(SoundRead8(off) | (SoundRead8(off + 1) << 8));
    uint SoundRead32(uint off) => (uint)(SoundRead16(off) | (SoundRead16(off + 2) << 16));

    void SoundWrite8(uint off, byte v)
    {
        if (off >= 0x500)
        {
            switch (off)
            {
                case 0x500: _soundCnt = (ushort)((_soundCnt & 0xFF00) | v); break;
                case 0x501: _soundCnt = (ushort)((_soundCnt & 0xFF) | (v << 8)); break;
                case 0x504: _soundBias = (ushort)((_soundBias & 0xFF00) | v); break;
                case 0x505: _soundBias = (ushort)((_soundBias & 0xFF) | ((v & 3) << 8)); break;
                default: _soundRaw[off - 0x400] = v; break;
            }
            return;
        }
        var c = _ch[(off - 0x400) >> 4];
        int r = (int)(off & 15);
        switch (r)
        {
            case < 4:
            {
                uint old = c.Cnt;
                c.Cnt = (c.Cnt & ~(0xFFu << (r * 8))) | ((uint)v << (r * 8));
                if (r == 3)
                {
                    bool start = (v & 0x80) != 0;
                    if (start && !c.Playing) StartChannel(c);
                    else if (!start) c.Playing = false;
                }
                _ = old;
                break;
            }
            case < 8: c.Sad = (c.Sad & ~(0xFFu << ((r - 4) * 8))) | ((uint)v << ((r - 4) * 8)); c.Sad &= 0x07FFFFFC; break;
            case 8: c.Tmr = (ushort)((c.Tmr & 0xFF00) | v); break;
            case 9: c.Tmr = (ushort)((c.Tmr & 0xFF) | (v << 8)); break;
            case 10: c.Pnt = (ushort)((c.Pnt & 0xFF00) | v); break;
            case 11: c.Pnt = (ushort)((c.Pnt & 0xFF) | (v << 8)); break;
            default: c.Len = (c.Len & ~(0xFFu << ((r - 12) * 8))) | ((uint)v << ((r - 12) * 8)); c.Len &= 0x3FFFFF; break;
        }
    }

    void SoundWrite16(uint off, ushort v) { SoundWrite8(off, (byte)v); SoundWrite8(off + 1, (byte)(v >> 8)); }
    void SoundWrite32(uint off, uint v) { SoundWrite16(off, (ushort)v); SoundWrite16(off + 2, (ushort)(v >> 16)); }

    void StartChannel(Channel c)
    {
        c.Playing = true;
        c.Pos = 0;
        c.Phase = 0;
        c.PhaseFrac = 0;
        c.Lfsr = 0x7FFF;
        c.LoopSaved = false;
        if (c.Format == 2)
        {
            uint h = Arm7.Bus.Read32(c.Sad);
            c.AdpcmSample = (short)h;
            c.AdpcmIndex = Math.Clamp((int)((h >> 16) & 0x7F), 0, 88);
            c.AdpcmDecoded = 0;
            c.Current = c.AdpcmSample;
        }
    }

    // ---------------------------------------------------------------- mixing

    void MixLine()
    {
        if (!AudioEnabled) return;
        _sampleClock += CyclesPerLine;
        while (_sampleClock >= CyclesPerSample)
        {
            _sampleClock -= CyclesPerSample;
            MixSample();
        }
    }

    /// <summary>The power chip's amplifier is on and not muted. Without it, a real DS is silent.</summary>
    bool SpeakersOn => (_pmRegs[0] & 3) == 1 && !_codecTwl && (!DsiBoot || (_sndEx & 0x800F) == 0x8008);

    void MixSample()
    {
        int left = 0, right = 0;
        bool on = (_soundCnt & 0x8000) != 0 && (PowCnt2 & 1) != 0 && SpeakersOn;
        if (on)
        {
            for (int i = 0; i < 16; i++)
            {
                var c = _ch[i];
                if (!c.Playing) continue;
                int s = NextSample(c, i);
                int vol = (int)(c.Cnt & 0x7F);
                int div = (int)((c.Cnt >> 8) & 3);
                int pan = (int)((c.Cnt >> 16) & 0x7F);
                long v = (long)s * vol >> 7;
                v >>= div == 3 ? 4 : div;
                left += (int)(v * (127 - pan) >> 7);
                right += (int)(v * pan >> 7);
            }
            int master = _soundCnt & 0x7F;
            left = left * master >> 7;
            right = right * master >> 7;
        }
        lock (_audio)
        {
            if (_audio.Count > SampleRate * 2) _audio.RemoveRange(0, _audio.Count - SampleRate); // nobody is listening
            // One channel at its loudest, all on one side, is as loud as a DS gets. More than that is cut off, like on a real one.
            _audio.Add((short)Math.Clamp(left, -32768, 32767));
            _audio.Add((short)Math.Clamp(right, -32768, 32767));
        }
    }

    int NextSample(Channel c, int index)
    {
        int tmr = c.Tmr;
        double rate = BusClock / 2 / Math.Max(1, 0x10000 - tmr);
        double step = rate / SampleRate;
        int fmt = c.Format;
        if (fmt == 3)
        {
            if (index >= 8 && index <= 13)
            {
                // Square wave: 8 steps, duty (n+1)/8.
                int duty = (int)((c.Cnt >> 24) & 7);
                c.PhaseFrac += step;
                c.Phase = (c.Phase + (int)c.PhaseFrac) & 7;
                c.PhaseFrac -= (int)c.PhaseFrac;
                return c.Phase <= duty ? 0x7FFF : -0x7FFF;
            }
            if (index >= 14)
            {
                c.PhaseFrac += step;
                while (c.PhaseFrac >= 1)
                {
                    c.PhaseFrac -= 1;
                    bool carry = (c.Lfsr & 1) != 0;
                    c.Lfsr >>= 1;
                    if (carry) c.Lfsr ^= 0x6000;
                }
                return (c.Lfsr & 1) != 0 ? -0x7FFF : 0x7FFF;
            }
            return 0;
        }

        int loopStart, total;
        switch (fmt)
        {
            case 0: loopStart = c.Pnt * 4; total = (int)(c.Pnt + c.Len) * 4; break;
            case 1: loopStart = c.Pnt * 2; total = (int)(c.Pnt + c.Len) * 2; break;
            default: loopStart = Math.Max(0, c.Pnt - 1) * 8; total = (int)Math.Max(0, c.Pnt + c.Len - 1) * 8; break;
        }
        int pos = (int)c.Pos;
        if (pos >= total)
        {
            if (c.Repeat == 1 && total > loopStart)
            {
                c.Pos = loopStart + (c.Pos - total) % (total - loopStart);
                pos = (int)c.Pos;
                if (fmt == 2 && c.LoopSaved) { c.AdpcmSample = c.LoopSample; c.AdpcmIndex = c.LoopIndex; c.AdpcmDecoded = loopStart; c.Current = c.LoopSample; }
            }
            else
            {
                c.Playing = false;
                c.Cnt &= 0x7FFFFFFF;
                return 0;
            }
        }
        int sample;
        switch (fmt)
        {
            case 0: sample = (sbyte)Arm7.Bus.Read8(c.Sad + (uint)pos) << 8; break;
            case 1: sample = (short)Arm7.Bus.Read16(c.Sad + (uint)pos * 2); break;
            default:
                while (c.AdpcmDecoded <= pos)
                {
                    if (c.AdpcmDecoded == loopStart && !c.LoopSaved) { c.LoopSaved = true; c.LoopSample = c.AdpcmSample; c.LoopIndex = c.AdpcmIndex; }
                    byte b = Arm7.Bus.Read8(c.Sad + 4 + (uint)(c.AdpcmDecoded >> 1));
                    int nib = (c.AdpcmDecoded & 1) != 0 ? b >> 4 : b & 15;
                    ImaAdpcm.Step(nib, ref c.AdpcmSample, ref c.AdpcmIndex);
                    c.Current = c.AdpcmSample;
                    c.AdpcmDecoded++;
                }
                sample = c.Current;
                break;
        }
        c.Pos += step;
        return sample;
    }

    /// <summary>Goes on with what another machine is playing. <paramref name="move"/> says where a sound's data is now:
    /// its new address and length in words, and whether it has to start again (it changed). Null: it's gone.</summary>
    public void TakeSoundFrom(NdsMachine other, Func<uint, (uint Address, uint Words, bool Again)?> move)
    {
        _soundCnt = other._soundCnt; _soundBias = other._soundBias; _sampleClock = other._sampleClock;
        other._soundRaw.CopyTo(_soundRaw, 0);
        for (int i = 0; i < 16; i++)
        {
            var a = other._ch[i];
            var c = _ch[i] = new Channel
            {
                Cnt = a.Cnt, Sad = a.Sad, Len = a.Len, Tmr = a.Tmr, Pnt = a.Pnt, Playing = a.Playing, Pos = a.Pos, AdpcmSample = a.AdpcmSample, AdpcmIndex = a.AdpcmIndex,
                AdpcmDecoded = a.AdpcmDecoded, LoopSample = a.LoopSample, LoopIndex = a.LoopIndex, LoopSaved = a.LoopSaved, Current = a.Current, Lfsr = a.Lfsr, Phase = a.Phase, PhaseFrac = a.PhaseFrac,
            };
            if (!c.Playing || c.Format == 3) continue;
            if (move(c.Sad) is not { } to || (to.Again && c.Repeat != 1)) { c.Playing = false; c.Cnt &= 0x7FFFFFFF; continue; }
            c.Sad = to.Address;
            if (!to.Again) continue;
            c.Len = to.Words - 1;
            StartChannel(c);
        }
    }
}
