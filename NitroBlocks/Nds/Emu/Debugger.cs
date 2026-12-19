namespace NitroBlocks.Nds.Emu;

public enum StopWhy { Paused, Breakpoint, Step, Watch }
public enum StepKind { None, Into, Over, Out }

/// <summary>Why and where the game stopped. <see cref="At"/> is the instruction that did it (0: the hardware, not the program).</summary>
public sealed record StopInfo(StopWhy Why, bool Arm9, uint Pc, uint At, WatchPoint? Watch = null, uint Old = 0, uint New = 0);

public sealed class Breakpoint(bool arm9, uint address)
{
    public bool Arm9 => arm9;
    public uint Address => address;
    public bool On = true;
    public int Hits;
}

/// <summary>A place in memory to keep an eye on: who writes (or reads) it.</summary>
public sealed class WatchPoint(uint address, int size)
{
    public uint Address => address;
    public int Size => size;
    public string Name = "";
    /// <summary>Stop the game, instead of only writing down who did it.</summary>
    public bool Stop;
    public bool Reads;
    /// <summary>Writing the number that's already there doesn't count.</summary>
    public bool OnlyChanges = true;
    internal uint Before;

    public sealed record Who(bool Arm9, uint At, bool Write) { public int Count; public uint Last; }
    readonly Dictionary<(bool, uint, bool), Who> _who = new();

    internal void Note(bool arm9, uint at, bool write, uint value)
    {
        lock (_who)
        {
            if (!_who.TryGetValue((arm9, at, write), out var w))
            {
                if (_who.Count >= 200) return;
                _who[(arm9, at, write)] = w = new Who(arm9, at, write);
            }
            w.Count++;
            w.Last = value;
        }
    }
    /// <summary>The instructions that used this place, the busiest first.</summary>
    public List<Who> Found() { lock (_who) return _who.Values.OrderByDescending(w => w.Count).ThenBy(w => w.At).ToList(); }
    public void Forget() { lock (_who) _who.Clear(); }
}

/// <summary>
/// Stops a running game at chosen places and walks through its code. When the game stops, the thread that runs it waits
/// inside <see cref="Stop"/>, in the middle of a frame, until <see cref="Go"/> is called. Costs nothing while nothing is set.
/// </summary>
public sealed class Debugger
{
    readonly NdsMachine _m;
    readonly ManualResetEventSlim _go = new(false);
    readonly object _lock = new();
    readonly List<Breakpoint> _breaks = new();
    readonly List<WatchPoint> _watches = new();
    volatile HashSet<uint> _at9 = new(), _at7 = new();
    volatile bool _request, _quit, _stopped;

    // Walking through code
    ArmCpu? _cpu;
    StepKind _step;
    uint _from, _sp, _waitAt, _irqPc;
    int _depth, _irqMode;
    bool _waiting, _done, _inIrq;
    StopInfo? _hit;
    (bool Arm9, uint Address)? _runTo;

    /// <summary>Something has to be checked at every instruction.</summary>
    public volatile bool Active;
    public bool IsStopped => _stopped;
    public StopInfo? Info { get; private set; }
    /// <summary>Raised on the game's own thread.</summary>
    public event Action<StopInfo>? Stopped;

    public Debugger(NdsMachine m)
    {
        _m = m;
        m.Arm9.Debug = m.Arm7.Debug = this;
    }

    public IReadOnlyList<Breakpoint> Breakpoints { get { lock (_lock) return _breaks.ToArray(); } }
    public IReadOnlyList<WatchPoint> Watches { get { lock (_lock) return _watches.ToArray(); } }

    void Update()
    {
        _at9 = _breaks.Where(b => b.On && b.Arm9).Select(b => b.Address).ToHashSet();
        _at7 = _breaks.Where(b => b.On && !b.Arm9).Select(b => b.Address).ToHashSet();
        Active = !_quit && (_request || _step != StepKind.None || _runTo != null || _hit != null || _at9.Count + _at7.Count + _watches.Count > 0);
    }

    public void Add(Breakpoint b) { lock (_lock) { if (_breaks.Any(x => x.Arm9 == b.Arm9 && x.Address == b.Address)) return; _breaks.Add(b); Update(); } }
    public void Remove(Breakpoint b) { lock (_lock) { _breaks.Remove(b); Update(); } }
    /// <summary>Call after changing a breakpoint's <see cref="Breakpoint.On"/>.</summary>
    public void Refresh() { lock (_lock) Update(); }

