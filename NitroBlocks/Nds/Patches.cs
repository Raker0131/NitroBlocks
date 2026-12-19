using System.IO;
using System.Text;

namespace NitroBlocks.Nds;

public enum PatchKind { Bps, Xdelta, Ips, Ups }

/// <summary>A patch can't be made or used, with the reason in plain words.</summary>
public sealed class PatchError : Exception { public PatchError(string message) : base(message) { } }

/// <summary>
/// Patch files: only the differences between a game and its changed version, so a mod can be shared without sharing the game.
/// </summary>
public static class Patches
{
    public const string Filter = "Mod patches (*.bps;*.xdelta;*.vcdiff;*.ips;*.ups)|*.bps;*.xdelta;*.vcdiff;*.ips;*.ups|All files (*.*)|*.*";
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".bps", ".xdelta", ".vcdiff", ".xdelta3", ".ips", ".ups" };

    public static PatchKind? Detect(byte[] p) =>
        p.AsSpan().StartsWith("BPS1"u8) ? PatchKind.Bps : p.AsSpan().StartsWith("UPS1"u8) ? PatchKind.Ups : p.AsSpan().StartsWith("PATCH"u8) ? PatchKind.Ips
        : p.Length > 4 && p[0] == 0xD6 && p[1] == 0xC3 && p[2] == 0xC4 ? PatchKind.Xdelta : null;

    /// <summary>Makes the changed game out of the original one. Says so if the patch is for another game.</summary>
    public static byte[] Apply(byte[] original, byte[] patch)
    {
        try
        {
            return Detect(patch) switch
            {
                PatchKind.Bps => Bps.Apply(original, patch),
                PatchKind.Ups => Ups.Apply(original, patch),
                PatchKind.Ips => Ips.Apply(original, patch),
                PatchKind.Xdelta => Vcdiff.Apply(original, patch),
                _ => throw new PatchError("This isn't a patch NitroBlocks knows. It can use BPS, xdelta, IPS and UPS patches."),
            };
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidDataException) { throw new PatchError("The patch file is damaged or incomplete."); }
    }

    internal const string WrongGame = "This patch was made for another game, or for another version of it (like the European one, or one that was changed already).";
    internal const long Limit = 1L << 30;

    /// <summary>Makes a patch, and checks that it gives exactly the changed game.</summary>
    public static byte[] Create(PatchKind kind, byte[] original, byte[] changed, string about = "")
    {
        var p = kind switch
        {
            PatchKind.Bps => Bps.Create(original, changed, about),
            PatchKind.Xdelta => Vcdiff.Create(original, changed),
            PatchKind.Ips => Ips.Create(original, changed),
            _ => throw new PatchError("NitroBlocks can use this kind of patch, but not make it."),
        };
        if (!Apply(original, p).AsSpan().SequenceEqual(changed)) throw new PatchError("The patch came out wrong, so it wasn't saved.");
        return p;
    }

    /// <summary>How many bytes are different, counting bytes that only one of the two has.</summary>
    public static long Difference(byte[] a, byte[] b)
    {
        long n = Math.Abs(a.Length - (long)b.Length);
        int both = Math.Min(a.Length, b.Length), i = 0;
        while (i < both)
        {
            i += a.AsSpan(i, both - i).CommonPrefixLength(b.AsSpan(i, both - i));
            if (i < both) { n++; i++; }
        }
        return n;
    }
}

public static class Crc32
{
    static readonly uint[][] T = Make();
    static uint[][] Make()
    {
        var t = Enumerable.Range(0, 8).Select(_ => new uint[256]).ToArray();
        for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1; t[0][i] = c; }
        for (int i = 0; i < 256; i++) for (int k = 1; k < 8; k++) t[k][i] = t[k - 1][i] >> 8 ^ t[0][t[k - 1][i] & 255];
        return t;
    }

    public static uint Compute(ReadOnlySpan<byte> d)
    {
        uint c = ~0u;
        int i = 0;
        for (; i + 8 <= d.Length; i += 8)
        {
            uint a = BitConverter.ToUInt32(d.Slice(i, 4)) ^ c, b = BitConverter.ToUInt32(d.Slice(i + 4, 4));
            c = T[7][a & 255] ^ T[6][a >> 8 & 255] ^ T[5][a >> 16 & 255] ^ T[4][a >> 24] ^ T[3][b & 255] ^ T[2][b >> 8 & 255] ^ T[1][b >> 16 & 255] ^ T[0][b >> 24];
        }
        for (; i < d.Length; i++) c = c >> 8 ^ T[0][(c ^ d[i]) & 255];
        return ~c;
    }
}

