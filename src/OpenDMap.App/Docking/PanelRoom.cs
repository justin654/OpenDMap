using Avalonia;

namespace OpenDMap.App;

/// <summary>How the rows of a layout and the map share the window.</summary>
internal static class PanelRoom
{
    /// <summary>The rows at the sides that can be seen, and what they leave between them.</summary>
    public static (Dictionary<(PanelSide Side, int Row), Rect> Rows, Rect Between) Sides(this PanelLayout layout, Size all)
    {
        PanelSide[] sides = [PanelSide.Left, PanelSide.Right];
        var shown = sides.SelectMany(side => layout[side].Select((row, i) => (Side: side, Number: i, Row: row)))
            .Where(r => layout.Shows(r.Row)).ToList();
        double[] widths = [.. shown.Select(r => r.Row.WidthIn(all.Width))];
        double room = all.Width - PanelLimits.LeastMapWidth;
        if (widths.Sum() > room)
            widths = PanelStack.Share(room, [.. widths.Select(w => (w, PanelLimits.LeastBeside))]);
        var places = new Dictionary<(PanelSide, int), Rect>();
        var between = new Rect(all);
        foreach (var (row, width) in shown.Zip(widths))
        {
            bool left = row.Side == PanelSide.Left;
            places[(row.Side, row.Number)] = new(left ? between.X : between.Right - width, 0, width, all.Height);
            between = between.Deflate(left ? new Thickness(width, 0, 0, 0) : new(0, 0, width, 0));
        }
        return (places, between);
    }

    /// <summary>The row below the map while it is open.</summary>
    public static double BottomHeight(double wanted, double all) =>
        Math.Max(PanelLimits.LeastBottom, Math.Min(wanted, all - PanelLimits.LeastMapHeight));

    /// <summary>Of the row that a panel is in; the one at the bottom has to be open.</summary>
    public static Rect RowOf(this PanelLayout layout, PanelKind kind, Size all)
    {
        var (side, row, _) = layout.Find(kind);
        var (rows, between) = layout.Sides(all);
        if (side != PanelSide.Bottom)
            return rows[(side, row)];
        double height = BottomHeight(layout.Bottom[row].Size, all.Height);
        return new(between.X, all.Height - height, between.Width, height);
    }

    /// <summary>Of the group at the bottom that a panel is in.</summary>
    public static Rect GroupBelow(this PanelLayout layout, PanelKind kind, Size all)
    {
        var (row, place) = (layout.Bottom[0], layout.RowOf(kind, all));
        var groups = row.Groups.Where(g => layout.Shown(g).Length > 0).ToList();
        double[] widths = PanelStack.WidthsBeside(place.Width, groups.Select(g => g.Size));
        int which = groups.FindIndex(g => g.Panels.Contains(kind));
        return new(place.X + widths.Take(which).Sum(), place.Y, widths[which], place.Height);
    }
}
