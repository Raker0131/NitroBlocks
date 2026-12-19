using System.IO;
using System.Text;

namespace NitroBlocks.Nds;

/// <summary>A sound sample (SWAV, or one wave inside a SWAR).</summary>
public sealed class NWave
{
    public const int Pcm8 = 0, Pcm16 = 1, Adpcm = 2;
    public static readonly string[] TypeNames = { "8-bit", "16-bit", "ADPCM (compressed)" };

    public int Type { get; init; }
    public bool Loop { get; init; }
    public int SampleRate { get; init; }
    /// <summary>Loop start and total length, in 32-bit words of data (how the DS counts).</summary>
    public int LoopOffsetWords { get; init; }
    public int LengthWords { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();

    public int SamplesPerWord => Type switch { Pcm8 => 4, Pcm16 => 2, _ => 8 };
    public int SampleCount => Type == Adpcm ? Math.Max(0, LengthWords - 1) * 8 : LengthWords * SamplesPerWord;
    public int LoopStartSample => Type == Adpcm ? Math.Max(0, LoopOffsetWords - 1) * 8 : LoopOffsetWords * SamplesPerWord;
    public double Seconds => SampleRate > 0 ? (double)SampleCount / SampleRate : 0;

    public static int Timer(int rate) => rate <= 0 ? 0 : (int)(16756991L / rate);

    /// <summary>Reads the 12-byte wave info at <paramref name="off"/> and the data after it.</summary>
    public static NWave Read(byte[] d, int off, int end)
    {
        int type = d[off], rate = Bin.U16(d, off + 2), loopOff = Bin.U16(d, off + 6);
        int nonLoop = (int)Bin.U32(d, off + 8);
        int dataLen = Math.Clamp(end - (off + 12), 0, d.Length - (off + 12));
        int words = Math.Min(loopOff + nonLoop, dataLen / 4);
        return new NWave
        {
            Type = Math.Clamp(type, 0, 2), Loop = d[off + 1] != 0, SampleRate = rate == 0 ? 16384 : rate,
            LoopOffsetWords = Math.Min(loopOff, words), LengthWords = words,
            Data = d.AsSpan(off + 12, words * 4).ToArray(),
        };
    }

    public byte[] InfoAndData()
    {
        var o = new byte[12 + LengthWords * 4];
        o[0] = (byte)Type; o[1] = (byte)(Loop ? 1 : 0);
        Bin.SetU16(o, 2, (ushort)SampleRate);
        Bin.SetU16(o, 4, (ushort)Timer(SampleRate));
        Bin.SetU16(o, 6, (ushort)LoopOffsetWords);
        Bin.SetU32(o, 8, (uint)(LengthWords - LoopOffsetWords));
        Array.Copy(Data, 0, o, 12, Math.Min(Data.Length, LengthWords * 4));
        return o;
    }

    public short[] Decode() => Type switch
    {
        Pcm8 => Data.Take(SampleCount).Select(b => (short)((sbyte)b << 8)).ToArray(),
        Pcm16 => Enumerable.Range(0, Math.Min(SampleCount, Data.Length / 2)).Select(i => (short)Bin.U16(Data, i * 2)).ToArray(),
        _ => ImaAdpcm.Decode(Data, SampleCount),
    };

    /// <summary>Makes a wave from 16-bit samples. Loop start is rounded to what the DS allows.</summary>
    public static NWave Encode(short[] samples, int rate, int type, bool loop, int loopStart = 0)
    {
        int per = type switch { Pcm8 => 4, Pcm16 => 2, _ => 8 };
        loopStart = loop ? Math.Clamp(loopStart / per * per, 0, Math.Max(0, samples.Length - per)) : 0;
        byte[] data;
        int loopWords;
        switch (type)
        {
            case Pcm8:
                data = samples.Select(s => (byte)(sbyte)(s >> 8)).ToArray();
                loopWords = loopStart / 4;
                break;
            case Pcm16:
                data = new byte[samples.Length * 2];
                for (int i = 0; i < samples.Length; i++) Bin.SetU16(data, i * 2, (ushort)samples[i]);
                loopWords = loopStart / 2;
                break;
            default:
                data = ImaAdpcm.Encode(samples);
                loopWords = loopStart / 8 + 1;
                break;
        }
        int words = (data.Length + 3) / 4;
        Array.Resize(ref data, words * 4);
        return new NWave { Type = type, Loop = loop, SampleRate = rate, LoopOffsetWords = loop ? loopWords : 0, LengthWords = words, Data = data };
    }

    public static byte[] BuildSwav(NWave w)
    {
        var sec = Nitro.Section("DATA", 0, w.InfoAndData());
        return Nitro.Wrap("SWAV", 0x0100, sec);
    }

    public static NWave ParseSwav(byte[] d)
    {
        int s = Nitro.RequireSection(d, "DATA");
        return Read(d, s + 8, (int)Math.Min(d.Length, s + Bin.U32(d, s + 4)));
    }
}

/// <summary>A wave archive (SWAR): a numbered list of sound samples.</summary>
public static class Swar
{
    public static List<NWave> Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "DATA");
        int count = (int)Bin.U32(d, s + 0x28);
        var offs = Enumerable.Range(0, Math.Min(count, 65535)).Select(i => (int)Bin.U32(d, s + 0x2C + i * 4)).ToList();
        int end = (int)Math.Min(d.Length, s + Bin.U32(d, s + 4));
        var list = new List<NWave>();
        for (int i = 0; i < offs.Count; i++)
        {
            int next = offs.Skip(i + 1).Where(o => o > offs[i]).DefaultIfEmpty(end).Min();
            list.Add(offs[i] + 12 <= d.Length ? NWave.Read(d, offs[i], next) : new NWave());
        }
        return list;
    }

    public static byte[] Build(IReadOnlyList<NWave> waves)
    {
        var bodies = waves.Select(w => w.InfoAndData()).ToList();
        int tableAt = 0x10 + 0x2C;
        int pos = tableAt + waves.Count * 4;
        var payload = new List<byte>(new byte[0x24 + waves.Count * 4]);
        var offsets = new List<int>();
        foreach (var b in bodies)
        {
            while ((0x10 + 8 + payload.Count) % 4 != 0) payload.Add(0);
            offsets.Add(0x10 + 8 + payload.Count);
            payload.AddRange(b);
        }
        var p = payload.ToArray();
        Bin.SetU32(p, 0x20, (uint)waves.Count);
        for (int i = 0; i < offsets.Count; i++) Bin.SetU32(p, 0x24 + i * 4, (uint)offsets[i]);
        return Nitro.Wrap("SWAR", 0x0100, Nitro.Section("DATA", 0, p));
    }
}

