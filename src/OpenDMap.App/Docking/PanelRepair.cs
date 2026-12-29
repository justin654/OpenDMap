using System.Collections.Immutable;

namespace OpenDMap.App;

/// <summary>Makes a sound layout of any that was read from a file.</summary>
internal static class PanelRepair
{
    /// <param name="usual">Says where a panel goes that is missing.</param>
    public static PanelLayout Repair(this PanelLayout read, PanelLayout usual)
    {
        var seen = new HashSet<PanelKind>();
        var sound = read;
        foreach (var side in PanelLayout.Sides)
            sound = sound.With(side, RowsOf(read[side], side, seen));
        foreach (var kind in Enum.GetValues<PanelKind>().Where(k => !seen.Contains(k)))
            sound = Add(sound, usual, kind);
        foreach (var side in PanelLayout.Sides)
            sound = sound.With(side, [.. sound[side].Select(row => WithinLimits(sound, side, row))]);
        return sound;
    }

    /// <summary>Without panels that come a second time and without what is empty then.</summary>
    private static ImmutableArray<PanelRow> RowsOf(ImmutableArray<PanelRow> read, PanelSide side, HashSet<PanelKind> seen)
    {
        var rows = read.Select(row => row with
        {
            Groups = [.. row.Groups.Select(g => g with { Panels = [.. g.Panels.Where(seen.Add)] }).Where(g => !g.Panels.IsEmpty)],
        }).Where(row => !row.Groups.IsEmpty).ToList();
        while (rows.Count > PanelMoves.MostRows(side))
        {
            rows[^2] = rows[^2] with { Groups = [.. rows[^2].Groups, .. rows[^1].Groups] };
            rows.RemoveAt(rows.Count - 1);
        }
        return [.. rows];
    }

    /// <summary>As a tab to one it usually stands with, else as the last group of its usual side.</summary>
    private static PanelLayout Add(PanelLayout layout, PanelLayout usual, PanelKind kind)
    {
        var place = usual.Find(kind);
        var rows = layout[place.Side];
        var with = usual.At(place).Panels;
        for (int row = 0; row < rows.Length; row++)
            for (int group = 0; group < rows[row].Groups.Length; group++)
                if (rows[row].Groups[group] is var there && there.Panels.Any(with.Contains))
                    return layout.With(place.Side, rows.SetItem(row, rows[row] with
                    {
                        Groups = rows[row].Groups.SetItem(group, there with { Panels = there.Panels.Add(kind) }),
                    }));
        var added = usual.At(place) with { Panels = [kind], Front = kind };
        return layout.With(place.Side, rows.IsEmpty ? [usual[place.Side][place.Row] with { Groups = [added] }]
            : rows.SetItem(rows.Length - 1, rows[^1] with { Groups = rows[^1].Groups.Add(added) }));
    }

    private static PanelRow WithinLimits(PanelLayout layout, PanelSide side, PanelRow row)
    {
        bool bottom = side == PanelSide.Bottom, open = row.Groups.Any(g => g.Open);
        return new([.. row.Groups.Select(g => new PanelGroup(g.Panels, FrontOf(layout, g), bottom ? open : g.Open,
            g.Size is { } size ? Math.Clamp(size, 1, PanelLimits.Screen) : null))], bottom
                ? Math.Clamp(row.Size, PanelLimits.LeastBottom, PanelLimits.Screen)
                : Math.Clamp(row.Size, PanelLimits.LeastSide, PanelLimits.MostSide),
            row.Squeezed is { All: >= 0 and <= PanelLimits.Screen, Width: >= PanelLimits.LeastBeside and <= PanelLimits.MostSide }
                ? row.Squeezed : null);
    }

    private static PanelKind FrontOf(PanelLayout layout, PanelGroup group) =>
        layout.Shown(group) is { IsEmpty: false } shown ? shown.Contains(group.Front) ? group.Front : shown[0] : group.Panels[0];
}
