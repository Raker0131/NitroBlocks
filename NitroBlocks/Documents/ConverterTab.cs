using System.Windows;
using System.Windows.Media;
using NitroBlocks.Views;

namespace NitroBlocks.Documents;

/// <summary>The "Converter" tab: turns the user's pictures, animations and fonts into DS files.</summary>
public sealed class ConverterTab : DocumentBase
{
    static readonly Brush Purple = Frozen(0x8E, 0x44, 0xAD);

    public ConverterView ConverterView { get; }

    public ConverterTab(Window owner)
    {
        Title = "Converter";
        ConverterView = new ConverterView(owner);
    }

    public override bool CanSave => false;
    public override string IconGlyph => "";
    public override Brush IconBrush => Purple;
    public override string ToolTip => "Convert pictures, animations, fonts, sounds, music and text for DS";
    public override FrameworkElement View => ConverterView;
    public override string StatusType => "Converter for DS pictures, sounds and text";
}
