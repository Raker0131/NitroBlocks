using System.IO;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>The microphone: made-up sounds go into the emulator's microphone, and the game has to understand them.</summary>
static partial class SelfTestGame
{
    /// <summary>Sounds at certain times, with the quiet hiss that every microphone has.</summary>
    sealed class FakeMic
    {
        readonly List<(double At, float[] Data, int Rate)> _sounds = new();
        readonly Random _rnd = new(3);
        public double Hiss = 0.003;
        public Func<double, double>? Tone;
        public void Play(double at, float[] d, int rate = 16000) => _sounds.Add((at, d, rate));
        public double At(double t)
        {
            double v = (_rnd.NextDouble() * 2 - 1) * Hiss + 0.01;
            if (Tone != null) v += Tone(t);
            foreach (var (at, d, rate) in _sounds) { double i = (t - at) * rate; if (i >= 0 && i < d.Length - 1) { int k = (int)i; v += d[k] + (d[k + 1] - d[k]) * (i - k); } }
            return v;
        }
    }

    /// <summary>Something like a spoken word: a buzzing voice through a mouth that changes its shape. Every time a bit different.</summary>
    static float[] Word((double F1, double F2, double Noise)[] parts, double voice, double seconds, double loud, Random rnd)
    {
        const int rate = 16000;
        var o = new float[(int)(seconds * rate)];
        double phase = 0;
        double[] a = new double[2], b = new double[2];
        for (int i = 0; i < o.Length; i++)
        {
            double at = (double)i / o.Length * (parts.Length - 1);
            int k = Math.Min((int)at, parts.Length - 2);
            double f = at - k;
            f = f * f * (3 - 2 * f);
            double F1 = parts[k].F1 + (parts[k + 1].F1 - parts[k].F1) * f, F2 = parts[k].F2 + (parts[k + 1].F2 - parts[k].F2) * f, n = parts[k].Noise + (parts[k + 1].Noise - parts[k].Noise) * f;
            phase += voice * (1 + 0.04 * Math.Sin(i * 0.0018)) / rate;
            double src = ((phase % 1) < 0.1 ? 1.0 : -0.11) * (1 - n) + (rnd.NextDouble() * 2 - 1) * n * 0.7;
            double Ring(double[] s, double fr, double bw) { double r = Math.Exp(-Math.PI * bw / rate), y = src + 2 * r * Math.Cos(2 * Math.PI * fr / rate) * s[0] - r * r * s[1]; s[1] = s[0]; s[0] = y; return y * (1 - r); }
            double v = Ring(a, F1, 90) + Ring(b, F2, 130) * 0.7;
            double env = Math.Min(1, Math.Min(i, o.Length - i) / (0.03 * rate));
            o[i] = (float)(v * env * loud * 2.2);
        }
        return o;
    }

    static readonly (double, double, double)[][] Vocabulary =
    {
        new (double, double, double)[] { (300, 2300, 0.1), (500, 1900, 0), (400, 2400, 0), (350, 3000, 0.9) },      // like "yes"
        new (double, double, double)[] { (250, 1200, 0), (550, 900, 0), (400, 750, 0) },                            // like "no"
        new (double, double, double)[] { (300, 3000, 1), (700, 1200, 0), (300, 1100, 0), (300, 900, 0.5) },         // like "stop"
        new (double, double, double)[] { (300, 800, 0), (800, 1300, 0), (350, 2400, 0), (300, 2600, 0) },           // like "fly"
    };

