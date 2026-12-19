using System.Runtime.CompilerServices;

namespace NitroBlocks.Nds.Emu;

/// <summary>Per-CPU hardware state: interrupts, timers, DMA, the IPC mailbox.</summary>
public sealed class CpuState
{
    public ArmCpu Cpu = null!;
    public bool IsArm9;
    public uint IE, IF;
    public uint IME;
    public ushort DispStat;
    public ushort KeyCnt;
    public byte PostFlg;
    /// <summary>Inside the BIOS's "wait for interrupt" call.</summary>
    public bool Waiting;
    public readonly Timer[] Timers = { new(), new(), new(), new() };
    public readonly Dma[] Dmas = { new(0), new(1), new(2), new(3) };
    // IPC
    public int SyncOut;
    public bool SyncIrq;
    public readonly Queue<uint> Send = new();
    public bool FifoEnable, SendEmptyIrq, RecvIrq, FifoError;
    public uint LastRecv;

    public sealed class Timer
    {
        public ushort Reload, Control;
        public int Counter;
        public int Sub;
        public bool On => (Control & 0x80) != 0;
        public int Prescale => (Control & 3) switch { 0 => 1, 1 => 64, 2 => 256, _ => 1024 };
    }

    public sealed class Dma
    {
        public readonly int Index;
        public uint Src, Dst;
        public uint Count; // the 32-bit control word's count part
        public ushort Cnt;
        public uint CurSrc, CurDst;
        public uint CurCount;
        public uint Fill;
        public Dma(int i) => Index = i;
        public bool On => (Cnt & 0x8000) != 0;
    }
}

/// <summary>
/// The whole Nintendo DS: two CPUs, memory, VRAM, two 2D engines, timers, DMA, IPC, cartridge, touch screen,
/// clock and sound. Boots games directly (no Nintendo BIOS or firmware needed: NitroBlocks provides its own stand-ins).
/// </summary>
public sealed partial class NdsMachine
{
    public const int CyclesPerLine = 2130;     // in 33.5 MHz bus cycles (the ARM7 clock)
    public const int HBlankAt = 1536;
    public const int LinesPerFrame = 263;
    public const double BusClock = 33513982.0;
    public const int SampleRate = 32768;

    public byte[] MainRam { get; private set; } = new byte[0x400000];
    public readonly byte[] SharedWram = new byte[0x8000];
    public readonly byte[] Wram7 = new byte[0x10000];
    public readonly byte[] Itcm = new byte[0x8000];
    public readonly byte[] Dtcm = new byte[0x4000];
    public readonly byte[] Palette = new byte[0x800];
    public readonly byte[] Oam = new byte[0x800];
    public readonly byte[] Bios9 = new byte[0x1000];
    public readonly byte[] Bios7 = new byte[0x4000];
    public readonly Vram Vram = new();
    public readonly Gpu2D EngineA, EngineB;
    public readonly Gpu3D Gpu3D;
    public readonly ArmCpu Arm9, Arm7;
    public readonly CpuState S9 = new() { IsArm9 = true }, S7 = new();
    public readonly Cp15 Cp15;

    public byte WramCnt = 3;
    public ushort PowCnt1 = 0x820F, PowCnt2 = 1, ExMemCnt = 0x6000;
    public ushort KeyInput = 0x3FF;
    public bool TouchDown;
    public int TouchX, TouchY;
    /// <summary>For tests: a DSi XL's touch readings are this many pixels off, to the left in one picture and to the right in the next.</summary>
    public int TouchShake;
    public bool LidClosed;
    public uint DispCapCnt;

    public byte[] Rom { get; private set; } = Array.Empty<byte>();
    public int Line { get; private set; }
    public long FrameCount { get; private set; }
    public long Time { get; private set; }
    /// <summary>The last finished picture: top screen, then bottom screen (256×192 each, ARGB).</summary>
    public readonly uint[] Screens = new uint[256 * 192 * 2];
    /// <summary>Leaves the picture as it is for this many frames.</summary>
    public int KeepPicture;
    /// <summary>What time it is. Tests stop it, because games make random numbers from it.</summary>
    public Func<DateTime> Clock = () => DateTime.Now;
    readonly uint[] _work = new uint[256 * 192 * 2];
    readonly uint[] _lineA = new uint[256], _lineB = new uint[256];
    long _t9, _t7;

