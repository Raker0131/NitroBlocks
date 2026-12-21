using NitroBlocks.Converters;
using NitroBlocks.Game;

namespace NitroBlocks.Library;

/// <summary>A ready-made sound in the library. It's made by code (synthesized) the first time it's needed.</summary>
public sealed record LibrarySound(string Name, string Category, int Rate, Func<Synth, float[]> Make)
{
    Audio? _audio;
    public Audio Audio => _audio ??= Synth.ToAudio(Make(new Synth(Rate)), Rate);
    public double Seconds => Audio.Length / (double)Rate;
    public GameSound MakeSound() => new() { Name = Name, Wav = AudioTools.ToWav(Audio) };
}

/// <summary>
/// The library of sounds: game sounds, instruments, drums, nature, machines and short tunes, all made by code here
/// (none is a recording from somewhere else), mono and small enough for the DS.
/// </summary>
public static class SoundLibrary
{
    public static readonly string[] Categories = { "Game", "Instruments", "Drums", "Nature", "Machines", "Tunes" };

    static IReadOnlyList<LibrarySound>? _all;
    public static IReadOnlyList<LibrarySound> All => _all ??= Make();

    static LibrarySound S(string name, string cat, Func<Synth, float[]> make, int rate = 22050) => new(name, cat, rate, make);

    static readonly string[] NoteNames = { "C", "D", "E", "F", "G", "A", "B", "C2" };
    static readonly int[] Steps = { 0, 2, 4, 5, 7, 9, 11, 12 };

