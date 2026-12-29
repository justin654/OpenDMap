using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace OpenDMap.App;

/// <summary>Gives the groups of a row their room: from top to bottom at a side, side by side at the bottom.</summary>
internal sealed class PanelStack : Panel
{
    /// <summary>What a group counts that the user gave no size.</summary>
    private const double Usual = 240;

    private readonly bool sideBySide;
    private readonly ImmutableArray<PanelGroupView> views;
    private readonly PanelEdge[] edges;
    /// <summary>Of the contents, and with the headers.</summary>
    private double[] sizes = [], whole = [];

    public PanelStack(ImmutableArray<PanelGroupView> views, bool sideBySide)
    {
        (this.views, this.sideBySide) = (views, sideBySide);
        foreach (var view in views)
            view.WishChanged += InvalidateMeasure;
        edges = [.. Enumerable.Range(0, views.Length - 1).Select(NewEdge)];
        Children.AddRange(views);
        Children.AddRange(edges);
    }

    /// <summary>One below or right of each group but the last.</summary>
    public IReadOnlyList<PanelEdge> Edges => edges;

    /// <summary>What can be seen: around it is something that scrolls and has no end.</summary>
    public Size Room
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            InvalidateMeasure();
        }
    }

    /// <summary>An edge was dragged. A size for each group, null for those that have none.</summary>
    public event Action<double?[]>? Resized;

    /// <summary>After what the groups show has changed.</summary>
    public void Update()
    {
        for (int i = 0; i < edges.Length; i++)
            edges[i].IsHitTestVisible = Beside(i) is not null;
        InvalidateMeasure();
    }

    /// <summary>
    /// Everyone gets a part of the room by weight. Who would get too little gets the least instead, and the others share the rest.
    /// </summary>
    internal static double[] Share(double room, IReadOnlyList<(double Weight, double Least)> parts)
    {
        double[] got = new double[parts.Count];
        var open = Enumerable.Range(0, parts.Count).ToList();
        while (open.Count > 0)
        {
            double all = open.Sum(i => parts[i].Weight);
            var small = open.Where(i => room * parts[i].Weight / all < parts[i].Least).ToList();
            foreach (int i in small.Count == 0 ? open : small)
                got[i] = small.Count == 0 ? room * parts[i].Weight / all : parts[i].Least;
            if (small.Count == 0)
                break;
            room -= small.Sum(i => got[i]);
            open.RemoveAll(small.Contains);
        }
        return got;
    }

    /// <summary>How wide the groups at the bottom are.</summary>
    /// <param name="sizes">What the user gave them, if anything.</param>
    internal static double[] WidthsBeside(double room, IEnumerable<double?> sizes) =>
        Share(room, [.. sizes.Select(size => (size ?? Usual, PanelLimits.LeastBeside))]);

    protected override Size MeasureOverride(Size available)
    {
        foreach (var edge in edges)
            edge.Measure(available);
        if (sideBySide)
        {
            whole = sizes = WidthsBeside(Room.Width, views.Select(v => v.Size));
            for (int i = 0; i < views.Length; i++)
                views[i].Measure(new(whole[i], Room.Height));
            return new(whole.Sum(), views.Max(v => v.DesiredSize.Height));
        }
        double[] heads = [.. views.Select(v => v.HeadHeight(available.Width))];
        sizes = Heights(available.Width, Room.Height - heads.Sum());
        whole = [.. heads.Zip(sizes, (head, size) => head + size)];
        for (int i = 0; i < views.Length; i++)
            views[i].Measure(new(available.Width, whole[i]));
        return new(available.Width, whole.Sum());
    }

    protected override Size ArrangeOverride(Size final)
    {
        const double half = PanelEdge.Wide / 2;
        double at = 0;
        for (int i = 0; i < views.Length; i++)
        {
            views[i].Arrange(sideBySide ? new(at, 0, whole[i], final.Height) : new(0, at, final.Width, whole[i]));
            at += whole[i];
            if (i < edges.Length)
                edges[i].Arrange(sideBySide ? new(at - half, 0, PanelEdge.Wide, final.Height)
                    : new(0, at - half, final.Width, PanelEdge.Wide));
        }
        return final;
    }

    /// <summary>How high the contents are, from the most to the least urgent wish.</summary>
    private double[] Heights(double width, double room)
    {
        double[] heights = new double[views.Length];
        List<(int View, double Weight, double Least)> own = [], wishes = [], others = [];
        for (int i = 0; i < views.Length; i++)
        {
            var view = views[i];
            if (!view.IsOpen)
                continue;
            if (HasOwnHeight(view))
                own.Add((i, Math.Max(1, view.Wish(width)), LeastOf(view, width)));
            else if (view is { IsAlone: true, Size: null, Front.Fits: true })
                wishes.Add((i, Math.Max(1, view.Wish(width)), LeastOf(view, width)));
            else
                others.Add((i, view.Size ?? Usual, LeastOf(view, width)));
        }
        double left = room - others.Sum(o => o.Least) - wishes.Sum(w => w.Weight);
        Give(own, Math.Clamp(left, own.Sum(o => o.Least), own.Sum(o => o.Weight)));
        room -= own.Sum(o => heights[o.View]);
        Give(wishes, Math.Min(room - others.Sum(o => o.Least), wishes.Sum(w => w.Weight)));
        Give(others, room - wishes.Sum(w => heights[w.View]));
        return heights;

        void Give(List<(int View, double Weight, double Least)> to, double part)
        {
            double[] got = Share(part, [.. to.Select(t => (t.Weight, t.Least))]);
            for (int i = 0; i < got.Length; i++)
                heights[to[i].View] = got[i];
        }
    }

    private static bool HasOwnHeight(PanelGroupView view) => view is { IsAlone: true, Front.OwnHeight: true };

    private static double LeastOf(PanelGroupView view, double width) => view.Front switch
    {
        { Fits: true } front => Math.Min(front.Least, view.Wish(width)),
        var front => front.Least,
    };

    private PanelEdge NewEdge(int index)
    {
        var edge = new PanelEdge(sideBySide);
        if (sideBySide) // else the headers are line enough
            edge.Child = new Border { Width = 1, Background = Colours.Line };
        double[] before = [];
        edge.Began += () =>
        {
            before = [.. sizes];
            // the last one takes what nobody wanted, or all would grow as soon as they have sizes
            if (!sideBySide && Enumerable.Range(0, views.Length).LastOrDefault(CanChange, -1) is var last and >= 0)
                before[last] += Math.Max(0, Room.Height - whole.Sum());
        };
        edge.Moved += by =>
        {
            if (Beside(index) is not var (first, second))
                return;
            double[] after = [.. before];
            by = Math.Clamp(by, Math.Min(0, Least(first) - before[first]), Math.Max(0, before[second] - Least(second)));
            (after[first], after[second]) = (before[first] + by, before[second] - by);
            Resized?.Invoke([.. after.Select((size, i) => CanChange(i) ? size : (double?)null)]);
        };
        return edge;

        double Least(int i) => sideBySide ? PanelLimits.LeastBeside : LeastOf(views[i], Bounds.Width);
    }

    private bool CanChange(int view) => views[view].IsOpen && (sideBySide || !HasOwnHeight(views[view]));

    /// <summary>The two groups that an edge takes from and gives to: the next ones that can change.</summary>
    private (int First, int Second)? Beside(int edge)
    {
        int first = edge, second = edge + 1;
        while (first >= 0 && !CanChange(first))
            first--;
        while (second < views.Length && !CanChange(second))
            second++;
        return first < 0 || second == views.Length ? null : (first, second);
    }
}

