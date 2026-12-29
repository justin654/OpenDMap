using System.Collections.Immutable;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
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

    public PanelArea()
    {
        Panels.ForEachItem(LogicalChildren.Add, panel => LogicalChildren.Remove(panel), () => { });
        Drag = new(this);
        Edges = new(this);
        Children.Add(Drag);
    }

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

    internal PanelDrag Drag { get; }
    internal EdgeDrag Edges { get; }
    internal bool IsDragging => Drag.Active || Edges.Active;
    internal IReadOnlyList<PanelRowView> Rows => rows;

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
            Drag.Cancel();
            field = value;
            Renew();
        }
    } = UsualPanels.For(Workspace.Objects, 0);

    /// <summary>The panels are hidden, all with their headers. They keep their places.</summary>
    internal bool OnlyMiddle
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Renew();
        }
    }

    private PanelLayout Seen => OnlyMiddle ? Layout with { Closed = [.. Panels.Select(p => p.Kind)] } : Layout;

    /// <summary>Something in a header was pressed and is being moved.</summary>
    internal void BeginDrag(ImmutableArray<PanelKind> panels, Control header, PointerEventArgs e)
    {
        Changing?.Invoke();
        Drag.Begin(panels, header, e);
    }

    internal void CancelDrag()
    {
        if (!Drag.Cancel())
            Edges.Cancel();
    }

    /// <summary>A header was pressed, and the letters after that are for the tools again.</summary>
    internal void EndTyping()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            Home?.Focus();
    }

    internal void Change(Func<PanelLayout, PanelLayout> by)
    {
        Changing?.Invoke();
        Layout = by(Layout);
        Changed?.Invoke(by);
    }

    private void Renew()
    {
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        bool within = focus?.GetFocusedElement() is Visual at && this.IsVisualAncestorOf(at);
        ShowRows();
        if (within && focus!.GetFocusedElement() is not Visual { IsEffectivelyVisible: true })
            Home?.Focus();
    }

    /// <summary>A row that shows the same panels stays, so that nothing in it is made anew.</summary>
    private void ShowRows()
    {
        var (before, seen) = (rows, Seen);
        rows = [.. PanelLayout.Sides.SelectMany(side => seen[side].Where(seen.Shows).Select(row =>
            before.Find(r => r.Side == side && r.Text == seen.TextOf(row)) ?? new PanelRowView(this, side, seen, row)))];
        foreach (var old in before.Except(rows))
        {
            old.Empty();
            Children.RemoveAll([old, old.Edge]);
        }
        foreach (var added in rows.Except(before))
            Add(added);
        foreach (var row in rows)
            row.Show(Layout);
        InvalidateMeasure(); // a row alone would keep the height it had when it was folded
    }

    // a method of its own, or the handlers would hold on to the rows before
    private void Add(PanelRowView row)
    {
        row.Edge.Began += () => sizesBefore = [.. rows.Select(SizeOf)];
        row.Edge.Moved += by => Resize(row, by);
        Edges.Watch(row.Edge);
        Children.AddRange([row, row.Edge]);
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
        var (sides, middle) = Seen.Sides(all);
        var places = new List<(Control, Rect)> { (Drag, new(all)) };
        foreach (var row in rows.Where(r => r.Side != PanelSide.Bottom))
        {
            var place = sides[(row.Side, row.Place.Row)];
            places.Add((row, place));
            places.Add((row.Edge, new(row.Side == PanelSide.Left ? place.Right - inner : place.X + inner - edge, 0, edge, all.Height)));
        }
        if (rows.Find(r => r.Side == PanelSide.Bottom) is { } below)
        {
            double height = HeightOf(below, middle.Width, all.Height);
            middle = middle.WithHeight(all.Height - height);
            places.Add((below, new(middle.X, middle.Bottom, middle.Width, height)));
            places.Add((below.Edge, new(middle.X, middle.Bottom + inner - edge, middle.Width, edge)));
        }
        places.Add((Middle!, middle));
        return places;
    }

    private double HeightOf(PanelRowView below, double width, double all)
    {
        if (below.IsOpen)
            return PanelRoom.BottomHeight(Layout.Bottom[0].Size, all);
        below.Measure(new(width, double.PositiveInfinity));
        return below.DesiredSize.Height;
    }

    private static double SizeOf(PanelRowView row) => row.Side == PanelSide.Bottom ? row.Bounds.Height : row.Bounds.Width;

    /// <summary>In a window too small for all sides the others stay as they are, but not for good: they have their own size again in a
    /// larger one.</summary>
    private void Resize(PanelRowView dragged, double by)
    {
        int which = rows.IndexOf(dragged);
        if (which < 0 || which >= sizesBefore.Length)
            return;
        double before = sizesBefore[which];
        var (side, row, _) = dragged.Place;
        if (side == PanelSide.Bottom)
        {
            Layout = Layout.SetSize(side, row, PanelRoom.BottomHeight(before - by, Bounds.Height));
            return;
        }
        var others = rows.Zip(sizesBefore).Where(r => r.First != dragged && r.First.Side != PanelSide.Bottom).ToList();
        double room = Bounds.Width - PanelLimits.LeastMapWidth - others.Sum(o => o.Second);
        double wanted = Math.Min(side == PanelSide.Left ? before + by : before - by, PanelLimits.MostSide);
        double least = Math.Min(before, PanelLimits.LeastSide); // in a small window it may have less already
        var after = Layout.SetSize(side, row, Math.Max(least, Math.Min(wanted, room)));
        foreach (var (other, width) in others)
            if (after[other.Side][other.Place.Row].Size > width + 1)
                after = after.Squeeze(other.Side, other.Place.Row, new(Bounds.Width, width));
        Layout = after;
    }
}
