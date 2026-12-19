using System.Globalization;
using System.Text;

namespace NitroBlocks.Nds.Code;

public enum SpanKind { Function, Data, Register, Variable, Text, Note, Warning, Address }

/// <summary>A part of the written text that means something: a function name, a variable, a piece of data.</summary>
public sealed record CodeSpan(int Start, int Length, SpanKind Kind, uint Address, string? Name);

/// <summary>Text with the meaning of its parts, and which instruction every line comes from.</summary>
public sealed class CodeText
{
    public string Text = "";
    public List<CodeSpan> Spans = new();
    /// <summary>For every line: the address of its instruction, or 0.</summary>
    public List<uint> Lines = new();
    /// <summary>More instructions that are written on a line: the parts of a "for".</summary>
    public Dictionary<uint, uint> Also = new();

    /// <summary>The line (by its address) an instruction's work is written on.</summary>
    public uint? Covering(uint a)
    {
        uint best = uint.MaxValue;
        foreach (uint x in Lines) if (x >= a && x < best) best = x;
        uint? also = null;
        foreach (var (x, line) in Also) if (x >= a && x < best) { best = x; also = line; }
        return also ?? (best == uint.MaxValue ? null : best);
    }

    public CodeSpan? SpanAt(int offset)
    {
        foreach (var s in Spans) if (offset >= s.Start && offset < s.Start + s.Length) return s;
        return null;
    }
}

/// <summary>Where names come from: the user's own, the hardware list, or made up from the address.</summary>
public interface ICodeNames
{
    string FunctionName(uint address);
    /// <summary>A name for a piece of data, or null to write the number.</summary>
    string? DataName(uint address);
    /// <summary>The text stored at an address, or null.</summary>
    string? TextAt(uint address);
    bool IsFunction(uint address);
    string? VariableName(uint function, string name);
    string? Note(uint address);
    bool Arm9 { get; }
}

public sealed class CodeWriter
{
    readonly StringBuilder _s = new();
    readonly CodeText _t = new();
    uint _line;

    public int Length => _s.Length;
    public CodeWriter Add(string s) { _s.Append(s); return this; }
    public void Span(string s, SpanKind k, uint address, string? name = null) { _t.Spans.Add(new(_s.Length, s.Length, k, address, name)); _s.Append(s); }
    public void Also(uint address, uint line) => _t.Also.TryAdd(address, line);
    public void At(uint address) { if (_line == 0) _line = address; }
    public void Line() { _s.Append('\n'); _t.Lines.Add(_line); _line = 0; }
    public CodeText Done() { _t.Text = _s.ToString(); if (_line != 0) _t.Lines.Add(_line); return _t; }
}

/// <summary>Writes a <see cref="PseudoFunction"/> as C-like text.</summary>
public sealed class PseudoWriter(ICodeNames names, PseudoFunction f)
{
    readonly CodeWriter w = new();
    int _depth;

    public CodeText Write()
    {
        foreach (var warning in f.Warnings) { w.Span("// " + warning, SpanKind.Warning, f.Address); w.Line(); }
        if (names.Note(f.Address) is { } note) foreach (var l in note.Split('\n')) { w.Span("// " + l.TrimEnd(), SpanKind.Note, f.Address); w.Line(); }
        w.At(f.Address);
        w.Add(f.Returns ? "int " : "void ");
        w.Span(names.FunctionName(f.Address), SpanKind.Function, f.Address);
        w.Add("(");
        for (int i = 0; i < f.Args.Count; i++) { w.Add(i > 0 ? ", int " : "int "); Var(f.Args[i]); }
        w.Add(")"); w.Line();
        w.Add("{"); w.Line();
        _depth = 1;
        if (f.Locals.Count > 0)
        {
            var shown = f.Locals.Where(v => !f.Args.Contains(v)).ToList();
            for (int i = 0; i < shown.Count; i += 10)
            {
                Indent(); w.Add("int ");
                for (int k = i; k < Math.Min(i + 10, shown.Count); k++) { if (k > i) w.Add(", "); Var(shown[k]); }
                w.Add(";"); w.Line();
            }
            if (shown.Count > 0) w.Line();
        }
        var body = f.Body;
        // "return;" at the very end says nothing.
        if (body.Count > 0 && body[^1] is PReturn { Value: null }) body = body.Take(body.Count - 1).ToList();
        Nodes(body);
        w.Add("}"); w.Line();
        return w.Done();
    }

    void Indent() => w.Add(new string(' ', _depth * 4));

    void Nodes(List<PNode> l) { foreach (var n in l) Node(n); }

