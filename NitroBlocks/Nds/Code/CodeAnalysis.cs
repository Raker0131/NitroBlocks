using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

[Flags]
public enum Hardware { None = 0, Buttons = 1, Touch = 2, Screen = 4, Vram = 8, Graphics3D = 16, Sound = 32, Timers = 64, Dma = 128, Card = 256, Link = 512, Math = 1024, Interrupts = 2048, Wireless = 4096 }

public sealed class CodeFunction
{
    public uint Address { get; init; }
    public bool Thumb { get; init; }
    /// <summary>The end of the last instruction.</summary>
    public uint CodeEnd { get; set; }
    /// <summary>The end of the constants stored after the code.</summary>
    public uint End { get; set; }
    public int Instructions { get; set; }
    /// <summary>Functions this one calls: where the call is, and where it goes.</summary>
    public List<(uint Site, uint Target)> Calls { get; } = new();
    /// <summary>The calls to this function, in this program.</summary>
    public List<uint> Callers { get; } = new();
    public Hardware Hardware { get; set; }
    /// <summary>Addresses of data it uses, with the instruction that does it.</summary>
    public List<(uint Site, uint Data, bool Write)> Data { get; } = new();
    /// <summary>A name that could be worked out from the code ("bios_Div"), or null.</summary>
    public string? AutoName { get; set; }
    public bool Broken { get; set; }
}

/// <summary>Everything found in one program: its functions, who calls who, and its texts.</summary>
public sealed class CodeAnalysis
{
    public CodeProgram Program { get; }
    public CodeAnalysis? Parent { get; }
    /// <summary>How many arguments each function takes.</summary>
    internal Dictionary<uint, int> ArgCounts { get; } = new();
    public SortedDictionary<uint, CodeFunction> Functions { get; } = new();
    public SortedDictionary<uint, string> Texts { get; } = new();
    /// <summary>Data address → instructions that use it.</summary>
    public Dictionary<uint, List<uint>> DataUses { get; } = new();
    uint[] _starts = Array.Empty<uint>();
    CodeFunction[] _byStart = Array.Empty<CodeFunction>();
    readonly List<(CodeSegment Seg, byte[] Map)> _map = new();
    readonly Dictionary<uint, bool> _known = new(); // function starts → Thumb

    CodeAnalysis(CodeProgram p, CodeAnalysis? parent)
    {
        Program = p;
        Parent = parent;
        foreach (var s in p.Segments) _map.Add((s, new byte[s.Data.Length / 2 + 2]));
    }

    public CodeFunction? FunctionAt(uint start) => Functions.TryGetValue(start, out var f) ? f : Parent?.FunctionAt(start);

    /// <summary>The function an address is inside of, or null.</summary>
    public CodeFunction? FunctionWith(uint a)
    {
        int i = Array.BinarySearch(_starts, a);
        if (i < 0) i = ~i - 1;
        for (int k = i; k >= 0 && k > i - 8; k--) if (a >= _byStart[k].Address && a < _byStart[k].End) return _byStart[k];
        return Parent?.FunctionWith(a);
    }

    public bool IsFunction(uint a) => _known.ContainsKey(a) || Parent?.IsFunction(a) == true;

    public FunctionFlow Flow(CodeFunction f) => FunctionFlow.Trace(Program, f.Address, f.Thumb, IsFunction);

    // ================================================================ finding functions

    readonly Queue<(uint Address, bool Thumb)> _queue = new();
    readonly HashSet<uint> _literals = new();

    bool Add(uint address, bool thumb)
    {
        if (_known.ContainsKey(address) || !Program.Owns(address) || (address & (thumb ? 1u : 3u)) != 0) return false;
        _known[address] = thumb;
        _queue.Enqueue((address, thumb));
        return true;
    }

