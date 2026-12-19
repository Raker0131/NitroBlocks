using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

/// <summary>A jump through a table ("switch" in C). The instructions from First to Address all belong to the jump.</summary>
public sealed record SwitchInfo(uint Address, uint First, int Reg, uint[] Targets, bool Guarded);

/// <summary>The instructions of one function, found by following it from its start.</summary>
public sealed class FunctionFlow
{
    public uint Start { get; init; }
    public bool Thumb { get; init; }
    public SortedDictionary<uint, Ins> Code { get; } = new();
    public Dictionary<uint, SwitchInfo> Switches { get; } = new();
    /// <summary>Calls and jumps through a register that can only go to one place (the address was loaded just before).</summary>
    public Dictionary<uint, uint> KnownJumps { get; } = new();
    /// <summary>BX or MOV PC used as a call: the instruction before put the way back in LR.</summary>
    public HashSet<uint> CallsByJump { get; } = new();
    /// <summary>Jumps to the start of another function: "return other()".</summary>
    public HashSet<uint> TailCalls { get; } = new();
    public List<uint> Literals { get; } = new();
    /// <summary>Why the code can't be a real function, or null.</summary>
    public string? Broken { get; set; }
    public bool Returns { get; set; }

    const int Limit = 40000;

    public static FunctionFlow Trace(CodeProgram p, uint start, bool thumb, Func<uint, bool> isFunction, int limit = Limit)
    {
        var f = new FunctionFlow { Start = start, Thumb = thumb };
        uint step = thumb ? 2u : 4u;
        var todo = new Stack<uint>();
        todo.Push(start);
        while (todo.Count > 0)
        {
            uint a = todo.Pop();
            while (!f.Code.ContainsKey(a))
            {
                if (f.Code.Count >= limit) { f.Broken ??= "it's too long"; return f; }
                if (!p.TryDecode(a, thumb, out var i)) { f.Broken ??= $"it runs out of the program at {a:X8}"; break; }
                f.Code[a] = i;
                if (i.Op == Op.Unknown || (!thumb && i.Raw == 0)) { f.Broken ??= $"there's no instruction at {a:X8}"; break; }
                if (i.Literal is { } lit) f.Literals.Add(lit);
                bool always = i.Cond == Cond.AL;

                if (f.FindSwitch(p, i) is { } sw)
                {
                    f.Switches[a] = sw;
                    foreach (var t in sw.Targets) todo.Push(t);
                    if (!sw.Guarded) break;
                    a = i.Next;
                    continue;
                }
                if (i.Op == Op.B)
                {
                    if (i.Target != start && (isFunction(i.Target) || i.Target < start)) { f.TailCalls.Add(a); f.Returns = true; }
                    else todo.Push(i.Target);
                    if (always) break;
                }
                else if (i.EndsFlow)
                {
                    bool call = false;
                    if (i.IsReturn) f.Returns = true;
                    else
                    {
                        Ins? before = f.Code.TryGetValue(a - step, out var b) ? b : null;
                        if (before is { Op: Op.Mov, Rd: 14, Rm: 15, UseImm: false }) { call = true; f.CallsByJump.Add(a); }
                        if (i.Op == Op.Bx && before is { Op: Op.Ldr } ld && ld.Rd == i.Rm && ld.Literal is { } at && p.TryRead32(at, out uint to)) f.KnownJumps[a] = to;
                        if (i.Op == Op.Ldr && i.Literal is { } at2 && p.TryRead32(at2, out uint to2)) f.KnownJumps[a] = to2;
                        if (!call) f.Returns = true;
                    }
                    if (always && !call) break;
                }
                else if (i.Op == Op.Blx && i.Rm >= 0 && f.Code.TryGetValue(a - step, out var l) && l.Op == Op.Ldr && l.Rd == i.Rm && l.Literal is { } at3 && p.TryRead32(at3, out uint to3))
                    f.KnownJumps[a] = to3;
                a = i.Next;
            }
        }
        return f;
    }