    void Block(List<PNode> l)
    {
        Indent(); w.Add("{"); w.Line();
        _depth++;
        Nodes(l);
        _depth--;
        Indent(); w.Add("}"); w.Line();
    }

    /// <summary>One short step goes on its own line without braces.</summary>
    void Body(List<PNode> l)
    {
        if (l.Count == 1 && l[0] is PDo or PReturn or PBreak or PContinue or PGoto && NoteAt(l[0].Address) == null) { _depth++; Node(l[0]); _depth--; }
        else Block(l);
    }

    string? NoteAt(uint a) => a == f.Address ? null : names.Note(a);

    readonly HashSet<uint> _noted = new();

    void Node(PNode n)
    {
        if (NoteAt(n.Address) is { } note && _noted.Add(n.Address))
            foreach (var l in note.Split('\n')) { Indent(); w.At(n.Address); w.Span("// " + l.TrimEnd(), SpanKind.Note, n.Address); w.Line(); }
        switch (n)
        {
            case PDo d: Indent(); w.At(n.Address); Step(d.S); w.Add(";"); w.Line(); break;
            case PReturn r:
                Indent(); w.At(n.Address); w.Add("return");
                if (r.Value != null) { w.Add(" "); Expr(r.Value, 0); }
                w.Add(";"); w.Line();
                break;
            case PBreak: Indent(); w.At(n.Address); w.Add("break;"); w.Line(); break;
            case PContinue: Indent(); w.At(n.Address); w.Add("continue;"); w.Line(); break;
            case PGoto g: Indent(); w.At(n.Address); w.Add($"goto label{g.Id};"); w.Line(); break;
            case PLabel l: w.Add(new string(' ', Math.Max(0, _depth * 4 - 2))).Add($"label{l.Id}:"); w.Line(); break;
            case PIf i: Indent(); If(i); break;
            case PLoop p: Loop(p); break;
            case PSwitch s: Switch(s); break;
        }
    }

    void If(PIf i)
    {
        w.At(i.Address); w.Add("if ("); Cond(i.C); w.Add(")"); w.Line();
        Body(i.Then);
        if (i.Else.Count == 0) return;
        Indent();
        if (i.Else is [PIf next] && NoteAt(next.Address) == null) { w.Add("else "); If(next); return; }
        w.Add("else"); w.Line();
        Body(i.Else);
    }

    void Loop(PLoop p)
    {
        Indent(); w.At(p.Address);
        switch (p.Kind)
        {
            case LoopKind.DoWhile:
                w.Add("do"); w.Line();
                Block(p.Body);
                Indent(); w.Add("while ("); Cond(p.C!); w.Add(");"); w.Line();
                return;
            case LoopKind.While: w.Add("while ("); Cond(p.C!); w.Add(")"); break;
            case LoopKind.For: w.Also(p.First!.Address, p.Address); w.Also(p.Step!.Address, p.Address); w.Add("for ("); Step(p.First!); w.Add("; "); Cond(p.C!); w.Add("; "); Step(p.Step!); w.Add(")"); break;
            default: w.Add("while (true)"); break;
        }
        if (p.Body.Count == 0) { w.Add(" { }"); w.Line(); return; }
        w.Line();
        Body(p.Body);
    }

    void Switch(PSwitch s)
    {
        Indent(); w.At(s.Address); w.Add("switch ("); Expr(s.Value, 0); w.Add(")"); w.Line();
        Indent(); w.Add("{"); w.Line();
        _depth++;
        void Case(List<PNode> body)
        {
            _depth++;
            Nodes(body);
            if (body.Count == 0 || body[^1] is not (PReturn or PGoto or PContinue)) { Indent(); w.Add("break;"); w.Line(); }
            _depth--;
        }
        foreach (var (cases, body) in s.Cases)
        {
            foreach (int c in cases) { Indent(); w.Add($"case {c}:"); w.Line(); }
            Case(body);
        }
        if (s.Default != null) { Indent(); w.Add("default:"); w.Line(); Case(s.Default); }
        _depth--;
        Indent(); w.Add("}"); w.Line();
    }

