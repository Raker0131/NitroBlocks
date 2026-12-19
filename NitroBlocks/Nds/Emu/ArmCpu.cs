using System.Numerics;
using System.Runtime.CompilerServices;

namespace NitroBlocks.Nds.Emu;

/// <summary>What a CPU is wired to.</summary>
public interface IArmBus
{
    byte Read8(uint a);
    ushort Read16(uint a);
    uint Read32(uint a);
    void Write8(uint a, byte v);
    void Write16(uint a, ushort v);
    void Write32(uint a, uint v);
}

/// <summary>Coprocessor 15 (ARM9 only): caches, tightly-coupled memory, wait for interrupt.</summary>
public interface ICp15
{
    uint Read(int crn, int crm, int op1, int op2);
    void Write(int crn, int crm, int op1, int op2, uint value);
}

/// <summary>
/// An ARM CPU: the DS's ARM946E-S (ARMv5TE, <see cref="V5"/> = true) or ARM7TDMI (ARMv4T).
/// An interpreter: correct first, fast enough for DS homebrew and NitroBlocks games.
/// </summary>
public sealed class ArmCpu
{
    public const int ModeUsr = 0x10, ModeFiq = 0x11, ModeIrq = 0x12, ModeSvc = 0x13, ModeAbt = 0x17, ModeUnd = 0x1B, ModeSys = 0x1F;
    const uint FlagN = 1u << 31, FlagZ = 1u << 30, FlagC = 1u << 29, FlagV = 1u << 28, FlagQ = 1u << 27, FlagT = 1u << 5, FlagI = 1u << 7;

    public readonly bool V5;
    public IArmBus Bus;
    public ICp15? Cp15;
    public readonly uint[] R = new uint[16];
    public uint Cpsr = ModeSys | 0xC0;
    // Banked registers: index 0 usr/sys, 1 fiq, 2 irq, 3 svc, 4 abt, 5 und.
    readonly uint[] _r13 = new uint[6], _r14 = new uint[6], _spsr = new uint[6];
    readonly uint[] _fiqR = new uint[5], _usrR = new uint[5];

    /// <summary>Address of the instruction being executed (R[15] reads as this + 8 / + 4).</summary>
    public uint Pc;
    bool _branched;
    public long Cycles;
    public bool Halted;
    /// <summary>Set by the machine: an interrupt is waiting (IME, IE and IF all agree).</summary>
    public bool IrqLine;
    public uint VectorBase;
    /// <summary>BIOS calls handled in C#. Returns false if the number isn't known.</summary>
    public Func<ArmCpu, int, bool>? Swi;
    public string Name;
    public long Instructions;
    /// <summary>Set while a debugger is looking at this game.</summary>
    public Debugger? Debug;
    /// <summary>In the middle of an instruction (so memory is being used by the program, not by the hardware).</summary>
    public bool Busy { get; private set; }

    public ArmCpu(bool v5, IArmBus bus, string name)
    {
        V5 = v5;
        Bus = bus;
        Name = name;
    }

    public bool Thumb => (Cpsr & FlagT) != 0;
    public int Mode => (int)(Cpsr & 0x1F);

    static int Bank(int mode) => mode switch { ModeFiq => 1, ModeIrq => 2, ModeSvc => 3, ModeAbt => 4, ModeUnd => 5, _ => 0 };

    /// <summary>Switches register banks for a new mode (CPSR mode bits are changed by the caller after).</summary>
    public void SetMode(int newMode)
    {
        int oldMode = Mode;
        if (oldMode == newMode) return;
        int ob = Bank(oldMode), nb = Bank(newMode);
        _r13[ob] = R[13]; _r14[ob] = R[14];
        if (ob != nb)
        {
            if (ob == 1) { for (int i = 0; i < 5; i++) { _fiqR[i] = R[8 + i]; R[8 + i] = _usrR[i]; } }
            if (nb == 1) { for (int i = 0; i < 5; i++) { _usrR[i] = R[8 + i]; R[8 + i] = _fiqR[i]; } }
        }
        R[13] = _r13[nb]; R[14] = _r14[nb];
        Cpsr = (Cpsr & ~0x1Fu) | (uint)newMode;
    }

    public void SetCpsr(uint value)
    {
        SetMode((int)(value & 0x1F));
        Cpsr = value;
    }

    public uint Spsr
    {
        get { int b = Bank(Mode); return b == 0 ? Cpsr : _spsr[b]; }
        set { int b = Bank(Mode); if (b != 0) _spsr[b] = value; }
    }

    public void SetBankedSp(int mode, uint sp)
    {
        int b = Bank(mode);
        if (b == Bank(Mode)) R[13] = sp; else _r13[b] = sp;
    }

    /// <summary>Starts executing at an address (bit 0 set = Thumb).</summary>
    public void Jump(uint addr)
    {
        if ((addr & 1) != 0) { Cpsr |= FlagT; Pc = addr & ~1u; }
        else { Cpsr &= ~FlagT; Pc = addr & ~3u; }
        _branched = true;
    }

    /// <summary>Makes the current instruction run again next time (used by BIOS calls that wait).</summary>
    public void RepeatInstruction() => _branched = true;

    void SetPc(uint v)
    {
        Pc = Thumb ? v & ~1u : v & ~3u;
        _branched = true;
    }