    /// <summary>Looks for CMP reg, #n shortly before an address.</summary>
    uint? Bound(uint a, uint step, int reg)
    {
        for (uint k = 1; k <= 10; k++)
        {
            if (!Code.TryGetValue(a - k * step, out var i)) return null;
            if (i.Op == Op.Cmp && i.UseImm && (reg < 0 || i.Rn == reg)) return i.Imm;
        }
        return null;
    }

    SwitchInfo? FindSwitch(CodeProgram p, in Ins i)
    {
        uint a = i.Address;
        if (!Thumb)
        {
            bool add = i.Op == Op.Add && i.Rd == 15 && i.Rn == 15 && !i.UseImm && i.Shift == Shift.LSL && i.Amount == 2 && !i.ShiftByReg;
            bool load = i.Op == Op.Ldr && i.Rd == 15 && i.Rn == 15 && !i.UseImm && !i.Minus && i.Shift == Shift.LSL && i.Amount == 2 && i.Mode == AddrMode.Offset;
            if (!add && !load || i.Cond is not (Cond.AL or Cond.LS)) return null;
            if (Bound(a, 4, i.Rm) is not { } n || n > 1023) return null;
            var t = new uint[n + 1];
            for (uint k = 0; k <= n; k++)
            {
                uint at = a + 8 + k * 4;
                if (add)
                {
                    // A table of jumps. An entry can also be a short piece of code itself.
                    if (!p.TryDecode(at, false, out var b) || b.Op == Op.Unknown) return null;
                    t[k] = b.Op == Op.B && b.Cond == Cond.AL && b.Target >= Start ? b.Target : at;
                }
                else if (!p.TryRead32(at, out t[k]) || (t[k] & 3) != 0 || !p.Owns(t[k])) return null;
            }
            return new(a, a, i.Rm, t, i.Cond != Cond.AL);
        }
        // Thumb: add r,x,x / add r,pc / ldrh r,[r,#6] / lsl r,#16 / asr r,#16 / add pc,r, then a table of halfwords.
        if (i.Op != Op.Add || i.Rd != 15 || i.Rm < 0 || i.Rm > 7) return null;
        int r = i.Rm;
        if (!Code.TryGetValue(a - 2, out var asr) || !Code.TryGetValue(a - 4, out var lsl) || !Code.TryGetValue(a - 6, out var ldr) ||
            !Code.TryGetValue(a - 8, out var pc) || !Code.TryGetValue(a - 10, out var dbl)) return null;
        if (asr is not { Op: Op.Mov, Shift: Shift.ASR, Amount: 16 } || lsl is not { Op: Op.Mov, Shift: Shift.LSL, Amount: 16 } || ldr is not { Op: Op.Ldrh, Imm: 6 } ||
            asr.Rd != r || lsl.Rd != r || ldr.Rd != r || ldr.Rn != r || pc.Op != Op.Add || pc.Rd != r || pc.Rm != 15) return null;
        int index = dbl.Op == Op.Add && dbl.Rd == r && dbl.Rn == dbl.Rm ? dbl.Rn : dbl is { Op: Op.Mov, Shift: Shift.LSL, Amount: 1 } && dbl.Rd == r ? dbl.Rm : -1;
        if (index < 0 || (Bound(a - 10, 2, index) ?? Bound(a - 10, 2, -1)) is not { } m || m > 1023) return null;
        var targets = new uint[m + 1];
        for (uint k = 0; k <= m; k++)
        {
            if (!p.TryRead16(a + 2 + k * 2, out ushort off)) return null;
            targets[k] = a + 4 + (uint)(short)off;
            if (targets[k] < Start || targets[k] > a + 0x10000 || !p.Owns(targets[k])) return null;
        }
        return new(a, a - 10, index, targets, false);
    }
}
