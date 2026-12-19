namespace NitroBlocks.Nds;

/// <summary>
/// Plays a DS song (SSEQ) with its instrument bank and wave archives into stereo samples, following how the DS
/// sound hardware and sequencer work (48 ticks per beat, ~192 updates per second, ADSR envelopes, PCM/PSG/noise voices).
/// It's a preview: close to the real thing, not cycle-exact.
/// </summary>
public sealed class SongPlayer
{
    public const int OutRate = 32768;
    const double UpdateRate = 33513982.0 / (64 * 2728);   // the DS sequencer runs ~192 times a second
    const int Silence = -92544;                            // envelope floor (1/128 dB units)
    static readonly int[] AttackTable = { 0, 1, 5, 14, 26, 38, 51, 63, 73, 84, 92, 100, 109, 116, 123, 127, 132, 137, 143 };

    readonly byte[] _cmd;
    readonly List<NInstrument?> _bank;
    readonly List<NWave>?[] _archives;
    readonly Dictionary<(int, int), short[]> _decoded = new();
    readonly int _seqVolume;

    public SongPlayer(byte[] commands, List<NInstrument?> bank, IReadOnlyList<List<NWave>?> archives, int volume = 127)
    {
        _cmd = commands;
        _bank = bank;
        _archives = Enumerable.Range(0, 4).Select(i => i < archives.Count ? archives[i] : null).ToArray();
        _seqVolume = volume;
    }

    // ------------------------------------------------------------------ state

    sealed class Track
    {
        public int Pos, Wait, Program, Vol = 127, Expr = 127, Pan = 64, Transpose, Bend, BendRange = 2;
        public int Attack = 255, Decay = 255, Sustain = 255, Release = 255, Priority = 64;
        public bool NoteWait = true, Alive = true, Flag = true;
        public int BackJumps;
        public readonly Stack<int> Calls = new();
        public readonly Stack<(int Pos, int Count)> Loops = new();
    }

    sealed class Voice
    {
        public Track Track = null!;
        public int Kind;           // 1 PCM, 2 PSG, 3 noise
        public short[]? Wave;
        public bool Loop;
        public int LoopStart;
        public double Pos, Step;
        public int Duty;
        public int Lfsr = 0x7FFF;
        public int Key, Vel, BaseKey, Pan;
        public int Ampl = Silence, AttackRate, DecayRate, SustainLevel, ReleaseRate;
        public int Phase;          // 0 attack, 1 decay, 2 sustain, 3 release
        public int Remaining;      // ticks until release (-1 = until stopped)
        public bool Done;
        public long Age;
    }

    readonly short[] _vars = new short[32];
    readonly Random _rnd = new(1234);

