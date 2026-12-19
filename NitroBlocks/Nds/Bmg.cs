using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace NitroBlocks.Nds;

/// <summary>One message: plain text pieces and control codes (colors, pauses, player name…) kept as raw bytes.</summary>
public sealed class BmgMessage
{
    public byte[] Attributes { get; set; } = Array.Empty<byte>();
    public uint? Id { get; set; }
    /// <summary>The message's bytes in the file's encoding, without the ending zero.</summary>
    public byte[] Raw { get; set; } = Array.Empty<byte>();
}

/// <summary>
/// Game text (BMG, "MESGbmg1"): a numbered list of messages. In the editor each message is a block that starts with
/// a <c>[#n]</c> line. Control codes show as <c>{1A:hex}</c> so they survive editing unchanged; a real brace is written <c>{{</c>.
/// </summary>
public sealed class Bmg
{
    public const int Cp1252 = 1, Utf16 = 2, ShiftJis = 3, Utf8 = 4;
    public static readonly string[] EncodingNames = { "?", "Western (1252)", "UTF-16", "Shift-JIS (Japanese)", "UTF-8" };

    public int EncodingId { get; set; } = Utf16;
    public uint FileId { get; set; }
    public int AttributeSize { get; set; }
    public bool HasIds { get; set; }
    public List<BmgMessage> Messages { get; } = new();
    /// <summary>Other sections (FLW1, FLI1…) kept byte for byte.</summary>
    public List<byte[]> OtherSections { get; } = new();
    byte[] _headerExtra = new byte[0x10];

    int Unit => EncodingId == Utf16 ? 2 : 1;
    public Encoding TextEncoding => EncodingId switch
    {
        Cp1252 => Encoding.GetEncoding(1252),
        ShiftJis => Encoding.GetEncoding(932),
        Utf8 => new UTF8Encoding(false),
        _ => Encoding.Unicode,
    };

    public static bool IsBmg(ReadOnlySpan<byte> d) => d.Length >= 0x20 && Bin.Magic(d, "MESGbmg1");

    public static Bmg Parse(byte[] d)
    {
        if (!IsBmg(d)) throw new InvalidDataException("This isn't a game text file (BMG).");
        var b = new Bmg { EncodingId = d[0x10] is >= 1 and <= 4 ? d[0x10] : Utf16 };
        b._headerExtra = d.AsSpan(0x10, 0x10).ToArray();
        int sections = (int)Bin.U32(d, 0x0C);
        int p = 0x20, inf = -1, dat = -1, mid = -1;
        for (int i = 0; i < sections && p + 8 <= d.Length; i++)
        {
            string magic = Encoding.ASCII.GetString(d, p, 4);
            int size = (int)Bin.U32(d, p + 4);
            if (size < 8 || p + size > d.Length) size = d.Length - p;
            switch (magic)
            {
                case "INF1": inf = p; break;
                case "DAT1": dat = p; break;
                case "MID1": mid = p; break;
                default: b.OtherSections.Add(d.AsSpan(p, size).ToArray()); break;
            }
            p += size;
        }
        if (inf < 0 || dat < 0) throw new InvalidDataException("This text file is missing its message list (INF1/DAT1).");
        int count = Bin.U16(d, inf + 8), entry = Bin.U16(d, inf + 10);
        b.FileId = Bin.U32(d, inf + 12);
        b.AttributeSize = Math.Max(0, entry - 4);
        int datEnd = (int)Math.Min(d.Length, dat + Bin.U32(d, dat + 4));
        int unit = b.Unit;
        for (int i = 0; i < count; i++)
        {
            int e = inf + 16 + i * entry;
            if (e + entry > d.Length) break;
            int start = dat + 8 + (int)Bin.U32(d, e);
            var m = new BmgMessage { Attributes = d.AsSpan(e + 4, b.AttributeSize).ToArray() };
            int q = start;
            while (q + unit <= datEnd)
            {
                bool zero = unit == 2 ? d[q] == 0 && d[q + 1] == 0 : d[q] == 0;
                if (zero) break;
                bool esc = unit == 2 ? d[q] == 0x1A && d[q + 1] == 0 : d[q] == 0x1A;
                if (esc && q + unit < datEnd)
                {
                    int len = d[q + unit];
                    if (len > unit) { q += Math.Min(len, datEnd - q); continue; }
                }
                q += unit;
            }
            m.Raw = start < datEnd ? d.AsSpan(start, Math.Max(0, q - start)).ToArray() : Array.Empty<byte>();
            b.Messages.Add(m);
        }
        if (mid >= 0)
        {
            b.HasIds = true;
            int n = Bin.U16(d, mid + 8);
            for (int i = 0; i < n && i < b.Messages.Count && mid + 16 + i * 4 + 4 <= d.Length; i++) b.Messages[i].Id = Bin.U32(d, mid + 16 + i * 4);
        }
        return b;
    }

