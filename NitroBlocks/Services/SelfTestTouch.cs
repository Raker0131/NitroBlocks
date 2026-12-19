using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests: the game thinks you touch where you really touch, on every kind of console.</summary>
static partial class SelfTestGame
{
    /// <summary>How far off (in pixels) touches are at the top, in the middle and at the bottom, and the farthest anywhere.</summary>
    static (int[] Down, int Most) TouchError(byte[] rom, Action<NdsMachine> how, Action<NdsMachine>? after = null)
    {
        var m = new NdsMachine();
        how(m);
        m.Boot(rom);
        after?.Invoke(m);
        for (int i = 0; i < 60; i++) m.RunFrame();
        (int X, int Y) At(int x, int y)
        {
            (m.TouchX, m.TouchY, m.TouchDown) = (x, y, true);
            for (int i = 0; i < 3; i++) m.RunFrame();
            const int shared = 0x3FE000; // the engine's place for what the ARM7 reads
            return ((int)NdsMachine.R32(m.MainRam, shared + 8) - x, (int)NdsMachine.R32(m.MainRam, shared + 12) - y);
        }
        int most = 0;
        for (int y = 2; y < 192; y += 21) for (int x = 2; x < 256; x += 36) { var (a, b) = At(x, y); most = Math.Max(most, Math.Max(Math.Abs(a), Math.Abs(b))); }
        return (new[] { 32, 96, 150, 185 }.Select(y => At(128, y).Y).ToArray(), most);
    }

    public static void Touch(Action<string, bool> Check)
    {
        var p = Starter();
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("goto", B("touchx"), B("touchy")) })));
        byte[] rom = GameBuilder.Build(p).Rom;
        void NoFlash(NdsMachine m) => Array.Fill(m.Firmware, (byte)0xFF);
        void Try(string name, int allowed, Action<NdsMachine> how, Action<NdsMachine>? after = null)
        {
            var (down, most) = TouchError(rom, how, after);
            Check($"touch: {name}: off by at most {most} pixels (going down the screen: {string.Join(", ", down)})", most <= allowed);
        }
        Try("DS", 1, m => { });
        Try("DS with a flashcard menu", 1, m => m.MessyBoot = true);
        Try("DSi in its own mode", 1, m => m.DsiBoot = true);
        Try("DSi whose menu chose the DS touch screen", 1, m => { m.DsiBoot = true; m.DsiChipReady = true; m.MessyBoot = true; });
        Try("a console that doesn't let its settings be read", 1, m => { }, NoFlash);
        Try("the newer of two settings counts", 1, m => m.DsiBoot = true, m =>
        {
            // The old copy belongs to a screen that was set up differently.
            NdsMachine.W16(m.Firmware, 0x3FE5A, 0x500);
            NdsMachine.W16(m.Firmware, 0x3FE72, NdsMachine.Crc16Bios(0xFFFF, m.Firmware, 0x3FE00, 0x70));
            NdsMachine.W16(m.Firmware, 0x3FF70, 1);
        });
        Try("damaged settings are ignored", 1, m => m.DsiBoot = true, m => NdsMachine.W16(m.Firmware, 0x3FE5A, 0x500));
        // Seen on the user's DSi XL: straight lines became zigzags.
        Try("a DSi XL, whose readings shake", 1, m => { m.DsiBoot = true; m.TouchShake = 5; });
        var xl = new NdsMachine { DsiBoot = true, TouchShake = 5, TouchX = 100, TouchY = 40, TouchDown = true };
        xl.Boot(rom);
        int Told(int n) => (int)NdsMachine.R32(xl.MainRam, 0x3FE000 + n * 4);
        for (int i = 0; i < 60; i++) xl.RunFrame();
        var line = new List<int>();
        for (int i = 0; i < 100; i++) { xl.TouchY++; xl.RunFrame(); line.Add(Told(2)); }
        Check($"touch: a straight line on a DSi XL is straight ({line.Min()} to {line.Max()})", line.Max() - line.Min() <= 1 && Math.Abs(line[^1] - 100) <= 1 && Math.Abs(Told(3) - 140) <= 2);
        // Lifting the stylus gives one reading from somewhere else.
        (xl.TouchX, xl.TouchY) = (20, 185);
        xl.RunFrame();
        bool calm = Told(1) == 1 && Math.Abs(Told(2) - 100) <= 1 && Told(3) < 145;
        xl.TouchDown = false;
        for (int i = 0; i < 3; i++) xl.RunFrame();
        Check($"touch: no jump when the stylus is lifted ({Told(2)}, {Told(3)})", calm && Told(1) == 0 && Told(3) < 145);
        int taps = 0;
        (xl.TouchX, xl.TouchShake, xl.TouchDown) = (200, 0, true);
        xl.RunFrame();
        xl.TouchDown = false;
        for (int i = 0; i < 4; i++) { xl.RunFrame(); taps += Told(1); }
        Check($"touch: the shortest tap still counts, once ({taps}, at {Told(2)})", taps == 1 && Math.Abs(Told(2) - 200) <= 1);
        // A fast stroke: 50 pixels from picture to picture.
        (xl.TouchX, xl.TouchDown) = (10, true);
        for (int i = 0; i < 4; i++) xl.RunFrame();
        var fast = new List<int>();
        for (int i = 0; i < 4; i++) { xl.TouchX += 50; xl.RunFrame(); fast.Add(Told(2)); }
        for (int i = 0; i < 3; i++) xl.RunFrame();
        Check($"touch: fast strokes keep up ({string.Join(", ", fast)}, then {Told(2)})", fast[^1] > 160 && fast.Zip(fast.Skip(1)).All(p => p.First <= p.Second) && Math.Abs(Told(2) - 210) <= 1);
        // Every touch screen is a little different, so this is only about right.
        var (rough, _) = TouchError(rom, m => m.DsiBoot = true, NoFlash);
        Check($"touch: no settings anywhere: still close ({string.Join(", ", rough)})", rough.All(v => Math.Abs(v) <= 10) && rough.Any(v => v != 0));
    }
}
