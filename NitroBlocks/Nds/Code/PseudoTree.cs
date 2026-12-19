using System.Numerics;

namespace NitroBlocks.Nds.Code;

/// <summary>A variable in pseudocode: a register or stack place, for as long as it holds the same thing.</summary>
public sealed class PVar
{
    static int _count;
    public readonly int Id = Interlocked.Increment(ref _count);
    public string Name = "";
    /// <summary>It already has a value when the function starts (an argument).</summary>
    public bool FromStart;
    /// <summary>Register number (0-15), or -1.</summary>
    public int Reg = -1;
    public override string ToString() => Name;
}

/// <summary>An expression. Every value is a 32-bit number.</summary>
public abstract class Ex
{
    public abstract IEnumerable<Ex> Parts { get; }
    /// <summary>A copy with its parts replaced.</summary>
    protected abstract Ex With(Ex[] parts);

    /// <summary>Rebuilds the expression from the inside out.</summary>
    public Ex Map(Func<Ex, Ex> f)
    {
        var parts = Parts.ToArray();
        for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Map(f);
        return f(With(parts));
    }

    public IEnumerable<Ex> All()
    {
        yield return this;
        foreach (var p in Parts) foreach (var q in p.All()) yield return q;
    }

    public int Size { get { int n = 1; foreach (var p in Parts) n += p.Size; return n; } }
    public bool Has<T>() where T : Ex => this is T || Parts.Any(p => p.Has<T>());
    public Ex Copy() => Map(e => e);
    public abstract string Key { get; }
    public bool Same(Ex o) => Key == o.Key;

    public static readonly Ex[] None = Array.Empty<Ex>();
}

public sealed class ConstEx(uint v) : Ex
{
    public uint V => v;
    public override IEnumerable<Ex> Parts => None;
    protected override Ex With(Ex[] p) => new ConstEx(v);
    public override string Key => v.ToString("X");
}

/// <summary>Reads a variable. While code is being translated it only knows the register; <see cref="Var"/> comes later.</summary>
public sealed class VarEx : Ex
{
    public int Reg;
    public PVar? Var;
    public VarEx(int reg) => Reg = reg;
    public VarEx(PVar v) { Var = v; Reg = v.Reg; }
    public override IEnumerable<Ex> Parts => None;
    protected override Ex With(Ex[] p) => new VarEx(Reg) { Var = Var };
    public override string Key => Var != null ? "v" + Var.Id : "$" + Reg;
}

/// <summary>The address of a place on the stack, counted from where the stack was when the function started.</summary>
public sealed class StackEx(int offset) : Ex
{
    public int Offset => offset;
    public override IEnumerable<Ex> Parts => None;
    protected override Ex With(Ex[] p) => new StackEx(offset);
    public override string Key => "stack" + offset;
}

public sealed class LoadEx(int bytes, bool signed, Ex at) : Ex
{
    public int Bytes => bytes;
    public bool Signed => signed;
    public Ex At => at;
    public override IEnumerable<Ex> Parts { get { yield return at; } }
    protected override Ex With(Ex[] p) => new LoadEx(bytes, signed, p[0]);
    public override string Key => $"[{bytes}{signed}{at.Key}]";
}

/// <summary>
/// + - * &amp; | ^ &lt;&lt; &gt;&gt; (signed) &gt;&gt;&gt; (unsigned) / %, comparisons (signed; with "u" at the end: unsigned), &amp;&amp; and ||.
/// </summary>
public sealed class BinEx(string op, Ex a, Ex b) : Ex
{
    public string Op => op;
    public Ex A => a;
    public Ex B => b;
    public override IEnumerable<Ex> Parts { get { yield return a; yield return b; } }
    protected override Ex With(Ex[] p) => new BinEx(op, p[0], p[1]);
    public override string Key => $"({a.Key}{op}{b.Key})";
}

/// <summary>- ~ ! and the shortenings s8, u8, s16, u16.</summary>
public sealed class UnEx(string op, Ex a) : Ex
{
    public string Op => op;
    public Ex A => a;
    public override IEnumerable<Ex> Parts { get { yield return a; } }
    protected override Ex With(Ex[] p) => new UnEx(op, p[0]);
    public override string Key => $"({op} {a.Key})";
}

