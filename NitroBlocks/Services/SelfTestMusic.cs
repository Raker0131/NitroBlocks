using System.Diagnostics;
using System.IO;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

public static partial class TestGames
{
    /// <summary>Plays one music file from the memory card, and shows what its tag says.</summary>
    internal static GameProject MusicPlayer(string file)
    {
        var p = New("Music test", 60, new[] { "secs" });
        On(p.Stage, B("start"), B("wait", 0.05), B("musicplay", "/" + file), Forever(B("wait", 0)));
        return p;
    }

    /// <summary>Plays a music file and shows its picture on the top screen.</summary>
    internal static GameProject MusicCover(string file)
    {
        var p = New("Cover test", 60, new[] { "ok", "done" });
        On(p.Stage, B("start"), B("wait", 0.05), B("musicplay", "/" + file), B("musicshowart", "top"), B("setvar", "ok", B("worked")),
            B("setvar", "done", 1), Forever(B("wait", 0)));
        return p;
    }
}

static partial class SelfTestGame
{
    /// <summary>
    /// MP3 files made from known tones (the .wav next to each one): the sound the DS decodes must be the same tones, with
    /// the same loudness. dir has pairs like a.mp3 and a.wav (the .wav of a file that starts with the same letter).
    /// </summary>
    public static void Music(Action<string, bool> Check, string dir)
    {
        foreach (var mp3 in Directory.GetFiles(dir, "*.mp3").OrderBy(f => f))
        {
            string name = Path.GetFileName(mp3);
            var wav = Directory.GetFiles(dir, "*.wav").FirstOrDefault(w => File.ReadAllText(mp3 + ".source", System.Text.Encoding.ASCII).Trim() == Path.GetFileName(w));
            if (wav == null) { Check($"music {name}: there's no .wav for it", false); continue; }
            string cardDir = Path.Combine(Path.GetTempPath(), "nbmusic" + Environment.ProcessId);
            Directory.CreateDirectory(cardDir);
            File.Copy(mp3, Path.Combine(cardDir, name), true);
            try
            {
                var built = GameBuilder.Build(TestGames.MusicPlayer(name).Respace());
                var card = new MemoryCard(64L << 20);
                FatDisk.Format(card, true).Fill(cardDir);
                var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
                m.Boot(built.Rom);
                var vars = built.Symbols!.Live!.Map.Variables;
                const uint Cap = 0x02C00000;
                m.RunFrame();
                m.Arm9.Bus.Write32(vars["mcapture"].Address, Cap);
                var prof = new Profiler(m.Arm9, built.Symbols.Functions9);
                m.Arm9.Bus = prof;
                prof.On = true;
                prof.Watch = Environment.GetEnvironmentVariable("NB_WATCH");
                int G(string v) => (int)m.Arm9.Bus.Read32(vars[v].Address);
                int frames = 0, last = -1, still = 0;
                var early = new List<string>();
                int startFrames = -1;
                while (frames < 600 && still < 30) { m.RunFrame(); frames++; if (frames < 30 || frames % 40 == 0) early.Add($"{frames}:{G("mframes")}/{G("mstate")}");
                    if (startFrames < 0 && G("mstate") == 1) { prof.Per.Clear(); startFrames = G("mframes"); } int n = G("mcaplen"); if (n == last && n > 0) still++; else still = 0; last = n; }
                prof.On = false;
                int got = G("mcaplen"), rate = G("mout"), decoded = G("mframes");
                if (rate == 0) { Check($"music {name}: it didn't start: state {G("mstate")}, worked {G("worked")}, card {G("cardstate")}, file size {G("msize")}, bytes read {G("mhave")}, at {G("mat")}, header {G("mh"):X8}, tables {G("mtabled")}, DSi memory {m.MainRam.Length >> 20} MB, frames {frames}", false); continue; }
                var cap = new double[got];
                for (int i = 0; i < got; i++) cap[i] = (short)NdsMachine.R16(m.MainRam, (int)(Cap - 0x02000000) + i * 2) / 32768.0;
                if (Environment.GetEnvironmentVariable("NB_DUMP") is { Length: > 0 } dump) File.WriteAllBytes(Path.Combine(dump, name + ".raw"), m.MainRam.AsSpan((int)(Cap - 0x02000000), got * 2).ToArray());
                // What ffmpeg decodes from the same file (name.ref: 16-bit mono at the file's own rate), or else the tones that went in.
                // At half the rate, either of the two samples can be the one the DS keeps.
                string refFile = mp3 + ".ref";
                double[] src; int srcRate;
                if (File.Exists(refFile)) { var rb = File.ReadAllBytes(refFile); src = Enumerable.Range(0, rb.Length / 2).Select(i => BitConverter.ToInt16(rb, i * 2) / 32768.0).ToArray(); srcRate = rate * (G("mhalf") + 1); }
                else (src, srcRate) = ReadWav(wav);
                int step = srcRate / rate;
                // At half the rate, the DS leaves out everything above what the lower half of the bands hold: so does the comparison.
                if (step > 1) src = LowPass(src, 0.45 / step);
                var (lag, gain, snr) = Enumerable.Range(0, step).Select(ph => CompareSound(cap, Enumerable.Range(0, (src.Length - ph) / step).Select(i => src[i * step + ph]).ToArray(), rate)).MaxBy(r => r.Snr);
                string Text(string v) { var a = vars[v].Address; var b = new List<byte>(); for (uint i = 0; i < 63; i++) { byte c = m.Arm9.Bus.Read8(a + i); if (c == 0) break; b.Add(c); } return System.Text.Encoding.ASCII.GetString(b.ToArray()); }
                double secs = G("mlength") / 4096.0;
                // Time a real DS spends decoding: every function of the decoder, for every frame it decoded.
                string[] mine = { "getbits", "sideinfo", "readscf", "scalefactors", "pow43", "huffman", "reorder", "antialias", "dct39", "imdct36", "idct3", "imdct12", "imdctshort", "imdctgr", "changesign", "dct2", "synthpair", "synth", "mzero", "mprocess", "mputout", "mgranule", "mframe", "mulshv", "mfind", "mnextframe", "hdrword", "hdrok", "hdrsame", "hdrbytes", "hdrkbps", "hdrrate", "hdrsamples", "hdrmpeg1", "hdrnot25", "mneed", "domtake", "musicwork", "musicframe", "mplayed" };
                long cycles = mine.Sum(prof.Cycles);
                int playedFrames = decoded - Math.Max(0, startFrames);
                double busy = playedFrames <= 0 ? 0 : cycles / (playedFrames * (G("mhalf") == 1 || hdrMpeg1(mp3) ? 1152.0 : 576.0) / (rate * (G("mhalf") + 1))) / 67_000_000 * 100;
                var top = mine.OrderByDescending(prof.Cycles).Take(6).Select(f => $"{f} {prof.Cycles(f) * 100.0 / Math.Max(1, cycles):0}% ({prof.Per.GetValueOrDefault(f).Ins / Math.Max(1, playedFrames)} ins, {prof.Per.GetValueOrDefault(f).Main / Math.Max(1, playedFrames)} main a frame)");
                if (prof.Watch != null) Check("near: " + string.Join(", ", vars.Where(v => v.Value.Address <= 0x02322400 && v.Value.Address + v.Value.Bytes > 0x02322300 || v.Value.Address <= 0x02343700 && v.Value.Address + v.Value.Bytes > 0x02343700 || v.Value.Address <= 0x02008C00 && v.Value.Address + v.Value.Bytes > 0x02008C00).Select(v => $"{v.Key} {v.Value.Address:X8}+{v.Value.Bytes}")), true);
                if (prof.Watch != null) Check("reads of " + prof.Watch + ": " + string.Join(", ", prof.Seen.OrderByDescending(x => x.Value).Take(8).Select(x => $"{x.Key:X8} {x.Value}")) + "; stack at " + string.Join(", ", prof.Sp.OrderByDescending(x => x.Value).Take(4).Select(x => $"{x.Key:X8} {x.Value}")) + "; frames " + string.Join(" ", early) + "; code at " + string.Join(", ", built.Symbols.Functions9.Where(f => f.Value == prof.Watch).Select(f => $"{f.Key:X8}")), true);
                bool ok = got > rate && snr > (!File.Exists(refFile) ? 20 : G("mhalf") == 1 && name.Contains("click") || name.Contains("shine") || name.Contains("_mf") ? 25 : 30) && Math.Abs(secs - src.Length / (double)srcRate) < 0.15 && Math.Abs(gain - 1) < 0.25;
                Check($"music {name}: {got} samples at {rate} a second ({decoded} frames), {snr:0.0} dB clean (against {(File.Exists(refFile) ? "ffmpeg" : "the tones")}), loudness x{gain:0.00}, {lag} samples late; length {secs:0.00} s; " +
                    $"title \"{Text("mtitle")}\", artist \"{Text("martist")}\", album \"{Text("malbum")}\"; a real DS would spend about {busy:0}% of its time on it ({string.Join(", ", top)})", ok);
            }
            catch (Exception e) { Check($"music {name}: {e.GetType().Name}: {e.Message}", false); }
            finally { Directory.Delete(cardDir, true); }
        }
    }