    static List<LibrarySound> Make()
    {
        var l = new List<LibrarySound>
        {
            // ------------------------------------------------ Game
            S("Jump", "Game", s => s.Tone(0.22, 260, 720, Wave.Square, 0.01, 0.18, 0.5)),
            S("Big Jump", "Game", s => s.Mix(s.Tone(0.35, 180, 820, Wave.Square, 0.01, 0.3, 0.45), s.Tone(0.35, 182, 826, Wave.Triangle, 0.01, 0.3, 0.4))),
            S("Coin", "Game", s => s.Seq(0.0, (988, 0.07), (1319, 0.28)).Shape(Wave.Square, 0.4)),
            S("Gem", "Game", s => s.Seq(0.0, (1568, 0.05), (2093, 0.05), (2637, 0.05), (3136, 0.25)).Shape(Wave.Sine, 0.6)),
            S("Power Up", "Game", s => s.Arp(new[] { 392, 494, 587, 784, 988, 1175, 1568 }, 0.06, Wave.Square, 0.35, last: 0.25)),
            S("Power Down", "Game", s => s.Arp(new[] { 784, 659, 523, 392, 330, 262 }, 0.08, Wave.Square, 0.35, last: 0.3)),
            S("Extra Life", "Game", s => s.Arp(new[] { 659, 784, 1319, 1047, 1175, 1568 }, 0.09, Wave.Square, 0.35, last: 0.25)),
            S("Hurt", "Game", s => s.Mix(s.Tone(0.3, 420, 90, Wave.Saw, 0.0, 0.28, 0.45), s.Noise(0.12, 0.0, 0.1, 0.25, 0.4))),
            S("Laser", "Game", s => s.Tone(0.25, 1800, 220, Wave.Square, 0.0, 0.24, 0.4)),
            S("Shoot", "Game", s => s.Mix(s.Noise(0.18, 0.0, 0.16, 0.6, 0.5), s.Tone(0.1, 600, 120, Wave.Square, 0.0, 0.1, 0.3))),
            S("Explosion", "Game", s => s.Mix(s.Noise(1.2, 0.0, 1.15, 0.9, 0.08), s.Tone(0.5, 110, 35, Wave.Sine, 0.0, 0.45, 0.7))),
            S("Small Boom", "Game", s => s.Mix(s.Noise(0.45, 0.0, 0.42, 0.9, 0.15), s.Tone(0.3, 160, 50, Wave.Sine, 0.0, 0.28, 0.6))),
            S("Hit", "Game", s => s.Mix(s.Noise(0.08, 0.0, 0.07, 0.7, 0.4), s.Tone(0.1, 220, 90, Wave.Square, 0.0, 0.09, 0.4))),
            S("Bounce", "Game", s => s.Tone(0.25, 150, 420, Wave.Sine, 0.0, 0.24, 0.8, wobble: 18)),
            S("Boing", "Game", s => s.Tone(0.6, 120, 300, Wave.Triangle, 0.0, 0.58, 0.8, wobble: 9)),
            S("Pop", "Game", s => s.Tone(0.08, 400, 1300, Wave.Sine, 0.0, 0.07, 0.9)),
            S("Click", "Game", s => s.Mix(s.Noise(0.02, 0.0, 0.02, 0.4, 0.9), s.Tone(0.03, 1800, 1500, Wave.Square, 0.0, 0.03, 0.2))),
            S("Select", "Game", s => s.Seq(0.0, (880, 0.05), (1320, 0.09)).Shape(Wave.Square, 0.35)),
            S("Back", "Game", s => s.Seq(0.0, (1320, 0.05), (880, 0.09)).Shape(Wave.Square, 0.35)),
            S("Whoosh", "Game", s => s.Noise(0.5, 0.2, 0.3, 0.5, 0.1, sweep: true)),
            S("Teleport", "Game", s => s.Mix(s.Tone(0.7, 200, 2400, Wave.Sine, 0.05, 0.6, 0.5, wobble: 30), s.Tone(0.7, 2400, 200, Wave.Triangle, 0.05, 0.6, 0.3, wobble: 25))),
            S("Pick Up", "Game", s => s.Seq(0.0, (660, 0.06), (990, 0.12)).Shape(Wave.Triangle, 0.6)),
            S("Splash", "Game", s => s.Mix(s.Noise(0.6, 0.0, 0.58, 0.8, 0.2), s.Tone(0.15, 900, 300, Wave.Sine, 0.0, 0.14, 0.3))),
            S("Ready Beep", "Game", s => s.Tone(0.18, 660, 660, Wave.Square, 0.0, 0.17, 0.35)),
            S("Go Beep", "Game", s => s.Tone(0.45, 1320, 1320, Wave.Square, 0.0, 0.44, 0.35)),
            S("Win", "Game", s => s.Arp(new[] { 523, 659, 784, 1047, 784, 1047 }, 0.1, Wave.Square, 0.35, last: 0.4)),
            S("Lose", "Game", s => s.Mix(s.Arp(new[] { 392, 370, 349, 330 }, 0.22, Wave.Triangle, 0.6, last: 0.6, vibrato: true))),
            S("Error", "Game", s => s.Seq(0.03, (180, 0.14), (180, 0.22)).Shape(Wave.Square, 0.35)),

            // ------------------------------------------------ Drums
            S("Kick", "Drums", s => s.Tone(0.35, 150, 40, Wave.Sine, 0.0, 0.34, 1.0, fast: true)),
            S("Snare", "Drums", s => s.Mix(s.Noise(0.22, 0.0, 0.21, 0.75, 0.6), s.Tone(0.12, 220, 160, Wave.Triangle, 0.0, 0.11, 0.5))),
            S("Hi-Hat", "Drums", s => s.Noise(0.06, 0.0, 0.06, 0.6, 0.95)),
            S("Open Hi-Hat", "Drums", s => s.Noise(0.35, 0.0, 0.34, 0.55, 0.95)),
            S("Clap", "Drums", s => s.Clap()),
            S("High Tom", "Drums", s => s.Tone(0.3, 300, 180, Wave.Sine, 0.0, 0.29, 0.9, fast: true)),
            S("Low Tom", "Drums", s => s.Tone(0.4, 160, 90, Wave.Sine, 0.0, 0.39, 0.9, fast: true)),
            S("Crash", "Drums", s => s.Noise(1.4, 0.0, 1.38, 0.6, 0.85)),
            S("Cowbell", "Drums", s => s.Mix(s.Tone(0.3, 587, 587, Wave.Square, 0.0, 0.29, 0.3, fast: true), s.Tone(0.3, 845, 845, Wave.Square, 0.0, 0.29, 0.3, fast: true))),
            S("Shaker", "Drums", s => s.Noise(0.12, 0.04, 0.08, 0.5, 0.9)),
            S("Wood Block", "Drums", s => s.Tone(0.08, 1200, 1100, Wave.Sine, 0.0, 0.08, 0.8, fast: true)),
            S("Drum Beat", "Drums", s => s.Beat(), 16000),

            // ------------------------------------------------ Nature
            S("Rain", "Nature", s => s.Rain(4.0), 16000),
            S("Wind", "Nature", s => s.Wind(4.0), 16000),
            S("Waves", "Nature", s => s.Waves(5.0), 16000),
            S("Thunder", "Nature", s => s.Mix(s.Noise(2.5, 0.05, 2.4, 0.95, 0.03), s.Noise(0.3, 0.0, 0.28, 0.6, 0.3)), 16000),
            S("Bird Chirp", "Nature", s => s.Chirps(3, 2600, 3600)),
            S("Crickets", "Nature", s => s.Crickets(3.0), 16000),
            S("Drip", "Nature", s => s.Tone(0.12, 900, 1900, Wave.Sine, 0.0, 0.11, 0.8)),
            S("Bubbles", "Nature", s => s.Bubbles(1.2)),
            S("Fire Crackle", "Nature", s => s.Crackle(3.0), 16000),

            // ------------------------------------------------ Machines
            S("Alarm", "Machines", s => s.Alarm(2.0)),
            S("Siren", "Machines", s => s.Tone(2.4, 600, 600, Wave.Triangle, 0.05, 0.2, 0.6, wobble: 0.6, wobbleDepth: 0.35), 16000),
            S("Engine", "Machines", s => s.Engine(2.5), 16000),
            S("Robot Beeps", "Machines", s => s.Seq(0.02, (1200, 0.07), (800, 0.07), (1500, 0.07), (600, 0.1), (1100, 0.12)).Shape(Wave.Square, 0.3)),
            S("Phone Ring", "Machines", s => s.Ring(2.0)),
            S("Door Bell", "Machines", s => s.Mix(s.Bell(0.0, 659, 1.2), s.Bell(0.45, 523, 1.4))),
            S("Tick Tock", "Machines", s => s.TickTock(2.0)),
            S("Zap", "Machines", s => s.Mix(s.Tone(0.3, 80, 80, Wave.Saw, 0.0, 0.28, 0.5, wobble: 50), s.Noise(0.3, 0.0, 0.28, 0.4, 0.7))),
            S("Power On", "Machines", s => s.Tone(0.8, 60, 900, Wave.Saw, 0.1, 0.4, 0.45)),
            S("Power Off", "Machines", s => s.Tone(0.8, 900, 40, Wave.Saw, 0.0, 0.6, 0.45)),

            // ------------------------------------------------ Tunes
            S("Level Start", "Tunes", s => s.Tune(150, "C5:1 E5:1 G5:1 C6:3 G5:1 C6:4", Wave.Square)),
            S("Victory", "Tunes", s => s.Tune(160, "G4:1 C5:1 E5:1 G5:2 E5:1 G5:5", Wave.Square, bass: "C3:4 C3:4 G3:4")),
            S("Game Over", "Tunes", s => s.Tune(90, "G4:2 F#4:2 F4:2 E4:6", Wave.Triangle, bass: "C3:6 C2:6")),
            S("Secret Found", "Tunes", s => s.Tune(220, "G5:1 F#5:1 D#5:1 A4:1 G#4:1 E5:1 G#5:1 C6:4", Wave.Square)),
            S("Fanfare", "Tunes", s => s.Tune(140, "C5:1 C5:1 C5:1 C5:3 G#4:3 A#4:3 C5:2 A#4:1 C5:6", Wave.Saw)),
            S("Happy Loop", "Tunes", s => s.Tune(132, "C5:2 E5:2 G5:2 E5:2 F5:2 A5:2 G5:4 E5:2 D5:2 C5:2 D5:2 E5:4 C5:4", Wave.Square, bass: "C3:4 C3:4 F3:4 C3:4 G2:4 G2:4 C3:8", loop: true), 16000),
            S("Spooky Loop", "Tunes", s => s.Tune(100, "A4:2 C5:2 D#5:2 D5:2 A4:2 C5:2 G#4:4 A4:2 E5:2 D#5:2 D5:2 C5:2 B4:2 A4:4", Wave.Triangle, bass: "A2:8 F2:8 A2:8 E2:8", loop: true), 16000),
            S("Chase Loop", "Tunes", s => s.Tune(168, "E5:1 E5:1 G5:1 E5:1 A5:1 G5:1 E5:1 D5:1 E5:1 E5:1 G5:1 E5:1 B5:2 A5:2 E5:1 E5:1 G5:1 E5:1 A5:1 G5:1 E5:1 D5:1 C5:2 D5:2 E5:4", Wave.Square, bass: "E2:2 E3:2 E2:2 E3:2 E2:2 E3:2 E2:2 E3:2 C2:2 C3:2 D2:2 D3:2 E2:2 E3:2 E2:2 E3:2", loop: true), 16000),
            S("Calm Loop", "Tunes", s => s.Tune(84, "E5:2 D5:1 C5:1 D5:2 G4:2 C5:2 B4:1 A4:1 G4:4 E5:2 D5:1 C5:1 D5:2 E5:2 C5:8", Wave.Sine, bass: "C3:4 G2:4 A2:4 E2:4 F2:4 G2:4 C3:8", loop: true), 16000),
        };
        // ------------------------------------------------ Instruments: the C major scale on each, plus a few single sounds
        foreach (var (inst, make) in new (string, Func<Synth, double, float[]>)[]
        {
            ("Piano", (s, f) => s.Piano(f, 1.4)),
            ("Pluck", (s, f) => s.Pluck(f, 1.2)),
            ("Bell", (s, f) => s.Bell(0.0, f * 2, 1.6)),
            ("Marimba", (s, f) => s.Marimba(f * 2, 0.8)),
        })
            for (int i = 0; i < NoteNames.Length; i++)
            {
                double f = 261.63 * Math.Pow(2, Steps[i] / 12.0);
                l.Add(S($"{inst} {NoteNames[i]}", "Instruments", s => make(s, f)));
            }
        l.Add(S("Organ", "Instruments", s => s.Organ(261.63, 1.2)));
        l.Add(S("Synth Lead", "Instruments", s => s.Tone(1.0, 523.25, 523.25, Wave.Saw, 0.02, 0.3, 0.35, wobble: 5.5, wobbleDepth: 0.012)));
        l.Add(S("Bass", "Instruments", s => s.Tone(0.8, 65.4, 65.4, Wave.Saw, 0.01, 0.6, 0.6, fast: true)));
        l.Add(S("Strings", "Instruments", s => s.Mix(s.Tone(1.5, 261.63, 261.63, Wave.Saw, 0.3, 0.6, 0.25, wobble: 5, wobbleDepth: 0.008), s.Tone(1.5, 329.6, 329.6, Wave.Saw, 0.3, 0.6, 0.2, wobble: 5.3, wobbleDepth: 0.008), s.Tone(1.5, 392, 392, Wave.Saw, 0.3, 0.6, 0.2, wobble: 4.7, wobbleDepth: 0.008))));
        l.Add(S("Chord", "Instruments", s => s.Mix(s.Piano(261.63, 1.6), s.Piano(329.6, 1.6), s.Piano(392, 1.6))));
        return l;
    }
}

