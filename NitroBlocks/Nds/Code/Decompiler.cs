using System.Numerics;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

/// <summary>One function as pseudocode: what it takes, whether it gives something back, and its steps.</summary>
public sealed class PseudoFunction
{
    public uint Address;
    public List<PVar> Args = new();
    public bool Returns;
    public List<PNode> Body = new();
    public List<PVar> Locals = new();
    /// <summary>Things the user should know, such as code that couldn't be followed.</summary>
    public List<string> Warnings = new();
}

/// <summary>
/// Turns a function's machine code into pseudocode. The result does exactly the same work; only the way it's written changes.
/// 1. Split the code into blocks. 2. Turn instructions into steps on registers. 3. Find which step's value each use gets and
/// make variables. 4. Put short steps together. 5. Find the ifs, loops and switches (<see cref="PseudoStructure"/>).
/// </summary>
public sealed class Decompiler
{
    internal enum End { Next, If, Switch, Return }

    internal sealed class Block
    {
        public int Id;
        public uint Address;
        public List<Ins> Code = new();
        public List<PStmt> Steps = new();
        public End End;
        public Cond Cond;
        public Block? Yes, No;                 // Next: Yes. If: both. Switch: No = not in the table.
        public Block[] Targets = Array.Empty<Block>();
        public Ins Last;                       // the instruction that leaves the function or jumps through the table
        public SwitchInfo? Switch;
        public bool TailCall;
        public Ex? Value;                      // condition, switch value or return value
        public List<Block> From = new();
        public IEnumerable<Block> To
        {
            get
            {
                if (End == End.Return) yield break;
                if (Yes != null) yield return Yes;
                if (No != null) yield return No;
                foreach (var t in Targets) yield return t;
            }
        }
        public override string ToString() => $"{Address:X}";
    }

    const int N = 16, Z = 17, C = 18, V = 19, FirstTemp = 1000, FirstSlot = 100000;

    readonly CodeProgram _p;
    readonly CodeAnalysis? _an;
    readonly Func<uint, bool> _isFunction;
    /// <summary>For tests: say whether the function gives back r0 instead of guessing.</summary>
    public bool? ForceReturns;
    /// <summary>For tests: how many arguments a function at an address takes.</summary>
    public Func<uint, int?>? KnownArgs;

    readonly Dictionary<uint, int> _argCounts;

    public Decompiler(CodeProgram p, CodeAnalysis? analysis)
    {
        _p = p;
        _an = analysis;
        _argCounts = analysis?.ArgCounts ?? new();
        _isFunction = analysis != null ? analysis.IsFunction : _ => false;
    }

    FunctionFlow _flow = null!;
    List<Block> _blocks = new();
    PseudoFunction _out = null!;
    int _nextTemp;
    bool _oddStack;
    readonly Dictionary<uint, Known[]> _known = new();   // what the registers hold before each instruction
    readonly Dictionary<int, int> _slots = new();        // stack offset → register number
    uint _at;
    List<PStmt> _steps = null!;

    public PseudoFunction Run(uint address, bool thumb)
    {
        _out = new PseudoFunction { Address = address };
        _flow = FunctionFlow.Trace(_p, address, thumb, _isFunction);
        if (_flow.Broken != null) _out.Warnings.Add($"This may not be real code: {_flow.Broken}.");
        _nextTemp = FirstTemp;
        _known.Clear(); _slots.Clear();
        _out.Returns = ForceReturns ?? GivesBack(address);

        MakeBlocks();
        SkipKnownAnswers();
        FollowStack();
        if (_oddStack) _out.Warnings.Add("This function moves its stack in an unusual way, so stack places are shown as plain memory.");
        foreach (var b in _blocks) Translate(b);
        Link();
        FindValues();
        Tidy();
        new PseudoStructure(_blocks, _out).Build();
        return _out;
    }

    // ================================================================ 1. blocks

    static bool ChangesFlags(in Ins i) => i.S || i.IsTest || i.Op is Op.Bl or Op.Blx or Op.Swi or Op.Msr || (i.Op == Op.Mrc && i.Rd == 15);

    void MakeBlocks()
    {
        var code = _flow.Code;
        var starts = new SortedSet<uint> { _flow.Start };
        var inside = new HashSet<uint>(); // the steps of a Thumb table jump
        foreach (var sw in _flow.Switches.Values) for (uint a = sw.First; a < sw.Address; a += 2) inside.Add(a);
        bool Leaves(in Ins i) => _flow.Switches.ContainsKey(i.Address) || (i.EndsFlow && !_flow.CallsByJump.Contains(i.Address));
        foreach (var i in code.Values)
        {
            if (i.Op == Op.B && !_flow.TailCalls.Contains(i.Address)) starts.Add(i.Target);
            if (_flow.Switches.TryGetValue(i.Address, out var sw)) foreach (var t in sw.Targets) starts.Add(t);
            if (Leaves(i)) starts.Add(i.Next);
        }
        // Runs of instructions that only happen if a condition is true become blocks of their own.
        var runs = new Dictionary<uint, uint>(); // first → after the last
        Cond run = Cond.AL;
        uint runStart = 0, expected = 0;
        void EndRun(uint at) { if (run != Cond.AL) { runs[runStart] = at; starts.Add(runStart); starts.Add(at); run = Cond.AL; } }
        foreach (var i in code.Values)
        {
            if (i.Address != expected || starts.Contains(i.Address)) EndRun(expected);
            bool plainBranch = i.Op == Op.B && !_flow.TailCalls.Contains(i.Address);
            Cond c = plainBranch || _flow.Switches.ContainsKey(i.Address) ? Cond.AL : i.Cond;
            if (c != run) { EndRun(i.Address); if (c != Cond.AL) { run = c; runStart = i.Address; } }
            expected = i.Next;
            if (run != Cond.AL && (ChangesFlags(i) || Leaves(i) || _flow.CallsByJump.Contains(i.Address))) EndRun(i.Next);
        }
        EndRun(expected);

        var at = new Dictionary<uint, Block>();
        var body = new Dictionary<uint, Block>(); // the inside of a conditional run
        Block New(uint a) { var b = new Block { Id = _blocks.Count, Address = a }; _blocks.Add(b); return b; }
        _blocks = new();
        foreach (var s in starts)
        {
            if (!code.ContainsKey(s)) continue;
            at[s] = New(s);
            if (runs.ContainsKey(s)) body[s] = New(s);
        }
        Block? lost = null;
        Block At(uint a)
        {
            if (at.TryGetValue(a, out var b)) return b;
            // The code can't be followed here; stop the function there.
            if (lost == null) { lost = New(a); lost.End = End.Return; lost.Steps.Add(new PStmt { Address = a, Value = new CallEx(0, "unknown_code", false) }); }
            return lost;
        }
        foreach (var s in at.Keys.ToList())
        {
            var b = at[s];
            if (runs.TryGetValue(s, out uint after))
            {
                b.End = End.If;
                b.Cond = code[s].Cond;
                b.Yes = body[s];
                b.No = At(after);
                b = body[s];
            }
            uint a = s;
            while (true)
            {
                if (!code.TryGetValue(a, out var i)) { b.End = End.Next; b.Yes = At(a); break; }
                if (inside.Contains(a)) { a = i.Next; if (starts.Contains(a)) { b.End = End.Next; b.Yes = At(a); break; } continue; }
                if (_flow.Switches.TryGetValue(a, out var sw))
                {
                    b.End = End.Switch; b.Switch = sw; b.Last = i;
                    b.Targets = sw.Targets.Select(At).ToArray();
                    b.No = sw.Guarded ? At(i.Next) : null;
                    break;
                }
                if (i.Op == Op.B && !_flow.TailCalls.Contains(a))
                {
                    b.Yes = At(i.Target);
                    if (i.Cond == Cond.AL) b.End = End.Next; else { b.End = End.If; b.Cond = i.Cond; b.No = At(i.Next); b.Last = i; }
                    break;
                }
                if (_flow.TailCalls.Contains(a) || (i.EndsFlow && !_flow.CallsByJump.Contains(a)))
                {
                    b.End = End.Return; b.Last = i; b.TailCall = !i.IsReturn;
                    if (i.IsReturn) b.Code.Add(i);
                    break;
                }
                if (i.Op == Op.Unknown) { b.End = End.Return; b.Steps.Add(new PStmt { Address = a, Value = new CallEx(0, "unknown_code", false) }); break; }
                b.Code.Add(i);
                a = i.Next;
                if (starts.Contains(a)) { b.End = End.Next; b.Yes = At(a); break; }
            }
        }
    }

    static Cond Opposite(Cond c) => (Cond)((int)c ^ 1);

    /// <summary>If <paramref name="known"/> is true, what does that say about <paramref name="c"/>?</summary>
    static bool? Implies(Cond known, Cond c)
    {
        if (known == c) return true;
        if (known == Opposite(c)) return false;
        return (known, c) switch
        {
            (Cond.EQ, Cond.LS or Cond.LE) => true, (Cond.EQ, Cond.HI or Cond.GT) => false,
            (Cond.GT, Cond.NE or Cond.GE) => true, (Cond.GT, Cond.EQ or Cond.LT) => false,
            (Cond.LT, Cond.LE) => true, (Cond.LT, Cond.GT) => false,
            (Cond.HI, Cond.CS or Cond.NE) => true, (Cond.HI, Cond.CC or Cond.EQ) => false,
            (Cond.CC, Cond.LS) => true, (Cond.CC, Cond.HI) => false,
            _ => null,
        };
    }