public sealed class ChooseEx(Ex c, Ex a, Ex b) : Ex
{
    public Ex C => c;
    public Ex A => a;
    public Ex B => b;
    public override IEnumerable<Ex> Parts { get { yield return c; yield return a; yield return b; } }
    protected override Ex With(Ex[] p) => new ChooseEx(p[0], p[1], p[2]);
    public override string Key => $"({c.Key}?{a.Key}:{b.Key})";
}

/// <summary>A calculation C has no sign for, like "count leading zeros". It doesn't change anything.</summary>
public sealed class FnEx(string name, params Ex[] args) : Ex
{
    public string Name => name;
    public override IEnumerable<Ex> Parts => args;
    protected override Ex With(Ex[] p) => new FnEx(name, p);
    public override string Key => $"{name}({string.Join(",", args.Select(x => x.Key))})";
}

/// <summary>A call: to a known address, to an address that's worked out (the first part), or to something special by name.</summary>
public sealed class CallEx(uint target, string? special, bool indirect, params Ex[] parts) : Ex
{
    public uint Target => target;
    public string? Special => special;
    public bool Indirect => indirect;
    public IEnumerable<Ex> Args => indirect ? parts.Skip(1) : parts;
    public override IEnumerable<Ex> Parts => parts;
    protected override Ex With(Ex[] p) =>
        indirect && p[0] is ConstEx c ? new CallEx(c.V & ~1u, null, false, p.Skip(1).ToArray()) : new CallEx(target, special, indirect, p);
    public override string Key => $"call{target:X}{special}({string.Join(",", parts.Select(x => x.Key))})";
}

// ================================================================ statements

/// <summary>A step: var = value, a store to memory, or a call whose answer isn't used.</summary>
public sealed class PStmt
{
    public uint Address;
    /// <summary>Register number while translating; <see cref="Var"/> afterwards. -1: no variable is set.</summary>
    public int Reg = -1;
    public PVar? Var;
    /// <summary>For stores: where to, and how many bytes.</summary>
    public Ex? At;
    public int Bytes;
    public Ex Value = null!;
    /// <summary>For a register a call leaves with an unknown value.</summary>
    public bool Clobber;
    public bool Dead;

    public bool IsStore => At != null;
    public bool SetsVar => !IsStore && (Reg >= 0 || Var != null);
    public bool IsDo => !IsStore && Reg < 0 && Var == null;
    public bool HasEffect => IsStore || Value.Has<CallEx>();
    public IEnumerable<Ex> Expressions { get { if (At != null) yield return At; yield return Value; } }
    public void Replace(Func<Ex, Ex> f) { if (At != null) At = At.Map(f); Value = Value.Map(f); }
    public int Size => (At?.Size ?? 0) + Value.Size;
}

// The finished program text, as a tree.
public abstract class PNode { public uint Address; }
public sealed class PDo(PStmt s) : PNode { public PStmt S => s; }
public sealed class PIf : PNode { public Ex C = null!; public List<PNode> Then = new(), Else = new(); }
public enum LoopKind { Forever, While, DoWhile, For }
public sealed class PLoop : PNode { public LoopKind Kind; public Ex? C; public List<PNode> Body = new(); public PStmt? First, Step; }
public sealed class PSwitch : PNode { public Ex Value = null!; public List<(List<int> Cases, List<PNode> Body)> Cases = new(); public List<PNode>? Default; }
public sealed class PReturn : PNode { public Ex? Value; }
public sealed class PBreak : PNode { }
public sealed class PContinue : PNode { }
public sealed class PLabel : PNode { public int Id; }
public sealed class PGoto : PNode { public int Id; }

// ================================================================ calculating and simplifying

