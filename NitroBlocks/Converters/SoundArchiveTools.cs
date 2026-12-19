using System.IO;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public enum SoundKind { Song, Stream, Wave }

/// <summary>One playable thing inside a sound archive.</summary>
public sealed record SoundEntry(SoundKind Kind, int Index, int Sub, string Name, int FileId, int Bytes)
{
    public string KindName => Kind switch { SoundKind.Song => "Song", SoundKind.Stream => "Music stream", _ => "Sound sample" };
    public string Extension => Kind switch { SoundKind.Song => ".sseq", SoundKind.Stream => ".strm", _ => ".swav" };
}

/// <summary>Lists, plays and replaces the songs, streams and samples in an SDAT.</summary>
public static class SoundArchiveTools
{
    public static List<SoundEntry> List(Sdat s)
    {
        var list = new List<SoundEntry>();
        int Size(int id) => id >= 0 && id < s.Files.Count ? s.Files[id].Length : 0;
        for (int i = 0; i < s.Sequences.Count; i++)
            if (s.Sequences[i] is { } q && q.FileId < s.Files.Count) list.Add(new(SoundKind.Song, i, 0, q.Name, q.FileId, Size(q.FileId)));
        for (int i = 0; i < s.Streams.Count; i++)
            if (s.Streams[i] is { } st && st.FileId < s.Files.Count) list.Add(new(SoundKind.Stream, i, 0, st.Name, st.FileId, Size(st.FileId)));
        for (int a = 0; a < s.WaveArchives.Count; a++)
        {
            if (s.WaveArchives[a] is not { } w || w.FileId >= s.Files.Count) continue;
            List<NWave> waves;
            try { waves = Swar.Parse(s.Files[w.FileId]); } catch { continue; }
            for (int k = 0; k < waves.Count; k++)
                list.Add(new(SoundKind.Wave, a, k, $"{w.Name} #{k}", w.FileId, waves[k].LengthWords * 4 + 12));
        }
        return list;
    }

    static List<NWave>? Archive(Sdat s, int warIndex)
    {
        if (warIndex < 0 || warIndex >= s.WaveArchives.Count || s.WaveArchives[warIndex] is not { } w) return null;
        try { return Swar.Parse(s.File(w.FileId)); } catch { return null; }
    }

    public static Audio Render(Sdat s, SoundEntry e, double maxSeconds = 120)
    {
        switch (e.Kind)
        {
            case SoundKind.Song:
            {
                var q = s.Sequences[e.Index]!;
                if (q.Bank >= s.Banks.Count || s.Banks[q.Bank] is not { } bank) throw new InvalidDataException("This song's instrument bank is missing.");
                var archives = bank.WaveArchives.Select(w => w == 0xFFFF ? null : Archive(s, w)).ToList();
                var player = new SongPlayer(Sseq.Commands(s.File(q.FileId)), Sbnk.Parse(s.File(bank.FileId)), archives, q.Volume);
                var (l, r) = player.Render(maxSeconds, loops: 1);
                return new Audio(new[] { l, r }, SongPlayer.OutRate);
            }
            case SoundKind.Stream:
            {
                var st = NStream.Parse(s.File(e.FileId));
                return new Audio(st.Samples, st.SampleRate);
            }
            default:
            {
                var w = Swar.Parse(s.File(e.FileId))[e.Sub];
                return new Audio(new[] { w.Decode() }, w.SampleRate);
            }
        }
    }

    /// <summary>The file on its own (a wave sample becomes a .swav).</summary>
    public static byte[] Extract(Sdat s, SoundEntry e) =>
        e.Kind == SoundKind.Wave ? NWave.BuildSwav(Swar.Parse(s.File(e.FileId))[e.Sub]) : s.File(e.FileId);

    public static string Describe(Sdat s, SoundEntry e)
    {
        try
        {
            switch (e.Kind)
            {
                case SoundKind.Song:
                    var q = s.Sequences[e.Index]!;
                    var bank = q.Bank < s.Banks.Count ? s.Banks[q.Bank] : null;
                    return $"Song (SSEQ) · {FileTypes.FormatSize(e.Bytes)} · instrument bank: {bank?.Name ?? "missing"} · volume {q.Volume}";
                case SoundKind.Stream:
                    var st = NStream.Parse(s.File(e.FileId));
                    return $"Music stream (STRM) · {st.Seconds:0.0} s · {st.SampleRate:N0} Hz · {(st.Channels == 2 ? "stereo" : "mono")} · {NWave.TypeNames[Math.Clamp(st.Type, 0, 2)]}{(st.Loop ? " · loops" : "")}";
                default:
                    var w = Swar.Parse(s.File(e.FileId))[e.Sub];
                    return $"Sound sample · {w.Seconds:0.00} s · {w.SampleRate:N0} Hz · {NWave.TypeNames[w.Type]}{(w.Loop ? " · loops" : "")}";
            }
        }
        catch (Exception ex) { return "Couldn't read this: " + ex.Message; }
    }

    /// <summary>Swaps a stream, sample or song for the user's file, keeping the original's settings.</summary>
    public static (byte[] Sdat, List<string> Notes) Replace(byte[] sdatBytes, SoundEntry e, string path)
    {
        var s = Sdat.Parse(sdatBytes);
        var notes = new List<string>();
        byte[] file;
        switch (e.Kind)
        {
            case SoundKind.Stream:
            {
                var old = NStream.Parse(s.File(e.FileId));
                var a = AudioTools.Load(path);
                a = old.Channels == 2 ? (a.Stereo ? AudioTools.KeepChannels(a, 2) : new Audio(new[] { a.Channels[0], a.Channels[0] }, a.Rate)) : AudioTools.ToMono(a);
                a = AudioTools.Resample(a, old.SampleRate);
                file = NStream.Build(a.Channels, old.SampleRate, old.Type, old.Loop, 0);
                notes.Add($"Made it {old.SampleRate:N0} Hz, {(old.Channels == 2 ? "stereo" : "mono")}, {NWave.TypeNames[Math.Clamp(old.Type, 0, 2)]}, like the original.");
                if (old.Loop) notes.Add("It loops from the start.");
                break;
            }
            case SoundKind.Wave:
            {
                var waves = Swar.Parse(s.File(e.FileId));
                var old = waves[e.Sub];
                var a = AudioTools.Resample(AudioTools.ToMono(AudioTools.Load(path)), old.SampleRate);
                waves[e.Sub] = NWave.Encode(a.Channels[0], old.SampleRate, old.Type, old.Loop, 0);
                file = Swar.Build(waves);
                notes.Add($"Made it {old.SampleRate:N0} Hz, {NWave.TypeNames[old.Type]}, like the original.");
                if (old.Loop) notes.Add("The original looped, so this one loops from its start. Instruments sound best with short sounds.");
                break;
            }
            default:
            {
                var midi = MidiFile.Parse(File.ReadAllBytes(path));
                var song = MidiToSseq.Convert(midi, loop: true);
                file = Sseq.Build(song.Commands);
                notes.Add("The song plays with this game's own instruments, so instrument numbers from the MIDI may sound different.");
                notes.AddRange(song.Warnings);
                break;
            }
        }
        return (Sdat.ReplaceFile(sdatBytes, e.FileId, file), notes);
    }
}
