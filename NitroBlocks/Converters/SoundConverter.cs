using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>Turns sound files and MIDI songs into DS sound files.</summary>
public static class SoundConverter
{
    public static readonly int[] Rates = { 32728, 22050, 16384, 11025, 8192 };

    static string Kb(int bytes) => FileTypes.FormatSize(bytes);

    static Audio Prepare(Audio a, int rate, bool stereo, bool normalize, bool trim)
    {
        if (trim) a = AudioTools.TrimSilence(a);
        a = stereo ? AudioTools.KeepChannels(a, 2) : AudioTools.ToMono(a);
        a = AudioTools.Resample(a, rate);
        return normalize ? AudioTools.Normalize(a) : a;
    }

    /// <summary>A short sound (jump, coin, hit…) as a SWAV, plus a wave archive holding it.</summary>
    public static ConvertResult SoundEffect(Audio input, string name, int rate, int type, bool loop, double loopStartSeconds, bool normalize, bool trim)
    {
        var r = new ConvertResult();
        var a = Prepare(input, rate, false, normalize, trim);
        if (a.Seconds > 30) r.Warnings.Add("Sound effects over 30 seconds use a lot of memory. Long sounds and music work better as Music.");
        var wave = NWave.Encode(a.Channels[0], rate, type, loop, (int)(loopStartSeconds * rate));
        var swav = NWave.BuildSwav(wave);
        r.Files.Add(new OutFile(name + ".swav", swav));
        r.Files.Add(new OutFile(name + ".swar", Swar.Build(new[] { wave })));

        var back = NWave.ParseSwav(swav);
        var pcm = back.Decode();
        if (back.Loop)
        {
            // Let the preview show the loop by playing it twice.
            var loopPart = pcm.Skip(back.LoopStartSample).ToArray();
            pcm = pcm.Concat(loopPart).Concat(loopPart).ToArray();
        }
        r.Audio = new Audio(new[] { pcm }, back.SampleRate);
        r.Preview.Add(AudioTools.Waveform(new Audio(new[] { back.Decode() }, back.SampleRate), loopStartSeconds: back.Loop ? back.LoopStartSample / (double)back.SampleRate : -1));
        r.Facts.Add($"{back.Seconds:0.00} s · {rate:N0} samples a second · mono");
        r.Facts.Add($"Kind: {NWave.TypeNames[type]}");
        r.Facts.Add($"Sound memory: {Kb(wave.LengthWords * 4)}");
        if (loop) r.Facts.Add($"Loops from {back.LoopStartSample / (double)back.SampleRate:0.00} s");
        return r;
    }

    /// <summary>Music or voice as a stream (STRM), plus a sound archive (SDAT) holding it.</summary>
    public static ConvertResult Music(Audio input, string name, int rate, int type, bool stereo, bool loop, double loopStartSeconds, bool normalize)
    {
        var r = new ConvertResult();
        var a = Prepare(input, rate, stereo, normalize, false);
        var strm = NStream.Build(a.Channels, rate, type, loop, (int)(loopStartSeconds * rate));
        r.Files.Add(new OutFile(name + ".strm", strm));
        var sdat = new Sdat();
        sdat.Files.Add(strm);
        sdat.Streams.Add(new SdatStream("STRM_" + name.ToUpperInvariant(), 0, 127, 64, 0));
        r.Files.Add(new OutFile(name + ".sdat", sdat.Build()));

        var back = NStream.Parse(strm);
        var heard = new Audio(back.Samples, back.SampleRate);
        r.Audio = heard;
        r.Preview.Add(AudioTools.Waveform(heard, loopStartSeconds: back.Loop ? back.LoopStart / (double)back.SampleRate : -1));
        r.Facts.Add($"{back.Seconds:0.0} s · {rate:N0} samples a second · {(back.Channels == 2 ? "stereo" : "mono")}");
        r.Facts.Add($"Kind: {NWave.TypeNames[type]}");
        r.Facts.Add($"Size on the cartridge: {Kb(strm.Length)} ({strm.Length / Math.Max(1, back.Seconds) / 1024:0.0} KB per second)");
        if (back.Loop) r.Facts.Add($"Loops back to {back.LoopStart / (double)back.SampleRate:0.00} s" + (type == NWave.Adpcm ? " (moved to the nearest block, as ADPCM requires)" : ""));
        if (strm.Length > 8 * 1024 * 1024) r.Warnings.Add("This is a big file. DS cartridges hold 8–512 MB; try ADPCM, mono, or a lower rate.");
        return r;
    }

    /// <summary>A MIDI song as a DS song with NitroBlocks' built-in instruments.</summary>
    public static ConvertResult Midi(byte[] midiBytes, string name, bool loop, double previewSeconds = 60)
    {
        var r = new ConvertResult();
        var midi = MidiFile.Parse(midiBytes);
        var song = MidiToSseq.Convert(midi, loop);
        var sseq = Sseq.Build(song.Commands);
        var sbnk = ChipBank.BuildBank();
        var swar = ChipBank.BuildWaves();
        r.Files.Add(new OutFile(name + ".sseq", sseq));
        r.Files.Add(new OutFile(name + "_bank.sbnk", sbnk));
        r.Files.Add(new OutFile(name + "_waves.swar", swar));
        var sdat = new Sdat();
        sdat.Files.AddRange(new[] { sseq, sbnk, swar });
        sdat.Sequences.Add(new SdatSeq("SEQ_" + name.ToUpperInvariant(), 0, 0, 100, 64, 64, 0));
        sdat.Banks.Add(new SdatBank("BANK_" + name.ToUpperInvariant(), 1, new[] { 0, 0xFFFF, 0xFFFF, 0xFFFF }));
        sdat.WaveArchives.Add(new SdatWaveArchive("WAVE_" + name.ToUpperInvariant(), 2));
        r.Files.Add(new OutFile(name + ".sdat", sdat.Build()));

        var player = new SongPlayer(Sseq.Commands(sseq), Sbnk.Parse(sbnk), new[] { Swar.Parse(swar) }, 100);
        var (left, right) = player.Render(Math.Min(previewSeconds, song.Seconds + 3), loops: 1);
        r.Audio = new Audio(new[] { left, right }, SongPlayer.OutRate);
        r.Preview.Add(AudioTools.Waveform(r.Audio));
        r.Facts.Add($"{song.Seconds:0.0} s · {song.Tracks} track{(song.Tracks == 1 ? "" : "s")} · up to {song.MaxVoices} notes at once");
        r.Facts.Add("Instruments: " + string.Join(", ", song.Programs.OrderBy(p => p).Select(p => p == MidiToSseq.DrumProgram ? "drums" : ChipBank.Families[p / 8].ToLowerInvariant()).Distinct()));
        r.Facts.Add($"Song: {Kb(sseq.Length)} · instruments: {Kb(sbnk.Length + swar.Length)}");
        if (loop) r.Facts.Add("Loops forever (the preview plays it once)");
        r.Warnings.AddRange(song.Warnings);
        if (song.Seconds > previewSeconds) r.Facts.Add($"The preview plays the first {previewSeconds:0} seconds");
        return r;
    }
}