    void Drain(CancellationToken cancel)
    {
        while (_queue.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var (address, thumb) = _queue.Dequeue();
            var flow = FunctionFlow.Trace(Program, address, thumb, IsFunction);
            foreach (var i in flow.Code.Values)
            {
                Mark(i.Address, i.Size, (byte)(thumb ? 2 : 1));
                if (i.Op is Op.Bl or Op.Blx && i.Rm < 0) Add(i.Target, i.ToThumb);
                else if (flow.TailCalls.Contains(i.Address)) Add(i.Target, thumb);
            }
            foreach (var t in flow.KnownJumps.Values) Add(t & ~1u, (t & 1) != 0);
            foreach (var l in flow.Literals)
            {
                Mark(l, 4, 3);
                if (Program.TryRead32(l, out uint v)) _literals.Add(v);
            }
            foreach (var sw in flow.Switches.Values)
                for (int k = 0; k < sw.Targets.Length; k++)
                {
                    uint at = sw.Address + (thumb ? 2u + (uint)k * 2 : 8u + (uint)k * 4);
                    if (thumb) Mark(at, 2, 3); else if (sw.Targets[k] != at) Mark(at, 4, 3);
                }
        }
    }

    /// <param name="known">Starts of functions somebody already knows (+1 for Thumb).</param>
    public static CodeAnalysis Run(CodeProgram p, CodeAnalysis? parent = null, Action<string>? progress = null, CancellationToken cancel = default, IEnumerable<uint>? known = null)
    {
        var a = new CodeAnalysis(p, parent);
        foreach (var e in p.Entries.Concat(known ?? Array.Empty<uint>())) a.Add(e & ~1u, (e & 1) != 0);
        progress?.Invoke("Following the program from its start…");
        a.Drain(cancel);
        for (int round = 0; round < 12; round++)
        {
            int before = a._known.Count;
            progress?.Invoke($"Found {before:N0} functions. Looking for more…");
            // Addresses of functions kept in constants and tables.
            foreach (var v in a._literals.ToList()) a.TryPointer(v);
            a._literals.Clear();
            a.Drain(cancel);
            foreach (var (s, m) in a._map)
                for (uint o = 0; o + 4 <= s.Data.Length; o += 4)
                    if (m[o / 2] is 0 or 3) a.TryPointer(Bin.U32(s.Data, o));
            a.Drain(cancel);
            foreach (var (s, m) in a._map) a.SearchGaps(s, m, cancel);
            if (a._known.Count == before) break;
        }
        progress?.Invoke("Working out what each function does…");
        a.Describe(cancel);
        a.FindTexts();
        progress?.Invoke("Counting what each function is given…");
        new Decompiler(p, a).CountAllArgs(cancel);
        return a;
    }

    /// <summary>Code nobody points at: functions start by saving registers, or come right after the one before.</summary>
    void SearchGaps(CodeSegment s, byte[] m, CancellationToken cancel)
    {
        for (uint o = 0; o + 2 <= s.Data.Length; o += 2)
        {
            if (m[o / 2] != 0) continue;
            uint at = s.Address + o;
            byte last = o > 0 ? m[o / 2 - 1] : (byte)0;
            if ((o & 3) == 0 && o + 4 <= s.Data.Length)
            {
                uint w = Bin.U32(s.Data, o);
                bool push = (w & 0xFFFF4000) == 0xE92D4000 || w == 0xE52DE004;
                if ((push || (last != 0 && w != 0)) && Plausible(at, false, push ? 1 : 2) && Add(at, false)) { Drain(cancel); continue; }
            }
            ushort h = Bin.U16(s.Data, o);
            bool tpush = (h & 0xFF00) == 0xB500;
            if ((tpush || (last == 2 && h != 0)) && Plausible(at, true, tpush ? 3 : 2) && Add(at, true)) Drain(cancel);
        }
    }

    void Mark(uint address, int size, byte kind)
    {
        foreach (var (s, m) in _map)
        {
            if (!s.Has(address)) continue;
            uint o = (address - s.Address) / 2;
            for (int k = 0; k < size / 2 && o + k < m.Length; k++) m[o + k] = kind;
            return;
        }
    }

    /// <summary>0 unknown, 1 ARM code, 2 Thumb code, 3 constants and tables.</summary>
    public int KindAt(uint address)
    {
        foreach (var (s, m) in _map) if (s.Has(address)) return m[(address - s.Address) / 2];
        return 0;
    }