/// <summary>Splits a changed file into pieces of the original one and new data.</summary>
static class FileDiff
{
    public enum Kind { Same, Copy, Data, Fill }
    /// <summary><paramref name="At"/> is in the changed file, <paramref name="From"/> in the original one (for Same and Copy).</summary>
    public readonly record struct Piece(Kind Kind, int At, int Length, int From);

    const int Block = 32, Short = 16;
    const uint Prime = 0x01000193;

    public static List<Piece> Find(byte[] a, byte[] b)
    {
        var o = new List<Piece>();
        int data = 0, pos = 0; // data..pos: bytes without a place in the original yet
        int[]? table = null;
        int mask = 0;
        uint outgoing = 1;
        for (int i = 1; i < Block; i++) outgoing *= Prime;
        uint hash = 0;
        int hashAt = -1; // where the hash was made
        int shift = 0; // where the last copy came from

        void Emit(Kind k, int at, int length, int from)
        {
            if (at > data) o.Add(new(Kind.Data, data, at - data, 0));
            o.Add(new(k, at, length, from));
            data = pos = at + length;
            hashAt = -1;
        }
        int Match(int from, int at) => from < 0 || from >= a.Length ? 0 : a.AsSpan(from).CommonPrefixLength(b.AsSpan(at));
        bool Copy(int from)
        {
            int n = Match(from, pos);
            if (n < Block) return false;
            int back = 0;
            while (pos - back > data && from - back > 0 && a[from - back - 1] == b[pos - back - 1]) back++;
            shift = from - pos;
            Emit(Kind.Copy, pos - back, n + back, from - back);
            return true;
        }

        while (pos < b.Length)
        {
            if (pos < a.Length && a[pos] == b[pos])
            {
                int n = Match(pos, pos);
                if (n >= Short || pos + n == b.Length) { Emit(Kind.Same, pos, n, pos); continue; }
            }
            if (pos + Block <= b.Length)
            {
                var rest = b.AsSpan(pos);
                int run = rest.IndexOfAnyExcept(b[pos]);
                if (run < 0) run = rest.Length;
                if (run >= Block) { Emit(Kind.Fill, pos, run, 0); continue; }
                if (shift != 0 && Copy(pos + shift)) continue;
                if (table == null)
                {
                    int size = 1024;
                    while (size < a.Length / Block * 2) size <<= 1;
                    table = new int[size];
                    mask = size - 1;
                    for (int i = 0; i + Block <= a.Length; i += Block)
                    {
                        uint h = Hash(a, i);
                        ref int slot = ref table[Mix(h) & mask];
                        if (slot == 0) slot = i + 1;
                    }
                }
                hash = hashAt == pos - 1 && hashAt >= 0 ? (hash - b[pos - 1] * outgoing) * Prime + b[pos + Block - 1] : Hash(b, pos);
                hashAt = pos;
                if (table[Mix(hash) & mask] is > 0 and var found && Copy(found - 1)) continue;
            }
            pos++;
        }
        if (pos > data) o.Add(new(Kind.Data, data, pos - data, 0));
        return o;
    }

    static uint Hash(byte[] d, int at) { uint h = 0; for (int i = 0; i < Block; i++) h = h * Prime + d[at + i]; return h; }
    static int Mix(uint h) { h ^= h >> 15; h *= 0x85EBCA6B; h ^= h >> 13; return (int)(h & 0x7FFFFFFF); }
}

/// <summary>BPS: small, knows which game it belongs to, and works in most patching programs.</summary>
static class Bps
{
    static void Number(Stream o, ulong v)
    {
        while (true)
        {
            byte x = (byte)(v & 0x7F);
            v >>= 7;
            if (v == 0) { o.WriteByte((byte)(0x80 | x)); return; }
            o.WriteByte(x);
            v--;
        }
    }

