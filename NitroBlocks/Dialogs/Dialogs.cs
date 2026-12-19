using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Controls;
using NitroBlocks.Documents;

namespace NitroBlocks.Dialogs;

/// <summary>Small one-line prompt (Go To line / offset).</summary>
public sealed class InputDialog : Window
{
    readonly TextBox _box;

    InputDialog(string title, string prompt, string initial)
    {
        Theme.DressEarly(this);
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        _box = new TextBox { Text = initial, Width = 300, Padding = new Thickness(3) };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        ok.Click += (_, _) => DialogResult = true;

        Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 6) },
                _box,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 12, 0, 0), Children = { ok, cancel },
                },
            },
        };
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public static string? Ask(Window owner, string title, string prompt, string initial = "")
    {
        var d = new InputDialog(title, prompt, initial) { Owner = owner };
        return d.ShowDialog() == true ? d._box.Text : null;
    }
}

/// <summary>Notepad++-style Find / Replace window. Works on text tabs and hex tabs.</summary>
public sealed class FindReplaceWindow : Window
{
    readonly Func<DocumentBase?> _getDoc;
    readonly TextBox _findBox = new() { Width = 300, Padding = new Thickness(3) };
    readonly TextBox _replaceBox = new() { Width = 300, Padding = new Thickness(3) };
    readonly CheckBox _matchCase = new() { Content = "Match case", Margin = new Thickness(0, 2, 0, 2) };
    readonly CheckBox _wholeWord = new() { Content = "Match whole word only", Margin = new Thickness(0, 2, 0, 2) };
    readonly CheckBox _regex = new() { Content = "Regular expression", Margin = new Thickness(0, 2, 0, 2) };
    readonly CheckBox _wrap = new() { Content = "Wrap around", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    readonly TextBlock _status = new() { Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly FrameworkElement _replaceRow;
    readonly Button _replaceBtn, _replaceAllBtn;

    public bool HasQuery => _findBox.Text.Length > 0;

    public FindReplaceWindow(Func<DocumentBase?> getDoc)
    {
        Theme.DressEarly(this);
        _getDoc = getDoc;
        Title = "Find";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.ToolWindow;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        Button MakeButton(string text, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Width = 110, Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(0, 3, 0, 3) };
            b.Click += click;
            return b;
        }

        var findNext = MakeButton("Find Next", (_, _) => FindNext());
        var count = MakeButton("Count", (_, _) => Count());
        _replaceBtn = MakeButton("Replace", (_, _) => Replace());
        _replaceAllBtn = MakeButton("Replace All", (_, _) => ReplaceAll());
        var close = MakeButton("Close", (_, _) => Close());

        _replaceRow = Row("Replace with :", _replaceBox);
        var fields = new StackPanel
        {
            Children =
            {
                Row("Find what :", _findBox),
                _replaceRow,
                new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _matchCase, _wholeWord, _regex, _wrap } },
                new TextBlock
                {
                    Text = "In hex tabs, type bytes like  FF 00 1A  or plain text.",
                    Foreground = Theme.Tone(0x808080), FontSize = 11, Margin = new Thickness(0, 6, 0, 0),
                },
                _status,
            },
        };
        var buttons = new StackPanel { Margin = new Thickness(16, 0, 0, 0), Children = { findNext, count, _replaceBtn, _replaceAllBtn, close } };

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(fields);
        grid.Children.Add(buttons);
        Content = grid;

