using System.Globalization;
using System.Text;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Nds.Code;

/// <summary>A place where a function calls another one: the address it comes back to, how many of its variables have a value there,
/// how many half-finished results wait on the stack, and the line in the source.</summary>
public sealed record CallSite(uint Return, string Callee, int Locals, int Waiting, int Line);

/// <summary>How a compiled function uses the stack: its first variables are in registers, the others under the frame pointer.</summary>
public sealed record FunctionInfo(string Name, uint Address, int Registers, int OnStack) { public List<CallSite> Calls { get; } = new(); }

/// <summary>Where everything in a program is. With this a running script can be moved into a changed version of the program.</summary>
public sealed record CodeMap(Dictionary<string, FunctionInfo> Functions, Dictionary<string, (uint Address, int Bytes)> Variables, Dictionary<string, (uint Address, int Bytes)> Data);

public sealed class CodeError : Exception
{
    public int Line { get; }
    public CodeError(int line, string message) : base($"Line {line}: {message}") => Line = line;
}

/// <summary>
/// "Nitro code": a tiny C-like language that compiles straight to ARM machine code. Everything is a 32-bit int.
/// <code>
/// const SIZE = 4;          int score;         int table[100];      byte text[32];     half map[768];
/// int add(int a, int b) { return a + b; }
/// </code>
/// p[i] reads the i-th int at address p (p can be a global array, a data block or any variable). r8/r16/r32 and w8/w16/w32
/// access memory directly; 1.5 is a 20.12 fixed-point number and fmul(a, b) multiplies two of them; call(f, ...) calls through an address.
/// </summary>
public sealed class NitroC
{
    // ================================================================ syntax tree

    abstract record Node(int Line);
    sealed record Num(int Line, int Value) : Node(Line);
    sealed record Str(int Line, string Value) : Node(Line);
    sealed record Name(int Line, string Id) : Node(Line);
    sealed record Index(int Line, Node Base, Node At) : Node(Line);
    sealed record Un(int Line, string Op, Node A) : Node(Line);
    sealed record Bin(int Line, string Op, Node A, Node B) : Node(Line);
    sealed record Cond3(int Line, Node C, Node A, Node B) : Node(Line);
    sealed record Call(int Line, string Id, List<Node> Args) : Node(Line);

    sealed record SBlock(int Line, List<Node> Body) : Node(Line);
    sealed record SLocal(int Line, string Id, Node? Init) : Node(Line);
    sealed record SAssign(int Line, Node Target, Node Value) : Node(Line);
    sealed record SIf(int Line, Node C, Node Then, Node? Else) : Node(Line);
    sealed record SLoop(int Line, Node? C, Node Body, Node? Step, bool TestLast) : Node(Line);
    sealed record SReturn(int Line, Node? Value) : Node(Line);
    sealed record SJump(int Line, bool Break) : Node(Line);

    sealed record Func(int Line, string Id, List<string> Params, SBlock Body);
    enum Elem { Word, Half, Byte }
    sealed record Global(string Id, int Count, bool IsArray, Elem Elem, uint Address);

    // ================================================================ state

    readonly bool _arm9;
    readonly uint _bssStart;
    uint _bss;
    readonly Dictionary<string, int> _consts = new();
    readonly Dictionary<string, Global> _globals = new();
    readonly Dictionary<string, Func> _funcs = new();
    readonly Dictionary<string, Label> _labels = new();
    readonly Dictionary<string, (Action<ArmAsm, Func<string, Label>> Emit, int Args)> _asm = new();
    readonly Dictionary<string, (Label Label, byte[] Bytes)> _data = new();
    readonly Dictionary<string, Label> _strings = new();
    readonly List<(string Id, Node Value)> _inits = new();

    public NitroC(bool arm9, uint bssAddress)
    {
        _arm9 = arm9;
        _bssStart = _bss = bssAddress;
        _globals["__xarg"] = new Global("__xarg", 8, true, Elem.Word, _bss);
        _bss += 32;
        Asm("__div", 2, DivideCode);
        Asm("__mod", 2, (a, find) => { a.Push(4, ArmAsm.LR); a.Bl(find("__div")); a.Mov(0, Op2.R(1)); a.Pop(4, ArmAsm.PC); });
    }

    public uint BssStart => _bssStart;
    public uint BssEnd => _bss;

    /// <summary>Adds a function written directly in machine code.</summary>
    public void Asm(string name, int args, Action<ArmAsm, Func<string, Label>> emit) { _asm[name] = (emit, args); _labels[name] = new Label(name); }

    /// <summary>Adds a block of data the program can use by name (its value is the address).</summary>
    public void Data(string name, byte[] bytes) => _data[name] = (new Label(name), bytes);

    public void Const(string name, int value) => _consts[name] = value;

    /// <summary>r0 / r1 → r0 quotient, r1 remainder. Dividing by zero gives 0.</summary>
    void DivideCode(ArmAsm a, Func<string, Label> find)
    {
        var ok = new Label();
        a.Cmp(1, 0);
        a.B(ok, Cond.NE);
        a.Mov(0, 0);
        a.Ret();
        a.Mark(ok);
        if (!_arm9) { a.Swi(9); a.Ret(); return; }
        a.LoadConst(2, 0x04000280);
        a.Mov(3, 0);
        a.Str(3, 2, 0);
        a.Str(0, 2, 0x10);
        a.Str(1, 2, 0x18);
        a.Str(3, 2, 0x1C);
        var wait = a.Here();
        a.Ldrh(3, 2, 0);
        a.Tst(3, 0x8000);
        a.B(wait, Cond.NE);
        a.Ldr(0, 2, 0x20);
        a.Ldr(1, 2, 0x28);
        a.Ret();
    }

