using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using NitroBlocks.Nds;
using NitroBlocks.Services;

namespace NitroBlocks.Documents;

/// <summary>Line-number margin with a gray background, like Notepad++.</summary>
sealed class GrayLineNumberMargin : LineNumberMargin
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var s = base.MeasureOverride(availableSize);
        return new Size(s.Width + 12, s.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Tone(0xE4E4E4), null, new Rect(RenderSize));
        dc.PushTransform(new TranslateTransform(-6, 0));
        base.OnRender(dc);
        dc.Pop();
    }
}

public sealed class TextDocumentTab : DocumentBase
{
    static Brush LineNumberFg => Theme.Tone(0x808080);

    Encoding _encoding;
    string _eol;
    bool _extraDirty; // e.g. encoding or line endings changed
    Func<string, byte[]>? _codec; // turns the text back into a game file (e.g. game text → BMG)
    string? _codecName;

    public TextEditor Editor { get; }
    public Encoding Encoding => _encoding;
    public string Eol => _eol;
    public int CurrentLine => Editor.TextArea.Caret.Line;

    TextDocumentTab(string title, string? path, string text, Encoding encoding, AppSettings settings)
    {
        _encoding = encoding;
        _eol = DetectEol(text);

        Editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Consolas, Courier New"),
            FontSize = settings.TextSize,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            LineNumbersForeground = LineNumberFg,
            Background = Theme.Tone(0xFFFFFF),
        };
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.AllowToggleOverstrikeMode = true;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.TextArea.TextView.CurrentLineBackground = Theme.Tone(0xE8E8FF);
        Editor.TextArea.TextView.LineTransformers.Add(new DarkInk());
        Editor.TextArea.TextView.LinkTextForegroundBrush = Theme.Tone(0x0000FF);
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        ReplaceLineNumberMargin();

        Editor.Text = text;
        Editor.Document.UndoStack.ClearAll();
        Editor.Document.UndoStack.MarkAsOriginalFile();

