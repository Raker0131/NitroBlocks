using System.Numerics;
using System.Text;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

public enum Op : byte
{
    Unknown,
    // Same order as the ARM data-processing opcodes.
    And, Eor, Sub, Rsb, Add, Adc, Sbc, Rsc, Tst, Teq, Cmp, Cmn, Orr, Mov, Bic, Mvn,
    Mul, Mla, Umull, Umlal, Smull, Smlal,
    Clz, Qadd, Qsub, Qdadd, Qdsub, SmlaXY, SmlawY, SmulwY, SmlalXY, SmulXY,
    Ldr, Ldrb, Ldrh, Ldrsb, Ldrsh, Ldrd, Str, Strb, Strh, Strd, Swp, Swpb, Pld,
    Ldm, Stm, B, Bl, Bx, Blx, Swi, Bkpt, Mrs, Msr, Mcr, Mrc,
}

public enum AddrMode : byte { Offset, Pre, Post }

/// <summary>One decoded ARM or Thumb instruction. Registers that aren't used are -1.</summary>
public struct Ins
{
    public uint Address, Raw;
    public bool Thumb;
    public byte Size;
    public Op Op;
    public Cond Cond;
    /// <summary>Sets the flags.</summary>
    public bool S;
    public sbyte Rd, Rn, Rm, Rs, Ra;
    /// <summary>The second operand or offset is <see cref="Imm"/> instead of Rm.</summary>
    public bool UseImm;
    public uint Imm;
    /// <summary>Shift of Rm: by <see cref="Amount"/>, or by register Rs when <see cref="ShiftByReg"/>. RRX is ROR with amount 0.</summary>
    public Shift Shift;
    public byte Amount;
    public bool ShiftByReg, Rrx;
    public AddrMode Mode;
    /// <summary>The offset is subtracted.</summary>
    public bool Minus;
    /// <summary>LDM/STM: registers, and whether addresses go up and start after the base.</summary>
    public ushort List;
    public bool Up, Before, Writeback, UserBank;
    /// <summary>Where B, BL and BLX go. <see cref="ToThumb"/> says which kind of code is there.</summary>
    public uint Target;
    public bool ToThumb;
    /// <summary>MSR fields, coprocessor numbers, or the halves for SMULxy (bit 0 = x top, bit 1 = y top).</summary>
    public uint Extra;

    public readonly uint Next => Address + Size;
    public readonly bool IsLoad => Op is >= Op.Ldr and <= Op.Ldrd;
    public readonly bool IsStore => Op is >= Op.Str and <= Op.Strd;
    public readonly bool IsAlu => Op is >= Op.And and <= Op.Mvn;
    public readonly bool IsTest => Op is >= Op.Tst and <= Op.Cmn;
    public readonly int Width => Op switch { Op.Ldrb or Op.Ldrsb or Op.Strb or Op.Swpb => 1, Op.Ldrh or Op.Ldrsh or Op.Strh => 2, Op.Ldrd or Op.Strd => 8, _ => 4 };

    /// <summary>The address a "load from near here" instruction reads, or null.</summary>
    public readonly uint? Literal => Rn == 15 && UseImm && Mode == AddrMode.Offset && (IsLoad || Op == Op.Pld)
        ? (((Address + (Thumb ? 4u : 8u)) & ~3u) + (Minus ? 0u - Imm : Imm)) : null;

    /// <summary>Goes back to the caller: BX LR, MOV PC,LR, or loading PC from the stack.</summary>
    public readonly bool IsReturn =>
        (Op == Op.Bx && Rm == 14) || (Op == Op.Mov && Rd == 15 && !UseImm && Rm == 14 && Amount == 0 && !ShiftByReg) ||
        (Op == Op.Ldm && (List & 0x8000) != 0 && Rn == 13) || (Op == Op.Ldr && Rd == 15 && Rn == 13) ||
        (Op == Op.Sub && S && Rd == 15 && Rn == 14);

    /// <summary>Changes where the program continues (other than calls that come back).</summary>
    public readonly bool EndsFlow =>
        Op is Op.B or Op.Bx || (Op == Op.Ldm && (List & 0x8000) != 0) || (Rd == 15 && (IsAlu && !IsTest || Op == Op.Ldr));

