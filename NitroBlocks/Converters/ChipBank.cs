using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>
/// NitroBlocks' built-in instruments: small made-up waves (sine, triangle, saw), the DS's own square-wave
/// channels, and a synthesized drum kit. Every General MIDI instrument number is mapped to one of them.
/// </summary>
public static class ChipBank
{
    const int Sine = 0, Triangle = 1, Saw = 2, Kick = 3, Snare = 4, HatClosed = 5, HatOpen = 6, Crash = 7, Tom = 8;
    const int CycleRate = 440 * 32; // one 32-sample cycle at this rate = A4 (key 69)

    public static readonly string[] Families =
    {
        "Piano", "Bells", "Organ", "Guitar", "Bass", "Strings", "Ensemble", "Brass",
        "Reed", "Flute", "Synth lead", "Synth pad", "Synth effects", "World", "Percussion", "Sound effects",
    };

    static short[] Cycle(Func<double, double> f) => Enumerable.Range(0, 32).Select(i => (short)Math.Round(f(i / 32.0) * 26000)).ToArray();

    static short[] Synth(int rate, double seconds, Func<double, double> f)
    {
        int n = (int)(rate * seconds);
        return Enumerable.Range(0, n).Select(i => (short)Math.Clamp(Math.Round(f(i / (double)rate) * 30000), -32768, 32767)).ToArray();
    }

    public static List<NWave> Waves()
    {
        var rnd = new Random(7);
        double Noise() => rnd.NextDouble() * 2 - 1;
        const int DrumRate = 16384;
        double hp = 0, prev = 0;
        double HighPass(double x) { hp = 0.85 * (hp + x - prev); prev = x; return hp; }

        var list = new List<NWave>
        {
            NWave.Encode(Cycle(t => Math.Sin(t * 2 * Math.PI)), CycleRate, NWave.Pcm16, true, 0),
            NWave.Encode(Cycle(t => t < 0.5 ? t * 4 - 1 : 3 - t * 4), CycleRate, NWave.Pcm16, true, 0),
            NWave.Encode(Cycle(t => 1 - 2 * t), CycleRate, NWave.Pcm16, true, 0),
        };
        double phase = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 0.35, t =>
        {
            double f = 45 + 120 * Math.Exp(-t * 28);
            phase += f / DrumRate;
            return Math.Sin(phase * 2 * Math.PI) * Math.Exp(-t * 9);
        }), DrumRate, NWave.Adpcm, false));
        phase = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 0.25, t =>
        {
            phase += 190.0 / DrumRate;
            return (0.55 * Noise() + 0.45 * Math.Sin(phase * 2 * Math.PI) * Math.Exp(-t * 30)) * Math.Exp(-t * 16);
        }), DrumRate, NWave.Adpcm, false));
        hp = prev = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 0.07, t => HighPass(Noise()) * Math.Exp(-t * 60)), DrumRate, NWave.Adpcm, false));
        hp = prev = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 0.35, t => HighPass(Noise()) * Math.Exp(-t * 9)), DrumRate, NWave.Adpcm, false));
        hp = prev = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 1.2, t => (0.7 * HighPass(Noise()) + 0.3 * Noise()) * Math.Exp(-t * 3.2)), DrumRate, NWave.Adpcm, false));
        phase = 0;
        list.Add(NWave.Encode(Synth(DrumRate, 0.4, t =>
        {
            double f = 110 * (1 + 0.6 * Math.Exp(-t * 18));
            phase += f / DrumRate;
            return Math.Sin(phase * 2 * Math.PI) * Math.Exp(-t * 8);
        }), DrumRate, NWave.Adpcm, false));
        return list;
    }

    static NRegion Pcm(int wave, int baseKey, int a, int d, int s, int r) => new(0, 127, NInstrument.Pcm, wave, 0, baseKey, a, d, s, r, 64);
    static NRegion Square(int duty, int a, int d, int s, int r) => new(0, 127, NInstrument.Psg, duty, 0, 69, a, d, s, r, 64);

    /// <summary>The sound used for each instrument family (8 General MIDI instruments per family).</summary>
    static NRegion ForFamily(int family) => family switch
    {
        0 => Pcm(Triangle, 69, 127, 100, 80, 105),    // piano
        1 => Pcm(Sine, 69, 127, 95, 40, 100),         // bells
        2 => Square(3, 127, 127, 120, 115),           // organ
        3 => Pcm(Saw, 69, 127, 98, 70, 108),          // guitar
        4 => Pcm(Triangle, 69, 127, 110, 100, 112),   // bass
        5 => Pcm(Saw, 69, 118, 127, 115, 106),        // strings
        6 => Pcm(Saw, 69, 112, 127, 110, 104),        // ensemble
        7 => Square(1, 122, 120, 110, 112),           // brass
        8 => Square(0, 124, 120, 108, 112),           // reed
        9 => Pcm(Sine, 69, 120, 127, 120, 110),       // flute
        10 => Square(3, 127, 127, 118, 114),          // lead
        11 => Pcm(Triangle, 69, 112, 120, 100, 102),  // pad
        12 => Pcm(Saw, 69, 115, 110, 90, 104),        // fx
        13 => Pcm(Saw, 69, 127, 104, 60, 108),        // world (plucked)
        14 => Pcm(Sine, 69, 127, 88, 0, 110),         // percussive
        _ => new(0, 127, NInstrument.Noise, 0, 0, 69, 127, 100, 60, 110, 64),
    };

    static NInstrument DrumKit()
    {
        var kit = new NInstrument { Type = NInstrument.DrumSet };
        for (int key = 27; key <= 87; key++)
        {
            var (wave, baseKey) = key switch
            {
                35 or 36 => (Kick, key),
                37 or 38 or 39 or 40 => (Snare, key),
                42 or 44 => (HatClosed, key),
                46 or 51 or 53 or 59 => (HatOpen, key),
                49 or 52 or 55 or 57 => (Crash, key),
                41 or 43 or 45 or 47 or 48 or 50 => (Tom, 45),
                _ => (HatClosed, key),
            };
            kit.Regions.Add(new NRegion(key, key, NInstrument.Pcm, wave, 0, baseKey, 127, 127, 127, 118, key is 42 or 44 or 46 ? 50 : 64));
        }
        return kit;
    }

    /// <summary>129 instruments: General MIDI 0–127, then the drum kit as 128.</summary>
    public static List<NInstrument?> Instruments()
    {
        var list = new List<NInstrument?>();
        for (int p = 0; p < 128; p++)
        {
            var ins = new NInstrument { Type = ForFamily(p / 8).Type };
            ins.Regions.Add(ForFamily(p / 8));
            list.Add(ins);
        }
        list.Add(DrumKit());
        return list;
    }

    public static byte[] BuildBank() => Sbnk.Build(Instruments());
    public static byte[] BuildWaves() => Swar.Build(Waves());
}