    /// <summary>
    /// When a block only asks something that's already known on the way in ("if equal ... if not equal ..."), go straight to the answer.
    /// </summary>
    void SkipKnownAnswers()
    {
        void Count()
        {
            foreach (var b in _blocks) b.From.Clear();
            foreach (var b in _blocks) foreach (var t in b.To) t.From.Add(b);
        }
        Count();
        // What's known when a block ends: the question that led to it, if nothing changed the flags since.
        Cond? Known(Block b) =>
            b.From.Count == 1 && b.From[0] is { End: End.If } p && p.Yes != p.No && !b.Code.Any(i => ChangesFlags(i)) ? (p.Yes == b ? p.Cond : Opposite(p.Cond)) : null;
        Block Follow(Block to, Cond known)
        {
            for (int n = 0; n < 20 && to is { End: End.If, Code.Count: 0, Steps.Count: 0 } && Implies(known, to.Cond) is { } yes; n++) to = yes ? to.Yes! : to.No!;
            return to;
        }
        for (int round = 0; round < 4; round++)
        {
            bool changed = false;
            foreach (var b in _blocks)
            {
                if (b.End == End.If)
                {
                    var y = Follow(b.Yes!, b.Cond);
                    var n = Follow(b.No!, Opposite(b.Cond));
                    if (y != b.Yes || n != b.No) { b.Yes = y; b.No = n; changed = true; }
                }
                else if (b.End == End.Next && Known(b) is { } k)
                {
                    var y = Follow(b.Yes!, k);
                    if (y != b.Yes) { b.Yes = y; changed = true; }
                }
            }
            if (!changed) break;
            Count();
        }
    }

    // ================================================================ the stack

    /// <summary>What's known about a register: a number, or a place on the stack (counted from where it was at the start).</summary>
    readonly record struct Known(byte Kind, int V)
    {
        public bool IsStack => Kind == 2;
        public bool IsNumber => Kind == 1;
        public static Known Number(uint v) => new(1, (int)v);
        public static Known Stack(int v) => new(2, v);
        public Known Plus(int n) => Kind == 0 ? this : new(Kind, V + n);
    }

    /// <summary>Follows numbers and stack addresses through one instruction.</summary>
    void Advance(in Ins i, Known[] r, bool ending)
    {
        if (i.Op is Op.Bl or Op.Blx || _flow.CallsByJump.Contains(i.Address)) { r[0] = r[1] = r[2] = r[3] = r[12] = r[14] = default; return; }
        if (i.Op == Op.Swi) { r[0] = r[1] = r[2] = r[3] = default; return; }
        if (i.Op is Op.Ldm or Op.Stm)
        {
            int count = BitOperations.PopCount(i.List);
            if (i.Writeback) r[i.Rn] = r[i.Rn].Plus(i.Up ? count * 4 : -count * 4);
            if (i.Op != Op.Ldm) return;
            for (int k = 0; k < 15; k++)
                // Older compilers load the stack pointer back from where it was saved, just before returning.
                if ((i.List >> k & 1) != 0) r[k] = k == 13 && ending ? Known.Stack(0) : default;
            return;
        }
        if (i.IsLoad || i.IsStore)
        {
            if (i.Mode != AddrMode.Offset) r[i.Rn] = i.UseImm ? r[i.Rn].Plus(i.Minus ? -(int)i.Imm : (int)i.Imm) : default;
            if (i.IsStore) return;
            if (i.Rd < 15) r[i.Rd] = i.Op == Op.Ldr && i.Literal is { } l && _p.TryRead32(l, out uint w) ? Known.Number(w) : default;
            if (i.Op == Op.Ldrd) r[i.Rd + 1] = default;
            return;
        }
        if (i.IsAlu)
        {
            if (i.IsTest || i.Rd is < 0 or > 14) return;
            Known b = i.UseImm ? Known.Number(i.Imm) : i.ShiftByReg || i.Rrx || i.Rm == 15 ? default : i.Amount == 0 ? r[i.Rm] : i.Shift == Shift.LSL && r[i.Rm].IsNumber ? Known.Number((uint)r[i.Rm].V << i.Amount) : default;
            Known a = i.Rn is >= 0 and < 15 ? r[i.Rn] : default;
            r[i.Rd] = i.Op switch
            {
                Op.Mov => b,
                Op.Add when b.IsNumber => a.Plus(b.V),
                Op.Add when a.IsNumber => b.Plus(a.V),
                Op.Sub when b.IsNumber => a.Plus(-b.V),
                Op.Rsb when a.IsNumber && b.IsNumber => Known.Number((uint)(b.V - a.V)),
                Op.Mvn when b.IsNumber => Known.Number(~(uint)b.V),
                _ => default,
            };
            return;
        }
        if (i.Rd is >= 0 and < 15 && i.Op is not (Op.Mcr or Op.Pld or Op.Msr)) r[i.Rd] = default;
        if (i.Ra is >= 0 and < 15 && i.Op is Op.Umull or Op.Umlal or Op.Smull or Op.Smlal or Op.SmlalXY) r[i.Ra] = default;
    }

    /// <summary>Works out where the stack pointer is at every instruction, so stack places can become variables.</summary>
    void FollowStack()
    {
        _oddStack = false;
        var before = new Dictionary<Block, Known[]>();
        var start = new Known[16];
        start[13] = Known.Stack(0);
        before[_blocks[0]] = start;
        var todo = new Queue<Block>();
        todo.Enqueue(_blocks[0]);
        var lost = new List<int>(); // stack addresses in registers that mean something else on another way in
        while (todo.Count > 0)
        {
            var b = todo.Dequeue();
            var r = (Known[])before[b].Clone();
            foreach (var i in b.Code) Advance(i, r, b.End == End.Return);
            if (!r[13].IsStack) { _oddStack = true; return; }
            foreach (var t in b.To)
            {
                if (!before.TryGetValue(t, out var was)) { before[t] = (Known[])r.Clone(); todo.Enqueue(t); continue; }
                bool changed = false;
                for (int k = 0; k < 16; k++)
                    if (was[k].Kind != 0 && was[k] != r[k])
                    {
                        if (k == 13) { if (t.End == End.Return && t.Code.Count == 0) continue; _oddStack = true; return; }
                        if (was[k].IsStack) lost.Add(was[k].V);
                        if (r[k].IsStack) lost.Add(r[k].V);
                        was[k] = default; changed = true;
                    }
                    else if (was[k].Kind == 0 && r[k].IsStack) lost.Add(r[k].V);
                if (changed) todo.Enqueue(t);
            }
        }

        // Now look at how the stack is used.
        var accesses = new List<(int Off, int Bytes)>();
        var taken = new List<int>(lost);
        var saved = new HashSet<int>();
        foreach (var b in _blocks)
        {
            if (!before.TryGetValue(b, out var r)) continue;
            r = (Known[])r.Clone();
            foreach (var i in b.Code)
            {
                _known[i.Address] = (Known[])r.Clone();
                void Take(int reg) { if (reg is >= 0 and < 15 && r[reg].IsStack) taken.Add(r[reg].V); }
                if (i.Op is Op.Ldm or Op.Stm)
                {
                    if (i.UserBank) { _oddStack = true; return; }
                    int count = BitOperations.PopCount(i.List), at = r[i.Rn].V + (i.Up ? (i.Before ? 4 : 0) : -count * 4 + (i.Before ? 0 : 4));
                    for (int k = 0; k < 16; k++)
                    {
                        if ((i.List >> k & 1) == 0) continue;
                        if (i.Op == Op.Stm && b != _blocks[0]) Take(k);
                        if (r[i.Rn].IsStack) { accesses.Add((at, 4)); if (i.Op == Op.Stm && b == _blocks[0] && k >= 4) saved.Add(at); }
                        else if (i.Op == Op.Stm) Take(k);
                        at += 4;
                    }
                }
                else if (i.IsLoad || i.IsStore)
                {
                    if (i.IsStore) { Take(i.Rd); if (i.Op == Op.Strd) Take(i.Rd + 1); }
                    if (!i.UseImm) { Take(i.Rm); Take(i.Rn); }
                    else if (i.Rn < 15 && r[i.Rn].IsStack)
                    {
                        int at = r[i.Rn].V + (i.Mode == AddrMode.Post ? 0 : i.Minus ? -(int)i.Imm : (int)i.Imm);
                        accesses.Add((at, Math.Min(i.Width, 4)));
                        if (i.Width == 8) accesses.Add((at + 4, 4));
                        if (i.IsStore && b == _blocks[0] && i.Rd == 14) saved.Add(at);
                    }
                }
                else if (i.IsAlu)
                {
                    var after = (Known[])r.Clone();
                    Advance(i, after, false);
                    // Moving a stack address to another register is fine as long as it's still known there.
                    if (i.Rd < 0 || i.Rd > 14 || i.IsTest || !after[i.Rd].IsStack) { Take(i.Rn); Take(i.Rm); Take(i.Rs); }
                }
                else if (i.Op is Op.Bl or Op.Blx || _flow.CallsByJump.Contains(i.Address)) for (int k = 0; k < 4; k++) Take(k);
                else if (i.Op == Op.Swi) for (int k = 0; k < 4; k++) Take(k);
                else if (i.Op != Op.Bx) { Take(i.Rn); Take(i.Rm); Take(i.Rs); Take(i.Ra); if (i.Op == Op.Mcr) Take(i.Rd); }
                Advance(i, r, b.End == End.Return);
            }
            if (b.End is End.Return or End.Switch) for (int k = 0; k < (b.TailCall ? 4 : 1); k++) if (r[k].IsStack) taken.Add(r[k].V);
            if (b.Last.Size > 0 && !_known.ContainsKey(b.Last.Address)) _known[b.Last.Address] = r;
        }
        // A place can be a variable if it's always used whole, and nobody else gets its address.
        int low = taken.Where(t => t < 0).DefaultIfEmpty(int.MaxValue).Min(), lowArgs = taken.Where(t => t >= 0).DefaultIfEmpty(int.MaxValue).Min();
        var bad = new HashSet<int>();
        foreach (var (off, bytes) in accesses) if (bytes != 4 || (off & 3) != 0) for (int k = off & ~3; k < off + bytes; k += 4) bad.Add(k);
        foreach (int off in accesses.Select(a => a.Off).Distinct())
            if (!bad.Contains(off) && (off >= 0 ? off < lowArgs : off < low || saved.Contains(off))) _slots[off] = FirstSlot + off;
    }