    // ================================================================ text

    public static readonly string[] RegNames = { "r0", "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8", "r9", "r10", "r11", "r12", "sp", "lr", "pc" };
    static readonly string[] CondNames = { "eq", "ne", "cs", "cc", "mi", "pl", "vs", "vc", "hi", "ls", "ge", "lt", "gt", "le", "" };
    static string R(int r) => r < 0 ? "?" : RegNames[r];

    public static string Number(uint v) => v < 10 ? "#" + v : "#0x" + v.ToString("X");

    static string ListText(int list)
    {
        var sb = new StringBuilder("{");
        for (int i = 0; i < 16; i++)
        {
            if ((list >> i & 1) == 0) continue;
            int j = i;
            while (j < 12 && (list >> (j + 1) & 1) != 0) j++;
            if (sb.Length > 1) sb.Append(", ");
            sb.Append(j > i + 1 ? $"{R(i)}-{R(j)}" : R(i));
            if (j > i + 1) i = j;
        }
        return sb.Append('}').ToString();
    }

    readonly string Shifted()
    {
        if (Rrx) return $"{R(Rm)}, rrx";
        if (ShiftByReg) return $"{R(Rm)}, {Shift.ToString().ToLowerInvariant()} {R(Rs)}";
        return Amount == 0 ? R(Rm) : $"{R(Rm)}, {Shift.ToString().ToLowerInvariant()} #{Amount}";
    }

    readonly string Memory()
    {
        string off = UseImm ? (Imm == 0 ? "" : ", " + (Minus ? Number(Imm).Replace("#", "#-") : Number(Imm))) : ", " + (Minus ? "-" : "") + Shifted();
        return Mode switch
        {
            AddrMode.Post => $"[{R(Rn)}]{(off.Length == 0 ? ", #0" : off)}",
            AddrMode.Pre => $"[{R(Rn)}{off}]!",
            _ => $"[{R(Rn)}{off}]",
        };
    }