    void Step(PStmt s)
    {
        if (s is { IsStore: true, Value: BinEx { Op: "+" or "|" or "&" or "^" or "*", A: LoadEx old } same } && old.Bytes == s.Bytes && old.At.Same(s.At!))
        {
            Memory(s.At!, s.Bytes, false);
            bool minus = same.Op == "+" && same.B is ConstEx { V: > 0x80000000 };
            w.Add($" {(minus ? "-" : same.Op)}= ");
            Expr(minus ? new ConstEx(0 - ((ConstEx)same.B).V) : same.B, 0, same.Op is "&" or "|" or "^");
            return;
        }
        if (s.IsStore) { Memory(s.At!, s.Bytes, false); w.Add(" = "); Expr(s.Value, 0, HexFor(s.At!)); return; }
        if (s.Var != null)
        {
            Var(s.Var);
            // x = x + 1 is x += 1.
            if (s.Value is BinEx { Op: "+" or "-" or "*" or "&" or "|" or "^" or "<<" or ">>" } b && b.A is VarEx a && a.Var == s.Var)
            {
                var right = b.B;
                string op = b.Op;
                if (op == "+" && right is ConstEx { V: >= 0x80000000 } neg && neg.V != 0x80000000) { op = "-"; right = new ConstEx(0 - neg.V); }
                w.Add($" {op}= "); Expr(right, 0, op is "&" or "|" or "^");
                return;
            }
            w.Add(" = ");
        }
        Expr(s.Value, 0);
    }

    /// <summary>Values for hardware registers are easier to read in hex.</summary>
    static bool HexFor(Ex at) => at is ConstEx { V: >= 0x04000000 and < 0x08000000 };

    void Var(PVar v) => w.Span(names.VariableName(f.Address, v.Name) ?? v.Name, SpanKind.Variable, f.Address, v.Name);

    void Cond(Ex e) => Expr(e, 0);

    static int Level(string op) => op switch
    {
        "||" => 1, "&&" => 2, "|" => 3, "^" => 4, "&" => 5, "==" or "!=" => 6, "<" or "<=" or ">" or ">=" or "<u" or "<=u" or ">u" or ">=u" => 7, "<<" or ">>" or ">>>" => 8, "+" or "-" => 9, _ => 10,
    };

    void Number(uint v, bool hex)
    {
        if (names.IsFunction(v) && v >= 0x01FF8000) { w.Span(names.FunctionName(v), SpanKind.Function, v); return; }
        if ((v & 1) != 0 && v >= 0x01FF8000 && names.IsFunction(v & ~1u)) { w.Span(names.FunctionName(v & ~1u), SpanKind.Function, v & ~1u); return; }
        if (names.TextAt(v) is { } t) { w.Span(Quote(t), SpanKind.Text, v); return; }
        if (names.DataName(v) is { } d) { w.Span("&" + d, HardwareRegisters.Find(v, names.Arm9) != null ? SpanKind.Register : SpanKind.Data, v, d); return; }
        w.Add(Plain(v, hex));
    }

    public static string Plain(uint v, bool hex)
    {
        int i = (int)v;
        if (hex) return v < 10 ? v.ToString() : "0x" + v.ToString("X");
        if (i is > -4096 and < 4096 || (i % 1000 == 0 && i is > -10000000 and < 10000000)) return i.ToString(CultureInfo.InvariantCulture);
        return "0x" + v.ToString("X");
    }

    public static string Quote(string t)
    {
        var s = new StringBuilder("\"");
        foreach (char c in t.Length > 80 ? t[..80] : t) s.Append(c switch { '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", '"' => "\\\"", '\\' => "\\\\", < ' ' => "?", _ => c.ToString() });
        return s.Append(t.Length > 80 ? "…\"" : "\"").ToString();
    }

    static string Type(int bytes, bool signed) => bytes switch { 1 => signed ? "s8" : "u8", 2 => signed ? "s16" : "u16", _ => "int" };

    void Memory(Ex at, int bytes, bool signed)
    {
        if (at is ConstEx c)
        {
            if (HardwareRegisters.Find(c.V, names.Arm9) is { } reg) { w.Span(reg.Name, SpanKind.Register, c.V, reg.Name); return; }
            if (names.DataName(c.V) is { } d)
            {
                if (bytes != 4) w.Add($"*({Type(bytes, signed)}*)&");
                w.Span(d, SpanKind.Data, c.V, d);
                return;
            }
        }
        if (Array(at, bytes) is { } ar)
        {
            string? n = names.DataName(ar.Base);
            if (n != null && bytes == 4) w.Span(n, SpanKind.Data, ar.Base, n);
            else { w.Add($"(({Type(bytes, signed)}*)"); if (n != null) w.Span(n, SpanKind.Data, ar.Base, n); else w.Add(Plain(ar.Base, true)); w.Add(")"); }
            w.Add("["); Expr(ar.Index, 0); w.Add("]");
            return;
        }
        if (at is StackEx s)
        {
            if (bytes != 4) w.Add($"*({Type(bytes, signed)}*)&");
            w.Add(Local(s.Offset));
            return;
        }
        w.Add($"*({Type(bytes, signed)}*)");
        Expr(at, 11);
    }