/// <summary>A streamed sound (STRM): long music or voice, read from the cartridge while it plays.</summary>
public sealed class NStream
{
    public int Type { get; init; }
    public bool Loop { get; init; }
    public int Channels { get; init; }
    public int SampleRate { get; init; }
    public int LoopStart { get; init; }
    public int SampleCount { get; init; }
    /// <summary>Decoded samples per channel.</summary>
    public short[][] Samples { get; init; } = Array.Empty<short[]>();

    public double Seconds => SampleRate > 0 ? (double)SampleCount / SampleRate : 0;

    public static NStream Parse(byte[] d)
    {
        int h = Nitro.RequireSection(d, "HEAD");
        int type = d[h + 8], ch = Math.Clamp((int)d[h + 0x0A], 1, 2), rate = Bin.U16(d, h + 0x0C);
        int loopStart = (int)Bin.U32(d, h + 0x10), total = (int)Bin.U32(d, h + 0x14);
        int dataAt = (int)Bin.U32(d, h + 0x18), blocks = (int)Bin.U32(d, h + 0x1C);
        int blockSize = (int)Bin.U32(d, h + 0x20), perBlock = (int)Bin.U32(d, h + 0x24);
        int lastSize = (int)Bin.U32(d, h + 0x28), lastSamples = (int)Bin.U32(d, h + 0x2C);
        if (dataAt <= 0 || dataAt >= d.Length) dataAt = Nitro.RequireSection(d, "DATA") + 8;
        var outCh = Enumerable.Range(0, ch).Select(_ => new List<short>(total)).ToArray();
        int pos = dataAt;
        for (int b = 0; b < blocks; b++)
        {
            bool last = b == blocks - 1;
            int size = last ? lastSize : blockSize, n = last ? lastSamples : perBlock;
            int stride = last ? (int)Bin.Align((uint)lastSize, 4) : blockSize;
            for (int c = 0; c < ch; c++)
            {
                if (pos + size > d.Length) break;
                var block = d.AsSpan(pos, size).ToArray();
                outCh[c].AddRange(type switch
                {
                    0 => block.Take(n).Select(x => (short)((sbyte)x << 8)),
                    1 => Enumerable.Range(0, Math.Min(n, size / 2)).Select(i => (short)(block[i * 2] | (block[i * 2 + 1] << 8))),
                    _ => ImaAdpcm.Decode(block, n),
                });
                pos += stride;
            }
        }
        return new NStream
        {
            Type = type, Loop = d[h + 9] != 0, Channels = ch, SampleRate = rate == 0 ? 32768 : rate, LoopStart = loopStart,
            SampleCount = total, Samples = outCh.Select(l => l.ToArray()).ToArray(),
        };
    }