    /// <summary>Puts a breakpoint somewhere, or takes it away.</summary>
    public bool Toggle(bool arm9, uint address)
    {
        lock (_lock)
        {
            int i = _breaks.FindIndex(b => b.Arm9 == arm9 && b.Address == address);
            if (i >= 0) _breaks.RemoveAt(i); else _breaks.Add(new(arm9, address));
            Update();
            return i < 0;
        }
    }

    public void Add(WatchPoint w) { lock (_lock) { _watches.Add(w); _m.Watch(_watches.ToArray(), this); Update(); } }
    public void Remove(WatchPoint w) { lock (_lock) { _watches.Remove(w); _m.Watch(_watches.ToArray(), this); Update(); } }

    // ================================================================ from the window

    /// <summary>Stops at the next instruction.</summary>
    public void Break() { lock (_lock) { if (_stopped) return; _request = true; Update(); } }

    /// <summary>Continues: freely, or only one step.</summary>
    public void Go(StepKind step = StepKind.None, bool arm9 = true, uint runTo = 0)
    {
        lock (_lock)
        {
            _cpu = arm9 ? _m.Arm9 : _m.Arm7;
            _step = step;
            _from = _cpu.Pc; _sp = _cpu.R[13];
            _depth = 0;
            _waiting = _done = _inIrq = false;
            _runTo = runTo != 0 ? (arm9, runTo) : null;
            _request = _stopped = false;
            Update();
        }
        _go.Set();
    }

    /// <summary>The game is being closed: let it run on without stopping.</summary>
    public void Release()
    {
        lock (_lock) { _quit = true; Update(); }
        _go.Set();
    }

    // ================================================================ from the processors

    void Stop(ArmCpu cpu, StopWhy why, uint at, StopInfo? info = null)
    {
        lock (_lock)
        {
            if (_quit) return;
            _step = StepKind.None;
            _runTo = null;
            _request = _waiting = _done = _inIrq = false;
            _hit = null;
            Update();
            Info = (info ?? new StopInfo(why, cpu.V5, cpu.Pc, at)) with { Pc = cpu.Pc };
            _go.Reset();
            _stopped = true;
        }
        Stopped?.Invoke(Info);
        _go.Wait();
        _stopped = false;
    }

    internal void Before(ArmCpu cpu)
    {
        if (_quit) return;
        if (_hit is { } h && h.Arm9 == cpu.V5) { Stop(cpu, StopWhy.Watch, h.At, h); return; }
        if ((cpu.V5 ? _at9 : _at7).Contains(cpu.Pc))
        {
            lock (_lock) if (_breaks.Find(b => b.Arm9 == cpu.V5 && b.Address == cpu.Pc) is { } b) b.Hits++;
            Stop(cpu, StopWhy.Breakpoint, cpu.Pc);
            return;
        }
        if (_request && cpu.V5) { Stop(cpu, StopWhy.Paused, cpu.Pc); return; }
        if (_runTo is { } to && to.Arm9 == cpu.V5 && to.Address == cpu.Pc) { Stop(cpu, StopWhy.Step, cpu.Pc); return; }
        if (cpu != _cpu || _step == StepKind.None || _inIrq) return;
        if (_done || (_waiting && cpu.Pc == _waitAt && cpu.R[13] >= _sp)) Stop(cpu, StopWhy.Step, cpu.Pc);
    }

    /// <summary>An interrupt cuts in: walking through code skips over it.</summary>
    internal void Interrupt(ArmCpu cpu)
    {
        if (cpu != _cpu || _step == StepKind.None || _inIrq) return;
        _inIrq = true;
        _irqPc = cpu.Pc;
        _irqMode = cpu.Mode;
    }

    internal void After(ArmCpu cpu, uint pc, bool thumb)
    {
        if (cpu != _cpu || _step == StepKind.None) return;
        if (_inIrq) { if (cpu.Pc == _irqPc && cpu.Mode == _irqMode) _inIrq = false; return; }
        if (_waiting || cpu.Pc == pc) return; // a BIOS call that waits runs again and again
        uint next = pc + (thumb ? 2u : 4u), back = cpu.R[14] & ~1u;
        bool jumped = cpu.Pc != next;
        bool call = jumped && (back == next || (thumb && back == pc + 4));
        switch (_step)
        {
            case StepKind.Into: _done = true; break;
            case StepKind.Over:
                if (call) { _waiting = true; _waitAt = back; } else _done = true;
                break;
            case StepKind.Out:
                if (call) _depth++;
                else if (jumped && Returns(cpu, pc, thumb) && _depth-- == 0) _done = true;
                break;
        }
    }