    /// <summary>The instruction's name and operands. <paramref name="name"/> turns an address into a name.</summary>
    public readonly (string Name, string Operands) Text(Func<uint, string>? name = null)
    {
        string At(uint a) => name?.Invoke(a) ?? "0x" + a.ToString("X8");
        string c = CondNames[(int)Cond];
        string low = Op.ToString().ToLowerInvariant();
        switch (Op)
        {
            case Op.Unknown:
                return (Thumb ? ".hword" : ".word", "0x" + Raw.ToString(Thumb ? "X4" : "X8"));
            case Op.Mov when !UseImm && (Amount != 0 || ShiftByReg || Rrx):
            {
                string s = S ? "s" : "";
                if (Rrx) return ($"rrx{s}{c}", $"{R(Rd)}, {R(Rm)}");
                return ($"{Shift.ToString().ToLowerInvariant()}{s}{c}", $"{R(Rd)}, {R(Rm)}, {(ShiftByReg ? R(Rs) : "#" + Amount)}");
            }
            case Op.Mov when !UseImm && Rd == Rm && !S:
                return ("nop" + c, "");
            case Op.Mov or Op.Mvn:
                return ($"{low}{(S ? "s" : "")}{c}", $"{R(Rd)}, {(UseImm ? Number(Imm) : Shifted())}");
            case Op.Tst or Op.Teq or Op.Cmp or Op.Cmn:
                return (low + c, $"{R(Rn)}, {(UseImm ? Number(Imm) : Shifted())}");
            case >= Op.And and <= Op.Mvn:
                if (!S && Rn == 15 && UseImm && (Op is Op.Add or Op.Sub))
                {
                    uint pc = Thumb ? (Address + 4) & ~3u : Address + 8;
                    return ("adr" + c, $"{R(Rd)}, {At(Op == Op.Add ? pc + Imm : pc - Imm)}");
                }
                return ($"{low}{(S ? "s" : "")}{c}", $"{R(Rd)}, {R(Rn)}, {(UseImm ? Number(Imm) : Shifted())}");
            case Op.Mul: return ($"mul{(S ? "s" : "")}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}");
            case Op.Mla: return ($"mla{(S ? "s" : "")}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}, {R(Ra)}");
            case Op.Umull or Op.Umlal or Op.Smull or Op.Smlal:
                return ($"{low}{(S ? "s" : "")}{c}", $"{R(Ra)}, {R(Rd)}, {R(Rm)}, {R(Rs)}");
            case Op.Clz: return ("clz" + c, $"{R(Rd)}, {R(Rm)}");
            case Op.Qadd or Op.Qsub or Op.Qdadd or Op.Qdsub: return (low + c, $"{R(Rd)}, {R(Rm)}, {R(Rn)}");
            case Op.SmlaXY or Op.SmulXY or Op.SmlalXY or Op.SmlawY or Op.SmulwY:
            {
                string x = (Extra & 1) != 0 ? "t" : "b", y = (Extra & 2) != 0 ? "t" : "b";
                return Op switch
                {
                    Op.SmlaXY => ($"smla{x}{y}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}, {R(Ra)}"),
                    Op.SmulXY => ($"smul{x}{y}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}"),
                    Op.SmlalXY => ($"smlal{x}{y}{c}", $"{R(Ra)}, {R(Rd)}, {R(Rm)}, {R(Rs)}"),
                    Op.SmlawY => ($"smlaw{y}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}, {R(Ra)}"),
                    _ => ($"smulw{y}{c}", $"{R(Rd)}, {R(Rm)}, {R(Rs)}"),
                };
            }
            case >= Op.Ldr and <= Op.Strd:
                if (Literal is { } lit) return (low + c, $"{R(Rd)}, [{At(lit)}]");
                return (low + c, $"{R(Rd)}, {Memory()}");
            case Op.Pld: return ("pld", Memory());
            case Op.Swp or Op.Swpb: return (low + c, $"{R(Rd)}, {R(Rm)}, [{R(Rn)}]");
            case Op.Ldm or Op.Stm:
            {
                if (Rn == 13 && Writeback && !UserBank)
                {
                    if (Op == Op.Ldm && Up && !Before) return ("pop" + c, ListText(List));
                    if (Op == Op.Stm && !Up && Before) return ("push" + c, ListText(List));
                }
                return ($"{low}{(Up ? "i" : "d")}{(Before ? "b" : "a")}{c}", $"{R(Rn)}{(Writeback ? "!" : "")}, {ListText(List)}{(UserBank ? "^" : "")}");
            }
            case Op.B or Op.Bl: return (low + c, At(Target));
            case Op.Blx: return ("blx" + c, Rm >= 0 ? R(Rm) : At(Target));
            case Op.Bx: return ("bx" + c, R(Rm));
            case Op.Swi: return ("swi" + c, Number(Imm));
            case Op.Bkpt: return ("bkpt", Number(Imm));
            case Op.Mrs: return ("mrs" + c, $"{R(Rd)}, {(Extra != 0 ? "spsr" : "cpsr")}");
            case Op.Msr:
            {
                string f = "";
                if ((Extra & 1) != 0) f += "c"; if ((Extra & 2) != 0) f += "x"; if ((Extra & 4) != 0) f += "s"; if ((Extra & 8) != 0) f += "f";
                return ("msr" + c, $"{((Extra & 16) != 0 ? "spsr" : "cpsr")}_{f}, {(UseImm ? Number(Imm) : R(Rm))}");
            }
            case Op.Mcr or Op.Mrc:
                return (low + c, $"p{Extra >> 8 & 15}, {Extra >> 21 & 7}, {R(Rd)}, c{Extra >> 16 & 15}, c{Extra & 15}, {Extra >> 5 & 7}");
            default: return (low + c, "");
        }
    }

    public override readonly string ToString() { var (n, o) = Text(); return o.Length == 0 ? n : $"{n} {o}"; }
}

/// <summary>Turns machine code into <see cref="Ins"/>: ARMv5TE (the ARM9) or ARMv4T (the ARM7), ARM and Thumb.</summary>
public static class Disassembler
{
    static Ins Blank(uint address, uint raw, bool thumb) => new()
    {
        Address = address, Raw = raw, Thumb = thumb, Size = (byte)(thumb ? 2 : 4), Cond = Cond.AL,
        Rd = -1, Rn = -1, Rm = -1, Rs = -1, Ra = -1,
    };

