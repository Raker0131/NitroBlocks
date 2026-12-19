using System.Text;
using NitroBlocks.Game;
using System.Windows;
using Block = NitroBlocks.Game.Block;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for stage 12: patch files, mod blocks and putting code into games.</summary>
static partial class SelfTestGame
{
    public static void Mods(Action<string, bool> Check)
    {
        PatchFiles(Check);
        ModOfficial(Check);
        ModOwnGame(Check);
        ModPage(Check);
    }

    // ================================================================ patch files

    static void PatchFiles(Action<string, bool> Check)
    {
        var rnd = new Random(5);
        var a = new byte[300_000];
        rnd.NextBytes(a);
        Array.Fill(a, (byte)0xFF, 200_000, 30_000);
        var cases = new List<(string Name, byte[] B)> { ("nothing", (byte[])a.Clone()) };
        var b = (byte[])a.Clone();
        for (int i = 0; i < 200; i++) b[rnd.Next(b.Length)] ^= 0x55;
        b[0x454F46 % a.Length] ^= 1;
        cases.Add(("single bytes", b));
        cases.Add(("a part that moved, and new things at the end", a[..1000].Concat(new byte[700]).Concat(a[1000..120_000]).Concat(a[150_000..]).Concat(a[4_000..90_000]).Concat(Encoding.ASCII.GetBytes("hello")).ToArray()));
        cases.Add(("a shorter file", a[..123_456]));
        cases.Add(("something else entirely", Enumerable.Range(0, 5000).Select(i => (byte)(i * i >> 3)).ToArray()));
        cases.Add(("an empty file", Array.Empty<byte>()));
        foreach (var (name, now) in cases)
            foreach (var kind in new[] { PatchKind.Bps, PatchKind.Xdelta, PatchKind.Ips })
            {
                string? wrong = null;
                try { var p = Patches.Create(kind, a, now); if (Patches.Detect(p) != kind || !Patches.Apply(a, p).AsSpan().SequenceEqual(now)) wrong = "not the same"; if (name.StartsWith("a part") && kind != PatchKind.Ips && p.Length > 2000) wrong = $"{p.Length} bytes"; }
                catch (PatchError ex) { wrong = ex.Message; }
                Check($"patches: {kind}, {name}{(wrong == null ? "" : ": " + wrong)}", wrong == null);
            }
        var big = new byte[20_000_000];
        for (int i = 0; i < big.Length; i += 1 + i % 7) big[i] = (byte)(i * 7 >> 5);
        var far = (byte[])big.Clone();
        far[0x454F46] ^= 3; far[0x454F47] ^= 3;
        Check("patches: IPS at the place that spells EOF", Patches.Apply(big, Patches.Create(PatchKind.Ips, big, far)).AsSpan().SequenceEqual(far));
        far[^5] ^= 9;
        Check("patches: more than 16 MB", !Ips.Fits(big, far) && Says(() => Patches.Create(PatchKind.Ips, big, far), "16 MB") && Patches.Create(PatchKind.Xdelta, big, far).Length < 200 && Patches.Create(PatchKind.Bps, big, far).Length < 200);

        bool Says(Action act, string what) { try { act(); return false; } catch (PatchError ex) { return ex.Message.Contains(what); } }
        var bps = Patches.Create(PatchKind.Bps, a, b, "My mod");
        var other = (byte[])a.Clone(); other[7] ^= 1;
        Check("patches: the wrong game is noticed", Says(() => Patches.Apply(other, bps), "another game") && Says(() => Patches.Apply(a[..1000], Patches.Create(PatchKind.Xdelta, a, b)), "another game"));
        var hurt = (byte[])bps.Clone(); hurt[60] ^= 4;
        Check("patches: damaged files are noticed", Says(() => Patches.Apply(a, hurt), "damaged") && Says(() => Patches.Apply(a, bps[..50]), "damaged") && Says(() => Patches.Apply(a, new byte[40]), "isn't a patch") && Says(() => Patches.Apply(a, "PATCH"u8.ToArray()), "damaged"));
        // Known answers: the CRC everyone uses, and a patch with LZMA-packed parts that another program made.
        Check("patches: checksum", Crc32.Compute("123456789"u8) == 0xCBF43926 && Crc32.Compute("12345678901234567890"u8[..9]) == 0xCBF43926);
        var src = Enumerable.Range(0, 3000).Select(i => (byte)(i * 7 + i / 50)).ToArray();
        var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("NitroBlocks reads packed xdelta patches. ", 30)));
        var packed = Convert.FromBase64String("1sPEAAECBZc4AIELpHoBcgwDVKFHv4lP/Td6WFoAAAD/EtlBAgAhARYAAAB0L+Wj4ATOADZdACcaSodGygNwpKkAghQ4bE0tOjDDA/o0FqkG3f6eTJ0JYu8q7JXvUKxoMkJLh9aYBwJBIs2gAAAAAAABSs8JAAAAV83be6gACvwCAAAAAABZWhOHaAGJThOPUACDdACHaA==");
        Check("patches: xdelta with LZMA inside", Patches.Apply(src, packed).AsSpan().SequenceEqual(src[..1000].Concat(text).Concat(src[1000..]).Concat(Enumerable.Repeat((byte)'Z', 500)).ToArray()));
    }

    // ================================================================ a game like the ones made with Nintendo's tools

    const uint OfficialArm = 0x02005000, OfficialThumb = 0x02005200, Out = 0x02300000;

    /// <summary>
    /// A made-up game that starts like official ones do: a packed main program with a list of parts that go to fast memory,
    /// an interrupt handler in there, functions in ARM and Thumb code, an overlay, and files right behind the program.
    /// Every frame it calls its two functions and keeps their results at Out.
    /// </summary>
    static byte[] OfficialGame(bool packed)
    {
        const uint Ram = 0x02000000, Itcm = 0x01FF8000;
        var a = new ArmAsm(Ram);
        while (a.Position < 0x800) a.Word(0xE7FFDEFF);
        // ---- start-up code
        Label list = new("list"), listEnd = new("listEnd"), parts = new("parts"), table = new("table"), main = new("main");
        a.LoadConst(0, 0x00012078); a.Mcr(15, 0, 0, 1, 0, 0);
        a.LoadConst(0, 0x027E000A); a.Mcr(15, 0, 0, 9, 1, 0);
        a.LoadConst(0, 0x20); a.Mcr(15, 0, 0, 9, 1, 1);
        a.LoadConst(0, 0x00053078); a.Mcr(15, 0, 0, 1, 0, 0);
        a.MsrImm(0xD2); a.LoadConst(ArmAsm.SP, 0x027E3F80);
        a.MsrImm(0x1F); a.LoadConst(ArmAsm.SP, 0x027E3F00);
        // Unpack, from the end to the start.
        var unpacked = new Label(); var next = new Label(); var bit = new Label(); var copy = new Label(); var after = new Label();
        a.LoadAddress(4, table);
        a.Ldr(0, 4, 0x14);
        a.Cmp(0, 0); a.B(unpacked, Cond.EQ);
        a.Ldr(1, 0, -8); a.Ldr(2, 0, -4);
        a.Add(2, 0, Op2.R(2));                       // where it ends unpacked
        a.Sub(3, 0, Op2.R(1, Shift.LSR, 24));        // the last packed byte
        a.Bic(1, 1, 0xFF000000u); a.Sub(1, 0, Op2.R(1)); // the first
        a.Mark(next);
        a.Cmp(3, Op2.R(1)); a.B(unpacked, Cond.LS);
        a.Sub(3, 3, 1); a.Ldrb(5, 3); a.Mov(6, 8);
        a.Mark(bit);
        a.Sub(6, 6, 1, s: true); a.B(next, Cond.MI);
        a.Cmp(3, Op2.R(1)); a.B(unpacked, Cond.LS);
        a.Tst(5, 0x80);
        a.Mov(5, Op2.R(5, Shift.LSL, 1));
        a.B(copy, Cond.NE);
        a.Sub(3, 3, 1); a.Ldrb(7, 3); a.Sub(2, 2, 1); a.Strb(7, 2);
        a.B(bit);
        a.Mark(copy);
        a.Sub(3, 3, 2); a.Ldrb(7, 3, 1); a.Ldrb(8, 3);
        a.Orr(8, 8, Op2.R(7, Shift.LSL, 8)); a.Bic(8, 8, 0xF000); a.Add(8, 8, 3);
        a.Mov(7, Op2.R(7, Shift.LSR, 4)); a.Add(7, 7, 3);
        a.Mark(after);
        a.Sub(2, 2, 1); a.LdrR(9, 2, 8, 0, true); a.Strb(9, 2);
        a.Sub(7, 7, 1, s: true); a.B(after, Cond.NE);
        a.B(bit);
        a.Mark(unpacked);
        // Copy the parts in the list.
        var part = new Label(); var words = new Label(); var zeros = new Label(); var zeroed = new Label(); var copied = new Label(); var ready = new Label();
        a.Ldr(1, 4, 0); a.Ldr(2, 4, 4); a.Ldr(3, 4, 8);
        a.Mark(part);
        a.Cmp(1, Op2.R(2)); a.B(ready, Cond.CS);
        a.LdrPost(5, 1, 4); a.LdrPost(6, 1, 4); a.LdrPost(7, 1, 4);
        a.Add(6, 5, Op2.R(6));
        a.Mark(words);
        a.Cmp(5, Op2.R(6)); a.LdrPost(8, 3, 4, Cond.CC); a.StrPost(8, 5, 4, Cond.CC); a.B(words, Cond.CC);
        a.Add(7, 5, Op2.R(7)); a.Mov(8, 0);
        a.Mark(zeros);
        a.Cmp(5, Op2.R(7)); a.StrPost(8, 5, 4, Cond.CC); a.B(zeros, Cond.CC);
        a.B(part);
        a.Mark(ready);
        // Clear the memory behind the program, where the list was too.
        a.Ldr(1, 4, 12); a.Ldr(2, 4, 16); a.Mov(3, 0);
        a.Mark(zeroed);
        a.Cmp(1, Op2.R(2)); a.StrPost(3, 1, 4, Cond.CC); a.B(zeroed, Cond.CC);
        a.LoadAddress(0, main); a.Bx(0);
        a.Pool();
        a.Mark(table);
        int at = a.Position;
        for (int i = 0; i < 7; i++) a.Word(0);
        a.Word(CodeProgram.Magic1); a.Word(CodeProgram.Magic2);

        // ---- the game
        while (a.Position < 0x4800) a.Word(0xE1A00000);
        a.Mark(main);
        a.LoadConst(0, 0x027E3FFC); a.LoadConst(1, Itcm + 0x40); a.Str(1, 0);
        a.Poke32(0x04000304, 0x820F);
        a.Poke16(0x04000004, 8);
        a.Poke32(0x04000210, 1 | 1 << 3);
        a.Poke16(0x04000100, 0xF000); a.Poke16(0x04000102, 0xC1); // a timer that interrupts all the time
        a.Poke32(0x04000208, 1);
        var loop = a.Here("loop");
        a.LoadConst(4, Out);
        var wait = a.Here();
        a.Ldr(0, 4, 0); a.Ldr(1, 4, 4); a.Cmp(0, Op2.R(1)); a.B(wait, Cond.EQ);
        a.Str(0, 4, 4);
        // Its own division, which mods mustn't disturb: 1000 / 7.
        a.LoadConst(5, 0x04000280);
        a.Mov(0, 0); a.Str(0, 5); a.LoadConst(0, 1000); a.Str(0, 5, 0x10); a.Mov(0, 7); a.Str(0, 5, 0x18); a.Mov(0, 0); a.Str(0, 5, 0x1C);
        a.Mov(0, 5); a.Mov(1, 6); a.Mov(2, 7); a.Mov(3, 8);
        a.LoadConst(12, OfficialArm); a.Cmp(0, 5); a.BlxR(12); a.Str(0, 4, 8);
        a.LoadConst(0, 40); a.Mov(1, 2);
        a.LoadConst(12, OfficialThumb | 1); a.BlxR(12); a.Str(0, 4, 12);
        a.Ldr(0, 5, 0x20); a.Str(0, 4, 16);
        a.LoadConst(12, OfficialThumb + 0x43); a.BlxR(12); a.Str(0, 4, 20);
        a.B(loop);
        a.Pool();
        while (a.Position < OfficialArm - Ram) a.Word(0xE1A00000);
        // int arm(a, b, c, d) { return flagsequal ? a + b * c + d + 1000000 : -1 } = 1000055
        a.LoadConst(12, 1000003);                    // a number near the code
        a.Push(4, ArmAsm.LR);
        a.Mla(0, 1, 2, 0);
        a.Add(0, 0, Op2.R(3));
        a.Add(0, 0, Op2.R(12));
        a.Sub(0, 0, 3, Cond.EQ);                     // needs the flags it was called with
        a.Pop(4, ArmAsm.PC);
        a.Pool();
        while (a.Position < OfficialThumb - Ram) a.Word(0xE1A00000);
        // int thumb(a, b) { return a * b + 5 + 0x12345 } with a call and a number, in Thumb code
        a.T(0xB510);                                 // push {r4, lr}
        a.T(0x4C05);                                 // ldr r4, [pc, #20] (at +4+20 = +24)
        a.T(0xF000); a.T(0xF80C);                    // bl +32
        a.T(0x1900);                                 // adds r0, r0, r4
        a.T(0x3005);                                 // adds r0, #5
        a.T(0xBD10);                                 // pop {r4, pc}
        while (a.Position < OfficialThumb - Ram + 24) a.T(0x46C0);
        a.Word(0x12345);
        a.T(0x46C0); a.T(0x46C0);
        a.T(0x4348); a.T(0x4770);                    // at +32: muls r0, r1; bx lr
        while (a.Position < OfficialThumb - Ram + 0x42) a.T(0x46C0);
        a.T(0xB500); a.T(0x2107); a.T(0x2003); a.T(0x1840); a.T(0x3001); a.T(0x1C00); a.T(0x1C00); a.T(0xBD00); // at +0x42: gives 11
        a.T(0x46C0);
        while (a.Position < 0x9000) a.Word((uint)(a.Position / 64 * 64));
        // ---- the parts: an interrupt handler for fast memory
        a.Mark(parts);
        int from = a.Position;
        while (a.Position < from + 0x40) a.Word(0xE1A00000);
        a.Push(4, ArmAsm.LR);
        a.LoadConst(12, 0x04000210);
        a.Ldr(0, 12, 4);
        a.Str(0, 12, 4);
        a.LoadConst(1, 0x027E3FF8); a.Ldr(2, 1); a.Orr(2, 2, Op2.R(0)); a.Str(2, 1);
        a.Tst(0, 1);
        a.LoadConst(1, Out);
        a.Ldr(2, 1, 0, Cond.NE); a.Add(2, 2, 1, Cond.NE); a.Str(2, 1, 0, Cond.NE);
        a.Ldr(2, 1, 24, Cond.EQ); a.Add(2, 2, 1, Cond.EQ); a.Str(2, 1, 24, Cond.EQ);
        a.Pop(4, ArmAsm.PC);
        a.Pool();
        a.Align(32);
        int size = a.Position - from;
        a.Mark(list);
        a.Word(Itcm); a.Word((uint)size); a.Word(64);
        a.Mark(listEnd);
        var d = a.ToArray();
        uint At(Label l) => Ram + (uint)l.Offset;
        Bin.SetU32(d, at, At(list)); Bin.SetU32(d, at + 4, At(listEnd)); Bin.SetU32(d, at + 8, At(parts)); Bin.SetU32(d, at + 12, At(parts)); Bin.SetU32(d, at + 16, At(parts) + 0x8000);
        if (packed) { int full = d.Length; d = Blz.Compress(d, 0x4000); if (d.Length >= full) throw new InvalidOperationException(); Bin.SetU32(d, at + 0x14, Ram + (uint)d.Length); }

        var s = new ArmAsm(0x037F8000);
        s.LoadConst(0, 0x027FFFA8); s.LoadConst(1, 0x04000136); s.LoadConst(3, 0xC00);
        var again = s.Here();
        s.Ldrh(2, 1); s.Mov(2, Op2.R(2, Shift.LSL, 10)); s.And(2, 2, Op2.R(3)); s.Strh(2, 0); // X and Y for the other processor
        s.B(again);
        var arm7 = s.ToArray();

        var rom = new List<byte>(new byte[0x4000]);
        uint Append(byte[] x) { uint p = (uint)rom.Count; rom.AddRange(x); while (rom.Count % 4 != 0) rom.Add(0xFF); return p; }
        uint p9 = Append(d);
        Append(new byte[12]);
        uint f1 = Append(Encoding.ASCII.GetBytes("a file right behind the program")), p7 = Append(arm7);
        var code = new byte[0x200];
        for (int i = 0; i < code.Length; i += 4) Bin.SetU32(code, i, 0xE1A00000 | (uint)(i >> 2 & 7));
        var ov = Blz.Compress(code);
        uint f0 = Append(ov);
        var y9 = new byte[32];
        Bin.SetU32(y9, 4, 0x02200000); Bin.SetU32(y9, 8, (uint)code.Length); Bin.SetU32(y9, 0x1C, 0x1000000u | (uint)ov.Length);
        uint y = Append(y9), fnt = Append(new byte[] { 8, 0, 0, 0, 1, 0, 1, 0, 5, (byte)'a', (byte)'.', (byte)'t', (byte)'x', (byte)'t', 0 }), fat = Append(new byte[16]);
        while (rom.Count % 0x200 != 0) rom.Add(0xFF);
        var o = rom.ToArray();
        Bin.SetU32(o, p9 + (uint)d.Length, CodeProgram.Magic1); Bin.SetU32(o, p9 + (uint)d.Length + 4, (uint)at);
        Encoding.ASCII.GetBytes("OFFICIAL").CopyTo(o, 0); Encoding.ASCII.GetBytes("ATST01").CopyTo(o, 12);
        foreach (var (where, v) in new (uint, uint)[] { (0x20, p9), (0x24, Ram + 0x800), (0x28, Ram), (0x2C, (uint)d.Length), (0x30, p7), (0x34, 0x037F8000), (0x38, 0x037F8000), (0x3C, (uint)arm7.Length), (0x40, fnt), (0x44, 15), (0x48, fat), (0x4C, 16), (0x50, y), (0x54, 32), (0x80, (uint)o.Length), (0x84, 0x4000),
            (fat, f0), (fat + 4, f0 + (uint)ov.Length), (fat + 8, f1), (fat + 12, f1 + 31) }) Bin.SetU32(o, where, v);
        Bin.SetU16(o, 0x15E, Crc16.Compute(o, 0, 0x15E));
        return o;
    }

    static GameProject ModProject(NdsRom rom, params Block[][] scripts)
    {
        var p = ModBuilder.NewProject(rom);
        p.Stage.Scripts.Clear();
        foreach (var s in scripts) p.Stage.Scripts.Add(Script(0, 0, s));
        return p;
    }

    static string Hex(uint a) => $"0x{a:X8}";

    static void ModOfficial(Action<string, bool> Check)
    {
        foreach (bool packed in new[] { false, true })
        {
            string kind = packed ? "a packed official-style game" : "an official-style game";
            var rom = new NdsRom(OfficialGame(packed));
            uint W(NdsMachine m, uint at) => m.Peek(at, 4);
            NdsMachine Play(byte[] r, int frames, int keys = 0) { var m = new NdsMachine(); m.Boot(r); for (int i = 0; i < frames; i++) { m.Buttons = i > 20 ? keys : 0; m.RunFrame(); } return m; }
            var plain = Play(rom.Data, 40);
            Check($"mods: {kind} runs ({W(plain, Out)} {W(plain, Out + 8)} {W(plain, Out + 12):X} {W(plain, Out + 16)} {W(plain, Out + 20)} {W(plain, Out + 24)})",
                W(plain, Out) >= 36 && W(plain, Out + 8) == 1000055 && W(plain, Out + 12) == 80 + 5 + 0x12345 && W(plain, Out + 16) == 142 && W(plain, Out + 20) == 11 && W(plain, Out + 24) > 60);

            // Every frame, buttons, math
            var p = ModProject(rom,
                new[] { B("modframe"), B("memchange", "Big", Hex(Out + 0x100), 1), B("memset", "Small", Hex(Out + 0x104), 300), B("memset", "Medium", Hex(Out + 0x108), -2), B("setvar", "v", B("div", B("memget", "Big", Hex(Out + 0x100)), -3)),
                    B("memset", "Big", Hex(Out + 0x10C), B("var!v")), B("if", B("key", "X"), new[] { B("memset", "Big", Hex(Out + 0x110), 1) }), B("memset", "Big", B("memptr", Hex(Out + 0x180), 8), 77), B("memset", "Big", B("memptr", Hex(Out + 0x114), 4), 5) },
                new[] { B("modstart"), B("memset", "Medium", Hex(Out + 0x108), -2), B("memchange", "Big", Hex(Out + 0x118), 1), B("memset", "Big", Hex(Out + 0x180), Hex(Out + 0x200)), B("repeat", 5, new[] { B("memchange", "Big", Hex(Out + 0x11C), 3) }),
                    B("memset", "Big", Hex(Out + 0x120), B("mod", -7, 3)), B("memset", "Big", Hex(Out + 0x124), B("mod", 1000000007, 12345)), B("memset", "Big", Hex(Out + 0x128), B("div", 5, 0)), B("memset", "Big", Hex(Out + 0x12C), B("div", -2000000000, 7)),
                    B("memset", "Big", Hex(Out + 0x130), B("memget", "Medium (- or +)", Hex(Out + 0x108))), B("memset", "Big", Hex(Out + 0x134), B("memget", "Medium", Hex(Out + 0x108))), B("stopmod") },
                new[] { B("modkey", "A"), B("memchange", "Big", Hex(Out + 0x138), 1) },
                new[] { B("modkey", "B"), B("memchange", "Big", Hex(Out + 0x13C), 1) });
            p.Variables.Add(new Variable { Name = "v" });
            var r = ModBuilder.Build(rom, p);
            var m = Play(r.Rom, 60, (1 << NdsMachine.KeyA) | (1 << NdsMachine.KeyX));
            uint frames = W(m, Out), mine = W(m, Out + 0x100);
            Check($"mods: every frame in {kind} ({mine} of {frames} frames)", r.Warnings.Count == 0 && mine >= frames - 1 && mine <= frames + 1 && W(m, Out + 24) > 60 && !m.Crashed(out _));
            Check("mods: small, medium and big numbers", W(m, Out + 0x104) == 44 && W(m, Out + 0x108) == 0xFFFE && W(m, Out + 0x130) == 0xFFFFFFFE && W(m, Out + 0x134) == 0xFFFE);
            Check($"mods: math with whole numbers ({(int)W(m, Out + 0x10C)})", (int)W(m, Out + 0x10C) == -(int)(mine / 3) && W(m, Out + 0x120) == 2 && W(m, Out + 0x124) == 1000000007 % 12345 && W(m, Out + 0x128) == 0 && (int)W(m, Out + 0x12C) == -2000000000 / 7);
            Check("mods: once at the start, repeat, buttons", W(m, Out + 0x118) == 1 && W(m, Out + 0x11C) == 15 && W(m, Out + 0x138) == 1 && W(m, Out + 0x13C) == 0 && W(m, Out + 0x110) == 1);
            Check("mods: pointers, and nothing happens with empty ones", W(m, Out + 0x208) == 77);
            Check($"mods: the game still works ({W(m, Out + 8)} {W(m, Out + 12):X})", W(m, Out + 8) == 1000055 && W(m, Out + 12) == 80 + 5 + 0x12345 && W(m, Out + 16) == 142 && W(m, Out + 20) == 11);
            var after = new NdsRom(r.Rom);
            Check($"mods: the program stays in its place and the files stay whole ({after.Arm9Offset:X} {after.HeaderCrcOk} {Bin.U32(after.Data, after.Arm9Offset + after.Arm9Size):X} {rom.Data.AsSpan().SequenceEqual(OfficialGame(packed))})", after.Arm9Offset == 0x4000 && Encoding.ASCII.GetString(after.ReadFile(1)) == "a file right behind the program" && after.Overlays.Count == 1 && after.HeaderCrcOk && Blz.Decompress(after.ReadFile(0)).Length == 0x200
                && Bin.U32(after.Data, after.Arm9Offset + after.Arm9Size) == CodeProgram.Magic1 && rom.Data.AsSpan().SequenceEqual(OfficialGame(packed)));
            var patch = Patches.Create(PatchKind.Bps, rom.Original, r.Rom);
            Check($"mods: the patch is small ({patch.Length} bytes) and gives the same game", patch.Length < 6000 && Patches.Apply(OfficialGame(packed), patch).AsSpan().SequenceEqual(r.Rom));

            // Blocks inside the game's code
            foreach (var (name, at) in new[] { ("at a number near the code", OfficialArm), ("in the middle", OfficialArm + 12) })
            {
                m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modcode", Hex(at), "main program"), B("memset", "Big", Hex(Out + 0x100), B("regget", "r1 (input 2)")), B("regset", "r3 (input 4)", 100) })).Rom, 30);
                Check($"mods: code in an ARM function, {name} ({W(m, Out + 8)})", W(m, Out + 8) == 1000055 + 92 && W(m, Out + 0x100) == 6);
            }
            foreach (uint off in new uint[] { 0, 1 })
            {
                m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modcode", Hex(OfficialThumb + off), "main program"), B("regset", "r0 (input 1)", B("add", B("regget", "r0 (input 1)"), 1)), B("if", B("gt", B("regget", "r1 (input 2)"), 5), new[] { B("leave", 3) }) })).Rom, 30);
                Check($"mods: code in a Thumb function, with a call and a number moved ({W(m, Out + 12):X})", W(m, Out + 12) == 82 + 5 + 0x12345 && W(m, Out + 20) == 11 && !m.Crashed(out _));
            }
            m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modcode", Hex(OfficialThumb + 0x42), "main program"), B("memchange", "Big", Hex(Out + 0x100), 1) })).Rom, 30);
            Check($"mods: code at every second place in Thumb code ({W(m, Out + 20)})", W(m, Out + 20) == 11 && W(m, Out + 0x100) > 20);
            m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modcode", Hex(OfficialArm), "main program"), B("memset", "Big", Hex(Out + 0x100), B("callgameget", Hex(OfficialThumb | 1), 10, 10, 0, 0)), B("leave", -5) },
                new[] { B("modcode", Hex(OfficialThumb), "main program"), B("memchange", "Big", Hex(Out + 0x104), 1) })).Rom, 30);
            Check($"mods: leaving a function, and running another ({(int)W(m, Out + 8)} {W(m, Out + 0x100):X})", (int)W(m, Out + 8) == -5 && W(m, Out + 0x100) == 105 + 0x12345 && W(m, Out + 12) == 80 + 5 + 0x12345 && W(m, Out + 0x104) > 40);

            // Changing code without blocks in it
            m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modchange"), B("patchreturn", Hex(OfficialArm), 0x1234567, "main program"), B("patchskip", Hex(OfficialThumb + 10), "main program"), B("patchput", 0x100, "Big", Hex(OfficialThumb + 24), "main program"), B("patchput", 0xE1A0, "Medium", Hex(0x02200002), "overlay 0"), B("patchput", 99, "Small", Hex(0x02200010), "overlay 0") })).Rom, 30);
            Check($"mods: a fixed result, a skipped instruction and a changed number ({W(m, Out + 8):X} {W(m, Out + 12):X})", W(m, Out + 8) == 0x1234567 && W(m, Out + 12) == 80 + 0x100);
            m = Play(ModBuilder.Build(rom, ModProject(rom, new[] { B("modchange"), B("patchreturn", Hex(OfficialThumb), 70000, "main program"), B("patchreturn", Hex(OfficialThumb + 0x42), 70000, "main program") })).Rom, 30);
            Check("mods: a fixed result for Thumb functions", W(m, Out + 12) == 70000 && W(m, Out + 20) == 70000);
            var changed = new NdsRom(ModBuilder.Build(rom, ModProject(rom, new[] { B("modchange"), B("patchput", 99, "Small", Hex(0x02200010), "overlay 0") }, new[] { B("modcode", Hex(0x02200040), "overlay 0"), B("memset", "Big", Hex(Out), 1) })).Rom);
            var ov = CodeProgram.Load(changed, "ov9_0");
            Check("mods: overlays", ov.Problem == null && ov.ReadByte(0x02200010) == 99 && ov.TryRead32(0x02200040, out uint jump) && jump >> 24 == 0xEA && ov.TryRead32(0x02200044, out uint next) && next == 0xE1A00001);

            // A mod on top of a modded game
            var twice = ModBuilder.Build(new NdsRom(r.Rom), ModProject(rom, new[] { B("modframe"), B("memchange", "Big", Hex(Out + 0x300), 1) }));
            m = Play(twice.Rom, 40);
            Check($"mods: a second mod in the same game ({W(m, Out + 0x100)} {W(m, Out + 0x300)})", twice.Base < r.Base && W(m, Out + 0x100) >= 34 && W(m, Out + 0x300) == W(m, Out + 0x100));

            // Changing the mod while it runs
            var one = ModBuilder.Build(rom, p);
            m = Play(one.Rom, 40);
            uint count = W(m, Out + 0x100);
            var q = p.Copy();
            q.Stage.Scripts[0].Blocks.Add(B("memchange", "Big", Hex(Out + 0x400), 1));
            q.Stage.Scripts.Add(Script(0, 0, B("modcode", Hex(OfficialArm), "main program"), B("regset", "r3 (input 4)", 100)));
            q.Variables.Insert(0, new Variable { Name = "new" });
            var two = ModBuilder.Build(rom, q);
            int tries = 0;
            while (!ModLive.Change(m, one, two) && tries++ < 100) m.RunFrame();
            for (int i = 0; i < 10; i++) m.RunFrame();
            bool went = ModLive.Can(one, two) && W(m, Out + 0x400) is >= 9 and <= 11 && W(m, Out + 0x100) > count && W(m, Out + 0x118) == 1 && W(m, Out + 8) == 1000055 + 92;
            while (!ModLive.Change(m, two, one) && tries++ < 100) m.RunFrame();
            uint stay = W(m, Out + 0x400);
            for (int i = 0; i < 10; i++) m.RunFrame();
            Check($"mods: changed while the game runs, and back ({tries} tries)", went && W(m, Out + 0x400) == stay && W(m, Out + 8) == 1000055 && !m.Crashed(out _) && W(m, Out + 0x118) == 1);

            if (!packed) continue;
            // Things that can't work say so
            void Fails(string what, string says, params Block[][] scripts)
            {
                string got = "nothing";
                try { var x = ModBuilder.Build(rom, ModProject(rom, scripts)); got = string.Join(" ", x.Warnings); } catch (BuildError ex) { got = ex.Message; }
                Check($"mods: {what}{(got.Contains(says) ? "" : ": " + got)}", got.Contains(says));
            }
            Fails("an address in an overlay", "It's in the overlay 0", new[] { B("modcode", Hex(0x02200010), "main program") });
            Fails("an address nowhere", "isn't in the main program", new[] { B("modcode", Hex(0x02390000), "main program") });
            Fails("a function that's too short", "too short", new[] { B("modcode", Hex(OfficialThumb + 32), "main program") });
            Fails("two blocks at nearly the same place", "same place", new[] { B("modcode", Hex(OfficialThumb), "main program") }, new[] { B("modcode", Hex(OfficialThumb + 4), "main program") });
            Fails("registers outside the game's code", "only works under", new[] { B("modframe"), B("regset", "r0 (input 1)", 1) });
            Fails("a mod without blocks", "doesn't do anything");
            Fails("numbers with a point", "whole numbers", new[] { B("modframe"), B("memset", "Small", Hex(Out), 1.5) });
            var blocks = Enumerable.Range(0, 1500).Select(i => B("memchange", "Big", Hex(Out + 0x100), i + 1000)).Prepend(B("modframe")).ToArray();
            Fails("a mod that's too big", "no room", blocks);
        }
    }

    // ================================================================ a mod of a game made here

    static void ModOwnGame(Action<string, bool> Check)
    {
        var g = new Rig("score", "n");
        g.S.Scripts.Add(Script(0, 0, B("start"), B("forever", new[] { B("changevar", "n", 1), B("move", 2) })));
        g.Go(30);
        var rom = new NdsRom(g.Built.Rom);
        uint score = g.Built.Symbols!.Values.First(v => v.Name == "score").Address, move = g.Built.Symbols.Functions9.First(f => f.Value == "movesteps").Key;
        var p = ModProject(rom,
            new[] { B("modframe"), B("memset", "Big", Hex(score), 99 * 4096) },
            new[] { B("modcode", Hex(move), "main program"), B("call!slow", B("regget", "r0 (input 1)")) },
            new[] { B("define!slow"), B("setvar", "seen", B("arg!by")), B("memchange", "Big", Hex(score + 64), 1) });
        p.Variables.Add(new Variable { Name = "seen" });
        p.Stage.Blocks.Add(new CustomBlock { Name = "slow", Inputs = { new CustomInput { Name = "by" } } });
        var built = ModBuilder.Build(rom, p);
        var m = new NdsMachine();
        m.Boot(built.Rom);
        for (int i = 0; i < 60; i++) m.RunFrame();
        Check($"mods: a game made with NitroBlocks ({m.Peek(score, 4) / 4096} {m.Peek(score + 8, 4) / 4096})", m.Peek(score, 4) == 99 * 4096 && m.Peek(score + 8, 4) / 4096 is > 20 and < 40 && !m.Crashed(out _));
        Check("mods: custom blocks with inputs", m.Peek(built.Variables.First(v => v.Key.EndsWith("_seen")).Value.Address, 4) == 2 * 4096);
        var again = GameProject.FromBytes(p.ToBytes());
        Check("mods: saving and opening a mod", again.Mod?.Code == p.Mod!.Code && again.Mod.Crc == Crc32.Compute(rom.Original) && ModBuilder.Build(rom, again).Rom.AsSpan().SequenceEqual(built.Rom) && !Encoding.UTF8.GetString(p.ToBytes()).Contains("\\\\"));
        // The demo game of this project, with files behind its program.
        var demo = new NdsRom(TestRom.Build());
        var d = ModBuilder.Build(demo, ModProject(demo, new[] { B("modframe"), B("memchange", "Big", Hex(0x02380000), 1) }));
        m = new NdsMachine();
        m.Boot(d.Rom);
        for (int i = 0; i < 60; i++) m.RunFrame();
        uint before = m.Peek(0x02380000, 4);
        for (int i = 0; i < 20; i++) m.RunFrame();
        Check($"mods: a homebrew game ({m.Peek(0x02380000, 4) - before} of 20 frames)", m.Peek(0x02380000, 4) - before == 20 && !m.Crashed(out _) && demo.NamedFiles.All(f => new NdsRom(d.Rom).ReadFile(f.Id).AsSpan().SequenceEqual(demo.ReadFile(f.Id))));
    }

    // ================================================================ the mod tab

    static void ModPage(Action<string, bool> Check)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nb_mod_test");
        System.IO.Directory.CreateDirectory(dir);
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            win.Show();
            var path = System.IO.Path.Combine(dir, "Official.nds");
            System.IO.File.WriteAllBytes(path, OfficialGame(true));
            win.OpenFiles(new[] { path });
            win.BlockGame.Load(FirstGame(), null);
            var tab = win.NewMod()!;
            win.UpdateLayout();
            Check("mod tab: opens for the open game", tab.IsMod && !tab.IsPinned && tab.Title == tab.Project.Title && tab.Info.Programs.SequenceEqual(new[] { "main program", "sound program", "overlay 0" }));
            Check("mod tab: its own blocks, and only those that work in mods", tab.GameView.Palette.OpsForTest.Contains("memset") && !tab.GameView.Palette.OpsForTest.Contains("move") && !tab.GameView.Palette.OpsForTest.Contains("wait")
                && !win.BlockGame.GameView.Palette.OpsForTest.Contains("memset") && win.BlockGame.GameView.Palette.OpsForTest.Contains("move") && !win.BlockGame.GameView.Palette.OpsForTest.Contains("stopmod"));

            // From the memory finder and the code viewer
            win.MakeModBlock(B("modframe"), B("memchange", "Big", Hex(Out + 0x100), 1));
            var view = win.OpenCode("arm9")!.Viewer;
            Until(() => view.At != 0 && !view.Busy);
            view.MakeMod("modcode", OfficialArm);
            view.MakeMod("patchreturn", OfficialThumb);
            Check("mod tab: blocks from the code viewer", tab.Project.Stage.Scripts.Count == 3 && tab.Project.Stage.Scripts[1].Blocks[0].Inputs[0].Value == Hex(OfficialArm) && tab.Project.Stage.Scripts[2].Blocks[1] is { Op: "patchreturn" } r && r.Inputs[2].Value == "main program");
            tab.Edit(() => { tab.Project.Stage.Scripts[1].Blocks.Add(B("regset", "r3 (input 4)", 100)); tab.Project.Stage.Scripts[2].Blocks[1].Inputs[1].Value = "77"; });

            // Typing an address
            var c = tab.GameView.Canvas;
            c.Testing = true;
            var set = tab.Project.Stage.Scripts[0].Blocks[1];
            void Type(string s) { win.UpdateLayout(); var r = c.NodeOf(set).Slots.First(x => x.Index == 1).Rect; var at = c.ViewOf(r.X + r.Width / 2, r.Y + r.Height / 2); c.Down(at); c.Up(at); if (c.Editor is { } box) { box.Text = s; c.CloseEditor(true); } }
            Type("0x02300104");
            bool hex = set.Inputs[1].Value == "0x02300104";
            Type("1.5");
            Check($"mod tab: addresses can be typed ({set.Inputs[1].Value})", hex && set.Inputs[1].Value == "0x02300104");

            // Saving, opening and running it
            var file = System.IO.Path.Combine(dir, "test.nbmod");
            tab.Save(file);
            Check("mod tab: saved", !tab.IsModified && tab.Title == "test.nbmod");
            win.CloseTab(tab);
            win.OpenFiles(new[] { file });
            tab = win.TabsForTest.OfType<Documents.ModTab>().Single();
            Check("mod tab: opened again", tab.Project.Stage.Scripts.Count == 3 && tab.FilePath == file && !tab.IsModified);
            var emu = win.Emulator;
            bool ran = win.RunGame();
            uint W(uint at) => emu.Machine?.Peek(at, 4) ?? 0;
            Check("mod tab: runs the game with the mod", ran && Until(() => W(Out + 0x104) > 5) && W(Out + 8) == 1000055 + 92 && W(Out + 12) == 77);
            uint count = W(Out + 0x104);
            tab.Edit(() => { tab.Project.Stage.Scripts[0].Blocks.Add(B("memchange", "Big", Hex(Out + 0x108), 1)); tab.Project.Stage.Scripts[2].Blocks[1].Inputs[1].Value = "78"; });
            Check($"mod tab: changes go into the running game ({W(Out + 12)})", Until(() => W(Out + 0x108) > 3) && W(Out + 12) == 78 && W(Out + 0x104) > count && W(Out + 8) == 1000055 + 92);
            tab.Undo();
            uint stopped = 0;
            Check("mod tab: undo goes into the running game too", Until(() => W(Out + 12) == 77) && (stopped = W(Out + 0x108)) > 0 && Until(() => W(Out + 0x104) > count + 60) && W(Out + 0x108) == stopped);
            tab.Edit(() => tab.Project.Stage.Scripts[0].Blocks.Add(B("memset", "Big", Hex(Out + 0x10C), 1.5)));
            Check("mod tab: a mistake is explained and the game goes on", Until(() => tab.GameView.MessageForTest.Contains("whole numbers")) && emu.IsRunning);
            tab.ShowCode();
            Check("mod tab: shows its code", win.TabsForTest[^1] is Documents.TextDocumentTab t && t.Editor.Text.Contains("modframe"));
            emu.Stop();
            tab.Save(file);

            // The example
            var ex = win.OpenExampleMod()!;
            Check("mod example: opens", ex.Project.Stage.Scripts.Count == 3 && win.RunGame());
            var score = Convert.ToUInt32(ex.Project.Stage.Scripts[1].Blocks[1].Inputs[1].Value[2..], 16);
            var lives = Convert.ToUInt32(ex.Project.Stage.Scripts[0].Blocks[1].Inputs[1].Value[2..], 16);
            bool nine = Until(() => W(lives) == 9 * 4096);
            emu.Pause(); Until(() => !emu.IsRunning); Thread.Sleep(60);
            var m = emu.Machine!;
            for (int i = 0; i < 30; i++) m.RunFrame(); // the game sets its score to 0 in its first frames, and the pause can come before that
            uint before = W(score);
            m.Buttons = 1 << NdsMachine.KeyL; for (int i = 0; i < 5; i++) m.RunFrame();
            m.Buttons = 0; for (int i = 0; i < 5; i++) m.RunFrame();
            Check($"mod example: works ({W(lives) / 4096} {before} {W(score)})", nine && W(score) >= before + 10 * 4096 && !m.Crashed(out _));
            emu.Stop();
            ex.Save(System.IO.Path.Combine(dir, "ex.nbmod"));
        }
        finally
        {
            win.BlockGame.Load(FirstGame(), null);
            win.Close();
            try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { }
        }
    }
}