    internal static long Number(byte[] d, ref int at)
    {
        ulong v = 0, shift = 1;
        while (true)
        {
            byte x = d[at++];
            v += (ulong)(x & 0x7F) * shift;
            if ((x & 0x80) != 0) break;
            shift <<= 7;
            v += shift;
            if (shift > 1UL << 56) throw new InvalidDataException();
        }
        return (long)v;
    }

    public static byte[] Create(byte[] a, byte[] b, string about)
    {
        var o = new MemoryStream();
        o.Write("BPS1"u8);
        Number(o, (ulong)a.Length);
        Number(o, (ulong)b.Length);
        var note = Encoding.UTF8.GetBytes(about);
        Number(o, (ulong)note.Length);
        o.Write(note);
        long source = 0, target = 0;
        void Act(int kind, int length) => Number(o, (ulong)(length - 1) << 2 | (uint)kind);
        void Go(long to, ref long from) { long d = to - from; Number(o, (ulong)Math.Abs(d) << 1 | (d < 0 ? 1u : 0)); from = to; }
        foreach (var p in FileDiff.Find(a, b))
            switch (p.Kind)
            {
                case FileDiff.Kind.Same: Act(0, p.Length); break;
                case FileDiff.Kind.Data: Act(1, p.Length); o.Write(b, p.At, p.Length); break;
                case FileDiff.Kind.Copy: Act(2, p.Length); Go(p.From, ref source); source += p.Length; break;
                default: // one byte, then copies of what was just written
                    Act(1, 1); o.WriteByte(b[p.At]);
                    Act(3, p.Length - 1); Go(p.At, ref target); target += p.Length - 1;
                    break;
            }
        o.Write(BitConverter.GetBytes(Crc32.Compute(a)));
        o.Write(BitConverter.GetBytes(Crc32.Compute(b)));
        o.Write(BitConverter.GetBytes(Crc32.Compute(o.ToArray())));
        return o.ToArray();
    }

    /// <summary>The text its maker put in a BPS patch.</summary>
    public static string About(byte[] p)
    {
        int at = 4;
        Number(p, ref at); Number(p, ref at);
        int n = (int)Number(p, ref at);
        return Encoding.UTF8.GetString(p, at, n);
    }

    public static byte[] Apply(byte[] a, byte[] p)
    {
        if (p.Length < 19 || Crc32.Compute(p.AsSpan(0, p.Length - 4)) != BitConverter.ToUInt32(p, p.Length - 4)) throw new PatchError("The patch file is damaged or incomplete.");
        int at = 4, end = p.Length - 12;
        long sizeA = Number(p, ref at), sizeB = Number(p, ref at);
        if (sizeB > Patches.Limit) throw new InvalidDataException();
        if (sizeA != a.Length || Crc32.Compute(a) != BitConverter.ToUInt32(p, end)) throw new PatchError(Patches.WrongGame);
        int note = checked((int)Number(p, ref at)); // not in one step: Number moves the position too
        at += note;
        var b = new byte[sizeB];
        int pos = 0;
        long source = 0, target = 0;
        long Go(long from) { long v = Number(p, ref at); return from + ((v & 1) != 0 ? -(v >> 1) : v >> 1); }
        while (at < end)
        {
            long act = Number(p, ref at);
            int n = checked((int)(act >> 2) + 1);
            switch (act & 3)
            {
                case 0: a.AsSpan(pos, n).CopyTo(b.AsSpan(pos)); break;
                case 1: p.AsSpan(at, n).CopyTo(b.AsSpan(pos)); at += n; break;
                case 2: source = Go(source); a.AsSpan(checked((int)source), n).CopyTo(b.AsSpan(pos)); source += n; break;
                default:
                    target = Go(target);
                    if (target < 0 || target >= pos) throw new InvalidDataException();
                    for (int i = 0; i < n; i++) b[pos + i] = b[target++];
                    break;
            }
            pos += n;
        }
        if (pos != b.Length || Crc32.Compute(b) != BitConverter.ToUInt32(p, p.Length - 8)) throw new PatchError("The patch didn't give the right game. It may be damaged.");
        return b;
    }
}