    public static void Microphone(Action<string, bool> Check)
    {
        (Rig, FakeMic) Game(bool dsi, MemoryCard? card, string[] variables, params Script[] scripts)
        {
            var r = new Rig(variables);
            foreach (var s in scripts) r.S.Scripts.Add(s);
            r.Built = GameBuilder.Build(r.P);
            var mic = new FakeMic();
            r.M = new NdsMachine { DsiMode = dsi, DsiChipReady = dsi, MessyBoot = !dsi, Card = card, Mic = mic.At, AudioEnabled = true };
            r.M.Boot(r.Built.Rom);
            return (r, mic);
        }

        foreach (bool dsi in new[] { false, true })
        {
            string on = dsi ? "DSi" : "DS";
            // ---- loudness, pitch, blowing
            var (r, mic) = Game(dsi, null, new[] { "loud", "pitch", "note", "blow", "claps" },
                Script(0, 0, B("start"), B("forever", new[] { B("setvar", "loud", B("loudness")), B("setvar", "pitch", B("pitch")), B("setvar", "note", B("pitchnote")), B("if", B("blowing"), new[] { B("changevar", "blow", 1) }) })),
                Script(0, 0, B("onabove", "loudness", 40), B("changevar", "claps", 1)));
            r.Go(120);
            Check($"mic: {on}: quiet when it's quiet ({r.Var(0)}, {r.Var(1)} Hz)", r.Var(0) < 12 && r.Var(1) == 0 && r.Var(4) == 0);
            int Words() => (int)NdsMachine.R32(r.M.MainRam, 0x3FE000 + 190 * 4);
            int from = Words();
            r.Go(60);
            Check($"mic: {on}: hears {Words() - from} times a second", Words() - from is > 8180 and < 8190 * 60 / 59);
            double worst = 0;
            string heard = "";
            foreach (double hz in new[] { 98.0, 131, 220, 261.6, 440, 587.3, 880, 1046.5, 1760 })
            {
                double ph = 0, last = r.M.Time / NdsMachine.BusClock;
                mic.Tone = t => { ph += hz * (t - last); last = t; return 0.2 * (Math.Sin(ph * 2 * Math.PI) + (hz < 300 ? 0.6 * Math.Sin(ph * 4 * Math.PI + 1) + 0.3 * Math.Sin(ph * 6 * Math.PI) : 0)); };
                r.Go(30);
                worst = Math.Max(worst, Math.Abs(12 * Math.Log2(Math.Max(1, r.Var(1)) / hz)));
                worst = Math.Max(worst, Math.Abs(r.Var(2) - (69 + 12 * Math.Log2(hz / 440))));
                heard += $" {r.Var(1):0.#}";
            }
            Check($"mic: {on}: hears how high a tone is, {worst:0.00} piano keys off at worst ({heard.Trim()} Hz)", worst < 0.2);
            Check($"mic: {on}: a loud tone is loud ({r.Var(0)}), and not blowing ({r.Var(3)})", r.Var(0) is > 35 and <= 100 && r.Var(3) == 0);
            mic.Tone = null;
            r.Go(40);
            double claps = r.Var(4);
            for (int i = 0; i < 3; i++) { var n = new Random(i); mic.Play(r.M.Time / NdsMachine.BusClock + 0.1 + i * 0.7, Enumerable.Range(0, 1200).Select(k => (float)((n.NextDouble() * 2 - 1) * Math.Exp(-k / 250.0))).ToArray()); }
            r.Go(160);
            Check($"mic: {on}: three claps start a script three times ({r.Var(4) - claps})", r.Var(4) - claps == 3 && r.Var(3) == 0);
            double brown = 0, brown2 = 0; var wind = new Random(8);
            mic.Tone = _ => { brown = brown * 0.97 + (wind.NextDouble() * 2 - 1) * 0.12; brown2 = brown2 * 0.9 + brown * 0.1; return Math.Clamp(brown2 * 1.6, -1, 1); };
            r.Go(60);
            Check($"mic: {on}: knows when somebody blows ({r.Var(3)}, loudness {r.Var(0)})", r.Var(3) > 10);
            // The buttons and the touch screen still work while it listens.
            r.M.TouchX = 77; r.M.TouchY = 100; r.M.TouchDown = true;
            r.Go(5);
            Check($"mic: {on}: the touch screen works at the same time ({NdsMachine.R32(r.M.MainRam, 0x3FE004)}: {NdsMachine.R32(r.M.MainRam, 0x3FE008)}, {NdsMachine.R32(r.M.MainRam, 0x3FE00C)})", Math.Abs((int)NdsMachine.R32(r.M.MainRam, 0x3FE008) - 77) <= 1 && Math.Abs((int)NdsMachine.R32(r.M.MainRam, 0x3FE00C) - 100) <= 1);

            // ---- recordings, also as files
            var (card, _) = MakeCard(Cards[dsi ? 0 : 4], null);
            (r, mic) = Game(dsi, card, new[] { "step", "secs" }, Script(0, 0, B("start"), B("wait", 0.2), B("recwait", 1, 2), B("setvar", "secs", B("recsecs", 1)), B("recsave", 1, "Sounds/Voice.wav"), B("recload", "Sounds/Voice.wav", 2), B("listadd", B("recsecs", 2), "out"),
                B("recstart", 3), B("wait", 0.5), B("recstop"), B("listadd", B("recsecs", 3), "out"), B("listadd", B("recsecs", 9), "out"), B("setvar", "step", 1), B("recplaywait", 2, 200), B("setvar", "step", 2)));
            mic.Tone = t => 0.1 * Math.Sin(t * 500 * 2 * Math.PI);
            var sound = new List<short>(); var buf = new short[65536];
            int played = 0;
            for (int i = 0; i < 600 && r.Var(0) < 2; i++) { r.Go(1); int n = r.M.TakeAudio(buf); if (r.Var(0) == 1) { sound.AddRange(buf.Take(n)); played++; } }
            Check($"mic: {on}: recordings have the right length ({r.Var(1):0.00} s; {string.Join(" ", r.List(1).Select(v => v.ToString("0.00")))})", Near(r.Var(1), 2, 0.1) && r.List(1) is [var l2, var l3, 0] && Near(l2, r.Var(1), 0.01) && Near(l3, 0.5, 0.06));
            var file = FatDisk.Read(card, new()).FirstOrDefault(e => e.Path == "Sounds/Voice.wav");
            var wav = file == null ? null : AudioTools.LoadWav(file.Data);
            double pitch = wav == null ? 0 : Crossings(wav.Channels[0], wav.Rate);
            Check($"mic: {on}: the .wav file opens on a PC and has the same tone ({pitch:0} Hz, {wav?.Seconds:0.00} s, {wav?.Rate} Hz)", wav != null && Math.Abs(pitch - 500) < 4 && Near(wav.Seconds, 2, 0.1));
            var left = sound.Where((_, i) => i % 2 == 0).Skip(4000).Take(20000).ToArray();
            double fast = Crossings(left, NdsMachine.SampleRate);
            Check($"mic: {on}: played twice as fast it's twice as high ({fast:0} Hz, {played} pictures long) and loud ({(left.Length > 0 ? left.Max(v => Math.Abs((int)v)) : 0)})", Math.Abs(fast - 1000) < 12 && played is > 55 and < 70 && left.Max(v => Math.Abs((int)v)) > 6000);

            // ---- taught sounds
            var rnd = new Random(11);
            var teach = new List<Block> { B("start"), B("micswitch", "on"), B("wait", 1) };
            for (int again = 0; again < 2; again++) for (int w = 1; w <= 4; w++) { teach.Add(B("teach", w)); teach.Add(B("changevar", "step", 1)); }
            teach.Add(B("savetaught")); teach.Add(B("listadd", B("worked"), "out"));
            (r, mic) = Game(dsi, card, new[] { "step", "n" }, new[] { Script(0, 0, teach.ToArray()) }.Concat(Enumerable.Range(1, 4).Select(w => Script(0, 0, B("onheard", w), B("listadd", w, "list")))).ToArray());
            float[] Say(int w) => Word(Vocabulary[w], 105 + rnd.NextDouble() * 40, 0.42 + rnd.NextDouble() * 0.16, 0.12 + rnd.NextDouble() * 0.2, rnd);
            double when = 2;
            for (int again = 0; again < 2; again++) for (int w = 0; w < 4; w++) { mic.Play(when, Say(w)); when += 1.1; }
            for (int i = 0; i < 900 && r.Var(0) < 8; i++) r.Go(1);
            Check($"mic: {on}: learned 8 examples ({r.Var(0)})", r.Var(0) == 8 && r.List(0).Length == 0);
            r.Go(60);
            var said = new List<int>();
            when = r.M.Time / NdsMachine.BusClock + 0.5;
            for (int i = 0; i < 24; i++) { int w = rnd.Next(4); said.Add(w + 1); mic.Play(when, Say(w)); when += 1.0; }
            r.Go(60 * 26);
            var got = r.List(0).Select(v => (int)v).ToList();
            int right = got.Count == said.Count ? got.Zip(said).Count(x => x.First == x.Second) : 0;
            Check($"mic: {on}: {right} of {said.Count} made-up words understood (said {string.Join("", said)}, heard {string.Join("", got)})", right >= said.Count - 1);
            mic.Play(r.M.Time / NdsMachine.BusClock + 0.3, Enumerable.Range(0, 9000).Select(i => (float)(0.3 * Math.Sin(i * 0.9) * Math.Min(1, Math.Min(i, 9000 - i) / 300.0))).ToArray());
            r.Go(90);
            Check($"mic: {on}: a whistle isn't one of the words", r.List(0).Length == got.Count);

            // Another day.
            (r, mic) = Game(dsi, card, new[] { "n" }, Script(0, 0, B("start"), B("loadtaught"), B("listadd", B("worked"), "out")), Script(0, 0, B("onheard", 3), B("changevar", "n", 1)), Script(0, 0, B("onheard", 1), B("changevar", "n", 100)));
            mic.Play(1.5, Say(2)); mic.Play(2.6, Say(2));
            r.Go(240);
            Check($"mic: {on}: taught sounds can be saved and loaded ({r.Var(0)})", r.Var(0) == 2 && r.List(1) is [1]);
        }
    }