    public static byte[] Build(short[][] channels, int rate, int type, bool loop, int loopStart)
    {
        int ch = channels.Length, total = channels[0].Length;
        const int BlockSize = 0x200;
        int perBlock = type switch { 0 => BlockSize, 1 => BlockSize / 2, _ => (BlockSize - 4) * 2 };
        int blocks = Math.Max(1, (total + perBlock - 1) / perBlock);
        int lastSamples = total - (blocks - 1) * perBlock;
        if (lastSamples <= 0) lastSamples = Math.Min(perBlock, total);
        if (type == 2 && loop) loopStart = loopStart / perBlock * perBlock; // ADPCM can only restart at a block
        loopStart = loop ? Math.Clamp(loopStart, 0, Math.Max(0, total - 1)) : 0;

        byte[] Encode(short[] s, int start, int n) => type switch
        {
            0 => s.AsSpan(start, n).ToArray().Select(x => (byte)(sbyte)(x >> 8)).ToArray(),
            1 => s.AsSpan(start, n).ToArray().SelectMany(x => new[] { (byte)x, (byte)(x >> 8) }).ToArray(),
            _ => ImaAdpcm.Encode(s.AsSpan(start, n)),
        };

        var data = new List<byte>();
        int lastSize = 0;
        for (int b = 0; b < blocks; b++)
        {
            bool last = b == blocks - 1;
            int n = last ? lastSamples : perBlock;
            for (int c = 0; c < ch; c++)
            {
                var block = Encode(channels[c], b * perBlock, n);
                if (last) lastSize = block.Length;
                data.AddRange(block);
                int pad = last ? (int)Bin.Align((uint)block.Length, 4) - block.Length : BlockSize - block.Length;
                for (int i = 0; i < pad; i++) data.Add(0);
            }
        }

        var head = Nitro.Section("HEAD", 0x48, Array.Empty<byte>());
        head[8] = (byte)type; head[9] = (byte)(loop ? 1 : 0); head[0x0A] = (byte)ch;
        Bin.SetU16(head, 0x0C, (ushort)rate);
        Bin.SetU16(head, 0x0E, (ushort)(NWave.Timer(rate) / 32 * 32 == 0 ? NWave.Timer(rate) : NWave.Timer(rate)));
        Bin.SetU32(head, 0x10, (uint)loopStart);
        Bin.SetU32(head, 0x14, (uint)total);
        Bin.SetU32(head, 0x18, (uint)(0x10 + head.Length + 8));
        Bin.SetU32(head, 0x1C, (uint)blocks);
        Bin.SetU32(head, 0x20, BlockSize);
        Bin.SetU32(head, 0x24, (uint)perBlock);
        Bin.SetU32(head, 0x28, (uint)lastSize);
        Bin.SetU32(head, 0x2C, (uint)lastSamples);
        return Nitro.Wrap("STRM", 0x0100, head, Nitro.Section("DATA", 0, data.ToArray()));
    }
}