    // ================================================================ 2. instructions into steps

    static Ex Num(uint v) => new ConstEx(v);
    static Ex B(string op, Ex a, Ex b) => new BinEx(op, a, b);
    static Ex Fn(string name, params Ex[] a) => new FnEx(name, a);

    Ex R(int r)
    {
        if (!_oddStack && r < 15 && _known.TryGetValue(_at, out var k) && k[r].IsStack) return new StackEx(k[r].V);
        return new VarEx(r);
    }

    /// <summary>Reads a register, knowing that PC reads a little ahead.</summary>
    Ex Read(in Ins i, int r) => r != 15 ? R(r) : Num(i.Thumb ? i.Address + 4 & ~(i.Op is Op.Add && i.UseImm || i.IsLoad ? 3u : 0u) : i.Address + (i.ShiftByReg ? 12u : 8u));

    void Set(int r, Ex e) => _steps.Add(new PStmt { Address = _at, Reg = r, Value = PseudoMath.Simplify(e) });

    void SetAll(params (int Reg, Ex Value)[] sets)
    {
        // All of these happen at once: use in-between variables if a later one still needs an old value.
        bool clash = false;
        for (int a = 0; a < sets.Length; a++)
            for (int b = a + 1; b < sets.Length; b++)
                if (sets[b].Value.All().OfType<VarEx>().Any(v => v.Reg == sets[a].Reg)) clash = true;
        if (!clash) { foreach (var (r, v) in sets) Set(r, v); return; }
        var temps = new int[sets.Length];
        for (int k = 0; k < sets.Length; k++) { temps[k] = _nextTemp++; Set(temps[k], sets[k].Value); }
        for (int k = 0; k < sets.Length; k++) Set(sets[k].Reg, new VarEx(temps[k]));
    }

    void Store(int bytes, Ex at, Ex v)
    {
        at = PseudoMath.Simplify(at);
        v = PseudoMath.Simplify(v);
        if (at is StackEx s && bytes == 4 && _slots.TryGetValue(s.Offset, out int slot)) { Set(slot, v); return; }
        // Only the low bits are stored, so cutting the number first makes no difference.
        uint keep = bytes == 1 ? 0xFFu : bytes == 2 ? 0xFFFFu : uint.MaxValue;
        while (bytes < 4)
        {
            if (v is UnEx { Op: "u16" or "s16" } u && bytes <= 2) v = u.A;
            else if (v is UnEx { Op: "u8" or "s8" } w && bytes == 1) v = w.A;
            else if (v is BinEx { Op: "&", B: ConstEx c } m && (c.V & keep) == keep) v = m.A;
            else break;
        }
        _steps.Add(new PStmt { Address = _at, At = at, Bytes = bytes, Value = v });
    }

    Ex Load(int bytes, bool signed, Ex at)
    {
        at = PseudoMath.Simplify(at);
        if (at is StackEx s && bytes == 4 && _slots.TryGetValue(s.Offset, out int slot)) return new VarEx(slot);
        return new LoadEx(bytes, signed, at);
    }

    Ex Operand(in Ins i)
    {
        if (i.UseImm) return Num(i.Imm);
        var m = Read(i, i.Rm);
        if (i.Rrx) return Fn("rotate_carry", m, new VarEx(C));
        if (i.ShiftByReg)
        {
            var n = R(i.Rs);
            return i.Shift switch { Shift.LSL => B("<<", m, n), Shift.LSR => B(">>>", m, n), Shift.ASR => B(">>", m, n), _ => Fn("rotate_right", m, n) };
        }
        if (i.Amount == 0) return m;
        return i.Shift switch
        {
            Shift.LSL => B("<<", m, Num(i.Amount)), Shift.LSR => B(">>>", m, Num(i.Amount)), Shift.ASR => B(">>", m, Num(i.Amount)), _ => Fn("rotate_right", m, Num(i.Amount)),
        };
    }

    /// <summary>The carry a shifted operand leaves, or null if it doesn't touch it.</summary>
    Ex? ShiftCarry(in Ins i)
    {
        if (i.UseImm) return i.Imm > 255 || (!i.Thumb && (i.Raw & 0xF00) != 0) ? Num(i.Imm >> 31) : null;
        var m = Read(i, i.Rm);
        if (i.Rrx) return B("&", m, Num(1));
        if (i.ShiftByReg) return Fn("carry_" + i.Shift.ToString().ToLowerInvariant(), m, R(i.Rs), new VarEx(C));
        if (i.Amount == 0) return null;
        int bit = i.Shift == Shift.LSL ? 32 - i.Amount : i.Amount - 1;
        return B("&", B(">>>", m, Num((uint)bit)), Num(1));
    }

    void Flags(Ex n, Ex z, Ex? c, Ex? v)
    {
        Set(N, B("<", n, Num(0)));
        Set(Z, B("==", z, Num(0)));
        if (c != null) Set(C, c);
        if (v != null) Set(V, v);
    }

    void Translate(Block b)
    {
        _steps = b.Steps;
        int written = WrittenBefore(b, new HashSet<Block>(), 0);
        foreach (var i in b.Code)
        {
            _at = i.Address;
            if (_flow.CallsByJump.Contains(i.Address)) { Call(i, written); written = 0; continue; }
            if (i.Op is Op.Bl or Op.Blx) { Call(i, written); written = 0; continue; }
            Translate(i);
            for (int r = 0; r < 4; r++) if (Writes(i, r)) written |= 1 << r;
        }
        _at = b.Code.Count > 0 ? b.Code[^1].Address : b.Address;
        if (b.Last.Size > 0) _at = b.Last.Address;
        if (b.End == End.If) b.Value = new FlagEx(b.Cond);
        else if (b.End == End.Switch) b.Value = R(b.Switch!.Reg);
        else if (b.End == End.Return && b.Last.Size > 0)
        {
            if (b.TailCall)
            {
                var call = MakeCall(b.Last, written);
                if (_out.Returns) b.Value = call; else _steps.Add(new PStmt { Address = _at, Value = call });
            }
            else if (_out.Returns) b.Value = R(0);
        }
    }

    static bool Writes(in Ins i, int r) =>
        i.Op == Op.Ldm ? (i.List >> r & 1) != 0 || (i.Writeback && i.Rn == r) :
        i.Op == Op.Stm ? i.Writeback && i.Rn == r :
        (i.Rd == r && !i.IsStore && i.Op is not (Op.Mcr)) || (i.Op == Op.Ldrd && i.Rd + 1 == r) || (i.Ra == r && i.Op is Op.Umull or Op.Umlal or Op.Smull or Op.Smlal or Op.SmlalXY) ||
        (i.Mode != AddrMode.Offset && i.Rn == r);

    /// <summary>Which of r0-r3 were set since the last call, looking back through blocks with one way in.</summary>
    int WrittenBefore(Block b, HashSet<Block> seen, int depth)
    {
        if (depth > 6 || b.From.Count != 1 || !seen.Add(b)) return 0;
        var p = b.From[0];
        int w = 0;
        for (int k = p.Code.Count - 1; k >= 0; k--)
        {
            var i = p.Code[k];
            if (i.Op is Op.Bl or Op.Blx || _flow.CallsByJump.Contains(i.Address)) return w;
            for (int r = 0; r < 4; r++) if (Writes(i, r)) w |= 1 << r;
        }
        return w | WrittenBefore(p, seen, depth + 1);
    }

    // ---- calls

    CallEx MakeCall(in Ins i, int written)
    {
        uint? target = i.Op is Op.Bl or Op.Blx or Op.B && i.Rm < 0 ? i.Target : _flow.KnownJumps.TryGetValue(i.Address, out uint k) ? k & ~1u : null;
        if (target == null && i.Op != Op.Ldr && (i.Op == Op.Ldm || i.IsAlu && i.Op != Op.Mov || i.Rm < 0))
            return new CallEx(0, "jump_to", false, i.IsAlu ? B("+", Read(i, i.Rn), Operand(i)) : R(i.Rn));
        var parts = new List<Ex>();
        int through = i.Op == Op.Ldr || target != null ? -1 : i.Rm;
        // A helper that only does "bx r3" is a call through r3.
        if (target is { } t && _p.TryDecode(t, (_an?.FunctionAt(t)?.Thumb ?? i.ToThumb), out var first) && first.Op == Op.Bx && first.Rm is >= 0 and < 14) { target = null; through = first.Rm; }
        int count;
        if (target is { } known) count = ArgCount(known);
        else
        {
            if (i.Op == Op.Ldr) parts.Add(Load(4, false, B(i.Minus ? "-" : "+", Read(i, i.Rn), i.UseImm ? Num(i.Imm) : Operand(i))));
            else parts.Add(R(through));
            count = 0;
            for (int r = 0; r < 4; r++) if ((written >> r & 1) != 0 && r != through) count = r + 1;
        }
        for (int a = 0; a < Math.Min(count, 4); a++) parts.Add(R(a));
        // More than four: the rest are on the stack.
        if (count > 4 && !_oddStack && _known.TryGetValue(_at, out var kn)) for (int a = 4; a < count; a++) parts.Add(Load(4, false, new StackEx(kn[13].V + (a - 4) * 4)));
        return new CallEx(target ?? 0, null, target == null, parts.ToArray());
    }

