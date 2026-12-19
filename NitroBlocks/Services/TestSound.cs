using NitroBlocks.Converters;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Small made-up sounds, songs and text for the test ROM and self-tests.</summary>
public static class TestSound
{
    public static readonly string[] StoryMessages =
    {
        "Once upon a time, a tiny DS game was opened in NitroBlocks Studio.",
        "Hello, {name}!\nPress A to start.",
        "",
        "Thanks for playing!",
    };

    /// <summary>A little tune: melody, bass and drums, 120 beats a minute, 96 ticks a beat.</summary>
    public static byte[] TuneMidi()
    {
        var notes = new List<(int, long, long, int, int)>();
        int[] melody = { 72, 74, 76, 77, 79, 77, 76, 74, 72, 76, 79, 84 };
        for (int i = 0; i < melody.Length; i++) notes.Add((0, i * 48L, 44, melody[i], 100));
        int[] bass = { 48, 43, 45, 41, 48, 43 };
        for (int i = 0; i < bass.Length; i++) notes.Add((1, i * 96L, 90, bass[i], 90));
        for (int b = 0; b < 12; b++)
        {
            notes.Add((9, b * 48L, 10, b % 2 == 0 ? 36 : 38, 110));
            notes.Add((9, b * 48L + 24, 10, 42, 70));
        }
        return MidiToSseq.WriteMidi(96, notes, 120, new[] { (0, 80), (1, 33) });
    }

    public static short[] Sweep(int rate, double seconds)
    {
        int n = (int)(rate * seconds);
        double phase = 0;
        var o = new short[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate;
            phase += (220 + 440 * t / seconds) / rate;
            o[i] = (short)(Math.Sin(phase * 2 * Math.PI) * 20000 * Math.Min(1, (seconds - t) * 8));
        }
        return o;
    }

    public static byte[] Sdat()
    {
        var song = MidiToSseq.Convert(MidiFile.Parse(TuneMidi()), loop: true);
        var s = new Sdat();
        s.Files.Add(Sseq.Build(song.Commands));                                       // 0 song
        s.Files.Add(ChipBank.BuildBank());                                           // 1 bank
        s.Files.Add(ChipBank.BuildWaves());                                          // 2 waves for the bank
        s.Files.Add(NStream.Build(new[] { Sweep(16384, 1.5) }, 16384, NWave.Adpcm, false, 0)); // 3 stream
        var blip = Sweep(16384, 0.25);
        s.Files.Add(Swar.Build(new[] { NWave.Encode(blip, 16384, NWave.Pcm8, false), NWave.Encode(blip, 16384, NWave.Pcm16, false) })); // 4 sound effects
        s.Sequences.Add(new SdatSeq("SEQ_TITLE", 0, 0, 100, 64, 64, 0));
        s.Banks.Add(new SdatBank("BANK_CHIP", 1, new[] { 0, 0xFFFF, 0xFFFF, 0xFFFF }));
        s.WaveArchives.Add(new SdatWaveArchive("WAVE_CHIP", 2));
        s.WaveArchives.Add(new SdatWaveArchive("WAVE_SE", 4));
        s.Streams.Add(new SdatStream("STRM_SWEEP", 3, 127, 64, 0));
        return s.Build();
    }

    public static byte[] StoryBmg()
    {
        var b = new Bmg { EncodingId = Bmg.Utf16, AttributeSize = 4 };
        foreach (var text in StoryMessages)
        {
            // {name} becomes a control code, the way games insert the player's name.
            var raw = new List<byte>();
            var parts = text.Split("{name}");
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) raw.AddRange(new byte[] { 0x1A, 0x00, 0x08, 0x01, 0x00, 0x00, 0x00, 0x00 });
                raw.AddRange(System.Text.Encoding.Unicode.GetBytes(parts[i]));
            }
            b.Messages.Add(new BmgMessage { Raw = raw.ToArray(), Attributes = new byte[] { 1, 2, 3, (byte)b.Messages.Count } });
        }
        return b.Build();
    }
}