    public NdsMachine()
    {
        Gpu3D = new Gpu3D(Vram);
        EngineA = new Gpu2D(true, Vram, Palette, Oam) { Chip3D = Gpu3D };
        EngineB = new Gpu2D(false, Vram, Palette, Oam);
        Cp15 = new Cp15(this);
        _raw9 = new Bus9(this); _raw7 = new Bus7(this);
        Arm9 = new ArmCpu(true, _raw9, "ARM9") { Cp15 = Cp15, VectorBase = 0xFFFF0000 };
        Arm7 = new ArmCpu(false, _raw7, "ARM7") { VectorBase = 0 };
        S9.Cpu = Arm9;
        S7.Cpu = Arm7;
        Arm9.Swi = (c, n) => Swi(S9, c, n);
        Arm7.Swi = (c, n) => Swi(S7, c, n);
        InitSpu();
    }

    CpuState Other(CpuState s) => s == S9 ? S7 : S9;
    CpuState[] _both => _bothCache ??= new[] { S9, S7 };
    CpuState[]? _bothCache;

    // ------------------------------------------------------------------ memory helpers

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint R32(byte[] a, int o) => Unsafe.ReadUnaligned<uint>(ref a[o]);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort R16(byte[] a, int o) => Unsafe.ReadUnaligned<ushort>(ref a[o]);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void W32(byte[] a, int o, uint v) => Unsafe.WriteUnaligned(ref a[o], v);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void W16(byte[] a, int o, ushort v) => Unsafe.WriteUnaligned(ref a[o], v);

    // ------------------------------------------------------------------ interrupts

    public const int IrqVBlank = 0, IrqHBlank = 1, IrqVCount = 2, IrqTimer0 = 3, IrqDma0 = 8, IrqKeypad = 12,
        IrqIpcSync = 16, IrqIpcSendEmpty = 17, IrqIpcRecv = 18, IrqCard = 19, IrqGxFifo = 21, IrqSpi = 23;

    public void Raise(CpuState s, int bit)
    {
        s.IF |= 1u << bit;
        UpdateIrq(s);
    }

    /// <summary>Puts a CPU to sleep until an enabled interrupt is waiting.</summary>
    public void Halt(CpuState s)
    {
        if ((s.IE & s.IF) == 0) s.Cpu.Halted = true;
    }

    public void UpdateIrq(CpuState s)
    {
        bool pending = (s.IE & s.IF) != 0;
        s.Cpu.IrqLine = (s.IME & 1) != 0 && pending;
        if (pending) s.Cpu.Halted = false;
    }

    // ------------------------------------------------------------------ input

    public const int KeyA = 0, KeyB = 1, KeySelect = 2, KeyStart = 3, KeyRight = 4, KeyLeft = 5, KeyUp = 6, KeyDown = 7, KeyR = 8, KeyL = 9, KeyX = 10, KeyY = 11;

    /// <summary>Which buttons are held (bit per Key* constant).</summary>
    public int Buttons
    {
        get => (~KeyInput & 0x3FF) | ((~_xy & 3) << 10);
        set
        {
            KeyInput = (ushort)(~value & 0x3FF);
            _xy = (~value >> 10) & 3;
            CheckKeypadIrq(S9); CheckKeypadIrq(S7);
        }
    }
    int _xy = 3;

    public ushort ExtKeyIn => (ushort)(_xy | 0x34 | (TouchDown ? 0 : 0x40) | (LidClosed ? 0x80 : 0));

    void CheckKeypadIrq(CpuState s)
    {
        if ((s.KeyCnt & 0x4000) == 0) return;
        int pressed = ~KeyInput & 0x3FF, mask = s.KeyCnt & 0x3FF;
        bool hit = (s.KeyCnt & 0x8000) != 0 ? (pressed & mask) == mask && mask != 0 : (pressed & mask) != 0;
        if (hit) Raise(s, IrqKeypad);
    }

    // ------------------------------------------------------------------ timing

    /// <summary>Runs one whole frame (263 lines).</summary>
    long _work9;
    /// <summary>How much of the last picture's time the ARM9 was working (not waiting for the screen), from 0 to 1.</summary>
    public double Busy9 { get; private set; }

    public void RunFrame()
    {
        for (int l = 0; l < LinesPerFrame; l++) RunLine();
        Busy9 = Math.Min(1, _work9 / (double)(LinesPerFrame * CyclesPerLine));
        _work9 = 0;
    }

