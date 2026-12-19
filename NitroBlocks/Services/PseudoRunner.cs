using System.Text;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>A megabyte of memory at 0x02000000 that writes down what's stored outside the stack.</summary>
sealed class TraceBus : IArmBus
{
    public const uint Base = 0x02000000, StackLow = 0x02070000, StackHigh = 0x02081000;
    public readonly byte[] Mem = new byte[0x100000];
    public readonly List<string> Trace = new();
    public uint StopAt = 1;
    public bool Stopped;

    public byte Read8(uint a) => a - Base < Mem.Length ? Mem[a - Base] : (byte)0;
    public ushort Read16(uint a) { a &= ~1u; return (ushort)(Read8(a) | Read8(a + 1) << 8); }
    public uint Read32(uint a) { a &= ~3u; return (uint)(Read16(a) | Read16(a + 2) << 16); }
    void Put(uint a, uint v, int n)
    {
        for (int i = 0; i < n; i++) if (a + (uint)i - Base < Mem.Length) Mem[a + (uint)i - Base] = (byte)(v >> i * 8);
        if (a is < StackLow or >= StackHigh && Trace.Count < 100000) Trace.Add($"{a:X}:{n}={v:X}");
        if (a == StopAt) Stopped = true;
    }
    public void Write8(uint a, byte v) => Put(a, v, 1);
    public void Write16(uint a, ushort v) => Put(a & ~1u, v, 2);
    public void Write32(uint a, uint v) => Put(a & ~3u, v, 4);
}

/// <summary>Runs pseudocode, so the tests can compare it with the real machine code.</summary>
sealed class PseudoRunner(TraceBus bus)
{
    public sealed class Stop(string why) : Exception(why);
    enum Out { On, Break, Continue, Return, Goto }

    /// <summary>Gives the answer of a call. Null means: run the pseudocode of that function.</summary>
    public Func<uint, uint[], uint>? OnCall;
    public Func<uint, PseudoFunction>? Find;
    public Func<string, uint[], uint>? OnSpecial;
    /// <summary>What a call leaves in r1-r3, r12 and the flags.</summary>
    public Func<int, uint> Left = _ => 0;
    public int StepsLeft = 400000;

    sealed class Frame
    {
        public Dictionary<PVar, uint> Vars = new();
        public uint Sp;
        public uint[] Args = Array.Empty<uint>();
        public uint Value;
        public int Label;
        public Func<PVar, uint> Start = null!;
    }

    public uint Run(PseudoFunction f, uint[] args, uint sp, Func<PVar, uint>? start = null)
    {
        var fr = new Frame { Sp = sp, Args = args };
        for (int i = 4; i < args.Length; i++) bus.Write32(sp + (uint)(i - 4) * 4, args[i]);
        fr.Start = start ?? (v => v.Reg switch
        {
            13 => sp,
            >= 50000 => bus.Read32(sp + (uint)(v.Reg - 100000)),
            < 4 and >= 0 => v.Reg < args.Length ? args[v.Reg] : 0,
            _ => 0,
        });
        var o = List(f.Body, fr, -1);
        if (o == Out.Goto) throw new Stop("goto to a label that doesn't exist");
        return fr.Value;
    }

    static bool Holds(PNode n, int label) => n switch
    {
        PLabel l => l.Id == label,
        PIf i => i.Then.Any(x => Holds(x, label)) || i.Else.Any(x => Holds(x, label)),
        PLoop p => p.Body.Any(x => Holds(x, label)),
        PSwitch s => s.Cases.Any(c => c.Body.Any(x => Holds(x, label))) || s.Default?.Any(x => Holds(x, label)) == true,
        _ => false,
    };

    Out List(List<PNode> l, Frame f, int seek)
    {
        int k = 0;
        while (true)
        {
            if (seek >= 0)
            {
                k = l.FindIndex(n => Holds(n, seek));
                if (k < 0) { f.Label = seek; return Out.Goto; }
            }
            if (k >= l.Count) return Out.On;
            var r = l[k] is PLabel ? Out.On : Node(l[k], f, seek);
            seek = -1;
            if (r == Out.Goto) { if (l.Any(n => Holds(n, f.Label))) { seek = f.Label; continue; } return r; }
            if (r != Out.On) return r;
            k++;
        }
    }

