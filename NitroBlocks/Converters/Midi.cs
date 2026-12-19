using System.IO;
using System.Text;

namespace NitroBlocks.Converters;

/// <summary>One MIDI event at an absolute time (in the file's ticks).</summary>
public sealed record MidiEvent(long Tick, int Channel, int Kind, int A, int B, int Order)
{
    public const int NoteOff = 0x80, NoteOn = 0x90, Control = 0xB0, Program = 0xC0, Bend = 0xE0, Tempo = 0x100;
}

/// <summary>A standard MIDI file (.mid), types 0 and 1.</summary>
public sealed class MidiFile
{
    public int Division { get; private init; } = 96;
    public List<MidiEvent> Events { get; } = new();
    public string? Title { get; private set; }

    static int ReadVar(byte[] d, ref int p)
    {
        int v = 0;
        for (int i = 0; i < 4 && p < d.Length; i++)
        {
            int b = d[p++];
            v = (v << 7) | (b & 0x7F);
            if ((b & 0x80) == 0) break;
        }
        return v;
    }

    static int BE16(byte[] d, int p) => (d[p] << 8) | d[p + 1];
    static int BE32(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];

    public static MidiFile Parse(byte[] d)
    {
        int p = 0;
        // Some files have a RIFF "RMID" wrapper.
        if (d.Length > 20 && Encoding.ASCII.GetString(d, 0, 4) == "RIFF")
        {
            int at = Array.IndexOf(d, (byte)'M');
            while (at >= 0 && at + 4 <= d.Length && Encoding.ASCII.GetString(d, at, 4) != "MThd") at = Array.IndexOf(d, (byte)'M', at + 1);
            if (at >= 0) p = at;
        }
        if (d.Length < p + 14 || Encoding.ASCII.GetString(d, p, 4) != "MThd") throw new InvalidDataException("This isn't a MIDI file.");
        int format = BE16(d, p + 8), tracks = BE16(d, p + 10), division = BE16(d, p + 12);
        if ((division & 0x8000) != 0) throw new InvalidDataException("This MIDI file counts time in video frames (SMPTE), which isn't supported. Save it with beats instead.");
        if (format == 2) throw new InvalidDataException("MIDI type 2 files (separate patterns) aren't supported.");
        var f = new MidiFile { Division = Math.Max(1, division) };
        p += 8 + BE32(d, p + 4);
        int order = 0;
        for (int t = 0; t < tracks && p + 8 <= d.Length; t++)
        {
            string id = Encoding.ASCII.GetString(d, p, 4);
            int len = BE32(d, p + 4);
            int q = p + 8, end = Math.Min(d.Length, q + len);
            p = end;
            if (id != "MTrk") { t--; continue; }
            long tick = 0;
            int status = 0;
            while (q < end)
            {
                tick += ReadVar(d, ref q);
                if (q >= end) break;
                int b = d[q];
                if (b >= 0x80) { status = b; q++; }
                if (status == 0xFF)
                {
                    int type = d[q++];
                    int ml = ReadVar(d, ref q);
                    if (type == 0x51 && ml == 3) f.Events.Add(new MidiEvent(tick, 0, MidiEvent.Tempo, (d[q] << 16) | (d[q + 1] << 8) | d[q + 2], 0, order++));
                    if (type == 0x03 && f.Title == null && t == 0) f.Title = Encoding.Latin1.GetString(d, q, Math.Min(ml, end - q));
                    q += ml;
                    status = 0;
                    if (type == 0x2F) break;
                    continue;
                }
                if (status is 0xF0 or 0xF7) { q += ReadVar(d, ref q); status = 0; continue; }
                int kind = status & 0xF0, ch = status & 0x0F;
                int a = q < end ? d[q++] : 0;
                int b2 = kind is 0xC0 or 0xD0 ? 0 : q < end ? d[q++] : 0;
                if (kind == 0x90 && b2 == 0) kind = 0x80;
                if (kind is 0x80 or 0x90 or 0xB0 or 0xC0 or 0xE0)
                    f.Events.Add(new MidiEvent(tick, ch, kind, a, kind == 0xE0 ? (b2 << 7) | a : b2, order++));
            }
        }
        f.Events.Sort((x, y) => x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick) : x.Order.CompareTo(y.Order));
        return f;
    }
}

/// <summary>Turns a MIDI file into a DS song (SSEQ command bytes).</summary>
public static class MidiToSseq
{
    public const int DrumProgram = 128;
    const int Ticks = 48; // DS songs use 48 ticks per beat

    public sealed record Result(byte[] Commands, int Tracks, int MaxVoices, double Seconds, HashSet<int> Programs, List<string> Warnings);