    void RunLine()
    {
        StartLine();
        RunCycles(HBlankAt);
        HBlank();
        RunCycles(CyclesPerLine - HBlankAt);
        MixLine();
        _wifi?.Tick();
        Line++;
        if (Line == LinesPerFrame) Line = 0;
    }

    void StartLine()
    {
        foreach (var s in _both)
        {
            s.DispStat &= unchecked((ushort)~2); // HBlank off
            int lyc = (s.DispStat >> 8) | ((s.DispStat & 0x80) << 1);
            if (Line == lyc)
            {
                s.DispStat |= 4;
                if ((s.DispStat & 0x20) != 0) Raise(s, IrqVCount);
            }
            else s.DispStat &= unchecked((ushort)~4);
            if (Line == 192)
            {
                s.DispStat |= 1;
                if ((s.DispStat & 8) != 0) Raise(s, IrqVBlank);
                TriggerDma(s, s.IsArm9 ? 1 : 1);
            }
            else if (Line == 262) s.DispStat &= unchecked((ushort)~1);
        }
        if (Line == 192)
        {
            // The picture is complete.
            if (KeepPicture > 0) KeepPicture--; else lock (Screens) Array.Copy(_work, Screens, Screens.Length);
            DispCapCnt &= 0x7FFFFFFF;
            Gpu3D.VBlank();
            CheckGxIrq();
            FrameCount++;
        }
        if (Line == 0)
        {
            if (Gpu3D.NeedsDrawing) Gpu3D.Draw();
            _capturing = (DispCapCnt & 0x80000000) != 0;
            EngineA.StartFrame();
            EngineB.StartFrame();
            TriggerDma(S9, 3);
        }
    }

    void HBlank()
    {
        foreach (var s in _both)
        {
            s.DispStat |= 2;
            if ((s.DispStat & 0x10) != 0) Raise(s, IrqHBlank);
        }
        if (Line < 192)
        {
            bool lcd = (PowCnt1 & 1) != 0;
            EngineA.RenderLine(Line, _lineA, 0, lcd && (PowCnt1 & 2) != 0);
            EngineB.RenderLine(Line, _lineB, 0, lcd && (PowCnt1 & 0x200) != 0);
            if (_capturing) CaptureLine();
            bool aTop = (PowCnt1 & 0x8000) != 0;
            Array.Copy(aTop ? _lineA : _lineB, 0, _work, Line * 256, 256);
            Array.Copy(aTop ? _lineB : _lineA, 0, _work, 256 * 192 + Line * 256, 256);
            TriggerDma(S9, 2);
        }
    }

    /// <summary>The 3D chip's "ready for more" interrupt stays on as long as the game asks for it, because commands run at once here.</summary>
    void CheckGxIrq() { if (Gpu3D.WantsIrq) Raise(S9, IrqGxFifo); }

    bool _capturing;
    readonly int[] _line3D = new int[256];

    /// <summary>Display capture: the top engine's picture (or just the 3D) is also written to video memory. Games use it to show 3D on both screens.</summary>
    void CaptureLine()
    {
        uint c = DispCapCnt;
        int size = (int)((c >> 20) & 3), w = size == 0 ? 128 : 256, h = size switch { 0 => 128, 1 => 64, 2 => 128, _ => 192 };
        if (Line >= h) return;
        uint bank = ((c >> 16) & 3) * 0x20000, to = ((c >> 18) & 3) * 0x8000, from = ((c >> 26) & 3) * 0x8000;
        int eva = Math.Min(16, (int)(c & 31)), evb = Math.Min(16, (int)((c >> 8) & 31)), source = (int)((c >> 29) & 3);
        bool only3D = (c & 0x1000000) != 0;
        if (only3D) Gpu3D.CopyLine(Line, 0, _line3D);
        uint bankB = ((EngineA.DispCnt >> 18) & 3) * 0x20000;
        for (int x = 0; x < w; x++)
        {
            int a;
            if (only3D) a = _line3D[x] < 0 ? 0 : (_line3D[x] & 0x7FFF) | 0x8000;
            else { uint p = _lineA[x]; a = (int)(((p >> 19) & 31) | (((p >> 11) & 31) << 5) | (((p >> 3) & 31) << 10)) | 0x8000; }
            uint at = (uint)(Line * w + x) * 2;
            int v = a;
            if (source != 0)
            {
                int b = Vram.Lcdc16(bankB + ((from + at) & 0x1FFFF));
                if (source == 1) v = b;
                else
                {
                    int ea = (a & 0x8000) != 0 ? eva : 0, eb = (b & 0x8000) != 0 ? evb : 0;
                    int Mix(int s) => Math.Min(31, (((a >> s) & 31) * ea + ((b >> s) & 31) * eb) >> 4);
                    v = Mix(0) | (Mix(5) << 5) | (Mix(10) << 10) | (ea + eb > 0 ? 0x8000 : 0);
                }
            }
            Vram.LcdcWrite16(bank + ((to + at) & 0x1FFFF), (ushort)v);
        }
    }

