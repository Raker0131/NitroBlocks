using System.Windows;
using System.Windows.Media;
using NitroBlocks.Nds;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The "Code Viewer" tab: reads the program of the open game.</summary>
public sealed class CodeViewerTab : DocumentBase
{
    static readonly Brush Teal = Frozen(0x1B, 0x8A, 0x8F);

    public NdsRom Rom { get; }
    public CodeViewerView Viewer { get; }

    public CodeViewerTab(Window owner, NdsRom rom)
    {
        Title = "Code Viewer";
        Rom = rom;
        Viewer = new CodeViewerView(owner, rom);
        Viewer.StatusChanged += RaiseStatus;
    }

    public override bool CanSave => false;
    public override string IconGlyph => "\uE943";
    public override Brush IconBrush => Teal;
    public override string ToolTip => "Read the code of " + System.IO.Path.GetFileName(Rom.FilePath ?? "the open game");
    public override FrameworkElement View => Viewer;
    public override string StatusType => Viewer.Status;
    public override string StatusSize => Viewer.StatusCount;
    public override string StatusPosition => Viewer.StatusPlace;
    public override void ZoomIn() => Viewer.Zoom(1.1);
    public override void ZoomOut() => Viewer.Zoom(1 / 1.1);
    public override void ZoomReset() => Viewer.Zoom(0);
    public override void FocusEditor() => Viewer.FocusCode();
}