    static void Var(List<byte> o, long v)
    {
        v = Math.Clamp(v, 0, 0x0FFFFFFF);
        var tmp = new Stack<byte>();
        tmp.Push((byte)(v & 0x7F));
        while ((v >>= 7) > 0) tmp.Push((byte)(0x80 | (v & 0x7F)));
        o.AddRange(tmp);
    }

    static void Rest(List<byte> o, long ticks)
    {
        if (ticks <= 0) return;
        o.Add(0x80);
        Var(o, ticks);
    }

    public static Result Convert(MidiFile midi, bool loop)
    {
        long T(long t) => (long)Math.Round(t * (double)Ticks / midi.Division);
        var warnings = new List<string>();

        // Pair notes.
        var notes = new List<(int Ch, long Start, long End, int Key, int Vel)>();
        var open = new Dictionary<(int, int), Queue<(long, int)>>();
        foreach (var e in midi.Events)
        {
            if (e.Kind == MidiEvent.NoteOn)
            {
                if (!open.TryGetValue((e.Channel, e.A), out var q)) open[(e.Channel, e.A)] = q = new();
                q.Enqueue((e.Tick, e.B));
            }
            else if (e.Kind == MidiEvent.NoteOff && open.TryGetValue((e.Channel, e.A), out var q) && q.Count > 0)
            {
                var (start, vel) = q.Dequeue();
                notes.Add((e.Channel, T(start), Math.Max(T(start) + 1, T(e.Tick)), e.A, vel));
            }
        }
        foreach (var ((ch, key), q) in open)
            foreach (var (start, vel) in q) notes.Add((ch, T(start), T(start) + Ticks, key, vel));
        if (notes.Count == 0) throw new InvalidDataException("This MIDI file has no notes.");

        long songEnd = notes.Max(n => n.End);
        var channels = notes.Select(n => n.Ch).Distinct().OrderBy(c => c).ToList();
        if (channels.Count > 16) channels = channels.Take(16).ToList();

        // Most notes playing at once (the DS has 16 sound channels).
        var edges = notes.SelectMany(n => new[] { (n.Start, 1), (n.End, -1) }).OrderBy(x => x.Item1).ThenBy(x => x.Item2).ToList();
        int cur = 0, maxVoices = 0;
        foreach (var (_, dlt) in edges) { cur += dlt; maxVoices = Math.Max(maxVoices, cur); }
        if (maxVoices > 16) warnings.Add($"Up to {maxVoices} notes play at the same time, but the DS can only play 16. Some notes will be cut off.");

        var programs = new HashSet<int>();
        var streams = new List<List<byte>>();
        var loopPoints = new List<int>();
        foreach (var ch in channels)
        {
            var o = new List<byte>();
            o.Add(0xC7); o.Add(0x00);           // don't wait for notes: chords and overlaps play together
            int startProgram = ch == 9 ? DrumProgram : midi.Events.Where(e => e.Channel == ch && e.Kind == MidiEvent.Program && T(e.Tick) == 0).Select(e => e.A).LastOrDefault();
            o.Add(0x81); Var(o, startProgram);
            programs.Add(startProgram);
            o.Add(0xC1); o.Add(100);
            o.Add(0xC0); o.Add(64);
            o.Add(0xC5); o.Add(2);
            loopPoints.Add(o.Count);

            var events = new List<(long Tick, int Order, Action<List<byte>> Write)>();
            int order = 0;
            foreach (var n in notes.Where(n => n.Ch == ch))
            {
                var nn = n;
                events.Add((n.Start, 1000 + order++, w => { w.Add((byte)nn.Key); w.Add((byte)Math.Clamp(nn.Vel, 1, 127)); Var(w, nn.End - nn.Start); }));
            }
            foreach (var e in midi.Events.Where(e => e.Channel == ch || (e.Kind == MidiEvent.Tempo && ch == channels[0])))
            {
                var ee = e;
                long t = T(e.Tick);
                switch (e.Kind)
                {
                    case MidiEvent.Tempo:
                        int bpm = Math.Clamp((int)Math.Round(60000000.0 / Math.Max(1, ee.A)), 1, 1023);
                        events.Add((t, order++, w => { w.Add(0xE1); w.Add((byte)bpm); w.Add((byte)(bpm >> 8)); }));
                        break;
                    case MidiEvent.Program when ch != 9 && t > 0:
                        programs.Add(ee.A);
                        events.Add((t, order++, w => { w.Add(0x81); Var(w, ee.A); }));
                        break;
                    case MidiEvent.Control when ee.A == 7:
                        events.Add((t, order++, w => { w.Add(0xC1); w.Add((byte)ee.B); }));
                        break;
                    case MidiEvent.Control when ee.A == 10:
                        events.Add((t, order++, w => { w.Add(0xC0); w.Add((byte)ee.B); }));
                        break;
                    case MidiEvent.Control when ee.A == 11:
                        events.Add((t, order++, w => { w.Add(0xD5); w.Add((byte)ee.B); }));
                        break;
                    case MidiEvent.Bend:
                        int bend = Math.Clamp((ee.B - 8192) / 64, -128, 127);
                        events.Add((t, order++, w => { w.Add(0xC4); w.Add((byte)(sbyte)bend); }));
                        break;
                }
            }
            long at = 0;
            foreach (var (tick, _, write) in events.OrderBy(e => e.Tick).ThenBy(e => e.Order))
            {
                Rest(o, tick - at);
                at = tick;
                write(o);
            }
            Rest(o, songEnd - at);
            streams.Add(o);
        }

        // Lay out: track 0 opens the others, then each track's commands; jumps use absolute offsets.
        var header = new List<byte>();
        ushort mask = 0;
        for (int i = 0; i < streams.Count; i++) mask |= (ushort)(1 << i);
        header.Add(0xFE); header.Add((byte)mask); header.Add((byte)(mask >> 8));
        int openAt = header.Count;
        for (int i = 1; i < streams.Count; i++) header.AddRange(new byte[5]);

        var all = new List<byte>(header);
        var starts = new List<int>();
        for (int i = 0; i < streams.Count; i++)
        {
            starts.Add(all.Count);
            all.AddRange(streams[i]);
            if (loop)
            {
                int target = starts[i] + loopPoints[i];
                all.Add(0x94); all.Add((byte)target); all.Add((byte)(target >> 8)); all.Add((byte)(target >> 16));
            }
            else all.Add(0xFF);
        }
        for (int i = 1; i < streams.Count; i++)
        {
            int p = openAt + (i - 1) * 5;
            all[p] = 0x93; all[p + 1] = (byte)i;
            all[p + 2] = (byte)starts[i]; all[p + 3] = (byte)(starts[i] >> 8); all[p + 4] = (byte)(starts[i] >> 16);
        }

        // Song length in seconds, following tempo changes.
        double seconds = 0; long last = 0; double bpmNow = 120;
        foreach (var e in midi.Events.Where(e => e.Kind == MidiEvent.Tempo))
        {
            long t = Math.Min(T(e.Tick), songEnd);
            seconds += (t - last) / (Ticks * bpmNow / 60.0);
            last = t;
            bpmNow = 60000000.0 / Math.Max(1, e.A);
        }
        seconds += (songEnd - last) / (Ticks * bpmNow / 60.0);
        if (channels.Count < notes.Select(n => n.Ch).Distinct().Count()) warnings.Add("Only the first 16 MIDI channels were used.");
        return new Result(all.ToArray(), streams.Count, maxVoices, seconds, programs, warnings);
    }