    static void SetShift(ref Ins i, uint op)
    {
        i.Rm = (sbyte)(op & 15);
        i.Shift = (Shift)(op >> 5 & 3);
        i.Amount = (byte)(op >> 7 & 31);
        if (i.Amount != 0) return;
        if (i.Shift is Shift.LSR or Shift.ASR) i.Amount = 32;
        else if (i.Shift == Shift.ROR) i.Rrx = true;
    }

    public static Ins Arm(uint op, uint address, bool v5 = true)
    {
        var i = Blank(address, op, false);
        uint cond = op >> 28;
        if (cond == 15)
        {
            if (!v5) return i;
            if ((op & 0x0E000000) == 0x0A000000)
            {
                i.Op = Op.Blx;
                i.Target = address + 8 + (uint)((int)(op << 8) >> 6) + (op >> 23 & 2);
                i.ToThumb = true;
            }
            else if ((op & 0x0D70F000) == 0x0550F000)
            {
                i.Op = Op.Pld;
                i.Rn = (sbyte)(op >> 16 & 15);
                i.Minus = (op & 1 << 23) == 0;
                if ((op & 1 << 25) == 0) { i.UseImm = true; i.Imm = op & 0xFFF; } else SetShift(ref i, op);
            }
            return i;
        }
        i.Cond = (Cond)cond;
        sbyte rn = (sbyte)(op >> 16 & 15), rd = (sbyte)(op >> 12 & 15), rs = (sbyte)(op >> 8 & 15), rm = (sbyte)(op & 15);
        switch (op >> 25 & 7)
        {
            case 0:
                if ((op & 0x90) == 0x90)
                {
                    uint sh = op >> 5 & 3;
                    if (sh == 0)
                    {
                        i.Rm = rm; i.Rs = rs; i.S = (op & 1 << 20) != 0;
                        if ((op & 0x0FC000F0) == 0x00000090)
                        {
                            i.Op = (op & 1 << 21) != 0 ? Op.Mla : Op.Mul;
                            i.Rd = rn;
                            if (i.Op == Op.Mla) i.Ra = rd;
                        }
                        else if ((op & 0x0F8000F0) == 0x00800090)
                        {
                            i.Op = (op >> 21 & 3) switch { 0 => Op.Umull, 1 => Op.Umlal, 2 => Op.Smull, _ => Op.Smlal };
                            i.Rd = rn; i.Ra = rd; // Rd = high half, Ra = low half
                        }
                        else if ((op & 0x0FB00FF0) == 0x01000090)
                        {
                            i.Op = (op & 1 << 22) != 0 ? Op.Swpb : Op.Swp;
                            i.Rn = rn; i.Rd = rd; i.Rs = -1; i.S = false;
                        }
                        else return Blank(address, op, false);
                        return i;
                    }
                    bool load = (op & 1 << 20) != 0;
                    i.Op = load ? sh switch { 1 => Op.Ldrh, 2 => Op.Ldrsb, _ => Op.Ldrsh } : sh switch { 1 => Op.Strh, 2 => Op.Ldrd, _ => Op.Strd };
                    if (i.Op is Op.Ldrd or Op.Strd && (!v5 || (rd & 1) != 0)) return Blank(address, op, false);
                    i.Rn = rn; i.Rd = rd;
                    i.Minus = (op & 1 << 23) == 0;
                    i.Mode = (op & 1 << 24) == 0 ? AddrMode.Post : (op & 1 << 21) != 0 ? AddrMode.Pre : AddrMode.Offset;
                    if ((op & 1 << 22) != 0) { i.UseImm = true; i.Imm = op >> 4 & 0xF0 | op & 15; } else i.Rm = rm;
                    return i;
                }
                if ((op & 0x01900000) == 0x01000000)
                {
                    if ((op & 0x0FFFFFF0) == 0x012FFF10) { i.Op = Op.Bx; i.Rm = rm; return i; }
                    if ((op & 0x0FFFFFF0) == 0x012FFF30 && v5) { i.Op = Op.Blx; i.Rm = rm; return i; }
                    if ((op & 0x0FBF0FFF) == 0x010F0000) { i.Op = Op.Mrs; i.Rd = rd; i.Extra = op >> 22 & 1; return i; }
                    if ((op & 0x0FB0FFF0) == 0x0120F000) { i.Op = Op.Msr; i.Rm = rm; i.Extra = op >> 16 & 15 | op >> 18 & 16; return i; }
                    if (!v5) return Blank(address, op, false);
                    if ((op & 0x0FFF0FF0) == 0x016F0F10) { i.Op = Op.Clz; i.Rd = rd; i.Rm = rm; return i; }
                    if ((op & 0x0F900FF0) == 0x01000050) { i.Op = Op.Qadd + (byte)(op >> 21 & 3); i.Rd = rd; i.Rm = rm; i.Rn = rn; return i; }
                    if ((op & 0x0F900090) == 0x01000080)
                    {
                        i.Rm = rm; i.Rs = rs; i.Rd = rn; i.Extra = op >> 5 & 3;
                        switch (op >> 21 & 3)
                        {
                            case 0: i.Op = Op.SmlaXY; i.Ra = rd; break;
                            case 1: if ((op & 0x20) != 0) i.Op = Op.SmulwY; else { i.Op = Op.SmlawY; i.Ra = rd; } break;
                            case 2: i.Op = Op.SmlalXY; i.Ra = rd; break;
                            default: i.Op = Op.SmulXY; break;
                        }
                        return i;
                    }
                    if ((op & 0xFFF000F0) == 0xE1200070) { i.Op = Op.Bkpt; i.Imm = op >> 4 & 0xFFF0 | op & 15; return i; }
                    return Blank(address, op, false);
                }
                if ((op & 0x10) != 0)
                {
                    i.ShiftByReg = true; i.Rm = rm; i.Rs = rs; i.Shift = (Shift)(op >> 5 & 3);
                }
                else SetShift(ref i, op);
                break;
            case 1:
            {
                i.UseImm = true;
                i.Imm = BitOperations.RotateRight(op & 0xFF, (int)(op >> 8 & 15) * 2);
                if ((op & 0x0FB0F000) == 0x0320F000) { i.Op = Op.Msr; i.Extra = op >> 16 & 15 | op >> 18 & 16; return i; }
                if ((op & 0x01900000) == 0x01000000) return Blank(address, op, false);
                break;
            }
            case 2 or 3:
            {
                if ((op & 0x02000010) == 0x02000010) return Blank(address, op, false);
                bool load = (op & 1 << 20) != 0, b = (op & 1 << 22) != 0;
                i.Op = load ? b ? Op.Ldrb : Op.Ldr : b ? Op.Strb : Op.Str;
                i.Rn = rn; i.Rd = rd;
                i.Minus = (op & 1 << 23) == 0;
                i.Mode = (op & 1 << 24) == 0 ? AddrMode.Post : (op & 1 << 21) != 0 ? AddrMode.Pre : AddrMode.Offset;
                if ((op & 1 << 25) == 0) { i.UseImm = true; i.Imm = op & 0xFFF; } else SetShift(ref i, op);
                return i;
            }
            case 4:
                i.Op = (op & 1 << 20) != 0 ? Op.Ldm : Op.Stm;
                i.Rn = rn; i.List = (ushort)op;
                i.Before = (op & 1 << 24) != 0; i.Up = (op & 1 << 23) != 0; i.UserBank = (op & 1 << 22) != 0; i.Writeback = (op & 1 << 21) != 0;
                return i.List == 0 ? Blank(address, op, false) : i;
            case 5:
                i.Op = (op & 1 << 24) != 0 ? Op.Bl : Op.B;
                i.Target = address + 8 + (uint)((int)(op << 8) >> 6);
                return i;
            case 7:
                if ((op & 1 << 24) != 0) { i.Op = Op.Swi; i.Imm = op >> 16 & 0xFF; return i; }
                if ((op & 0x10) == 0) return Blank(address, op, false);
                i.Op = (op & 1 << 20) != 0 ? Op.Mrc : Op.Mcr;
                i.Rd = rd; i.Extra = op;
                return i;
            default:
                return Blank(address, op, false);
        }
        // Data processing.
        i.Op = Op.And + (byte)(op >> 21 & 15);
        i.S = (op & 1 << 20) != 0;
        if (i.Op is not (Op.Mov or Op.Mvn)) i.Rn = rn;
        if (!i.IsTest) i.Rd = rd;
        return i;
    }