    /// <summary>
    /// Album covers: every song_*.mp3 in dir has a picture; c.jpg.ref.png next to it is how it should look (made smaller by a
    /// PC, to the size it has on the screen). JPEG and PNG covers.
    /// </summary>
    public static void MusicCovers(Action<string, bool> Check, string dir)
    {
        foreach (var mp3 in Directory.GetFiles(dir, "song_*.mp3").OrderBy(f => f))
        {
            string name = Path.GetFileName(mp3), cover = name[5..^4];
            string cardDir = Path.Combine(Path.GetTempPath(), "nbcover" + Environment.ProcessId);
            Directory.CreateDirectory(cardDir);
            File.Copy(mp3, Path.Combine(cardDir, "song.mp3"), true);
            try
            {
                var built = GameBuilder.Build(TestGames.MusicCover("song.mp3").Respace());
                var card = new MemoryCard(64L << 20);
                FatDisk.Format(card, true).Fill(cardDir);
                var m = new NdsMachine { Card = card, DsiMode = true, DsiChipReady = true };
                m.Boot(built.Rom);
                var vars = built.Symbols!.Live!.Map.Variables;
                int G(string v) => (int)m.Arm9.Bus.Read32(vars[v].Address);
                int V(string v) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
                var sw = Stopwatch.StartNew();
                int frames = 0;
                var prof = new Profiler(m.Arm9, built.Symbols.Functions9);
                m.Arm9.Bus = prof; prof.On = true;
                while (frames < 2400 && V("done") == 0) { m.RunFrame(); frames++; }
                prof.On = false;
                for (int i = 0; i < 10; i++) m.RunFrame();
                bool worked = V("ok") != 0;
                Shot(m, "cover-" + cover);
                // Against how a PC makes the picture smaller.
                var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri(Path.Combine(dir, cover + ".ref.png")), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var bmp = new System.Windows.Media.Imaging.FormatConvertedBitmap(dec.Frames[0], System.Windows.Media.PixelFormats.Bgr24, null, 0);
                int w = bmp.PixelWidth, h = bmp.PixelHeight;
                var px = new byte[w * h * 3];
                bmp.CopyPixels(px, w * 3, 0);
                int left = (256 - w) / 2, top = (192 - h) / 2;
                double err = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int c = NdsMachine.R16(m.MainRam, (int)(0x00440000 + ((top + y) * 256 + left + x) * 2));
                        int i = (y * w + x) * 3;
                        err += Math.Abs((c & 31) * 255 / 31 - px[i + 2]) + Math.Abs((c >> 5 & 31) * 255 / 31 - px[i + 1]) + Math.Abs((c >> 10 & 31) * 255 / 31 - px[i]);
                    }
                err /= w * h * 3;
                // Time on a real DS for the picture alone.
                double secs = prof.Per.Keys.Where(k => k.StartsWith("j") || k.StartsWith("z") || k.StartsWith("p") || k is "dojpeg" or "dopng").Sum(prof.Cycles) / 67_000_000.0;
                Check($"music cover {cover}: {(worked ? "shown" : "NOT shown")} at {w} x {h}, {err:0.0} of 255 off on average from how a PC makes it smaller (a real DS takes about {secs:0.00} s for it: {string.Join(", ", prof.Per.Where(k => k.Key.StartsWith("j") || k.Key.StartsWith("z") || k.Key is "dojpeg" or "dopng").OrderByDescending(k => prof.Cycles(k.Key)).Take(6).Select(k => $"{k.Key} {prof.Cycles(k.Key) / 67_000_000.0:0.00} s ({k.Value.Ins / 1000}k ins, {k.Value.Main / 1000}k main)"))})", worked && err < 14);
            }
            catch (Exception e) { Check($"music cover {cover}: {e.GetType().Name}: {e.Message}", false); }
            finally { Directory.Delete(cardDir, true); }
        }
    }

    /// <summary>Whether the file's frames are MPEG-1 (1152 samples each) rather than MPEG-2 (576).</summary>
    static bool hdrMpeg1(string mp3)
    {
        var b = File.ReadAllBytes(mp3);
        for (int i = 0; i + 1 < b.Length; i++) if (b[i] == 0xFF && (b[i + 1] & 0xE0) == 0xE0 && (b[i + 1] & 6) == 2) return (b[i + 1] & 0x18) == 0x18;
        return true;
    }

    /// <summary>Keeps what is below cut (a part of the rate), with a windowed sinc of 255 taps.</summary>
    static double[] LowPass(double[] x, double cut)
    {
        const int half = 127;
        var h = new double[2 * half + 1];
        for (int i = -half; i <= half; i++)
            h[i + half] = (i == 0 ? 2 * cut : Math.Sin(2 * Math.PI * cut * i) / (Math.PI * i)) * (0.42 + 0.5 * Math.Cos(Math.PI * i / half) + 0.08 * Math.Cos(2 * Math.PI * i / half));
        var y = new double[x.Length];
        for (int n = 0; n < x.Length; n++)
        {
            double s = 0;
            for (int k = -half; k <= half; k++) { int j = n + k; if (j >= 0 && j < x.Length) s += h[k + half] * x[j]; }
            y[n] = s;
        }
        return y;
    }

    static (double[] Mono, int Rate) ReadWav(string path)
    {
        var b = File.ReadAllBytes(path);
        int ch = BitConverter.ToInt16(b, 22), rate = BitConverter.ToInt32(b, 24);
        int at = 12;
        while (at + 8 <= b.Length && System.Text.Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
        int n = BitConverter.ToInt32(b, at + 4) / 2 / ch;
        var o = new double[n];
        for (int i = 0; i < n; i++) { double s = 0; for (int c = 0; c < ch; c++) s += BitConverter.ToInt16(b, at + 8 + (i * ch + c) * 2); o[i] = s / ch / 32768.0; }
        return (o, rate);
    }

    /// <summary>How late the decoded sound is, how loud compared with what went in, and how clean (signal to noise, in dB).</summary>
    static (int Lag, double Gain, double Snr) CompareSound(double[] got, double[] want, int rate)
    {
        int from = rate / 4, n = Math.Min(rate, Math.Min(got.Length, want.Length) - from - 4000);
        if (n < 1000) return (0, 0, 0);
        int best = 0; double bestDot = double.MinValue;
        for (int lag = 0; lag < 4000 && from - lag >= 0; lag++)
        {
            double d = 0;
            for (int i = 0; i < n; i += 2) d += got[from + i] * want[from + i - lag];
            if (d > bestDot) { bestDot = d; best = lag; }
        }
        double gw = 0, ww = 0;
        for (int i = 0; i < n; i++) { gw += got[from + i] * want[from + i - best]; ww += want[from + i - best] * want[from + i - best]; }
        double gain = gw / ww, err = 0, sig = 0;
        for (int i = 0; i < n; i++) { double e = got[from + i] - gain * want[from + i - best]; err += e * e; sig += gain * gain * want[from + i - best] * want[from + i - best]; }
        return (best, gain, 10 * Math.Log10(sig / Math.Max(err, 1e-12)));
    }
}

