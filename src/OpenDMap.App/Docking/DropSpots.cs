using System.Collections.Immutable;
using Avalonia;

namespace OpenDMap.App;

/// <param name="Mark">The place it means, in the area.</param>
/// <param name="Bar">Between what it goes, unless the mark says it all.</param>
internal readonly record struct DropSpot(PanelDrop Drop, Rect Mark, Rect Bar = default);

/// <summary>Where panels land if they are let go at some point.</summary>
internal static class DropSpots
{
    /// <summary>How near the mouse has to be: to the side of a row, to an empty side, to the end of a folded header.</summary>
    private const double Beside = 24, ToEmpty = 48, OfHeader = 8;
    private const double Bar = 4;

    /// <summary>Null if they would stay where they are or can't be put there.</summary>
    public static DropSpot? At(PanelArea area, ImmutableArray<PanelKind> panels, Point at)
    {
        var spot = area.Rows.FirstOrDefault(r => r.Bounds.Contains(at)) is { } row
            ? InRow(area, panels, row, at) : AtEmpty(area, panels, at);
        return spot is { } found && area.Layout.Move(panels, found.Drop).ToString() != area.Layout.ToString() ? found : null;
    }

    private static Rect PlaceOf(PanelArea area, Visual part) => new(part.TranslatePoint(default, area) ?? default, part.Bounds.Size);

    private static DropSpot InRow(PanelArea area, ImmutableArray<PanelKind> panels, PanelRowView row, Point at)
    {
        bool below = row.Side == PanelSide.Bottom;
        var (view, place) = row.Views.Select(v => (View: v, Place: PlaceOf(area, v)))
            .Last(g => g.View == row.Views[0] || (below ? g.Place.X <= at.X : g.Place.Y <= at.Y));
        var head = PlaceOf(area, view.Head);
        bool folded = !below && !view.IsOpen;
        bool onTop = folded && at.Y < head.Y + OfHeader;
        bool onEnd = folded && view == row.Views[^1] && at.Y >= head.Bottom - OfHeader;
        if (at.Y < head.Bottom && !onTop && !onEnd)
            return AmongTabs(area, view, place.Intersect(row.Bounds), at);
        if (!below && BesideRow(area, panels, row, at) is { } beside)
            return beside;

        bool before = below ? at.X < place.Center.X : onTop || !onEnd && at.Y < (head.Bottom + place.Bottom) / 2;
        var drop = new PanelDrop(DropKind.Group, view.Place, view.Place.Group + (before ? 0 : 1));
        return below ? new(drop, area.Layout.Move(panels, drop).GroupBelow(panels[0], area.Bounds.Size))
            : AtSide(row, view, place, drop, before);
    }

    /// <summary>Above or below a group. How high it will be there depends on what it shows, so a half of the group stands for it.</summary>
    private static DropSpot AtSide(PanelRowView row, PanelGroupView view, Rect place, PanelDrop drop, bool above)
    {
        double line = Math.Clamp((above ? place.Y : place.Bottom) - Bar / 2, row.Bounds.Y, row.Bounds.Bottom - Bar);
        var bar = new Rect(place.X, line, place.Width, Bar);
        var free = new Rect(place.BottomLeft, row.Bounds.BottomRight);
        if (!above && view == row.Views[^1] && free.Height > ToEmpty)
            return new(drop, free, bar);
        var half = place.WithHeight(place.Height / 2).Translate(new(0, above ? 0 : place.Height / 2));
        return new(drop, view.IsOpen ? half.Intersect(row.Bounds) : bar, bar);
    }

    private static DropSpot AmongTabs(PanelArea area, PanelGroupView view, Rect mark, Point at)
    {
        // in a narrow group they stand in several lines
        var line = view.Tabs.Select(t => (t.Kind, Place: PlaceOf(area, t.Tab))).GroupBy(t => t.Place.Y)
            .MinBy(l => Math.Abs(l.First().Place.Center.Y - at.Y))!;
        var (kind, tab) = line.FirstOrDefault(t => at.X < t.Place.Center.X, line.Last());
        bool before = at.X < tab.Center.X;
        int index = area.Layout.At(view.Place).Panels.IndexOf(kind) + (before ? 0 : 1);
        return new(new(DropKind.Tab, view.Place, index), mark, new((before ? tab.X : tab.Right) - Bar / 2, tab.Y, Bar, tab.Height));
    }

    /// <summary>A new row at the outer or inner side of one, if there may be one more.</summary>
    private static DropSpot? BesideRow(PanelArea area, ImmutableArray<PanelKind> panels, PanelRowView row, Point at)
    {
        var all = area.Layout[row.Side];
        if (all.Count(r => r.Groups.SelectMany(g => area.Layout.Shown(g)).Except(panels).Any()) >= PanelMoves.MostRows(row.Side))
            return null;
        var (toLeft, toRight) = (at.X - row.Bounds.X, row.Bounds.Right - at.X);
        var (outer, inner) = row.Side == PanelSide.Left ? (toLeft, toRight) : (toRight, toLeft);
        var rows = area.Rows.Where(r => r.Side == row.Side).ToList();
        return outer < Beside && row == rows[0] ? NewRow(area, panels, row.Side, 0)
            : inner < Beside && row == rows[^1] ? NewRow(area, panels, row.Side, all.Length) : null;
    }

    private static DropSpot? AtEmpty(PanelArea area, ImmutableArray<PanelKind> panels, Point at)
    {
        foreach (var side in PanelLayout.Sides)
        {
            double far = side switch
            {
                PanelSide.Left => at.X,
                PanelSide.Right => area.Bounds.Width - at.X,
                _ => area.Bounds.Height - at.Y,
            };
            if (far < ToEmpty && !area.Layout[side].Any(area.Layout.Shows))
                return NewRow(area, panels, side, 0);
        }
        return null;
    }

    private static DropSpot NewRow(PanelArea area, ImmutableArray<PanelKind> panels, PanelSide side, int index)
    {
        var drop = new PanelDrop(DropKind.Row, new(side, 0, 0), index);
        return new(drop, area.Layout.Move(panels, drop).RowOf(panels[0], area.Bounds.Size));
    }
}