public enum Wave { Sine, Square, Triangle, Saw }

/// <summary>Makes sounds from waves and noise. Lengths are in seconds, volumes from 0 to 1.</summary>
public sealed class Synth
{
    public readonly int Rate;
    uint _seed = 0x1234567;
    public Synth(int rate) => Rate = rate;

    float Rnd() { _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5; return (_seed & 0xFFFFFF) / (float)0x800000 - 1f; }

    static double W(Wave w, double ph)
    {
        ph -= Math.Floor(ph);
        return w switch
        {
            Wave.Sine => Math.Sin(ph * Math.PI * 2),
            Wave.Square => ph < 0.5 ? 0.8 : -0.8,
            Wave.Triangle => ph < 0.5 ? ph * 4 - 1 : 3 - ph * 4,
            _ => ph * 2 - 1,
        };
    }

    /// <summary>Loudness at time t: up in attack, then down to nothing over the rest (fast: drops sooner).</summary>
    static double Env(double t, double len, double attack, double decay, bool fast)
    {
        if (t < attack) return t / attack;
        double r = Math.Clamp((t - attack) / Math.Max(1e-4, decay), 0, 1);
        double k = fast ? Math.Pow(1 - r, 3) : 1 - r * r;
        if (t > len - 0.004) k *= Math.Max(0, (len - t) / 0.004);
        return k;
    }

