using System.IO;
using NAudio.Wave;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>Sound as 16-bit samples, one array per channel.</summary>
public sealed record Audio(short[][] Channels, int Rate)
{
    public int Length => Channels.Length == 0 ? 0 : Channels[0].Length;
    public double Seconds => Rate > 0 ? (double)Length / Rate : 0;
    public bool Stereo => Channels.Length > 1;
}

/// <summary>Opens sound files, changes their rate, and plays or saves them.</summary>
public static class AudioTools
{
    public const string Filter = "Sound files (*.wav;*.mp3;*.ogg;*.flac;*.m4a;*.aac;*.wma)|*.wav;*.mp3;*.ogg;*.flac;*.m4a;*.aac;*.wma|All files (*.*)|*.*";

    public static Audio Load(string path)
    {
        if (Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            using var vorbis = new NVorbis.VorbisReader(path);
            return ReadFloat(vorbis.Channels, vorbis.SampleRate, buf => vorbis.ReadSamples(buf, 0, buf.Length));
        }
        WaveStream reader;
        try { reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? new WaveFileReader(path) : new MediaFoundationReader(path); }
        catch { reader = new MediaFoundationReader(path); }
        using (reader) return FromWaveStream(reader);
    }

    public static Audio LoadWav(byte[] wav)
    {
        using var r = new WaveFileReader(new MemoryStream(wav));
        return FromWaveStream(r);
    }

    static Audio FromWaveStream(WaveStream ws)
    {
        var sp = ws.ToSampleProvider();
        return ReadFloat(sp.WaveFormat.Channels, sp.WaveFormat.SampleRate, buf => sp.Read(buf, 0, buf.Length));
    }

    static Audio ReadFloat(int channels, int rate, Func<float[], int> read)
    {
        var chans = Enumerable.Range(0, channels).Select(_ => new List<short>()).ToArray();
        var buf = new float[channels * 8192];
        int n;
        long total = 0;
        while ((n = read(buf)) > 0)
        {
            for (int i = 0; i < n; i++)
                chans[i % channels].Add((short)Math.Clamp(Math.Round(buf[i] * 32767), -32768, 32767));
            total += n;
            if (total > (long)rate * channels * 60 * 15) throw new InvalidDataException("This sound is longer than 15 minutes, which is too long for a DS game.");
        }
        int len = chans.Min(c => c.Count);
        return new Audio(chans.Select(c => c.Take(len).ToArray()).ToArray(), rate);
    }

    public static Audio ToMono(Audio a) =>
        a.Channels.Length == 1 ? a : new Audio(new[] { Enumerable.Range(0, a.Length).Select(i => (short)a.Channels.Average(c => (double)c[i])).ToArray() }, a.Rate);

    public static Audio KeepChannels(Audio a, int max) =>
        a.Channels.Length <= max ? a : new Audio(a.Channels.Take(max).ToArray(), a.Rate);

    /// <summary>Changes the sample rate (smoothing first when lowering it, so it doesn't sound harsh).</summary>
    public static Audio Resample(Audio a, int rate)
    {
        if (rate == a.Rate || a.Length == 0) return a;
        double ratio = (double)a.Rate / rate;
        int n = Math.Max(1, (int)(a.Length / ratio));
        var outCh = new short[a.Channels.Length][];
        for (int c = 0; c < a.Channels.Length; c++)
        {
            var src = a.Channels[c];
            var o = new short[n];
            int window = ratio > 1 ? (int)Math.Ceiling(ratio) : 0;
            for (int i = 0; i < n; i++)
            {
                double pos = i * ratio;
                double v;
                if (window > 1)
                {
                    int start = (int)pos, end = Math.Min(src.Length, start + window);
                    double sum = 0; int k = 0;
                    for (int j = start; j < end; j++) { sum += src[j]; k++; }
                    v = k > 0 ? sum / k : 0;
                }
                else
                {
                    int i0 = Math.Min((int)pos, src.Length - 1), i1 = Math.Min(i0 + 1, src.Length - 1);
                    double f = pos - (int)pos;
                    v = src[i0] * (1 - f) + src[i1] * f;
                }
                o[i] = (short)Math.Clamp(Math.Round(v), -32768, 32767);
            }
            outCh[c] = o;
        }
        return new Audio(outCh, rate);
    }

    /// <summary>Makes the loudest moment reach 95% without clipping.</summary>
    public static Audio Normalize(Audio a)
    {
        int peak = a.Channels.SelectMany(c => c).Select(s => Math.Abs((int)s)).DefaultIfEmpty(0).Max();
        if (peak < 64) return a;
        double g = 0.95 * 32767 / peak;
        return new Audio(a.Channels.Select(c => c.Select(s => (short)Math.Clamp(Math.Round(s * g), -32768, 32767)).ToArray()).ToArray(), a.Rate);
    }