    void Call(in Ins i, int written)
    {
        Set(0, MakeCall(i, written));
        Clobber(1, 2, 3, 12, 14, N, Z, C, V);
    }

    void Clobber(params int[] regs)
    {
        foreach (int r in regs) _steps.Add(new PStmt { Address = _at, Reg = r, Clobber = true, Value = Fn("left_in_r" + r) });
    }

    /// <summary>How many arguments a function takes: the registers it reads before setting them.</summary>
    public int ArgCount(uint address) => KnownArgs?.Invoke(address) ?? ArgCount(address, 0);

    /// <summary>Counts them for the whole program, so every function gets the same answer no matter which is opened first.</summary>
    internal void CountAllArgs(CancellationToken cancel)
    {
        foreach (uint a in _an!.Functions.Keys) { cancel.ThrowIfCancellationRequested(); ArgCount(a, 0); }
    }

    int ArgCount(uint address, int depth)
    {
        lock (_argCounts) if (_argCounts.TryGetValue(address, out int known)) return known;
        for (var up = _an?.Parent; up != null; up = up.Parent) if (up.ArgCounts.TryGetValue(address, out int there)) return there;
        if (depth > 24 || _an?.FunctionAt(address) is not { } f) return 0;
        lock (_argCounts) _argCounts[address] = 0; // for functions that call themselves
        var flow = _an.Flow(f);
        int live = 0, stack = 0;
        var seen = new Dictionary<uint, int>();
        var todo = new Stack<(uint At, int Mask, int Sp)>();
        todo.Push((address, 15, 0));
        int work = 0;
        while (todo.Count > 0 && work < 60000)
        {
            var (a, mask, sp) = todo.Pop();
            while (flow.Code.TryGetValue(a, out var i) && work++ < 60000)
            {
                if (seen.TryGetValue(a, out int had) && (mask & ~had) == 0) break;
                seen[a] = had | mask;
                int uses = Reads(i) & mask;
                bool saving = i.Op == Op.Stm && i.Rn == 13 && (i.List & 0xFFF0) != 0;
                if (!saving) live |= uses;
                if (i.IsLoad && i.Rn == 13 && i.UseImm && i.Mode == AddrMode.Offset && sp != int.MinValue && sp + (int)i.Imm >= 0 && i.Imm < 0x1000) stack = Math.Max(stack, (sp + (int)i.Imm) / 4 + 1);
                if (i.Op is Op.Ldm or Op.Stm && i.Rn == 13 && i.Writeback) sp += BitOperations.PopCount(i.List) * (i.Up ? 4 : -4);
                else if (i.Rd == 13 && i.IsAlu) sp = i.Rn == 13 && i.UseImm && i.Op is Op.Add or Op.Sub ? sp + (i.Op == Op.Add ? (int)i.Imm : -(int)i.Imm) : -0x40000000;
                else if ((i.IsLoad || i.IsStore) && i.Rn == 13 && i.Mode != AddrMode.Offset) sp += i.Minus ? -(int)i.Imm : (int)i.Imm;
                bool call = i.Op is Op.Bl or Op.Blx || flow.CallsByJump.Contains(a) || flow.TailCalls.Contains(a) || flow.KnownJumps.ContainsKey(a);
                if (call)
                {
                    uint? to = flow.KnownJumps.TryGetValue(a, out uint kj) ? kj & ~1u : i.Rm < 0 ? i.Target : null;
                    int n = to is { } tt && tt != address ? ArgCount(tt, depth + 1) : 0;
                    live |= mask & ((1 << Math.Min(n, 4)) - 1);
                    if (i.Cond == Cond.AL) mask = 0;
                }
                else if (i.Cond == Cond.AL) for (int r = 0; r < 4; r++) if (Writes(i, r)) mask &= ~(1 << r);
                if (i.Op == Op.Swi && i.Cond == Cond.AL) mask &= ~11;
                if (flow.Switches.TryGetValue(a, out var sw)) { foreach (var t in sw.Targets) todo.Push((t, mask, sp)); if (!sw.Guarded) break; }
                else if (i.Op == Op.B && !flow.TailCalls.Contains(a)) { todo.Push((i.Target, mask, sp)); if (i.Cond == Cond.AL) break; }
                else if (i.EndsFlow && !flow.CallsByJump.Contains(a) && i.Cond == Cond.AL) break;
                a = i.Next;
            }
        }
        int args = stack is > 0 and < 12 ? 4 + stack : 32 - BitOperations.LeadingZeroCount((uint)live);
        lock (_argCounts) _argCounts[address] = args;
        return args;
    }

    /// <summary>Which of r0-r3 an instruction reads.</summary>
    static int Reads(in Ins i)
    {
        int m = 0;
        void Add(int r) { if (r is >= 0 and < 4) m |= 1 << r; }
        Add(i.Rn); Add(i.Rs);
        if (i.Op != Op.Ldr || !i.UseImm) Add(i.Rm);
        if (i.Op is Op.Mla or Op.Umlal or Op.Smlal or Op.SmlaXY or Op.SmlawY or Op.SmlalXY) { Add(i.Ra); if (i.Op is Op.Umlal or Op.Smlal or Op.SmlalXY) Add(i.Rd); }
        if (i.IsStore || i.Op == Op.Mcr) { Add(i.Rd); if (i.Op == Op.Strd) Add(i.Rd + 1); }
        if (i.Op == Op.Stm) for (int r = 0; r < 4; r++) if ((i.List >> r & 1) != 0) Add(r);
        if (i.Op == Op.Swi && BiosCalls.Find((int)i.Imm) is { } c) for (int r = 0; r < c.Args; r++) Add(r);
        return m;
    }

    /// <summary>Does the function give something back? Look at what its callers do with r0, then at its own end.</summary>
    bool GivesBack(uint address)
    {
        if (_an?.FunctionAt(address) is { } f && f.Callers.Count > 0)
        {
            int sure = 0;
            foreach (uint site in f.Callers.Take(60))
            {
                if (_an.FunctionWith(site) is not { } caller || !_p.TryDecode(site, caller.Thumb, out var call)) continue;
                uint a = call.Next;
                if (call.Op == Op.B) continue;
                for (int n = 0; n < 24; n++)
                {
                    if (!_p.TryDecode(a, caller.Thumb, out var i) || i.Op == Op.Unknown) break;
                    if ((Reads(i) & 1) != 0 && !(i.Op == Op.Stm && i.Rn == 13)) return true;
                    if (Writes(i, 0)) { sure++; break; }
                    if (i.Op is Op.Bl or Op.Blx) { if (i.Rm < 0 && ArgCount(i.Target) > 0) return true; sure++; break; }
                    if (i.Op == Op.B && i.Cond == Cond.AL) { a = i.Target; continue; }
                    if (i.EndsFlow) break;
                    a = i.Next;
                }
            }
            if (sure > 0) return false;
        }
        foreach (var i in _flow.Code.Values)
        {
            if (!i.IsReturn) continue;
            uint a = i.Address;
            for (int n = 0; n < 10; n++)
            {
                a -= _flow.Thumb ? 2u : 4u;
                if (!_flow.Code.TryGetValue(a, out var j)) break;
                if (j.Op is Op.Bl or Op.Blx or Op.B) break;
                if (Writes(j, 0)) return true;
            }
        }
        return false;
    }

    // ---- everything else

