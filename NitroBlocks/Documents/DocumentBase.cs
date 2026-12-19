using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NitroBlocks.Nds;

namespace NitroBlocks.Documents;

/// <summary>One tab in the center area: a text file, a hex file, or a built-in tool tab.</summary>
public abstract class DocumentBase : INotifyPropertyChanged
{
    static readonly Brush SavedBrush = Frozen(0x2B, 0x79, 0xD0);
    static readonly Brush ModifiedBrush = Frozen(0xE0, 0x3A, 0x3A);

    protected static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    string _title = "";
    string? _filePath;
    bool _isModified;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? StatusChanged;

    public string Title { get => _title; protected set => Set(ref _title, value); }

    public string? FilePath
    {
        get => _filePath;
        protected set
        {
            if (!Set(ref _filePath, value)) return;
            OnPropertyChanged(nameof(ToolTip));
            if (value != null) Title = System.IO.Path.GetFileName(value);
            RaiseStatus();
        }
    }

    public bool IsModified
    {
        get => _isModified;
        protected set
        {
            if (!Set(ref _isModified, value)) return;
            OnPropertyChanged(nameof(IconBrush));
            OnPropertyChanged(nameof(IconGlyph));
            RaiseStatus();
        }
    }

    IFileSource? _source;

    /// <summary>Set when this tab shows a file from inside the open ROM (saving writes it back there).</summary>
    public IFileSource? Source
    {
        get => _source;
        protected set
        {
            _source = value;
            OnPropertyChanged(nameof(ToolTip));
            OnPropertyChanged(nameof(IconGlyph));
        }
    }

    public bool IsUntitled => FilePath == null && Source == null;
    public virtual bool IsPinned => false;
    public virtual bool CanSave => !IsPinned;
    public virtual string SavePromptName => Title;
    public virtual string ToolTip => Source != null
        ? $"Inside {System.IO.Path.GetFileName(Source.Rom.FilePath ?? "the ROM")}: {Source.DisplayPath}"
        : FilePath ?? Title;
    public virtual string IconGlyph => Source != null ? "" : ""; // game pad for ROM files, disk like Notepad++

    /// <summary>The bytes this tab would save.</summary>
    public virtual byte[] GetBytes() => Array.Empty<byte>();
    protected virtual void MarkSaved() { }

    /// <summary>Writes this tab's contents back into the ROM it came from.</summary>
    public void SaveIntoSource()
    {
        if (Source == null) throw new InvalidOperationException("This tab isn't from a ROM.");
        Source.Write(GetBytes());
        MarkSaved();
        RaiseStatus();
    }
    public virtual Brush IconBrush => IsModified ? ModifiedBrush : SavedBrush;
    public abstract FrameworkElement View { get; }

    // Status bar sections (Notepad++ order).
    public virtual string StatusType => "";
    public virtual string StatusSize => "";
    public virtual string StatusPosition => "";
    public virtual string StatusEol => "";
    public virtual string StatusEncoding => "";
    public virtual string StatusMode => "";

    public virtual void Save(string path) { }
    public virtual void ZoomIn() { }
    public virtual void ZoomOut() { }
    public virtual void ZoomReset() { }
    public virtual void FocusEditor() { }

    protected void RaiseStatus() => StatusChanged?.Invoke(this, EventArgs.Empty);

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
