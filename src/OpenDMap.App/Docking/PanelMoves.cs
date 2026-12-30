using System.Collections.Immutable;

namespace OpenDMap.App;

internal enum DropKind { Tab, Group, Row }

/// <param name="At">For a tab its new group, for a group its new row, for a row only the side counts.</param>
/// <param name="Index">The tab, the group or the row it will stand before.</param>
internal readonly record struct PanelDrop(DropKind Kind, PanelPlace At, int Index);

/// <summary>
/// Every change of a layout. Where a panel ends up must never depend on which ones are closed, for the same change is made to what is
/// shown and to what is kept, and these may differ in that.
/// </summary>
internal static class PanelMoves
{
    public static int MostRows(PanelSide side) => side == PanelSide.Bottom ? 1 : 2;

    /// <param name="panels">One, or all of a group that can be seen.</param>
    public static PanelLayout Move(this PanelLayout layout, ImmutableArray<PanelKind> panels, PanelDrop to)
    {
        var from = layout.Find(panels[0]);
        var (row, group) = (layout[from.Side][from.Row], layout.At(from));
        bool whole = layout.Shown(group).All(panels.Contains);
        var moved = new PanelGroup(panels, panels.Contains(group.Front) ? group.Front : panels[0], group.Open || !whole);
        int index = to.Index;
        if (to.Kind == DropKind.Tab)
            index -= layout.At(to.At).Panels.Take(index).Count(panels.Contains);

        // what is empty now stays for the moment, or the numbers in "to" would be wrong
        var after = layout with { Closed = layout.Closed.Except(panels) };
        after = after.With(from.Side, after[from.Side].SetItem(from.Row,
            row with { Groups = row.Groups.SetItem(from.Group, Without(group, panels, after.Closed)) }));
        var side = to.At.Side;
        after = to.Kind switch
        {
            DropKind.Tab => after.Change(to.At, g => new(g.Panels.InsertRange(index, panels), moved.Front, true, g.Size)),
            DropKind.Group => after.Change(side, to.At.Row, r => r with { Groups = r.Groups.Insert(index, moved) }),
            _ => after.With(side, after[side].Insert(index, new([moved], SizeOfNew(side, from.Side,
                row.Groups.Sum(g => layout.Shown(g).Length) == panels.Length ? row.Size : null)))),
        };
        foreach (var each in PanelLayout.Sides)
            after = after.With(each, after.Tidy(each, panels[0]));
        return side == PanelSide.Bottom ? after.SetOpen(after.Find(panels[0]), true) : after;
    }

    /// <summary>To the front of its tabs. Nothing if it is closed.</summary>
    public static PanelLayout ToFront(this PanelLayout layout, PanelKind kind) =>
        layout.Closed.Contains(kind) ? layout : layout.Change(layout.Find(kind), g => g with { Front = kind });

    /// <summary>Back if it was closed, to the front, and unfolded.</summary>
    public static PanelLayout Open(this PanelLayout layout, PanelKind kind) =>
        (layout with { Closed = layout.Closed.Remove(kind) }).ToFront(kind).SetOpen(layout.Find(kind), true);

    public static PanelLayout Close(this PanelLayout layout, PanelKind kind)
    {
        var after = layout with { Closed = layout.Closed.Add(kind) };
        return after.Change(after.Find(kind), g => g with { Front = NextFront(g, g.Panels, after.Closed) });
    }

    /// <summary>Folds or opens a group. Those at the bottom go together.</summary>
    public static PanelLayout SetOpen(this PanelLayout layout, PanelPlace place, bool open) => place.Side == PanelSide.Bottom
        ? layout.Change(place.Side, place.Row, r => r with { Groups = [.. r.Groups.Select(g => g with { Open = open })] })
        : layout.Change(place, g => g with { Open = open });

    /// <summary>The same places for another workspace: what its usual layout has in front below, and what it folds.</summary>
    public static PanelLayout For(this PanelLayout layout, PanelLayout usual)
    {
        var below = usual.Bottom[0].Groups[0];
        var after = (layout with { Closed = layout.Closed.Remove(below.Front) }).ToFront(below.Front).FoldLike(usual, PanelKind.Properties);
        return after.Bottom.IsEmpty ? after : after.SetOpen(new(PanelSide.Bottom, 0, 0), below.Open);
    }