    void TryPointer(uint v)
    {
        uint at = v & ~1u;
        bool thumb = (v & 1) != 0;
        if (v < 0x01000000 || (!thumb && (at & 3) != 0) || !Program.Owns(at) || _known.ContainsKey(at) || KindAt(at) != 0) return;
        if (!Program.TryDecode(at, thumb, out var i)) return;
        bool push = (i.Op == Op.Stm && i.Rn == 13 && (i.List & 0x4000) != 0) || (i.Op == Op.Str && i.Rd == 14 && i.Rn == 13);
        if (Plausible(at, thumb, push ? 1 : thumb ? 2 : 3)) Add(at, thumb);
    }

    /// <summary>Follows code without keeping it, to see if it makes sense as a function.</summary>
    bool Plausible(uint at, bool thumb, int minimum)
    {
        var f = FunctionFlow.Trace(Program, at, thumb, IsFunction, 4000);
        if (f.Broken != null || !f.Returns || f.Code.Count < minimum) return false;
        foreach (var i in f.Code.Values)
        {
            // Things a compiler doesn't make, but random data does.
            if (KindAt(i.Address) == 3) return false;
            if (i.Address == at && i.Cond != Cond.AL) return false;
            if (i.Op == Op.Swi && i.Imm > 0x2F) return false;
            if (i.Op == Op.Bkpt) return false;
            if (i.Op is Op.Mcr or Op.Mrc && (i.Extra >> 8 & 15) != 15) return false;
            if (i.Op is Op.Bl or Op.Blx or Op.B && i.Rm < 0 && Program.SegmentAt(i.Target) == null && i.Target is not (>= 0x01FF8000 and < 0x02400000)) return false;
            if (i.Literal is { } l && Program.SegmentAt(l) == null) return false;
            // What it calls must look like code too.
            if ((i.Op is Op.Bl or Op.Blx && i.Rm < 0 || f.TailCalls.Contains(i.Address)) && Program.Owns(i.Target) && !_known.ContainsKey(i.Target))
            {
                if (KindAt(i.Target) != 0) return false;
                var t = FunctionFlow.Trace(Program, i.Target, i.Op == Op.B ? thumb : i.ToThumb, IsFunction, 4000);
                if (t.Broken != null || t.Code.Values.Any(x => x.Thumb && x.Raw == 0)) return false;
            }
            if (i.Op is Op.Ldm or Op.Stm && i.Rn == 15 || i.IsStore && i.Rn == 15) return false;
            // Doing nothing with a register: 0x0000 is LSL r0, r0, #0.
            if (thumb && i.Raw == 0) return false;
        }
        return true;
    }

    // ================================================================ what functions do

    void Describe(CancellationToken cancel)
    {
        foreach (var (address, thumb) in _known.OrderBy(k => k.Key))
        {
            cancel.ThrowIfCancellationRequested();
            var flow = FunctionFlow.Trace(Program, address, thumb, IsFunction);
            var f = new CodeFunction { Address = address, Thumb = thumb, Instructions = flow.Code.Count, Broken = flow.Broken != null };
            uint end = address;
            foreach (var i in flow.Code.Values) end = Math.Max(end, i.Next);
            foreach (var sw in flow.Switches.Values) end = Math.Max(end, sw.Address + (thumb ? 2u : 8u) + (uint)sw.Targets.Length * (thumb ? 2u : 4u));
            f.CodeEnd = end;
            foreach (var l in flow.Literals.OrderBy(x => x)) if (l >= end && l <= end + 64) end = l + 4;
            f.End = end;
            Follow(f, flow);
            Functions[address] = f;
        }
        _starts = Functions.Keys.ToArray();
        _byStart = Functions.Values.ToArray();
        foreach (var f in Functions.Values)
        {
            foreach (var (site, target) in f.Calls) if (Functions.TryGetValue(target, out var t)) t.Callers.Add(site);
            foreach (var (site, data, _) in f.Data)
            {
                if (!DataUses.TryGetValue(data, out var list)) DataUses[data] = list = new();
                if (list.Count == 0 || list[^1] != site) list.Add(site);
            }
        }
        // Tiny functions that only jump to another one with a name.
        foreach (var f in Functions.Values)
            if (f.Instructions <= 3 && f.AutoName == null && f.Calls.Count == 1 && f.Callers.Count > 0 && FunctionAt(f.Calls[0].Target)?.AutoName is { } other)
                f.AutoName = other + "_jump";
    }