    void Translate(in Ins i)
    {
        if (i.IsAlu) { Alu(i); return; }
        switch (i.Op)
        {
            case Op.Mul or Op.Mla:
            {
                Ex e = B("*", R(i.Rm), R(i.Rs));
                if (i.Op == Op.Mla) e = B("+", e, R(i.Ra));
                if (i.S) Flags(e, e.Copy(), null, null);
                Set(i.Rd, e.Copy());
                return;
            }
            case Op.Umull or Op.Smull or Op.Umlal or Op.Smlal:
            {
                bool s = i.Op is Op.Smull or Op.Smlal, add = i.Op is Op.Umlal or Op.Smlal;
                int rm = i.Rm, rs = i.Rs, rd = i.Rd, ra = i.Ra;
                Ex Lo() => add ? Fn("muladd_lo", R(rm), R(rs), R(ra)) : B("*", R(rm), R(rs));
                Ex Hi() => add ? Fn(s ? "muladd_hi_s" : "muladd_hi_u", R(rm), R(rs), R(ra), R(rd)) : Fn(s ? "mulhi_s" : "mulhi_u", R(rm), R(rs));
                if (i.S) Flags(Hi(), B("|", Lo(), Hi()), null, null);
                SetAll((ra, Lo()), (rd, Hi()));
                return;
            }
            case Op.Clz: Set(i.Rd, Fn("leading_zeros", R(i.Rm))); return;
            case Op.Qadd: Set(i.Rd, Fn("saturated_add", R(i.Rm), R(i.Rn))); return;
            case Op.Qsub: Set(i.Rd, Fn("saturated_sub", R(i.Rm), R(i.Rn))); return;
            case Op.Qdadd: Set(i.Rd, Fn("saturated_add", R(i.Rm), Fn("saturated_double", R(i.Rn)))); return;
            case Op.Qdsub: Set(i.Rd, Fn("saturated_sub", R(i.Rm), Fn("saturated_double", R(i.Rn)))); return;
            case Op.SmulXY or Op.SmlaXY or Op.SmulwY or Op.SmlawY or Op.SmlalXY:
            {
                Ex Half(Ex e, bool top) => top ? B(">>", e, Num(16)) : new UnEx("s16", e);
                bool wide = i.Op is Op.SmulwY or Op.SmlawY;
                var y = Half(R(i.Rs), (i.Extra & 2) != 0);
                Ex e = wide ? Fn("mul_shift16", R(i.Rm), y) : B("*", Half(R(i.Rm), (i.Extra & 1) != 0), y);
                if (i.Op is Op.SmlaXY or Op.SmlawY) e = B("+", e, R(i.Ra));
                if (i.Op == Op.SmlalXY)
                {
                    var x = Half(R(i.Rm), (i.Extra & 1) != 0);
                    SetAll((i.Ra, Fn("muladd_lo", x.Copy(), y.Copy(), R(i.Ra))), (i.Rd, Fn("muladd_hi_s", x, y, R(i.Ra), R(i.Rd))));
                }
                else Set(i.Rd, e);
                return;
            }
            case >= Op.Ldr and <= Op.Strd: Transfer(i); return;
            case Op.Swp or Op.Swpb:
                Set(i.Rd, new CallEx(0, i.Op == Op.Swp ? "swap_memory" : "swap_memory8", false, R(i.Rn), R(i.Rm)));
                return;
            case Op.Ldm or Op.Stm: Many(i); return;
            case Op.Swi:
            {
                int n = (int)i.Imm;
                if (n == 9)
                {
                    SetAll((0, B("/", R(0), R(1))), (1, B("%", R(0), R(1))), (3, Fn("abs", B("/", R(0), R(1)))));
                    return;
                }
                var c = BiosCalls.Find(n);
                var args = Enumerable.Range(0, c?.Args ?? 4).Select(R).ToArray();
                var call = new CallEx(0, c != null ? "bios_" + c.Name : $"bios_call_{n:X2}", false, args);
                if (c is { Returns: false }) { _steps.Add(new PStmt { Address = _at, Value = call }); return; }
                Set(0, call);
                Clobber(1, 3);
                return;
            }
            case Op.Mrs: Set(i.Rd, Fn(i.Extra != 0 ? "read_spsr" : "read_cpsr")); return;
            case Op.Msr:
                _steps.Add(new PStmt { Address = _at, Value = new CallEx(0, (i.Extra & 16) != 0 ? "write_spsr" : "write_cpsr", false, i.UseImm ? Num(i.Imm) : R(i.Rm)) });
                if ((i.Extra & 24) == 8) Clobber(N, Z, C, V);
                return;
            case Op.Mcr:
                _steps.Add(new PStmt { Address = _at, Value = new CallEx(0, CpName("write", i), false, R(i.Rd)) });
                return;
            case Op.Mrc:
                if (i.Rd == 15) Clobber(N, Z, C, V); else Set(i.Rd, new CallEx(0, CpName("read", i), false));
                return;
            case Op.Pld or Op.Bkpt: return;
        }
    }

    static string CpName(string what, in Ins i) => $"{what}_cp15_c{i.Extra >> 16 & 15}_c{i.Extra & 15}_{i.Extra >> 5 & 7}";

    void Alu(in Ins i)
    {
        if (i.Rd == 15) return; // leaving the function; see Block.Last
        var b = Operand(i);
        Ex A(in Ins x) => Read(x, x.Rn);
        Ex? e = null;
        switch (i.Op)
        {
            case Op.Mov: e = b; break;
            case Op.Mvn: e = new UnEx("~", b); break;
            case Op.And or Op.Tst: e = B("&", A(i), b); break;
            case Op.Eor or Op.Teq: e = B("^", A(i), b); break;
            case Op.Orr: e = B("|", A(i), b); break;
            case Op.Bic: e = B("&", A(i), new UnEx("~", b)); break;
            case Op.Add or Op.Cmn: e = B("+", A(i), b); break;
            case Op.Sub or Op.Cmp: e = B("-", A(i), b); break;
            case Op.Rsb: e = B("-", b, A(i)); break;
            case Op.Adc: e = B("+", B("+", A(i), b), new VarEx(C)); break;
            case Op.Sbc: e = B("-", B("-", A(i), b), new UnEx("!", new VarEx(C))); break;
            default: e = B("-", B("-", b, A(i)), new UnEx("!", new VarEx(C))); break;
        }
        if (i.S)
        {
            Ex? c, v = null;
            switch (i.Op)
            {
                case Op.Add or Op.Cmn: c = B("<u", B("+", A(i), b.Copy()), b.Copy()); v = Fn("add_overflow", A(i), b.Copy()); break;
                case Op.Sub or Op.Cmp: c = B(">=u", A(i), b.Copy()); v = Fn("sub_overflow", A(i), b.Copy()); break;
                case Op.Rsb: c = B(">=u", b.Copy(), A(i)); v = Fn("sub_overflow", b.Copy(), A(i)); break;
                case Op.Adc: c = Fn("adc_carry", A(i), b.Copy(), new VarEx(C)); v = Fn("adc_overflow", A(i), b.Copy(), new VarEx(C)); break;
                case Op.Sbc: c = Fn("sbc_carry", A(i), b.Copy(), new VarEx(C)); v = Fn("sbc_overflow", A(i), b.Copy(), new VarEx(C)); break;
                case Op.Rsc: c = Fn("sbc_carry", b.Copy(), A(i), new VarEx(C)); v = Fn("sbc_overflow", b.Copy(), A(i), new VarEx(C)); break;
                default: c = ShiftCarry(i); break;
            }
            // Everything is worked out from the old values, so do it before the register changes.
            var sets = new List<(int, Ex)> { (N, B("<", e.Copy(), Num(0))), (Z, B("==", e.Copy(), Num(0))) };
            if (v != null) sets.Add((V, v));
            if (c != null) sets.Add((C, c));
            if (!i.IsTest) sets.Add((i.Rd, e));
            // ADC and friends read the old carry.
            if (c != null && e.All().OfType<VarEx>().Any(x => x.Reg == C) && !i.IsTest) SetAll(sets.ToArray());
            else foreach (var (r, x) in sets) Set(r, x);
            return;
        }
        if (!i.IsTest && !(i.Rd == 13 && !_oddStack)) Set(i.Rd, e);
    }

    void Transfer(in Ins i)
    {
        if (i.Literal is { } lit)
        {
            if (i.Rd == 15) return;
            if (i.Width != 8 && i.Op == Op.Ldr && _p.TryRead32(lit, out uint w)) { Set(i.Rd, Num(w)); return; }
        }
        Ex off = i.UseImm ? Num(i.Imm) : Operand(i);
        var moved = B(i.Minus ? "-" : "+", Read(i, i.Rn), off);
        var at = i.Mode == AddrMode.Post ? R(i.Rn) : moved;
        bool back = i.Mode != AddrMode.Offset && !(i.Rn == 13 && !_oddStack);
        if (i.IsStore)
        {
            if (i.Op == Op.Strd)
            {
                Store(4, at, Read(i, i.Rd));
                Store(4, B("+", at.Copy(), Num(4)), R(i.Rd + 1));
            }
            else Store(i.Width, at, i.Rd == 15 ? Num(i.Address + 12) : Read(i, i.Rd));
            if (back) Set(i.Rn, moved.Copy());
            return;
        }
        if (i.Rd == 15) return;
        if (i.Op == Op.Ldrd)
        {
            var sets = new List<(int, Ex)> { (i.Rd, Load(4, false, at)), (i.Rd + 1, Load(4, false, B("+", at.Copy(), Num(4)))) };
            if (back && i.Rn != i.Rd && i.Rn != i.Rd + 1) sets.Add((i.Rn, moved.Copy()));
            SetAll(sets.ToArray());
            return;
        }
        var v = Load(i.Width, i.Op is Op.Ldrsb or Op.Ldrsh, at);
        if (back && i.Rn != i.Rd) SetAll((i.Rd, v), (i.Rn, moved.Copy())); else Set(i.Rd, v);
    }

    void Many(in Ins i)
    {
        int count = BitOperations.PopCount(i.List);
        int first = i.Up ? (i.Before ? 4 : 0) : -count * 4 + (i.Before ? 0 : 4), k = 0;
        var sets = new List<(int, Ex)>();
        for (int r = 0; r < 16; r++)
        {
            if ((i.List >> r & 1) == 0) continue;
            var at = B("+", R(i.Rn), Num((uint)(first + k++ * 4)));
            if (i.Op == Op.Stm) Store(4, at, r == 15 ? Num(i.Address + 12) : R(r));
            else if (r != 15 && (r != 13 || _oddStack)) sets.Add((r, Load(4, false, at)));
        }
        if (i.Writeback && !(i.Rn == 13 && !_oddStack) && (i.Op == Op.Stm || (i.List >> i.Rn & 1) == 0))
            sets.Add((i.Rn, B("+", R(i.Rn), Num((uint)(i.Up ? count * 4 : -count * 4)))));
        if (sets.Count > 0) SetAll(sets.ToArray());
    }