        if (path != null)
        {
            FilePath = path;
            Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(path));
        }
        else
        {
            Title = title;
        }

        ApplySettings(settings);

        Editor.Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ICSharpCode.AvalonEdit.Document.UndoStack.IsOriginalFile)) UpdateModified();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => RaiseStatus();
        Editor.TextArea.SelectionChanged += (_, _) => RaiseStatus();
        Editor.Document.TextChanged += (_, _) => { UpdateModified(); RaiseStatus(); };
        DependencyPropertyDescriptor.FromProperty(TextArea.OverstrikeModeProperty, typeof(TextArea))
            .AddValueChanged(Editor.TextArea, (_, _) => RaiseStatus());
        Editor.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (e.Delta > 0) ZoomIn(); else ZoomOut();
            e.Handled = true;
        };
    }

    public static TextDocumentTab CreateNew(string title, AppSettings settings) =>
        new(title, null, "", TextEncodings.Utf8, settings);

    /// <summary>A new tab with generated code in it, colored like C.</summary>
    public static TextDocumentTab FromCode(string title, string code, AppSettings settings)
    {
        var t = CreateNew(title, settings);
        t.Editor.Document.Text = code;
        t.Editor.Document.UndoStack.ClearAll();
        t.Editor.Document.UndoStack.MarkAsOriginalFile();
        t.IsModified = false;
        t.SetLanguage(ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("C++"));
        return t;
    }

    public static TextDocumentTab FromFile(string path, byte[] data, AppSettings settings)
    {
        var (text, enc) = FileSniffer.DecodeText(data);
        return new TextDocumentTab(Path.GetFileName(path), path, text, enc, settings);
    }

    public static TextDocumentTab FromSource(IFileSource source, byte[] data, AppSettings settings)
    {
        var (text, enc) = FileSniffer.DecodeText(data);
        var tab = new TextDocumentTab(source.Name, null, text, enc, settings);
        tab.Source = source;
        tab.Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(source.Name));
        return tab;
    }

    /// <summary>Opens a game file shown as editable text; saving turns the text back into the game's format.</summary>
    public static TextDocumentTab FromCodec(IFileSource source, string text, string kind, Func<string, byte[]> encode, AppSettings settings)
    {
        var tab = new TextDocumentTab(source.Name, null, text, TextEncodings.Utf8, settings);
        tab.Source = source;
        tab._codec = encode;
        tab._codecName = kind;
        return tab;
    }

    public bool IsCodec => _codec != null;

    public override byte[] GetBytes()
    {
        if (_codec != null) return _codec(Editor.Text);
        var pre = _encoding.GetPreamble();
        var body = _encoding.GetBytes(Editor.Text);
        if (pre.Length == 0) return body;
        var all = new byte[pre.Length + body.Length];
        pre.CopyTo(all, 0);
        body.CopyTo(all, pre.Length);
        return all;
    }

    protected override void MarkSaved()
    {
        Editor.Document.UndoStack.MarkAsOriginalFile();
        _extraDirty = false;
        UpdateModified();
    }

    void ReplaceLineNumberMargin()
    {
        var margins = Editor.TextArea.LeftMargins;
        if (!Editor.ShowLineNumbers)
        {
            // The editor only takes away the margin it made itself.
            foreach (var m in margins.OfType<GrayLineNumberMargin>().ToList()) margins.Remove(m);
            return;
        }
        for (int i = 0; i < margins.Count; i++)
        {
            if (margins[i] is LineNumberMargin && margins[i] is not GrayLineNumberMargin)
            {
                var m = new GrayLineNumberMargin();
                m.SetValue(Control.ForegroundProperty, LineNumberFg);
                margins[i] = m;
                break;
            }
        }
    }

    static string DetectEol(string text)
    {
        int i = text.IndexOfAny(new[] { '\r', '\n' });
        if (i < 0) return "\r\n";
        if (text[i] == '\n') return "\n";
        return i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : "\r";
    }

    void UpdateModified() => IsModified = _extraDirty || !Editor.Document.UndoStack.IsOriginalFile;

    public void ApplySettings(AppSettings s)
    {
        Editor.WordWrap = s.WordWrap;
        Editor.FontFamily = new FontFamily(s.TextFont + ", Consolas, Courier New");
        Editor.Options.HighlightCurrentLine = s.CurrentLine;
        Editor.Options.IndentationSize = s.TabWidth;
        Editor.Options.ConvertTabsToSpaces = s.TabsAsSpaces;
        if (Editor.ShowLineNumbers != s.LineNumbers)
        {
            Editor.ShowLineNumbers = s.LineNumbers;
            ReplaceLineNumberMargin();
        }
        Editor.Options.ShowSpaces = s.ShowWhitespace;
        Editor.Options.ShowTabs = s.ShowWhitespace;
        Editor.Options.ShowEndOfLine = s.ShowWhitespace;
    }

    public void SetLanguage(IHighlightingDefinition? def)
    {
        Editor.SyntaxHighlighting = def;
        RaiseStatus();
    }

    public void SetEncoding(Encoding encoding)
    {
        if (TextEncodings.Name(encoding) == TextEncodings.Name(_encoding)) return;
        _encoding = encoding;
        _extraDirty = true;
        UpdateModified();
        RaiseStatus();
    }

    public void ConvertEol(string eol)
    {
        if (eol == _eol) return;
        var converted = Regex.Replace(Editor.Text, "\r\n|\r|\n", eol);
        int caret = Editor.CaretOffset;
        Editor.Document.Replace(0, Editor.Document.TextLength, converted);
        Editor.CaretOffset = Math.Min(caret, Editor.Document.TextLength);
        _eol = eol;
        _extraDirty = true;
        UpdateModified();
        RaiseStatus();
    }

    public void GoToLine(int line)
    {
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        var l = Editor.Document.GetLineByNumber(line);
        Editor.Select(l.Offset, 0);
        Editor.TextArea.Caret.Offset = l.Offset;
        Editor.ScrollToLine(line);
        FocusEditor();
    }

    public override void Save(string path)
    {
        File.WriteAllBytes(path, GetBytes());
        if (_codec != null)
        {
            // Saved as a game file on disk; keep editing it as game text.
            MarkSaved();
            RaiseStatus();
            return;
        }
        if (FilePath == null && Editor.SyntaxHighlighting == null)
            Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(path));
        Source = null;
        FilePath = path;
        MarkSaved();
        RaiseStatus();
    }

    public override FrameworkElement View => Editor;

    public override string StatusType => _codecName ??
        (Editor.SyntaxHighlighting?.Name is { } n ? $"{n} file" : "Normal text file");

    public override string StatusSize =>
        $"length : {Editor.Document.TextLength:N0}    lines : {Editor.Document.LineCount:N0}";

    public override string StatusPosition
    {
        get
        {
            var c = Editor.TextArea.Caret;
            var sel = Editor.TextArea.Selection;
            int selLen = Editor.SelectionLength;
            int selLines = sel.IsEmpty ? 0 : sel.EndPosition.Line - sel.StartPosition.Line + 1;
            return $"Ln : {c.Line}    Col : {c.Column}    Pos : {c.Offset + 1}    Sel : {selLen} | {selLines}";
        }
    }

    public override string StatusEol => _eol switch
    {
        "\r\n" => "Windows (CR LF)",
        "\n" => "Unix (LF)",
        _ => "Macintosh (CR)",
    };

    public override string StatusEncoding => _codec != null ? "game format" : TextEncodings.Name(_encoding);
    public override string StatusMode => Editor.TextArea.OverstrikeMode ? "OVR" : "INS";

    public override void ZoomIn() => Editor.FontSize = Math.Min(72, Math.Round(Editor.FontSize * 1.1));
    public override void ZoomOut() => Editor.FontSize = Math.Max(6, Math.Round(Editor.FontSize / 1.1));
    public override void ZoomReset() => Editor.FontSize = AppSettings.Current.TextSize;

    public override void FocusEditor()
    {
        Editor.TextArea.Focus();
        Keyboard.Focus(Editor.TextArea);
    }
}