public static class PseudoMath
{
    /// <summary>Works out a calculation exactly like the processor does. Null if it isn't known.</summary>
    public static uint? Bin(string op, uint a, uint b) => op switch
    {
        "+" => a + b, "-" => a - b, "*" => a * b, "&" => a & b, "|" => a | b, "^" => a ^ b,
        "<<" => (b & 255) < 32 ? a << (int)(b & 255) : 0,
        ">>>" => (b & 255) < 32 ? a >> (int)(b & 255) : 0,
        ">>" => (uint)((int)a >> (int)Math.Min(b & 255, 31)),
        "/" => b == 0 ? (uint)((int)a < 0 ? -1 : 1) : (a == 0x80000000 && b == uint.MaxValue) ? a : (uint)((int)a / (int)b),
        "%" => b == 0 ? a : (a == 0x80000000 && b == uint.MaxValue) ? 0 : (uint)((int)a % (int)b),
        "==" => a == b ? 1u : 0, "!=" => a != b ? 1u : 0,
        "<" => (int)a < (int)b ? 1u : 0, "<=" => (int)a <= (int)b ? 1u : 0, ">" => (int)a > (int)b ? 1u : 0, ">=" => (int)a >= (int)b ? 1u : 0,
        "<u" => a < b ? 1u : 0, "<=u" => a <= b ? 1u : 0, ">u" => a > b ? 1u : 0, ">=u" => a >= b ? 1u : 0,
        "&&" => a != 0 && b != 0 ? 1u : 0, "||" => a != 0 || b != 0 ? 1u : 0,
        _ => null,
    };

    public static uint? Un(string op, uint a) => op switch
    {
        "-" => 0 - a, "~" => ~a, "!" => a == 0 ? 1u : 0,
        "s8" => (uint)(sbyte)a, "u8" => (byte)a, "s16" => (uint)(short)a, "u16" => (ushort)a,
        _ => null,
    };

    static uint SatAdd(long v) => (uint)(int)Math.Clamp(v, int.MinValue, int.MaxValue);

    public static uint? Fn(string name, uint[] x)
    {
        static uint Over(uint a, uint b, uint r, bool sub) => ((sub ? (a ^ b) & (a ^ r) : ~(a ^ b) & (a ^ r)) >> 31);
        switch (name)
        {
            case "mulhi_u": return (uint)((ulong)x[0] * x[1] >> 32);
            case "mulhi_s": return (uint)((long)(int)x[0] * (int)x[1] >> 32);
            case "muladd_lo": return x[0] * x[1] + x[2];
            case "muladd_hi_u": return (uint)((ulong)x[0] * x[1] + ((ulong)x[3] << 32 | x[2]) >> 32);
            case "muladd_hi_s": return (uint)((ulong)((long)(int)x[0] * (int)x[1]) + ((ulong)x[3] << 32 | x[2]) >> 32);
            case "mul_shift16": return (uint)((long)(int)x[0] * (int)x[1] >> 16);
            case "leading_zeros": return (uint)BitOperations.LeadingZeroCount(x[0]);
            case "fixmul": return (uint)((long)(int)x[0] * (int)x[1] >> 12);
            case "abs": return (int)x[0] < 0 ? 0 - x[0] : x[0];
            case "rotate_right": return BitOperations.RotateRight(x[0], (int)(x[1] & 31));
            case "rotate_carry": return x[0] >> 1 | x[1] << 31;
            case "add_overflow": return Over(x[0], x[1], x[0] + x[1], false);
            case "sub_overflow": return Over(x[0], x[1], x[0] - x[1], true);
            case "adc_carry": return (ulong)x[0] + x[1] + x[2] > uint.MaxValue ? 1u : 0;
            case "adc_overflow": return Over(x[0], x[1], x[0] + x[1] + x[2], false);
            case "sbc_carry": return (ulong)x[0] >= (ulong)x[1] + 1 - x[2] ? 1u : 0;
            case "sbc_overflow": return Over(x[0], x[1], x[0] - x[1] - 1 + x[2], true);
            case "saturated_add": return SatAdd((long)(int)x[0] + (int)x[1]);
            case "saturated_sub": return SatAdd((long)(int)x[0] - (int)x[1]);
            case "saturated_double": return SatAdd(2L * (int)x[0]);
            case "carry_lsl": case "carry_lsr": case "carry_asr": case "carry_ror":
            {
                uint n = x[1] & 255, a = x[0], c = x[2];
                if (n == 0) return c;
                return name switch
                {
                    "carry_lsl" => n <= 32 ? a >> (int)(32 - n) & 1 : 0,
                    "carry_lsr" => n <= 32 ? a >> (int)(n - 1) & 1 : 0,
                    "carry_asr" => n <= 32 ? a >> (int)(n - 1) & 1 : a >> 31,
                    _ => a >> (int)(n - 1 & 31) & 1,
                };
            }
            default: return null;
        }
    }

