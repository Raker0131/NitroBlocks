namespace NitroBlocks.Nds.Code;

/// <summary>Turns blocks that jump to each other into ifs, loops and switches. Anything that doesn't fit becomes a goto, so it's always right.</summary>
sealed class PseudoStructure
{
    readonly List<Decompiler.Block> _b;
    readonly PseudoFunction _out;
    int _n;
    int[] _idom = null!, _ipdom = null!;
    int[] _order = null!;                                   // block → place in reverse post-order
    readonly Dictionary<int, HashSet<int>> _loops = new();  // first block of a loop → its blocks
    readonly HashSet<int> _done = new();

    public PseudoStructure(List<Decompiler.Block> blocks, PseudoFunction f) { _b = blocks; _out = f; }

    public void Build()
    {
        _n = _b.Count;
        for (int i = 0; i < _n; i++) _b[i].Id = i;
        var next = _b.Select(b => b.To.Select(t => t.Id).Distinct().ToArray()).ToArray();
        _order = new int[_n];
        _idom = Dominators(next, 0, _n, _order);
        FindLoops(next);
        // "After" relations: the same on the reversed graph, from one shared end.
        var back = Enumerable.Range(0, _n + 1).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < _n; i++) { foreach (int t in next[i]) back[t].Add(i); if (next[i].Length == 0) back[_n].Add(i); }
        // Endless loops have no end, so give them one.
        while (true)
        {
            var seen = new HashSet<int> { _n };
            var todo = new Stack<int>(seen);
            while (todo.Count > 0) foreach (int t in back[todo.Pop()]) if (seen.Add(t)) todo.Push(t);
            int missing = Enumerable.Range(0, _n).Where(i => !seen.Contains(i)).OrderByDescending(i => _order[i]).FirstOrDefault(-1);
            if (missing < 0) break;
            back[_n].Add(missing);
        }
        _ipdom = Dominators(back.Select(l => l.ToArray()).ToArray(), _n, _n + 1, new int[_n + 1]);

