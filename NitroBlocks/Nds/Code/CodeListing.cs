using System.Text;

namespace NitroBlocks.Nds.Code;

/// <summary>Writes machine code and data as text, one line for each instruction.</summary>
public static class CodeListing
{
    static bool Has(CodeAnalysis an, uint a) => an.Program.SegmentAt(a) != null;

    /// <summary>What a number means, for the comment behind a line.</summary>
    static void Meaning(CodeWriter w, uint v, ICodeNames names)
    {
        if (v >= 0x01FF8000 && names.IsFunction(v & ~1u)) { w.Add("   ; "); w.Span(names.FunctionName(v & ~1u), SpanKind.Function, v & ~1u); return; }
        if (names.TextAt(v) is { } t) { w.Add("   ; "); w.Span(PseudoWriter.Quote(t), SpanKind.Text, v); return; }
        if (names.DataName(v) is { } d) { w.Add("   ; "); w.Span(d, HardwareRegisters.Find(v, names.Arm9) != null ? SpanKind.Register : SpanKind.Data, v, d); }
    }

    public static CodeText Function(CodeAnalysis an, CodeFunction f, ICodeNames names)
    {
        var w = new CodeWriter();
        var flow = an.Flow(f);
        var labels = new HashSet<uint>();
        foreach (var i in flow.Code.Values) if (i.Op == Op.B && flow.Code.ContainsKey(i.Target)) labels.Add(i.Target);
        foreach (var sw in flow.Switches.Values) foreach (var t in sw.Targets) labels.Add(t);
        string? NameOf(uint a) => names.IsFunction(a) ? names.FunctionName(a) : labels.Contains(a) ? $"loc_{a:X8}" : null;

        void Word(uint a, int size)
        {
            w.At(a);
            w.Span($"{a:X8}", SpanKind.Address, a); w.Add("  ");
            if (size == 4 && an.Program.TryRead32(a, out uint v)) { w.Add($"{v:X8}  .word     0x{v:X8}"); Meaning(w, v, names); }
            else if (an.Program.TryRead16(a, out ushort h)) w.Add($"{h:X4}      .hword    0x{h:X4}");
            w.Line();
        }
        // Constants and tables between and after the code.
        void Gap(uint from, uint to)
        {
            if (to <= from) return;
            if (to - from > 0x1000) { w.Add($"          … {to - from:N0} bytes that belong to something else …"); w.Line(); return; }
            for (uint a = from; a < to;)
            {
                int size = (a & 3) == 0 && to - a >= 4 ? 4 : 2;
                Word(a, size);
                a += (uint)size;
            }
        }

        if (names.Note(f.Address) is { } note) foreach (var l in note.Split('\n')) { w.Span("; " + l.TrimEnd(), SpanKind.Note, f.Address); w.Line(); }
        uint expected = flow.Code.Count > 0 ? flow.Code.First().Key : f.Address;
        foreach (var i in flow.Code.Values)
        {
            Gap(expected, i.Address);
            expected = i.Next;
            if (i.Address == f.Address) { w.Span(names.FunctionName(f.Address), SpanKind.Function, f.Address); w.Add(":"); w.Line(); }
            else if (labels.Contains(i.Address)) { w.Add($"loc_{i.Address:X8}:"); w.Line(); }
            if (i.Address != f.Address && names.Note(i.Address) is { } n) foreach (var l in n.Split('\n')) { w.Add("          "); w.At(i.Address); w.Span("; " + l.TrimEnd(), SpanKind.Note, i.Address); w.Line(); }
            w.At(i.Address);
            w.Span($"{i.Address:X8}", SpanKind.Address, i.Address);
            w.Add("  " + (i.Thumb && i.Size == 2 ? $"{i.Raw:X4}    " : $"{i.Raw:X8}") + "  ");
            var (name, ops) = i.Text(NameOf);
            w.Add(name.PadRight(9) + " ");
            // The place it jumps to can be clicked.
            string? target = i.Op is Op.B or Op.Bl or Op.Blx && i.Rm < 0 ? NameOf(i.Target) : null;
            if (target != null && ops == target) w.Span(ops, names.IsFunction(i.Target) ? SpanKind.Function : SpanKind.Address, i.Target);
            else w.Add(ops);
            if (i.Op == Op.Ldr && i.Literal is { } lit && an.Program.TryRead32(lit, out uint value))
            {
                if (names.IsFunction(value & ~1u) || names.TextAt(value) != null || names.DataName(value) != null) Meaning(w, value, names);
                else w.Add("   ; " + PseudoWriter.Plain(value, false));
            }
            else if (i.Op == Op.Swi && BiosCalls.Find((int)i.Imm) is { } bios) w.Add($"   ; {bios.Name}: {bios.About}");
            else if (flow.KnownJumps.TryGetValue(i.Address, out uint to)) Meaning(w, to, names);
            w.Line();
        }
        Gap(expected, Math.Max(expected, f.End));
        return w.Done();
    }

    /// <summary>Shows memory that isn't code: 16 bytes on a line, with letters.</summary>
    public static CodeText Data(CodeAnalysis an, uint address, ICodeNames names, int bytes = 0x800)
    {
        var w = new CodeWriter();
        if (names.Note(address) is { } note) foreach (var l in note.Split('\n')) { w.Span("; " + l.TrimEnd(), SpanKind.Note, address); w.Line(); }
        if (!Has(an, address)) { w.Span(HardwareRegisters.Find(address, names.Arm9) != null ? "; This is part of the DS itself, not of the game's file." : "; Nothing is stored here in the game file. It's filled in while the game runs.", SpanKind.Note, address); w.Line(); return w.Done(); }
        uint a = address;
        for (int left = bytes; left > 0 && Has(an, a);)
        {
            if (a != address && names.IsFunction(a)) break;
            // A new line starts at everything that's used by the code.
            if (a == address || an.DataUses.ContainsKey(a) || names.TextAt(a) != null)
            {
                string? d = names.TextAt(a) is { } t ? PseudoWriter.Quote(t) : names.DataName(a);
                if (d != null) { w.At(a); w.Span(d, names.TextAt(a) != null ? SpanKind.Text : SpanKind.Data, a, d); w.Add(":"); w.Line(); }
            }
            int n = 16 - (int)(a & 15);
            for (int k = 1; k < n; k++) if (an.DataUses.ContainsKey(a + (uint)k) || names.IsFunction(a + (uint)k)) { n = k; break; }
            w.At(a);
            w.Span($"{a:X8}", SpanKind.Address, a);
            w.Add("  ");
            var letters = new StringBuilder();
            for (int k = 0; k < 16; k++)
            {
                int b = k < n ? an.Program.ReadByte(a + (uint)k) : -1;
                w.Add(b < 0 ? "   " : b.ToString("X2") + " ");
                if (k == 7) w.Add(" ");
                if (b >= 0) letters.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            w.Add(" " + letters);
            if (n >= 4 && n <= 8 && (a & 3) == 0 && an.Program.TryRead32(a, out uint v)) { w.Add("".PadRight(16 - letters.Length)); if (names.IsFunction(v & ~1u) && v > 0x01FF8000 || names.TextAt(v) != null) Meaning(w, v, names); }
            w.Line();
            a += (uint)n;
            left -= n;
        }
        return w.Done();
    }
}