/// <summary>A row of groups. It scrolls when not even the least heights fit.</summary>
internal sealed class PanelRowView : Border
{
    private readonly PanelArea area;
    private readonly PanelStack stack;

    public PanelRowView(PanelArea area, PanelSide side, PanelLayout layout, PanelRow row)
    {
        this.area = area;
        (Side, Text) = (side, layout.TextOf(row));
        bool bottom = side == PanelSide.Bottom;
        Views = [.. row.Groups.Select(layout.Shown).Where(shown => !shown.IsEmpty).Select(shown => new PanelGroupView(area, shown))];
        stack = new(Views, bottom);
        stack.Resized += Resize;
        foreach (var edge in stack.Edges)
            area.Edges.Watch(edge);
        Edge = new(!bottom);
        Background = Colours.Panel;
        BorderBrush = Colours.Line;
        BorderThickness = side switch { PanelSide.Left => new(0, 0, 1, 0), PanelSide.Right => new(1, 0, 0, 0), _ => default };
        Child = new ScrollViewer
        {
            Content = stack,
            HorizontalScrollBarVisibility = bottom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = bottom ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
        };
    }

    public PanelSide Side { get; }
    public ImmutableArray<PanelGroupView> Views { get; }
    /// <summary>What <see cref="PanelLayout.TextOf"/> says about it.</summary>
    public string Text { get; }
    /// <summary>Between it and what lies further inside the window.</summary>
    public PanelEdge Edge { get; }
    public bool IsOpen => Views.Any(v => v.IsOpen);
    public PanelPlace Place => Views[0].Place;

    public void Show(PanelLayout layout)
    {
        foreach (var view in Views)
            view.Show(layout);
        Edge.IsVisible = Side != PanelSide.Bottom || IsOpen;
        stack.Update();
    }

    public void Empty()
    {
        foreach (var view in Views)
            view.Empty();
    }

    protected override Size MeasureOverride(Size available)
    {
        stack.Room = available;
        return base.MeasureOverride(available);
    }

    private void Resize(double?[] sizes)
    {
        var place = Place;
        double?[] all = new double?[area.Layout[place.Side][place.Row].Groups.Length];
        for (int i = 0; i < Views.Length; i++)
            all[Views[i].Place.Group] = sizes[i];
        area.Layout = area.Layout.SetSizes(place.Side, place.Row, all);
    }
}
