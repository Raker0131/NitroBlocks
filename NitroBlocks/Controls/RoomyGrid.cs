using System.Windows;
using System.Windows.Controls;

namespace NitroBlocks.Controls;

/// <summary>A grid where one column was made wide by somebody. When there's little room it gets smaller, so the rest doesn't go over the edge,
/// and wide again when there's more.</summary>
public sealed class RoomyGrid : Grid
{
    public ColumnDefinition? Wide { get; set; }
    /// <summary>What the other columns need, and the least for this one.</summary>
    public double Others { get; set; }
    public double Least { get; set; }

    protected override Size MeasureOverride(Size room)
    {
        if (Wide != null)
        {
            double most = double.IsFinite(room.Width) ? Math.Max(Least, room.Width - Others) : double.PositiveInfinity;
            if (Wide.MaxWidth != most) Wide.MaxWidth = most;
        }
        return base.MeasureOverride(room);
    }
}