    bool Returns(ArmCpu cpu, uint pc, bool thumb) => (thumb
        ? Code.Disassembler.Thumb((ushort)_m.Peek(pc, 2, cpu.V5), (ushort)_m.Peek(pc + 2, 2, cpu.V5), pc, cpu.V5)
        : Code.Disassembler.Arm(_m.Peek(pc, 4, cpu.V5), pc, cpu.V5)).IsReturn;

    internal void Touched(ArmCpu cpu, WatchPoint w, bool write)
    {
        if (_quit) return;
        uint now = _m.Peek(w.Address, w.Size, cpu.V5);
        if (write ? w.OnlyChanges && now == w.Before : !w.Reads) return;
        uint at = cpu.Busy ? cpu.Pc : 0;
        w.Note(cpu.V5, at, write, now);
        if (w.Stop) _hit ??= new StopInfo(StopWhy.Watch, cpu.V5, cpu.Pc, at, w, w.Before, now);
    }

    // ================================================================ the list of calls

    /// <summary>
    /// How the program got where it is: the current place first, then who called it. DS programs don't write this down, so it's
    /// worked out from the return addresses on the stack; <paramref name="functionOf"/> (start of the function around an address, or 0) keeps leftovers out.
    /// </summary>
    public static List<uint> Calls(NdsMachine m, bool arm9, Func<uint, uint> functionOf)
    {
        var cpu = arm9 ? m.Arm9 : m.Arm7;
        var list = new List<uint> { cpu.Pc };
        uint here = functionOf(cpu.Pc);
        // Returns where the call was made, or 0 if this isn't an address a call comes back to.
        uint Site(uint r, bool fromLr)
        {
            bool thumb = (r & 1) != 0;
            uint a = r & ~1u;
            if (a < 0x1000 || a >= 0x04000000 && a < 0xFFFF0000 || (!thumb && (a & 3) != 0)) return 0;
            uint site = thumb ? a - 4 : a - 4, target = 0;
            if (thumb)
            {
                var two = Code.Disassembler.Thumb((ushort)m.Peek(a - 4, 2, arm9), (ushort)m.Peek(a - 2, 2, arm9), a - 4, arm9);
                var one = Code.Disassembler.Thumb((ushort)m.Peek(a - 2, 2, arm9), 0, a - 2, arm9);
                if (two.Op is Code.Op.Bl or Code.Op.Blx && two.Size == 4) target = two.Target;
                else if (one.Op == Code.Op.Blx && one.Rm >= 0) site = a - 2;
                else return 0;
            }
            else
            {
                var i = Code.Disassembler.Arm(m.Peek(a - 4, 4, arm9), a - 4, arm9);
                if (i.Op is not (Code.Op.Bl or Code.Op.Blx)) return 0;
                if (i.Op == Code.Op.Bl || i.Rm < 0) target = i.Target;
            }
            if (here != 0 && target != 0 && target != here) return 0;
            if (fromLr && here != 0 && functionOf(site) == here && target != here) return 0; // left over from a call that has finished
            return site;
        }
        uint first = Site(cpu.R[14], true);
        if (first != 0) { list.Add(first); here = functionOf(first); }
        uint sp = cpu.R[13] & ~3u;
        bool same = first != 0;
        for (uint k = 0; k < 2048 && list.Count < 60; k++)
        {
            uint a = sp + k * 4;
            if (((a ^ sp) >> 24) != 0) break;
            uint word = m.Peek(a, 4, arm9);
            // The return address is often still in LR as well as on the stack.
            if (same && word == cpu.R[14]) { same = false; continue; }
            uint site = Site(word, false);
            if (site == 0) continue;
            list.Add(site);
            here = functionOf(site);
        }
        return list;
    }
}

/// <summary>Sits between a processor and memory while places are being watched.</summary>
sealed class WatchBus : IArmBus
{
    readonly IArmBus _in;
    readonly ArmCpu _cpu;
    readonly Debugger _d;
    readonly NdsMachine _m;
    readonly WatchPoint[] _all;
    readonly uint _lo = uint.MaxValue, _hi;