    /// <summary>Real spoken words from a folder: v(voice)_w(word)_(number).wav. The first two or three of each are for teaching.</summary>
    public static void SpokenWords(Action<string, bool> Check, string folder, int examples, double hiss)
    {
        for (int voice = 0; File.Exists(Path.Combine(folder, $"v{voice}_w0_0.wav")); voice++)
        {
            float[] Say(int w, int k)
            {
                var a = AudioTools.Load(Path.Combine(folder, $"v{voice}_w{w}_{k}.wav"));
                return a.Channels[0].Select(v => v / 32768f * 0.35f).ToArray();
            }
            var teach = new List<Block> { B("start"), B("micswitch", "on"), B("wait", 1) };
            for (int k = 0; k < examples; k++) for (int w = 1; w <= 6; w++) { teach.Add(B("teach", w)); teach.Add(B("changevar", "step", 1)); }
            var r = new Rig("step");
            r.S.Scripts.Add(Script(0, 0, teach.ToArray()));
            for (int w = 1; w <= 6; w++) r.S.Scripts.Add(Script(0, 0, B("onheard", w), B("listadd", w, "list")));
            r.Built = GameBuilder.Build(r.P);
            var mic = new FakeMic { Hiss = hiss };
            r.M = new NdsMachine { Mic = mic.At };
            r.M.Boot(r.Built.Rom);
            double when = 2;
            for (int k = 0; k < examples; k++) for (int w = 0; w < 6; w++) { var d = Say(w, k); mic.Play(when, d); when += d.Length / 16000.0 + 0.5; }
            r.Go((int)(when * 60) + 60);
            string said = "", heard = "";
            int right = 0, wrong = 0, all = 0;
            for (int k = examples; k < 7; k++) for (int w = 0; w < 6; w++)
            {
                int before = r.List(0).Length;
                mic.Play(r.M.Time / NdsMachine.BusClock + 0.2, Say(w, k));
                r.Go(110);
                var got = r.List(0).Skip(before).Select(v => (int)v).ToArray();
                said += w + 1; heard += got.Length == 0 ? "-" : got.Length == 1 ? got[0].ToString() : "(" + string.Join("", got) + ")";
                all++; if (got is [var g] && g == w + 1) right++; else if (got.Length > 0) wrong++;
            }
            Check($"words: voice {voice}, {examples} examples, hiss {hiss}: learned {r.Var(0)}; {right} of {all} right, {wrong} mixed up (said {said}, heard {heard})", right >= all * 0.8);
        }
    }

    /// <summary>How high a plain tone is, from how often it goes through the middle.</summary>
    static double Crossings(short[] s, int rate)
    {
        int first = -1, last = 0, n = 0;
        double mean = s.Length == 0 ? 0 : s.Average(v => (double)v);
        for (int i = 1; i < s.Length; i++) if (s[i - 1] < mean && s[i] >= mean) { if (first < 0) first = i; else n++; last = i; }
        return n == 0 ? 0 : (double)n * rate / (last - first);
    }
}
