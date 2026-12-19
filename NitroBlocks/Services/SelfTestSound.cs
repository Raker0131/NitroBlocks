using System.IO;
using NitroBlocks.Converters;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Stage 5 self-tests: DS sound formats, the song player, sound/MIDI/text converters, game text.</summary>
static class SelfTestSound
{
    static double AvgError(short[] a, short[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        if (n == 0) return double.MaxValue;
        double sum = 0;
        for (int i = 0; i < n; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / n;
    }

    static int Peak(short[] s) => s.Length == 0 ? 0 : s.Max(x => Math.Abs((int)x));

    static Audio Tone(int rate, double seconds, int channels, double freq = 440, double silenceAround = 0)
    {
        int quiet = (int)(silenceAround * rate), n = (int)(rate * seconds) + quiet * 2;
        var chans = Enumerable.Range(0, channels).Select(c =>
            Enumerable.Range(0, n).Select(i => i < quiet || i >= n - quiet ? (short)0 : (short)(Math.Sin((i - quiet) * 2 * Math.PI * freq * (c + 1) / rate) * 12000)).ToArray()).ToArray();
        return new Audio(chans, rate);
    }

    public static void Run(Action<string, bool> Check, NdsRom rom, string dir)
    {
        // ---------- ADPCM and samples
        var sweep = TestSound.Sweep(16384, 0.5);
        var adpcm = ImaAdpcm.Decode(ImaAdpcm.Encode(sweep), sweep.Length);
        Check("ADPCM keeps the sound close", adpcm.Length == sweep.Length && AvgError(sweep, adpcm) < 600);

        foreach (var type in new[] { NWave.Pcm8, NWave.Pcm16, NWave.Adpcm })
        {
            var w = NWave.Encode(sweep, 16384, type, true, 1000);
            var back = NWave.ParseSwav(NWave.BuildSwav(w));
            var pcm = back.Decode();
            Check($"SWAV {NWave.TypeNames[type]} saved and read back",
                back.Type == type && back.Loop && back.SampleRate == 16384 && pcm.Length >= sweep.Length && pcm.Length < sweep.Length + 9 &&
                AvgError(sweep, pcm) < (type == NWave.Pcm16 ? 1 : 600) && Math.Abs(back.LoopStartSample - 1000) < 8);
        }
        var swar = Swar.Parse(Swar.Build(new[] { NWave.Encode(sweep, 8000, NWave.Pcm8, false), NWave.Encode(sweep, 11025, NWave.Adpcm, false) }));
        Check("wave archive (SWAR) keeps every sample", swar.Count == 2 && swar[0].SampleRate == 8000 && swar[1].Type == NWave.Adpcm && !swar[1].Loop);

        // ---------- streams
        var stereo = Tone(22050, 1.3, 2);
        var s16 = NStream.Parse(NStream.Build(stereo.Channels, 22050, NWave.Pcm16, true, 5000));
        Check("stream (STRM) 16-bit stereo is exact", s16.Channels == 2 && s16.SampleCount == stereo.Length && s16.Samples[0].SequenceEqual(stereo.Channels[0]) && s16.Samples[1].SequenceEqual(stereo.Channels[1]) && s16.Loop && s16.LoopStart == 5000);
        var sAd = NStream.Parse(NStream.Build(new[] { sweep }, 16384, NWave.Adpcm, true, 3000));
        Check("stream ADPCM: blocks and loop point", sAd.Samples[0].Length == sweep.Length && AvgError(sweep, sAd.Samples[0]) < 600 && sAd.LoopStart % 1016 == 0);

        // ---------- instruments
        var bank = Sbnk.Parse(ChipBank.BuildBank());
        var kit = bank[MidiToSseq.DrumProgram];
        Check("instrument bank (SBNK) read back", bank.Count == 129 && bank[0]!.Type == NInstrument.Pcm && bank[16]!.Type == NInstrument.Psg && kit!.Type == NInstrument.DrumSet && kit.Regions.Count == 61 && kit.For(36)!.Wave == 3);
        var split = new NInstrument { Type = NInstrument.KeySplit };
        split.Regions.Add(new NRegion(0, 59, 1, 0, 0, 60, 127, 127, 127, 100, 64));
        split.Regions.Add(new NRegion(60, 127, 1, 1, 0, 72, 127, 127, 127, 100, 64));
        var split2 = Sbnk.Parse(Sbnk.Build(new NInstrument?[] { null, split }));
        Check("key-split instruments read back", split2[0] == null && split2[1]!.Regions.Count == 2 && split2[1]!.For(70)!.Wave == 1 && split2[1]!.For(10)!.BaseKey == 60);

        // ---------- MIDI and songs
        var midi = MidiFile.Parse(TestSound.TuneMidi());
        var song = MidiToSseq.Convert(midi, loop: false);
        Check("MIDI read: notes, tempo, instruments", midi.Division == 96 && midi.Events.Count(e => e.Kind == MidiEvent.NoteOn) == 12 + 6 + 24 && midi.Events.Any(e => e.Kind == MidiEvent.Tempo));
        Check("MIDI → DS song: 3 tracks, right length", song.Tracks == 3 && song.MaxVoices >= 3 && song.Seconds is > 2.8 and < 3.1 && song.Programs.Contains(80) && song.Programs.Contains(MidiToSseq.DrumProgram));
        var player = new SongPlayer(song.Commands, bank, new[] { Swar.Parse(ChipBank.BuildWaves()) });
        var (left, right) = player.Render(20);
        double secs = left.Length / (double)SongPlayer.OutRate;
        Check("song plays and ends on time", secs is > 2.9 and < 4.5 && Peak(left) > 3000 && Peak(right) > 3000);
        var looped = new SongPlayer(MidiToSseq.Convert(midi, loop: true).Commands, bank, new[] { Swar.Parse(ChipBank.BuildWaves()) }).Render(30, loops: 1);
        double loopSecs = looped.Left.Length / (double)SongPlayer.OutRate;
        Check("looping song plays twice-ish then fades", loopSecs is > 5 and < 9 && Peak(looped.Left[^2000..]) < 2000);

        // ---------- sound archive in the test ROM
        var sdatFile = rom.NamedFiles.First(f => f.Path == "sound/sound_data.sdat");
        var sdatBytes = rom.ReadFile(sdatFile.Id);
        var sdat = Sdat.Parse(sdatBytes);
        var entries = SoundArchiveTools.List(sdat);
        Check("sound archive (SDAT) lists songs, streams, samples",
            sdat.Sequences.Count == 1 && sdat.Streams.Count == 1 && sdat.Banks.Count == 1 && sdat.WaveArchives.Count == 2 &&
            sdat.Sequences[0]!.Name == "SEQ_TITLE" && entries.Count == 1 + 1 + 9 + 2);
        var songAudio = SoundArchiveTools.Render(sdat, entries[0], 20);
        Check("archive song plays through its bank", songAudio.Stereo && songAudio.Seconds > 5 && Peak(songAudio.Channels[0]) > 3000);
        var strmAudio = SoundArchiveTools.Render(sdat, entries[1]);
        Check("archive stream plays", Math.Abs(strmAudio.Seconds - 1.5) < 0.01 && Peak(strmAudio.Channels[0]) > 10000);
        var seAudio = SoundArchiveTools.Render(sdat, entries.Last());
        Check("archive sample plays", Math.Abs(seAudio.Seconds - 0.25) < 0.01);
        Check("archive extract makes a SWAV", Bin.Magic(SoundArchiveTools.Extract(sdat, entries.Last()), "SWAV"));

        // ---------- replacing inside the archive
        var wavPath = Path.Combine(dir, "replace.wav");
        File.WriteAllBytes(wavPath, AudioTools.ToWav(Tone(44100, 2.0, 2, 330)));
        var wavBack = AudioTools.LoadWav(File.ReadAllBytes(wavPath));
        Check("WAV saved and read back", wavBack.Rate == 44100 && wavBack.Stereo && Math.Abs(wavBack.Seconds - 2.0) < 0.001);
        var (rep1, _) = SoundArchiveTools.Replace(sdatBytes, entries[1], wavPath);
        var sdat1 = Sdat.Parse(rep1);
        var newStream = NStream.Parse(sdat1.Files[3]);
        Check("replace stream keeps its settings", newStream.SampleRate == 16384 && newStream.Channels == 1 && newStream.Type == NWave.Adpcm && Math.Abs(newStream.Seconds - 2.0) < 0.01);
        Check("replace leaves the other files alone", sdat1.Files[0].SequenceEqual(sdat.Files[0]) && sdat1.Files[2].SequenceEqual(sdat.Files[2]) && sdat1.Files[4].SequenceEqual(sdat.Files[4]) && sdat1.Sequences[0]!.Name == "SEQ_TITLE");
        var (rep2, _) = SoundArchiveTools.Replace(sdatBytes, entries.Last(), wavPath);
        var newWaves = Swar.Parse(Sdat.Parse(rep2).Files[4]);
        Check("replace sample keeps its kind", newWaves.Count == 2 && newWaves[1].Type == NWave.Pcm16 && Math.Abs(newWaves[1].Seconds - 2.0) < 0.01 && newWaves[0].Seconds < 0.3);
        var midPath = Path.Combine(dir, "replace.mid");
        File.WriteAllBytes(midPath, MidiToSseq.WriteMidi(480, new[] { (0, 0L, 960L, 60, 100), (0, 960L, 960L, 64, 100) }, 90));
        var (rep3, notes3) = SoundArchiveTools.Replace(sdatBytes, entries[0], midPath);
        var songAfter = SoundArchiveTools.Render(Sdat.Parse(rep3), entries[0], 30);
        Check($"replace song with MIDI ({notes3.Count} notes, {songAfter.Seconds:0.00}s, peak {Peak(songAfter.Channels[0])})", notes3.Count > 0 && songAfter.Seconds > 2.5 && Peak(songAfter.Channels[0]) > 1000);

        // ---------- converters
        var fx = SoundConverter.SoundEffect(Tone(44100, 0.4, 2, 440, 0.2), "jump", 16384, NWave.Adpcm, false, 0, true, true);
        var fxWave = NWave.ParseSwav(fx.Files[0].Data);
        Check("sound effect: trimmed, mono, right rate", fx.Files.Count == 2 && fxWave.SampleRate == 16384 && Math.Abs(fxWave.Seconds - 0.4) < 0.02 && fx.Audio!.Channels.Length == 1);
        Check("sound effect made louder", Peak(fxWave.Decode()) > 28000);
        var music = SoundConverter.Music(Tone(44100, 3, 2), "theme", 22050, NWave.Pcm16, true, true, 1.0, false);
        var mStream = NStream.Parse(music.Files[0].Data);
        Check("music: stereo stream inside an SDAT", mStream.Channels == 2 && mStream.SampleRate == 22050 && mStream.Loop && mStream.LoopStart == 22050 &&
            Sdat.Parse(music.Files[1].Data).Streams[0]!.Name == "STRM_THEME");
        var midiResult = SoundConverter.Midi(TestSound.TuneMidi(), "tune", false);
        var midiSdat = Sdat.Parse(midiResult.Files[3].Data);
        Check("MIDI converter makes song, bank, waves and SDAT", midiResult.Files.Count == 4 && midiSdat.Sequences.Count == 1 && midiSdat.Banks[0]!.WaveArchives[0] == 0 && midiResult.Audio!.Seconds > 2.9);
        var resampled = AudioTools.Resample(Tone(44100, 1, 1), 11025);
        Check("change of rate keeps the length", resampled.Rate == 11025 && Math.Abs(resampled.Length - 11025) <= 1);

        // ---------- game text
        var storyFile = rom.NamedFiles.First(f => f.Path == "story.bin");
        var storyBytes = Lz.Decompress(rom.ReadFile(storyFile.Id));
        var bmg = Bmg.Parse(storyBytes);
        Check("game text (BMG) read", bmg.Messages.Count == 4 && bmg.EncodingId == Bmg.Utf16 && bmg.MessageText(bmg.Messages[0]) == TestSound.StoryMessages[0] && bmg.Messages[2].Raw.Length == 0);
        var text = bmg.ToText();
        Check("control codes shown as {1A:...}", text.Contains("Hello, {1A:080100000000}!") && text.Contains("[#3 attr=01020303]"));
        var again = Bmg.Parse(storyBytes);
        again.FromText(text);
        Check("unchanged text saves byte for byte", again.Build().SequenceEqual(storyBytes));
        again.FromText(text.Replace("Thanks for playing!", "See you {{soon}}!\r\nBye.").Replace("Press A", "Press B"));
        var edited = Bmg.Parse(again.Build());
        Check("edited text saved, codes and settings kept",
            edited.Messages.Count == 4 && edited.MessageText(edited.Messages[3]) == "See you {{soon}}!\nBye." &&
            edited.MessageText(edited.Messages[1]).Contains("{1A:080100000000}!\nPress B") && edited.Messages[3].Attributes.SequenceEqual(new byte[] { 1, 2, 3, 3 }) &&
            again.TextEncoding.GetString(edited.Messages[3].Raw).StartsWith("See you {soon}"));
        var made = TextConverter.Convert("First message.\r\n\r\nSecond one,\r\ntwo lines.\r\n\r\n\r\nThird.", "talk", Bmg.Utf16);
        var madeBmg = Bmg.Parse(made.Files[0].Data);
        Check("text converter: one message per paragraph", madeBmg.Messages.Count == 3 && madeBmg.MessageText(madeBmg.Messages[1]) == "Second one,\ntwo lines.");
        var western = TextConverter.Convert("Café\r\n\r\n日本", "w", Bmg.Cp1252);
        Check("text converter warns about lost letters", western.Warnings.Any(w => w.Contains("can't store")) && Bmg.Parse(western.Files[0].Data).MessageText(Bmg.Parse(western.Files[0].Data).Messages[0]) == "Café");
        var numbered = Bmg.FromPlainText("[#0]\nHi\n[#1]\n\n[#2]\nBye");
        Check("text with [#n] blocks keeps empty messages", numbered.Messages.Count == 3 && numbered.Messages[1].Raw.Length == 0);
    }
}