    /// <summary>Writes a simple MIDI file (used for tests and examples).</summary>
    public static byte[] WriteMidi(int division, IEnumerable<(int Ch, long Start, long Length, int Key, int Vel)> notes, int bpm = 120, IEnumerable<(int Ch, int Program)>? programs = null)
    {
        var ev = new List<(long T, byte[] Data)>();
        int us = 60000000 / bpm;
        ev.Add((0, new byte[] { 0xFF, 0x51, 3, (byte)(us >> 16), (byte)(us >> 8), (byte)us }));
        foreach (var (ch, prog) in programs ?? Array.Empty<(int, int)>()) ev.Add((0, new[] { (byte)(0xC0 | ch), (byte)prog }));
        foreach (var n in notes)
        {
            ev.Add((n.Start, new[] { (byte)(0x90 | n.Ch), (byte)n.Key, (byte)n.Vel }));
            ev.Add((n.Start + n.Length, new[] { (byte)(0x80 | n.Ch), (byte)n.Key, (byte)0 }));
        }
        var track = new List<byte>();
        long at = 0;
        foreach (var (t, data) in ev.Select((e, i) => (e, i)).OrderBy(x => x.e.T).ThenBy(x => x.e.Data[0] >> 4 == 8 ? 0 : 1).ThenBy(x => x.i).Select(x => x.e))
        {
            long delta = t - at; at = t;
            var tmp = new Stack<byte>();
            tmp.Push((byte)(delta & 0x7F));
            while ((delta >>= 7) > 0) tmp.Push((byte)(0x80 | (delta & 0x7F)));
            track.AddRange(tmp);
            track.AddRange(data);
        }
        track.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
        var o = new List<byte>();
        o.AddRange(Encoding.ASCII.GetBytes("MThd"));
        o.AddRange(new byte[] { 0, 0, 0, 6, 0, 0, 0, 1, (byte)(division >> 8), (byte)division });
        o.AddRange(Encoding.ASCII.GetBytes("MTrk"));
        o.AddRange(new[] { (byte)(track.Count >> 24), (byte)(track.Count >> 16), (byte)(track.Count >> 8), (byte)track.Count });
        o.AddRange(track);
        return o.ToArray();
    }
}