/// <summary>One playable range of an instrument.</summary>
public sealed record NRegion(int LowKey, int HighKey, int Type, int Wave, int Archive, int BaseKey, int Attack, int Decay, int Sustain, int Release, int Pan);

public sealed class NInstrument
{
    public const int Pcm = 1, Psg = 2, Noise = 3, DirectPcm = 4, DrumSet = 16, KeySplit = 17;
    public int Type { get; init; }
    public List<NRegion> Regions { get; } = new();

    public NRegion? For(int key) => Regions.FirstOrDefault(r => key >= r.LowKey && key <= r.HighKey);
}

/// <summary>An instrument bank (SBNK): how each instrument number sounds.</summary>
public static class Sbnk
{
    static NRegion ReadNote(byte[] d, int at, int type, int lo, int hi) =>
        new(lo, hi, type, Bin.U16(d, at), Bin.U16(d, at + 2), d[at + 4], d[at + 5], d[at + 6], d[at + 7], d[at + 8], d[at + 9]);

    public static List<NInstrument?> Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "DATA");
        int count = (int)Bin.U32(d, s + 0x28);
        var list = new List<NInstrument?>();
        for (int i = 0; i < count && i < 4096; i++)
        {
            int rec = s + 0x2C + i * 4;
            if (rec + 4 > d.Length) break;
            int type = d[rec], off = Bin.U16(d, rec + 1);
            try
            {
                switch (type)
                {
                    case 0: list.Add(null); break;
                    case < 16:
                    {
                        var ins = new NInstrument { Type = type };
                        ins.Regions.Add(ReadNote(d, off, type, 0, 127));
                        list.Add(ins);
                        break;
                    }
                    case NInstrument.DrumSet:
                    {
                        var ins = new NInstrument { Type = type };
                        int lo = d[off], hi = d[off + 1];
                        for (int k = lo; k <= hi; k++)
                        {
                            int e = off + 2 + (k - lo) * 12;
                            ins.Regions.Add(ReadNote(d, e + 2, Bin.U16(d, e), k, k));
                        }
                        list.Add(ins);
                        break;
                    }
                    case NInstrument.KeySplit:
                    {
                        var ins = new NInstrument { Type = type };
                        int lo = 0, n = 0;
                        for (int r = 0; r < 8 && d[off + r] != 0; r++) n++;
                        for (int r = 0; r < n; r++)
                        {
                            int hi = d[off + r];
                            int e = off + 8 + r * 12;
                            ins.Regions.Add(ReadNote(d, e + 2, Bin.U16(d, e), lo, hi));
                            lo = hi + 1;
                        }
                        list.Add(ins);
                        break;
                    }
                    default: list.Add(null); break;
                }
            }
            catch { list.Add(null); }
        }
        return list;
    }

    static void WriteNote(List<byte> o, NRegion r)
    {
        o.AddRange(BitConverter.GetBytes((ushort)r.Wave));
        o.AddRange(BitConverter.GetBytes((ushort)r.Archive));
        o.AddRange(new[] { (byte)r.BaseKey, (byte)r.Attack, (byte)r.Decay, (byte)r.Sustain, (byte)r.Release, (byte)r.Pan });
    }

    public static byte[] Build(IReadOnlyList<NInstrument?> instruments)
    {
        int recAt = 0x10 + 0x2C;
        int dataAt = recAt + instruments.Count * 4;
        var body = new List<byte>();
        var recs = new List<(int Type, int Off)>();
        foreach (var ins in instruments)
        {
            if (ins == null || ins.Regions.Count == 0) { recs.Add((0, 0)); continue; }
            while ((dataAt + body.Count) % 2 != 0) body.Add(0);
            recs.Add((ins.Type, dataAt + body.Count));
            switch (ins.Type)
            {
                case NInstrument.DrumSet:
                    int lo = ins.Regions.Min(r => r.LowKey), hi = ins.Regions.Max(r => r.HighKey);
                    body.Add((byte)lo); body.Add((byte)hi);
                    for (int k = lo; k <= hi; k++)
                    {
                        var r = ins.For(k) ?? ins.Regions[0];
                        body.AddRange(BitConverter.GetBytes((ushort)r.Type));
                        WriteNote(body, r);
                    }
                    break;
                case NInstrument.KeySplit:
                    var regions = ins.Regions.Take(8).ToList();
                    for (int i = 0; i < 8; i++) body.Add(i < regions.Count ? (byte)regions[i].HighKey : (byte)0);
                    foreach (var r in regions)
                    {
                        body.AddRange(BitConverter.GetBytes((ushort)r.Type));
                        WriteNote(body, r);
                    }
                    break;
                default:
                    WriteNote(body, ins.Regions[0]);
                    break;
            }
        }
        var payload = new byte[0x24 + instruments.Count * 4 + body.Count];
        Bin.SetU32(payload, 0x20, (uint)instruments.Count);
        for (int i = 0; i < recs.Count; i++)
        {
            payload[0x24 + i * 4] = (byte)recs[i].Type;
            Bin.SetU16(payload, 0x24 + i * 4 + 1, (ushort)recs[i].Off);
        }
        body.ToArray().CopyTo(payload, 0x24 + instruments.Count * 4);
        return Nitro.Wrap("SBNK", 0x0100, Nitro.Section("DATA", 0, payload));
    }
}

