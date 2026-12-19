using System.Windows;
using System.Windows.Media;
using NitroBlocks.Nds;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The pinned "Images" tab: every picture inside the open ROM.</summary>
public sealed class ImagesTab : DocumentBase
{
    static readonly Brush Blue = Frozen(0x3C, 0x9C, 0xDC);
    NdsRom? _rom;

    public ImagesView ImagesView { get; }

    public ImagesTab(IRomHost host)
    {
        Title = "Images";
        ImagesView = new ImagesView(host);
    }

    public void SetRom(NdsRom? rom)
    {
        if (_rom != null) _rom.Changed -= OnRomChanged;
        _rom = rom;
        if (rom != null) rom.Changed += OnRomChanged;
        ImagesView.SetRom(rom);
        RaiseStatus();
    }

    void OnRomChanged(object? sender, EventArgs e) => ImagesView.OnRomChanged();

    public override bool IsPinned => true;
    public override string IconGlyph => "";
    public override Brush IconBrush => Blue;
    public override string ToolTip => "Pictures inside the game";
    public override FrameworkElement View => ImagesView;
    public override string StatusType => _rom == null ? "No DS game open" : $"Pictures in {_rom.GameTitle} ({_rom.GameCode})";
    public override string StatusSize => _rom == null ? "" : $"pictures : {ImagesView.ItemCount:N0}";
}