    public byte[] Build()
    {
        int unit = Unit;
        int entry = 4 + AttributeSize;
        // DAT1: an empty message first, so empty messages can share it.
        var data = new List<byte>(new byte[unit]);
        var offsets = new List<int>();
        foreach (var m in Messages)
        {
            if (m.Raw.Length == 0) { offsets.Add(0); continue; }
            offsets.Add(data.Count);
            data.AddRange(m.Raw);
            data.AddRange(new byte[unit]);
        }
        byte[] Pad(List<byte> s)
        {
            while (s.Count % 32 != 0) s.Add(0);
            var a = s.ToArray();
            Bin.SetU32(a, 4, (uint)a.Length);
            return a;
        }
        var inf = new List<byte>(Encoding.ASCII.GetBytes("INF1"));
        inf.AddRange(new byte[4]);
        inf.AddRange(BitConverter.GetBytes((ushort)Messages.Count));
        inf.AddRange(BitConverter.GetBytes((ushort)entry));
        inf.AddRange(BitConverter.GetBytes(FileId));
        for (int i = 0; i < Messages.Count; i++)
        {
            inf.AddRange(BitConverter.GetBytes((uint)offsets[i]));
            var attr = new byte[AttributeSize];
            Messages[i].Attributes.AsSpan(0, Math.Min(AttributeSize, Messages[i].Attributes.Length)).CopyTo(attr);
            inf.AddRange(attr);
        }
        var dat = new List<byte>(Encoding.ASCII.GetBytes("DAT1"));
        dat.AddRange(new byte[4]);
        dat.AddRange(data);
        var sections = new List<byte[]> { Pad(inf), Pad(dat) };
        if (HasIds)
        {
            var mid = new List<byte>(Encoding.ASCII.GetBytes("MID1"));
            mid.AddRange(new byte[4]);
            mid.AddRange(BitConverter.GetBytes((ushort)Messages.Count));
            mid.AddRange(new byte[] { 0x10, 0, 0, 0, 0, 0 });
            foreach (var m in Messages) mid.AddRange(BitConverter.GetBytes(m.Id ?? 0));
            sections.Add(Pad(mid));
        }
        sections.AddRange(OtherSections);
        var o = new List<byte>(Encoding.ASCII.GetBytes("MESGbmg1"));
        o.AddRange(new byte[8]);
        var extra = (byte[])_headerExtra.Clone();
        extra[0] = (byte)EncodingId;
        o.AddRange(extra);
        foreach (var s in sections) o.AddRange(s);
        var r = o.ToArray();
        Bin.SetU32(r, 8, (uint)r.Length);
        Bin.SetU32(r, 12, (uint)sections.Count);
        return r;
    }

    // ------------------------------------------------------------------ text form

    public string MessageText(BmgMessage m)
    {
        var sb = new StringBuilder();
        int unit = Unit, q = 0, textStart = 0;
        var d = m.Raw;
        void Flush(int end)
        {
            if (end > textStart) sb.Append(TextEncoding.GetString(d, textStart, end - textStart).Replace("{", "{{").Replace("[#", "[[#"));
        }
        while (q + unit <= d.Length)
        {
            bool esc = unit == 2 ? d[q] == 0x1A && d[q + 1] == 0 : d[q] == 0x1A;
            if (esc && q + unit < d.Length && d[q + unit] > unit)
            {
                Flush(q);
                int len = Math.Min(d[q + unit], d.Length - q);
                sb.Append("{1A:").Append(Convert.ToHexString(d, q + unit, len - unit)).Append('}');
                q += len;
                textStart = q;
                continue;
            }
            q += unit;
        }
        Flush(d.Length);
        return sb.ToString();
    }

