using System.Windows;
using System.Windows.Media;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The "Memory Finder" tab: numbers in the running game.</summary>
public sealed class MemoryFinderTab : DocumentBase
{
    static readonly Brush Orange = Frozen(0xC9, 0x6A, 0x12);
    public MemoryFinderView Finder { get; }

    public MemoryFinderTab(Window owner, EmulatorView emu)
    {
        Title = "Memory Finder";
        Finder = new MemoryFinderView(owner, emu);
        Finder.StatusChanged += RaiseStatus;
    }

    public override bool CanSave => false;
    public override string IconGlyph => "\uE71E";
    public override Brush IconBrush => Orange;
    public override string ToolTip => "Find and change numbers in the running game";
    public override FrameworkElement View => Finder;
    public override string StatusType => "Memory finder";
    public override string StatusSize => Finder.StatusCount;
    public override void ZoomIn() => Finder.Zoom(1.1);
    public override void ZoomOut() => Finder.Zoom(1 / 1.1);
    public override void ZoomReset() => Finder.Zoom(0);
    public override void FocusEditor() => Finder.FocusSearch();
}

/// <summary>The "Debugger" tab: stops the running game and walks through its code.</summary>
public sealed class DebuggerTab : DocumentBase
{
    static readonly Brush Red = Frozen(0xC8, 0x3C, 0x3C);
    public DebuggerView Debugger { get; }

    public DebuggerTab(Window owner, EmulatorView emu)
    {
        Title = "Debugger";
        Debugger = new DebuggerView(owner, emu);
        Debugger.StatusChanged += RaiseStatus;
    }

    public override bool CanSave => false;
    public override string IconGlyph => "\uEBE8";
    public override Brush IconBrush => Red;
    public override string ToolTip => "Stop the running game and walk through its code";
    public override FrameworkElement View => Debugger;
    public override string StatusType => Debugger.Status;
    public override string StatusPosition => Debugger.StatusPlace;
    public override void ZoomIn() => Debugger.Zoom(1.1);
    public override void ZoomOut() => Debugger.Zoom(1 / 1.1);
    public override void ZoomReset() => Debugger.Zoom(0);
    public override void FocusEditor() => Debugger.FocusCode();
}