    const int Slice = 64;
    /// <summary>For tests: how fast the ARM9 is, in eighths (8: as fast as it is). A slower one shows what happens on a real
    /// console, where main memory and the second CPU make the ARM9 slower than this emulator.</summary>
    public int Arm9Eighths = 8;

    void RunCycles(int n)
    {
        while (n > 0)
        {
            int step = Math.Min(Slice, n);
            if (Arm9.Halted && Arm7.Halted)
            {
                // Both CPUs asleep: jump ahead (timers still count).
                step = n;
                _t9 += step * Arm9Eighths / 4; _t7 += step;
                Arm9.Cycles = _t9; Arm7.Cycles = _t7;
            }
            else
            {
                if (!Arm9.Halted) _work9 += step;
                _t9 += step * Arm9Eighths / 4;
                _t7 += step;
                Arm9.Run(_t9);
                Arm7.Run(_t7);
            }
            TickTimers(S9, step);
            TickTimers(S7, step);
            Time += step;
            n -= step;
        }
    }

    // ------------------------------------------------------------------ timers

    void TickTimers(CpuState s, int cycles)
    {
        var t = s.Timers;
        for (int i = 0; i < 4; i++)
        {
            var tm = t[i];
            if (!tm.On || (i > 0 && (tm.Control & 4) != 0)) continue;
            tm.Sub += cycles;
            int p = tm.Prescale;
            if (tm.Sub < p) continue;
            int ticks = tm.Sub / p;
            tm.Sub -= ticks * p;
            AddTicks(s, i, ticks);
        }
    }

    void AddTicks(CpuState s, int i, int ticks)
    {
        var tm = s.Timers[i];
        long c = tm.Counter + (long)ticks;
        while (c > 0xFFFF)
        {
            c = tm.Reload + (c - 0x10000);
            if ((tm.Control & 0x40) != 0) Raise(s, IrqTimer0 + i);
            if (i < 3 && s.Timers[i + 1].On && (s.Timers[i + 1].Control & 4) != 0) AddTicks(s, i + 1, 1);
            if (tm.Reload == 0xFFFF && c > 0xFFFF) { c = 0xFFFF; break; }
        }
        tm.Counter = (int)c;
    }

    void WriteTimerControl(CpuState s, int i, ushort v)
    {
        var tm = s.Timers[i];
        bool wasOn = tm.On;
        tm.Control = (ushort)(v & 0xC7);
        if (!wasOn && tm.On) { tm.Counter = tm.Reload; tm.Sub = 0; }
    }

    // ------------------------------------------------------------------ DMA

    void WriteDmaControl(CpuState s, int ch, ushort v)
    {
        var d = s.Dmas[ch];
        bool was = d.On;
        d.Cnt = v;
        if (was || !d.On) return;
        d.CurSrc = d.Src;
        d.CurDst = d.Dst;
        d.CurCount = DmaCount(s, d);
        if (DmaTiming(s, d) == 0) RunDma(s, d);
        else if (s.IsArm9 && DmaTiming(s, d) == 7) RunDma(s, d); // 3D command FIFO: accepted at once
        else if (DmaTiming(s, d) == (s.IsArm9 ? 5 : 2) && _cardReady) RunCardDmas(s);
    }

    uint DmaCount(CpuState s, CpuState.Dma d)
    {
        uint c = s.IsArm9 ? (d.Count | ((uint)(d.Cnt & 0x1F) << 16)) & 0x1FFFFF : d.Count & (d.Index == 3 ? 0xFFFFu : 0x3FFFu);
        if (c == 0) c = s.IsArm9 ? 0x200000u : d.Index == 3 ? 0x10000u : 0x4000u;
        return c;
    }

    static int DmaTiming(CpuState s, CpuState.Dma d) => s.IsArm9 ? (d.Cnt >> 11) & 7 : (d.Cnt >> 12) & 3;

