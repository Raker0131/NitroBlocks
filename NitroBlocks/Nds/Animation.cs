namespace NitroBlocks.Nds;

public sealed record NAnimFrame(int Cell, int Duration);

public sealed class NSequence
{
    public List<NAnimFrame> Frames { get; } = new();
    /// <summary>1 = play once, 2 = loop, 3 = back and forth once, 4 = back and forth forever.</summary>
    public int PlayMode { get; init; } = 2;
}

/// <summary>Sprite animations (NANR): which sprite frame (cell) to show and for how long (in 1/60 s).</summary>
public sealed class NAnim
{
    public List<NSequence> Sequences { get; } = new();

    public static NAnim Parse(byte[] d)
    {
        int s = Nitro.RequireSection(d, "KNBA");
        int count = Bin.U16(d, s + 8);
        long seqAt = s + 8 + Bin.U32(d, s + 0x0C);
        long frameAt = s + 8 + Bin.U32(d, s + 0x10);
        long dataAt = s + 8 + Bin.U32(d, s + 0x14);
        var a = new NAnim();
        for (int i = 0; i < count && i < 4096; i++)
        {
            long q = seqAt + i * 16;
            if (q + 16 > d.Length) break;
            int n = Bin.U16(d, q);
            var seq = new NSequence { PlayMode = (int)Bin.U32(d, q + 8) };
            long f0 = frameAt + Bin.U32(d, q + 12);
            for (int k = 0; k < n && k < 4096; k++)
            {
                long f = f0 + k * 8;
                if (f + 8 > d.Length) break;
                long data = dataAt + Bin.U32(d, f);
                int cell = data + 2 <= d.Length ? Bin.U16(d, data) : 0;
                seq.Frames.Add(new NAnimFrame(cell, Math.Max(1, (int)Bin.U16(d, f + 4))));
            }
            a.Sequences.Add(seq);
        }
        return a;
    }

    public static byte[] Build(IReadOnlyList<NSequence> sequences)
    {
        int total = sequences.Sum(s => s.Frames.Count);
        var seq = new byte[sequences.Count * 16];
        var frames = new byte[total * 8];
        var data = new byte[total * 4];
        int fi = 0;
        for (int i = 0; i < sequences.Count; i++)
        {
            var s = sequences[i];
            Bin.SetU16(seq, i * 16, (ushort)s.Frames.Count);
            Bin.SetU16(seq, i * 16 + 2, 0);
            Bin.SetU32(seq, i * 16 + 4, 0x00010000);   // element type 0 (cell index), animation of cells
            Bin.SetU32(seq, i * 16 + 8, (uint)s.PlayMode);
            Bin.SetU32(seq, i * 16 + 12, (uint)(fi * 8));
            foreach (var f in s.Frames)
            {
                Bin.SetU32(frames, fi * 8, (uint)(fi * 4));
                Bin.SetU16(frames, fi * 8 + 4, (ushort)Math.Clamp(f.Duration, 1, 0xFFFF));
                Bin.SetU16(frames, fi * 8 + 6, 0xBEEF);
                Bin.SetU16(data, fi * 4, (ushort)f.Cell);
                fi++;
            }
        }
        var payload = seq.Concat(frames).Concat(data).ToArray();
        var sec = Nitro.Section("KNBA", 0x18, payload);
        Bin.SetU16(sec, 8, (ushort)sequences.Count);
        Bin.SetU16(sec, 0x0A, (ushort)total);
        Bin.SetU32(sec, 0x0C, 0x18);
        Bin.SetU32(sec, 0x10, (uint)(0x18 + seq.Length));
        Bin.SetU32(sec, 0x14, (uint)(0x18 + seq.Length + frames.Length));
        return Nitro.Wrap("RNAN", 0x0100, sec);
    }
}