    static readonly Dictionary<string, string> Opposite = new()
    {
        ["=="] = "!=", ["!="] = "==", ["<"] = ">=", [">="] = "<", [">"] = "<=", ["<="] = ">", ["<u"] = ">=u", [">=u"] = "<u", [">u"] = "<=u", ["<=u"] = ">u",
    };
    static readonly Dictionary<string, string> Swapped = new()
    {
        ["=="] = "==", ["!="] = "!=", ["<"] = ">", [">"] = "<", ["<="] = ">=", [">="] = "<=", ["<u"] = ">u", [">u"] = "<u", ["<=u"] = ">=u", [">=u"] = "<=u",
    };

    /// <summary>The value can only be 0 or 1.</summary>
    public static bool IsYesNo(Ex e) => e switch
    {
        BinEx b => Opposite.ContainsKey(b.Op) || b.Op is "&&" or "||" || (b.Op == "&" && b.B is ConstEx { V: 1 }),
        UnEx u => u.Op == "!",
        ConstEx c => c.V <= 1,
        _ => false,
    };

    public static Ex Not(Ex e)
    {
        if (e is BinEx b)
        {
            if (Opposite.TryGetValue(b.Op, out var o)) return new BinEx(o, b.A, b.B);
            if (b.Op == "&&") return new BinEx("||", Not(b.A), Not(b.B));
            if (b.Op == "||") return new BinEx("&&", Not(b.A), Not(b.B));
        }
        if (e is UnEx { Op: "!" } u) return u.A;
        if (e is ConstEx c) return new ConstEx(c.V == 0 ? 1u : 0);
        return new BinEx("==", e, new ConstEx(0));
    }

    /// <summary>The same question, for use in an "if": x != 0 stays, but (a == b) != 0 becomes a == b.</summary>
    public static Ex Condition(Ex e) => IsYesNo(e) || e is BinEx { Op: "&&" or "||" } ? e : new BinEx("!=", e, new ConstEx(0));

    public static Ex Simplify(Ex e) => e.Map(Step);

    static Ex C(uint v) => new ConstEx(v);

    static Ex Step(Ex e)
    {
        for (int i = 0; i < 6; i++)
        {
            var n = Once(e);
            if (ReferenceEquals(n, e)) return e;
            e = n;
        }
        return e;
    }

    static Ex Once(Ex e)
    {
        switch (e)
        {
            case UnEx u:
                if (u.A is ConstEx uc) return C(Un(u.Op, uc.V)!.Value);
                if (u.Op == "!" ) return Not(u.A);
                if (u.Op == "-" && u.A is UnEx { Op: "-" } nn) return nn.A;
                if (u.Op == "~" && u.A is UnEx { Op: "~" } tt) return tt.A;
                // A value that was already loaded or cut to this size.
                if (u.Op == "u8" && u.A is LoadEx { Bytes: 1, Signed: false } or LoadEx { Bytes: 1, Signed: false }) return u.A;
                if (u.Op == "s8" && u.A is LoadEx { Bytes: 1 } l8) return new LoadEx(1, true, l8.At);
                if (u.Op == "s16" && u.A is LoadEx { Bytes: 2 } l16) return new LoadEx(2, true, l16.At);
                if (u.Op == "u16" && u.A is LoadEx { Bytes: 2, Signed: false }) return u.A;
                if (u.A is UnEx inner && inner.Op == u.Op && u.Op is "s8" or "u8" or "s16" or "u16") return inner;
                return e;
            case FnEx f:
                return f.Parts.All(p => p is ConstEx) && Fn(f.Name, f.Parts.Select(p => ((ConstEx)p).V).ToArray()) is { } fv ? C(fv) : e;
            case ChooseEx ch:
                if (ch.C is ConstEx cc) return cc.V != 0 ? ch.A : ch.B;
                if (ch.A is ConstEx { V: 1 } && ch.B is ConstEx { V: 0 } && IsYesNo(ch.C)) return ch.C;
                if (ch.A is ConstEx { V: 0 } && ch.B is ConstEx { V: 1 }) return Not(ch.C);
                if (ch.A.Same(ch.B) && !ch.C.Has<CallEx>()) return ch.A;
                return e;
            case BinEx b: return Binary(b);
            default: return e;
        }
    }