    Out Node(PNode n, Frame f, int seek)
    {
        if (--StepsLeft < 0) throw new Stop("it never ends");
        switch (n)
        {
            case PDo d: Step(d.S, f); return Out.On;
            case PReturn r: f.Value = r.Value != null ? Eval(r.Value, f) : 0; return Out.Return;
            case PBreak: return Out.Break;
            case PContinue: return Out.Continue;
            case PGoto g: f.Label = g.Id; return Out.Goto;
            case PIf i:
                if (seek >= 0) return List(i.Then.Any(x => Holds(x, seek)) ? i.Then : i.Else, f, seek);
                return List(Eval(i.C, f) != 0 ? i.Then : i.Else, f, -1);
            case PSwitch s:
            {
                List<PNode>? body;
                if (seek >= 0) body = s.Cases.Select(c => c.Body).FirstOrDefault(b => b.Any(x => Holds(x, seek))) ?? s.Default;
                else { uint v = Eval(s.Value, f); body = s.Cases.FirstOrDefault(c => c.Cases.Contains((int)v)).Body ?? s.Default; }
                if (body == null) return Out.On;
                var r = List(body, f, seek);
                return r == Out.Break ? Out.On : r;
            }
            case PLoop p:
            {
                if (p.First != null && seek < 0) Step(p.First, f);
                while (true)
                {
                    if (--StepsLeft < 0) throw new Stop("it never ends");
                    if (seek < 0 && p.Kind is LoopKind.While or LoopKind.For && Eval(p.C!, f) == 0) return Out.On;
                    var r = List(p.Body, f, seek);
                    seek = -1;
                    if (r == Out.Break) return Out.On;
                    if (r is Out.Return or Out.Goto) return r;
                    if (p.Step != null) Step(p.Step, f);
                    if (p.Kind == LoopKind.DoWhile && Eval(p.C!, f) == 0) return Out.On;
                }
            }
            default: return Out.On;
        }
    }

    void Step(PStmt s, Frame f)
    {
        uint v = Eval(s.Value, f);
        if (s.At != null)
        {
            uint a = Eval(s.At, f);
            if (s.Bytes == 1) bus.Write8(a, (byte)v); else if (s.Bytes == 2) bus.Write16(a, (ushort)v); else bus.Write32(a, v);
            if (bus.Stopped) throw new Stop("done");
        }
        else if (s.Var != null) f.Vars[s.Var] = v;
    }

    uint Eval(Ex e, Frame f)
    {
        switch (e)
        {
            case ConstEx c: return c.V;
            case VarEx v:
                if (f.Vars.TryGetValue(v.Var!, out uint x)) return x;
                if (!v.Var!.FromStart) throw new Stop($"{v.Var} is used before it's set");
                return f.Vars[v.Var] = f.Start(v.Var);
            case StackEx s: return f.Sp + (uint)s.Offset;
            case LoadEx l:
            {
                uint a = Eval(l.At, f);
                return l.Bytes switch { 1 => l.Signed ? (uint)(sbyte)bus.Read8(a) : bus.Read8(a), 2 => l.Signed ? (uint)(short)bus.Read16(a) : bus.Read16(a), _ => bus.Read32(a) };
            }
            case UnEx u: return PseudoMath.Un(u.Op, Eval(u.A, f))!.Value;
            case BinEx { Op: "&&" } b: return Eval(b.A, f) != 0 && Eval(b.B, f) != 0 ? 1u : 0;
            case BinEx { Op: "||" } b: return Eval(b.A, f) != 0 || Eval(b.B, f) != 0 ? 1u : 0;
            case BinEx b: { uint p = Eval(b.A, f), q = Eval(b.B, f); return PseudoMath.Bin(b.Op, p, q)!.Value; }
            case ChooseEx c: return Eval(c.C, f) != 0 ? Eval(c.A, f) : Eval(c.B, f);
            case FnEx n:
                if (n.Name.StartsWith("left_in_r")) return Left(int.Parse(n.Name[9..]));
                return PseudoMath.Fn(n.Name, n.Parts.Select(p => Eval(p, f)).ToArray()) ?? 0;
            case CallEx k:
            {
                var parts = k.Parts.Select(p => Eval(p, f)).ToArray();
                if (k.Special != null) return OnSpecial?.Invoke(k.Special, parts) ?? 0;
                uint to = k.Indirect ? parts[0] & ~1u : k.Target;
                var args = k.Indirect ? parts[1..] : parts;
                if (OnCall != null) return OnCall(to, args);
                return Run(Find!(to), args, f.Sp - 0x800);
            }
            default: throw new Stop("unknown expression " + e.GetType().Name);
        }
    }
}

/// <summary>Plain names, for tests and for code without a game.</summary>
sealed class PlainNames : ICodeNames
{
    public string FunctionName(uint a) => $"sub_{a:X8}";
    public string? DataName(uint a) => HardwareRegisters.Find(a, true)?.Name;
    public string? TextAt(uint a) => null;
    public bool IsFunction(uint a) => false;
    public string? VariableName(uint f, string n) => null;
    public string? Note(uint a) => null;
    public bool Arm9 => true;
}
