namespace NitroBlocks.Nds.Emu;

public enum Cond { EQ, NE, CS, CC, MI, PL, VS, VC, HI, LS, GE, LT, GT, LE, AL }
public enum Shift { LSL, LSR, ASR, ROR }

/// <summary>A place in the code, filled in when <see cref="ArmAsm.Mark"/> is called.</summary>
public sealed class Label
{
    public int Offset = -1;
    public string Name;
    public Label(string name = "") => Name = name;
}

/// <summary>The second operand of a data-processing instruction: a constant or a (shifted) register.</summary>
public readonly record struct Op2(bool IsImm, uint Imm, int Rm, Shift Sh, int Amount, int Rs)
{
    public static implicit operator Op2(int imm) => new(true, (uint)imm, 0, Shift.LSL, 0, -1);
    public static implicit operator Op2(uint imm) => new(true, imm, 0, Shift.LSL, 0, -1);
    public static Op2 R(int rm, Shift sh = Shift.LSL, int amount = 0) => new(false, 0, rm, sh, amount, -1);
    public static Op2 RR(int rm, Shift sh, int rs) => new(false, 0, rm, sh, 0, rs);
}

/// <summary>
/// Writes ARM (32-bit) machine code. Used for NitroBlocks' own little BIOS stand-in, the emulator's test programs,
/// and (from stage 7) the code made from Scratch blocks.
/// </summary>
public sealed class ArmAsm
{
    public const int SP = 13, LR = 14, PC = 15;
    readonly List<byte> _code = new();
    readonly List<(int At, Label Target, char Kind)> _fixups = new();
    readonly List<(int At, uint Value, Label? Label)> _pool = new();

    public uint Base { get; }
    public ArmAsm(uint baseAddress) => Base = baseAddress;

    public int Position => _code.Count;
    public uint Address => Base + (uint)_code.Count;

    // ------------------------------------------------------------------ raw data

    public void Word(uint w) { _code.Add((byte)w); _code.Add((byte)(w >> 8)); _code.Add((byte)(w >> 16)); _code.Add((byte)(w >> 24)); }
    public void Half(ushort h) { _code.Add((byte)h); _code.Add((byte)(h >> 8)); }
    public void Bytes(byte[] b) => _code.AddRange(b);
    public void Align(int n = 4) { while (_code.Count % n != 0) _code.Add(0); }
    public void WordOf(Label l) { _fixups.Add((_code.Count, l, 'w')); Word(0); }

    public Label Mark(Label l) { l.Offset = _code.Count; return l; }
    public Label Here(string name = "") => Mark(new Label(name));
    public uint AddressOf(Label l) => l.Offset < 0 ? throw new InvalidOperationException($"Label {l.Name} was never placed.") : Base + (uint)l.Offset;

    // ------------------------------------------------------------------ encoding helpers

    void Emit(Cond c, uint bits) => Word(((uint)c << 28) | bits);

    public static bool TryImm(uint v, out uint enc)
    {
        for (int rot = 0; rot < 16; rot++)
        {
            uint r = (v << (rot * 2)) | (v >> (32 - rot * 2));
            if (rot == 0) r = v;
            if (r <= 0xFF) { enc = ((uint)rot << 8) | r; return true; }
        }
        enc = 0;
        return false;
    }

    static uint Operand(Op2 o)
    {
        if (o.IsImm)
        {
            if (!TryImm(o.Imm, out var enc)) throw new ArgumentException($"0x{o.Imm:X} can't be an ARM constant; use LoadConst.");
            return (1u << 25) | enc;
        }
        if (o.Rs >= 0) return ((uint)o.Rs << 8) | ((uint)o.Sh << 5) | 0x10 | (uint)o.Rm;
        int amt = o.Amount;
        if ((o.Sh == Shift.LSR || o.Sh == Shift.ASR) && amt == 32) amt = 0;
        return ((uint)(amt & 31) << 7) | ((uint)o.Sh << 5) | (uint)o.Rm;
    }