    /// <summary>"The flags say GT": turned into a real comparison once it's known which instruction set the flags.</summary>
    sealed class FlagEx(Cond c) : Ex
    {
        public Cond Cond => c;
        readonly Ex[] _parts = Needs(c).Select(r => (Ex)new VarEx(r)).ToArray();
        public override IEnumerable<Ex> Parts => _parts;
        protected override Ex With(Ex[] p) => Build(c, p);
        public override string Key => "flags" + c;

        public static int[] Needs(Cond c) => c switch
        {
            Cond.EQ or Cond.NE => new[] { Z }, Cond.CS or Cond.CC => new[] { C }, Cond.MI or Cond.PL => new[] { N }, Cond.VS or Cond.VC => new[] { V },
            Cond.HI or Cond.LS => new[] { C, Z }, Cond.GE or Cond.LT => new[] { N, V }, _ => new[] { Z, N, V },
        };

        public static Ex Build(Cond c, Ex[] p) => c switch
        {
            Cond.EQ or Cond.CS or Cond.MI or Cond.VS => p[0],
            Cond.NE or Cond.CC or Cond.PL or Cond.VC => new UnEx("!", p[0]),
            Cond.HI => B("&&", p[0], new UnEx("!", p[1])),
            Cond.LS => B("||", new UnEx("!", p[0]), p[1]),
            Cond.GE => B("==", p[0], p[1]),
            Cond.LT => B("!=", p[0], p[1]),
            Cond.GT => B("&&", new UnEx("!", p[0]), B("==", p[1], p[2])),
            _ => B("||", p[0], B("!=", p[1], p[2])),
        };
    }

    // ================================================================ 3. which value does each use get

    void Link()
    {
        // Leave out blocks nothing leads to.
        var seen = new HashSet<Block>();
        var todo = new Stack<Block>();
        todo.Push(_blocks[0]);
        while (todo.Count > 0) { var b = todo.Pop(); if (seen.Add(b)) foreach (var t in b.To) todo.Push(t); }
        _blocks = _blocks.Where(seen.Contains).ToList();
        foreach (var b in _blocks) b.From.Clear();
        foreach (var b in _blocks) foreach (var t in b.To.Distinct()) t.From.Add(b);
        for (int k = 0; k < _blocks.Count; k++) _blocks[k].Id = k;
    }

    static IEnumerable<VarEx> VarsIn(PStmt s) => s.Expressions.SelectMany(e => e.All()).OfType<VarEx>();

    sealed class Reach
    {
        public List<(PStmt? Step, int Reg)> Sets = new(); // Step null: the value from before the function started
        public Dictionary<VarEx, List<int>> Of = new(ReferenceEqualityComparer.Instance as IEqualityComparer<VarEx>);
    }

    Reach FindReach()
    {
        var r = new Reach();
        var byReg = new Dictionary<int, List<int>>();
        var index = new Dictionary<PStmt, int>();
        int Add(PStmt? s, int reg)
        {
            r.Sets.Add((s, reg));
            if (!byReg.TryGetValue(reg, out var l)) byReg[reg] = l = new();
            l.Add(r.Sets.Count - 1);
            return r.Sets.Count - 1;
        }
        var used = new HashSet<int>();
        foreach (var b in _blocks)
        {
            foreach (var s in b.Steps) { foreach (var v in VarsIn(s)) used.Add(v.Reg); if (s.SetsVar) index[s] = Add(s, s.Reg); }
            if (b.Value != null) foreach (var v in b.Value.All().OfType<VarEx>()) used.Add(v.Reg);
        }
        foreach (int reg in used) Add(null, reg);

        int words = r.Sets.Count / 64 + 1, n = _blocks.Count;
        var at = new ulong[n][];
        var outs = new ulong[n][];
        var gen = new Dictionary<int, int>[n];
        for (int k = 0; k < n; k++)
        {
            at[k] = new ulong[words]; outs[k] = new ulong[words];
            gen[k] = new();
            foreach (var s in _blocks[k].Steps) if (s.SetsVar) gen[k][s.Reg] = index[s];
        }
        for (int d = 0; d < r.Sets.Count; d++) if (r.Sets[d].Step == null) at[0][d / 64] |= 1ul << d;
        var kill = new ulong[n][];
        for (int k = 0; k < n; k++)
        {
            kill[k] = new ulong[words];
            foreach (int reg in gen[k].Keys) foreach (int d in byReg[reg]) kill[k][d / 64] |= 1ul << d;
        }
        var queue = new Queue<int>(Enumerable.Range(0, n));
        var waiting = new bool[n];
        Array.Fill(waiting, true);
        while (queue.Count > 0)
        {
            int k = queue.Dequeue();
            waiting[k] = false;
            bool changed = false;
            for (int w = 0; w < words; w++)
            {
                ulong o = at[k][w] & ~kill[k][w];
                if ((o & ~outs[k][w]) != 0) { outs[k][w] |= o; changed = true; }
            }
            foreach (int d in gen[k].Values) if ((outs[k][d / 64] >> d & 1) == 0) { outs[k][d / 64] |= 1ul << d; changed = true; }
            if (!changed) continue;
            foreach (var t in _blocks[k].To)
            {
                bool more = false;
                for (int w = 0; w < words; w++) { ulong x = outs[k][w] & ~at[t.Id][w]; if (x != 0) { at[t.Id][w] |= x; more = true; } }
                if (more && !waiting[t.Id]) { waiting[t.Id] = true; queue.Enqueue(t.Id); }
            }
        }
        for (int k = 0; k < n; k++)
        {
            var now = new Dictionary<int, List<int>>();
            List<int> Now(int reg)
            {
                if (now.TryGetValue(reg, out var l)) return l;
                return now[reg] = byReg.TryGetValue(reg, out var all) ? all.Where(d => (at[k][d / 64] >> d & 1) != 0).ToList() : new();
            }
            foreach (var s in _blocks[k].Steps)
            {
                foreach (var v in VarsIn(s)) r.Of[v] = Now(v.Reg);
                if (s.SetsVar) now[s.Reg] = new() { index[s] };
            }
            if (_blocks[k].Value is { } e) foreach (var v in e.All().OfType<VarEx>()) r.Of[v] = Now(v.Reg);
        }
        return r;
    }

    void FindValues()
    {
        // First pass: which instruction set the flags each "if" looks at?
        var reach = FindReach();
        var asked = new Dictionary<(uint, Cond), int>();
        var where = new Dictionary<PStmt, Block>();
        foreach (var b in _blocks) foreach (var s in b.Steps) where[s] = b;
        foreach (var b in _blocks)
        {
            if (b.Value is not FlagEx f) continue;
            uint? from = null;
            bool one = true;
            PStmt? set = null;
            foreach (VarEx v in f.Parts)
            {
                var l = reach.Of[v];
                if (l.Count != 1 || reach.Sets[l[0]].Step is not { Clobber: false } s || (from != null && s.Address != from)) { one = false; break; }
                from = s.Address;
                set = s;
            }
            if (one && set != null && where[set].Code.FirstOrDefault(x => x.Address == set.Address) is { Size: > 0 } ins && Question(ins, f.Cond, where[set]) is { } q)
            {
                if (!asked.TryGetValue((set.Address, f.Cond), out int temp))
                {
                    temp = _nextTemp++;
                    asked[(set.Address, f.Cond)] = temp;
                    var steps = where[set].Steps;
                    int at = q.After ? steps.FindLastIndex(x => x.Address == set.Address) + 1 : steps.FindIndex(x => x.Address == set.Address);
                    steps.Insert(at, new PStmt { Address = set.Address, Reg = temp, Value = PseudoMath.Simplify(q.E) });
                }
                b.Value = new VarEx(temp);
            }
            else b.Value = PseudoMath.Simplify(FlagEx.Build(f.Cond, f.Parts.Select(p => p.Copy()).ToArray()));
        }

        reach = FindReach();
        // Keep only steps that matter: stores, calls, and whatever they need.
        var alive = new HashSet<PStmt>();
        var todo = new Stack<Ex>();
        void Need(PStmt s) { if (alive.Add(s)) foreach (var e in s.Expressions) todo.Push(e); }
        foreach (var b in _blocks)
        {
            if (b.Value != null) todo.Push(b.Value);
            foreach (var s in b.Steps) if (s.HasEffect || s.Value.All().OfType<LoadEx>().Any(l => l.At is ConstEx { V: >= 0x04000000 and < 0x05000000 })) Need(s);
        }
        while (todo.Count > 0)
            foreach (var v in todo.Pop().All().OfType<VarEx>())
                foreach (int d in reach.Of[v]) if (reach.Sets[d].Step is { } s) Need(s);
        // Steps that share a use are the same variable.
        var group = Enumerable.Range(0, reach.Sets.Count).ToArray();
        int Find(int x) { while (group[x] != x) x = group[x] = group[group[x]]; return x; }
        var uses = new List<(VarEx Use, int Set)>();
        foreach (var b in _blocks)
        {
            void Join(Ex e)
            {
                foreach (var v in e.All().OfType<VarEx>())
                {
                    var l = reach.Of[v];
                    if (l.Count == 0) continue; // can't happen in code that's reached
                    foreach (int d in l) group[Find(d)] = Find(l[0]);
                    uses.Add((v, l[0]));
                }
            }
            foreach (var s in b.Steps) if (alive.Contains(s)) foreach (var e in s.Expressions) Join(e);
            if (b.Value != null) Join(b.Value);
        }
        var vars = new Dictionary<int, PVar>();
        var needed = uses.Select(u => Find(u.Set)).ToHashSet();
        var order = new List<(uint Address, int Root)>();
        for (int d = 0; d < reach.Sets.Count; d++)
        {
            int root = Find(d);
            if (!needed.Contains(root)) continue;
            if (!vars.TryGetValue(root, out var v)) { vars[root] = v = new PVar { Reg = reach.Sets[d].Reg }; order.Add((uint.MaxValue, root)); }
            if (reach.Sets[d].Step == null && uses.Count > 0) v.FromStart |= true;
        }
        foreach (var (use, set) in uses) use.Var = vars[Find(set)];
        for (int d = 0; d < reach.Sets.Count; d++)
            if (reach.Sets[d].Step is { } s && alive.Contains(s) && vars.TryGetValue(Find(d), out var v)) s.Var = v;
        foreach (var b in _blocks)
        {
            b.Steps.RemoveAll(s => !alive.Contains(s));
            foreach (var s in b.Steps) if (s.Var == null) s.Reg = -1; // a call whose answer isn't used
        }
        NameVars(vars.Values);
    }