    void TriggerDma(CpuState s, int timing)
    {
        foreach (var d in s.Dmas)
            if (d.On && DmaTiming(s, d) == timing) RunDma(s, d);
    }

    void RunDma(CpuState s, CpuState.Dma d)
    {
        var bus = s.Cpu.Bus;
        bool words = (d.Cnt & 0x400) != 0;
        int unit = words ? 4 : 2;
        int dstCtl = (d.Cnt >> 5) & 3, srcCtl = (d.Cnt >> 7) & 3;
        int timing = DmaTiming(s, d);
        uint n = d.CurCount;
        if (timing == (s.IsArm9 ? 5 : 2)) n = Math.Min(n, 1); // card: one word each time a word is ready
        for (uint k = 0; k < n; k++)
        {
            if (words) bus.Write32(d.CurDst & ~3u, bus.Read32(d.CurSrc & ~3u));
            else bus.Write16(d.CurDst & ~1u, bus.Read16(d.CurSrc & ~1u));
            if (srcCtl == 0) d.CurSrc += (uint)unit; else if (srcCtl == 1) d.CurSrc -= (uint)unit;
            if (dstCtl == 0 || dstCtl == 3) d.CurDst += (uint)unit; else if (dstCtl == 1) d.CurDst -= (uint)unit;
        }
        s.Cpu.Cycles += n * 2;
        if (timing == (s.IsArm9 ? 5 : 2))
        {
            d.CurCount -= n;
            if (d.CurCount > 0) return;
        }
        if ((d.Cnt & 0x4000) != 0) Raise(s, IrqDma0 + d.Index);
        if ((d.Cnt & 0x200) != 0 && timing != 0)
        {
            d.CurCount = DmaCount(s, d);
            if (dstCtl == 3) d.CurDst = d.Dst;
        }
        else d.Cnt &= 0x7FFF;
    }

    // ------------------------------------------------------------------ IPC

    ushort IpcSyncRead(CpuState s) =>
        (ushort)((Other(s).SyncOut & 0xF) | ((s.SyncOut & 0xF) << 8) | (s.SyncIrq ? 0x4000 : 0));

    void IpcSyncWrite(CpuState s, ushort v)
    {
        s.SyncOut = (v >> 8) & 0xF;
        s.SyncIrq = (v & 0x4000) != 0;
        if ((v & 0x2000) != 0 && Other(s).SyncIrq) Raise(Other(s), IrqIpcSync);
    }

    ushort IpcFifoCntRead(CpuState s)
    {
        var recv = Other(s).Send;
        int v = 0;
        if (s.Send.Count == 0) v |= 1;
        if (s.Send.Count >= 16) v |= 2;
        if (s.SendEmptyIrq) v |= 4;
        if (recv.Count == 0) v |= 0x100;
        if (recv.Count >= 16) v |= 0x200;
        if (s.RecvIrq) v |= 0x400;
        if (s.FifoError) v |= 0x4000;
        if (s.FifoEnable) v |= 0x8000;
        return (ushort)v;
    }

    void IpcFifoCntWrite(CpuState s, ushort v)
    {
        bool sendIrq = (v & 4) != 0, recvIrq = (v & 0x400) != 0;
        if ((v & 8) != 0) { s.Send.Clear(); }
        if (sendIrq && !s.SendEmptyIrq && s.Send.Count == 0) Raise(s, IrqIpcSendEmpty);
        if (recvIrq && !s.RecvIrq && Other(s).Send.Count > 0) Raise(s, IrqIpcRecv);
        s.SendEmptyIrq = sendIrq;
        s.RecvIrq = recvIrq;
        if ((v & 0x4000) != 0) s.FifoError = false;
        s.FifoEnable = (v & 0x8000) != 0;
    }

    void IpcSend(CpuState s, uint v)
    {
        if (!s.FifoEnable) return;
        if (s.Send.Count >= 16) { s.FifoError = true; return; }
        bool wasEmpty = s.Send.Count == 0;
        s.Send.Enqueue(v);
        if (wasEmpty && Other(s).RecvIrq) Raise(Other(s), IrqIpcRecv);
    }

    uint IpcReceive(CpuState s)
    {
        var q = Other(s).Send;
        if (!s.FifoEnable) return q.Count > 0 ? q.Peek() : s.LastRecv;
        if (q.Count == 0) { s.FifoError = true; return s.LastRecv; }
        s.LastRecv = q.Dequeue();
        if (q.Count == 0 && Other(s).SendEmptyIrq) Raise(Other(s), IrqIpcSendEmpty);
        return s.LastRecv;
    }