    void Dp(int opcode, bool s, int rd, int rn, Op2 op, Cond c) =>
        Emit(c, ((uint)opcode << 21) | (s ? 1u << 20 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | Operand(op));

    public void And(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(0, s, rd, rn, o, c);
    public void Eor(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(1, s, rd, rn, o, c);
    public void Sub(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(2, s, rd, rn, o, c);
    public void Rsb(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(3, s, rd, rn, o, c);
    public void Add(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(4, s, rd, rn, o, c);
    public void Adc(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(5, s, rd, rn, o, c);
    public void Sbc(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(6, s, rd, rn, o, c);
    public void Rsc(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(7, s, rd, rn, o, c);
    public void Tst(int rn, Op2 o, Cond c = Cond.AL) => Dp(8, true, 0, rn, o, c);
    public void Teq(int rn, Op2 o, Cond c = Cond.AL) => Dp(9, true, 0, rn, o, c);
    public void Cmp(int rn, Op2 o, Cond c = Cond.AL) => Dp(10, true, 0, rn, o, c);
    public void Cmn(int rn, Op2 o, Cond c = Cond.AL) => Dp(11, true, 0, rn, o, c);
    public void Orr(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(12, s, rd, rn, o, c);
    public void Mov(int rd, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(13, s, rd, 0, o, c);
    public void Bic(int rd, int rn, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(14, s, rd, rn, o, c);
    public void Mvn(int rd, Op2 o, Cond c = Cond.AL, bool s = false) => Dp(15, s, rd, 0, o, c);

    /// <summary>Puts any 32-bit value in a register (MOV/MVN when it fits, otherwise a literal pool load).</summary>
    public void LoadConst(int rd, uint value, Cond c = Cond.AL)
    {
        if (TryImm(value, out _)) Mov(rd, value, c);
        else if (TryImm(~value, out _)) Mvn(rd, ~value, c);
        else { _pool.Add((_code.Count, value, null)); Emit(c, 0x059F0000 | ((uint)rd << 12)); }
    }

    /// <summary>Puts a label's address in a register.</summary>
    public void LoadAddress(int rd, Label l, Cond c = Cond.AL)
    {
        _pool.Add((_code.Count, 0, l));
        Emit(c, 0x059F0000 | ((uint)rd << 12));
    }

    /// <summary>How many bytes ago the oldest constant that still needs a place was used.</summary>
    public int PoolAge => _pool.Count == 0 ? 0 : _code.Count - _pool[0].Item1 + _pool.Count * 4;

    /// <summary>Writes the waiting constants here (call after an unconditional branch or at the end).</summary>
    public void Pool()
    {
        if (_pool.Count == 0) return;
        Align();
        var placed = new Dictionary<(uint, Label?), int>();
        foreach (var (at, value, label) in _pool)
        {
            if (!placed.TryGetValue((value, label), out var pos))
            {
                pos = _code.Count;
                placed[(value, label)] = pos;
                if (label != null) WordOf(label); else Word(value);
            }
            int off = pos - (at + 8);
            if (off < 0 || off > 4095) throw new InvalidOperationException("A constant is too far from where it's used; add a Pool() closer.");
            uint ins = Get(at);
            Set(at, (ins & 0xFFFFF000) | (uint)off);
        }
        _pool.Clear();
    }

    // ------------------------------------------------------------------ multiply

    public void Mul(int rd, int rm, int rs, Cond c = Cond.AL, bool s = false) => Emit(c, (s ? 1u << 20 : 0) | ((uint)rd << 16) | ((uint)rs << 8) | 0x90 | (uint)rm);
    public void Mla(int rd, int rm, int rs, int rn, Cond c = Cond.AL, bool s = false) => Emit(c, 0x00200000 | (s ? 1u << 20 : 0) | ((uint)rd << 16) | ((uint)rn << 12) | ((uint)rs << 8) | 0x90 | (uint)rm);
    public void Umull(int lo, int hi, int rm, int rs, Cond c = Cond.AL) => Emit(c, 0x00800090 | ((uint)hi << 16) | ((uint)lo << 12) | ((uint)rs << 8) | (uint)rm);
    public void Smull(int lo, int hi, int rm, int rs, Cond c = Cond.AL) => Emit(c, 0x00C00090 | ((uint)hi << 16) | ((uint)lo << 12) | ((uint)rs << 8) | (uint)rm);
    public void Clz(int rd, int rm, Cond c = Cond.AL) => Emit(c, 0x016F0F10 | ((uint)rd << 12) | (uint)rm);

    // ------------------------------------------------------------------ memory

    void Mem(bool load, bool b, int rd, int rn, int offset, bool pre, bool wb, Cond c)
    {
        bool up = offset >= 0;
        int abs = Math.Abs(offset);
        if (abs > 4095) throw new ArgumentException("Offset too big.");
        Emit(c, 0x04000000 | (pre ? 1u << 24 : 0) | (up ? 1u << 23 : 0) | (b ? 1u << 22 : 0) | (wb ? 1u << 21 : 0) | (load ? 1u << 20 : 0) |
                ((uint)rn << 16) | ((uint)rd << 12) | (uint)abs);
    }

    public void Ldr(int rd, int rn, int off = 0, Cond c = Cond.AL) => Mem(true, false, rd, rn, off, true, false, c);
    public void Str(int rd, int rn, int off = 0, Cond c = Cond.AL) => Mem(false, false, rd, rn, off, true, false, c);
    public void Ldrb(int rd, int rn, int off = 0, Cond c = Cond.AL) => Mem(true, true, rd, rn, off, true, false, c);
    public void Strb(int rd, int rn, int off = 0, Cond c = Cond.AL) => Mem(false, true, rd, rn, off, true, false, c);
    /// <summary>LDR rd, [rn], #off (post-increment).</summary>
    public void LdrPost(int rd, int rn, int off, Cond c = Cond.AL) => Mem(true, false, rd, rn, off, false, false, c);
    public void StrPost(int rd, int rn, int off, Cond c = Cond.AL) => Mem(false, false, rd, rn, off, false, false, c);
    public void LdrbPost(int rd, int rn, int off, Cond c = Cond.AL) => Mem(true, true, rd, rn, off, false, false, c);
    public void StrbPost(int rd, int rn, int off, Cond c = Cond.AL) => Mem(false, true, rd, rn, off, false, false, c);
    public void LdrPre(int rd, int rn, int off, Cond c = Cond.AL) => Mem(true, false, rd, rn, off, true, true, c);

    /// <summary>LDR/STR with a register offset: [rn, rm, LSL #shift].</summary>
    public void LdrR(int rd, int rn, int rm, int shift = 0, bool b = false, Cond c = Cond.AL) =>
        Emit(c, 0x07900000 | (b ? 1u << 22 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | ((uint)shift << 7) | (uint)rm);
    public void StrR(int rd, int rn, int rm, int shift = 0, bool b = false, Cond c = Cond.AL) =>
        Emit(c, 0x07800000 | (b ? 1u << 22 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | ((uint)shift << 7) | (uint)rm);

    void Half(bool load, int sh, int rd, int rn, int off, bool pre, bool wb, Cond c)
    {
        bool up = off >= 0;
        int a = Math.Abs(off);
        if (a > 255) throw new ArgumentException("Offset too big.");
        Emit(c, (pre ? 1u << 24 : 0) | (up ? 1u << 23 : 0) | (1u << 22) | (wb ? 1u << 21 : 0) | (load ? 1u << 20 : 0) |
                ((uint)rn << 16) | ((uint)rd << 12) | ((uint)(a >> 4) << 8) | 0x90 | ((uint)sh << 5) | (uint)(a & 15));
    }
    public void Ldrh(int rd, int rn, int off = 0, Cond c = Cond.AL) => Half(true, 1, rd, rn, off, true, false, c);
    public void Strh(int rd, int rn, int off = 0, Cond c = Cond.AL) => Half(false, 1, rd, rn, off, true, false, c);
    public void Ldrsb(int rd, int rn, int off = 0, Cond c = Cond.AL) => Half(true, 2, rd, rn, off, true, false, c);
    public void Ldrsh(int rd, int rn, int off = 0, Cond c = Cond.AL) => Half(true, 3, rd, rn, off, true, false, c);
    public void LdrhPost(int rd, int rn, int off, Cond c = Cond.AL) => Half(true, 1, rd, rn, off, false, false, c);
    public void StrhPost(int rd, int rn, int off, Cond c = Cond.AL) => Half(false, 1, rd, rn, off, false, false, c);

    static uint List(params int[] regs) => regs.Aggregate(0u, (m, r) => m | (1u << r));

    /// <summary>STMFD sp!, {regs}</summary>
    public void Push(params int[] regs) => Emit(Cond.AL, 0x092D0000 | List(regs));
    /// <summary>LDMFD sp!, {regs}</summary>
    public void Pop(params int[] regs) => Emit(Cond.AL, 0x08BD0000 | List(regs));
    /// <summary>LDMIA rn!, {regs}</summary>
    public void Ldmia(int rn, bool writeback, params int[] regs) => Emit(Cond.AL, 0x08900000 | (writeback ? 1u << 21 : 0) | ((uint)rn << 16) | List(regs));
    /// <summary>STMIA rn!, {regs}</summary>
    public void Stmia(int rn, bool writeback, params int[] regs) => Emit(Cond.AL, 0x08800000 | (writeback ? 1u << 21 : 0) | ((uint)rn << 16) | List(regs));
    public void Swp(int rd, int rm, int rn, bool b = false) => Emit(Cond.AL, 0x01000090 | (b ? 1u << 22 : 0) | ((uint)rn << 16) | ((uint)rd << 12) | (uint)rm);

    // ------------------------------------------------------------------ branches

    public void B(Label l, Cond c = Cond.AL) { _fixups.Add((_code.Count, l, 'b')); Emit(c, 0x0A000000); }
    public void Bl(Label l, Cond c = Cond.AL) { _fixups.Add((_code.Count, l, 'b')); Emit(c, 0x0B000000); }
    /// <summary>BLX to a Thumb label (ARMv5 only).</summary>
    public void BlxThumb(Label l) { _fixups.Add((_code.Count, l, 'x')); Word(0xFA000000); }
    public void Bx(int rm, Cond c = Cond.AL) => Emit(c, 0x012FFF10 | (uint)rm);
    public void BlxR(int rm, Cond c = Cond.AL) => Emit(c, 0x012FFF30 | (uint)rm);
    public void Swi(int n, Cond c = Cond.AL) => Emit(c, 0x0F000000 | (uint)(n << 16)); // the DS BIOS reads the number from bits 16-23
    public void Ret() => Bx(LR);

    // ------------------------------------------------------------------ system

    public void Mrs(int rd, bool spsr = false) => Emit(Cond.AL, 0x010F0000 | (spsr ? 1u << 22 : 0) | ((uint)rd << 12));
    /// <summary>MSR CPSR_c / CPSR_fc etc. fields: bit0 control, bit3 flags.</summary>
    public void Msr(int rm, int fields = 0b1001, bool spsr = false) => Emit(Cond.AL, 0x0120F000 | (spsr ? 1u << 22 : 0) | ((uint)fields << 16) | (uint)rm);
    public void MsrImm(uint value, int fields = 0b0001)
    {
        if (!TryImm(value, out var enc)) throw new ArgumentException("Not encodable.");
        Emit(Cond.AL, 0x0320F000 | ((uint)fields << 16) | enc);
    }
    public void Mcr(int cp, int op1, int rd, int crn, int crm, int op2) =>
        Emit(Cond.AL, 0x0E000010 | ((uint)op1 << 21) | ((uint)crn << 16) | ((uint)rd << 12) | ((uint)cp << 8) | ((uint)op2 << 5) | (uint)crm);
    public void Mrc(int cp, int op1, int rd, int crn, int crm, int op2) =>
        Emit(Cond.AL, 0x0E100010 | ((uint)op1 << 21) | ((uint)crn << 16) | ((uint)rd << 12) | ((uint)cp << 8) | ((uint)op2 << 5) | (uint)crm);
    public void Nop() => Mov(0, Op2.R(0));

    // ------------------------------------------------------------------ handy pieces

    /// <summary>Writes a value to a fixed address (uses r12 and the given scratch register).</summary>
    public void Poke32(uint address, uint value, int scratch = 0) { LoadConst(12, address); LoadConst(scratch, value); Str(scratch, 12); }
    public void Poke16(uint address, ushort value, int scratch = 0) { LoadConst(12, address); LoadConst(scratch, value); Strh(scratch, 12); }
    public void Poke8(uint address, byte value, int scratch = 0) { LoadConst(12, address); Mov(scratch, (int)value); Strb(scratch, 12); }

    // ------------------------------------------------------------------ Thumb (enough for tests and small helpers)

    public void T(ushort op) => Half(op);

    // ------------------------------------------------------------------ finish

    uint Get(int at) => (uint)(_code[at] | (_code[at + 1] << 8) | (_code[at + 2] << 16) | (_code[at + 3] << 24));
    void Set(int at, uint v) { _code[at] = (byte)v; _code[at + 1] = (byte)(v >> 8); _code[at + 2] = (byte)(v >> 16); _code[at + 3] = (byte)(v >> 24); }

    public byte[] ToArray()
    {
        Pool();
        foreach (var (at, l, kind) in _fixups)
        {
            if (l.Offset < 0) throw new InvalidOperationException($"Label {l.Name} was never placed.");
            switch (kind)
            {
                case 'w': Set(at, Base + (uint)l.Offset); break;
                case 'b':
                {
                    int off = (l.Offset - (at + 8)) >> 2;
                    Set(at, (Get(at) & 0xFF000000) | ((uint)off & 0xFFFFFF));
                    break;
                }
                case 'x':
                {
                    int diff = l.Offset - (at + 8);
                    uint h = (uint)((diff >> 1) & 1);
                    Set(at, 0xFA000000 | (h << 24) | ((uint)(diff >> 2) & 0xFFFFFF));
                    break;
                }
            }
        }
        _fixups.Clear();
        return _code.ToArray();
    }
}
