namespace NitroBlocks.Nds.Emu;

/// <summary>A memory card for the emulator: blocks of 512 bytes. Only the parts that were written take up memory.</summary>
public sealed class MemoryCard
{
    const int Chunk = 128; // blocks
    readonly byte[]?[] _chunks;
    public long Blocks { get; }
    /// <summary>Cards over 2 GB count in blocks, older ones in bytes.</summary>
    public bool Big { get; init; } = true;
    /// <summary>Counts up with every write, so it's easy to see if something changed.</summary>
    public int Writes { get; private set; }
    public bool Locked;
    /// <summary>For tests: the card stops taking anything after this many more blocks, as if the power went away.</summary>
    public int DiesAfter = int.MaxValue;
    /// <summary>For tests: every how many reads one goes wrong.</summary>
    public int BadRead;
    int _reads;

    public MemoryCard(long blocks) { Blocks = blocks; _chunks = new byte[(blocks + Chunk - 1) / Chunk][]; }

    public bool Read(long block, Span<byte> to)
    {
        if (BadRead > 0 && ++_reads % BadRead == 0) return false;
        return ReadRaw(block, to);
    }

    public bool ReadRaw(long block, Span<byte> to)
    {
        for (int i = 0; i < to.Length; i += 512, block++)
        {
            if (block < 0 || block >= Blocks) return false;
            if (_chunks[block / Chunk] is { } c) c.AsSpan((int)(block % Chunk) * 512, 512).CopyTo(to[i..]); else to.Slice(i, 512).Clear();
        }
        return true;
    }

    public bool Write(long block, ReadOnlySpan<byte> from)
    {
        if (Locked) return false;
        for (int i = 0; i < from.Length; i += 512, block++)
        {
            if (block < 0 || block >= Blocks || DiesAfter <= 0) return false;
            if (DiesAfter != int.MaxValue) DiesAfter--;
            from.Slice(i, 512).CopyTo((_chunks[block / Chunk] ??= new byte[Chunk * 512]).AsSpan((int)(block % Chunk) * 512, 512));
        }
        Writes++;
        return true;
    }

    public byte[] Block(long block, int n = 1) { var b = new byte[n * 512]; ReadRaw(block, b); return b; }

    /// <summary>The whole card as a file that other programs can look into.</summary>
    public void SaveTo(string file)
    {
        using var f = System.IO.File.Create(file);
        var none = new byte[Chunk * 512];
        for (int i = 0; i < _chunks.Length; i++) f.Write(_chunks[i] ?? none, 0, (int)Math.Min(Chunk, Blocks - (long)i * Chunk) * 512);
    }
}
