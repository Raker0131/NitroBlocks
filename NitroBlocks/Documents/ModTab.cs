using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Dialogs;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>A tab with blocks that change another game.</summary>
public sealed class ModTab : GameTab
{
    static readonly Brush Violet = Frozen(0x8E, 0x44, 0xAD);
    static readonly Brush Red = Frozen(0xE0, 0x3A, 0x3A);
    static readonly ConditionalWeakTable<byte[], object> Sums = new();
    string? _allowed; // another version of the game that's all right too

    public ModTab(GameProject p, string? path) : base(p) => Load(p, path);

    public ModInfo Info => Project.Mod!;

    protected override string TabTitle => FilePath != null ? System.IO.Path.GetFileName(FilePath) : Project.Title;
    public override bool IsPinned => false;
    public override string Extension => ModInfo.Extension;
    public override string FileFilter => ModInfo.FileFilter;
    public override string IconGlyph => "";
    public override Brush IconBrush => IsModified ? Red : Violet;
    public override string ToolTip => FilePath ?? $"A mod for {Info.Game} (not saved yet)";
    public override string SavePromptName => FilePath != null ? System.IO.Path.GetFileName(FilePath) : Project.Title + " (your mod)";
    public override string StatusType => $"Mod for {Info.Game}";
    public override string StatusSize => LastMod is { CodeBytes: > 0 } m ? $"mod : {m.CodeBytes / 1024.0:0.0} KB" : "";
    public override string StatusPosition => $"blocks : {Project.Stage.AllBlocks().Count():N0}";

    /// <summary>The last mod that was built.</summary>
    public ModResult? LastMod { get; private set; }

    /// <summary>The game's checksum before any changes.</summary>
    public static uint SumOf(NdsRom rom) => (uint)Sums.GetValue(rom.Original, d => Crc32.Compute(d));

    /// <summary>Asks before using a game this mod wasn't made for.</summary>
    public bool Accepts(NdsRom rom)
    {
        uint sum = SumOf(rom);
        var key = $"{sum:X8}";
        if (sum == Info.Crc && rom.Original.Length == Info.Size || _allowed == key) return true;
        var now = ModInfo.For(rom);
        bool same = now.Code == Info.Code && now.Game == Info.Game;
        var r = MessageBox.Show(Owner, same
                ? $"This mod was made for another version of {Info.Game}, or for a copy that was changed differently. Addresses can be different in this one, so the mod may not work or may stop the game.\n\nUse it anyway?"
                : $"This mod was made for {Info.Game} ({Info.Code}), but the open game is {now.Game} ({now.Code}). It will most likely not work.\n\nUse it anyway?",
            "Another game", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return false;
        _allowed = key;
        return true;
    }

    /// <summary>Puts the blocks into a copy of the open game. Shows what's wrong and returns null if it can't.</summary>
    public ModResult? BuildMod(NdsRom rom)
    {
        GameView.FinishTyping();
        if (!Accepts(rom)) return null;
        var was = Mouse.OverrideCursor;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            LastMod = ModBuilder.Build(rom, Project);
            Tell(Said(LastMod));
            RaiseStatus();
            return LastMod;
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = was;
            MessageBox.Show(Owner, ex is BuildError ? ex.Message : "Something went wrong while making the mod.\n\n" + ex.Message, "Couldn't make the mod", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        finally { Mouse.OverrideCursor = was; }
    }

    public static string? Said(ModResult m) => m.Warnings.Count == 0 ? null : string.Join("\n", m.Warnings.Take(6)) + (m.Warnings.Count > 6 ? $"\n…and {m.Warnings.Count - 6} more" : "");

    public override void ShowCode()
    {
        GameView.FinishTyping();
        ShowText(Project.Title + " (code)", new ModCompiler(Project).Compile());
    }

    /// <summary>Adds blocks below the others and shows them.</summary>
    public void AddBlocks(params Block[] blocks)
    {
        Edit(() =>
        {
            double y = Sprite.Scripts.Count == 0 ? 20 : Sprite.Scripts.Max(s => s.Y + BlockArt.Measure(BlockArt.LayoutStack(s.Blocks, 0, 0, Sprite)).Height) + 30;
            Sprite.Scripts.Add(new Script { X = 20, Y = y, Blocks = blocks.ToList() });
        });
        GameView.UpdateLayout();
        GameView.Canvas.Reveal(blocks[0]);
    }
}