        _out.Body = Sequence(0, -1, null, 0);
        Clean(_out.Body, false);
        for (int i = 0; i < 4; i++) _out.Body = Improve(_out.Body, null);
        DropLabels();
    }

    /// <summary>For every block, the closest block that's always passed first.</summary>
    static int[] Dominators(int[][] next, int start, int n, int[] place)
    {
        var post = new List<int>();
        var seen = new bool[n];
        var stack = new Stack<(int, int)>();
        stack.Push((start, 0));
        seen[start] = true;
        while (stack.Count > 0)
        {
            var (b, k) = stack.Pop();
            if (k < next[b].Length)
            {
                stack.Push((b, k + 1));
                int t = next[b][k];
                if (!seen[t]) { seen[t] = true; stack.Push((t, 0)); }
            }
            else post.Add(b);
        }
        post.Reverse();
        Array.Fill(place, -1);
        for (int i = 0; i < post.Count; i++) place[post[i]] = i;
        var from = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        foreach (int b in post) foreach (int t in next[b]) from[t].Add(b);
        var dom = new int[n];
        Array.Fill(dom, -1);
        dom[start] = start;
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int b in post)
            {
                if (b == start) continue;
                int best = -1;
                foreach (int p in from[b])
                {
                    if (dom[p] < 0) continue;
                    if (best < 0) { best = p; continue; }
                    int x = p, y = best;
                    while (x != y) { while (place[x] > place[y]) x = dom[x]; while (place[y] > place[x]) y = dom[y]; }
                    best = x;
                }
                if (best != dom[b]) { dom[b] = best; changed = true; }
            }
        }
        return dom;
    }

    bool Dominates(int a, int b)
    {
        while (true) { if (a == b) return true; if (b == 0 || _idom[b] < 0) return false; b = _idom[b]; }
    }

    void FindLoops(int[][] next)
    {
        var from = Enumerable.Range(0, _n).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < _n; i++) foreach (int t in next[i]) from[t].Add(i);
        for (int i = 0; i < _n; i++)
            foreach (int h in next[i])
            {
                if (!Dominates(h, i)) continue;
                if (!_loops.TryGetValue(h, out var body)) _loops[h] = body = new() { h };
                var todo = new Stack<int>();
                if (body.Add(i)) todo.Push(i);
                while (todo.Count > 0) foreach (int p in from[todo.Pop()]) if (body.Add(p)) todo.Push(p);
            }
    }

    sealed record Loop(int Head, HashSet<int> Body, int After, bool InSwitch);

    /// <summary>Where a loop continues when it's done.</summary>
    int AfterLoop(int head, HashSet<int> body)
    {
        int One(Decompiler.Block b)
        {
            if (b.End != Decompiler.End.If) return -1;
            bool y = body.Contains(b.Yes!.Id), n = body.Contains(b.No!.Id);
            return y == n ? -1 : y ? b.No!.Id : b.Yes!.Id;
        }
        int a = One(_b[head]);
        if (a >= 0) return a;
        foreach (int i in body.Where(i => _b[i].To.Any(t => t.Id == head)).OrderByDescending(i => _order[i])) if ((a = One(_b[i])) >= 0) return a;
        a = _ipdom[head];
        while (a >= 0 && a < _n && body.Contains(a)) a = _ipdom[a];
        if (a >= 0 && a < _n) return a;
        return body.SelectMany(i => _b[i].To).Select(t => t.Id).Where(t => !body.Contains(t)).OrderBy(t => _order[t]).FirstOrDefault(-1);
    }

    static bool Short(Decompiler.Block b) => b.End == Decompiler.End.Return && b.Steps.Count <= 2 && b.Steps.Sum(s => s.Size) + (b.Value?.Size ?? 0) <= 12;

    List<PNode> Sequence(int at, int stop, Loop? loop, int depth, bool first = false)
    {
        var o = new List<PNode>();
        void Go(int to) => o.Add(new PGoto { Id = to, Address = _b[to].Address });
        while (at != stop)
        {
            if (loop != null && !first)
            {
                if (at == loop.Head) { o.Add(new PContinue { Address = _b[at].Address }); return o; }
                if (at == loop.After) { if (loop.InSwitch) Go(at); else o.Add(new PBreak { Address = _b[at].Address }); return o; }
            }
            var b = _b[at];
            if (_done.Contains(at) || depth > 180)
            {
                if (!Short(b)) { Go(at); if (!_done.Contains(at)) _later.Enqueue(at); return o; }
            }
            else if (!first && _loops.TryGetValue(at, out var body))
            {
                int after = AfterLoop(at, body);
                var l = new PLoop { Kind = LoopKind.Forever, Address = b.Address };
                l.Body = Sequence(at, -1, new Loop(at, body, after, false), depth + 1, true);
                o.Add(l);
                if (after < 0) return o;
                at = after;
                first = false;
                continue;
            }
            first = false;
            if (_done.Add(at)) o.Add(new PLabel { Id = at, Address = b.Address });
            foreach (var s in b.Steps) o.Add(new PDo(s) { Address = s.Address });
            switch (b.End)
            {
                case Decompiler.End.Return:
                    o.Add(new PReturn { Value = b.Value?.Copy(), Address = b.Last.Size > 0 ? b.Last.Address : b.Address });
                    return o;
                case Decompiler.End.Next:
                    at = b.Yes!.Id;
                    continue;
                case Decompiler.End.If:
                {
                    uint where = b.Last.Size > 0 ? b.Last.Address : b.Code.Count > 0 ? b.Code[^1].Address : b.Address;
                    int join = Join(at, loop);
                    var f = new PIf { C = b.Value!, Address = where };
                    f.Then = Sequence(b.Yes!.Id, join >= 0 ? join : stop, loop, depth + 1);
                    f.Else = Sequence(b.No!.Id, join >= 0 ? join : stop, loop, depth + 1);
                    o.Add(f);
                    if (join < 0) return Finish(o, stop);
                    at = join;
                    continue;
                }
                default:
                {
                    int join = Join(at, loop);
                    var sw = new PSwitch { Value = b.Value!, Address = b.Last.Address };
                    var inner = loop == null ? null : loop with { InSwitch = true };
                    foreach (var g in b.Targets.Select((t, k) => (t.Id, k)).GroupBy(x => x.Id).OrderBy(g => g.Min(x => x.k)))
                    {
                        if (b.No != null && g.Key == b.No.Id) continue;
                        sw.Cases.Add((g.Select(x => x.k).ToList(), Sequence(g.Key, join >= 0 ? join : stop, inner, depth + 1)));
                    }
                    if (b.No != null && b.No.Id != (join >= 0 ? join : stop)) sw.Default = Sequence(b.No.Id, join >= 0 ? join : stop, inner, depth + 1);
                    o.Add(sw);
                    if (join < 0) return Finish(o, stop);
                    at = join;
                    continue;
                }
            }
        }
        return o;
    }

    readonly Queue<int> _later = new();

    /// <summary>After the top level: blocks that were too deep to write in place.</summary>
    List<PNode> Finish(List<PNode> o, int stop)
    {
        while (stop == -1 && _later.Count > 0)
        {
            int at = _later.Dequeue();
            if (!_done.Contains(at)) o.AddRange(Sequence(at, -1, null, 0));
        }
        return o;
    }

    /// <summary>The block where both ways of an "if" come together again, if it's a useful one.</summary>
    int Join(int at, Loop? loop)
    {
        int j = _ipdom[at];
        if (j < 0 || j >= _n) return -1;
        if (loop != null && (!loop.Body.Contains(j) || j == loop.Head)) return -1;
        return j;
    }

    // ================================================================ tidying the tree

    static bool Ends(List<PNode> l) => l.Count > 0 && l[^1] switch
    {
        PReturn or PBreak or PContinue or PGoto => true,
        PIf i => i.Else.Count > 0 && Ends(i.Then) && Ends(i.Else),
        PLoop { Kind: LoopKind.Forever } p => !Breaks(p.Body),
        _ => false,
    };

    static IEnumerable<PNode> Inside(List<PNode> l, bool loops, bool switches)
    {
        foreach (var n in l)
        {
            yield return n;
            if (n is PIf i) { foreach (var x in Inside(i.Then, loops, switches)) yield return x; foreach (var x in Inside(i.Else, loops, switches)) yield return x; }
            else if (n is PLoop p && loops) foreach (var x in Inside(p.Body, loops, switches)) yield return x;
            else if (n is PSwitch s && switches)
            {
                foreach (var c in s.Cases) foreach (var x in Inside(c.Body, loops, switches)) yield return x;
                if (s.Default != null) foreach (var x in Inside(s.Default, loops, switches)) yield return x;
            }
        }
    }

    static bool Breaks(List<PNode> body) => Inside(body, false, false).Any(n => n is PBreak);
    static bool Continues(List<PNode> body) => Inside(body, false, true).Any(n => n is PContinue);

    HashSet<int> Wanted() => Inside(_out.Body, true, true).OfType<PGoto>().Select(g => g.Id).ToHashSet();

    void DropLabels()
    {
        Later();
        var used = Wanted();
        void Drop(List<PNode> l)
        {
            l.RemoveAll(n => n is PLabel p && !used.Contains(p.Id));
            foreach (var n in l) Each(n, Drop);
        }
        Drop(_out.Body);
    }

    void Later() { if (_later.Count > 0) _out.Body = Finish(_out.Body, -1); }

    static void Each(PNode n, Action<List<PNode>> f)
    {
        if (n is PIf i) { f(i.Then); f(i.Else); }
        else if (n is PLoop p) f(p.Body);
        else if (n is PSwitch s) { foreach (var c in s.Cases) f(c.Body); if (s.Default != null) f(s.Default); }
    }

    /// <summary>Leaves out "continue" at the end of a loop, where it does nothing.</summary>
    static void Clean(List<PNode> l, bool loopEnd)
    {
        while (loopEnd && l.Count > 0 && l[^1] is PContinue) l.RemoveAt(l.Count - 1);
        for (int k = 0; k < l.Count; k++)
        {
            bool last = k == l.Count - 1;
            switch (l[k])
            {
                case PIf i: Clean(i.Then, loopEnd && last); Clean(i.Else, loopEnd && last); break;
                case PLoop p: Clean(p.Body, true); break;
                case PSwitch s:
                    foreach (var c in s.Cases) Clean(c.Body, loopEnd && last);
                    if (s.Default != null) Clean(s.Default, loopEnd && last);
                    break;
            }
        }
    }

    List<PNode> Improve(List<PNode> l, PLoop? loop)
    {
        Later();
        var used = Wanted();
        var o = new List<PNode>();
        foreach (var n in l)
        {
            if (n is PLabel lab && !used.Contains(lab.Id)) continue;
            switch (n)
            {
                case PIf i:
                {
                    i.Then = Improve(i.Then, null);
                    i.Else = Improve(i.Else, null);
                    if (i.Then.Count == 0 && i.Else.Count == 0)
                    {
                        if (i.C.Has<CallEx>() || i.C.Has<LoadEx>()) o.Add(new PDo(new PStmt { Address = i.Address, Value = i.C }) { Address = i.Address });
                        continue;
                    }
                    if (i.Then.Count == 0) { i.C = PseudoMath.Not(i.C); (i.Then, i.Else) = (i.Else, i.Then); }
                    // if (a) { return; } else { more } reads better as: if (a) return; more
                    if (i.Else.Count > 0 && Ends(i.Then)) { var rest = i.Else; i.Else = new(); o.Add(i); o.AddRange(rest); continue; }
                    if (i.Else.Count > 0 && Ends(i.Else)) { i.C = PseudoMath.Not(i.C); var rest = i.Then; i.Then = i.Else; i.Else = new(); o.Add(i); o.AddRange(rest); continue; }
                    if (i.Else.Count == 0 && i.Then is [PIf { Else.Count: 0 } inner]) { i.C = new BinEx("&&", PseudoMath.Condition(i.C), PseudoMath.Condition(inner.C)); i.Then = inner.Then; }
                    o.Add(i);
                    break;
                }
                case PLoop p:
                    p.Body = Improve(p.Body, p);
                    o.Add(Shape(p, o));
                    break;
                case PSwitch s:
                    for (int k = 0; k < s.Cases.Count; k++) s.Cases[k] = (s.Cases[k].Cases, Improve(s.Cases[k].Body, null));
                    if (s.Default != null) s.Default = Improve(s.Default, null);
                    o.Add(s);
                    break;
                default:
                    o.Add(n);
                    break;
            }
            // Nothing after a return or jump is reached, unless something jumps there.
            if (Ends(o))
            {
                int k = l.IndexOf(n) + 1;
                bool label = false;
                for (; k < l.Count; k++) if (Inside(new List<PNode> { l[k] }, true, true).Any(x => x is PLabel q && used.Contains(q.Id))) label = true;
                if (!label) break;
            }
        }
        return o;
    }

    /// <summary>Finds the question a loop asks at its start or end.</summary>
    static PLoop Shape(PLoop p, List<PNode> before)
    {
        var b = p.Body;
        if (p.Kind == LoopKind.Forever)
        {
            if (b.Count > 0 && b[0] is PIf { Else.Count: 0, Then: [PBreak] } f)
            {
                p.Kind = LoopKind.While; p.C = PseudoMath.Not(f.C); b.RemoveAt(0);
            }
            else if (b.Count > 0 && b[^1] is PIf { Else.Count: 0, Then: [PBreak] } e && !Continues(b))
            {
                p.Kind = LoopKind.DoWhile; p.C = PseudoMath.Not(e.C); b.RemoveAt(b.Count - 1);
            }
            else if (b.Count > 1 && b[^1] is PBreak && b[^2] is PIf { Else.Count: 0, Then: [PContinue] } c && !Continues(b.Take(b.Count - 2).ToList()))
            {
                p.Kind = LoopKind.DoWhile; p.C = c.C; b.RemoveRange(b.Count - 2, 2);
            }
            // while (1) { if (a) { ...; continue; } break; }: the body is the "if".
            else if (b.Count == 2 && b[1] is PBreak && b[0] is PIf { Else.Count: 0 } w && w.Then.Count > 0 && w.Then[^1] is PContinue)
            {
                p.Kind = LoopKind.While; p.C = w.C; w.Then.RemoveAt(w.Then.Count - 1); p.Body = w.Then;
            }
            Clean(p.Body, p.Kind != LoopKind.DoWhile);
        }
        // i = 0; while (i < 10) { ...; i = i + 1; } is a counting loop.
        if (p.Kind == LoopKind.While && p.Body.Count > 0 && p.Body[^1] is PDo { S: { IsStore: false, Var: { } v } step } && !Continues(p.Body) && step.Value is BinEx { Op: "+" or "-", A: VarEx a, B: ConstEx } && a.Var == v &&
            p.C!.All().OfType<VarEx>().Any(x => x.Var == v) && before.Count > 0 && before[^1] is PDo { S: { IsStore: false } init } && init.Var == v)
        {
            p.Kind = LoopKind.For; p.First = init; p.Step = step;
            p.Body.RemoveAt(p.Body.Count - 1);
            before.RemoveAt(before.Count - 1);
        }
        return p;
    }
}