    /// <summary>Number i * size + a fixed address is an array.</summary>
    static (uint Base, Ex Index)? Array(Ex at, int bytes)
    {
        if (at is not BinEx { Op: "+", B: ConstEx { V: >= 0x01FF8000 and < 0x10000000 } b } sum) return null;
        if (bytes == 1) return (b.V, sum.A);
        uint off = 0;
        var i = sum.A;
        if (i is BinEx { Op: "<<", B: ConstEx { V: < 32 } s } shift && 1u << (int)s.V is var by && by >= bytes) return (b.V + off, by == bytes ? shift.A : new BinEx("*", shift.A, new ConstEx(by / (uint)bytes)));
        if (i is BinEx { Op: "*", B: ConstEx m } mul && m.V % bytes == 0) return (b.V, m.V == bytes ? mul.A : new BinEx("*", mul.A, new ConstEx(m.V / (uint)bytes)));
        return null;
    }

    static string Local(int offset) => offset < 0 ? "local_" + (-offset).ToString("X") : "stack_arg_" + offset.ToString("X");

    void Expr(Ex e, int outer, bool hex = false)
    {
        switch (e)
        {
            case ConstEx c:
                if (outer > 9 && (int)c.V is < 0 and > -4096 && !hex) { w.Add("("); Number(c.V, hex); w.Add(")"); } else Number(c.V, hex);
                break;
            case VarEx v: Var(v.Var!); break;
            case StackEx s: w.Add("&" + Local(s.Offset)); break;
            case LoadEx l: Memory(l.At, l.Bytes, l.Signed); break;
            case UnEx u:
                if (u.Op is "s8" or "u8" or "s16" or "u16") w.Add($"({u.Op})"); else w.Add(u.Op);
                Expr(u.A, 11, u.Op == "~");
                break;
            case ChooseEx ch:
                if (outer > 0) w.Add("(");
                Expr(ch.C, 1); w.Add(" ? "); Expr(ch.A, 1); w.Add(" : "); Expr(ch.B, 1);
                if (outer > 0) w.Add(")");
                break;
            case BinEx b: Binary(b, outer); break;
            case FnEx f: w.Add(f.Name + "("); List(f.Parts); w.Add(")"); break;
            case CallEx k:
                if (k.Special != null) w.Add(k.Special);
                else if (k.Indirect) { w.Add("(*"); Expr(k.Parts.First(), 11); w.Add(")"); }
                else w.Span(names.FunctionName(k.Target), SpanKind.Function, k.Target);
                w.Add("("); List(k.Args); w.Add(")");
                break;
        }
    }

    void List(IEnumerable<Ex> l) { bool first = true; foreach (var e in l) { if (!first) w.Add(", "); first = false; Expr(e, 0); } }

    void Binary(BinEx b, int outer)
    {
        int level = Level(b.Op);
        bool bits = b.Op is "&" or "|" or "^";
        // C reads a & b == c in a surprising way, so always use brackets there, and between different bit signs.
        bool brackets = outer > level || (bits && outer is > 0 and not 11 && outer != level && outer > 2) || (b.Op is "<<" or ">>" or ">>>" && outer is > 2 and not 8);
        // x << 2 inside a sum is an array step: x * 4.
        if (b.Op == "<<" && outer == 9 && b.B is ConstEx { V: <= 6 } sh) { Expr(b.A, 10); w.Add($" * {1 << (int)sh.V}"); return; }
        if (brackets) w.Add("(");
        bool unsigned = b.Op.EndsWith('u') || b.Op == ">>>";
        string op = unsigned ? b.Op == ">>>" ? ">>" : b.Op[..^1] : b.Op;
        var right = b.B;
        bool hex = bits || (b.Op is "==" or "!=" && b.A is BinEx { Op: "&" });
        if (b.Op == "+" && right is ConstEx { V: > 0x80000000 } neg && 0 - neg.V < 0x1000000) { op = "-"; right = new ConstEx(0 - neg.V); }
        // x << 2 inside a sum is an array step: x * 4.
        if (unsigned) { w.Add("(u32)"); Expr(b.A, 11); } else Expr(b.A, level, hex);
        w.Add($" {op} ");
        Expr(right, level <= 2 ? level : level + 1, hex);
        if (brackets) w.Add(")");
    }
}