    /// <summary>Goes through a function with the constants its registers hold, to find its calls and the data it uses.</summary>
    void Follow(CodeFunction f, FunctionFlow flow)
    {
        var value = new uint?[16];
        var starts = new HashSet<uint>();
        foreach (var i in flow.Code.Values) if (i.Op == Op.B && !flow.TailCalls.Contains(i.Address)) starts.Add(i.Target);
        foreach (var sw in flow.Switches.Values) foreach (var t in sw.Targets) starts.Add(t);
        uint expected = 0, swi = 0;
        int swis = 0;
        void Use(uint site, uint a, bool write)
        {
            f.Hardware |= HardwareAt(a);
            if (Program.SegmentAt(a) != null || a is >= 0x02000000 and < 0x05000000) f.Data.Add((site, a, write));
        }
        foreach (var i in flow.Code.Values)
        {
            if (i.Address != expected || starts.Contains(i.Address)) Array.Clear(value);
            expected = i.Next;
            if (i.Op is Op.Bl or Op.Blx && i.Rm < 0 || flow.TailCalls.Contains(i.Address)) f.Calls.Add((i.Address, i.Target));
            else if (flow.KnownJumps.TryGetValue(i.Address, out uint jump)) f.Calls.Add((i.Address, jump & ~1u));
            else if (i.Op == Op.Blx && value[i.Rm] is { } v0 && Program.SegmentAt(v0 & ~1u) != null) f.Calls.Add((i.Address, v0 & ~1u));
            if (i.Op == Op.Swi)
            {
                swis++;
                swi = i.Imm;
                if (swi is 4 or 5 or 6) f.Hardware |= Hardware.Interrupts;
                if (swi is 9 or 13) f.Hardware |= Hardware.Math;
            }
            if (i.IsLoad || i.IsStore || i.Op is Op.Swp or Op.Swpb)
            {
                uint? lit = i.Literal;
                if (lit == null && i.Rn != 15 && value[i.Rn] is { } b && (i.UseImm || i.Rm < 0 || i.Op is Op.Swp or Op.Swpb))
                    Use(i.Address, i.Mode == AddrMode.Post ? b : i.Minus ? b - i.Imm : b + i.Imm, i.IsStore);
                if (i.Mode != AddrMode.Offset) value[i.Rn] = null;
                if (!i.IsStore)
                {
                    value[i.Rd] = lit is { } l && i.Op == Op.Ldr && i.Cond == Cond.AL && Program.TryRead32(l, out uint w) ? w : null;
                    if (value[i.Rd] is { } c && Program.SegmentAt(c & ~1u) != null) f.Data.Add((i.Address, c, false));
                    if (i.Op == Op.Ldrd && i.Rd < 15) value[i.Rd + 1] = null;
                }
                continue;
            }
            if (i.IsAlu)
            {
                if (i.IsTest) continue;
                uint? r = null;
                if (i.Cond == Cond.AL)
                {
                    uint? n = i.Rn == 15 ? (i.Thumb ? i.Address + 4 & ~3u : i.Address + 8) : i.Rn >= 0 ? value[i.Rn] : null;
                    uint? m = i.UseImm ? i.Imm : !i.ShiftByReg && !i.Rrx && i.Rm != 15 && i.Shift == Shift.LSL && value[i.Rm] is { } x ? x << i.Amount : null;
                    if (m is { } y)
                        r = i.Op switch
                        {
                            Op.Mov => y, Op.Mvn => ~y, Op.Add when n != null => n + y, Op.Sub when n != null => n - y, Op.Orr when n != null => n | y,
                            Op.Bic when n != null => n & ~y, _ => null,
                        };
                }
                value[i.Rd] = r;
                if (r is { } c && i.Op != Op.Mov && Program.SegmentAt(c) != null) f.Data.Add((i.Address, c, false));
                continue;
            }
            if (i.Op is Op.Bl or Op.Blx or Op.Swi || flow.CallsByJump.Contains(i.Address))
            {
                value[0] = value[1] = value[2] = value[3] = value[12] = value[14] = null;
                continue;
            }
            if (i.Op is Op.Ldm or Op.Stm)
            {
                if (value[i.Rn] is { } b) Use(i.Address, b, i.Op == Op.Stm);
                if (i.Op == Op.Ldm) for (int k = 0; k < 16; k++) if ((i.List >> k & 1) != 0) value[k] = null;
                if (i.Writeback) value[i.Rn] = null;
                continue;
            }
            if (i.Rd >= 0 && i.Op != Op.Mcr) value[i.Rd] = null;
            if (i.Ra >= 0) value[i.Ra] = null;
        }
        if (swis == 1 && flow.Code.Count <= 4 && BiosCalls.Find((int)swi) is { } call) f.AutoName = "bios_" + call.Name;
    }