static class Ups
{
    public static byte[] Apply(byte[] a, byte[] p)
    {
        if (p.Length < 18 || Crc32.Compute(p.AsSpan(0, p.Length - 4)) != BitConverter.ToUInt32(p, p.Length - 4)) throw new PatchError("The patch file is damaged or incomplete.");
        int at = 4, end = p.Length - 12;
        long sizeA = Bps.Number(p, ref at), sizeB = Bps.Number(p, ref at);
        if (sizeA > Patches.Limit || sizeB > Patches.Limit) throw new InvalidDataException();
        if (sizeA != a.Length || Crc32.Compute(a) != BitConverter.ToUInt32(p, end)) throw new PatchError(Patches.WrongGame);
        var b = new byte[sizeB];
        a.AsSpan(0, Math.Min(a.Length, b.Length)).CopyTo(b);
        long pos = 0;
        while (at < end)
        {
            pos += Bps.Number(p, ref at);
            while (p[at] != 0) { if (pos < b.Length) b[pos] ^= p[at]; pos++; at++; }
            at++; pos++;
        }
        if (Crc32.Compute(b) != BitConverter.ToUInt32(p, p.Length - 8)) throw new PatchError("The patch didn't give the right game. It may be damaged.");
        return b;
    }
}

/// <summary>IPS: very old and simple. It only reaches the first 16 MB, and doesn't know which game it's for.</summary>
public static class Ips
{
    const int Reach = 0x1000000, End = 0x454F46; // the place that's spelled "EOF"

    static List<(int At, int Length)> Changes(byte[] a, byte[] b)
    {
        var l = new List<(int At, int Length)>();
        int i = 0, both = Math.Min(a.Length, b.Length);
        while (i < b.Length)
        {
            if (i < both) { i += a.AsSpan(i, both - i).CommonPrefixLength(b.AsSpan(i, both - i)); if (i == b.Length) break; }
            int s = i;
            if (i >= both) i = b.Length;
            else while (i < both && a[i] != b[i]) i++;
            if (l.Count > 0 && s - (l[^1].At + l[^1].Length) <= 5) l[^1] = (l[^1].At, i - l[^1].At); else l.Add((s, i - s));
        }
        return l;
    }

    /// <summary>Everything that changed is near enough to the start.</summary>
    public static bool Fits(byte[] a, byte[] b) => Changes(a, b) is var c && (c.Count == 0 || c[^1].At + c[^1].Length <= Reach) && (b.Length >= a.Length || b.Length < Reach);

