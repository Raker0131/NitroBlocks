using System.IO;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests: games are as loud as a DS gets, without crackling.</summary>
static partial class SelfTestGame
{
    /// <summary>The loudest moment, how loud its loudest half second is altogether, and how much is cut off because it's more than a DS can play.</summary>
    internal sealed record Loudness(double Peak, double Strength, double Cut)
    {
        public double Db => 20 * Math.Log10(Math.Max(1e-5, Strength));
        public override string ToString() => FormattableString.Invariant($"peak {Peak:P0}, strength {Db:0.0} dB, cut off {Cut:P2}");
    }

    internal static Loudness Listen(NdsMachine m, int frames, Action<int>? each = null)
    {
        var buf = new short[65536];
        while (m.TakeAudio(buf) > 0) { }
        var all = new List<short>();
        for (int i = 0; i < frames; i++)
        {
            each?.Invoke(i);
            m.RunFrame();
            for (int n; (n = m.TakeAudio(buf)) > 0;) for (int k = 0; k < n; k += 2) all.Add(buf[k]);
        }
        int part = NdsMachine.SampleRate / 2;
        double best = 0;
        for (int at = 0; at + part <= all.Count; at += part / 4)
        {
            double sum = 0;
            for (int k = at; k < at + part; k++) sum += (double)all[k] * all[k];
            best = Math.Max(best, Math.Sqrt(sum / part) / 32768);
        }
        return new(all.Select(v => Math.Abs((int)v)).DefaultIfEmpty(0).Max() / 32767.0, best, all.Count(v => v is > 32700 or < -32700) / (double)Math.Max(1, all.Count));
    }

    /// <summary>Something like a song: chords with a beat, as loud as songs mostly are.</summary>
    static GameSound Song(string name, double seconds, double level = 0.95)
    {
        const int rate = 22050;
        var s = new double[(int)(seconds * rate)];
        var dice = new Random(5);
        double[] roots = { 220, 174.6, 261.6, 196 };
        for (int i = 0; i < s.Length; i++)
        {
            double t = (double)i / rate, beat = t * 2 % 1, root = roots[(int)(t * 0.5) % 4];
            foreach (double k in new[] { 1, 1.26, 1.5, 2 }) for (int h = 1; h < 5; h++) s[i] += Math.Sin(Math.Tau * root * k * h * t) / h * 0.16;
            s[i] += Math.Sin(Math.Tau * 60 * beat) * Math.Exp(-beat * 9) * 1.1 + (dice.NextDouble() - 0.5) * Math.Exp(-(t * 4 % 1) * 20) * 0.5;
        }
        double most = s.Max(Math.Abs);
        return new() { Name = name, Wav = AudioTools.ToWav(new Audio(new[] { s.Select(v => (short)(v / most * level * 32767)).ToArray() }, rate)) };
    }

    /// <summary>--loud-check out.txt game.nds…: how loud finished games are, with somebody playing at random.</summary>
    public static void LoudCheck(string to, IEnumerable<string> roms)
    {
        File.WriteAllLines(to, roms.Select(f =>
        {
            var m = new NdsMachine();
            m.Boot(File.ReadAllBytes(f));
            var dice = new Random(1);
            return $"{Path.GetFileName(f)}: {Listen(m, 1800, i => { if (i % 12 == 0) m.Buttons = dice.Next(4096) & ~(1 << NdsMachine.KeyStart | 1 << NdsMachine.KeySelect); })}";
        }));
    }

    public static void Loud(Action<string, bool> Check)
    {
        var tone = new GameSound { Name = "beep", Wav = AudioTools.ToWav(new Audio(new[] { Enumerable.Range(0, 22050).Select(i => (short)(Math.Sin(i * Math.Tau * 440 / 22050) * 31000)).ToArray() }, 22050)) };
        Rig With(params Block[] blocks)
        {
            var r = new Rig("n");
            r.P.Sounds.Add(Song("song", 4));
            r.P.Sounds.Add(tone);
            r.P.Sounds.Add(tone.With("beep2"));
            r.S.Scripts.Add(Script(0, 0, blocks.Prepend(B("start")).ToArray()));
            return r;
        }
        Loudness Hear(Rig r, int frames = 200) { r.Go(1); return Listen(r.M, frames); }

        var one = Hear(With(B("playsound", "beep")));
        Check($"loud: one sound nearly reaches what a DS can do at most ({one})", one.Peak > 0.8 && one.Cut < 0.001);
        var song = Hear(With(B("playloop", "song")));
        Check($"loud: music ({song})", song.Peak > 0.8 && song.Cut < 0.001 && song.Db > -14);
        var both = Hear(With(B("playloop", "song"), B("wait", 1), B("playsound", "beep")));
        Check($"loud: music and a sound together ({both})", both.Cut < 0.04);
        var notes = Hear(With(B("note", 60, 1)));
        Check($"loud: notes ({notes})", notes.Peak is > 0.33 and < 0.5);
        var half = Hear(With(B("setvolume", 50), B("playsound", "beep")));
        Check($"loud: half the volume is half as loud ({half.Strength / one.Strength:0.00})", Near(half.Strength / one.Strength, 0.5, 0.03));

        // ---- channels: who gets a second one, and letting go of them
        static int Playing(Rig r) => Enumerable.Range(0, 16).Count(i => (r.M.Arm7.Bus.Read32(0x04000400 + (uint)i * 16) & 0x80000000) != 0);
        var many = With(Enumerable.Range(0, 10).SelectMany(i => new[] { B("playsound", i % 2 == 0 ? "beep" : "beep2"), B("wait", 0.05) }).ToArray()).Go(50);
        int busy = Playing(many);
        Check($"loud: ten sounds at once still all play ({busy} channels)", busy == 10);
        many.Go(120);
        Check("loud: and all of them end", Playing(many) == 0);
        var stopped = With(B("playloop", "song"), B("playsound", "beep"), B("wait", 0.5), B("stopsound", "song"), B("wait", 0.2), B("setvar", "n", 1)).Go(20);
        int before = Playing(stopped);
        stopped.Go(30);
        Check($"loud: stopping one sound stops both of its channels, not the other sound ({before}, {Playing(stopped)})", before == 4 && Playing(stopped) == 2);
        var again = With(B("repeat", 5, new[] { B("playloop", "song"), B("wait", 0.1) })).Go(60);
        Check($"loud: music that's started again plays only once ({Playing(again)})", Playing(again) == 2);

        // ---- turning up
        var quiet = AudioTools.Louder(new short[] { 100, -200, 300 }, 22050, 1.6);
        Check("loud: quiet sounds are turned up evenly", quiet.SequenceEqual(new short[] { 160, -320, 480 }));
        var up = AudioTools.Louder(tone.Audio.Channels[0], 22050, 1.6);
        Check($"loud: loud sounds don't go over the top, and keep their shape ({up.Max()})", up.Max() is > 31000 and < 32000 && up.Skip(2000).Take(2000).Zip(tone.Audio.Channels[0].Skip(2000), (a, b) => Math.Abs(a - b * up[2012] / (double)tone.Audio.Channels[0][2012])).Max() < 700);
    }
}
