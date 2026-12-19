using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

/// <summary>One row in the Files tree: a category, a folder, or a file.</summary>
public sealed class RomNode : INotifyPropertyChanged
{
    Func<IEnumerable<RomNode>>? _lazy;
    bool _expanded, _selected;
    string _hint = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; init; } = "";
    public string Glyph { get; set; } = "";
    public Brush Brush { get; set; } = Brushes.Gray;
    public string Hint { get => _hint; set { _hint = value; Notify(); } }
    public ObservableCollection<RomNode> Children { get; } = new();

    // File rows
    public IFileSource? Source { get; init; }
    public FileTypeInfo? Type { get; set; }
    public long Size { get; set; }
    public string? Location { get; set; }
    public string? Path { get; init; }
    public bool ShowFolderInHint { get; init; }

    // Category / folder rows
    public string? Description { get; init; }
    public int ItemCount { get; init; }

    public bool IsFile => Source != null;

    public bool IsSelected { get => _selected; set { _selected = value; Notify(); } }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Notify();
            if (value && _lazy != null) LoadLazy();
        }
    }

    /// <summary>Children are created only when the row is first expanded (used for archives).</summary>
    public void SetLazyChildren(Func<IEnumerable<RomNode>> loader)
    {
        _lazy = loader;
        Children.Clear();
        Children.Add(new RomNode { Name = "Opening…", Brush = Brushes.Gray });
    }

    void LoadLazy()
    {
        var loader = _lazy!;
        _lazy = null;
        Children.Clear();
        try
        {
            foreach (var c in loader()) Children.Add(c);
            if (Children.Count == 0) Children.Add(new RomNode { Name = "(empty)", Brush = Brushes.Gray });
        }
        catch (Exception ex)
        {
            Children.Add(new RomNode { Name = "Couldn't open this archive: " + ex.Message, Glyph = "", Brush = Brushes.Firebrick });
        }
    }

    void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