    static int ReadVar(byte[] d, ref int p)
    {
        int v = 0;
        for (int i = 0; i < 4 && p < d.Length; i++)
        {
            int b = d[p++];
            v = (v << 7) | (b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }

    static int U8(byte[] d, ref int p) => p < d.Length ? d[p++] : 0;
    static int U16(byte[] d, ref int p) { int v = U8(d, ref p); return v | (U8(d, ref p) << 8); }
    static int U24(byte[] d, ref int p) { int v = U16(d, ref p); return v | (U8(d, ref p) << 16); }

    static int CalcAttack(int a) => a >= 109 ? AttackTable[Math.Clamp(127 - a, 0, 18)] : 255 - a;
    static int CalcDecay(int x) => x >= 127 ? 0xFFFF : x == 126 ? 0x3C00 : x < 50 ? x * 2 + 1 : 0x1E00 / (126 - x);
    static int Db128(int x) => x <= 0 ? Silence : (int)Math.Max(Silence, 128 * 40 * Math.Log10(x / 127.0));

    // ------------------------------------------------------------------ rendering

    /// <summary>Plays the song. Stops at the end, after <paramref name="loops"/> repeats (with a fade), or at the time limit.</summary>
    public (short[] Left, short[] Right) Render(double maxSeconds = 300, int loops = 1)
    {
        var tracks = new Track?[16];
        tracks[0] = new Track { Pos = 0 };
        var voices = new List<Voice>();
        int tempo = 120, tempoCounter = 0, master = 127;
        long age = 0;
        var left = new List<short>(OutRate * 10);
        var right = new List<short>(OutRate * 10);
        double samplesPerUpdate = OutRate / UpdateRate, carry = 0;
        int maxUpdates = (int)(maxSeconds * UpdateRate);
        int fadeLeft = -1, fadeTotal = (int)(UpdateRate * 2.5);

        void StartNote(Track t, int key, int vel, int len)
        {
            if (t.Program >= _bank.Count || _bank[t.Program] is not { } ins) return;
            int k = Math.Clamp(key + t.Transpose, 0, 127);
            var r = ins.For(k);
            if (r == null) return;
            var v = new Voice
            {
                Track = t, Kind = r.Type is 1 or 4 ? 1 : r.Type, Key = k, Vel = vel, BaseKey = r.BaseKey, Pan = r.Pan,
                AttackRate = CalcAttack(t.Attack != 255 ? t.Attack : r.Attack),
                DecayRate = CalcDecay(t.Decay != 255 ? t.Decay : r.Decay),
                SustainLevel = Db128(t.Sustain != 255 ? t.Sustain : r.Sustain) / 1, // sustain is an amplitude level
                ReleaseRate = CalcDecay(t.Release != 255 ? t.Release : r.Release),
                Remaining = len, Age = age++,
            };
            if (v.Kind == 1)
            {
                var arc = r.Archive < 4 ? _archives[r.Archive] : null;
                if (arc == null || r.Wave >= arc.Count) return;
                if (!_decoded.TryGetValue((r.Archive, r.Wave), out var pcm)) _decoded[(r.Archive, r.Wave)] = pcm = arc[r.Wave].Decode();
                var w = arc[r.Wave];
                v.Wave = pcm; v.Loop = w.Loop; v.LoopStart = Math.Min(w.LoopStartSample, Math.Max(0, pcm.Length - 1));
                v.Step = w.SampleRate / (double)OutRate;
            }
            else if (v.Kind == 2) v.Duty = Math.Clamp(r.Wave, 0, 7);
            if (v.AttackRate == 0) { v.Ampl = 0; v.Phase = 1; }
            // Up to 16 voices: replace the oldest.
            if (voices.Count >= 16) voices.Remove(voices.OrderBy(x => x.Phase == 3 ? 0 : 1).ThenBy(x => x.Age).First());
            voices.Add(v);
        }

        bool Step(Track t)
        {
            // Runs commands until the track has to wait. Returns false when the track ends.
            for (int guard = 0; guard < 10000; guard++)
            {
                if (t.Pos >= _cmd.Length) return false;
                int p = t.Pos;
                int c = _cmd[p++];
                bool exec = true;
                if (c == 0xA2) { exec = t.Flag; c = U8(_cmd, ref p); }
                int? overrideArg = null;
                bool random = false, variable = false;
                if (c == 0xA0) { random = true; c = U8(_cmd, ref p); }
                else if (c == 0xA1) { variable = true; c = U8(_cmd, ref p); }

                int Arg(Func<int> read)
                {
                    if (random) { int lo = (short)U16(_cmd, ref p), hi = (short)U16(_cmd, ref p); return _rnd.Next(Math.Min(lo, hi), Math.Max(lo, hi) + 1); }
                    if (variable) { int i = U8(_cmd, ref p); return _vars[i & 31]; }
                    return read();
                }

                if (c < 0x80)
                {
                    int vel = U8(_cmd, ref p);
                    int len = Arg(() => ReadVar(_cmd, ref p));
                    t.Pos = p;
                    if (exec)
                    {
                        StartNote(t, c, vel, len);
                        if (t.NoteWait && len > 0) { t.Wait = len; return true; }
                    }
                    continue;
                }
                switch (c)
                {
                    case 0x80: { int n = Arg(() => ReadVar(_cmd, ref p)); t.Pos = p; if (exec && n > 0) { t.Wait = n; return true; } continue; }
                    case 0x81: { int n = Arg(() => ReadVar(_cmd, ref p)); t.Pos = p; if (exec) t.Program = n; continue; }
                    case 0x93:
                    {
                        int n = U8(_cmd, ref p), off = U24(_cmd, ref p); t.Pos = p;
                        if (exec && n < 16 && n > 0) tracks[n] = new Track { Pos = off };
                        continue;
                    }
                    case 0x94:
                    {
                        int off = U24(_cmd, ref p);
                        if (!exec) { t.Pos = p; continue; }
                        if (off <= t.Pos) t.BackJumps++;
                        t.Pos = off;
                        continue;
                    }
                    case 0x95: { int off = U24(_cmd, ref p); if (exec) { t.Calls.Push(p); t.Pos = off; } else t.Pos = p; continue; }
                    case 0xFD: { t.Pos = t.Calls.Count > 0 ? t.Calls.Pop() : p; if (t.Calls.Count == 0 && t.Pos == p) return false; continue; }
                    case 0xD4: { int n = Arg(() => U8(_cmd, ref p)); t.Pos = p; if (exec) t.Loops.Push((p, n)); continue; }
                    case 0xFC:
                    {
                        t.Pos = p;
                        if (!exec || t.Loops.Count == 0) continue;
                        var (start, count) = t.Loops.Pop();
                        if (count == 0) { t.BackJumps++; t.Loops.Push((start, 0)); t.Pos = start; continue; }
                        if (count > 1) { t.Loops.Push((start, count - 1)); t.Pos = start; }
                        continue;
                    }
                    case 0xFE: U16(_cmd, ref p); t.Pos = p; continue;
                    case 0xFF: t.Pos = p; return false;
                    case 0xE1: { int v = Arg(() => U16(_cmd, ref p)); t.Pos = p; if (exec) tempo = Math.Max(1, v); continue; }
                    case 0xE0: case 0xE3: Arg(() => U16(_cmd, ref p)); t.Pos = p; continue;
                    case >= 0xB0 and <= 0xBD:
                    {
                        int i = U8(_cmd, ref p) & 31;
                        int v = (short)Arg(() => U16(_cmd, ref p));
                        t.Pos = p;
                        if (!exec) continue;
                        switch (c)
                        {
                            case 0xB0: _vars[i] = (short)v; break;
                            case 0xB1: _vars[i] += (short)v; break;
                            case 0xB2: _vars[i] -= (short)v; break;
                            case 0xB3: _vars[i] *= (short)v; break;
                            case 0xB4: if (v != 0) _vars[i] /= (short)v; break;
                            case 0xB5: _vars[i] = (short)(v >= 0 ? _vars[i] << v : _vars[i] >> -v); break;
                            case 0xB6: _vars[i] = (short)_rnd.Next(Math.Min(0, v), Math.Max(0, v) + 1); break;
                            case 0xB8: t.Flag = _vars[i] == v; break;
                            case 0xB9: t.Flag = _vars[i] >= v; break;
                            case 0xBA: t.Flag = _vars[i] > v; break;
                            case 0xBB: t.Flag = _vars[i] <= v; break;
                            case 0xBC: t.Flag = _vars[i] < v; break;
                            case 0xBD: t.Flag = _vars[i] != v; break;
                        }
                        continue;
                    }
                    case >= 0xC0 and <= 0xD6:
                    {
                        int v = Arg(() => U8(_cmd, ref p));
                        t.Pos = p;
                        if (!exec) continue;
                        switch (c)
                        {
                            case 0xC0: t.Pan = v; break;
                            case 0xC1: t.Vol = v; break;
                            case 0xC2: master = v; break;
                            case 0xC3: t.Transpose = (sbyte)v; break;
                            case 0xC4: t.Bend = (sbyte)v; break;
                            case 0xC5: t.BendRange = v; break;
                            case 0xC6: t.Priority = v; break;
                            case 0xC7: t.NoteWait = v != 0; break;
                            case 0xD0: t.Attack = v; break;
                            case 0xD1: t.Decay = v; break;
                            case 0xD2: t.Sustain = v; break;
                            case 0xD3: t.Release = v; break;
                            case 0xD5: t.Expr = v; break;
                        }
                        continue;
                    }
                    default:
                        return false; // unknown command: stop this track rather than guess
                }
            }
            return false;
        }

        for (int update = 0; update < maxUpdates; update++)
        {
            // 1. sequencer ticks
            tempoCounter += tempo;
            while (tempoCounter >= 240)
            {
                tempoCounter -= 240;
                for (int i = 0; i < 16; i++)
                {
                    var t = tracks[i];
                    if (t == null || !t.Alive) continue;
                    if (t.Wait > 0) t.Wait--;
                    if (t.Wait == 0 && !Step(t)) t.Alive = false;
                }
                foreach (var v in voices)
                    if (v.Remaining > 0 && --v.Remaining == 0 && v.Phase != 3) v.Phase = 3;
            }
            if (fadeLeft < 0 && tracks[0] is { } t0 && t0.BackJumps >= loops) fadeLeft = fadeTotal;
            if (fadeLeft == 0) break;
            if (fadeLeft > 0) fadeLeft--;
            bool anyTrack = tracks.Any(t => t is { Alive: true });
            if (!anyTrack && voices.Count == 0) break;

            // 2. envelopes
            foreach (var v in voices)
            {
                switch (v.Phase)
                {
                    case 0:
                        v.Ampl = (int)((long)v.AttackRate * v.Ampl / 256);
                        if (v.Ampl >= -128 || v.AttackRate == 0) { v.Ampl = 0; v.Phase = 1; }
                        break;
                    case 1:
                        v.Ampl -= v.DecayRate;
                        if (v.Ampl <= v.SustainLevel) { v.Ampl = v.SustainLevel; v.Phase = 2; }
                        break;
                    case 3:
                        v.Ampl -= v.ReleaseRate;
                        if (v.Ampl <= -11520) v.Done = true;
                        break;
                }
                if (v.Phase == 2 && v.SustainLevel <= -11520) v.Done = true;
            }
            voices.RemoveAll(v => v.Done);

            // 3. mix this slice
            double want = samplesPerUpdate + carry;
            int n = (int)want;
            carry = want - n;
            double fade = fadeLeft >= 0 ? fadeLeft / (double)fadeTotal : 1;
            var mixL = new double[n];
            var mixR = new double[n];
            foreach (var v in voices)
            {
                var t = v.Track;
                int db = v.Ampl + Db128(v.Vel) + Db128(t.Vol) + Db128(t.Expr) + Db128(master) + Db128(_seqVolume);
                double gain = Math.Pow(10, db / 128.0 / 20.0) * fade;
                if (gain < 1e-5) continue;
                int pan = Math.Clamp(t.Pan + v.Pan - 64, 0, 127);
                double gl = gain * Math.Cos(pan / 127.0 * Math.PI / 2), gr = gain * Math.Sin(pan / 127.0 * Math.PI / 2);
                double semis = v.Key - v.BaseKey + t.Bend * t.BendRange / 127.0;
                double ratio = Math.Pow(2, semis / 12.0);
                for (int i = 0; i < n; i++)
                {
                    double s;
                    if (v.Kind == 1)
                    {
                        var w = v.Wave!;
                        int ip = (int)v.Pos;
                        if (ip >= w.Length)
                        {
                            if (!v.Loop || w.Length - v.LoopStart <= 0) { v.Done = true; break; }
                            v.Pos = v.LoopStart + (v.Pos - w.Length) % (w.Length - v.LoopStart);
                            ip = (int)v.Pos;
                        }
                        s = w[ip] / 32768.0;
                        v.Pos += v.Step * ratio;
                    }
                    else if (v.Kind == 2)
                    {
                        double freq = 440 * ratio * Math.Pow(2, (v.BaseKey - 69) / 12.0);
                        v.Pos = (v.Pos + freq / OutRate) % 1.0;
                        s = v.Pos * 8 < v.Duty + 1 ? 0.5 : -0.5;
                    }
                    else
                    {
                        double freq = 440 * ratio * 8;
                        v.Pos += freq / OutRate;
                        while (v.Pos >= 1)
                        {
                            v.Pos -= 1;
                            int bit = (v.Lfsr ^ (v.Lfsr >> 1)) & 1;
                            v.Lfsr = (v.Lfsr >> 1) | (bit << 14);
                        }
                        s = (v.Lfsr & 1) != 0 ? 0.4 : -0.4;
                    }
                    mixL[i] += s * gl;
                    mixR[i] += s * gr;
                }
            }
            voices.RemoveAll(v => v.Done);
            for (int i = 0; i < n; i++)
            {
                left.Add((short)Math.Clamp(mixL[i] * 32767, -32768, 32767));
                right.Add((short)Math.Clamp(mixR[i] * 32767, -32768, 32767));
            }
        }
        return (left.ToArray(), right.ToArray());
    }
}