/// <summary>A song (SSEQ): music commands for up to 16 tracks.</summary>
public static class Sseq
{
    /// <summary>The command bytes (offsets inside commands count from the start of these bytes).</summary>
    public static byte[] Commands(byte[] d)
    {
        int s = Nitro.RequireSection(d, "DATA");
        int start = (int)Bin.U32(d, s + 8);
        int end = (int)Math.Min(d.Length, s + Bin.U32(d, s + 4));
        if (start < s + 12 || start > end) start = s + 12;
        return d.AsSpan(start, end - start).ToArray();
    }

    public static byte[] Build(byte[] commands)
    {
        var payload = new byte[4 + commands.Length];
        Bin.SetU32(payload, 0, 0x1C);
        commands.CopyTo(payload, 4);
        return Nitro.Wrap("SSEQ", 0x0100, Nitro.Section("DATA", 0, payload));
    }
}

// ============================================================================ SDAT

public sealed record SdatSeq(string Name, int FileId, int Bank, int Volume, int ChannelPriority, int PlayerPriority, int Player);
public sealed record SdatBank(string Name, int FileId, int[] WaveArchives);
public sealed record SdatWaveArchive(string Name, int FileId);
public sealed record SdatStream(string Name, int FileId, int Volume, int Priority, int Player);

/// <summary>A sound archive (SDAT): songs, instrument banks, wave archives and streams with their settings.</summary>
public sealed class Sdat
{
    public List<SdatSeq?> Sequences { get; } = new();
    public List<SdatBank?> Banks { get; } = new();
    public List<SdatWaveArchive?> WaveArchives { get; } = new();
    public List<SdatStream?> Streams { get; } = new();
    public List<string?> SequenceArchives { get; } = new();
    public List<byte[]> Files { get; } = new();

    public static bool IsSdat(byte[] d) => d.Length >= 0x40 && Bin.Magic(d, "SDAT");

    static List<string?> Names(byte[] d, int symb, int list)
    {
        var names = new List<string?>();
        if (symb <= 0 || list <= 0 || symb + list + 4 > d.Length) return names;
        int at = symb + list, n = (int)Math.Min(Bin.U32(d, at), 65535);
        for (int i = 0; i < n && at + 4 + i * 4 + 4 <= d.Length; i++)
        {
            int o = (int)Bin.U32(d, at + 4 + i * 4);
            if (o == 0 || symb + o >= d.Length) { names.Add(null); continue; }
            int p = symb + o, e = p;
            while (e < d.Length && d[e] != 0) e++;
            names.Add(Encoding.ASCII.GetString(d, p, e - p));
        }
        return names;
    }

