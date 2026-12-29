using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace OpenDMap.App;

/// <summary>The map with the panels around it, where a layout says.</summary>
public sealed class PanelArea : Panel
{
    /// <summary>At each side from the outside to the inside.</summary>
    private List<PanelRowView> rows = [];
    /// <summary>Where the middle was, in an area of what size.</summary>
    private (Rect Middle, Size All) last;
    /// <summary>The sizes of the rows when an edge was pressed.</summary>
    private double[] sizesBefore = [];

    public PanelArea() => Panels.ForEachItem(LogicalChildren.Add, panel => LogicalChildren.Remove(panel), () => { });

    /// <summary>The map with its messages. It is set once and never moved.</summary>
    public Control? Middle
    {
        get;
        set
        {
            field = value;
            Children.Insert(0, value!);
        }
    }

    /// <summary>Only some of them can be seen, and those by a <see cref="Slot"/>.</summary>
    public AvaloniaList<DockedPanel> Panels { get; } = [];

    /// <summary>Gets the keys if the control that had them is gone.</summary>
    internal Control? Home { get; set; }

    /// <summary>The user is about to change something in here: what is being typed has to end.</summary>
    internal event Action? Changing;
    /// <summary>What the user did, to be done to the layout that is kept too.</summary>
    internal event Action<Func<PanelLayout, PanelLayout>>? Changed;
    /// <summary>From where to where. Not if the window has changed its size.</summary>
    internal event Action<Rect, Rect>? MiddleMoved;

    /// <summary>Shown at once.</summary>
    internal PanelLayout Layout
    {
        get;
        set
        {
            field = value;
            var focus = TopLevel.GetTopLevel(this)?.FocusManager;
            bool within = focus?.GetFocusedElement() is Visual at && this.IsVisualAncestorOf(at);
            ShowRows();
            if (within && focus!.GetFocusedElement() is not Visual { IsEffectivelyVisible: true })
                Home?.Focus();
        }
    } = UsualPanels.For(Workspace.Objects, 0);

    internal void Change(Func<PanelLayout, PanelLayout> by)
    {
        Changing?.Invoke();
        Layout = by(Layout);
        Changed?.Invoke(by);
    }

    /// <summary>A row that shows the same panels stays, so that nothing in it is made anew.</summary>
    private void ShowRows()
    {
        var before = rows;
        rows = [.. PanelLayout.Sides.SelectMany(side => Layout[side].Where(Layout.Shows).Select(row =>
            before.Find(r => r.Side == side && r.Text == Layout.TextOf(row)) ?? new PanelRowView(this, side, Layout, row)))];
        foreach (var old in before.Except(rows))
        {
            old.Empty();
            Children.RemoveAll([old, old.Edge]);
        }
        foreach (var added in rows.Except(before))
        {
            added.Edge.Began += () => sizesBefore = [.. rows.Select(SizeOf)];
            added.Edge.Moved += by => Resize(added, by);
            Children.AddRange([added, added.Edge]);
        }
        foreach (var row in rows)
            row.Show(Layout);
        InvalidateMeasure(); // a row alone would keep the height it had when it was folded
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var (control, place) in Places(available))
            control.Measure(place.Size);
        return available;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var middle = last.Middle;
        foreach (var (control, place) in Places(final))
        {
            control.Arrange(place);
            if (control == Middle)
                middle = place;
        }
        var before = last;
        last = (middle, final);
        if (before.All == final && before.Middle != middle)
            MiddleMoved?.Invoke(before.Middle, middle);
        return final;
    }

    private List<(Control Control, Rect Place)> Places(Size all)
    {
        const double edge = PanelEdge.Wide, inner = 3; // of the edge lie over the row, the rest over the map
        var places = new List<(Control, Rect)>();
        double left = 0, right = all.Width, bottom = all.Height;
        var sides = rows.Where(r => r.Side != PanelSide.Bottom).ToList();
        double[] widths = [.. sides.Select(r => Layout[r.Side][r.Place.Row].Size)];
        if (widths.Sum() > all.Width - PanelLimits.LeastMapWidth)
            widths = PanelStack.Share(all.Width - PanelLimits.LeastMapWidth, [.. widths.Select(w => (w, PanelLimits.LeastBeside))]);
        foreach (var (row, width) in sides.Zip(widths))
        {
            bool atLeft = row.Side == PanelSide.Left;
            if (!atLeft)
                right -= width;
            places.Add((row, new(atLeft ? left : right, 0, width, all.Height)));
            if (atLeft)
                left += width;
            places.Add((row.Edge, new(atLeft ? left - inner : right + inner - edge, 0, edge, all.Height)));
        }
        if (rows.Find(r => r.Side == PanelSide.Bottom) is { } below)
        {
            double height = HeightOf(below, right - left, all.Height);
            bottom -= height;
            places.Add((below, new(left, bottom, right - left, height)));
            places.Add((below.Edge, new(left, bottom + inner - edge, right - left, edge)));
        }
        places.Add((Middle!, new(left, 0, right - left, bottom)));
        return places;
    }

    private double HeightOf(PanelRowView below, double width, double all)
    {
        if (below.IsOpen)
            return Math.Max(PanelLimits.LeastBottom, Math.Min(Layout.Bottom[0].Size, all - PanelLimits.LeastMapHeight));
        below.Measure(new(width, double.PositiveInfinity));
        return below.DesiredSize.Height;
    }

    private static double SizeOf(PanelRowView row) => row.Side == PanelSide.Bottom ? row.Bounds.Height : row.Bounds.Width;

    /// <summary>All sides keep the width they have now, for in a small window it may be less than what was chosen.</summary>
    private void Resize(PanelRowView dragged, double by)
    {
        int which = rows.IndexOf(dragged);
        if (which < 0 || which >= sizesBefore.Length)
            return;
        double before = sizesBefore[which];
        var sizes = rows.Select((row, i) => (row.Place, Size: sizesBefore[i])).Where(s => s.Place.Side != PanelSide.Bottom).ToList();
        if (dragged.Side == PanelSide.Bottom)
        {
            double room = Bounds.Height - PanelLimits.LeastMapHeight;
            sizes = [(dragged.Place, Math.Max(PanelLimits.LeastBottom, Math.Min(before - by, room)))];
        }
        else
        {
            double room = Bounds.Width - PanelLimits.LeastMapWidth - sizes.Sum(s => s.Size) + before;
            double wanted = Math.Min(dragged.Side == PanelSide.Left ? before + by : before - by, PanelLimits.MostSide);
            double least = Math.Min(before, PanelLimits.LeastSide); // in a small window it may have less already
            sizes[which] = (dragged.Place, Math.Max(least, Math.Min(wanted, room)));
        }
        Change(layout => sizes.Aggregate(layout, (l, s) => l.SetSize(s.Place.Side, s.Place.Row, s.Size)));
    }
}