static partial class SelfTestGame
{
    /// <summary>The File Explorer's music player, used like a person would: a folder of songs, one with a cover and one without.</summary>
    public static void ExplorerMusic(Action<string, bool> Check, string withCover, string withTags)
    {
        string dir = Path.Combine(Path.GetTempPath(), "nbexmusic" + Environment.ProcessId);
        Directory.CreateDirectory(Path.Combine(dir, "Music"));
        File.Copy(withCover, Path.Combine(dir, "Music", "a song.mp3"), true);
        File.Copy(withTags, Path.Combine(dir, "Music", "b song.mp3"), true);
        File.WriteAllText(Path.Combine(dir, "Music", "c note.txt"), "not music");
        try
        {
            foreach (bool dsi in new[] { true, false })
            {
                string on = dsi ? "on a DSi" : "on a DS";
                var built = GameBuilder.Build(TestGames.Explorer().Respace());
                if (Environment.GetEnvironmentVariable("NB_DUMP") is { Length: > 0 } dump) File.WriteAllText(Path.Combine(dump, "explorer.nc"), built.Code);
                var card = new MemoryCard(16L << 20);
                FatDisk.Format(card, true).Fill(dir);
                var m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi };
                m.Boot(built.Rom);
                var vars = built.Symbols!.Live!.Map.Variables;
                int V(string name) => (int)NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(v => v.Name == name).Address - 0x02000000)) >> 12;
                int E(string v) => (int)m.Arm9.Bus.Read32(vars[v].Address);
                string Str(string v) { var b = new List<byte>(); for (uint i = 0; i < 63; i++) { byte c = m.Arm9.Bus.Read8(vars[v].Address + i); if (c == 0) break; b.Add(c); } return System.Text.Encoding.ASCII.GetString(b.ToArray()); }
                string Row(int screen, int row) => new string(Enumerable.Range(0, 32).Select(col =>
                {
                    int c = (NdsMachine.R16(m.MainRam, (int)(vars["smap"].Address - 0x02000000) + (screen * 768 + row * 32 + col) * 2) & 0x3FF) + 31;
                    return c is >= 32 and < 127 ? (char)c : ' ';
                }).ToArray()).Trim();
                double loudest = 0;
                var heard = new short[4096];
                // Frames without sound while a song plays (the test songs are tones without a pause): the music ran out.
                int quiet = 0, playingFor = 0;
                void Go(int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        m.RunFrame();
                        int got; double frame = 0;
                        while ((got = m.TakeAudio(heard)) > 0) for (int k = 0; k < got; k++) frame = Math.Max(frame, Math.Abs((int)heard[k]));
                        loudest = Math.Max(loudest, frame);
                        playingFor = dsi && E("mstate") == 1 ? playingFor + 1 : 0;
                        if (playingFor > 20 && frame < 200 && E("mend") < 0) quiet++;
                    }
                }
                void Press(int bit) { m.Buttons = 1 << bit; Go(4); m.Buttons = 0; Go(14); }
                void Pic(string name) { if (dsi) Shot(m, "explorer-music-" + name); }
                Go(120);
                Press(0); Go(40);
                Pic("1 folder");
                Check($"explorer music: an .mp3 is music (picked {V("picked")}, kind {V("kind")}) {on}", V("kind") == 9);
                if (dsi && Environment.GetEnvironmentVariable("NB_PROFOPEN") != null)
                {
                    var prof = new Profiler(m.Arm9, built.Symbols!.Functions9);
                    var bus0 = m.Arm9.Bus; m.Arm9.Bus = prof; prof.On = true;
                    m.Buttons = 1; int fr = 0, startAt = -1; double startMs = 0; string tl = "";
                    while (fr < 1500 && !(E("mstate") == 1 && E("artshow") == 1)) { m.RunFrame(); fr++; if (fr == 4) m.Buttons = 0; if (fr % 30 == 0) tl += $"{fr}:s{E("mstate")} p{E("mpicbytes")} j{E("jbusy")} t{(E("jthread") != 0 ? 1 : 0)} song{V("song")} pa{V("paused")} m{V("mode")}; "; if (startAt < 0 && E("mstate") == 1) { startAt = fr; startMs = prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).Sum(prof.Cycles) / 67000.0; } }
                    prof.On = false; m.Arm9.Bus = bus0;
                    var top = prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).OrderByDescending(prof.Cycles).Take(20).Select(k => $"{k} {prof.Cycles(k) / 67000.0:0} ms");
                    Check($"PROFILE open: music started after {startAt} frames ({startMs:0} ms of work at 67 MHz), cover after {fr} (artshow {E("artshow")}, pic {E("mpicbytes")} at {E("mpicat")} for {E("mpicfor")}/{E("mgen")}, jthread {E("jthread")}, abort {E("jabort")}, worked {E("worked")}) [{tl}]; a real DS at 67 MHz: {prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).Sum(prof.Cycles) / 67000.0:0} ms in all: " + string.Join(" | ", top), true);
                }
                // A: the player's screen comes at once, with a loading bar that fills up until the music starts.
                m.Buttons = 1; Go(4); m.Buttons = 0;
                var bars = new List<string>(); int waitFrames = 0; string trace = "";
                string screenAt = "";
                while (dsi && waitFrames < 300 && E("mstate") != 1)
                {
                    Go(1); waitFrames++;
                    trace += $"{V("barlen") * 5}% ";
                    string bar = Row(1, 12);
                    if (bar.StartsWith("[") && (bars.Count == 0 || bars[^1] != bar)) bars.Add(bar);
                    if (waitFrames == 2) screenAt = Row(1, 1) + " / " + Row(1, 10);
                    if (waitFrames == 5) Pic("1b loading");
                }
                int pcts = bars.Select(b => b[(b.IndexOf(']') + 1)..].Trim().TrimEnd('%')).Distinct().Count();
                if (dsi) Check($"explorer music: A shows the player at once (\"{screenAt}\") with a loading bar that fills up ({pcts} steps, the last \"{(bars.Count > 0 ? bars[^1] : "")}\") until the music starts after {waitFrames} pictures ({trace})", screenAt == "MUSIC / Getting it ready..." && pcts >= 3 && E("mstate") == 1 && !trace.StartsWith("100"));
                Go(dsi ? 330 : 40);
                if (!dsi)
                {
                    Check($"explorer music: on a DS it doesn't play, and stays in the list (mode {V("mode")}, still runs: {!m.Crashed(out _)})", V("mode") == 0 && !m.Crashed(out _));
                    continue;
                }
                loudest = 0; Go(60);
                Pic("2 playing with cover");
                Check($"explorer music: plays (mode {V("mode")}, state {E("mstate")}, loudest sound {loudest} of 32767, length {E("mlength") / 4096.0:0.00} s)", V("mode") == 6 && E("mstate") == 1 && loudest > 1000 && Math.Abs(E("mlength") / 4096.0 - 20) < 0.3);
                Check($"explorer music: the album cover is on the top screen, and the sound didn't stop while it was made ({quiet} quiet pictures)", E("artshow") == 1 && quiet == 0);
                {
                    // A slow ARM9 (like a real console): decoding a piece of the song can take longer than the time left before the
                    // next picture. Then the game must still change the screens only between pictures: the album cover is drawn from
                    // a starting point the game sets every picture, and setting it while the screen is drawn starts it again lower down.
                    var watch = new ScreenWatch(m.Arm9.Bus, () => m.Line);
                    m.Arm9.Bus = watch; m.Arm9Eighths = 2;
                    int lines0 = E("mlines"), quiet0 = quiet;
                    Go(300);
                    int wrongSlow = watch.Wrong;
                    m.Arm9Eighths = 8; m.Arm9.Bus = watch.Inner;
                    Pic("2b slow console");
                    Check($"explorer music on a slow console: the cover never moves ({watch.Sets} times its place was set, {watch.Wrong} of them while the screen was drawn), decoding takes about {E("mlines")} lines now (was {lines0}, the last one {E("mtook")}), still playing (state {E("mstate")})", watch.Sets > 30 && watch.Wrong == 0 && E("mstate") == 1);
                    Go(60);
                    quiet = quiet0;     // a quarter of the speed is too slow for the music itself: its gaps don't count
                }
                Press(0); int t1 = E("mbase") + E("mpaused"); loudest = 0; Go(60);
                Pic("3 paused");
                Check($"explorer music: A pauses (state {E("mstate")}, paused {V("paused")}, loudest sound after it {loudest})", E("mstate") == 2 && V("paused") == 1 && loudest < 50 && E("mbase") + E("mpaused") == t1);
                Press(0); Go(30);
                Check($"explorer music: A goes on (state {E("mstate")}, paused {V("paused")})", E("mstate") == 1 && V("paused") == 0);
                Press(4); Go(90);
                Pic("4 next song without cover");
                Check($"explorer music: right is the next song (song {V("song")}, \"{Str("mtitle")}\" by \"{Str("martist")}\" on \"{Str("malbum")}\", no cover so no picture: {E("artshow") == 0})", V("song") == 2 && Str("mtitle") == "Test Song" && Str("martist") == "The Tones" && Str("malbum") == "Sine Waves" && E("artshow") == 0);
                Go(420);
                Pic("5 over");
                Check($"explorer music: after the last song it stops (state {E("mstate")}, paused {V("paused")}, song {V("song")})", E("mstate") == 3 && V("paused") == 2 && V("song") == 2);
                Press(5); Go(330);
                Check($"explorer music: left is the song before (song {V("song")}, state {E("mstate")})", V("song") == 1 && E("mstate") == 1);
                Press(1); Go(40);
                Pic("6 closed");
                Check($"explorer music: B closes it and the music stops (mode {V("mode")}, state {E("mstate")})", V("mode") == 0 && E("mstate") == 0);
                Check($"explorer music: still runs, and the sound never stopped in between ({quiet} quiet pictures)", !m.Crashed(out _) && quiet == 0);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