    public static Sdat Parse(byte[] d)
    {
        if (!IsSdat(d)) throw new InvalidDataException("This isn't a sound archive (SDAT).");
        int symb = (int)Bin.U32(d, 0x10), info = (int)Bin.U32(d, 0x18), fat = (int)Bin.U32(d, 0x20);
        if (symb != 0 && (symb + 8 > d.Length || !Bin.Magic(d.AsSpan(symb), "SYMB"))) symb = 0;
        var s = new Sdat();
        string Name(List<string?> names, int i, string prefix) => i < names.Count && !string.IsNullOrEmpty(names[i]) ? names[i]! : $"{prefix}_{i:000}";

        List<int> Entries(int kind)
        {
            var list = new List<int>();
            int rec = info + (int)Bin.U32(d, info + 8 + kind * 4);
            if (rec <= info || rec + 4 > d.Length) return list;
            int n = (int)Math.Min(Bin.U32(d, rec), 65535);
            for (int i = 0; i < n && rec + 4 + i * 4 + 4 <= d.Length; i++)
            {
                int o = (int)Bin.U32(d, rec + 4 + i * 4);
                list.Add(o == 0 ? 0 : info + o);
            }
            return list;
        }
        List<string?> SymNames(int kind) => symb == 0 ? new() : Names(d, symb, (int)Bin.U32(d, symb + 8 + kind * 4));

        var seqNames = SymNames(0);
        foreach (var (e, i) in Entries(0).Select((e, i) => (e, i)))
            s.Sequences.Add(e == 0 || e + 12 > d.Length ? null :
                new SdatSeq(Name(seqNames, i, "SEQ"), Bin.U16(d, e), Bin.U16(d, e + 4), d[e + 6], d[e + 7], d[e + 8], d[e + 9]));
        var arcNames = SymNames(1);
        foreach (var (e, i) in Entries(1).Select((e, i) => (e, i))) s.SequenceArchives.Add(e == 0 ? null : Name(arcNames, i, "SEQARC"));
        var bankNames = SymNames(2);
        foreach (var (e, i) in Entries(2).Select((e, i) => (e, i)))
            s.Banks.Add(e == 0 || e + 12 > d.Length ? null :
                new SdatBank(Name(bankNames, i, "BANK"), Bin.U16(d, e), Enumerable.Range(0, 4).Select(k => (int)Bin.U16(d, e + 4 + k * 2)).ToArray()));
        var warNames = SymNames(3);
        foreach (var (e, i) in Entries(3).Select((e, i) => (e, i)))
            s.WaveArchives.Add(e == 0 || e + 4 > d.Length ? null : new SdatWaveArchive(Name(warNames, i, "WAVE"), Bin.U16(d, e)));
        var strmNames = SymNames(7);
        foreach (var (e, i) in Entries(7).Select((e, i) => (e, i)))
            s.Streams.Add(e == 0 || e + 12 > d.Length ? null : new SdatStream(Name(strmNames, i, "STRM"), Bin.U16(d, e), d[e + 4], d[e + 5], d[e + 6]));

        int nFiles = (int)Math.Min(Bin.U32(d, fat + 8), 65535);
        for (int i = 0; i < nFiles; i++)
        {
            int e = fat + 12 + i * 16;
            if (e + 8 > d.Length) break;
            int off = (int)Bin.U32(d, e), size = (int)Bin.U32(d, e + 4);
            s.Files.Add(off > 0 && off + size <= d.Length ? d.AsSpan(off, size).ToArray() : Array.Empty<byte>());
        }
        return s;
    }

    public byte[] File(int id) => id >= 0 && id < Files.Count ? Files[id] : throw new InvalidDataException($"Sound file {id} is missing.");