    static Ex Binary(BinEx e)
    {
        string op = e.Op;
        Ex a = e.A, b = e.B;
        if (a is ConstEx ca && b is ConstEx cb && Bin(op, ca.V, cb.V) is { } v) return C(v);
        // Numbers go on the right.
        if (a is ConstEx && b is not ConstEx)
        {
            if (op is "+" or "*" or "&" or "|" or "^") return new BinEx(op, b, a);
            if (Swapped.TryGetValue(op, out var sw)) return new BinEx(sw, b, a);
            if (op == "-" && ((ConstEx)a).V == 0) return new UnEx("-", b);
        }
        uint? k = (b as ConstEx)?.V;
        var ab = a as BinEx;
        uint? ak = (ab?.B as ConstEx)?.V;
        switch (op)
        {
            case "+":
                if (k == 0) return a;
                if (k != null && ab?.Op == "+" && ak != null) return new BinEx("+", ab.A, C(ak.Value + k.Value));
                if (k != null && a is StackEx st) return new StackEx(st.Offset + (int)k);
                if (b is UnEx { Op: "-" } nb) return new BinEx("-", a, nb.A);
                if (k == null && ab?.Op == "+" && ak != null && b is not ConstEx) return new BinEx("+", new BinEx("+", ab.A, b), ab.B);
                if (b is BinEx { Op: "+", B: ConstEx } bb) return new BinEx("+", new BinEx("+", a, bb.A), bb.B);
                // x + x * 4 = x * 5
                if (Times(a) is { } ta && Times(b) is { } tb && ta.X.Same(tb.X) && !ta.X.Has<CallEx>() && !ta.X.Has<LoadEx>() && ta.X is not ConstEx) return new BinEx("*", ta.X, C(ta.N + tb.N));
                break;
            case "-":
                if (k == 0) return a;
                if (k != null) return new BinEx("+", a, C(0 - k.Value));
                if (b is UnEx { Op: "-" } ns) return new BinEx("+", a, ns.A);
                if (a.Same(b) && !a.Has<CallEx>()) return C(0);
                if (Times(a) is { } sa && Times(b) is { } sb && sa.X.Same(sb.X) && !sa.X.Has<CallEx>() && !sa.X.Has<LoadEx>()) return new BinEx("*", sa.X, C(sa.N - sb.N));
                if (b is BinEx { Op: "+", B: ConstEx bn } bs) return new BinEx("+", new BinEx("-", a, bs.A), C(0 - bn.V));
                break;
            case "*":
                if (k == 0 && !a.Has<CallEx>()) return C(0);
                if (k == 1) return a;
                if (k == uint.MaxValue) return new UnEx("-", a);
                if (k != null && Times(a) is { N: not 1 } tm) return new BinEx("*", tm.X, C(tm.N * k.Value));
                break;
            case "&":
                if (k == 0 && !a.Has<CallEx>()) return C(0);
                if (k == uint.MaxValue) return a;
                if (k == 0xFF) { if (a is LoadEx { Bytes: 1, Signed: false }) return a; if (a is LoadEx { Bytes: 1 } s8) return new LoadEx(1, false, s8.At); }
                if (k == 0xFFFF) { if (a is LoadEx { Signed: false, Bytes: 1 or 2 }) return a; if (a is LoadEx { Bytes: 2 } s16) return new LoadEx(2, false, s16.At); }
                if (k != null && ab?.Op == "&" && ak != null) return new BinEx("&", ab.A, C(ak.Value & k.Value));
                if (k == 1 && IsYesNo(a)) return a;
                break;
            case "|" or "^":
                if (k == 0) return a;
                // The two halves of a long multiplication, put together 12 bits down: how DS games multiply numbers with a fraction.
                if (op == "|" && (Fraction(a, b) ?? Fraction(b, a)) is { } fix) return fix;
                if (op == "^" && k == uint.MaxValue) return new UnEx("~", a);
                if (k != null && ab != null && ab.Op == op && ak != null) return new BinEx(op, ab.A, C(Bin(op, ak.Value, k.Value)!.Value));
                break;
            case "<<":
                if (k == 0) return a;
                if (k != null && ab?.Op == "<<" && ak != null && ak + k < 32) return new BinEx("<<", ab.A, C(ak.Value + k.Value));
                if (k is < 32 && ab?.Op == "*" && ak != null) return new BinEx("*", ab.A, C(ak.Value << (int)k));
                break;
            case ">>" or ">>>":
                if (k == 0) return a;
                // (x << 24) >> 24 cuts a number to 8 bits.
                if (ab?.Op == "<<" && ak != null && ak == k)
                {
                    if (op == ">>" && k == 24) return new UnEx("s8", ab.A);
                    if (op == ">>" && k == 16) return new UnEx("s16", ab.A);
                    if (op == ">>>" && k < 32) return k == 24 ? new BinEx("&", ab.A, C(0xFF)) : k == 16 ? new BinEx("&", ab.A, C(0xFFFF)) : new BinEx("&", ab.A, C(uint.MaxValue >> (int)k));
                }
                // (x << 16) >> 24 takes out bits in the middle.
                if (op == ">>>" && ab?.Op == "<<" && ak is < 32 && k is < 32 && k > ak)
                    return new BinEx("&", new BinEx(">>>", ab.A, C(k.Value - ak.Value)), C(uint.MaxValue >> (int)k));
                if (ab != null && ab.Op == op && ak != null && k != null && ak + k < 32) return new BinEx(op, ab.A, C(ak.Value + k.Value));
                break;
            case "==" or "!=":
                if (k == 0 && IsYesNo(a)) return op == "!=" ? a : Not(a);
                if (k == 1 && IsYesNo(a)) return op == "==" ? a : Not(a);
                if (k != null && ab?.Op == "+" && ak != null) return new BinEx(op, ab.A, C(k.Value - ak.Value));
                if (k == 0 && ab?.Op is "-" or "^") return new BinEx(op, ab.A, ab.B);
                if (k == 0 && a is UnEx { Op: "-" } z) return new BinEx(op, z.A, b);
                if (k == 0 && ab?.Op == "<<" && ak is > 0 and < 32) return new BinEx(op, new BinEx("&", ab.A, C(uint.MaxValue >> (int)ak)), b);
                break;
            case "<" or ">=":
                // The top bit moved to the sign: (x << n) < 0 asks about one bit.
                if (k == 0 && ab?.Op == "<<" && ak is > 0 and < 32) return new BinEx(op == "<" ? "!=" : "==", new BinEx("&", ab.A, C(0x80000000u >> (int)ak)), C(0));
                break;
            case ">=u":
                if (k == 0) return C(1);
                break;
            case "<u":
                if (k == 0) return C(0);
                if (k == 1) return new BinEx("==", a, C(0));
                break;
            case "<=u":
                if (k == 0) return new BinEx("==", a, C(0));
                break;
            case ">u":
                if (k == 0) return new BinEx("!=", a, C(0));
                break;
            case "&&":
                if (a is ConstEx la) return la.V == 0 ? C(0) : Condition(b);
                break;
            case "||":
                if (a is ConstEx lo) return lo.V != 0 ? C(1) : Condition(b);
                break;
        }
        return e;
    }

    static Ex? Fraction(Ex low, Ex high) =>
        low is BinEx { Op: ">>>", A: BinEx { Op: "*" } m, B: ConstEx { V: 12 } } && high is BinEx { Op: "<<", A: FnEx { Name: "mulhi_s" } h, B: ConstEx { V: 20 } } &&
        h.Parts.ToArray() is [var x, var y] && ((x.Same(m.A) && y.Same(m.B)) || (x.Same(m.B) && y.Same(m.A))) && !m.Has<CallEx>() ? new FnEx("fixmul", x, y) : null;

    /// <summary>x * n, x &lt;&lt; n, or plain x.</summary>
    static (Ex X, uint N)? Times(Ex e) => e switch
    {
        BinEx { Op: "*", B: ConstEx c } m => (m.A, c.V),
        BinEx { Op: "<<", B: ConstEx { V: < 32 } c } s => (s.A, 1u << (int)c.V),
        ConstEx => null,
        _ => (e, 1),
    };
}