    /// <summary>Turns a sound up by this much. Moments that would get too loud are turned up less, smoothly, so nothing crackles.</summary>
    public static short[] Louder(short[] s, int rate, double by)
    {
        const double Most = 0.97 * 32767;
        int n = s.Length, r = Math.Max(2, rate / 80); // 12 ms to both sides
        if (n == 0 || by <= 1) return s;
        if (s.Max(v => Math.Abs((int)v)) * by <= Most) return s.Select(v => (short)Math.Round(v * by)).ToArray();
        // How much each moment can take; then the least of its neighborhood; then the average of that, which is never more than it can take.
        var can = s.Select(v => Math.Min(by, Most / Math.Max(1, Math.Abs((int)v)))).ToArray();
        var least = new double[n];
        var line = new LinkedList<int>();
        for (int i = 0, next = 0; i < n; i++)
        {
            for (; next < n && next <= i + r; next++) { while (line.Last != null && can[line.Last.Value] >= can[next]) line.RemoveLast(); line.AddLast(next); }
            while (line.First!.Value < i - r) line.RemoveFirst();
            least[i] = can[line.First.Value];
        }
        var sum = new double[n + 1];
        for (int i = 0; i < n; i++) sum[i + 1] = sum[i] + least[i];
        var o = new short[n];
        for (int i = 0; i < n; i++)
        {
            int a = Math.Max(0, i - r), b = Math.Min(n, i + r + 1);
            o[i] = (short)Math.Clamp(Math.Round(s[i] * (sum[b] - sum[a]) / (b - a)), -Most, Most);
        }
        return o;
    }

    /// <summary>Removes silence at the start and end.</summary>
    public static Audio TrimSilence(Audio a, int threshold = 300)
    {
        int first = 0, last = a.Length - 1;
        bool Loud(int i) => a.Channels.Any(c => Math.Abs((int)c[i]) > threshold);
        while (first < last && !Loud(first)) first++;
        while (last > first && !Loud(last)) last--;
        if (first == 0 && last == a.Length - 1) return a;
        return new Audio(a.Channels.Select(c => c.AsSpan(first, last - first + 1).ToArray()).ToArray(), a.Rate);
    }

    public static Audio Cut(Audio a, double maxSeconds)
    {
        int n = (int)Math.Min(a.Length, maxSeconds * a.Rate);
        return n >= a.Length ? a : new Audio(a.Channels.Select(c => c.AsSpan(0, n).ToArray()).ToArray(), a.Rate);
    }

    /// <summary>Interleaved 16-bit samples.</summary>
    public static byte[] ToPcm(Audio a)
    {
        var buf = new byte[a.Length * a.Channels.Length * 2];
        int p = 0;
        for (int i = 0; i < a.Length; i++)
            foreach (var c in a.Channels) { buf[p++] = (byte)c[i]; buf[p++] = (byte)(c[i] >> 8); }
        return buf;
    }

    public static byte[] ToWav(Audio a)
    {
        var ms = new MemoryStream();
        using (var w = new WaveFileWriter(ms, new WaveFormat(a.Rate, 16, a.Channels.Length)))
        {
            var buf = ToPcm(a);
            w.Write(buf, 0, buf.Length);
        }
        return ms.ToArray();
    }

    /// <summary>A picture of the sound wave (for previews).</summary>
    public static Img Waveform(Audio a, int width = 520, int height = 140, uint color = 0xFF3C9CDC, double loopStartSeconds = -1)
    {
        var px = new uint[width * height];
        Array.Fill(px, 0xFFFFFFFFu);
        int chans = Math.Max(1, a.Channels.Length);
        int laneH = height / chans;
        for (int c = 0; c < a.Channels.Length; c++)
        {
            var s = a.Channels[c];
            int mid = c * laneH + laneH / 2;
            for (int x = 0; x < width; x++) px[mid * width + x] = 0xFFDDDDDDu;
            if (s.Length == 0) continue;
            for (int x = 0; x < width; x++)
            {
                int from = (int)((long)x * s.Length / width), to = Math.Max(from + 1, (int)((long)(x + 1) * s.Length / width));
                int lo = 0, hi = 0;
                for (int i = from; i < Math.Min(to, s.Length); i++) { lo = Math.Min(lo, s[i]); hi = Math.Max(hi, s[i]); }
                int y0 = mid - hi * (laneH / 2 - 2) / 32768, y1 = mid - lo * (laneH / 2 - 2) / 32768;
                for (int y = Math.Max(0, y0); y <= Math.Min(height - 1, y1); y++) px[y * width + x] = color;
            }
        }
        if (loopStartSeconds >= 0 && a.Seconds > 0)
        {
            int lx = (int)Math.Clamp(loopStartSeconds / a.Seconds * width, 0, width - 1);
            for (int y = 0; y < height; y += 2) px[y * width + lx] = 0xFF2E9E4Fu;
        }
        return new Img(width, height, px);
    }
}

/// <summary>Plays sound through the speakers (one sound at a time).</summary>
public static class AudioPlayer
{
    static WaveOutEvent? _out;
    static RawSourceWaveStream? _stream;
    public static event Action? Stopped;

    public static bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public static double PositionSeconds => _stream == null ? 0 : _stream.CurrentTime.TotalSeconds;

    public static void Play(Audio a)
    {
        Stop();
        if (a.Length == 0) return;
        _stream = new RawSourceWaveStream(new MemoryStream(AudioTools.ToPcm(a)), new WaveFormat(a.Rate, 16, a.Channels.Length));
        _out = new WaveOutEvent { DesiredLatency = 120 };
        var mine = _out;
        _out.PlaybackStopped += (_, _) => { if (_out == mine) Stopped?.Invoke(); };
        _out.Init(_stream);
        _out.Play();
    }

    public static void Stop()
    {
        var o = _out;
        _out = null;
        if (o != null)
        {
            try { o.Stop(); } catch { }
            o.Dispose();
            Stopped?.Invoke();
        }
        _stream?.Dispose();
        _stream = null;
    }
}