    // ================================================================ reading the text

    enum T { End, Num, Id, Str, Op }
    readonly record struct Tok(T Kind, string Text, int Value, int Line);
    List<Tok> _t = new();
    int _p;

    static readonly string[] Ops =
    {
        ">>>=", "<<=", ">>=", ">>>", "&&", "||", "==", "!=", "<=", ">=", "<<", ">>", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "++", "--",
        "+", "-", "*", "/", "%", "&", "|", "^", "~", "!", "<", ">", "=", "?", ":", ";", ",", "(", ")", "{", "}", "[", "]",
    };

    static List<Tok> Scan(string s)
    {
        var list = new List<Tok>();
        int i = 0, line = 1;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) { if (s[i] == '\n') line++; i++; }
                i += 2;
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int st = i;
                long v;
                if (c == '0' && i + 1 < s.Length && s[i + 1] is 'x' or 'X')
                {
                    i += 2;
                    while (i < s.Length && char.IsAsciiHexDigit(s[i])) i++;
                    v = uint.Parse(s.AsSpan(st + 2, i - st - 2), NumberStyles.HexNumber);
                }
                else
                {
                    while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                    if (i + 1 < s.Length && s[i] == '.' && char.IsAsciiDigit(s[i + 1]))
                    {
                        // 1.5 is a 20.12 fixed-point number.
                        i++;
                        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                        double f = double.Parse(s.AsSpan(st, i - st), CultureInfo.InvariantCulture) * 4096;
                        list.Add(new Tok(T.Num, s[st..i], (int)Math.Clamp(Math.Round(f), int.MinValue, int.MaxValue), line));
                        continue;
                    }
                    if (!long.TryParse(s.AsSpan(st, i - st), out v) || v > uint.MaxValue) throw new CodeError(line, "That number is too big.");
                }
                list.Add(new Tok(T.Num, s[st..i], unchecked((int)(uint)v), line));
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int st = i;
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) i++;
                list.Add(new Tok(T.Id, s[st..i], 0, line));
                continue;
            }
            if (c == '\'' && i + 2 < s.Length && s[i + 2] == '\'') { list.Add(new Tok(T.Num, s.Substring(i, 3), s[i + 1], line)); i += 3; continue; }
            if (c == '"')
            {
                var b = new StringBuilder();
                i++;
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\n') throw new CodeError(line, "Text is missing its closing quote.");
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        i++;
                        b.Append(s[i] switch { 'n' => '\n', 'r' => '\r', _ => s[i] });
                    }
                    else b.Append(s[i]);
                    i++;
                }
                i++;
                list.Add(new Tok(T.Str, b.ToString(), 0, line));
                continue;
            }
            var op = Ops.FirstOrDefault(o => string.CompareOrdinal(s, i, o, 0, o.Length) == 0)
                     ?? throw new CodeError(line, $"Unexpected character '{c}'.");
            list.Add(new Tok(T.Op, op, 0, line));
            i += op.Length;
        }
        list.Add(new Tok(T.End, "", 0, line));
        return list;
    }

    Tok Cur => _t[_p];
    bool Is(string s) => Cur.Kind is T.Op or T.Id && Cur.Text == s;
    bool Eat(string s) { if (!Is(s)) return false; _p++; return true; }
    void Need(string s) { if (!Eat(s)) throw new CodeError(Cur.Line, $"Expected '{s}' but found '{Cur.Text}'."); }
    string Ident() { if (Cur.Kind != T.Id) throw new CodeError(Cur.Line, $"Expected a name but found '{Cur.Text}'."); return _t[_p++].Text; }

    // ================================================================ parsing

    int ConstExpr()
    {
        var n = Expr();
        return n is Num v ? v.Value : throw new CodeError(n.Line, "This must be a fixed number.");
    }

    /// <summary>Adds source code to the program.</summary>
    public void Add(string source)
    {
        _t = Scan(source);
        _p = 0;
        while (Cur.Kind != T.End)
        {
            int line = Cur.Line;
            if (Eat("const"))
            {
                var id = Ident();
                Need("=");
                _consts[id] = ConstExpr();
                Need(";");
                continue;
            }
            var type = Ident();
            if (type is not ("int" or "void" or "byte" or "half")) throw new CodeError(line, $"Expected int, byte, half, void or const but found '{type}'.");
            var name = Ident();
            if (Eat("("))
            {
                var ps = new List<string>();
                while (!Eat(")"))
                {
                    if (ps.Count > 0) Need(",");
                    Need("int");
                    ps.Add(Ident());
                }
                if (ps.Count > 12) throw new CodeError(line, "Too many parameters (12 at most).");
                if (_funcs.ContainsKey(name) || _asm.ContainsKey(name)) throw new CodeError(line, $"There are two functions called {name}.");
                _funcs[name] = new Func(line, name, ps, Block());
                _labels[name] = new Label(name);
                continue;
            }
            var elem = type switch { "byte" => Elem.Byte, "half" => Elem.Half, _ => Elem.Word };
            do
            {
                int count = 1;
                bool arr = Eat("[");
                if (arr) { count = ConstExpr(); Need("]"); }
                if (_globals.ContainsKey(name)) throw new CodeError(line, $"There are two variables called {name}.");
                _globals[name] = new Global(name, count, arr, arr ? elem : Elem.Word, _bss);
                _bss += (uint)((count * (!arr ? 4 : elem switch { Elem.Byte => 1, Elem.Half => 2, _ => 4 }) + 3) & ~3);
                if (Eat("=")) _inits.Add((name, Expr()));
                if (!Eat(",")) break;
                name = Ident();
            } while (true);
            Need(";");
        }
    }

    SBlock Block()
    {
        int line = Cur.Line;
        Need("{");
        var l = new List<Node>();
        while (!Eat("}"))
        {
            if (Cur.Kind == T.End) throw new CodeError(line, "A '{' is never closed.");
            Statement(l);
        }
        return new SBlock(line, l);
    }

    Node One()
    {
        int line = Cur.Line;
        var l = new List<Node>();
        Statement(l);
        return l.Count == 1 && l[0] is not SLocal ? l[0] : new SBlock(line, l);
    }

    void Statement(List<Node> o)
    {
        int line = Cur.Line;
        if (Is("{")) { o.Add(Block()); return; }
        if (Eat(";")) return;
        if (Eat("int"))
        {
            do
            {
                var id = Ident();
                o.Add(new SLocal(line, id, Eat("=") ? Expr() : null));
            } while (Eat(","));
            Need(";");
            return;
        }
        if (Eat("if"))
        {
            Need("("); var c = Expr(); Need(")");
            var then = One();
            o.Add(new SIf(line, c, then, Eat("else") ? One() : null));
            return;
        }
        if (Eat("while")) { Need("("); var c = Expr(); Need(")"); o.Add(new SLoop(line, c, One(), null, false)); return; }
        if (Eat("do")) { var b = One(); Need("while"); Need("("); var c = Expr(); Need(")"); Need(";"); o.Add(new SLoop(line, c, b, null, true)); return; }
        if (Eat("for"))
        {
            var outer = new List<Node>();
            Need("(");
            if (!Eat(";")) Statement2(outer, true);
            Node? c = Is(";") ? null : Expr();
            Need(";");
            var step = new List<Node>();
            if (!Is(")")) Statement2(step, false);
            Need(")");
            outer.Add(new SLoop(line, c, One(), step.Count > 0 ? step[0] : null, false));
            o.Add(new SBlock(line, outer));
            return;
        }
        if (Eat("return")) { o.Add(new SReturn(line, Is(";") ? null : Expr())); Need(";"); return; }
        if (Eat("break")) { Need(";"); o.Add(new SJump(line, true)); return; }
        if (Eat("continue")) { Need(";"); o.Add(new SJump(line, false)); return; }
        Statement2(o, true);
    }

    /// <summary>A declaration, assignment or call (with or without the closing ';').</summary>
    void Statement2(List<Node> o, bool semicolon)
    {
        int line = Cur.Line;
        if (semicolon && Is("int")) { Statement(o); return; }
        var left = Expr();
        if (Cur.Kind == T.Op)
        {
            var op = Cur.Text;
            if (op == "=") { _p++; o.Add(new SAssign(line, Target(left), Expr())); }
            else if (op is "++" or "--") { _p++; o.Add(new SAssign(line, Target(left), new Bin(line, op[..1], left, new Num(line, 1)))); }
            else if (op.Length > 1 && op[^1] == '=' && op is not ("==" or "!=" or "<=" or ">="))
            {
                _p++;
                o.Add(new SAssign(line, Target(left), Fold(new Bin(line, op[..^1], left, Expr()))));
            }
            else if (left is Call) o.Add(left);
            else throw new CodeError(line, "This line does nothing.");
        }
        else throw new CodeError(line, $"Expected ';' but found '{Cur.Text}'.");
        if (semicolon) Need(";");
    }

    static Node Target(Node n) => n is Name or Index ? n : throw new CodeError(n.Line, "Can't store a value here.");

    static readonly string[][] Levels =
    {
        new[] { "||" }, new[] { "&&" }, new[] { "|" }, new[] { "^" }, new[] { "&" }, new[] { "==", "!=" }, new[] { "<", ">", "<=", ">=" },
        new[] { "<<", ">>", ">>>" }, new[] { "+", "-" }, new[] { "*", "/", "%" },
    };

    Node Expr()
    {
        var c = Level(0);
        if (!Is("?")) return c;
        int line = Cur.Line;
        _p++;
        var a = Expr();
        Need(":");
        var b = Expr();
        return c is Num n ? (n.Value != 0 ? a : b) : new Cond3(line, c, a, b);
    }

    Node Level(int l)
    {
        if (l == Levels.Length) return Unary();
        var a = Level(l + 1);
        while (Cur.Kind == T.Op && Levels[l].Contains(Cur.Text))
        {
            int line = Cur.Line;
            var op = _t[_p++].Text;
            a = Fold(new Bin(line, op, a, Level(l + 1)));
        }
        return a;
    }

    Node Unary()
    {
        int line = Cur.Line;
        if (Eat("-")) { var a = Unary(); return a is Num n ? new Num(line, unchecked(-n.Value)) : new Un(line, "-", a); }
        if (Eat("~")) { var a = Unary(); return a is Num n ? new Num(line, ~n.Value) : new Un(line, "~", a); }
        if (Eat("!")) { var a = Unary(); return a is Num n ? new Num(line, n.Value == 0 ? 1 : 0) : new Un(line, "!", a); }
        if (Eat("&")) return new Un(line, "&", new Name(line, Ident()));
        Node e;
        if (Eat("(")) { e = Expr(); Need(")"); }
        else if (Cur.Kind == T.Num) e = new Num(line, _t[_p++].Value);
        else if (Cur.Kind == T.Str) e = new Str(line, _t[_p++].Text);
        else
        {
            var id = Ident();
            if (Eat("("))
            {
                var args = new List<Node>();
                while (!Eat(")")) { if (args.Count > 0) Need(","); args.Add(Expr()); }
                e = new Call(line, id, args);
            }
            else if (_consts.TryGetValue(id, out var v)) e = new Num(line, v);
            else e = new Name(line, id);
        }
        while (Eat("[")) { var at = Expr(); Need("]"); e = new Index(line, e, at); }
        return e;
    }

    static Node Fold(Bin b)
    {
        if (b.B is Num z && z.Value == 0 && b.Op is "+" or "-" or "|" or "<<" or ">>" && b.B is Num { Value: 0 }) return b.A;
        if (b.A is not Num x || b.B is not Num y) return b;
        int p = x.Value, q = y.Value;
        unchecked
        {
            int? r = b.Op switch
            {
                "+" => p + q, "-" => p - q, "*" => p * q, "&" => p & q, "|" => p | q, "^" => p ^ q,
                "/" => q == 0 ? 0 : (int)((long)p / q), "%" => q == 0 ? 0 : (int)((long)p % q),
                "<<" => p << q, ">>" => p >> q, ">>>" => (int)((uint)p >> q),
                "==" => p == q ? 1 : 0, "!=" => p != q ? 1 : 0, "<" => p < q ? 1 : 0, ">" => p > q ? 1 : 0, "<=" => p <= q ? 1 : 0, ">=" => p >= q ? 1 : 0,
                "&&" => p != 0 && q != 0 ? 1 : 0, "||" => p != 0 || q != 0 ? 1 : 0,
                _ => null,
            };
            return r is int v ? new Num(b.Line, v) : b;
        }
    }

    // ================================================================ code generation

    // r0-r3 scratch and arguments, r4-r10 first seven locals, r11 frame pointer (locals after that), r12/lr temporaries.
    const int FirstReg = 4, RegCount = 7, FP = 11, TMP = 12;

    ArmAsm _a = null!;
    int _depth;                 // values pushed on the stack in the middle of a calculation
    FunctionInfo? _info;
    readonly Dictionary<string, FunctionInfo> _infos = new();
    void Push(int r) { _a.Push(r); _depth++; }
    void Pop(int r) { _a.Pop(r); _depth--; }
    readonly List<Dictionary<string, int>> _scopes = new();
    int _slots, _maxSlots;
    Label _ret = null!;
    readonly Stack<(Label Break, Label Continue)> _loops = new();

    /// <summary>Turns everything added so far into machine code. Execution starts at <paramref name="entry"/>, with all variables zero.</summary>
    public byte[] Compile(uint baseAddress, string entry, uint stackTop, Action<ArmAsm>? hardwareSetup = null)
    {
        var a = _a = new ArmAsm(baseAddress);
        hardwareSetup?.Invoke(a);
        // Start-up: stack, clear variables, set starting values, go.
        a.LoadConst(ArmAsm.SP, stackTop);
        a.LoadConst(0, _bssStart);
        a.LoadConst(1, _bss);
        a.Mov(2, 0);
        var clear = a.Here();
        a.Cmp(0, Op2.R(1));
        a.StrPost(2, 0, 4, Cond.CC);
        a.B(clear, Cond.CC);
        _scopes.Clear();
        foreach (var (id, value) in _inits) { GenAssign(new SAssign(value.Line, new Name(value.Line, id), value)); PoolIfFar(); }
        a.Bl(FindFunc(entry, 0));
        var hang = a.Here("hang");
        a.B(hang);
        a.Pool();
        return Rest();
    }

    /// <summary>Code without a start-up part, for adding to another program: what <paramref name="front"/> writes, and the functions it asks for.</summary>
    public byte[] CompileParts(uint baseAddress, Action<ArmAsm, Func<string, Label>> front)
    {
        var a = _a = new ArmAsm(baseAddress);
        front(a, n => FindFunc(n, 0));
        a.Pool();
        return Rest();
    }

    byte[] Rest()
    {
        var a = _a;
        // Only what's used gets compiled in, starting from the entry point.
        var done = new HashSet<string>();
        while (true)
        {
            var next = _used.FirstOrDefault(u => !done.Contains(u));
            if (next == null) break;
            done.Add(next);
            if (_asm.TryGetValue(next, out var asm)) { a.Align(4); a.Mark(_labels[next]); asm.Emit(a, n => FindFunc(n, 0)); a.Pool(); }
            else GenFunc(_funcs[next]);
        }
        a.Align(4);
        foreach (var (text, label) in _strings) { a.Mark(label); a.Bytes(EncodeText(text)); a.Half(0); }
        foreach (var (name, (label, bytes)) in _data)
        {
            if (!_usedData.Contains(name)) continue;
            a.Align(4);
            a.Mark(label);
            a.Bytes(bytes);
        }
        a.Align(4);
        return a.ToArray();
    }

    public static byte[] EncodeText(string s) => s.Select(c => c is '\n' or '\r' ? (byte)c : c is >= ' ' and <= '~' or >= ' ' and <= 'ÿ' ? (byte)c : (byte)'?').ToArray();

    readonly HashSet<string> _used = new(), _usedData = new();

    /// <summary>The names of everything, by address, after compiling: functions and data, then variables.</summary>
    public (Dictionary<uint, string> Functions, Dictionary<uint, string> Data) Names()
    {
        var f = new Dictionary<uint, string>(); var d = new Dictionary<uint, string>();
        foreach (var u in _used) f[_a.AddressOf(_labels[u])] = u.StartsWith("__") ? u[2..] : u;
        foreach (var u in _usedData) d[_a.AddressOf(_data[u].Label)] = u;
        foreach (var g in _globals.Values) d[g.Address] = g.Id.StartsWith("__") ? g.Id[2..] : g.Id;
        return (f, d);
    }
    static int Bytes(Global g) => (g.Count * (!g.IsArray ? 4 : g.Elem switch { Elem.Byte => 1, Elem.Half => 2, _ => 4 }) + 3) & ~3;
    public CodeMap Map() => new(_infos, _globals.Values.ToDictionary(g => g.Id, g => (g.Address, Bytes(g))),
        _usedData.ToDictionary(d => d, d => (_a.AddressOf(_data[d].Label), _data[d].Bytes.Length)));
    public uint? AddressOf(string variable) => _globals.TryGetValue(variable, out var g) ? g.Address : null;

    /// <summary>Where every function ended up, after compiling.</summary>
    public IEnumerable<int> FunctionOffsets => _used.Select(u => _labels[u].Offset);

    Label FindFunc(string id, int line)
    {
        if (!_labels.TryGetValue(id, out var l)) throw new CodeError(line, $"There's no function called {id}.");
        _used.Add(id);
        return l;
    }

    void PoolIfFar()
    {
        if (_a.PoolAge < 1600) return;
        var over = new Label();
        _a.B(over);
        _a.Pool();
        _a.Mark(over);
    }

    void GenFunc(Func f)
    {
        var a = _a;
        a.Align(4);
        a.Mark(_labels[f.Id]);
        // First pass to learn how many locals there are.
        _slots = _maxSlots = 0;
        CountSlots(f);
        int regs = Math.Min(RegCount, _maxSlots), extra = _maxSlots - regs;
        _depth = 0;
        _infos[f.Id] = _info = new FunctionInfo(f.Id, a.Address, regs, extra);
        var save = Enumerable.Range(FirstReg, regs).Append(FP).ToArray();
        a.Push(save.Append(ArmAsm.LR).ToArray());
        a.Mov(FP, Op2.R(ArmAsm.SP));
        if (extra > 0)
        {
            int bytes = extra * 4;
            while (bytes > 0) { int n = Math.Min(bytes, 252); a.Sub(ArmAsm.SP, ArmAsm.SP, n); bytes -= n; }
        }
        _ret = new Label();
        _scopes.Clear();
        _scopes.Add(new());
        _slots = 0;
        for (int i = 0; i < f.Params.Count; i++)
        {
            int slot = Declare(f.Params[i], f.Line);
            if (i < 4) StoreSlot(slot, i);
            else { a.LoadConst(TMP, _globals["__xarg"].Address); a.Ldr(0, TMP, (i - 4) * 4); StoreSlot(slot, 0); }
            if (i == 3 && f.Params.Count > 4) { }
        }
        Gen(f.Body);
        a.Mark(_ret);
        a.Mov(ArmAsm.SP, Op2.R(FP));
        a.Pop(save.Append(_arm9 ? ArmAsm.PC : ArmAsm.LR).ToArray());
        if (!_arm9) a.Ret();
        a.Pool();
    }

    void CountSlots(Func f)
    {
        int Count(Node? n, int at)
        {
            switch (n)
            {
                case SBlock b:
                {
                    int max = at, cur = at;
                    foreach (var s in b.Body)
                    {
                        if (s is SLocal) cur++;
                        max = Math.Max(max, Math.Max(cur, Count(s, cur)));
                    }
                    return max;
                }
                case SIf i: return Math.Max(Count(i.Then, at), Count(i.Else, at));
                case SLoop l: return Math.Max(Count(l.Body, at), Count(l.Step, at));
                default: return at;
            }
        }
        _maxSlots = Count(f.Body, f.Params.Count);
    }

    int Declare(string id, int line)
    {
        if (_scopes[^1].ContainsKey(id)) throw new CodeError(line, $"There are two variables called {id} here.");
        _scopes[^1][id] = _slots;
        return _slots++;
    }

    int FindLocal(string id)
    {
        for (int i = _scopes.Count - 1; i >= 0; i--) if (_scopes[i].TryGetValue(id, out var s)) return s;
        return -1;
    }

    static bool InReg(int slot) => slot < RegCount;
    static int SlotOffset(int slot) => -4 * (slot - RegCount + 1);

    void StoreSlot(int slot, int from)
    {
        if (InReg(slot)) _a.Mov(FirstReg + slot, Op2.R(from));
        else _a.Str(from, FP, SlotOffset(slot));
    }

    void Gen(Node n)
    {
        PoolIfFar();
        var a = _a;
        switch (n)
        {
            case SBlock b:
            {
                _scopes.Add(new());
                int keep = _slots;
                foreach (var s in b.Body) Gen(s);
                _slots = keep;
                _scopes.RemoveAt(_scopes.Count - 1);
                break;
            }
            case SLocal l:
            {
                if (l.Init != null) Eval(l.Init, 0); else a.Mov(0, 0);
                StoreSlot(Declare(l.Id, l.Line), 0);
                break;
            }
            case SAssign s: GenAssign(s); break;
            case SIf i:
            {
                if (i.C is Num k) { if (k.Value != 0) Gen(i.Then); else if (i.Else != null) Gen(i.Else); break; }
                var no = new Label();
                Branch(i.C, no, false);
                Gen(i.Then);
                if (i.Else != null)
                {
                    var end = new Label();
                    a.B(end);
                    a.Mark(no);
                    Gen(i.Else);
                    a.Mark(end);
                }
                else a.Mark(no);
                break;
            }
            case SLoop l:
            {
                var top = new Label(); var end = new Label(); var next = new Label();
                _loops.Push((end, next));
                a.Mark(top);
                if (!l.TestLast && l.C != null) Branch(l.C, end, false);
                Gen(l.Body);
                a.Mark(next);
                if (l.Step != null) Gen(l.Step);
                if (l.TestLast) Branch(l.C!, top, true); else a.B(top);
                a.Mark(end);
                _loops.Pop();
                break;
            }
            case SReturn r:
                if (r.Value != null) Eval(r.Value, 0);
                a.B(_ret);
                break;
            case SJump j:
                if (_loops.Count == 0) throw new CodeError(j.Line, "break and continue only work inside a loop.");
                a.B(j.Break ? _loops.Peek().Break : _loops.Peek().Continue);
                break;
            case Call c: Eval(c, 0); break;
            default: throw new CodeError(n.Line, "This can't be a statement.");
        }
    }

    void GenAssign(SAssign s)
    {
        var a = _a;
        if (s.Target is Name n)
        {
            int slot = FindLocal(n.Id);
            if (slot >= 0)
            {
                Eval(s.Value, 0);
                StoreSlot(slot, 0);
                return;
            }
            if (!_globals.TryGetValue(n.Id, out var g) || g.IsArray) throw new CodeError(s.Line, $"There's no variable called {n.Id}.");
            Eval(s.Value, 0);
            a.LoadConst(TMP, g.Address);
            a.Str(0, TMP);
            return;
        }
        var ix = (Index)s.Target;
        var elem = ElemOf(ix.Base);
        if (HasCall(s.Value) || HasCall(ix.At) || HasCall(ix.Base))
        {
            Eval(s.Value, 0);
            Push(0);
            Address(ix, 0);
            Pop(1);
            StoreAt(1, 0, elem);
        }
        else
        {
            Eval(s.Value, 0);
            Address(ix, 1);
            StoreAt(0, 1, elem);
        }
    }

    void StoreAt(int value, int addr, Elem e)
    {
        if (e == Elem.Word) _a.Str(value, addr); else if (e == Elem.Half) _a.Strh(value, addr); else _a.Strb(value, addr);
    }

    Elem ElemOf(Node b) => b is Name n && FindLocal(n.Id) < 0 && _globals.TryGetValue(n.Id, out var g) && g.IsArray ? g.Elem : Elem.Word;

    /// <summary>Puts the address of base[index] in register d.</summary>
    void Address(Index ix, int d)
    {
        var a = _a;
        int sh = ElemOf(ix.Base) switch { Elem.Word => 2, Elem.Half => 1, _ => 0 };
        Node at = ix.At;
        if (at is Num n && Math.Abs((long)n.Value << sh) < 256)
        {
            Eval(ix.Base, d);
            int off = n.Value << sh;
            if (off > 0) a.Add(d, d, off); else if (off < 0) a.Sub(d, d, -off);
            return;
        }
        int r = TwoOperands(ix.Base, at, d);
        a.Add(d, d, Op2.R(r, Shift.LSL, sh));
    }

    static bool HasCall(Node? n) => n switch
    {
        null or Num or Str or Name => false,
        Index i => HasCall(i.Base) || HasCall(i.At),
        Un u => HasCall(u.A),
        Bin b => b.Op is "/" or "%" || HasCall(b.A) || HasCall(b.B),
        Cond3 c => HasCall(c.C) || HasCall(c.A) || HasCall(c.B),
        Call c => c.Id is not ("r8" or "r16" or "rs8" or "rs16" or "r32" or "fmul" or "mulsh") || c.Args.Any(HasCall),
        _ => true,
    };

    int RegOf(Node n) => n is Name id && FindLocal(id.Id) is >= 0 and var s && InReg(s) ? FirstReg + s : -1;

    /// <summary>Evaluates x into d and y into some register, which is returned.</summary>
    int TwoOperands(Node x, Node y, int d)
    {
        var a = _a;
        int yr = RegOf(y);
        if (yr >= 0) { Eval(x, d); return yr; }
        if (y is Num n) { Eval(x, d); a.LoadConst(TMP, (uint)n.Value); return TMP; }
        if (d < 3 && !HasCall(y)) { Eval(x, d); Eval(y, d + 1); return d + 1; }
        Eval(x, d);
        Push(d);
        Eval(y, d);
        a.Mov(TMP, Op2.R(d));
        Pop(d);
        return TMP;
    }

    static Cond? CompareCond(string op) => op switch
    {
        "==" => Cond.EQ, "!=" => Cond.NE, "<" => Cond.LT, ">" => Cond.GT, "<=" => Cond.LE, ">=" => Cond.GE, _ => null,
    };

    static Cond Not(Cond c) => (Cond)((int)c ^ 1);

    void Compare(Bin b, int d)
    {
        if (b.B is Num n)
        {
            if (ArmAsm.TryImm((uint)n.Value, out _)) { int r = RegOf(b.A); if (r < 0) Eval(b.A, r = d); _a.Cmp(r, (uint)n.Value); return; }
            if (n.Value != int.MinValue && ArmAsm.TryImm((uint)-n.Value, out _)) { Eval(b.A, d); _a.Cmn(d, (uint)-n.Value); return; }
        }
        int y = TwoOperands(b.A, b.B, d);
        _a.Cmp(d, Op2.R(y));
    }

    void Branch(Node c, Label to, bool when, int d = 0)
    {
        var a = _a;
        switch (c)
        {
            case Num n: if (n.Value != 0 == when) a.B(to); return;
            case Un { Op: "!" } u: Branch(u.A, to, !when, d); return;
            case Bin b when CompareCond(b.Op) is { } cc: Compare(b, d); a.B(to, when ? cc : Not(cc)); return;
            case Bin { Op: "&&" } b:
                if (when) { var skip = new Label(); Branch(b.A, skip, false, d); Branch(b.B, to, true, d); a.Mark(skip); }
                else { Branch(b.A, to, false, d); Branch(b.B, to, false, d); }
                return;
            case Bin { Op: "||" } b:
                if (!when) { var skip = new Label(); Branch(b.A, skip, true, d); Branch(b.B, to, false, d); a.Mark(skip); }
                else { Branch(b.A, to, true, d); Branch(b.B, to, true, d); }
                return;
            default:
                Eval(c, d);
                a.Cmp(d, 0);
                a.B(to, when ? Cond.NE : Cond.EQ);
                return;
        }
    }

    /// <summary>Puts an expression's value in register d (0-3). When d is above 0 the expression never contains a call.</summary>
    void Eval(Node n, int d)
    {
        var a = _a;
        switch (n)
        {
            case Num v: a.LoadConst(d, (uint)v.Value); return;
            case Str s:
            {
                if (!_strings.TryGetValue(s.Value, out var l)) _strings[s.Value] = l = new Label("text");
                a.LoadAddress(d, l);
                return;
            }
            case Name id:
            {
                int slot = FindLocal(id.Id);
                if (slot >= 0) { if (InReg(slot)) a.Mov(d, Op2.R(FirstReg + slot)); else a.Ldr(d, FP, SlotOffset(slot)); return; }
                if (_globals.TryGetValue(id.Id, out var g)) { a.LoadConst(d, g.Address); if (!g.IsArray) a.Ldr(d, d); return; }
                if (_data.TryGetValue(id.Id, out var data)) { _usedData.Add(id.Id); a.LoadAddress(d, data.Label); return; }
                throw new CodeError(id.Line, $"There's nothing called {id.Id}.");
            }
            case Index ix:
            {
                Address(ix, d);
                var e = ElemOf(ix.Base);
                if (e == Elem.Word) a.Ldr(d, d); else if (e == Elem.Half) a.Ldrh(d, d); else a.Ldrb(d, d);
                return;
            }
            case Un u:
                switch (u.Op)
                {
                    case "-": Eval(u.A, d); a.Rsb(d, d, 0); return;
                    case "~": Eval(u.A, d); a.Mvn(d, Op2.R(d)); return;
                    case "!": Eval(u.A, d); a.Cmp(d, 0); a.Mov(d, 1, Cond.EQ); a.Mov(d, 0, Cond.NE); return;
                    case "&":
                    {
                        var id = ((Name)u.A).Id;
                        if (_globals.TryGetValue(id, out var g)) { a.LoadConst(d, g.Address); return; }
                        if (_data.TryGetValue(id, out var data)) { _usedData.Add(id); a.LoadAddress(d, data.Label); return; }
                        a.LoadAddress(d, FindFunc(id, u.Line));
                        return;
                    }
                }
                break;
            case Cond3 c:
            {
                var no = new Label(); var end = new Label();
                Branch(c.C, no, false, d);
                Eval(c.A, d);
                a.B(end);
                a.Mark(no);
                Eval(c.B, d);
                a.Mark(end);
                return;
            }
            case Bin b: EvalBin(b, d); return;
            case Call c: EvalCall(c, d); return;
        }
        throw new CodeError(n.Line, "This has no value.");
    }

    void EvalBin(Bin b, int d)
    {
        var a = _a;
        if (CompareCond(b.Op) is { } cc)
        {
            Compare(b, d);
            a.Mov(d, 1, cc);
            a.Mov(d, 0, Not(cc));
            return;
        }
        if (b.Op is "&&" or "||")
        {
            var no = new Label(); var end = new Label();
            Branch(b, no, false, d);
            a.Mov(d, 1);
            a.B(end);
            a.Mark(no);
            a.Mov(d, 0);
            a.Mark(end);
            return;
        }
        if (b.Op is "/" or "%")
        {
            int r = TwoOperands(b.A, b.B, 0);
            if (r != 1) a.Mov(1, Op2.R(r));
            a.Bl(FindFunc(b.Op == "/" ? "__div" : "__mod", b.Line));
            if (d != 0) a.Mov(d, Op2.R(0));
            return;
        }
        if (b.B is Num n)
        {
            uint v = (uint)n.Value;
            if (b.Op is "<<" or ">>" or ">>>")
            {
                Eval(b.A, d);
                int s = n.Value & 31;
                if (s > 0) a.Mov(d, Op2.R(d, b.Op == "<<" ? Shift.LSL : b.Op == ">>" ? Shift.ASR : Shift.LSR, s));
                return;
            }
            if (b.Op == "*" && v != 0 && (v & (v - 1)) == 0) { Eval(b.A, d); int s = System.Numerics.BitOperations.Log2(v); if (s > 0) a.Mov(d, Op2.R(d, Shift.LSL, s)); return; }
            if (ArmAsm.TryImm(v, out _) && b.Op != "*") { Eval(b.A, d); Op(b.Op, d, v, b.Line); return; }
            if (b.Op is "+" or "-" && ArmAsm.TryImm((uint)-n.Value, out _)) { Eval(b.A, d); Op(b.Op == "+" ? "-" : "+", d, (uint)-n.Value, b.Line); return; }
            if (b.Op == "&" && ArmAsm.TryImm(~v, out _)) { Eval(b.A, d); a.Bic(d, d, ~v); return; }
        }
        int y = TwoOperands(b.A, b.B, d);
        if (b.Op == "*") { a.Mul(TMP, d, y); a.Mov(d, Op2.R(TMP)); return; }
        if (b.Op is "<<" or ">>" or ">>>") { a.Mov(d, Op2.RR(d, b.Op == "<<" ? Shift.LSL : b.Op == ">>" ? Shift.ASR : Shift.LSR, y)); return; }
        Op(b.Op, d, Op2.R(y), b.Line);
    }

    void Op(string op, int d, Op2 o, int line)
    {
        switch (op)
        {
            case "+": _a.Add(d, d, o); break;
            case "-": _a.Sub(d, d, o); break;
            case "&": _a.And(d, d, o); break;
            case "|": _a.Orr(d, d, o); break;
            case "^": _a.Eor(d, d, o); break;
            default: throw new CodeError(line, $"Unknown operator {op}.");
        }
    }

    void EvalCall(Call c, int d)
    {
        var a = _a;
        void Args(int n) { if (c.Args.Count != n) throw new CodeError(c.Line, $"{c.Id} needs {n} value(s), not {c.Args.Count}."); }
        switch (c.Id)
        {
            case "r8": Args(1); Eval(c.Args[0], d); a.Ldrb(d, d); return;
            case "rs8": Args(1); Eval(c.Args[0], d); a.Ldrsb(d, d); return;
            case "r16": Args(1); Eval(c.Args[0], d); a.Ldrh(d, d); return;
            case "rs16": Args(1); Eval(c.Args[0], d); a.Ldrsh(d, d); return;
            case "r32": Args(1); Eval(c.Args[0], d); a.Ldr(d, d); return;
            case "w8": case "w16": case "w32":
            {
                Args(2);
                int y = TwoOperands(c.Args[0], c.Args[1], d);
                if (c.Id == "w8") a.Strb(y, d); else if (c.Id == "w16") a.Strh(y, d); else a.Str(y, d);
                return;
            }
            case "mulsh":
            {
                // (a * b) >> n with all 64 bits of the product; n is a number from 1 to 32.
                Args(3);
                if (c.Args[2] is not Num { Value: >= 1 and <= 32 } sh) throw new CodeError(c.Line, "mulsh needs a number from 1 to 32 as its last value.");
                int y = TwoOperands(c.Args[0], c.Args[1], d);
                a.Smull(TMP, ArmAsm.LR, d, y);
                if (sh.Value == 32) a.Mov(d, Op2.R(ArmAsm.LR));
                else { a.Mov(d, Op2.R(TMP, Shift.LSR, sh.Value)); a.Orr(d, d, Op2.R(ArmAsm.LR, Shift.LSL, 32 - sh.Value)); }
                return;
            }
            case "fmul":
            {
                Args(2);
                int y = TwoOperands(c.Args[0], c.Args[1], d);
                a.Smull(TMP, ArmAsm.LR, d, y);
                a.Mov(d, Op2.R(TMP, Shift.LSR, 12));
                a.Orr(d, d, Op2.R(ArmAsm.LR, Shift.LSL, 20));
                return;
            }
        }
        bool viaPointer = c.Id == "call";
        var args = viaPointer ? c.Args.Skip(1).ToList() : c.Args;
        if (viaPointer && c.Args.Count == 0) throw new CodeError(c.Line, "call needs the function's address.");
        if (!viaPointer)
        {
            int want = _funcs.TryGetValue(c.Id, out var f) ? f.Params.Count : _asm.TryGetValue(c.Id, out var m) ? m.Args : throw new CodeError(c.Line, $"There's no function called {c.Id}.");
            Args(want);
        }
        if (viaPointer) { Eval(c.Args[0], 0); Push(0); }
        int count = args.Count;
        if (count == 1) Eval(args[0], 0);
        else if (count <= 4 && !args.Any(HasCall)) for (int i = 0; i < count; i++) Eval(args[i], i);
        else
        {
            foreach (var x in args) { Eval(x, 0); Push(0); }
            for (int i = count - 1; i >= 4; i--) { Pop(0); a.LoadConst(TMP, _globals["__xarg"].Address); a.Str(0, TMP, (i - 4) * 4); }
            for (int i = Math.Min(4, count) - 1; i >= 0; i--) Pop(i);
        }
        if (viaPointer)
        {
            Pop(TMP);
            a.Mov(ArmAsm.LR, Op2.R(ArmAsm.PC));
            a.Bx(TMP);
        }
        else a.Bl(FindFunc(c.Id, c.Line));
        _info?.Calls.Add(new CallSite(a.Address, viaPointer ? "" : c.Id, _slots, _depth, c.Line));
        if (d != 0) a.Mov(d, Op2.R(0));
    }
}