    /// <summary>Returns a copy of an SDAT with one inner file swapped (everything else kept byte for byte).</summary>
    public static byte[] ReplaceFile(byte[] d, int fileId, byte[] data)
    {
        int fat = (int)Bin.U32(d, 0x20), fileBlock = (int)Bin.U32(d, 0x28);
        int n = (int)Bin.U32(d, fat + 8);
        if (fileId < 0 || fileId >= n) throw new ArgumentOutOfRangeException(nameof(fileId));
        var files = new List<byte[]>();
        for (int i = 0; i < n; i++)
        {
            int e = fat + 12 + i * 16;
            files.Add(i == fileId ? data : d.AsSpan((int)Bin.U32(d, e), (int)Bin.U32(d, e + 4)).ToArray());
        }
        // Everything before the FILE block stays; the FILE block is rebuilt.
        var head = d.AsSpan(0, fileBlock).ToArray();
        var block = new List<byte>(new byte[0x10]);
        var offsets = new List<(int, int)>();
        foreach (var f in files)
        {
            while ((fileBlock + block.Count) % 0x20 != 0) block.Add(0);
            offsets.Add((fileBlock + block.Count, f.Length));
            block.AddRange(f);
        }
        while (block.Count % 4 != 0) block.Add(0);
        var b = block.ToArray();
        Encoding.ASCII.GetBytes("FILE").CopyTo(b, 0);
        Bin.SetU32(b, 4, (uint)b.Length);
        Bin.SetU32(b, 8, (uint)files.Count);
        var o = head.Concat(b).ToArray();
        for (int i = 0; i < offsets.Count; i++)
        {
            Bin.SetU32(o, fat + 12 + i * 16, (uint)offsets[i].Item1);
            Bin.SetU32(o, fat + 12 + i * 16 + 4, (uint)offsets[i].Item2);
        }
        Bin.SetU32(o, 8, (uint)o.Length);
        Bin.SetU32(o, 0x2C, (uint)b.Length);
        return o;
    }

    // ------------------------------------------------------------------ building a new archive

