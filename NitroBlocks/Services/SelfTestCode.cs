using System.Text;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>Stage 10 self-tests: reading machine code, finding functions, and pseudocode that does the same as the real code.</summary>
static class SelfTestCode
{
    const uint At = 0x02000000, Stubs = 0x02008000, DataAt = 0x02040000, Stack = 0x02080000;
    static readonly StringBuilder Log = new();
    static volatile string _now = "";
    static DateTime _since;
    static void Now(string s) { _now = s; _since = DateTime.Now; }

    public static void Run(Action<string, bool> Check)
    {
        Log.Clear();
        string? path = Environment.GetEnvironmentVariable("NB_CODELOG");
        if (path != null)
        {
            _since = DateTime.Now;
            new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(500);
                    System.IO.File.WriteAllText(path + ".now", _now);
                    if ((DateTime.Now - _since).TotalSeconds < 15) continue;
                    System.IO.File.WriteAllText(path + ".txt", "STUCK at " + _now);
                    Environment.Exit(9);
                }
            }) { IsBackground = true }.Start();
        }
        Check("packed code unpacks to the same bytes", Packing());
        int bad = 0;
        for (int seed = 0; seed < 3000; seed++) if (!Random(seed, false)) bad++;
        Check($"pseudocode of 3000 random ARM functions does the same as the processor ({bad} differ)", bad == 0);
        bad = 0;
        for (int seed = 0; seed < 3000; seed++) if (!Random(seed, true)) bad++;
        Check($"pseudocode of 3000 random Thumb functions does the same as the processor ({bad} differ)", bad == 0);
        var rom = new NdsRom(TestRom.Build());
        Check("every function in a real game file becomes pseudocode (ARM9)", Game(rom, "arm9"));
        Check("every function in a real game file becomes pseudocode (ARM7)", Game(rom, "arm7"));
        foreach (var file in (Environment.GetEnvironmentVariable("NB_CODEROMS") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
            foreach (var key in new[] { "arm9", "arm7" }) Check($"{System.IO.Path.GetFileName(file)} {key}", Game(NdsRom.Load(file), key));
        Check("a big program is read quickly", Big());
        Notes(Check);
        Window(Check);
        Check("pseudocode of a whole compiled program does the same as the processor", Whole());
        Now("end");
        if (path != null) System.IO.File.WriteAllText(path, Log.ToString());
    }

    static bool Packing()
    {
        var rnd = new Random(3);
        for (int n = 0; n < 30; n++)
        {
            var d = new byte[0x1000 + rnd.Next(0x4000) & ~3];
            for (int i = 0; i < d.Length;)
            {
                int run = rnd.Next(1, 30), back = rnd.Next(1, 2000);
                bool copy = i > 2000 && rnd.Next(3) > 0;
                for (int k = 0; k < run && i < d.Length; k++, i++) d[i] = copy ? d[i - back] : (byte)rnd.Next(256);
            }
            int keep = n % 3 * 0x400;
            var packed = Blz.Compress(d, keep);
            if (packed.Length >= d.Length || !packed.AsSpan(0, keep).SequenceEqual(d.AsSpan(0, keep)) || !Blz.Decompress(packed).SequenceEqual(d)) return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- random functions

    static uint Mix(uint h, uint v) { h ^= v; h *= 0x9E3779B1; return h ^ h >> 15; }
    static int StubArgs(uint a) => (int)(a - Stubs) / 8 % 7;
    static uint LeftAfter(uint h, int r) => r >= 16 ? h >> r & 1 : Mix(h, (uint)r);

    static byte[] MakeArm(Random r)
    {
        var o = new List<uint>();
        void Op(uint cond, uint x) => o.Add(cond << 28 | x);
        uint[] regs = { 0, 1, 2, 3, 4, 5, 6, 7, 12 };
        uint Reg() => regs[r.Next(regs.Length)];
        int frame = r.Next(3) * 8;
        Op(14, 0x092D45F0); // push {r4-r8,r10,lr}
        if (frame > 0) Op(14, 0x024DD000 | (uint)frame);
        int count = r.Next(5, 45);
        var jumps = new List<(int From, uint Cond, int To)>(); // To: step number
        var places = new List<int>();
        int loopStart = -1, loopEnd = -1;
        if (r.Next(2) == 0 && count > 12) { loopStart = r.Next(count - 8); loopEnd = loopStart + r.Next(3, 8); }
        bool started = false;
        uint Op2() => r.Next(5) switch
        {
            0 => 1u << 25 | (uint)r.Next(256),
            1 => 1u << 25 | (uint)r.Next(4096),
            2 => Reg(),
            3 => Reg() | (uint)r.Next(128) << 5,
            _ => Reg() | (uint)r.Next(4) << 5 | 16 | Reg() << 8,
        };
        for (int k = 0; k < count; k++)
        {
            places.Add(o.Count);
            if (k == loopStart) { Op(14, 0x03A0A000 | (uint)r.Next(1, 5)); places[k] = o.Count; started = true; loopStart = o.Count; }
            uint c = r.Next(5) < 2 ? (uint)r.Next(14) : 14;
            switch (r.Next(20))
            {
                case < 7: Op(c, (uint)r.Next(16) is var op && op is >= 8 and < 12 ? op << 21 | 1 << 20 | Reg() << 16 | Op2() : op << 21 | (uint)r.Next(2) << 20 | (op is 13 or 15 ? 0 : Reg() << 16) | Reg() << 12 | Op2()); break;
                case 7 or 8:
                    Op(c, 0x03500000 | Reg() << 16 | (uint)r.Next(200));
                    if (r.Next(2) == 0) Op((uint)r.Next(14), 0x01500000 | Reg() << 16 | Reg());
                    break;
                case 9: Op(c, (r.Next(2) == 0 ? 0x05990000u : 0x05890000u) | Reg() << 12 | (uint)r.Next(64) * 4); break;
                case 10: Op(c, (r.Next(2) == 0 ? 0x05D90000u : 0x05C90000u) | Reg() << 12 | (uint)r.Next(256)); break;
                case 11: Op(c, (r.Next(4) switch { 0 => 0x01D900B0u, 1 => 0x01C900B0u, 2 => 0x01D900F0u, _ => 0x01D900D0u }) | Reg() << 12 | (uint)r.Next(16) << 8 | (uint)r.Next(8) << 1); break;
                case 12:
                    Op(14, 0x0200C0FC | Reg() << 16);
                    Op(c, (r.Next(2) == 0 ? 0x0799000Cu : 0x0789000Cu) | regs[r.Next(8)] << 12);
                    break;
                case 13:
                    if (frame > 0) Op(c, (r.Next(2) == 0 ? 0x059D0000u : 0x058D0000u) | Reg() << 12 | (uint)r.Next(frame / 4) * 4);
                    if (frame > 0 && r.Next(2) == 0)
                    {
                        // A stack address in another register, used at once.
                        uint x = Reg();
                        Op(c, 0x028D0000 | x << 12 | (uint)r.Next(frame / 4) * 4);
                        if (r.Next(3) > 0) Op(r.Next(2) == 0 ? c : 14, 0x028DB000 | (uint)r.Next(frame / 4) * 4);
                        Op(c, (r.Next(2) == 0 ? 0x05900000u : 0x05800000u) | x << 16 | Reg() << 12);
                        if (r.Next(2) == 0 && c == 14) Op(c, (r.Next(2) == 0 ? 0x059B0000u : 0x058B0000u) | Reg() << 12);
                    }
                    break;
                case 14:
                    switch (r.Next(6))
                    {
                        case 0: Op(c, 0x00000090 | Reg() << 16 | Reg() | Reg() << 8 | (uint)r.Next(2) << 20); break;
                        case 1: Op(c, 0x00200090 | Reg() << 16 | Reg() << 12 | Reg() | Reg() << 8); break;
                        case 2: Op(c, 0x00800090 | (uint)r.Next(4) << 21 | (uint)r.Next(2) << 20 | 4 << 16 | 5 << 12 | Reg() | Reg() << 8); break;
                        case 3: Op(c, 0x016F0F10 | Reg() << 12 | Reg()); break;
                        case 4: Op(c, 0x01600080 | Reg() << 16 | Reg() | Reg() << 8 | (uint)r.Next(4) << 5); break;
                        default: Op(c, 0x01200080 | Reg() << 16 | Reg() << 12 | Reg() | Reg() << 8 | (uint)r.Next(2) << 6 | (uint)(r.Next(2) * 0x20)); break;
                    }
                    break;
                case 15:
                    Op(c, (r.Next(2) == 0 ? 0x08990000u : 0x08890000u) | (uint)r.Next(1, 256)); // ldm/stm r9
                    break;
                case 16:
                    Op(c, 0x01000050 | (uint)r.Next(4) << 21 | Reg() << 16 | Reg() << 12 | Reg()); // qadd...
                    break;
                case 17:
                {
                    uint to = Stubs + (uint)r.Next(14) * 8;
                    Op(c, 0x0B000000 | (to - (At + (uint)o.Count * 4 + 8)) >> 2 & 0xFFFFFF);
                    break;
                }
                case 18:
                    if (r.Next(3) == 0 && !(started && k < loopEnd)) { Op(c, 0x01A00000 | Reg()); if (frame == 0) Op((uint)r.Next(14), 0x08BD85F0); }
                    break;
                default:
                    if (k + 2 < count) { jumps.Add((o.Count, r.Next(6) == 0 ? 14 : (uint)r.Next(14), r.Next(k + 1, Math.Min(count, k + 12)))); o.Add(0); }
                    break;
            }
            if (started && k == loopEnd) { Op(14, 0x025AA001); Op(1, 0x0A000000 | (uint)(loopStart - o.Count - 2) & 0xFFFFFF); started = false; }
        }
        places.Add(o.Count);
        foreach (var (from, cond, to) in jumps) o[from] = cond << 28 | 0x0A000000 | (uint)(places[to] - from - 2) & 0xFFFFFF;
        if (frame > 0) Op(14, 0x028DD000 | (uint)frame);
        Op(14, 0x08BD85F0);
        return o.SelectMany(BitConverter.GetBytes).ToArray();
    }

    static byte[] MakeThumb(Random r)
    {
        var o = new List<int>();
        int Low() => r.Next(6); // r7: data, r6: loop counter
        int frame = r.Next(3) * 8;
        o.Add(0xB5F0); // push {r4-r7,lr}; r7 is the data pointer already
        if (frame > 0) o.Add(0xB080 | frame / 4);
        int count = r.Next(5, 45), loopStart = -1, loopEnd = -1;
        if (r.Next(2) == 0 && count > 12) { loopStart = r.Next(count - 8); loopEnd = loopStart + r.Next(3, 8); }
        bool started = false;
        var jumps = new List<(int From, int Cond, int To)>();
        var places = new List<int>();
        for (int k = 0; k < count; k++)
        {
            places.Add(o.Count);
            if (k == loopStart) { o.Add(0x2600 | r.Next(1, 5)); places[k] = o.Count; started = true; loopStart = o.Count; }
            switch (r.Next(17))
            {
                case 0: o.Add(r.Next(3) << 11 | r.Next(32) << 6 | Low() << 3 | Low()); break;
                case 1: o.Add(0x1800 | r.Next(4) << 9 | Low() << 6 | Low() << 3 | Low()); break;
                case 2 or 3: o.Add(0x2000 | r.Next(4) << 11 | Low() << 8 | r.Next(256)); break;
                case 4 or 5 or 6: o.Add(0x4000 | r.Next(16) << 6 | Low() << 3 | Low()); break;
                case 7: o.Add((r.Next(2) == 0 ? 0x4480 : 0x4640) | Low() << 3 | 4); if (r.Next(2) == 0) o.Add(0x4660 | Low()); break; // add/mov r12, rX; mov rX, r12
                case 8: o.Add(0x6000 | r.Next(2) << 11 | r.Next(32) << 6 | 7 << 3 | Low()); break;
                case 9: o.Add(0x7000 | r.Next(2) << 11 | r.Next(32) << 6 | 7 << 3 | Low()); break;
                case 10: o.Add(0x8000 | r.Next(2) << 11 | r.Next(32) << 6 | 7 << 3 | Low()); break;
                case 11: { int x = Low(); o.Add(0x2000 | x << 8 | r.Next(64) * 4); o.Add(0x5000 | (r.Next(8) << 9) | x << 6 | 7 << 3 | Low()); break; }
                case 12: if (frame > 0) 
                    {
                        o.Add(0x9000 | r.Next(2) << 11 | Low() << 8 | r.Next(frame / 4));
                        if (r.Next(2) == 0) { int x = Low(); o.Add(0xA800 | x << 8 | r.Next(frame / 4)); o.Add(0x6000 | r.Next(2) << 11 | x << 3 | Low()); }
                    }
                    break;
                case 13:
                {
                    int off = (int)(Stubs + r.Next(14) * 8) - (int)(At + o.Count * 2 + 4);
                    o.Add(0xF000 | off >> 12 & 0x7FF); o.Add(0xF800 | off >> 1 & 0x7FF);
                    break;
                }
                case 14: { o.Add(0x2800 | Low() << 8 | r.Next(200)); goto default; }
                default:
                    if (k + 2 < count) { jumps.Add((o.Count, r.Next(6) == 0 ? 14 : r.Next(14), r.Next(k + 1, Math.Min(count, k + 12)))); o.Add(0); }
                    break;
            }
            if (started && k == loopEnd) { o.Add(0x3E01); o.Add(0xD100 | loopStart - o.Count - 2 & 0xFF); started = false; }
        }
        places.Add(o.Count);
        foreach (var (from, cond, to) in jumps) o[from] = cond == 14 ? 0xE000 | places[to] - from - 2 & 0x7FF : 0xD000 | cond << 8 | places[to] - from - 2 & 0xFF;
        if (frame > 0) o.Add(0xB000 | frame / 4);
        o.Add(0xBDF0);
        return o.SelectMany(x => BitConverter.GetBytes((ushort)x)).ToArray();
    }

    static bool Random(int seed, bool thumb)
    {
        Now($"{(thumb ? "Thumb" : "ARM")} {seed} making");
        var r = new Random(seed * 2 + (thumb ? 1 : 0));
        var code = thumb ? MakeThumb(r) : MakeArm(r);
        var image = new byte[0x8100];
        code.CopyTo(image, 0);
        for (int a = 0x8000; a < 0x8100; a += 4) BitConverter.GetBytes(thumb ? 0x47704770u : 0xE12FFF1Eu).CopyTo(image, a);
        var p = CodeProgram.FromCode(image, At, true, At);
        PseudoFunction f;
        string text = "";
        string Fail(string why)
        {
            if (code.Length < 130 && Log.Length < 90000)
            {
                Log.AppendLine($"==== {(thumb ? "Thumb" : "ARM")} {seed}: {why}");
                for (uint a = At; a < At + code.Length;) { p.TryDecode(a, thumb, out var i); var (n, ops) = i.Text(null); Log.AppendLine($"{a - At:X3}  {n} {ops}"); a = i.Next; }
                Log.AppendLine(text);
            }
            return why;
        }
        try
        {
            Now($"{(thumb ? "Thumb" : "ARM")} {seed} translating");
            f = new Decompiler(p, null) { ForceReturns = true, KnownArgs = a => a >= Stubs ? StubArgs(a) : 0 }.Run(At, thumb);
            text = new PseudoWriter(new PlainNames(), f).Write().Text;
        }
        catch (Exception e) { Fail(e.ToString()); return false; }

        Now($"{(thumb ? "Thumb" : "ARM")} {seed} running");
        for (int round = 0; round < 4; round++)
        {
            TraceBus Fresh()
            {
                var b = new TraceBus();
                var fill = new Random(seed + round);
                fill.NextBytes(b.Mem.AsSpan(0x40000, 0x800));
                fill.NextBytes(b.Mem.AsSpan(0x7FE00, 0x400));
                image.CopyTo(b.Mem, 0);
                return b;
            }
            var regs = new uint[16];
            for (int i = 0; i < 13; i++) regs[i] = r.Next(3) switch { 0 => (uint)r.Next(-20, 200), 1 => (uint)r.Next(40), _ => (uint)r.NextInt64(0x100000000) };
            regs[9] = DataAt; regs[13] = Stack; regs[14] = 0x02009000;
            if (thumb) regs[7] = DataAt;
            uint flags = (uint)r.Next(16);

            var b1 = Fresh();
            var cpu = new ArmCpu(true, b1, "test");
            regs.CopyTo(cpu.R, 0);
            cpu.Cpsr = cpu.Cpsr & 0x0FFFFFFF | flags << 28;
            cpu.Jump(At | (thumb ? 1u : 0));
            int steps = 0;
            while (cpu.Pc != 0x02009000 && steps++ < 20000)
            {
                if (cpu.Pc is >= Stubs and < Stubs + 0x100)
                {
                    uint h = 1;
                    int n = StubArgs(cpu.Pc);
                    var args = Enumerable.Range(0, n).Select(i => i < 4 ? cpu.R[i] : b1.Read32(cpu.R[13] + (uint)(i - 4) * 4)).ToArray();
                    foreach (uint x in args) h = Mix(h, x);
                    b1.Trace.Add($"call {cpu.Pc:X}({string.Join(",", args)})");
                    cpu.R[0] = h;
                    foreach (int x in new[] { 1, 2, 3, 12 }) cpu.R[x] = LeftAfter(h, x);
                    cpu.Cpsr = cpu.Cpsr & 0x0FFFFFFF | LeftAfter(h, 16) << 31 | LeftAfter(h, 17) << 30 | LeftAfter(h, 18) << 29 | LeftAfter(h, 19) << 28;
                    cpu.Jump(cpu.R[14]);
                    continue;
                }
                cpu.Step();
            }
            if (steps >= 20000) return true; // not a useful program

            var b2 = Fresh();
            uint last = 0;
            var run = new PseudoRunner(b2) { Left = x => LeftAfter(last, x) };
            run.OnCall = (to, args) =>
            {
                uint h = 1;
                foreach (uint x in args) h = Mix(h, x);
                b2.Trace.Add($"call {to:X}({string.Join(",", args)})");
                return last = h;
            };
            uint result;
            try { result = run.Run(f, Array.Empty<uint>(), Stack, v => v.Reg switch { >= 50000 => b2.Read32(Stack + (uint)(v.Reg - 100000)), >= 16 and < 20 => flags >> 19 - v.Reg & 1, < 16 and >= 0 => regs[v.Reg], _ => 0 }); }
            catch (Exception e) { Fail(e.Message); return false; }
            if (!b1.Trace.SequenceEqual(b2.Trace))
            {
                int k = 0;
                while (k < b1.Trace.Count && k < b2.Trace.Count && b1.Trace[k] == b2.Trace[k]) k++;
                Fail($"step {k}: the processor did {b1.Trace.ElementAtOrDefault(k)}, the pseudocode did {b2.Trace.ElementAtOrDefault(k)}");
                return false;
            }
            if (result != cpu.R[0]) { Fail($"the processor gave {cpu.R[0]:X}, the pseudocode gave {result:X}"); return false; }
        }
        if (seed < 4) Fail("(an example that's right)");
        return true;
    }

    // ---------------------------------------------------------------- a whole program

    const string Source = """
        int out; int table[64]; byte text[40]; half map[32]; int seed;
        void put(int v) { w32(0x02060000 + out * 4, v); out = out + 1; }
        int rnd() { seed = seed * 1103515245 + 12345; return (seed >> 16) & 0x7FFF; }
        int fib(int n) { if (n < 2) return n; return fib(n - 1) + fib(n - 2); }
        int max(int a, int b) { if (a > b) { return a; } return b; }
        int six(int a, int b, int c, int d) { return a * 1000 + b * 100 + c * 10 + d; }
        int length(int s) { int n = 0; while (r8(s + n) != 0) { n = n + 1; } return n; }
        void sort()
        {
            int i; int j; int t;
            for (i = 0; i < 64; i = i + 1)
                for (j = 0; j < 63 - i; j = j + 1)
                    if (table[j] > table[j + 1]) { t = table[j]; table[j] = table[j + 1]; table[j + 1] = t; }
        }
        int kind(int c)
        {
            if (c >= 48 && c <= 57) return 1;
            if ((c >= 65 && c <= 90) || (c >= 97 && c <= 122) || c == 95) return 2;
            if (c == 32) return 3;
            return 0;
        }
        void main()
        {
            int i; int k;
            seed = 99;
            for (i = 0; i < 64; i = i + 1) { table[i] = rnd() - 16000; map[i & 31] = table[i]; }
            sort();
            for (i = 0; i < 64; i = i + 1) { put(table[i]); put(map[i & 31]); }
            put(fib(12));
            put(six(1, 2, 3, 4));
            put(max(-5, 3) + max(9, 2));
            k = "Hello, pseudocode 123_";
            put(length(k));
            for (i = 0; i < length(k); i = i + 1) { text[i] = r8(k + i); put(kind(text[i])); }
            i = 0;
            while (1) { i = i + 3; if (i == 9) continue; if (i > 30) break; put(i); }
            do { i = i - 4; put(i ? i : 7); } while (i > 0);
            put(call(&fib, 9));
            w32(0x0206FFFC, 1);
        }
        """;

    /// <summary>A program as big as a full game's: thousands of functions that call each other.</summary>
    static bool Big()
    {
        Now("big program");
        var r = new Random(5);
        const int count = 6000;
        var at = new List<int>();
        var all = new List<byte>();
        var blocks = new List<(byte[] Code, bool Thumb)>();
        for (int i = 0; i < count; i++)
        {
            bool thumb = i % 4 != 0;
            var c = thumb ? MakeThumb(r) : MakeArm(r);
            while (all.Count % 4 != 0) all.Add(0);
            at.Add(all.Count);
            blocks.Add((c, thumb));
            all.AddRange(c);
        }
        var image = all.ToArray();
        // Point every call at another function of the same kind, later in the program.
        var real = new HashSet<uint>();
        for (int i = 0; i < count; i++)
        {
            var (c, thumb) = blocks[i];
            int To(int from) { for (int k = 0; k < 50; k++) { int t = Math.Min(count - 1, i + 1 + r.Next(300)); if (blocks[t].Thumb == thumb) return at[t]; } return at[i]; }
            for (int o = 0; o + 4 <= c.Length; o += thumb ? 2 : 4)
            {
                int pc = at[i] + o;
                if (thumb && (Bin.U16(c, o) & 0xF800) == 0xF000 && (Bin.U16(c, o + 2) & 0xF800) == 0xF800)
                {
                    int d = To(pc) - pc - 4;
                    Bin.SetU16(image, pc, (ushort)(0xF000 | d >> 12 & 0x7FF)); Bin.SetU16(image, pc + 2, (ushort)(0xF800 | d >> 1 & 0x7FF));
                    o += 2;
                }
                else if (!thumb && (Bin.U32(c, o) >> 24 & 15) == 11) Bin.SetU32(image, pc, Bin.U32(c, o) & 0xFF000000 | (uint)(To(pc) - pc - 8) >> 2 & 0xFFFFFF);
            }
            real.Add(At + (uint)at[i]);
        }
        var time = System.Diagnostics.Stopwatch.StartNew();
        var an = CodeAnalysis.Run(CodeProgram.FromCode(image, At, true, At));
        long read = time.ElapsedMilliseconds;
        int found = an.Functions.Keys.Count(real.Contains), extra = an.Functions.Count - found;
        time.Restart();
        long slow = 0;
        int errors = 0;
        foreach (var f in an.Functions.Values.Where((_, i) => i % 10 == 0))
        {
            long t = time.ElapsedMilliseconds;
            try { new PseudoWriter(new PlainNames(), new Decompiler(an.Program, an).Run(f.Address, f.Thumb)).Write(); } catch (Exception e) { errors++; Log.AppendLine($"---- big {f.Address:X}: {e}"); }
            slow = Math.Max(slow, time.ElapsedMilliseconds - t);
        }
        Log.AppendLine($"#### big: {image.Length / 1024} KB, {found} of {count} functions found, {extra} extra, read in {read} ms; pseudocode of 1 in 10 took {time.ElapsedMilliseconds} ms, slowest {slow} ms, {errors} errors");
        return found > count * 0.99 && errors == 0 && read < 30000;
    }

    static void Notes(Action<string, bool> Check)
    {
        Now("notes");
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nitroblocks-notes-{Guid.NewGuid():N}.json");
        bool was = AppSettings.ReadOnly;
        try
        {
            AppSettings.ReadOnly = false; // only writes to the file above
            var n = new CodeNotes("TEST-0", "Test", file);
            int changes = 0;
            n.Changed += () => changes++;
            n.SetName("arm9", 0x02000800, "update_player");
            n.SetNote("arm9", 0x02000800, "Moves the player.\nSecond line: ä ★");
            n.SetVariable("arm9", 0x02000800, "arg0", "player");
            n.SetName("arm9", 0x02000800, "update_player");
            var again = new CodeNotes("TEST-0", "Test", file);
            Check("names and notes are still there next time", again.Name("arm9", 0x02000800) == "update_player" && again.Note("arm9", 0x02000800) == "Moves the player.\nSecond line: ä ★" && again.Variable("arm9", 0x02000800, "arg0") == "player" && again.Name("arm7", 0x02000800) == null && changes == 3);
            var friend = new CodeNotes("TEST-0", "Test");
            friend.SetName("arm9", 0x02000800, "player_tick");
            var (added, kept, other) = friend.Import(n.Export());
            Check("importing names keeps your own", added == 2 && kept == 1 && !other && friend.Name("arm9", 0x02000800) == "player_tick" && friend.Variable("arm9", 0x02000800, "arg0") == "player");
            Check("importing says when it's for another game", new CodeNotes("OTHER", "x").Import(n.Export()).OtherGame);
            bool refused = false;
            try { friend.Import("{ \"Names\": 5"); } catch (System.IO.InvalidDataException) { refused = true; }
            Check("a damaged names file is refused", refused);
            n.SetName("arm9", 0x02000800, ""); n.SetNote("arm9", 0x02000800, " ");
            Check("an empty name removes it", new CodeNotes("TEST-0", "Test", file).All is { Names.Count: 0, Notes.Count: 0, Variables.Count: 1 });
            System.IO.File.WriteAllText(file, "{ broken");
            Check("a damaged notes file is kept as a copy", new CodeNotes("TEST-0", "Test", file).All.Names.Count == 0 && System.IO.File.Exists(file + ".damaged"));
            Check("names are made fit for code", CodeNotes.Tidy(" my name 2! ") == "my_name_2_" && CodeNotes.Tidy("3d") == "_3d" && !CodeNotes.IsName("while") && CodeNotes.IsName("größe"));
        }
        finally
        {
            AppSettings.ReadOnly = was;
            foreach (var f in new[] { file, file + ".damaged", file + ".new" }) System.IO.File.Delete(f);
        }
    }

    static void Window(Action<string, bool> Check)
    {
        Now("viewer");
        var rom = new NdsRom(NitroBlocks.Game.GameBuilder.Build(SampleGames.CoinIsland()).Rom);
        var win = new System.Windows.Window { Width = 1200, Height = 800, Left = -4000, Top = -4000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
        var v = new Views.CodeViewerView(win, rom, new CodeNotes("TEST", "Test"));
        win.Content = v;
        win.Show();
        void Wait()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var f = new System.Windows.Threading.DispatcherFrame();
                win.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => f.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(f);
                Thread.Sleep(5);
            }
            while ((v.Busy || clock.ElapsedMilliseconds < 120) && clock.ElapsedMilliseconds < 20000);
        }
        _ = v.Open("arm9");
        Wait();
        Check($"code viewer: opens at the start of the program, with a list of functions ({v.Rows})", v.At == GameStart(rom) && v.Rows > 80 && v.PseudoText.Contains("write_cp15") && v.MachineText.Contains("mcr"));
        uint start = v.At;
        var an = CodeAnalysis.Run(CodeProgram.Load(rom, "arm9"));
        var called = an.Functions.Values.Where(f => f.Callers.Count > 0 && f.Address != start && an.FunctionWith(f.Callers[0]) != null && new Decompiler(an.Program, an).Run(f.Address, f.Thumb).Args.Count > 0).OrderByDescending(f => f.Instructions).First();
        uint caller = an.FunctionWith(called.Callers[0])!.Address;
        v.GoTo($"{called.Address:x8}"); Wait();
        Check("code viewer: go to an address", v.At == called.Address && v.PseudoText.Contains($"sub_{called.Address:X8}(int arg0"));
        v.ClickLine("if (");
        Check($"code viewer: a clicked line marks its machine code ({v.Marked})", v.Marked is > 0 and < 60);
        Check("code viewer: giving a function a name", v.RenameTo(called.Address, "draw_things") && v.PseudoText.Contains("draw_things(int arg0") && v.MachineText.Contains("draw_things:"));
        v.Notes.SetVariable("arm9", called.Address, "arg0", "thing");
        v.Notes.SetNote("arm9", called.Address, "Draws it.\nEvery frame.");
        Check("code viewer: names of variables and notes are shown", v.PseudoText.Contains("draw_things(int thing") && !v.PseudoText.Contains("arg0") && v.PseudoText.StartsWith("// Draws it.\n// Every frame."));
        v.GoTo($"0x{caller:X}"); Wait();
        Check("code viewer: the new name is used where it's called", v.At == caller && v.PseudoText.Contains("draw_things(") && v.MachineText.Contains("draw_things"));
        Check("code viewer: two things can't have the same name", !v.RenameTo(caller, "draw_things") && v.Message.Contains("already") && !v.RenameTo(caller, "DISPCNT"));
        v.GoTo("draw_things"); Wait();
        Check("code viewer: go to a name", v.At == called.Address && v.Message == "");
        v.Search("draw_th", 0);
        Check("code viewer: search finds the name", v.Rows == 1);
        v.Search("", 2);
        Check("code viewer: my names are listed", v.Rows == 1);
        v.Search("", 1);
        Check($"code viewer: texts are listed ({v.Rows})", v.Rows > 0);
        Check("code viewer: says so when there's nothing by that name", !v.GoTo("nothing_here") && v.Message.Contains("nothing_here"));
        uint data = an.DataUses.Keys.First(a => an.Program.SegmentAt(a) != null && an.KindAt(a) == 0);
        v.GoTo($"{data:X}"); Wait();
        Check("code viewer: data is shown as bytes", v.At == data && v.MachineText.Contains($"{data:X8}  "));
        v.GoTo("KEYINPUT"); Wait();
        Check("code viewer: hardware registers can be looked up", v.At == 0x04000130 && v.MachineText.Contains("part of the DS"));
        v.Search("", 0);
        _ = v.Open("arm7"); Wait();
        Check("code viewer: the ARM7's program opens too", v.Rows > 0 && v.PseudoText.Length > 100);
        win.Close();
        v.Close();

        // Every kind of file can be shown in the text editor.
        foreach (var h in ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.HighlightingDefinitions)
        {
            bool ok = true;
            try
            {
                var doc = new ICSharpCode.AvalonEdit.Document.TextDocument("; note\nstart: ldr r0, [r1, #0x10] @ x\n\tbne 5 # 7\n[a]\nkey=1\n{ \"a\": [1, true, null] }\n<b c=\"d\">/* e */ 'f' -- `g` \\\n");
                var lines = new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(doc, h);
                for (int i = 1; i <= doc.LineCount; i++) lines.HighlightLine(i);
            }
            catch (InvalidOperationException) { ok = false; }
            if (!ok || h.Name.Contains("ARM")) Check($"text editor: colors for {h.Name} files work", ok);
        }
    }

    static uint GameStart(NdsRom rom) => rom.Arm9Entry;

    /// <summary>Reads a whole program like the code viewer does.</summary>
    static bool Game(NdsRom rom, string key)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        Now("reading " + key);
        var p = CodeProgram.Load(rom, key);
        var an = CodeAnalysis.Run(p);
        long found = time.ElapsedMilliseconds;
        int gotos = 0, broken = 0, odd = 0, errors = 0;
        long slow = 0; uint slowAt = 0;
        foreach (var f in an.Functions.Values)
        {
            Now($"{key} {f.Address:X}");
            long t0 = time.ElapsedMilliseconds;
            try
            {
                var t = new PseudoWriter(new PlainNames(), new Decompiler(p, an).Run(f.Address, f.Thumb)).Write().Text;
                if (t.Contains("goto ")) gotos++;
                if (t.Contains("unusual way")) odd++;
                if (t.Contains("unset")) { Log.AppendLine($"---- unset {f.Address:X}"); }
                if (f.Broken) broken++;
                if (Environment.GetEnvironmentVariable("NB_CODEALL") == "1") Log.AppendLine(t);
            }
            catch (Exception e) { errors++; Log.AppendLine($"---- {key} {f.Address:X}: {e}"); }
            if (time.ElapsedMilliseconds - t0 > slow) { slow = time.ElapsedMilliseconds - t0; slowAt = f.Address; }
        }
        Log.AppendLine($"#### {rom.GetType().Name} {key}: {an.Functions.Count} functions found in {found} ms, pseudocode in {time.ElapsedMilliseconds - found} ms, slowest {slowAt:X} {slow} ms, {gotos} with goto, {odd} odd stack, {broken} broken, {errors} errors, {an.Texts.Count} texts");
        return errors == 0 && broken == 0 && an.Functions.Count > 1;
    }

    static bool Whole()
    {
        var c = new NitroC(true, 0x02050000);
        c.Add(Source);
        var image = c.Compile(At, "main", Stack - 0x100);
        TraceBus Fresh() { var b = new TraceBus { StopAt = 0x0206FFFC }; image.CopyTo(b.Mem, 0); return b; }
        var b1 = Fresh();
        var cpu = new ArmCpu(true, b1, "test");
        cpu.R[13] = Stack;
        cpu.Jump(At);
        for (int n = 0; n < 3000000 && !b1.Stopped; n++) cpu.Step();
        var p = CodeProgram.FromCode(image, At, true, At);
        var an = CodeAnalysis.Run(p);
        var real = c.FunctionOffsets.Select(o => At + (uint)o).ToHashSet();
        var missed = real.Where(a => !an.IsFunction(a)).ToList();
        var extra = an.Functions.Keys.Where(a => a != At && !real.Contains(a)).ToList();
        Log.AppendLine($"#### finder: {real.Count} real, missed {string.Join(" ", missed.Select(a => a.ToString("X")))}; extra {string.Join(" ", extra.Select(a => a.ToString("X")))}");
        if (missed.Count + extra.Count > 0) return false;
        var d = new Dictionary<uint, PseudoFunction>();
        PseudoFunction Find(uint a) => d.TryGetValue(a, out var f) ? f : d[a] = new Decompiler(p, an).Run(a, an.FunctionAt(a)?.Thumb ?? false);
        var b2 = Fresh();
        string why = "";
        try { new PseudoRunner(b2) { Find = Find, StepsLeft = 3000000 }.Run(Find(At), Array.Empty<uint>(), Stack); } catch (PseudoRunner.Stop e) { why = e.Message; }
        bool ok = b1.Stopped && b2.Stopped && b1.Trace.SequenceEqual(b2.Trace);
        int k = 0;
        while (k < b1.Trace.Count && k < b2.Trace.Count && b1.Trace[k] == b2.Trace[k]) k++;
        Now("whole program");
        Log.AppendLine($"==== whole program: ok={ok} {why}; processor stopped={b1.Stopped} ({b1.Trace.Count}), pseudocode stopped={b2.Stopped} ({b2.Trace.Count}), same until {k}: {b1.Trace.ElementAtOrDefault(k)} / {b2.Trace.ElementAtOrDefault(k)}");
        foreach (var f in an.Functions.Values) Log.AppendLine(new PseudoWriter(new PlainNames(), Find(f.Address)).Write().Text);
        return ok;
    }
}
