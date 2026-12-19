namespace NitroBlocks.Nds;

/// <summary>The DS flavor of IMA-ADPCM: 4 bits per sample, low nibble first.</summary>
public static class ImaAdpcm
{
    static readonly int[] Steps =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411,
        1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493,
        10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    };
    static readonly int[] IndexMove = { -1, -1, -1, -1, 2, 4, 6, 8 };

    public static void Step(int nibble, ref int sample, ref int index)
    {
        int step = Steps[index];
        int diff = step >> 3;
        if ((nibble & 1) != 0) diff += step >> 2;
        if ((nibble & 2) != 0) diff += step >> 1;
        if ((nibble & 4) != 0) diff += step;
        sample = (nibble & 8) != 0 ? Math.Max(sample - diff, -0x7FFF) : Math.Min(sample + diff, 0x7FFF);
        index = Math.Clamp(index + IndexMove[nibble & 7], 0, 88);
    }

    /// <summary>Decodes a block that starts with the 4-byte header (first sample, step index).</summary>
    public static short[] Decode(ReadOnlySpan<byte> d, int maxSamples = int.MaxValue)
    {
        if (d.Length < 4) return Array.Empty<short>();
        int sample = (short)(d[0] | (d[1] << 8)), index = Math.Clamp((int)d[2], 0, 88);
        int n = Math.Min((d.Length - 4) * 2, maxSamples);
        var o = new short[n];
        for (int i = 0; i < n; i++)
        {
            int b = d[4 + i / 2];
            Step((i & 1) == 0 ? b & 0xF : b >> 4, ref sample, ref index);
            o[i] = (short)sample;
        }
        return o;
    }

    /// <summary>Encodes samples as one block with the 4-byte header.</summary>
    public static byte[] Encode(ReadOnlySpan<short> s)
    {
        var o = new byte[4 + (s.Length + 1) / 2];
        int sample = s.Length > 0 ? s[0] : 0, index = 0;
        // Pick a starting step size that suits the opening of the sound.
        if (s.Length > 1)
        {
            int firstDiff = Math.Abs(s[Math.Min(1, s.Length - 1)] - s[0]);
            while (index < 88 && Steps[index] < firstDiff) index++;
        }
        o[0] = (byte)sample; o[1] = (byte)(sample >> 8); o[2] = (byte)index;
        for (int i = 0; i < s.Length; i++)
        {
            int diff = s[i] - sample, step = Steps[index], nibble = 0;
            if (diff < 0) { nibble = 8; diff = -diff; }
            if (diff >= step) { nibble |= 4; diff -= step; }
            if (diff >= step >> 1) { nibble |= 2; diff -= step >> 1; }
            if (diff >= step >> 2) nibble |= 1;
            Step(nibble, ref sample, ref index);
            o[4 + i / 2] |= (byte)((i & 1) == 0 ? nibble : nibble << 4);
        }
        return o;
    }
}