    /// <summary>Writes the PC from a load: ARMv5 switches to Thumb when bit 0 is set.</summary>
    void LoadPc(uint v)
    {
        if (V5) Jump(v); else SetPc(v);
    }

    // ------------------------------------------------------------------ flags

    bool N => (Cpsr & FlagN) != 0;
    bool Z => (Cpsr & FlagZ) != 0;
    bool C => (Cpsr & FlagC) != 0;
    bool V => (Cpsr & FlagV) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void SetNZ(uint r) => Cpsr = (Cpsr & ~(FlagN | FlagZ)) | (r & FlagN) | (r == 0 ? FlagZ : 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void SetC(bool c) => Cpsr = c ? Cpsr | FlagC : Cpsr & ~FlagC;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void SetV(bool v) => Cpsr = v ? Cpsr | FlagV : Cpsr & ~FlagV;

    uint AddFlags(uint a, uint b, uint carry)
    {
        ulong r = (ulong)a + b + carry;
        uint res = (uint)r;
        SetNZ(res);
        SetC(r > 0xFFFFFFFF);
        SetV(((~(a ^ b) & (a ^ res)) & 0x80000000) != 0);
        return res;
    }

    uint SubFlags(uint a, uint b, uint carry) // a - b - (1 - carry)
    {
        ulong r = (ulong)a + (~b) + carry;
        uint res = (uint)r;
        SetNZ(res);
        SetC(r > 0xFFFFFFFF);
        SetV((((a ^ b) & (a ^ res)) & 0x80000000) != 0);
        return res;
    }

    bool CondOk(uint c) => c switch
    {
        0 => Z, 1 => !Z, 2 => C, 3 => !C, 4 => N, 5 => !N, 6 => V, 7 => !V,
        8 => C && !Z, 9 => !C || Z, 10 => N == V, 11 => N != V, 12 => !Z && N == V, 13 => Z || N != V,
        _ => true,
    };

    // ------------------------------------------------------------------ exceptions

    public void Exception(int mode, uint vector)
    {
        uint oldCpsr = Cpsr;
        uint ret = Pc + (Thumb ? 2u : 4u);
        SetMode(mode);
        Spsr = oldCpsr;
        R[14] = ret;
        Cpsr = (Cpsr & ~FlagT) | FlagI;
        if (mode == ModeFiq) Cpsr |= 0x40;
        Pc = VectorBase + vector;
        _branched = true;
    }

    void Irq()
    {
        // Return address must be (next instruction) + 4, so SUBS PC, LR, #4 resumes it.
        uint oldCpsr = Cpsr;
        uint ret = Pc + 4;
        SetMode(ModeIrq);
        Spsr = oldCpsr;
        R[14] = ret;
        Cpsr = (Cpsr & ~FlagT) | FlagI;
        Pc = VectorBase + 0x18;
        Cycles += 3;
    }

    // ------------------------------------------------------------------ running

    /// <summary>Runs until <see cref="Cycles"/> reaches <paramref name="until"/>, the CPU halts, or it's stopped.</summary>
    public void Run(long until)
    {
        if (Debug is { Active: true } d) { RunWatched(until, d); return; }
        while (Cycles < until)
        {
            if (Halted) { Cycles = until; return; }
            if (IrqLine && (Cpsr & FlagI) == 0) Irq();
            Step();
        }
    }

    void RunWatched(long until, Debugger d)
    {
        while (Cycles < until)
        {
            if (Halted) { Cycles = until; return; }
            if (IrqLine && (Cpsr & FlagI) == 0) { d.Interrupt(this); Irq(); }
            d.Before(this);
            uint pc = Pc;
            bool thumb = Thumb;
            Busy = true;
            Step();
            Busy = false;
            d.After(this, pc, thumb);
        }
    }

    public void Step()
    {
        _branched = false;
        Instructions++;
        if (Thumb)
        {
            uint pc = Pc;
            ushort op = Bus.Read16(pc);
            R[15] = pc + 4;
            ExecThumb(op);
            if (!_branched) Pc = pc + 2;
        }
        else
        {
            uint pc = Pc;
            uint op = Bus.Read32(pc);
            R[15] = pc + 8;
            uint cond = op >> 28;
            if (cond == 0xE) ExecArm(op);
            else if (cond == 0xF) ExecUncond(op);
            else if (CondOk(cond)) ExecArm(op);
            else Cycles++;
            if (!_branched) Pc = pc + 4;
        }
    }

    // ------------------------------------------------------------------ ARM

    uint ShiftImm(uint op, out bool carry)
    {
        uint rm = R[op & 15];
        int amt = (int)((op >> 7) & 31);
        carry = C;
        switch ((op >> 5) & 3)
        {
            case 0:
                if (amt == 0) return rm;
                carry = ((rm >> (32 - amt)) & 1) != 0;
                return rm << amt;
            case 1:
                if (amt == 0) { carry = (rm >> 31) != 0; return 0; }
                carry = ((rm >> (amt - 1)) & 1) != 0;
                return rm >> amt;
            case 2:
                if (amt == 0) { carry = (rm >> 31) != 0; return (uint)((int)rm >> 31); }
                carry = ((rm >> (amt - 1)) & 1) != 0;
                return (uint)((int)rm >> amt);
            default:
                if (amt == 0) { carry = (rm & 1) != 0; return (rm >> 1) | (C ? 0x80000000 : 0); } // RRX
                carry = ((rm >> (amt - 1)) & 1) != 0;
                return BitOperations.RotateRight(rm, amt);
        }
    }

    uint ShiftReg(uint op, out bool carry)
    {
        // Registers read 4 further ahead when the shift amount comes from a register.
        uint rm = (op & 15) == 15 ? R[15] + 4 : R[op & 15];
        int amt = (int)(R[(op >> 8) & 15] & 0xFF);
        carry = C;
        Cycles++;
        if (amt == 0) return rm;
        switch ((op >> 5) & 3)
        {
            case 0:
                if (amt < 32) { carry = ((rm >> (32 - amt)) & 1) != 0; return rm << amt; }
                carry = amt == 32 && (rm & 1) != 0;
                return 0;
            case 1:
                if (amt < 32) { carry = ((rm >> (amt - 1)) & 1) != 0; return rm >> amt; }
                carry = amt == 32 && (rm >> 31) != 0;
                return 0;
            case 2:
                if (amt < 32) { carry = ((rm >> (amt - 1)) & 1) != 0; return (uint)((int)rm >> amt); }
                carry = (rm >> 31) != 0;
                return (uint)((int)rm >> 31);
            default:
                amt &= 31;
                if (amt == 0) { carry = (rm >> 31) != 0; return rm; }
                carry = ((rm >> (amt - 1)) & 1) != 0;
                return BitOperations.RotateRight(rm, amt);
        }
    }

    void ExecUncond(uint op)
    {
        if (!V5) { Cycles++; return; }
        if ((op & 0x0E000000) == 0x0A000000)
        {
            // BLX label
            int off = ((int)(op << 8) >> 6) | (int)((op >> 23) & 2);
            R[14] = Pc + 4;
            Cpsr |= FlagT;
            Pc = (uint)(R[15] + off);
            _branched = true;
            Cycles += 3;
            return;
        }
        Cycles++; // PLD and friends
    }

    void ExecArm(uint op)
    {
        switch ((op >> 25) & 7)
        {
            case 0:
                if ((op & 0x0FFFFFD0) == 0x012FFF10)
                {
                    // BX / BLX register
                    uint target = R[op & 15];
                    if ((op & 0x20) != 0) { if (!V5) { Undefined(); return; } R[14] = Pc + 4; }
                    Jump(target);
                    Cycles += 3;
                    return;
                }
                if ((op & 0x0FC000F0) == 0x00000090) { Multiply(op); return; }
                if ((op & 0x0F8000F0) == 0x00800090) { MultiplyLong(op); return; }
                if ((op & 0x0FB00FF0) == 0x01000090) { Swap(op); return; }
                if ((op & 0x0E000090) == 0x00000090) { HalfTransfer(op); return; }
                if ((op & 0x0F900000) == 0x01000000)
                {
                    // Miscellaneous instructions live in the TST/TEQ/CMP/CMN-without-S space.
                    if ((op & 0x0FBF0FFF) == 0x010F0000) { R[(op >> 12) & 15] = (op & (1 << 22)) != 0 ? Spsr : Cpsr; Cycles++; return; }
                    if ((op & 0x0FB0FFF0) == 0x0120F000) { Msr(op, R[op & 15]); return; }
                    if ((op & 0x0FFF0FF0) == 0x016F0F10) { R[(op >> 12) & 15] = (uint)BitOperations.LeadingZeroCount(R[op & 15]); Cycles++; return; }
                    if ((op & 0x0F900FF0) == 0x01000050) { Saturating(op); return; }
                    if ((op & 0x0F900090) == 0x01000080) { HalfMultiply(op); return; }
                    if ((op & 0x0FF000F0) == 0x01200070) { Exception(ModeAbt, 0x0C); return; } // BKPT
                    Undefined();
                    return;
                }
                DataProcessing(op, (op & 0x10) != 0 ? ShiftReg(op, out var c1) : ShiftImm(op, out c1), c1);
                return;
            case 1:
                if ((op & 0x0FB00000) == 0x03200000)
                {
                    int rot = (int)((op >> 8) & 15) * 2;
                    Msr(op, BitOperations.RotateRight(op & 0xFF, rot));
                    return;
                }
                if ((op & 0x0F900000) == 0x03000000) { Undefined(); return; }
                {
                    int rot = (int)((op >> 8) & 15) * 2;
                    uint imm = BitOperations.RotateRight(op & 0xFF, rot);
                    bool carry = rot == 0 ? C : (imm >> 31) != 0;
                    DataProcessing(op, imm, carry);
                }
                return;
            case 2:
            case 3:
                if ((op & 0x02000010) == 0x02000010) { Undefined(); return; }
                SingleTransfer(op);
                return;
            case 4:
                BlockTransfer(op);
                return;
            case 5:
            {
                int off = (int)(op << 8) >> 6;
                if ((op & (1 << 24)) != 0) R[14] = Pc + 4;
                Pc = (uint)(R[15] + off);
                _branched = true;
                Cycles += 3;
                return;
            }
            case 6:
                Cycles++; // coprocessor load/store: nothing on the DS
                return;
            default:
                if ((op & (1 << 24)) != 0)
                {
                    int n = (int)((op >> 16) & 0xFF);
                    if (Swi != null && Swi(this, n)) { Cycles += 3; return; }
                    Exception(ModeSvc, 0x08);
                    return;
                }
                if ((op & 0x10) != 0) { Coprocessor(op); return; }
                Cycles++;
                return;
        }
    }

    void Undefined()
    {
        Exception(ModeUnd, 0x04);
    }

    void Msr(uint op, uint value)
    {
        bool spsr = (op & (1 << 22)) != 0;
        uint mask = 0;
        if ((op & (1 << 16)) != 0) mask |= 0x000000FF;
        if ((op & (1 << 17)) != 0) mask |= 0x0000FF00;
        if ((op & (1 << 18)) != 0) mask |= 0x00FF0000;
        if ((op & (1 << 19)) != 0) mask |= 0xFF000000;
        if (spsr) { Spsr = (Spsr & ~mask) | (value & mask); }
        else
        {
            if (Mode == ModeUsr) mask &= 0xFF000000;
            uint nv = (Cpsr & ~mask) | (value & mask);
            nv = (nv & ~FlagT) | (Cpsr & FlagT); // MSR can't change the Thumb bit
            SetCpsr(nv);
        }
        Cycles++;
    }

    void DataProcessing(uint op, uint op2, bool shiftCarry)
    {
        int rnI = (int)((op >> 16) & 15), rd = (int)((op >> 12) & 15);
        uint rn = R[rnI];
        if (rnI == 15 && (op & 0x02000010) == 0x10) rn += 4; // register-shifted: PC reads +12
        bool s = (op & (1 << 20)) != 0;
        uint res;
        int opc = (int)((op >> 21) & 15);
        switch (opc)
        {
            case 0: res = rn & op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
            case 1: res = rn ^ op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
            case 2: res = s ? SubFlags(rn, op2, 1) : rn - op2; break;
            case 3: res = s ? SubFlags(op2, rn, 1) : op2 - rn; break;
            case 4: res = s ? AddFlags(rn, op2, 0) : rn + op2; break;
            case 5: res = s ? AddFlags(rn, op2, C ? 1u : 0) : rn + op2 + (C ? 1u : 0); break;
            case 6: res = s ? SubFlags(rn, op2, C ? 1u : 0) : rn - op2 - (C ? 0u : 1); break;
            case 7: res = s ? SubFlags(op2, rn, C ? 1u : 0) : op2 - rn - (C ? 0u : 1); break;
            case 8: SetNZ(rn & op2); SetC(shiftCarry); Cycles++; return;
            case 9: SetNZ(rn ^ op2); SetC(shiftCarry); Cycles++; return;
            case 10: SubFlags(rn, op2, 1); Cycles++; return;
            case 11: AddFlags(rn, op2, 0); Cycles++; return;
            case 12: res = rn | op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
            case 13: res = op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
            case 14: res = rn & ~op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
            default: res = ~op2; if (s) { SetNZ(res); SetC(shiftCarry); } break;
        }
        Cycles++;
        if (rd == 15)
        {
            if (s)
            {
                // Return from exception: restore CPSR from SPSR.
                SetCpsr(Spsr);
                Jump(Thumb ? res | 1 : res & ~1u);
            }
            else SetPc(res);
            Cycles += 2;
        }
        else R[rd] = res;
    }

    void Multiply(uint op)
    {
        int rd = (int)((op >> 16) & 15), rn = (int)((op >> 12) & 15), rs = (int)((op >> 8) & 15), rm = (int)(op & 15);
        uint res = R[rm] * R[rs];
        if ((op & (1 << 21)) != 0) res += R[rn];
        R[rd] = res;
        if ((op & (1 << 20)) != 0) { SetNZ(res); if (!V5) SetC(false); }
        Cycles += 2;
    }

    void MultiplyLong(uint op)
    {
        int hi = (int)((op >> 16) & 15), lo = (int)((op >> 12) & 15), rs = (int)((op >> 8) & 15), rm = (int)(op & 15);
        bool signed = (op & (1 << 22)) != 0, acc = (op & (1 << 21)) != 0;
        ulong res = signed ? (ulong)((long)(int)R[rm] * (int)R[rs]) : (ulong)R[rm] * R[rs];
        if (acc) res += ((ulong)R[hi] << 32) | R[lo];
        R[lo] = (uint)res;
        R[hi] = (uint)(res >> 32);
        if ((op & (1 << 20)) != 0)
        {
            Cpsr = (Cpsr & ~(FlagN | FlagZ)) | ((res >> 63) != 0 ? FlagN : 0) | (res == 0 ? FlagZ : 0);
        }
        Cycles += 3;
    }

    static int Sat(long v, ref bool q)
    {
        if (v > int.MaxValue) { q = true; return int.MaxValue; }
        if (v < int.MinValue) { q = true; return int.MinValue; }
        return (int)v;
    }

    void Saturating(uint op)
    {
        if (!V5) { Undefined(); return; }
        int rn = (int)R[(op >> 16) & 15], rm = (int)R[op & 15];
        bool q = false;
        int res;
        switch ((op >> 21) & 3)
        {
            case 0: res = Sat((long)rm + rn, ref q); break;
            case 1: res = Sat((long)rm - rn, ref q); break;
            case 2: res = Sat((long)rm + Sat(2L * rn, ref q), ref q); break;
            default: res = Sat((long)rm - Sat(2L * rn, ref q), ref q); break;
        }
        R[(op >> 12) & 15] = (uint)res;
        if (q) Cpsr |= FlagQ;
        Cycles++;
    }

    void HalfMultiply(uint op)
    {
        if (!V5) { Undefined(); return; }
        int rd = (int)((op >> 16) & 15), rn = (int)((op >> 12) & 15), rs = (int)((op >> 8) & 15), rm = (int)(op & 15);
        bool x = (op & 0x20) != 0, y = (op & 0x40) != 0;
        int a = x ? (short)(R[rm] >> 16) : (short)R[rm];
        int b = y ? (short)(R[rs] >> 16) : (short)R[rs];
        switch ((op >> 21) & 3)
        {
            case 0: // SMLAxy
            {
                long r = (long)(a * b) + (int)R[rn];
                if (r > int.MaxValue || r < int.MinValue) Cpsr |= FlagQ;
                R[rd] = (uint)r;
                break;
            }
            case 1: // SMLAWy / SMULWy
            {
                long m = ((long)(int)R[rm] * b) >> 16;
                if (x) R[rd] = (uint)m; // SMULWy
                else
                {
                    long r = m + (int)R[rn];
                    if (r > int.MaxValue || r < int.MinValue) Cpsr |= FlagQ;
                    R[rd] = (uint)r;
                }
                break;
            }
            case 2: // SMLALxy
            {
                long acc = (long)(((ulong)R[rd] << 32) | R[rn]);
                acc += (long)a * b;
                R[rn] = (uint)acc; R[rd] = (uint)(acc >> 32);
                break;
            }
            default: R[rd] = (uint)(a * b); break; // SMULxy
        }
        Cycles += 2;
    }

    void Swap(uint op)
    {
        uint addr = R[(op >> 16) & 15];
        int rd = (int)((op >> 12) & 15);
        uint src = R[op & 15];
        if ((op & (1 << 22)) != 0)
        {
            uint t = Bus.Read8(addr);
            Bus.Write8(addr, (byte)src);
            R[rd] = t;
        }
        else
        {
            uint t = BitOperations.RotateRight(Bus.Read32(addr & ~3u), (int)(addr & 3) * 8);
            Bus.Write32(addr & ~3u, src);
            R[rd] = t;
        }
        Cycles += 4;
    }

    void SingleTransfer(uint op)
    {
        int rnI = (int)((op >> 16) & 15), rd = (int)((op >> 12) & 15);
        uint offset = (op & (1 << 25)) != 0 ? ShiftImm(op, out _) : op & 0xFFF;
        bool pre = (op & (1 << 24)) != 0, up = (op & (1 << 23)) != 0, b = (op & (1 << 22)) != 0;
        bool wb = (op & (1 << 21)) != 0, load = (op & (1 << 20)) != 0;
        uint baseAddr = R[rnI];
        uint moved = up ? baseAddr + offset : baseAddr - offset;
        uint addr = pre ? moved : baseAddr;
        if (load)
        {
            uint v = b ? Bus.Read8(addr) : BitOperations.RotateRight(Bus.Read32(addr & ~3u), (int)(addr & 3) * 8);
            if ((!pre || wb) && rnI != rd) R[rnI] = moved;
            if (rd == 15) { LoadPc(v); Cycles += 4; }
            else R[rd] = v;
            Cycles += 3;
        }
        else
        {
            uint v = rd == 15 ? R[15] + 4 : R[rd];
            if (b) Bus.Write8(addr, (byte)v); else Bus.Write32(addr & ~3u, v);
            if (!pre || wb) R[rnI] = moved;
            Cycles += 2;
        }
    }

    void HalfTransfer(uint op)
    {
        int rnI = (int)((op >> 16) & 15), rd = (int)((op >> 12) & 15);
        uint offset = (op & (1 << 22)) != 0 ? ((op >> 4) & 0xF0) | (op & 15) : R[op & 15];
        bool pre = (op & (1 << 24)) != 0, up = (op & (1 << 23)) != 0, wb = (op & (1 << 21)) != 0, load = (op & (1 << 20)) != 0;
        uint baseAddr = R[rnI];
        uint moved = up ? baseAddr + offset : baseAddr - offset;
        uint addr = pre ? moved : baseAddr;
        int sh = (int)((op >> 5) & 3);
        bool writeBack = !pre || wb;
        if (load)
        {
            uint v;
            switch (sh)
            {
                case 1: v = Bus.Read16(addr & ~1u); if (!V5 && (addr & 1) != 0) v = BitOperations.RotateRight(v, 8); break;
                case 2: v = (uint)(sbyte)Bus.Read8(addr); break;
                default:
                    v = (addr & 1) != 0 && !V5 ? (uint)(sbyte)Bus.Read8(addr) : (uint)(short)Bus.Read16(addr & ~1u);
                    break;
            }
            if (writeBack && rnI != rd) R[rnI] = moved;
            if (rd == 15) LoadPc(v); else R[rd] = v;
            Cycles += 3;
        }
        else
        {
            switch (sh)
            {
                case 1:
                    Bus.Write16(addr & ~1u, (ushort)(rd == 15 ? R[15] + 4 : R[rd]));
                    if (writeBack) R[rnI] = moved;
                    break;
                case 2: // LDRD
                    if (!V5) { Undefined(); return; }
                    if (writeBack) R[rnI] = moved;
                    R[rd] = Bus.Read32(addr & ~3u);
                    R[rd + 1] = Bus.Read32((addr + 4) & ~3u);
                    break;
                default: // STRD
                    if (!V5) { Undefined(); return; }
                    Bus.Write32(addr & ~3u, R[rd]);
                    Bus.Write32((addr + 4) & ~3u, R[rd + 1]);
                    if (writeBack) R[rnI] = moved;
                    break;
            }
            Cycles += 2;
        }
    }

    void BlockTransfer(uint op)
    {
        int rnI = (int)((op >> 16) & 15);
        uint list = op & 0xFFFF;
        bool pre = (op & (1 << 24)) != 0, up = (op & (1 << 23)) != 0, s = (op & (1 << 22)) != 0;
        bool wb = (op & (1 << 21)) != 0, load = (op & (1 << 20)) != 0;
        int count = BitOperations.PopCount(list);
        uint baseAddr = R[rnI];
        if (count == 0) { Cycles++; return; }
        uint start = up ? baseAddr : baseAddr - (uint)(count * 4);
        if (pre == up) start += 4;
        uint end = up ? baseAddr + (uint)(count * 4) : baseAddr - (uint)(count * 4);

        bool userBank = s && !(load && (list & 0x8000) != 0);
        int savedMode = Mode;
        if (userBank) SetMode(ModeUsr);
        uint addr = start;
        if (load)
        {
            if (wb) R[rnI] = end;
            for (int i = 0; i < 16; i++)
            {
                if ((list & (1u << i)) == 0) continue;
                uint v = Bus.Read32(addr & ~3u);
                addr += 4;
                if (i == 15)
                {
                    if (s) { SetCpsr(Spsr); Jump(Thumb ? v | 1 : v & ~1u); }
                    else LoadPc(v);
                }
                else R[i] = v;
            }
            // ARMv5 keeps the written-back base when the base is the only/last register loaded; otherwise the loaded value wins.
        }
        else
        {
            bool first = true;
            for (int i = 0; i < 16; i++)
            {
                if ((list & (1u << i)) == 0) continue;
                uint v = i == 15 ? R[15] + 4 : R[i];
                if (i == rnI && !first && wb && !V5) v = end;
                Bus.Write32(addr & ~3u, v);
                addr += 4;
                first = false;
            }
            if (wb) R[rnI] = end;
        }
        if (userBank) SetMode(savedMode);
        Cycles += count + 1;
    }

    void Coprocessor(uint op)
    {
        int cp = (int)((op >> 8) & 15);
        int rd = (int)((op >> 12) & 15);
        if (cp != 15 || Cp15 == null) { if (cp == 14 && (op & (1 << 20)) != 0) R[rd] = 0; Cycles++; return; }
        int crn = (int)((op >> 16) & 15), crm = (int)(op & 15), op1 = (int)((op >> 21) & 7), op2 = (int)((op >> 5) & 7);
        if ((op & (1 << 20)) != 0)
        {
            uint v = Cp15.Read(crn, crm, op1, op2);
            if (rd == 15) Cpsr = (Cpsr & 0x0FFFFFFF) | (v & 0xF0000000); else R[rd] = v;
        }
        else Cp15.Write(crn, crm, op1, op2, R[rd]);
        Cycles++;
    }

    // ------------------------------------------------------------------ Thumb

    void ExecThumb(ushort op)
    {
        switch (op >> 11)
        {
            case 0: case 1: case 2:
            {
                // shift by immediate
                int rd = op & 7;
                uint rs = R[(op >> 3) & 7];
                int amt = (op >> 6) & 31;
                bool c = C;
                uint res;
                switch (op >> 11)
                {
                    case 0:
                        if (amt == 0) res = rs;
                        else { c = ((rs >> (32 - amt)) & 1) != 0; res = rs << amt; }
                        break;
                    case 1:
                        if (amt == 0) { c = (rs >> 31) != 0; res = 0; }
                        else { c = ((rs >> (amt - 1)) & 1) != 0; res = rs >> amt; }
                        break;
                    default:
                        if (amt == 0) { c = (rs >> 31) != 0; res = (uint)((int)rs >> 31); }
                        else { c = ((rs >> (amt - 1)) & 1) != 0; res = (uint)((int)rs >> amt); }
                        break;
                }
                R[rd] = res; SetNZ(res); SetC(c);
                Cycles++;
                return;
            }
            case 3:
            {
                int rd = op & 7;
                uint rs = R[(op >> 3) & 7];
                uint v = (op & (1 << 10)) != 0 ? (uint)((op >> 6) & 7) : R[(op >> 6) & 7];
                R[rd] = (op & (1 << 9)) != 0 ? SubFlags(rs, v, 1) : AddFlags(rs, v, 0);
                Cycles++;
                return;
            }
            case 4: { int rd = (op >> 8) & 7; uint v = (uint)(op & 0xFF); R[rd] = v; SetNZ(v); Cycles++; return; }
            case 5: { SubFlags(R[(op >> 8) & 7], (uint)(op & 0xFF), 1); Cycles++; return; }
            case 6: { int rd = (op >> 8) & 7; R[rd] = AddFlags(R[rd], (uint)(op & 0xFF), 0); Cycles++; return; }
            case 7: { int rd = (op >> 8) & 7; R[rd] = SubFlags(R[rd], (uint)(op & 0xFF), 1); Cycles++; return; }
            case 8:
                if ((op & 0x400) == 0) ThumbAlu(op); else ThumbHiReg(op);
                return;
            case 9:
            {
                uint addr = ((R[15]) & ~2u) + (uint)((op & 0xFF) << 2);
                R[(op >> 8) & 7] = Bus.Read32(addr);
                Cycles += 3;
                return;
            }
            case 10: case 11:
            {
                int rd = op & 7;
                uint addr = R[(op >> 3) & 7] + R[(op >> 6) & 7];
                switch ((op >> 9) & 7)
                {
                    case 0: Bus.Write32(addr & ~3u, R[rd]); break;
                    case 1: Bus.Write16(addr & ~1u, (ushort)R[rd]); break;
                    case 2: Bus.Write8(addr, (byte)R[rd]); break;
                    case 3: R[rd] = (uint)(sbyte)Bus.Read8(addr); break;
                    case 4: R[rd] = BitOperations.RotateRight(Bus.Read32(addr & ~3u), (int)(addr & 3) * 8); break;
                    case 5: R[rd] = (!V5 && (addr & 1) != 0) ? BitOperations.RotateRight(Bus.Read16(addr & ~1u), 8) : Bus.Read16(addr & ~1u); break;
                    case 6: R[rd] = Bus.Read8(addr); break;
                    default: R[rd] = (addr & 1) != 0 && !V5 ? (uint)(sbyte)Bus.Read8(addr) : (uint)(short)Bus.Read16(addr & ~1u); break;
                }
                Cycles += 2;
                return;
            }
            case 12: { uint a = R[(op >> 3) & 7] + (uint)(((op >> 6) & 31) << 2); Bus.Write32(a & ~3u, R[op & 7]); Cycles += 2; return; }
            case 13: { uint a = R[(op >> 3) & 7] + (uint)(((op >> 6) & 31) << 2); R[op & 7] = BitOperations.RotateRight(Bus.Read32(a & ~3u), (int)(a & 3) * 8); Cycles += 3; return; }
            case 14: { uint a = R[(op >> 3) & 7] + (uint)((op >> 6) & 31); Bus.Write8(a, (byte)R[op & 7]); Cycles += 2; return; }
            case 15: { uint a = R[(op >> 3) & 7] + (uint)((op >> 6) & 31); R[op & 7] = Bus.Read8(a); Cycles += 3; return; }
            case 16: { uint a = R[(op >> 3) & 7] + (uint)(((op >> 6) & 31) << 1); Bus.Write16(a & ~1u, (ushort)R[op & 7]); Cycles += 2; return; }
            case 17: { uint a = R[(op >> 3) & 7] + (uint)(((op >> 6) & 31) << 1); R[op & 7] = Bus.Read16(a & ~1u); Cycles += 3; return; }
            case 18: { uint a = R[13] + (uint)((op & 0xFF) << 2); Bus.Write32(a & ~3u, R[(op >> 8) & 7]); Cycles += 2; return; }
            case 19: { uint a = R[13] + (uint)((op & 0xFF) << 2); R[(op >> 8) & 7] = BitOperations.RotateRight(Bus.Read32(a & ~3u), (int)(a & 3) * 8); Cycles += 3; return; }
            case 20: R[(op >> 8) & 7] = (R[15] & ~2u) + (uint)((op & 0xFF) << 2); Cycles++; return;
            case 21: R[(op >> 8) & 7] = R[13] + (uint)((op & 0xFF) << 2); Cycles++; return;
            case 22: case 23:
                if ((op & 0x0F00) == 0x0000)
                {
                    uint imm = (uint)((op & 0x7F) << 2);
                    R[13] = (op & 0x80) != 0 ? R[13] - imm : R[13] + imm;
                    Cycles++;
                    return;
                }
                if ((op & 0x0600) == 0x0400) { PushPop(op); return; }
                if ((op & 0xFF00) == 0xBE00) { Exception(ModeAbt, 0x0C); return; } // BKPT
                Undefined();
                return;
            case 24: case 25:
            {
                int rb = (op >> 8) & 7;
                uint list = (uint)(op & 0xFF);
                uint addr = R[rb];
                bool load = (op & 0x800) != 0;
                if (list == 0) { Cycles++; return; }
                int n = BitOperations.PopCount(list);
                if (load)
                {
                    for (int i = 0; i < 8; i++)
                        if ((list & (1u << i)) != 0) { R[i] = Bus.Read32(addr & ~3u); addr += 4; }
                    if ((list & (1u << rb)) == 0) R[rb] = addr;
                }
                else
                {
                    uint end = addr + (uint)(n * 4);
                    bool first = true;
                    for (int i = 0; i < 8; i++)
                        if ((list & (1u << i)) != 0)
                        {
                            uint v = i == rb && !first && !V5 ? end : R[i];
                            Bus.Write32(addr & ~3u, v); addr += 4; first = false;
                        }
                    R[rb] = addr;
                }
                Cycles += n + 1;
                return;
            }
            case 26: case 27:
            {
                int cond = (op >> 8) & 15;
                if (cond == 15)
                {
                    if (Swi != null && Swi(this, op & 0xFF)) { Cycles += 3; return; }
                    Exception(ModeSvc, 0x08);
                    return;
                }
                if (cond == 14) { Undefined(); return; }
                if (CondOk((uint)cond))
                {
                    Pc = (uint)(R[15] + ((sbyte)(op & 0xFF) << 1));
                    _branched = true;
                    Cycles += 3;
                }
                else Cycles++;
                return;
            }
            case 28:
            {
                int off = (op & 0x7FF) << 21 >> 20;
                Pc = (uint)(R[15] + off);
                _branched = true;
                Cycles += 3;
                return;
            }
            case 29:
            {
                // BLX suffix (to ARM)
                if (!V5) { Undefined(); return; }
                uint target = (R[14] + (uint)((op & 0x7FF) << 1)) & ~3u;
                R[14] = (Pc + 2) | 1;
                Cpsr &= ~FlagT;
                Pc = target;
                _branched = true;
                Cycles += 3;
                return;
            }
            case 30:
                R[14] = (uint)(R[15] + ((op & 0x7FF) << 21 >> 9));
                Cycles++;
                return;
            default:
            {
                uint target = R[14] + (uint)((op & 0x7FF) << 1);
                R[14] = (Pc + 2) | 1;
                Pc = target & ~1u;
                _branched = true;
                Cycles += 3;
                return;
            }
        }
    }

    void ThumbAlu(ushort op)
    {
        int rd = op & 7;
        uint a = R[rd], b = R[(op >> 3) & 7];
        bool c;
        Cycles++;
        switch ((op >> 6) & 15)
        {
            case 0: R[rd] = a & b; SetNZ(R[rd]); break;
            case 1: R[rd] = a ^ b; SetNZ(R[rd]); break;
            case 2: { int n = (int)(b & 0xFF); c = C; uint r = a; if (n > 0) { if (n < 32) { c = ((a >> (32 - n)) & 1) != 0; r = a << n; } else { c = n == 32 && (a & 1) != 0; r = 0; } } R[rd] = r; SetNZ(r); SetC(c); break; }
            case 3: { int n = (int)(b & 0xFF); c = C; uint r = a; if (n > 0) { if (n < 32) { c = ((a >> (n - 1)) & 1) != 0; r = a >> n; } else { c = n == 32 && (a >> 31) != 0; r = 0; } } R[rd] = r; SetNZ(r); SetC(c); break; }
            case 4: { int n = (int)(b & 0xFF); c = C; uint r = a; if (n > 0) { if (n < 32) { c = ((a >> (n - 1)) & 1) != 0; r = (uint)((int)a >> n); } else { c = (a >> 31) != 0; r = (uint)((int)a >> 31); } } R[rd] = r; SetNZ(r); SetC(c); break; }
            case 5: R[rd] = AddFlags(a, b, C ? 1u : 0); break;
            case 6: R[rd] = SubFlags(a, b, C ? 1u : 0); break;
            case 7: { int n = (int)(b & 0xFF); c = C; uint r = a; if (n > 0) { n &= 31; if (n == 0) c = (a >> 31) != 0; else { c = ((a >> (n - 1)) & 1) != 0; r = BitOperations.RotateRight(a, n); } } R[rd] = r; SetNZ(r); SetC(c); break; }
            case 8: SetNZ(a & b); break;
            case 9: R[rd] = SubFlags(0, b, 1); break;
            case 10: SubFlags(a, b, 1); break;
            case 11: AddFlags(a, b, 0); break;
            case 12: R[rd] = a | b; SetNZ(R[rd]); break;
            case 13: R[rd] = a * b; SetNZ(R[rd]); if (!V5) SetC(false); Cycles++; break;
            case 14: R[rd] = a & ~b; SetNZ(R[rd]); break;
            default: R[rd] = ~b; SetNZ(R[rd]); break;
        }
    }

    void ThumbHiReg(ushort op)
    {
        int rd = (op & 7) | ((op >> 4) & 8);
        int rs = (op >> 3) & 15;
        uint v = R[rs];
        Cycles++;
        switch ((op >> 8) & 3)
        {
            case 0:
                if (rd == 15) SetPc(R[15] + v); else R[rd] += v;
                break;
            case 1: SubFlags(R[rd], v, 1); break;
            case 2:
                if (rd == 15) SetPc(v); else R[rd] = v;
                break;
            default:
                if ((op & 0x80) != 0) { if (!V5) { Undefined(); return; } R[14] = (Pc + 2) | 1; }
                Jump(v);
                Cycles += 2;
                break;
        }
    }

    void PushPop(ushort op)
    {
        uint list = (uint)(op & 0xFF);
        bool extra = (op & 0x100) != 0;
        int n = BitOperations.PopCount(list) + (extra ? 1 : 0);
        if ((op & 0x800) == 0)
        {
            uint addr = R[13] - (uint)(n * 4);
            R[13] = addr;
            for (int i = 0; i < 8; i++)
                if ((list & (1u << i)) != 0) { Bus.Write32(addr, R[i]); addr += 4; }
            if (extra) Bus.Write32(addr, R[14]);
        }
        else
        {
            uint addr = R[13];
            for (int i = 0; i < 8; i++)
                if ((list & (1u << i)) != 0) { R[i] = Bus.Read32(addr); addr += 4; }
            if (extra) { uint v = Bus.Read32(addr); addr += 4; if (V5) Jump(v); else SetPc(v); }
            R[13] = addr;
        }
        Cycles += n + 1;
    }
}