    /// <summary>A tone sliding from f0 to f1, with an optional wobble (vibrato, how many times a second and how much).</summary>
    public float[] Tone(double len, double f0, double f1, Wave w, double attack, double decay, double vol, double wobble = 0, double wobbleDepth = 0.12, bool fast = false)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, f = f0 * Math.Pow(f1 / f0, t / len);
            if (wobble > 0) f *= 1 + wobbleDepth * Math.Sin(t * wobble * Math.PI * 2);
            ph += f / Rate;
            o[i] = (float)(W(w, ph) * Env(t, len, attack, decay, fast) * vol);
        }
        return o;
    }

    /// <summary>Noise; bright 0 (a low rumble) to 1 (a hiss). sweep: brightness goes up and down, like something rushing past.</summary>
    public float[] Noise(double len, double attack, double decay, double vol, double bright, bool sweep = false)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        double lp = 0, prev = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, b = sweep ? 0.05 + 0.6 * Math.Sin(Math.PI * t / len) : bright;
            double x = Rnd();
            lp += (x - lp) * Math.Clamp(b * b + 0.01, 0, 1);
            double v = b > 0.8 ? x - prev * 0.95 : lp * (1.2 + (1 - b) * 2);
            prev = x;
            o[i] = (float)(v * Env(t, len, attack, decay, false) * vol);
        }
        return o;
    }

    /// <summary>Notes one after another (frequency, seconds), with a small gap; Shape then gives them a wave.</summary>
    public Notes Seq(double gap, params (double F, double Len)[] notes) => new(this, gap, notes);

    public sealed class Notes
    {
        readonly Synth _s; readonly double _gap; readonly (double F, double Len)[] _n;
        public Notes(Synth s, double gap, (double, double)[] n) { _s = s; _gap = gap; _n = n; }
        public float[] Shape(Wave w, double vol) => _s.Join(_n.Select(x => _s.Pad(_s.Tone(x.Len, x.F, x.F, w, 0.003, x.Len, vol), _gap)).ToArray());
    }

    public float[] Arp(int[] freqs, double each, Wave w, double vol, double last = 0.2, bool vibrato = false) =>
        Join(freqs.Select((f, i) => Tone(i == freqs.Length - 1 ? last : each, f, f, w, 0.003, i == freqs.Length - 1 ? last : each * 1.6, vol, wobble: vibrato && i == freqs.Length - 1 ? 6 : 0, wobbleDepth: 0.02)).ToArray());

    public float[] Pad(float[] a, double gap) { var o = new float[a.Length + (int)(gap * Rate)]; a.CopyTo(o, 0); return o; }
    public float[] Join(params float[][] parts) => parts.SelectMany(p => p).ToArray();

    /// <summary>Plays the parts at the same time.</summary>
    public float[] Mix(params float[][] parts)
    {
        var o = new float[parts.Max(p => p.Length)];
        foreach (var p in parts) for (int i = 0; i < p.Length; i++) o[i] += p[i];
        return o;
    }

    float[] At(float[] into, float[] what, double t, double vol = 1)
    {
        int s = (int)(t * Rate);
        for (int i = 0; i < what.Length && s + i < into.Length; i++) into[s + i] += (float)(what[i] * vol);
        return into;
    }

    // ------------------------------------------------ instruments

    public float[] Piano(double f, double len)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, v = 0;
            for (int h = 1; h <= 6; h++) v += Math.Sin(2 * Math.PI * f * h * 1.0007 * t) * Math.Exp(-t * (2.2 + h * 1.3)) / (h * 0.9);
            o[i] = (float)(v * 0.45 * Math.Min(1, t / 0.004) * Math.Min(1, (len - t) / 0.02));
        }
        return o;
    }

    /// <summary>A plucked string (a short noise burst that rings in a loop).</summary>
    public float[] Pluck(double f, double len)
    {
        int n = (int)(len * Rate), p = Math.Max(2, (int)(Rate / f));
        var buf = new float[p];
        for (int i = 0; i < p; i++) buf[i] = Rnd() * 0.6f;
        var o = new float[n];
        for (int i = 0; i < n; i++)
        {
            int k = i % p;
            float v = buf[k];
            buf[k] = 0.996f * 0.5f * (v + buf[(k + 1) % p]);
            o[i] = v * (float)Math.Min(1, (len - i / (double)Rate) / 0.03);
        }
        return o;
    }

    public float[] Bell(double start, double f, double len)
    {
        int n = (int)((start + len) * Rate);
        var o = new float[n];
        double[] ratio = { 1, 2.76, 5.4, 8.93 }, amp = { 1, 0.5, 0.3, 0.15 };
        for (int i = (int)(start * Rate); i < n; i++)
        {
            double t = i / (double)Rate - start, v = 0;
            for (int h = 0; h < 4; h++) v += Math.Sin(2 * Math.PI * f * ratio[h] * t) * amp[h] * Math.Exp(-t * (2.5 + h * 2));
            o[i] = (float)(v * 0.4 * Math.Min(1, t / 0.002) * Math.Min(1, (start + len - i / (double)Rate) / 0.02));
        }
        return o;
    }

    public float[] Marimba(double f, double len)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            o[i] = (float)((Math.Sin(2 * Math.PI * f * t) * Math.Exp(-t * 7) + 0.4 * Math.Sin(2 * Math.PI * f * 4 * t) * Math.Exp(-t * 30)) * 0.6 * Math.Min(1, t / 0.002));
        }
        return o;
    }

    public float[] Organ(double f, double len)
    {
        var o = Mix(Tone(len, f, f, Wave.Sine, 0.02, 0.15, 0.4), Tone(len, f * 2, f * 2, Wave.Sine, 0.02, 0.15, 0.25), Tone(len, f * 3, f * 3, Wave.Sine, 0.02, 0.15, 0.15), Tone(len, f * 4, f * 4, Wave.Sine, 0.02, 0.15, 0.1));
        int hold = (int)((len - 0.15) * Rate);
        for (int i = 0; i < hold && i < o.Length; i++) { double t = i / (double)Rate; o[i] = (float)((Math.Sin(2 * Math.PI * f * t) * 0.4 + Math.Sin(4 * Math.PI * f * t) * 0.25 + Math.Sin(6 * Math.PI * f * t) * 0.15 + Math.Sin(8 * Math.PI * f * t) * 0.1) * Math.Min(1, t / 0.02)); }
        return o;
    }

    // ------------------------------------------------ drums and noises

    public float[] Clap()
    {
        var o = new float[(int)(0.3 * Rate)];
        foreach (var t in new[] { 0.0, 0.012, 0.024 }) At(o, Noise(0.02, 0.0, 0.02, 0.6, 0.7), t);
        return At(o, Noise(0.25, 0.0, 0.24, 0.6, 0.7), 0.036);
    }

    public float[] Beat()
    {
        double beat = 60.0 / 110 / 2;
        var o = new float[(int)(beat * 16 * Rate)];
        float[] kick = Tone(0.3, 150, 40, Wave.Sine, 0.0, 0.29, 1.0, fast: true), snare = Mix(Noise(0.2, 0.0, 0.19, 0.7, 0.6), Tone(0.1, 220, 160, Wave.Triangle, 0.0, 0.1, 0.4)), hat = Noise(0.05, 0.0, 0.05, 0.35, 0.95);
        for (int i = 0; i < 16; i++)
        {
            if (i % 8 == 0 || i % 8 == 5) At(o, kick, i * beat);
            if (i % 4 == 2) At(o, snare, i * beat);
            At(o, hat, i * beat);
        }
        return o;
    }

    public float[] Rain(double len)
    {
        var o = Noise(len, 0.3, len, 0.35, 0.75);
        for (int i = 0; i < len * 30; i++) At(o, Noise(0.01, 0.0, 0.01, 0.3, 0.9), Math.Abs(Rnd()) * (len - 0.05), 1);
        return Hold(o, len);
    }

    public float[] Wind(double len)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        double lp = 0, lp2 = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, gust = 0.55 + 0.45 * Math.Sin(t * 1.7) * Math.Sin(t * 0.63 + 1);
            lp += (Rnd() - lp) * (0.02 + 0.05 * gust); lp2 += (lp - lp2) * 0.2;
            o[i] = (float)(lp2 * 6 * gust);
        }
        return Hold(o, len);
    }

    public float[] Waves(double len)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        double lp = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, swell = Math.Pow(0.5 + 0.5 * Math.Sin(t * Math.PI * 2 / 2.5 - 1.5), 2);
            lp += (Rnd() - lp) * (0.04 + 0.3 * swell);
            o[i] = (float)(lp * (0.4 + 2.6 * swell));
        }
        return Hold(o, len);
    }

    public float[] Chirps(int count, double lo, double hi)
    {
        var o = new float[(int)((count * 0.22 + 0.2) * Rate)];
        for (int i = 0; i < count; i++) At(o, Tone(0.09, hi, lo, Wave.Sine, 0.005, 0.08, 0.6, wobble: 40, wobbleDepth: 0.05), i * 0.22 + (i == 1 ? 0.05 : 0));
        return o;
    }

    public float[] Crickets(double len)
    {
        var o = new float[(int)(len * Rate)];
        for (double t = 0.1; t < len - 0.3; t += 0.6)
            for (int k = 0; k < 4; k++) At(o, Tone(0.03, 4400, 4400, Wave.Sine, 0.004, 0.025, 0.4, wobble: 90, wobbleDepth: 0.02), t + k * 0.045);
        return o;
    }

    public float[] Bubbles(double len)
    {
        var o = new float[(int)(len * Rate)];
        for (int i = 0; i < 9; i++) { double f = 500 + Math.Abs(Rnd()) * 900; At(o, Tone(0.07, f, f * 2.2, Wave.Sine, 0.0, 0.07, 0.6), i * (len - 0.1) / 9 + Math.Abs(Rnd()) * 0.05); }
        return o;
    }

    public float[] Crackle(double len)
    {
        var o = Noise(len, 0.2, len, 0.15, 0.08);
        for (int i = 0; i < len * 14; i++) At(o, Noise(0.006 + Math.Abs(Rnd()) * 0.01, 0.0, 0.012, 0.9, 0.85), Math.Abs(Rnd()) * (len - 0.05));
        return Hold(o, len);
    }

    public float[] Alarm(double len)
    {
        var o = new float[(int)(len * Rate)];
        for (double t = 0; t < len - 0.2; t += 0.25) At(o, Tone(0.15, 1000, 1000, Wave.Square, 0.0, 0.15, 0.35), t);
        return o;
    }

    public float[] Engine(double len)
    {
        int n = (int)(len * Rate);
        var o = new float[n];
        double ph = 0, lp = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, f = 45 + 25 * Math.Min(1, t / (len * 0.6));
            ph += f / Rate;
            lp += (Rnd() - lp) * 0.1;
            double ph1 = ph - Math.Floor(ph);
            o[i] = (float)((ph1 < 0.3 ? 0.7 : -0.25) * 0.6 + lp * 1.2) * (float)Math.Min(1, Math.Min(t / 0.1, (len - t) / 0.1));
        }
        return o;
    }

    public float[] Ring(double len)
    {
        var o = new float[(int)(len * Rate)];
        for (double t = 0; t < 1.0; t += 0.05) At(o, Mix(Tone(0.045, 1300, 1300, Wave.Sine, 0.002, 0.045, 0.35), Tone(0.045, 1600, 1600, Wave.Sine, 0.002, 0.045, 0.35)), t);
        return o;
    }

    public float[] TickTock(double len)
    {
        var o = new float[(int)(len * Rate)];
        for (int i = 0; i * 0.5 < len - 0.1; i++) At(o, Tone(0.04, i % 2 == 0 ? 2200 : 1500, i % 2 == 0 ? 2000 : 1300, Wave.Sine, 0.0, 0.04, 0.8, fast: true), i * 0.5);
        return o;
    }

    /// <summary>Fades the start and end of a long sound a little, so it can play over and over without a click.</summary>
    float[] Hold(float[] o, double len)
    {
        int f = (int)(0.05 * Rate);
        for (int i = 0; i < f && i < o.Length; i++) { o[i] *= i / (float)f; o[^(i + 1)] *= i / (float)f; }
        return o;
    }

    // ------------------------------------------------ tunes

    static double NoteFreq(string n)
    {
        int name = "C D EF G A B".IndexOf(n[0]), i = 1;
        if (n[i] == '#') { name++; i++; }
        else if (n[i] == 'b') { name--; i++; }
        int octave = n[i] - '0';
        return 440 * Math.Pow(2, (name + (octave - 4) * 12 - 9) / 12.0);
    }

    /// <summary>A tune from words like "C5:2 E5:1" (a note and how many eighth notes), with an optional bass line.</summary>
    public float[] Tune(double bpm, string melody, Wave w, string? bass = null, bool loop = false)
    {
        double eighth = 60.0 / bpm / 2;
        (double F, int Len)[] Parse(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => { var p = x.Split(':'); return (NoteFreq(p[0]), int.Parse(p[1])); }).ToArray();
        var mel = Parse(melody);
        int total = mel.Sum(m => m.Len);
        var o = new float[(int)((total * eighth + (loop ? 0 : 0.3)) * Rate)];
        double t = 0;
        foreach (var (f, len) in mel)
        {
            double d = len * eighth;
            At(o, Tone(d * 0.95, f, f, w, 0.005, d * 0.95, w == Wave.Sine ? 0.5 : 0.28, wobble: len >= 4 ? 5.5 : 0, wobbleDepth: 0.01), t);
            t += d;
        }
        if (bass != null)
        {
            t = 0;
            foreach (var (f, len) in Parse(bass))
            {
                double d = len * eighth;
                if (t >= total * eighth) break;
                At(o, Tone(Math.Min(d, total * eighth - t) * 0.9, f, f, Wave.Triangle, 0.005, d * 0.9, 0.45), t);
                t += d;
            }
        }
        return o;
    }

    /// <summary>
    /// Makes a sound from samples, as 16-bit mono: loudest part at 90 %, but buzzy sounds (that are loud all the way
    /// through) a bit lower so every sound in the library is about as loud as the others. It starts and ends softly
    /// (2 ms), so there's no click.
    /// </summary>
    public static Audio ToAudio(float[] s, int rate)
    {
        float peak = 1e-6f;
        double sum = 0;
        foreach (var v in s) { peak = Math.Max(peak, Math.Abs(v)); sum += v * v; }
        double rms = Math.Sqrt(sum / Math.Max(1, s.Length)) / peak * 0.9;
        float k = 0.9f / peak * 32767 * (float)(rms > 0.32 ? 0.32 / rms : 1);
        int fade = Math.Min(s.Length / 2, rate / 500);
        for (int i = 0; i < fade; i++) { s[i] *= i / (float)fade; s[^(i + 1)] *= i / (float)fade; }
        var o = new short[s.Length];
        for (int i = 0; i < s.Length; i++) o[i] = (short)Math.Clamp(s[i] * k, -32767, 32767);
        return new Audio(new[] { o }, rate);
    }
}