    public static byte[] Create(byte[] a, byte[] b)
    {
        if (!Fits(a, b)) throw new PatchError("An IPS patch only reaches the first 16 MB of a game, and this mod changes something after that. Pick BPS or xdelta instead.");
        var o = new MemoryStream();
        o.Write("PATCH"u8);
        void Three(int v) { o.WriteByte((byte)(v >> 16)); o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        void Two(int v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
        foreach (var (start, length) in Changes(a, b))
        {
            int at = start, end = start + length;
            while (at < end)
            {
                if (at == End) at--; // would look like the end of the patch; one byte that's the same does no harm
                var rest = b.AsSpan(at, Math.Min(0xFFFF, end - at));
                int run = rest.IndexOfAnyExcept(b[at]);
                if (run < 0) run = rest.Length;
                if (run >= 12) { Three(at); Two(0); Two(run); o.WriteByte(b[at]); at += run; continue; }
                // Up to the next long run of the same byte.
                int n = run;
                while (n < rest.Length)
                {
                    int r = rest[n..].IndexOfAnyExcept(rest[n]);
                    if (r < 0) r = rest.Length - n;
                    if (r >= 16 && at + n != End) break;
                    n += r;
                }
                Three(at); Two(n); o.Write(rest[..n]);
                at += n;
            }
        }
        o.Write("EOF"u8);
        if (b.Length < a.Length) Three(b.Length);
        return o.ToArray();
    }

    public static byte[] Apply(byte[] a, byte[] p)
    {
        var o = new MemoryStream();
        o.Write(a);
        int at = 5;
        while (true)
        {
            int to = p[at] << 16 | p[at + 1] << 8 | p[at + 2];
            at += 3;
            if (to == End && at >= p.Length - 3)
            {
                if (at + 3 == p.Length) o.SetLength(p[at] << 16 | p[at + 1] << 8 | p[at + 2]);
                return o.ToArray();
            }
            int n = p[at] << 8 | p[at + 1];
            at += 2;
            if (o.Length < to) { o.Position = o.Length; o.Write(new byte[to - o.Length]); }
            o.Position = to;
            if (n > 0) { o.Write(p, at, n); at += n; continue; }
            n = p[at] << 8 | p[at + 1];
            var fill = new byte[n];
            Array.Fill(fill, p[at + 2]);
            o.Write(fill);
            at += 3;
        }
    }
}

/// <summary>VCDIFF (RFC 3284), the format of xdelta patches, which most DS mods use.</summary>
static class Vcdiff
{
    const int Window = 1 << 23;

    static void Number(Stream o, uint v)
    {
        for (int s = 28; s > 0; s -= 7) if (v >> s != 0) o.WriteByte((byte)(0x80 | v >> s & 0x7F));
        o.WriteByte((byte)(v & 0x7F));
    }

    static int Number(byte[] d, ref int at)
    {
        long v = 0;
        while (true)
        {
            byte x = d[at++];
            v = v << 7 | (uint)(x & 0x7F);
            if (v > int.MaxValue) throw new InvalidDataException();
            if ((x & 0x80) == 0) return (int)v;
        }
    }

    static uint Adler(ReadOnlySpan<byte> d)
    {
        uint a = 1, b = 0;
        while (d.Length > 0)
        {
            var part = d[..Math.Min(5552, d.Length)];
            foreach (var x in part) { a += x; b += a; }
            a %= 65521; b %= 65521;
            d = d[part.Length..];
        }
        return b << 16 | a;
    }

    public static byte[] Create(byte[] a, byte[] b)
    {
        var o = new MemoryStream();
        o.Write(new byte[] { 0xD6, 0xC3, 0xC4, 0, 0 });
        var pieces = FileDiff.Find(a, b);
        int k = 0, used = 0; // used: how much of piece k the last window took
        for (int from = 0; from < b.Length; from += Window)
        {
            int size = Math.Min(Window, b.Length - from), to = from + size;
            var mine = new List<FileDiff.Piece>();
            while (k < pieces.Count && pieces[k].At + used < to)
            {
                var p = pieces[k];
                int n = Math.Min(p.Length - used, to - p.At - used);
                mine.Add(p with { At = p.At + used, Length = n, From = p.From + used });
                used += n;
                if (used == p.Length) { k++; used = 0; }
            }
            var copies = mine.Where(p => p.Kind is FileDiff.Kind.Same or FileDiff.Kind.Copy).ToList();
            int low = copies.Count == 0 ? 0 : copies.Min(p => p.From), high = copies.Count == 0 ? 0 : copies.Max(p => p.From + p.Length);
            MemoryStream data = new(), acts = new(), places = new();
            foreach (var p in mine)
                switch (p.Kind)
                {
                    case FileDiff.Kind.Data: acts.WriteByte(1); Number(acts, (uint)p.Length); data.Write(b, p.At, p.Length); break;
                    case FileDiff.Kind.Fill: acts.WriteByte(0); Number(acts, (uint)p.Length); data.WriteByte(b[p.At]); break;
                    default: acts.WriteByte(19); Number(acts, (uint)p.Length); Number(places, (uint)(p.From - low)); break;
                }
            var body = new MemoryStream();
            Number(body, (uint)size);
            body.WriteByte(0);
            Number(body, (uint)data.Length); Number(body, (uint)acts.Length); Number(body, (uint)places.Length);
            uint sum = Adler(b.AsSpan(from, size));
            body.Write(new[] { (byte)(sum >> 24), (byte)(sum >> 16), (byte)(sum >> 8), (byte)sum });
            data.WriteTo(body); acts.WriteTo(body); places.WriteTo(body);
            o.WriteByte((byte)(copies.Count > 0 ? 5 : 4));
            if (copies.Count > 0) { Number(o, (uint)(high - low)); Number(o, (uint)low); }
            Number(o, (uint)body.Length);
            body.WriteTo(o);
        }
        return o.ToArray();
    }

    readonly record struct Act(byte Kind, byte Size, byte Mode); // 0 nothing, 1 add, 2 run, 3 copy
    static readonly (Act A, Act B)[] Table = MakeTable();

    static (Act, Act)[] MakeTable()
    {
        var t = new List<(Act, Act)> { (new(2, 0, 0), default) };
        for (int s = 0; s <= 17; s++) t.Add((new(1, (byte)s, 0), default));
        for (int m = 0; m < 9; m++) { t.Add((new(3, 0, (byte)m), default)); for (int s = 4; s <= 18; s++) t.Add((new(3, (byte)s, (byte)m), default)); }
        for (int m = 0; m < 6; m++) for (int s = 1; s <= 4; s++) for (int c = 4; c <= 6; c++) t.Add((new(1, (byte)s, 0), new(3, (byte)c, (byte)m)));
        for (int m = 6; m < 9; m++) for (int s = 1; s <= 4; s++) t.Add((new(1, (byte)s, 0), new(3, 4, (byte)m)));
        for (int m = 0; m < 9; m++) t.Add((new(3, 4, (byte)m), new(1, 1, 0)));
        return t.ToArray();
    }

    public static byte[] Apply(byte[] a, byte[] p)
    {
        int at = 4;
        byte flags = p[at++];
        XzDecoder[]? xz = null;
        if ((flags & 1) != 0)
        {
            if (p[at++] != 2) throw new PatchError("This xdelta patch is packed in a rare way that NitroBlocks can't open. Ask its maker for one made with the \"-S none\" option.");
            xz = new[] { new XzDecoder(), new XzDecoder(), new XzDecoder() };
        }
        if ((flags & 2) != 0) throw new PatchError("This xdelta patch uses its own code table, which NitroBlocks can't read.");
        if ((flags & 4) != 0) { int n = Number(p, ref at); at += n; }
        var o = new MemoryStream(a.Length);
        while (at < p.Length)
        {
            byte kind = p[at++];
            int segment = 0, where = 0;
            if ((kind & 3) != 0) { segment = Number(p, ref at); where = Number(p, ref at); }
            int length = Number(p, ref at), end = at + length, size = Number(p, ref at);
            if (o.Length + size > Patches.Limit) throw new InvalidDataException();
            byte packed = p[at++];
            int nData = Number(p, ref at), nActs = Number(p, ref at), nPlaces = Number(p, ref at);
            uint? sum = null;
            if ((kind & 4) != 0) { sum = (uint)(p[at] << 24 | p[at + 1] << 16 | p[at + 2] << 8 | p[at + 3]); at += 4; }
            byte[] Section(int n, int index)
            {
                var s = p.AsSpan(at, n).ToArray();
                at += n;
                if ((packed >> index & 1) == 0) return s;
                if (xz == null) throw new InvalidDataException();
                int skip = 0, full = Number(s, ref skip);
                return xz[index].Decode(s.AsSpan(skip), full);
            }
            byte[] data = Section(nData, 0), acts = Section(nActs, 1), places = Section(nPlaces, 2);
            if (at != end) throw new InvalidDataException();

            if ((kind & 1) != 0 && (long)where + segment > a.Length) throw new PatchError(Patches.WrongGame);
            var u = new byte[segment + size];
            if ((kind & 1) != 0) a.AsSpan(where, segment).CopyTo(u);
            else if ((kind & 2) != 0) o.GetBuffer().AsSpan(where, segment).CopyTo(u);
            int pos = segment, d = 0, i = 0, pl = 0, next = 0;
            var near = new int[4];
            var same = new int[768];
            while (i < acts.Length)
            {
                var (one, two) = Table[acts[i++]];
                for (int half = 0; half < 2; half++)
                {
                    var act = half == 0 ? one : two;
                    if (act.Kind == 0) continue;
                    int n = act.Size == 0 ? Number(acts, ref i) : act.Size;
                    if (act.Kind == 1) { data.AsSpan(d, n).CopyTo(u.AsSpan(pos)); d += n; }
                    else if (act.Kind == 2) u.AsSpan(pos, n).Fill(data[d++]);
                    else
                    {
                        int from = act.Mode switch
                        {
                            0 => Number(places, ref pl),
                            1 => pos - Number(places, ref pl),
                            < 6 => near[act.Mode - 2] + Number(places, ref pl),
                            _ => same[(act.Mode - 6) * 256 + places[pl++]],
                        };
                        if (from < 0 || from >= pos) throw new InvalidDataException();
                        near[next] = from; next = next + 1 & 3;
                        same[from % 768] = from;
                        if (from + n <= pos) u.AsSpan(from, n).CopyTo(u.AsSpan(pos));
                        else for (int k = 0; k < n; k++) u[pos + k] = u[from + k];
                    }
                    pos += n;
                }
            }
            if (pos != u.Length) throw new InvalidDataException();
            if (sum is { } want && want != Adler(u.AsSpan(segment))) throw new PatchError(Patches.WrongGame);
            o.Write(u, segment, size);
        }
        return o.ToArray();
    }
}

/// <summary>Unpacks the .xz (LZMA2) data some xdelta patches have inside. The pieces of one stream come one after another.</summary>
sealed class XzDecoder
{
    byte[] _out = new byte[1 << 16];
    int _n, _dict;
    bool _started;
    int _lc, _lp, _pb, _state, _rep0, _rep1, _rep2, _rep3;
    ushort[] _literal = Array.Empty<ushort>();
    readonly ushort[] _isMatch = new ushort[192], _isRep = new ushort[12], _isRep0 = new ushort[12], _isRep1 = new ushort[12], _isRep2 = new ushort[12], _isRep0Long = new ushort[192],
        _slot = new ushort[256], _special = new ushort[128], _align = new ushort[16];
    readonly Lengths _match = new(), _repeat = new();

    sealed class Lengths
    {
        public readonly ushort[] Choice = new ushort[2], Low = new ushort[128], Mid = new ushort[128], High = new ushort[256];
        public void Reset() { foreach (var t in new[] { Choice, Low, Mid, High }) Array.Fill(t, (ushort)1024); }
    }

    // ---- the range coder
    byte[] _in = Array.Empty<byte>();
    int _at;
    uint _range, _code;

    int Bit(ushort[] t, int i)
    {
        uint p = t[i], bound = (_range >> 11) * p;
        int bit;
        if (_code < bound) { _range = bound; t[i] = (ushort)(p + (2048 - p >> 5)); bit = 0; }
        else { _range -= bound; _code -= bound; t[i] = (ushort)(p - (p >> 5)); bit = 1; }
        if (_range < 1 << 24) { _range <<= 8; _code = _code << 8 | _in[_at++]; }
        return bit;
    }
    int Direct(int bits)
    {
        int v = 0;
        while (bits-- > 0)
        {
            _range >>= 1;
            int b = _code >= _range ? 1 : 0;
            if (b != 0) _code -= _range;
            v = v << 1 | b;
            if (_range < 1 << 24) { _range <<= 8; _code = _code << 8 | _in[_at++]; }
        }
        return v;
    }
    int Tree(ushort[] t, int from, int bits) { int m = 1; for (int i = 0; i < bits; i++) m = m << 1 | Bit(t, from + m); return m - (1 << bits); }
    int Reverse(ushort[] t, int from, int bits) { int m = 1, v = 0; for (int i = 0; i < bits; i++) { int b = Bit(t, from + m); m = m << 1 | b; v |= b << i; } return v; }
    int Length(Lengths l, int pos) => Bit(l.Choice, 0) == 0 ? Tree(l.Low, pos * 8, 3) : Bit(l.Choice, 1) == 0 ? 8 + Tree(l.Mid, pos * 8, 3) : 16 + Tree(l.High, 0, 8);

    void Put(byte b) { if (_n == _out.Length) Array.Resize(ref _out, _n * 2); _out[_n++] = b; }

    void ResetState()
    {
        _state = _rep0 = _rep1 = _rep2 = _rep3 = 0;
        _literal = new ushort[0x300 << _lc + _lp];
        foreach (var t in new[] { _literal, _isMatch, _isRep, _isRep0, _isRep1, _isRep2, _isRep0Long, _slot, _special, _align }) Array.Fill(t, (ushort)1024);
        _match.Reset(); _repeat.Reset();
    }

    public byte[] Decode(ReadOnlySpan<byte> input, int size)
    {
        _in = input.ToArray();
        _at = 0;
        int from = _n;
        if (!_started)
        {
            if (_in.Length < 13 || _in[0] != 0xFD || _in[1] != '7' || _in[2] != 'z') throw new InvalidDataException();
            _at = 12 + (_in[12] + 1) * 4; // the headers: there's only one way xdelta fills them in
            _started = true;
        }
        while (_n - from < size)
        {
            int c = _in[_at++];
            if (c == 0) throw new InvalidDataException();
            if (c < 0x80)
            {
                if (c > 2) throw new InvalidDataException();
                if (c == 1) _dict = _n;
                int n = (_in[_at] << 8 | _in[_at + 1]) + 1;
                _at += 2;
                for (int i = 0; i < n; i++) Put(_in[_at++]);
                continue;
            }
            int full = ((c & 0x1F) << 16 | _in[_at] << 8 | _in[_at + 1]) + 1, packed = (_in[_at + 2] << 8 | _in[_at + 3]) + 1, reset = c >> 5 & 3;
            _at += 4;
            if (reset == 3) _dict = _n;
            if (reset >= 2) { int props = _in[_at++]; _lc = props % 9; props /= 9; _lp = props % 5; _pb = props / 5; if (_lc + _lp > 4 || _pb > 4) throw new InvalidDataException(); }
            if (reset >= 1) ResetState();
            int end = _at + packed;
            _at++;
            _range = ~0u; _code = 0;
            for (int i = 0; i < 4; i++) _code = _code << 8 | _in[_at++];
            Chunk(_n + full);
            _at = end;
        }
        if (_n - from != size) throw new InvalidDataException();
        return _out.AsSpan(from, size).ToArray();
    }

    void Chunk(int end)
    {
        while (_n < end)
        {
            int at = _n - _dict, pos = at & (1 << _pb) - 1;
            if (Bit(_isMatch, _state * 16 + pos) == 0)
            {
                int before = at == 0 ? 0 : _out[_n - 1];
                int table = 0x300 * (((at & (1 << _lp) - 1) << _lc) + (before >> 8 - _lc)), sym = 1;
                if (_state >= 7)
                {
                    int match = _out[_n - _rep0 - 1];
                    while (sym < 0x100)
                    {
                        int mb = match >> 7 & 1;
                        match <<= 1;
                        int b = Bit(_literal, table + (1 + mb << 8) + sym);
                        sym = sym << 1 | b;
                        if (b != mb) break;
                    }
                }
                while (sym < 0x100) sym = sym << 1 | Bit(_literal, table + sym);
                Put((byte)sym);
                _state = _state < 4 ? 0 : _state < 10 ? _state - 3 : _state - 6;
                continue;
            }
            int n;
            if (Bit(_isRep, _state) == 0)
            {
                (_rep3, _rep2, _rep1) = (_rep2, _rep1, _rep0);
                n = Length(_match, pos);
                _state = _state < 7 ? 7 : 10;
                int slot = Tree(_slot, Math.Min(n, 3) * 64, 6);
                if (slot < 4) _rep0 = slot;
                else
                {
                    int bits = (slot >> 1) - 1;
                    _rep0 = (2 | slot & 1) << bits;
                    if (slot < 14) _rep0 += Reverse(_special, _rep0 - slot, bits);
                    else { _rep0 += Direct(bits - 4) << 4; _rep0 += Reverse(_align, 0, 4); }
                }
            }
            else
            {
                if (Bit(_isRep0, _state) == 0)
                {
                    if (Bit(_isRep0Long, _state * 16 + pos) == 0)
                    {
                        _state = _state < 7 ? 9 : 11;
                        Copy(1);
                        continue;
                    }
                }
                else if (Bit(_isRep1, _state) == 0) (_rep0, _rep1) = (_rep1, _rep0);
                else if (Bit(_isRep2, _state) == 0) (_rep0, _rep1, _rep2) = (_rep2, _rep0, _rep1);
                else (_rep0, _rep1, _rep2, _rep3) = (_rep3, _rep0, _rep1, _rep2);
                n = Length(_repeat, pos);
                _state = _state < 7 ? 8 : 11;
            }
            Copy(n + 2);
        }
        if (_n != end) throw new InvalidDataException();

        void Copy(int count)
        {
            if (_rep0 < 0 || _rep0 >= _n - _dict) throw new InvalidDataException();
            while (count-- > 0) Put(_out[_n - _rep0 - 1]);
        }
    }
}