    public WatchBus(NdsMachine m, IArmBus inner, ArmCpu cpu, Debugger d, WatchPoint[] all)
    {
        _m = m; _in = inner; _cpu = cpu; _d = d; _all = all;
        foreach (var w in all) { _lo = Math.Min(_lo, w.Address); _hi = Math.Max(_hi, w.Address + (uint)w.Size); }
    }

    bool Near(ref uint a, uint size)
    {
        a = _m.Home(a, _cpu.V5);
        return a < _hi && a + size > _lo;
    }

    void Note(uint a, uint size, bool write) { foreach (var w in _all) if (a < w.Address + (uint)w.Size && a + size > w.Address) _d.Touched(_cpu, w, write); }
    void Remember() { foreach (var w in _all) w.Before = _m.Peek(w.Address, w.Size, _cpu.V5); }

    // Fetching the instruction itself isn't reading data.
    void Read(uint a, uint size) { if (a == _cpu.Pc && _cpu.Busy) return; uint h = a; if (Near(ref h, size)) Note(h, size, false); }

    public byte Read8(uint a) { Read(a, 1); return _in.Read8(a); }
    public ushort Read16(uint a) { Read(a & ~1u, 2); return _in.Read16(a); }
    public uint Read32(uint a) { Read(a & ~3u, 4); return _in.Read32(a); }
    public void Write8(uint a, byte v) { uint h = a; if (!Near(ref h, 1)) { _in.Write8(a, v); return; } Remember(); _in.Write8(a, v); Note(h, 1, true); }
    public void Write16(uint a, ushort v) { uint h = a & ~1u; if (!Near(ref h, 2)) { _in.Write16(a, v); return; } Remember(); _in.Write16(a, v); Note(h, 2, true); }
    public void Write32(uint a, uint v) { uint h = a & ~3u; if (!Near(ref h, 4)) { _in.Write32(a, v); return; } Remember(); _in.Write32(a, v); Note(h, 4, true); }
}

public sealed partial class NdsMachine
{
    IArmBus _raw9 = null!, _raw7 = null!;

    /// <summary>Reads memory without changing anything, for showing it. Places that do something when they're read give 0.</summary>
    public uint Peek(uint a, int size = 1, bool arm9 = true)
    {
        if (a >= 0x04100000 && a < 0x05000000) return 0;
        var bus = !arm9 || (a >= 0x03800000 && a < 0x04000000) ? _raw7 : _raw9;
        if (size == 1) return bus.Read8(a);
        if (size == 2) return (a & 1) == 0 ? bus.Read16(a) : (uint)(bus.Read8(a) | bus.Read8(a + 1) << 8);
        return (a & 3) == 0 ? bus.Read32(a) : (uint)(bus.Read8(a) | bus.Read8(a + 1) << 8 | bus.Read8(a + 2) << 16 | bus.Read8(a + 3) << 24);
    }

    /// <summary>Changes memory the way the program would.</summary>
    public void Poke(uint a, uint v, int size = 1, bool arm9 = true)
    {
        var bus = !arm9 || (a >= 0x03800000 && a < 0x04000000) ? _raw7 : _raw9;
        if (size == 4 && (a & 3) == 0) { bus.Write32(a, v); return; }
        if (size == 2 && (a & 1) == 0) { bus.Write16(a, (ushort)v); return; }
        if (size == 1 && a >= 0x05000000)
        {
            // Video memory can't be written one byte at a time.
            uint h = bus.Read16(a & ~1u);
            bus.Write16(a & ~1u, (ushort)((a & 1) == 0 ? (h & 0xFF00) | (v & 0xFF) : (h & 0xFF) | (v & 0xFF) << 8));
            return;
        }
        for (int i = 0; i < size; i++) Poke1(bus, a + (uint)i, (byte)(v >> (i * 8)));
        static void Poke1(IArmBus bus, uint a, byte v) => bus.Write8(a, v);
    }

    /// <summary>Main memory shows up in several places; this gives the first one.</summary>
    public uint Home(uint a, bool arm9)
    {
        if (a >> 24 != 2) return a;
        if (arm9 && Cp15.DtcmOn && (a & Cp15.DtcmMask) == Cp15.DtcmBase) return a;
        return 0x02000000 | (a & 0x3FFFFF);
    }

    internal void Watch(WatchPoint[] all, Debugger d)
    {
        Arm9.Bus = all.Length == 0 ? _raw9 : new WatchBus(this, _raw9, Arm9, d, all);
        Arm7.Bus = all.Length == 0 ? _raw7 : new WatchBus(this, _raw7, Arm7, d, all);
    }
}