    void NameVars(IEnumerable<PVar> vars)
    {
        int args = 0, stackArgs = 0;
        foreach (var v in vars)
        {
            if (!v.FromStart) continue;
            if (v.Reg < 4) args = Math.Max(args, v.Reg + 1);
            else if (v.Reg >= FirstSlot) { args = 4; stackArgs = Math.Max(stackArgs, (v.Reg - FirstSlot) / 4 + 1); }
        }
        args = Math.Max(args, Math.Min(4, ArgCount(_out.Address)));
        var list = new PVar?[args + stackArgs];
        foreach (var v in vars)
        {
            if (!v.FromStart) continue;
            int n = v.Reg < 4 ? v.Reg : v.Reg >= FirstSlot ? 4 + (v.Reg - FirstSlot) / 4 : -1;
            if (n >= 0 && n < list.Length) { v.Name = "arg" + n; list[n] = v; }
            else v.Name = v.Reg switch { 13 => "sp", 14 => "return_address", N => "flag_n", Z => "flag_z", C => "flag_c", V => "flag_v", > 100 => "unset" + v.Id, _ => "old_r" + v.Reg };
        }
        for (int k = 0; k < list.Length; k++) _out.Args.Add(list[k] ?? new PVar { Name = "arg" + k, FromStart = true, Reg = k < 4 ? k : FirstSlot + (k - 4) * 4 });
    }

    /// <summary>The question a condition asks about an instruction's result, written as a comparison.</summary>
    (Ex E, bool After)? Question(in Ins i, Cond c, Block b)
    {
        _at = i.Address;
        bool hasResult = !i.IsTest && i.Rd is >= 0 and < 15 && i.Rd != 13;
        if (c is Cond.EQ or Cond.NE or Cond.MI or Cond.PL)
        {
            string op = c switch { Cond.EQ => "==", Cond.NE => "!=", Cond.MI => "<", _ => ">=" };
            if (i.Op is Op.Umull or Op.Smull or Op.Umlal or Op.Smlal) return c is Cond.EQ or Cond.NE ? (B(op, B("|", new VarEx(i.Ra), new VarEx(i.Rd)), Num(0)), true) : (B(op, new VarEx(i.Rd), Num(0)), true);
            if (hasResult) return (B(op, new VarEx(i.Rd), Num(0)), true);
            if (!i.IsAlu || i.Op is Op.Adc or Op.Sbc or Op.Rsc) return null;
            var x = Read(i, i.Rn);
            var y = Operand(i);
            return i.Op switch
            {
                Op.Cmp when c is Cond.EQ or Cond.NE => (B(op, x, y), false),
                Op.Cmp => (B(op, B("-", x, y), Num(0)), false),
                Op.Cmn => (B(op, B("+", x, y), Num(0)), false),
                Op.Tst => (B(op, B("&", x, y), Num(0)), false),
                Op.Teq => (B(op, B("^", x, y), Num(0)), false),
                _ => null,
            };
        }
        if (!i.IsAlu) return null;
        string? cmp = c switch { Cond.CS => ">=u", Cond.CC => "<u", Cond.HI => ">u", Cond.LS => "<=u", Cond.GE => ">=", Cond.LT => "<", Cond.GT => ">", Cond.LE => "<=", _ => null };
        if (cmp == null) return null;
        switch (i.Op)
        {
            case Op.Cmp or Op.Sub: return (B(cmp, Read(i, i.Rn), Operand(i)), false);
            case Op.Rsb: return (B(cmp, Operand(i), Read(i, i.Rn)), false);
            // Adding a number is comparing with minus that number.
            case Op.Cmn or Op.Add when i.UseImm && i.Imm != 0 && i.Imm != 0x80000000: return (B(cmp, Read(i, i.Rn), Num(0 - i.Imm)), false);
            case Op.Mov or Op.And or Op.Tst or Op.Orr or Op.Eor or Op.Bic or Op.Mvn or Op.Teq when c is Cond.CS or Cond.CC && ShiftCarry(i) is { } carry:
                return (c == Cond.CS ? carry : new UnEx("!", carry), false);
        }
        return null;
    }

    // ================================================================ 4. putting steps together

    sealed class Info { public List<(Block B, PStmt S)> Sets = new(); public List<(Block B, PStmt? S)> Uses = new(); }

    Dictionary<PVar, Info> Count()
    {
        var d = new Dictionary<PVar, Info>();
        Info Of(PVar v) { if (!d.TryGetValue(v, out var i)) d[v] = i = new(); return i; }
        foreach (var b in _blocks)
        {
            foreach (var s in b.Steps)
            {
                foreach (var v in VarsIn(s)) Of(v.Var!).Uses.Add((b, s));
                if (s.Var != null) Of(s.Var).Sets.Add((b, s));
            }
            if (b.Value != null) foreach (var v in b.Value.All().OfType<VarEx>()) Of(v.Var!).Uses.Add((b, null));
        }
        return d;
    }

    static bool TouchesHardware(Ex e) => e.All().OfType<LoadEx>().Any(l => l.At is not (ConstEx { V: < 0x04000000 or >= 0x05000000 } or StackEx));

    void Tidy()
    {
        for (int round = 0; round < 40; round++)
        {
            bool changed = JoinSteps();
            changed |= MergeBlocks();
            changed |= MakeChoices();
            changed |= JoinQuestions();
            if (!changed) break;
        }
        // Give the remaining variables short names, in the order they appear.
        int n = 1;
        var named = new HashSet<PVar>(_out.Args);
        foreach (var b in _blocks.OrderBy(b => b.Address).ThenBy(b => b.Id))
            foreach (var s in b.Steps)
                if (s.Var != null && named.Add(s.Var))
                {
                    if (s.Var.Name.Length == 0) s.Var.Name = "v" + n++;
                    _out.Locals.Add(s.Var);
                }
    }