    public byte[] Build()
    {
        // SYMB
        var symb = new List<byte>(new byte[0x40]);
        var symbOffsets = new int[8];
        void NameList(int kind, IEnumerable<string?> names)
        {
            var list = names.ToList();
            while (symb.Count % 4 != 0) symb.Add(0);
            symbOffsets[kind] = symb.Count;
            int table = symb.Count;
            symb.AddRange(BitConverter.GetBytes((uint)list.Count));
            symb.AddRange(new byte[list.Count * 4]);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == null) continue;
                var at = symb.Count;
                var bytes = BitConverter.GetBytes((uint)at);
                for (int k = 0; k < 4; k++) symb[table + 4 + i * 4 + k] = bytes[k];
                symb.AddRange(Encoding.ASCII.GetBytes(list[i]!));
                symb.Add(0);
            }
        }
        NameList(0, Sequences.Select(x => x?.Name));
        NameList(1, Array.Empty<string?>());
        NameList(2, Banks.Select(x => x?.Name));
        NameList(3, WaveArchives.Select(x => x?.Name));
        NameList(4, new[] { "PLAYER_BGM" });
        NameList(5, Array.Empty<string?>());
        NameList(6, Array.Empty<string?>());
        NameList(7, Streams.Select(x => x?.Name));
        while (symb.Count % 4 != 0) symb.Add(0);
        var symbBytes = symb.ToArray();
        Encoding.ASCII.GetBytes("SYMB").CopyTo(symbBytes, 0);
        Bin.SetU32(symbBytes, 4, (uint)symbBytes.Length);
        for (int k = 0; k < 8; k++) Bin.SetU32(symbBytes, 8 + k * 4, (uint)symbOffsets[k]);

        // INFO
        var info = new List<byte>(new byte[0x40]);
        var infoOffsets = new int[8];
        void Records<T>(int kind, IReadOnlyList<T?> items, Func<T, byte[]> entry) where T : class
        {
            while (info.Count % 4 != 0) info.Add(0);
            infoOffsets[kind] = info.Count;
            int table = info.Count;
            info.AddRange(BitConverter.GetBytes((uint)items.Count));
            info.AddRange(new byte[items.Count * 4]);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] == null) continue;
                var bytes = BitConverter.GetBytes((uint)info.Count);
                for (int k = 0; k < 4; k++) info[table + 4 + i * 4 + k] = bytes[k];
                info.AddRange(entry(items[i]!));
            }
        }
        Records(0, Sequences, q =>
        {
            var e = new byte[12];
            Bin.SetU16(e, 0, (ushort)q.FileId); Bin.SetU16(e, 4, (ushort)q.Bank);
            e[6] = (byte)q.Volume; e[7] = (byte)q.ChannelPriority; e[8] = (byte)q.PlayerPriority; e[9] = (byte)q.Player;
            return e;
        });
        Records(1, Array.Empty<object>(), _ => Array.Empty<byte>());
        Records(2, Banks, b =>
        {
            var e = new byte[12];
            Bin.SetU16(e, 0, (ushort)b.FileId);
            for (int k = 0; k < 4; k++) Bin.SetU16(e, 4 + k * 2, (ushort)(k < b.WaveArchives.Length ? b.WaveArchives[k] : 0xFFFF));
            return e;
        });
        Records(3, WaveArchives, w => { var e = new byte[4]; Bin.SetU16(e, 0, (ushort)w.FileId); return e; });
        Records(4, new object[] { new() }, _ =>
        {
            var e = new byte[8];
            e[0] = 1; Bin.SetU16(e, 2, 0xFFFF); Bin.SetU32(e, 4, 0);
            return e;
        });
        Records(5, Array.Empty<object>(), _ => Array.Empty<byte>());
        Records(6, Array.Empty<object>(), _ => Array.Empty<byte>());
        Records(7, Streams, st =>
        {
            var e = new byte[12];
            Bin.SetU16(e, 0, (ushort)st.FileId); e[4] = (byte)st.Volume; e[5] = (byte)st.Priority; e[6] = (byte)st.Player;
            return e;
        });
        while (info.Count % 4 != 0) info.Add(0);
        var infoBytes = info.ToArray();
        Encoding.ASCII.GetBytes("INFO").CopyTo(infoBytes, 0);
        Bin.SetU32(infoBytes, 4, (uint)infoBytes.Length);
        for (int k = 0; k < 8; k++) Bin.SetU32(infoBytes, 8 + k * 4, (uint)infoOffsets[k]);

        int symbAt = 0x40, infoAt = symbAt + symbBytes.Length, fatAt = infoAt + infoBytes.Length;
        int fatSize = 12 + Files.Count * 16;
        int fileAt = (int)Bin.Align((uint)(fatAt + fatSize), 0x20);
        var o = new List<byte>(new byte[0x40]);
        o.AddRange(symbBytes);
        o.AddRange(infoBytes);
        var fat = new byte[fatSize];
        Encoding.ASCII.GetBytes("FAT ").CopyTo(fat, 0);
        Bin.SetU32(fat, 4, (uint)fatSize);
        Bin.SetU32(fat, 8, (uint)Files.Count);
        o.AddRange(fat);
        while (o.Count < fileAt) o.Add(0);
        o.AddRange(new byte[0x10]);
        for (int i = 0; i < Files.Count; i++)
        {
            while (o.Count % 0x20 != 0) o.Add(0);
            var bytes = BitConverter.GetBytes((uint)o.Count);
            for (int k = 0; k < 4; k++) o[fatAt + 12 + i * 16 + k] = bytes[k];
            var size = BitConverter.GetBytes((uint)Files[i].Length);
            for (int k = 0; k < 4; k++) o[fatAt + 12 + i * 16 + 4 + k] = size[k];
            o.AddRange(Files[i]);
        }
        while (o.Count % 4 != 0) o.Add(0);
        var r = o.ToArray();
        Encoding.ASCII.GetBytes("SDAT").CopyTo(r, 0);
        r[4] = 0xFF; r[5] = 0xFE; r[6] = 0x00; r[7] = 0x01;
        Bin.SetU32(r, 8, (uint)r.Length);
        Bin.SetU16(r, 12, 0x40);
        Bin.SetU16(r, 14, 4);
        Bin.SetU32(r, 0x10, (uint)symbAt); Bin.SetU32(r, 0x14, (uint)symbBytes.Length);
        Bin.SetU32(r, 0x18, (uint)infoAt); Bin.SetU32(r, 0x1C, (uint)infoBytes.Length);
        Bin.SetU32(r, 0x20, (uint)fatAt); Bin.SetU32(r, 0x24, (uint)fatSize);
        Bin.SetU32(r, 0x28, (uint)fileAt); Bin.SetU32(r, 0x2C, (uint)(r.Length - fileAt));
        Encoding.ASCII.GetBytes("FILE").CopyTo(r, fileAt);
        Bin.SetU32(r, fileAt + 4, (uint)(r.Length - fileAt));
        Bin.SetU32(r, fileAt + 8, (uint)Files.Count);
        return r;
    }
}