    /// <summary>If the panel is alone at a side in both.</summary>
    public static PanelLayout FoldLike(this PanelLayout layout, PanelLayout other, PanelKind kind)
    {
        var (here, there) = (layout.Find(kind), other.Find(kind));
        return here.Side != PanelSide.Bottom && there.Side != PanelSide.Bottom && layout.At(here).Panels.Length == 1
            && other.At(there).Panels.Length == 1 ? layout.SetOpen(here, other.At(there).Open) : layout;
    }

    /// <param name="sizes">One for each group of the row; null leaves it as it is.</param>
    public static PanelLayout SetSizes(this PanelLayout layout, PanelSide side, int row, IReadOnlyList<double?> sizes) =>
        layout.Change(side, row, r => r with { Groups = [.. r.Groups.Select((g, i) => g with { Size = sizes[i] ?? g.Size })] });

    public static PanelLayout SetSize(this PanelLayout layout, PanelSide side, int row, double size) =>
        layout.Change(side, row, r => r with { Size = size, Squeezed = null });

    public static PanelLayout Squeeze(this PanelLayout layout, PanelSide side, int row, SqueezedWidth to) =>
        layout.Change(side, row, r => r with { Squeezed = to });

    /// <summary>With all sizes of another layout that has the same groups.</summary>
    public static PanelLayout WithSizes(this PanelLayout layout, PanelLayout other) =>
        PanelLayout.Sides.Aggregate(layout, (all, side) => all.With(side, [.. layout[side].Zip(other[side], (row, sized) =>
            sized with { Groups = [.. row.Groups.Zip(sized.Groups, (group, its) => group with { Size = its.Size })] })]));

    private static PanelLayout Change(this PanelLayout layout, PanelSide side, int row, Func<PanelRow, PanelRow> by) =>
        layout.With(side, layout[side].SetItem(row, by(layout[side][row])));

    private static PanelLayout Change(this PanelLayout layout, PanelPlace place, Func<PanelGroup, PanelGroup> by) =>
        layout.Change(place.Side, place.Row, r => r with { Groups = r.Groups.SetItem(place.Group, by(r.Groups[place.Group])) });

    private static PanelGroup Without(PanelGroup group, ImmutableArray<PanelKind> panels, ImmutableHashSet<PanelKind> closed)
    {
        var left = group.Panels.RemoveRange(panels);
        return group with { Panels = left, Front = left.IsEmpty ? group.Front : NextFront(group, left, closed) };
    }

    /// <summary>The front one if it is still there, else the one that takes its place, else the last.</summary>
    private static PanelKind NextFront(PanelGroup group, ImmutableArray<PanelKind> left, ImmutableHashSet<PanelKind> closed)
    {
        var shown = left.Where(p => !closed.Contains(p)).ToList();
        if (shown.Count == 0)
            return left[0];
        var next = group.Panels.Skip(group.Panels.IndexOf(group.Front)).Where(shown.Contains).ToList();
        return next.Count > 0 ? next[0] : shown[^1];
    }

    /// <param name="old">The size of the row it was in, if that moves as a whole.</param>
    private static double SizeOfNew(PanelSide side, PanelSide from, double? old) => side == PanelSide.Bottom ? UsualPanels.BottomHeight
        : from == PanelSide.Bottom ? UsualPanels.SideWidth : old ?? UsualPanels.SideWidth;

    /// <summary>Without what is empty. Of too many rows those that the moved panel is not in become one.</summary>
    private static ImmutableArray<PanelRow> Tidy(this PanelLayout layout, PanelSide side, PanelKind moved)
    {
        ImmutableArray<PanelRow> rows = [.. layout[side].Select(r => r with { Groups = r.Groups.RemoveAll(g => g.Panels.IsEmpty) })
            .Where(r => !r.Groups.IsEmpty)];
        if (rows.Length <= MostRows(side))
            return rows;
        PanelRow[] others = [.. rows.Where(r => !r.Groups.Any(g => g.Panels.Contains(moved)))];
        if (side == PanelSide.Bottom)
        {
            var only = rows.Except(others).Single();
            return [only with { Groups = [.. only.Groups, .. others.SelectMany(r => r.Groups)] }];
        }
        var joined = new PanelRow([.. others.SelectMany(r => r.Groups)], (others.FirstOrDefault(layout.Shows) ?? others[0]).Size);
        return rows.IndexOf(others[0]) == 0 ? [joined, .. rows.Except(others)] : [.. rows.Except(others), joined];
    }
}
