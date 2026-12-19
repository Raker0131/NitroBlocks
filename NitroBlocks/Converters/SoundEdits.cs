namespace NitroBlocks.Converters;

public enum SoundEffect { Faster, Slower, Louder, Softer, Mute, FadeIn, FadeOut, Reverse, Robot, Echo }

/// <summary>What the sound editor can do with (a part of) a mono sound. Nothing here changes the sound it's given.</summary>
public static class SoundEdits
{
    static short Clip(double v) => (short)Math.Clamp(Math.Round(v), -32768, 32767);
    static Audio Mono(short[] s, int rate) => new(new[] { s }, rate);

    public static Audio Part(Audio a, int from, int to) => Mono(a.Channels[0][from..to], a.Rate);
    public static Audio Remove(Audio a, int from, int to) => Mono(a.Channels[0][..from].Concat(a.Channels[0][to..]).ToArray(), a.Rate);

    /// <summary>Puts a sound in place of a part (or between two samples, if the part is empty).</summary>
    public static Audio Insert(Audio a, int from, int to, Audio what)
    {
        what = AudioTools.Resample(AudioTools.ToMono(what), a.Rate);
        return Mono(a.Channels[0][..from].Concat(what.Channels[0]).Concat(a.Channels[0][to..]).ToArray(), a.Rate);
    }

    /// <summary>Changes a part. Also tells where the changed part ends now, because some effects change its length.</summary>
    public static (Audio Sound, int End) Apply(Audio a, SoundEffect fx, int from, int to)
    {
        var all = a.Channels[0];
        int n = to - from;
        if (n <= 0) return (a, to);
        if (fx == SoundEffect.Echo) return Echo(a, from, to);
        var s = all[from..to];
        double At(int i) => n < 2 ? 1 : i / (n - 1.0);
        switch (fx)
        {
            case SoundEffect.Faster: s = Stretch(s, a.Rate, 1.25); break;
            case SoundEffect.Slower: s = Stretch(s, a.Rate, 1 / 1.25); break;
            case SoundEffect.Louder: for (int i = 0; i < n; i++) s[i] = Clip(s[i] * 1.25); break;
            case SoundEffect.Softer: for (int i = 0; i < n; i++) s[i] = Clip(s[i] / 1.25); break;
            case SoundEffect.Mute: Array.Clear(s); break;
            case SoundEffect.FadeIn: for (int i = 0; i < n; i++) s[i] = Clip(s[i] * At(i)); break;
            case SoundEffect.FadeOut: for (int i = 0; i < n; i++) s[i] = Clip(s[i] * (1 - At(i))); break;
            case SoundEffect.Reverse: Array.Reverse(s); break;
            case SoundEffect.Robot: s = Robot(s, a.Rate); break;
        }
        return (Mono(all[..from].Concat(s).Concat(all[to..]).ToArray(), a.Rate), from + s.Length);
    }

    /// <summary>Like playing a tape faster: shorter and higher.</summary>
    static short[] Stretch(short[] s, int rate, double speed)
    {
        int n = Math.Max(1, (int)Math.Round(s.Length / speed));
        var o = new short[n];
        for (int i = 0; i < n; i++)
        {
            double pos = i * speed;
            int k = Math.Min((int)pos, s.Length - 1);
            double f = pos - (int)pos;
            o[i] = Clip(s[k] * (1 - f) + s[Math.Min(k + 1, s.Length - 1)] * f);
        }
        return o;
    }

    /// <summary>A hum mixed into the voice, with a short metallic ring.</summary>
    static short[] Robot(short[] s, int rate)
    {
        int ring = Math.Max(1, rate / 110);
        var v = new double[s.Length];
        for (int i = 0; i < s.Length; i++)
            v[i] = s[i] * Math.Sin(2 * Math.PI * 55 * i / rate) + (i >= ring ? v[i - ring] * 0.55 : 0);
        // As loud as it was before.
        double was = s.Max(x => Math.Abs((double)x)), now = v.Max(Math.Abs), k = now < 1 ? 1 : was / now;
        return v.Select(x => Clip(x * k)).ToArray();
    }

    /// <summary>The part comes back three times, softer each time, over what follows. The sound gets longer if it has to.</summary>
    static (Audio, int) Echo(Audio a, int from, int to)
    {
        var all = a.Channels[0];
        int gap = Math.Max(1, a.Rate / 4);
        var v = new double[Math.Max(all.Length, to + gap * 3)];
        for (int i = 0; i < all.Length; i++) v[i] = all[i];
        double k = 1;
        for (int e = 1; e <= 3; e++)
        {
            k *= 0.45;
            for (int i = from; i < to; i++) v[i + gap * e] += all[i] * k;
        }
        return (Mono(v.Select(Clip).ToArray(), a.Rate), to == all.Length ? v.Length : to);
    }
}