    bool JoinSteps()
    {
        var info = Count();
        var touched = new HashSet<object>(ReferenceEqualityComparer.Instance);
        bool changed = false;
        foreach (var b in _blocks)
        {
            for (int k = 0; k < b.Steps.Count; k++)
            {
                var s = b.Steps[k];
                if (s.Var == null || s.IsStore || touched.Contains(s)) continue;
                var x = s.Var;
                var i = info[x];
                if (i.Uses.Count == 0)
                {
                    // Nobody needs it any more.
                    if (s.HasEffect) { if (!x.FromStart) { s.Var = null; s.Reg = -1; changed = true; } }
                    else if (!TouchesHardwareAt(s.Value)) { b.Steps.RemoveAt(k--); touched.Add(s); changed = true; foreach (var v in VarsIn(s)) if (info.TryGetValue(v.Var!, out var iv)) iv.Uses.RemoveAll(u => u.S == s); }
                    continue;
                }
                if (s.Value is VarEx same && same.Var == x) { b.Steps.RemoveAt(k--); touched.Add(s); changed = true; continue; }
                if (i.Sets.Count != 1 || x.FromStart || s.Clobber) continue;
                if (i.Uses.Any(u => touched.Contains(u.S ?? (object)u.B))) continue;
                bool free = s.Value is ConstEx or StackEx;
                bool copy = s.Value is VarEx;
                bool ok;
                if (free) ok = true;
                else if (copy) ok = Safe(b, k, i, s.Value, false);
                else if (i.Uses.Count == 1)
                {
                    var (ub, us) = i.Uses[0];
                    int room = us?.Size ?? ub.Value!.Size, size = s.Value.Size;
                    bool memory = s.Value.Has<LoadEx>(), call = s.Value.Has<CallEx>();
                    if (call) ok = ub == b && Next(b, k, us) && CallFits(us, ub, x);
                    else if (ub != b) ok = !memory && size <= 9 && room <= 30 && Safe(b, k, i, s.Value, false);
                    else ok = room + size <= 44 && (!memory || MemoryFits(b, k, us, s.Value)) && Safe(b, k, i, s.Value, memory);
                }
                // A question used by several ifs, or a tiny calculation.
                else ok = PseudoMath.IsYesNo(s.Value) && !s.Value.Has<LoadEx>() && !s.Value.Has<CallEx>() && s.Value.Size <= 3 && i.Uses.All(u => u.S == null) && Safe(b, k, i, s.Value, false);
                if (!ok) continue;

                Ex Put(Ex e) => e is VarEx v && v.Var == x ? s.Value.Copy() : e;
                foreach (var (ub, us) in i.Uses.Distinct())
                {
                    if (us != null) { us.Replace(Put); us.Replace(e => e); if (us.At != null) us.At = PseudoMath.Simplify(us.At); us.Value = PseudoMath.Simplify(us.Value); touched.Add(us); }
                    else { ub.Value = PseudoMath.Simplify(ub.Value!.Map(Put)); touched.Add(ub); }
                }
                b.Steps.RemoveAt(k--);
                touched.Add(s);
                // The counts of the variables inside changed, so leave those for the next round.
                foreach (var v in VarsIn(s)) if (info.TryGetValue(v.Var!, out var iv)) foreach (var (_, set) in iv.Sets) touched.Add(set);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Reading a hardware register can do something by itself (like taking a message), so such reads always stay.</summary>
    static bool TouchesHardwareAt(Ex e) => e.All().OfType<LoadEx>().Any(l => l.At is ConstEx { V: >= 0x04000000 and < 0x05000000 });

    static bool Next(Block b, int k, PStmt? use) => use == null ? k == b.Steps.Count - 1 : k + 1 < b.Steps.Count && b.Steps[k + 1] == use;

    /// <summary>A call may only move into the next step if nothing else there could notice the difference.</summary>
    static bool CallFits(PStmt? use, Block b, PVar x)
    {
        var parts = use != null ? use.Expressions.ToList() : new List<Ex> { b.Value! };
        if (use?.At != null && use.At.Has<CallEx>()) return false;
        foreach (var e in parts)
            foreach (var q in e.All())
            {
                if (q is LoadEx) return false;
                if (q is BinEx { Op: "&&" or "||" } or ChooseEx) return false;
                if (q is CallEx c && c.Parts.Any(p => p.Has<CallEx>())) return false;
            }
        return true;
    }

    static bool MemoryFits(Block b, int k, PStmt? use, Ex e)
    {
        bool hardware = TouchesHardware(e);
        for (int j = k + 1; j < b.Steps.Count; j++)
        {
            var s = b.Steps[j];
            if (s == use)
            {
                // Inside the step itself: a read stays before a call or store only if it isn't mixed with one.
                foreach (var q in s.Expressions.SelectMany(x => x.All())) if (q is BinEx { Op: "&&" or "||" } or ChooseEx && TouchesHardwareAt(e)) return false;
                return !hardware || !TouchesHardwareAt(e) || !s.Expressions.Any(TouchesHardwareAt);
            }
            if (s.HasEffect) return false;
            if (TouchesHardwareAt(e) && s.Expressions.Any(TouchesHardwareAt)) return false;
        }
        return use == null && !(TouchesHardwareAt(e) && TouchesHardwareAt(b.Value!));
    }

    /// <summary>Is it certain that nothing the value depends on changes between here and every place it's used?</summary>
    bool Safe(Block from, int index, Info info, Ex value, bool memory)
    {
        var needs = value.All().OfType<VarEx>().Select(v => v.Var!).ToHashSet();
        if (needs.Count == 0 && !memory) return true;
        var uses = info.Uses.Select(u => u.S).Where(u => u != null).ToHashSet();
        var useEnds = info.Uses.Where(u => u.S == null).Select(u => u.B).ToHashSet();
        var set = from.Steps[index];
        var seen = new HashSet<(Block, bool)>();
        var todo = new Stack<(Block, int, bool)>();
        todo.Push((from, index + 1, false));
        while (todo.Count > 0)
        {
            var (b, k, bad) = todo.Pop();
            bool stopped = false;
            for (; k < b.Steps.Count; k++)
            {
                var s = b.Steps[k];
                if (s == set) { stopped = true; break; }
                if (bad && uses.Contains(s)) return false;
                if (s.Var != null && needs.Contains(s.Var)) bad = true;
                if (memory && s.HasEffect) bad = true;
            }
            if (stopped) continue;
            if (bad && useEnds.Contains(b)) return false;
            foreach (var t in b.To) if (seen.Add((t, bad))) todo.Push((t, 0, bad));
        }
        return true;
    }

    // ================================================================ tidying the blocks

    void Relink()
    {
        var seen = new HashSet<Block>();
        var todo = new Stack<Block>();
        todo.Push(_blocks[0]);
        while (todo.Count > 0) { var b = todo.Pop(); if (seen.Add(b)) foreach (var t in b.To) todo.Push(t); }
        _blocks = _blocks.Where(seen.Contains).ToList();
        foreach (var b in _blocks) b.From.Clear();
        foreach (var b in _blocks) foreach (var t in b.To.Distinct()) t.From.Add(b);
    }

    /// <summary>Joins blocks that always follow each other, skips empty ones, and removes questions with only one answer.</summary>
    bool MergeBlocks()
    {
        bool changed = false;
        Block Skip(Block b) { for (int n = 0; n < 50 && b is { End: End.Next, Steps.Count: 0 } && b.Yes != b; n++) b = b.Yes!; return b; }
        foreach (var b in _blocks)
        {
            if (b.End == End.Return) continue;
            if (b.Yes != null && Skip(b.Yes) is var y && y != b.Yes) { b.Yes = y; changed = true; }
            if (b.No != null && Skip(b.No) is var n && n != b.No) { b.No = n; changed = true; }
            for (int k = 0; k < b.Targets.Length; k++) if (Skip(b.Targets[k]) is var t && t != b.Targets[k]) { b.Targets[k] = t; changed = true; }
            if (b.End == End.If && b.Value is ConstEx c) { b.End = End.Next; b.Yes = c.V != 0 ? b.Yes : b.No; b.No = null; b.Value = null; changed = true; }
            else if (b.End == End.If && b.Yes == b.No)
            {
                if (b.Value!.Has<CallEx>() || TouchesHardwareAt(b.Value)) b.Steps.Add(new PStmt { Address = b.Address, Value = b.Value });
                b.End = End.Next; b.No = null; b.Value = null; changed = true;
            }
        }
        Relink();
        foreach (var b in _blocks.ToList())
        {
            while (b.End == End.Next && b.Yes is { } t && t != b && t.From.Count == 1 && t != _blocks[0])
            {
                b.Steps.AddRange(t.Steps);
                b.End = t.End; b.Cond = t.Cond; b.Yes = t.Yes; b.No = t.No; b.Targets = t.Targets; b.Value = t.Value; b.Switch = t.Switch; b.Last = t.Last; b.TailCall = t.TailCall;
                t.Steps = new(); t.End = End.Return; t.Value = null; t.From.Clear();
                changed = true;
                Relink();
            }
        }
        return changed;
    }

    /// <summary>if (c) x = 1; else x = 2; becomes x = c ? 1 : 2.</summary>
    bool MakeChoices()
    {
        bool changed = false;
        foreach (var b in _blocks.ToList())
        {
            if (b.End != End.If || b.Yes is not { } y || b.No is not { } n || y == n) continue;
            static bool One(Block t) => t is { End: End.Next, Steps.Count: 1, From.Count: 1 } && t.Steps[0] is { IsStore: false, Var: not null } s && !s.HasEffect && !s.Value.Has<LoadEx>() && s.Value.Size <= 3;
            if (!One(y) || !One(n) || y.Yes != n.Yes || y.Steps[0].Var != n.Steps[0].Var || b.Value!.Size > 9) continue;
            b.Steps.Add(new PStmt
            {
                Address = y.Steps[0].Address, Var = y.Steps[0].Var, Reg = y.Steps[0].Reg,
                Value = PseudoMath.Simplify(new ChooseEx(b.Value, y.Steps[0].Value, n.Steps[0].Value)),
            });
            b.End = End.Next; b.Yes = y.Yes; b.No = null; b.Value = null;
            changed = true;
            Relink();
        }
        return changed;
    }

    /// <summary>Two questions in a row with a shared answer become one, with "and" or "or".</summary>
    bool JoinQuestions()
    {
        bool changed = false;
        foreach (var a in _blocks.ToList())
        {
            while (a.End == End.If && a.Yes != a.No)
            {
                Block? b = null;
                string op = "";
                Ex? first = null;
                Block? yes = null, no = null;
                bool Plain(Block? t) => t is { End: End.If, Steps.Count: 0, From.Count: 1 } && t != a && t.Value!.Size + a.Value!.Size <= 40 && t.Yes != t && t.No != t;
                if (Plain(a.No) && a.No!.Yes == a.Yes) { b = a.No; op = "||"; first = a.Value; yes = a.Yes; no = b.No; }
                else if (Plain(a.No) && a.No!.No == a.Yes) { b = a.No; op = "&&"; first = PseudoMath.Not(a.Value!); yes = b.Yes; no = a.Yes; }
                else if (Plain(a.Yes) && a.Yes!.No == a.No) { b = a.Yes; op = "&&"; first = a.Value; yes = b.Yes; no = a.No; }
                else if (Plain(a.Yes) && a.Yes!.Yes == a.No) { b = a.Yes; op = "||"; first = PseudoMath.Not(a.Value!); yes = a.No; no = b.No; }
                if (b == null) break;
                a.Value = PseudoMath.Simplify(new BinEx(op, PseudoMath.Condition(first!), PseudoMath.Condition(b.Value!)));
                a.Yes = yes; a.No = no; a.Last = b.Last;
                changed = true;
                Relink();
            }
        }
        return changed;
    }
}
