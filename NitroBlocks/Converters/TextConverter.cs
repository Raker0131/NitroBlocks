using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

/// <summary>Turns typed text into a DS game text file (BMG).</summary>
public static class TextConverter
{
    public static ConvertResult Convert(string text, string name, int encodingId)
    {
        var r = new ConvertResult();
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Type some text first.");
        var bmg = Bmg.FromPlainText(text, encodingId);
        var bytes = bmg.Build();
        r.Files.Add(new OutFile(name + ".bmg", bytes));

        var back = Bmg.Parse(bytes);
        r.Text = back.ToText();
        r.Facts.Add($"{back.Messages.Count} message{(back.Messages.Count == 1 ? "" : "s")}");
        r.Facts.Add($"Letters stored as {Bmg.EncodingNames[back.EncodingId]}");
        int longest = back.Messages.Select(m => back.MessageText(m).Split('\n').Max(l => l.Length)).DefaultIfEmpty(0).Max();
        r.Facts.Add($"Longest line: {longest} letters");

        // Letters this encoding can't store come back as '?'.
        if (encodingId != Bmg.Utf16 && encodingId != Bmg.Utf8)
        {
            var original = Bmg.FromPlainText(text, Bmg.Utf16);
            var lost = original.Messages.Zip(back.Messages).Count(p => original.MessageText(p.First) != back.MessageText(p.Second));
            if (lost > 0) r.Warnings.Add($"{lost} message{(lost == 1 ? " has" : "s have")} letters that {Bmg.EncodingNames[encodingId]} can't store. They became \"?\". Pick UTF-16 to keep them.");
        }
        if (longest > 38) r.Warnings.Add("Some lines are long. A DS screen fits about 30–40 letters across with a normal font, so add line breaks where you want them.");
        return r;
    }
}