    // ------------------------------------------------------------------ hardware math (ARM9)

    readonly byte[] _math = new byte[0x40];
    ushort _divCnt, _sqrtCnt;

    void DoDivide()
    {
        long num = (long)BitConverter.ToUInt64(_math, 0x10), den = (long)BitConverter.ToUInt64(_math, 0x18);
        int mode = _divCnt & 3;
        if (mode == 0) { num = (int)num; den = (int)den; }
        else if (mode == 1 || mode == 3) den = (int)den;
        long q, r;
        if (den == 0)
        {
            q = num < 0 ? 1 : -1;
            r = num;
        }
        else if (num == long.MinValue && den == -1) { q = num; r = 0; }
        else if (mode == 0 && num == int.MinValue && den == -1) { q = 0x80000000L; r = 0; }
        else { q = num / den; r = num % den; }
        long denFull = (long)BitConverter.ToUInt64(_math, 0x18);
        _divCnt = (ushort)((_divCnt & 3) | (denFull == 0 ? 0x4000 : 0));
        BitConverter.GetBytes(q).CopyTo(_math, 0x20);
        BitConverter.GetBytes(r).CopyTo(_math, 0x28);
    }

    void DoSqrt()
    {
        ulong v = BitConverter.ToUInt64(_math, 0x38);
        if ((_sqrtCnt & 1) == 0) v &= 0xFFFFFFFF;
        ulong r = (ulong)Math.Sqrt(v);
        while (r * r > v) r--;
        while ((r + 1) * (r + 1) <= v) r++;
        BitConverter.GetBytes((uint)r).CopyTo(_math, 0x34);
    }
}

/// <summary>The ARM9's coprocessor 15: memory protection settings, caches (ignored), TCMs and "wait for interrupt".</summary>
public sealed class Cp15 : ICp15
{
    readonly NdsMachine _m;
    public uint Control = 0x00012078;
    public uint DtcmSetting, ItcmSetting;
    public uint DtcmBase = 0xFFFFFFFF, DtcmMask = 0, ItcmSize = 0;
    readonly Dictionary<int, uint> _other = new();

    public Cp15(NdsMachine m) => _m = m;

    public bool DtcmOn => (Control & (1 << 16)) != 0 && (Control & (1 << 17)) == 0;
    public bool ItcmOn => (Control & (1 << 18)) != 0 && (Control & (1 << 19)) == 0;

    void Update()
    {
        int dsz = (int)((DtcmSetting >> 1) & 0x1F);
        uint dsize = dsz < 3 ? 0x1000u : 0x200u << dsz;
        DtcmMask = ~(dsize - 1);
        DtcmBase = DtcmSetting & DtcmMask;
        int isz = (int)((ItcmSetting >> 1) & 0x1F);
        ItcmSize = isz < 3 ? 0x1000u : 0x200u << isz;
        _m.Arm9.VectorBase = (Control & 0x2000) != 0 ? 0xFFFF0000 : 0;
    }

    public uint Read(int crn, int crm, int op1, int op2)
    {
        switch (crn)
        {
            case 0: return op2 switch { 1 => 0x0F0D2112, 2 => 0x00140180, _ => 0x41059461 };
            case 1: return Control;
            case 9 when crm == 1: return op2 == 0 ? DtcmSetting : ItcmSetting;
            default: return _other.TryGetValue((crn << 12) | (crm << 8) | (op1 << 4) | op2, out var v) ? v : 0;
        }
    }

    public void Write(int crn, int crm, int op1, int op2, uint value)
    {
        switch (crn)
        {
            case 1: Control = (value & 0x000FF085) | 0x78; Update(); return;
            case 7:
                if ((crm == 0 && op2 == 4) || (crm == 8 && op2 == 2)) _m.Halt(_m.S9); // wait for interrupt
                return;
            case 9 when crm == 1:
                if (op2 == 0) DtcmSetting = value; else ItcmSetting = value;
                Update();
                return;
            default:
                _other[(crn << 12) | (crm << 8) | (op1 << 4) | op2] = value;
                return;
        }
    }

    public void Set(uint control, uint dtcm, uint itcm)
    {
        Control = control;
        DtcmSetting = dtcm;
        ItcmSetting = itcm;
        Update();
    }
}
