using System.Windows;
using System.Windows.Media;
using NitroBlocks.Nds;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The pinned "Files" tab: shows everything inside the open .nds ROM.</summary>
public sealed class FilesTab : DocumentBase
{
    static readonly Brush Gold = Frozen(0xD9, 0xA4, 0x00);
    static readonly Brush Red = Frozen(0xE0, 0x3A, 0x3A);
    readonly RomExplorerView _view;

    public FilesTab(IRomHost host)
    {
        Title = "Files";
        _view = new RomExplorerView(host);
    }

    public NdsRom? Rom => _view.Rom;

    public void SelectByName(string name, bool byFolder) => _view.SelectByName(name, byFolder);

    public void SetRom(NdsRom? rom)
    {
        if (Rom != null) Rom.Changed -= OnRomChanged;
        _view.SetRom(rom);
        if (rom != null) rom.Changed += OnRomChanged;
        Sync();
    }

    void OnRomChanged(object? sender, EventArgs e)
    {
        _view.OnRomChanged();
        Sync();
    }

    void Sync()
    {
        IsModified = Rom?.IsModified == true;
        Title = IsModified ? "Files *" : "Files";
        OnPropertyChanged(nameof(ToolTip));
        RaiseStatus();
    }

    public override bool IsPinned => true;
    public override bool CanSave => Rom != null;
    public override string IconGlyph => "";
    public override Brush IconBrush => IsModified ? Red : Gold;
    public override string ToolTip => Rom?.FilePath ?? "Files inside the game";
    public override string SavePromptName => System.IO.Path.GetFileName(Rom?.FilePath ?? "the ROM");
    public override FrameworkElement View => _view;

    public override string StatusType => Rom == null ? "No DS game open" : $"NDS ROM: {Rom.GameTitle} ({Rom.GameCode})";
    public override string StatusSize => Rom == null ? "" : $"length : {Rom.Data.Length:N0} bytes";
    public override string StatusPosition => Rom == null ? "" : $"files : {Rom.FileCount:N0}    overlays : {Rom.Overlays.Count}";
    public override string StatusEol => Rom?.ConsoleName ?? "";
}