static partial class SelfTestGame
{
    /// <summary>Testing game 19 with Test.mp3 (with a cover) and Test.bmp on the card: every button, on a DSi and on a DS.</summary>
    public static void MusicPictureGame(Action<string, bool> Check, string withCover)
    {
        string dir = Path.Combine(Path.GetTempPath(), "nbmusicpic" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        File.Copy(withCover, Path.Combine(dir, "Test.mp3"), true);
        File.WriteAllBytes(Path.Combine(dir, "Test.bmp"), Bmp24(Converters.ImageLoader.Fit(SampleGames.Field(), 320, 240, Converters.FitMode.Stretch, false)));
        try
        {
            var game = TestGames.Everything().First(g => g.Game.Title.StartsWith("19 ")).Game;
            var built = GameBuilder.Build(game.Respace());
            foreach (bool dsi in new[] { true, false })
            {
                string on = dsi ? "on a DSi" : "on a DS";
                var card = new MemoryCard(16L << 20);
                FatDisk.Format(card, true).Fill(dir);
                var m = new NdsMachine { Card = card, DsiMode = dsi, DsiChipReady = dsi };
                m.Boot(built.Rom);
                var vars = built.Symbols!.Live!.Map.Variables;
                int E(string v, int i = 0) => (int)m.Arm9.Bus.Read32(vars[v].Address + (uint)i * 4);
                string Row(int screen, int row) => new string(Enumerable.Range(0, 32).Select(col =>
                {
                    int c = (NdsMachine.R16(m.MainRam, (int)(vars["smap"].Address - 0x02000000) + (screen * 768 + row * 32 + col) * 2) & 0x3FF) + 31;
                    return c is >= 32 and < 127 ? (char)c : ' ';
                }).ToArray()).Trim();
                int TopColors() { lock (m.Screens) return m.Screens.Take(49152).Distinct().Count(); }
                double loudest = 0;
                var heard = new short[4096];
                void Go(int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        m.RunFrame();
                        int got;
                        while ((got = m.TakeAudio(heard)) > 0) for (int k = 0; k < got; k++) loudest = Math.Max(loudest, Math.Abs((int)heard[k]));
                    }
                }
                void Press(int bit, int wait) { m.Buttons = 1 << bit; Go(4); m.Buttons = 0; Go(wait); loudest = 0; Go(30); }
                void Pic(string name) { if (dsi) Shot(m, "music-pictures-test-" + name); }
                Go(60); Pic("1 started");
                Press(0, 60);
                Pic("2 A music");
                string said = Row(1, 23), name = Row(0, 1);
                if (!dsi)
                {
                    Press(9, 60);
                    Check($"testing game 19 {on}: says so instead of playing (\"{said}\", L: \"{Row(1, 23)}\"), still runs", said.StartsWith("No Test.mp3") && Row(1, 23).StartsWith("No Test.bmp") && !m.Crashed(out _));
                    continue;
                }
                if (Environment.GetEnvironmentVariable("NB_PROF19") != null)
                {
                    var prof = new Profiler(m.Arm9, built.Symbols!.Functions9);
                    var bus0 = m.Arm9.Bus; m.Arm9.Bus = prof; prof.On = true;
                    int f0 = E("mframes"); Go(120); prof.On = false; m.Arm9.Bus = bus0;
                    var top = prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).OrderByDescending(prof.Cycles).Take(25).Select(k => $"{k} {prof.Cycles(k) / 67000.0 / 120:0.00} ms/vbl ({prof.Per[k].Ins / 120}i {prof.Per[k].Main / 120}m {prof.Per[k].Io / 120}io)");
                    Check($"PROFILE 120 vbl: {E("mframes") - f0} mp3 frames; all but waiting {prof.Per.Keys.Where(k => k is not ("waitvblank" or "?")).Sum(prof.Cycles) / 67000.0 / 120:0.00} ms a vbl; " + string.Join(" | ", top), true);
                }
                long i7 = m.Arm7.Instructions; int late0 = E("mlate"); Go(60); long per7 = (m.Arm7.Instructions - i7) / 60;
                // The ARM7 runs from main memory: while it waits it must sleep, or a real DSi's ARM9 waits for main memory all the time.
                Check($"testing game 19 {on}: while the music plays, the ARM7 mostly sleeps ({per7} instructions a frame) and the decoder kept up (fell behind {E("mlate") - late0} times)", per7 < 40000 && E("mlate") == late0);
                Check($"testing game 19 {on}: A plays Test.mp3 (\"{said}\", state {E("mstate")}, loudest {loudest:0}, \"{name}\", \"{Row(1, 17)}\")", said == "The music plays." && E("mstate") == 1 && loudest > 500 && name.StartsWith("Name:"));
                Press(1, 10); double paused = loudest; string p1 = Row(1, 23);
                Press(1, 10); double again = loudest; string p2 = Row(1, 23);
                Check($"testing game 19 {on}: B pauses (\"{p1}\", loudest {paused:0}) and goes on (\"{p2}\", loudest {again:0})", p1 == "Paused." && paused < 100 && p2 == "Goes on." && again > 500);
                int before = TopColors();
                Press(11, 200); Pic("3 Y cover");
                int cover = TopColors(); string y = Row(1, 23);
                Check($"testing game 19 {on}: Y shows the album cover (\"{y}\", {before} colors on the top screen, then {cover})", y == "That's the album cover." && E("artshow") == 1 && cover > 40);
                Press(9, 120); Pic("4 L picture");
                int bmp = TopColors(); string l = Row(1, 23);
                Press(8, 30); Pic("5 R backdrop");
                int back = TopColors(); string r = Row(1, 23);
                Check($"testing game 19 {on}: L shows Test.bmp (\"{l}\", {bmp} colors), R the backdrop again (\"{r}\", {back} colors)", l == "That's Test.bmp." && bmp > 10 && r == "The backdrop is back." && back < 10 && E("artshow") == 0);
                Press(10, 10);
                Check($"testing game 19 {on}: X stops the music (\"{Row(1, 23)}\", \"{Row(1, 19)}\", loudest {loudest:0})", Row(1, 23) == "Stopped." && Row(1, 19) == "Playing: no" && loudest < 100 && built.Warnings.Count == 0);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

/// <summary>Counts when the ARM9 sets where the backdrops start (BG3Y of both screens), and how often that was while the screen was drawn.</summary>
sealed class ScreenWatch : IArmBus
{
    public readonly IArmBus Inner; readonly Func<int> _line;
    public int Sets, Wrong;
    public ScreenWatch(IArmBus inner, Func<int> line) { Inner = inner; _line = line; }
    void Seen(uint a) { if ((a & ~0x1000u) is 0x0400003C or 0x0400003E) { Sets++; if (_line() < 192) Wrong++; } }
    public byte Read8(uint a) => Inner.Read8(a);
    public ushort Read16(uint a) => Inner.Read16(a);
    public uint Read32(uint a) => Inner.Read32(a);
    public void Write8(uint a, byte v) { Seen(a); Inner.Write8(a, v); }
    public void Write16(uint a, ushort v) { Seen(a); Inner.Write16(a, v); }
    public void Write32(uint a, uint v) { Seen(a); Inner.Write32(a, v); }
}
