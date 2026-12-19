using System.IO;
using System.Windows;
using NitroBlocks.Controls;
using NitroBlocks.Nds;

namespace NitroBlocks.Documents;

public sealed class HexDocumentTab : DocumentBase
{
    readonly HexEditorHost _host;

    public HexView Hex { get; }

    public HexDocumentTab(string path, byte[] data) : this(data)
    {
        FilePath = path;
    }

    public HexDocumentTab(IFileSource source, byte[] data) : this(data)
    {
        Source = source;
        Title = source.Name;
    }

    HexDocumentTab(byte[] data)
    {
        Hex = new HexView { FontSizeValue = Services.AppSettings.Current.TextSize };
        Hex.Load(data);
        _host = new HexEditorHost(Hex);
        Hex.CaretMoved += (_, _) => RaiseStatus();
        Hex.DataChanged += (_, _) => { IsModified = Hex.IsModified; RaiseStatus(); };
    }

    public override FrameworkElement View => _host;

    public override void Save(string path)
    {
        File.WriteAllBytes(path, Hex.Data);
        Source = null;
        FilePath = path;
        MarkSaved();
        RaiseStatus();
    }

    public override byte[] GetBytes() => Hex.Data;

    protected override void MarkSaved()
    {
        Hex.MarkSaved();
        IsModified = false;
    }

    public override string StatusType => "Binary file (hex view)";
    public override string StatusSize => $"length : {Hex.Length:N0} bytes";
    public override string StatusPosition =>
        $"Offset : 0x{Hex.CaretOffset:X8} ({Hex.CaretOffset:N0})    Sel : {Hex.SelectionLength:N0} bytes";
    public override string StatusEol => Hex.InspectorText;
    public override string StatusEncoding => Hex.IsAsciiSide ? "Text side" : "Hex side";
    public override string StatusMode => "OVR";

    public override void ZoomIn() => Hex.FontSizeValue += 1;
    public override void ZoomOut() => Hex.FontSizeValue -= 1;
    public override void ZoomReset() => Hex.FontSizeValue = Services.AppSettings.Current.TextSize;
    public override void FocusEditor() => Hex.Focus();
}