        _findBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FindNext(); e.Handled = true; } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    static FrameworkElement Row(string label, TextBox box) => new DockPanel
    {
        Margin = new Thickness(0, 0, 0, 6),
        Children = { new TextBlock { Text = label, Width = 90, VerticalAlignment = VerticalAlignment.Center }, box },
    };

    public void SetMode(bool replace)
    {
        Title = replace ? "Replace" : "Find";
        var v = replace ? Visibility.Visible : Visibility.Collapsed;
        _replaceRow.Visibility = v;
        _replaceBtn.Visibility = v;
        _replaceAllBtn.Visibility = v;
    }

    public void Seed(string? text)
    {
        if (!string.IsNullOrEmpty(text) && !text.Contains('\n') && text.Length < 200) _findBox.Text = text;
        _findBox.Focus();
        _findBox.SelectAll();
    }

    void Status(string text, bool ok)
    {
        _status.Text = text;
        _status.Foreground = ok ? Theme.Tone(0x208020) : Theme.Tone(0xB22222);
    }

    Regex? BuildRegex()
    {
        if (_findBox.Text.Length == 0) return null;
        string pattern = _regex.IsChecked == true ? _findBox.Text : Regex.Escape(_findBox.Text);
        if (_wholeWord.IsChecked == true) pattern = $@"\b(?:{pattern})\b";
        var opts = RegexOptions.Multiline;
        if (_matchCase.IsChecked != true) opts |= RegexOptions.IgnoreCase;
        try { return new Regex(pattern, opts); }
        catch (ArgumentException ex) { Status("Invalid regular expression: " + ex.Message, false); return null; }
    }

    public void FindNext()
    {
        switch (_getDoc())
        {
            case TextDocumentTab t:
            {
                var rx = BuildRegex();
                if (rx == null) return;
                var ed = t.Editor;
                var text = ed.Text;
                int start = Math.Min(ed.SelectionStart + ed.SelectionLength, text.Length);
                var m = rx.Match(text, start);
                if (!m.Success && _wrap.IsChecked == true) m = rx.Match(text, 0);
                if (m.Success && (m.Length > 0 || m.Index != start))
                {
                    ed.Select(m.Index, m.Length);
                    var loc = ed.Document.GetLocation(m.Index);
                    ed.ScrollTo(loc.Line, loc.Column);
                    Status($"Found at line {loc.Line}.", true);
                }
                else Status($"Can't find the text \"{_findBox.Text}\".", false);
                break;
            }
            case HexDocumentTab h:
            {
                var pattern = HexView.ParseHex(_findBox.Text) ?? Encoding.Latin1.GetBytes(_findBox.Text);
                if (h.Hex.Find(pattern, _wrap.IsChecked == true))
                    Status($"Found at offset 0x{h.Hex.SelectionStart:X8}.", true);
                else
                    Status("Can't find those bytes.", false);
                break;
            }
            default:
                Status("Open a text or hex tab to search.", false);
                break;
        }
    }

    void Count()
    {
        switch (_getDoc())
        {
            case TextDocumentTab t:
                var rx = BuildRegex();
                if (rx != null) Status($"Count: {rx.Matches(t.Editor.Text).Count} matches.", true);
                break;
            case HexDocumentTab h:
                var pattern = HexView.ParseHex(_findBox.Text) ?? Encoding.Latin1.GetBytes(_findBox.Text);
                int n = 0;
                var span = h.Hex.Data.AsSpan();
                if (pattern.Length > 0)
                {
                    int pos = 0, idx;
                    while ((idx = span[pos..].IndexOf(pattern)) >= 0) { n++; pos += idx + 1; }
                }
                Status($"Count: {n} matches.", true);
                break;
        }
    }

    void Replace()
    {
        if (_getDoc() is not TextDocumentTab t) { Status("Replace works in text tabs.", false); return; }
        var rx = BuildRegex();
        if (rx == null) return;
        var ed = t.Editor;
        if (ed.SelectionLength > 0)
        {
            var m = rx.Match(ed.Text, ed.SelectionStart);
            if (m.Success && m.Index == ed.SelectionStart && m.Length == ed.SelectionLength)
            {
                string replacement = _regex.IsChecked == true ? m.Result(_replaceBox.Text) : _replaceBox.Text;
                ed.Document.Replace(m.Index, m.Length, replacement);
                ed.Select(m.Index + replacement.Length, 0);
            }
        }
        FindNext();
    }

    void ReplaceAll()
    {
        if (_getDoc() is not TextDocumentTab t) { Status("Replace works in text tabs.", false); return; }
        var rx = BuildRegex();
        if (rx == null) return;
        var doc = t.Editor.Document;
        var matches = rx.Matches(doc.Text).Cast<Match>().Where(m => m.Length > 0).ToList();
        doc.BeginUpdate();
        try
        {
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                var m = matches[i];
                doc.Replace(m.Index, m.Length, _regex.IsChecked == true ? m.Result(_replaceBox.Text) : _replaceBox.Text);
            }
        }
        finally { doc.EndUpdate(); }
        Status($"Replace All: {matches.Count} occurrences were replaced.", true);
    }
}

/// <summary>Shows the build plan and how far along it is.</summary>
public sealed class RoadmapWindow : Window
{
    public RoadmapWindow()
    {
        Theme.DressEarly(this);
        Title = "Build progress";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;

        var green = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x4F));
        var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var s in Roadmap.Stages)
        {
            bool done = s.Number <= Roadmap.CompletedStages;
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var mark = new TextBlock
            {
                Text = done ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Foreground = done ? green : Theme.Tone(0xC0C0C0), Width = 22, VerticalAlignment = VerticalAlignment.Center,
            };
            var pct = new TextBlock { Text = $"{s.Percent}%", Width = 44, TextAlignment = TextAlignment.Right, Foreground = Theme.Tone(0x808080) };
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(pct, Dock.Right);
            row.Children.Add(mark);
            row.Children.Add(pct);
            row.Children.Add(new TextBlock
            {
                Text = $"Stage {s.Number}: {s.Name}", TextWrapping = TextWrapping.Wrap,
                Foreground = done ? Theme.Tone(0x000000) : Theme.Tone(0x696969), FontWeight = done ? FontWeights.SemiBold : FontWeights.Normal,
            });
            list.Children.Add(row);
        }

        var close = new Button { Content = "Close", Width = 90, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        close.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = $"NitroBlocks Studio is {Roadmap.PercentDone}% built", FontSize = 18, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = $"Stage {Roadmap.CompletedStages} of {Roadmap.Stages.Count} complete", Foreground = Theme.Tone(0x808080), Margin = new Thickness(0, 2, 0, 10) },
                new ProgressBar { Height = 14, Value = Roadmap.PercentDone, Maximum = 100, Foreground = green },
                list,
                close,
            },
        };
    }
}