    static Hardware HardwareAt(uint a)
    {
        if (a is >= 0x05000000 and < 0x08000000) return Hardware.Vram;
        if (a is >= 0x04800000 and < 0x04900000) return Hardware.Wireless;
        if (a is 0x027FFFA8 or 0x023FFFA8 or 0x02FFFFA8) return Hardware.Buttons;
        if (a is < 0x04000000 or >= 0x04101000) return Hardware.None;
        uint o = a & 0xFFFFFF;
        return o switch
        {
            0x60 or >= 0x320 and < 0x400 or >= 0x400 and < 0x6A4 => Hardware.Graphics3D, // sound on the ARM7, see below
            < 0x70 or >= 0x1000 and < 0x1070 or >= 0x240 and < 0x24A or 0x304 => Hardware.Screen,
            >= 0xB0 and < 0xF0 => Hardware.Dma,
            >= 0x100 and < 0x110 => Hardware.Timers,
            >= 0x130 and < 0x138 => Hardware.Buttons,
            >= 0x180 and < 0x190 or 0x100000 => Hardware.Link,
            >= 0x1A0 and < 0x1BC or 0x100010 => Hardware.Card,
            >= 0x1C0 and < 0x1C4 => Hardware.Touch,
            >= 0x208 and < 0x218 => Hardware.Interrupts,
            >= 0x280 and < 0x2C0 => Hardware.Math,
            _ => Hardware.None,
        };
    }

    /// <summary>What a function works with, in plain words.</summary>
    public string About(CodeFunction f)
    {
        var parts = new List<string>();
        void Say(Hardware h, string t) { if ((f.Hardware & h) != 0) parts.Add(t); }
        Say(Hardware.Buttons, "buttons");
        Say(Hardware.Touch, "touch & power chip");
        Say(Hardware.Screen, "screen");
        Say(Hardware.Vram, "pictures");
        Say(Hardware.Graphics3D, Program.Arm9 ? "3D" : "sound");
        Say(Hardware.Timers, "timers");
        Say(Hardware.Dma, "copying");
        Say(Hardware.Card, "game card & saving");
        Say(Hardware.Link, "messages");
        Say(Hardware.Math, "math");
        Say(Hardware.Interrupts, "interrupts");
        Say(Hardware.Wireless, "wireless");
        return string.Join(", ", parts);
    }

    void FindTexts()
    {
        foreach (var f in Functions.Values)
            foreach (var (_, d, _) in f.Data)
                if (!Texts.ContainsKey(d) && Program.Owns(d) && KindAt(d) == 0 && Program.TextAt(d) is { } t) Texts[d] = t;
        // Texts that are only found through tables.
        foreach (var (s, m) in _map)
        {
            int i = 0;
            while (i < s.Data.Length)
            {
                if (m[i / 2] != 0 || s.Data[i] < 0x20) { i++; continue; }
                uint at = s.Address + (uint)i;
                if ((i == 0 || s.Data[i - 1] == 0) && Program.TextAt(at, 6) is { } t) { Texts.TryAdd(at, t); i += t.Length + 1; continue; }
                while (i < s.Data.Length && s.Data[i] != 0 && m[i / 2] == 0) i++;
            }
        }
    }
}
