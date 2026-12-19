using System.Globalization;

namespace NitroBlocks.Nds.Emu;

/// <summary>How the bytes at a place are read as a number.</summary>
public enum NumberKind { Byte, Half, Word, Block }

public static class Numbers
{
    public static int Size(this NumberKind k) => k switch { NumberKind.Byte => 1, NumberKind.Half => 2, _ => 4 };
    public static string Title(this NumberKind k) => k switch { NumberKind.Byte => "Small (0 to 255)", NumberKind.Half => "Medium (0 to 65,535)", NumberKind.Word => "Big (up to 2 billion)", _ => "NitroBlocks number (1.5)" };
    public static string Short(this NumberKind k) => k switch { NumberKind.Byte => "Small", NumberKind.Half => "Medium", NumberKind.Word => "Big", _ => "Blocks" };
    /// <summary>The bits as a number that can be compared. NitroBlocks numbers count in 4096ths.</summary>
    public static long Value(this NumberKind k, uint bits) => k is NumberKind.Word or NumberKind.Block ? (int)bits : bits;
    public static string Text(this NumberKind k, uint bits) => k == NumberKind.Block ? Math.Round((int)bits / 4096.0, 3).ToString(CultureInfo.InvariantCulture) : k.Value(bits).ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads what someone typed: 100, -5, 0x1F, 2.5 (NitroBlocks numbers). Null if it isn't a number or doesn't fit.</summary>
    public static uint? Parse(this NumberKind k, string s)
    {
        s = s.Trim().Replace(" ", "");
        bool minus = s.StartsWith('-');
        var d = minus ? s[1..] : s;
        double v;
        if (d.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { if (!uint.TryParse(d[2..], NumberStyles.HexNumber, null, out uint h)) return null; if (k == NumberKind.Word && !minus) return h; v = h; }
        else if (!double.TryParse(d.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)) return null;
        if (minus) v = -v;
        if (k == NumberKind.Block) { v = Math.Round(v * 4096); return v is >= int.MinValue and <= int.MaxValue ? (uint)(int)v : null; }
        if (v != Math.Floor(v)) return null;
        return k switch
        {
            NumberKind.Byte => v is >= -128 and <= 255 ? (uint)(byte)(int)v : null,
            NumberKind.Half => v is >= -32768 and <= 65535 ? (uint)(ushort)(int)v : null,
            _ => v is >= int.MinValue and <= uint.MaxValue ? (uint)(long)v : null,
        };
    }
}

public enum Compare { Equals, Not, Bigger, Smaller, Unknown, Changed, Same, Up, Down, ChangedBy }

/// <summary>Finds where a game keeps a number, by narrowing down all of its memory search after search.</summary>
public sealed class MemorySearch
{
    /// <summary>A piece of memory that's searched: main memory first, then the small fast ones.</summary>
    sealed class Part(uint address, int size, Func<NdsMachine, byte[]> memory)
    {
        public uint Address = address;
        public int Size => size;
        public byte[] Memory(NdsMachine m) => memory(m);
        public byte[] Last = new byte[size];
        public bool[] Maybe = Array.Empty<bool>();
        public Part Copy() => new(Address, size, memory) { Last = (byte[])Last.Clone(), Maybe = (bool[])Maybe.Clone() };
    }

    Part[] _parts = Array.Empty<Part>(), _before = Array.Empty<Part>();
    int _countBefore;
    NumberKind _kindBefore;

    public NumberKind Kind { get; private set; }
    /// <summary>How many places are left, or -1 before the first search.</summary>
    public int Count { get; private set; } = -1;
    public bool Started => Count >= 0;
    public bool CanUndo => _before.Length > 0;

    public void Clear() { _parts = _before = Array.Empty<Part>(); Count = -1; }

    public void Undo()
    {
        if (!CanUndo) return;
        _parts = _before; Count = _countBefore; Kind = _kindBefore;
        _before = Array.Empty<Part>();
    }

    /// <summary>The first search looks everywhere; the next ones only at what's left.</summary>
    public void Search(NdsMachine m, NumberKind kind, Compare how, uint value = 0)
    {
        bool first = !Started;
        if (first)
        {
            _parts = new Part[]
            {
                new(0x02000000, m.MainRam.Length, x => x.MainRam),
                new(m.Cp15.DtcmBase, m.Dtcm.Length, x => x.Dtcm),
                new(0x01FF8000, m.Itcm.Length, x => x.Itcm),
                new(0x03000000, m.SharedWram.Length, x => x.SharedWram),
                new(0x03800000, m.Wram7.Length, x => x.Wram7),
            };
            Kind = kind;
            _before = Array.Empty<Part>();
        }
        else { _before = _parts.Select(p => p.Copy()).ToArray(); _countBefore = Count; _kindBefore = Kind; }
        kind = Kind;
        int size = kind.Size(), total = 0;
        long v = kind.Value(value);
        // "2.5" should also find 2.5001: games' numbers are rarely exact.
        long near = kind == NumberKind.Block ? 2 : 0;
        Parallel.ForEach(_parts, p =>
        {
            var now = (byte[])p.Memory(m).Clone();
            if (first) { p.Maybe = new bool[p.Size / size]; Array.Fill(p.Maybe, true); }
            int n = 0;
            for (int i = 0; i < p.Maybe.Length; i++)
            {
                if (!p.Maybe[i]) continue;
                long a = Get(now, i * size, kind), b = Get(p.Last, i * size, kind);
                bool ok = how switch
                {
                    Compare.Equals => Math.Abs(a - v) <= near,
                    Compare.Not => Math.Abs(a - v) > near,
                    Compare.Bigger => a > v,
                    Compare.Smaller => a < v,
                    Compare.Changed => a != b,
                    Compare.Same => a == b,
                    Compare.Up => a > b,
                    Compare.Down => a < b,
                    Compare.ChangedBy => Math.Abs(a - b - Signed(kind, value)) <= near,
                    _ => true,
                };
                if (ok) n++; else p.Maybe[i] = false;
            }
            p.Last = now;
            Interlocked.Add(ref total, n);
        });
        Count = total;
    }

    static long Signed(NumberKind k, uint v) => k switch { NumberKind.Byte => (sbyte)v, NumberKind.Half => (short)v, _ => (int)v };

    static long Get(byte[] d, int o, NumberKind k) => k switch { NumberKind.Byte => d[o], NumberKind.Half => NdsMachine.R16(d, o), _ => (int)NdsMachine.R32(d, o) };

    /// <summary>The first places that are left, with the number they had at the last search.</summary>
    public List<(uint Address, uint Last)> Results(int max)
    {
        var list = new List<(uint, uint)>();
        int size = Kind.Size();
        foreach (var p in _parts)
            for (int i = 0; i < p.Maybe.Length && list.Count < max; i++)
                if (p.Maybe[i]) list.Add((p.Address + (uint)(i * size), size == 1 ? p.Last[i] : size == 2 ? NdsMachine.R16(p.Last, i * 2) : NdsMachine.R32(p.Last, i * 4)));
        return list;
    }
}