    /// <summary>Decodes a Thumb instruction. BL and BLX are two halves long; <paramref name="next"/> is the following half.</summary>
    public static Ins Thumb(ushort op, ushort next, uint address, bool v5 = true)
    {
        var i = Blank(address, op, true);
        sbyte rd = (sbyte)(op & 7), rs = (sbyte)(op >> 3 & 7), ro = (sbyte)(op >> 6 & 7), r8 = (sbyte)(op >> 8 & 7);
        void Alu(ref Ins x, Op o, int d, int n, int m, bool s = true) { x.Op = o; x.Rd = (sbyte)d; x.Rn = (sbyte)n; x.Rm = (sbyte)m; x.S = s; }
        void AluI(ref Ins x, Op o, int d, int n, uint imm, bool s = true) { x.Op = o; x.Rd = (sbyte)d; x.Rn = (sbyte)n; x.UseImm = true; x.Imm = imm; x.S = s; }
        void MemI(ref Ins x, Op o, int d, int n, uint imm) { x.Op = o; x.Rd = (sbyte)d; x.Rn = (sbyte)n; x.UseImm = true; x.Imm = imm; }
        switch (op >> 11)
        {
            case 0 or 1 or 2:
                Alu(ref i, Op.Mov, rd, -1, rs);
                i.Shift = (Shift)(op >> 11);
                i.Amount = (byte)(op >> 6 & 31);
                if (i.Amount == 0 && i.Shift != Shift.LSL) i.Amount = 32;
                return i;
            case 3:
            {
                var o = (op & 1 << 9) != 0 ? Op.Sub : Op.Add;
                if ((op & 1 << 10) != 0)
                {
                    AluI(ref i, o, rd, rs, (uint)ro);
                }
                else Alu(ref i, o, rd, rs, ro);
                return i;
            }
            case 4: AluI(ref i, Op.Mov, r8, -1, (uint)op & 0xFF); return i;
            case 5: AluI(ref i, Op.Cmp, -1, r8, (uint)op & 0xFF); return i;
            case 6: AluI(ref i, Op.Add, r8, r8, (uint)op & 0xFF); return i;
            case 7: AluI(ref i, Op.Sub, r8, r8, (uint)op & 0xFF); return i;
            case 8:
                if ((op & 0x400) == 0)
                {
                    int k = op >> 6 & 15;
                    switch (k)
                    {
                        case 2 or 3 or 4 or 7:
                            Alu(ref i, Op.Mov, rd, -1, rd);
                            i.ShiftByReg = true; i.Rs = rs;
                            i.Shift = k switch { 2 => Shift.LSL, 3 => Shift.LSR, 4 => Shift.ASR, _ => Shift.ROR };
                            return i;
                        case 9: AluI(ref i, Op.Rsb, rd, rs, 0); return i;
                        case 13: i.Op = Op.Mul; i.Rd = rd; i.Rm = rs; i.Rs = rd; i.S = true; return i;
                        case 8 or 10 or 11: Alu(ref i, k == 8 ? Op.Tst : k == 10 ? Op.Cmp : Op.Cmn, -1, rd, rs); return i;
                        case 15: Alu(ref i, Op.Mvn, rd, -1, rs); return i;
                        default:
                            Alu(ref i, k switch { 0 => Op.And, 1 => Op.Eor, 5 => Op.Adc, 6 => Op.Sbc, 12 => Op.Orr, _ => Op.Bic }, rd, rd, rs);
                            return i;
                    }
                }
                {
                    int hd = op & 7 | op >> 4 & 8, hs = op >> 3 & 15;
                    switch (op >> 8 & 3)
                    {
                        case 0: Alu(ref i, Op.Add, hd, hd, hs, false); break;
                        case 1: Alu(ref i, Op.Cmp, -1, hd, hs); break;
                        case 2: Alu(ref i, Op.Mov, hd, -1, hs, false); break;
                        default:
                            if ((op & 7) != 0 || ((op & 0x80) != 0 && !v5)) return i;
                            i.Op = (op & 0x80) != 0 ? Op.Blx : Op.Bx; i.Rm = (sbyte)hs;
                            break;
                    }
                }
                return i;
            case 9: MemI(ref i, Op.Ldr, r8, 15, (uint)(op & 0xFF) << 2); return i;
            case 10 or 11:
                i.Op = (op >> 9 & 7) switch { 0 => Op.Str, 1 => Op.Strh, 2 => Op.Strb, 3 => Op.Ldrsb, 4 => Op.Ldr, 5 => Op.Ldrh, 6 => Op.Ldrb, _ => Op.Ldrsh };
                i.Rd = rd; i.Rn = rs; i.Rm = ro;
                return i;
            case 12: MemI(ref i, Op.Str, rd, rs, (uint)(op >> 6 & 31) << 2); return i;
            case 13: MemI(ref i, Op.Ldr, rd, rs, (uint)(op >> 6 & 31) << 2); return i;
            case 14: MemI(ref i, Op.Strb, rd, rs, (uint)(op >> 6 & 31)); return i;
            case 15: MemI(ref i, Op.Ldrb, rd, rs, (uint)(op >> 6 & 31)); return i;
            case 16: MemI(ref i, Op.Strh, rd, rs, (uint)(op >> 6 & 31) << 1); return i;
            case 17: MemI(ref i, Op.Ldrh, rd, rs, (uint)(op >> 6 & 31) << 1); return i;
            case 18: MemI(ref i, Op.Str, r8, 13, (uint)(op & 0xFF) << 2); return i;
            case 19: MemI(ref i, Op.Ldr, r8, 13, (uint)(op & 0xFF) << 2); return i;
            case 20: AluI(ref i, Op.Add, r8, 15, (uint)(op & 0xFF) << 2, false); return i;
            case 21: AluI(ref i, Op.Add, r8, 13, (uint)(op & 0xFF) << 2, false); return i;
            case 22 or 23:
                if ((op & 0x0F00) == 0) { AluI(ref i, (op & 0x80) != 0 ? Op.Sub : Op.Add, 13, 13, (uint)(op & 0x7F) << 2, false); return i; }
                if ((op & 0x0600) == 0x0400)
                {
                    bool pop = (op & 0x800) != 0;
                    i.Op = pop ? Op.Ldm : Op.Stm;
                    i.Rn = 13; i.Writeback = true; i.Up = pop; i.Before = !pop;
                    i.List = (ushort)(op & 0xFF | ((op & 0x100) != 0 ? pop ? 0x8000 : 0x4000 : 0));
                    return i.List == 0 ? Blank(address, op, true) : i;
                }
                if ((op & 0xFF00) == 0xBE00) { i.Op = Op.Bkpt; i.Imm = (uint)op & 0xFF; }
                return i;
            case 24 or 25:
                i.Op = (op & 0x800) != 0 ? Op.Ldm : Op.Stm;
                i.Rn = r8; i.Up = true; i.List = (ushort)(op & 0xFF);
                i.Writeback = i.Op == Op.Stm || (op >> r8 & 1) == 0;
                return i.List == 0 ? Blank(address, op, true) : i;
            case 26 or 27:
            {
                int c = op >> 8 & 15;
                if (c == 15) { i.Op = Op.Swi; i.Imm = (uint)op & 0xFF; return i; }
                if (c == 14) return i;
                i.Op = Op.B; i.Cond = (Cond)c; i.ToThumb = true;
                i.Target = address + 4 + (uint)((sbyte)(op & 0xFF) << 1);
                return i;
            }
            case 28:
                i.Op = Op.B; i.ToThumb = true;
                i.Target = address + 4 + (uint)((op & 0x7FF) << 21 >> 20);
                return i;
            case 30:
            {
                int second = next >> 11;
                if (second != 31 && !(second == 29 && v5 && (next & 1) == 0)) return i;
                i.Size = 4;
                i.Raw = (uint)(op | next << 16);
                uint t = address + 4 + (uint)((op & 0x7FF) << 21 >> 9) + (uint)((next & 0x7FF) << 1);
                i.Op = second == 31 ? Op.Bl : Op.Blx;
                i.ToThumb = second == 31;
                i.Target = second == 31 ? t : t & ~3u;
                return i;
            }
            default: return i; // a stray second half of BL
        }
    }
}