    static readonly Regex Code = new(@"\{\{|\{1A:([0-9A-Fa-f]*)\}", RegexOptions.Compiled);

    public byte[] EncodeText(string text)
    {
        text = text.Replace("[[#", "[#");
        var o = new List<byte>();
        int at = 0;
        foreach (Match mt in Code.Matches(text))
        {
            o.AddRange(TextEncoding.GetBytes(text[at..mt.Index]));
            if (mt.Value == "{{") o.AddRange(TextEncoding.GetBytes("{"));
            else
            {
                o.Add(0x1A);
                if (Unit == 2) o.Add(0);
                o.AddRange(Convert.FromHexString(mt.Groups[1].Value));
            }
            at = mt.Index + mt.Length;
        }
        o.AddRange(TextEncoding.GetBytes(text[at..]));
        return o.ToArray();
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append("// Game text: ").Append(Messages.Count).Append(" messages, ").Append(EncodingNames[EncodingId]).Append(".\r\n");
        sb.Append("// Each message starts with a [#number] line. {1A:...} are control codes (colors, pauses, names): keep them as they are.\r\n");
        for (int i = 0; i < Messages.Count; i++)
        {
            var m = Messages[i];
            sb.Append("[#").Append(i);
            if (m.Id is { } id) sb.Append(" id=").Append(id);
            if (m.Attributes.Any(x => x != 0)) sb.Append(" attr=").Append(Convert.ToHexString(m.Attributes));
            sb.Append("]\r\n");
            sb.Append(MessageText(m).Replace("\r\n", "\n").Replace("\n", "\r\n"));
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    static readonly Regex Header = new(@"^\[#(\d+)((?:\s+\w+=[0-9A-Fa-f]+)*)\]\s*$", RegexOptions.Compiled);

    /// <summary>Reads the editor's text back into messages. The message list is rebuilt from the [#n] blocks.</summary>
    public void FromText(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var blocks = new List<(int Num, string Args, List<string> Lines)>();
        foreach (var line in lines)
        {
            var h = Header.Match(line);
            if (h.Success) { blocks.Add((int.Parse(h.Groups[1].Value), h.Groups[2].Value, new List<string>())); continue; }
            if (blocks.Count == 0) continue; // comments before the first message
            blocks[^1].Lines.Add(line);
        }
        var old = Messages.ToList();
        Messages.Clear();
        foreach (var (num, args, body) in blocks)
        {
            // The block ends with the line break before the next header.
            if (body.Count > 0 && body[^1] == "") body.RemoveAt(body.Count - 1);
            var m = new BmgMessage { Attributes = num < old.Count ? old[num].Attributes : new byte[AttributeSize], Id = num < old.Count ? old[num].Id : null };
            foreach (Match a in Regex.Matches(args, @"(\w+)=([0-9A-Fa-f]+)"))
            {
                if (a.Groups[1].Value == "id") m.Id = uint.Parse(a.Groups[2].Value);
                if (a.Groups[1].Value == "attr") m.Attributes = Convert.FromHexString(a.Groups[2].Value.Length % 2 == 0 ? a.Groups[2].Value : "0" + a.Groups[2].Value);
            }
            m.Raw = EncodeText(string.Join("\n", body));
            Messages.Add(m);
        }
        if (Messages.Any(m => m.Id != null)) HasIds = true;
    }

    /// <summary>Makes a new text file from plain text: [#n] blocks if it has them, otherwise one message per paragraph.</summary>
    public static Bmg FromPlainText(string text, int encodingId = Utf16)
    {
        var b = new Bmg { EncodingId = encodingId };
        text = text.Replace("\r\n", "\n");
        if (Header.IsMatch(text.Split('\n').FirstOrDefault(l => l.StartsWith("[#")) ?? ""))
        {
            b.FromText(text);
            return b;
        }
        foreach (var para in Regex.Split(text.Trim('\n'), @"\n\s*\n"))
            b.Messages.Add(new BmgMessage { Raw = b.EncodeText(para.TrimEnd()) });
        return b;
    }
}
