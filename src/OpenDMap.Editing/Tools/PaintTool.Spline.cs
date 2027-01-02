using System.Collections.Immutable;
using OpenDMap.Formats;
using Point = (double X, double Y);

namespace OpenDMap.Editing;

/// <summary>Curved roads, trails and rivers on <see cref="PaintTool"/>: a Catmull-Rom curve through clicked nodes, painted by Apply.</summary>
public sealed partial class PaintTool
{
    private const double NodeHitRadiusPx = 20.0;
    private const long DoubleClickMs = 420;

    private readonly List<Point> splineNodes = [];
    private int draggedSplineNode = -1;
    /// <summary>The press was a double click on the last node: the release applies the spline.</summary>
    private bool commitSplineOnRelease;
    private (int Node, long Tick) lastNodeClick = (-1, 0);
    private Point? splineHover;

    /// <summary>Applying a spline also scatters props along both banks.</summary>
    public bool SplineProps { get; set; }
    /// <summary>Least cells between bank props.</summary>
    public int SplinePropSpacing { get; set => field = Math.Clamp(value, 2, 24); } = 4;
    /// <summary>The props to scatter along the banks: the Scatter pool or the Library pick.</summary>
    public Func<IReadOnlyList<MapObject>>? SplinePropPool { get; set; }

    public int SplineNodeCount => splineNodes.Count;
    public bool HasSplineInProgress => Shape == PaintShape.Spline && splineNodes.Count > 0;
    /// <summary>Nodes were added, removed, cleared or applied.</summary>
    public event Action? SplineChanged;

    private void SplineDown(ToolPoint at)
    {
        var point = OnGround(at);
        splineHover = point;
        int hit = FindSplineNode(point);
        if (at.Right)
        {
            RemoveSplineNode(hit >= 0 ? hit : splineNodes.Count - 1);
            return;
        }
        long now = Environment.TickCount64;
        commitSplineOnRelease = hit >= 1 && hit == splineNodes.Count - 1 && lastNodeClick.Node == hit && now - lastNodeClick.Tick <= DoubleClickMs;
        Active = true;
        if (commitSplineOnRelease)
            return;
        if (hit < 0)
        {
            splineNodes.Add(point);
            hit = splineNodes.Count - 1;
            SplineChanged?.Invoke();
        }
        draggedSplineNode = hit;
        lastNodeClick = (hit, now);
        RefreshSplinePreview();
    }

    private void SplineMove(ToolPoint at)
    {
        splineHover = Ground is null ? null : OnGround(at);
        if (draggedSplineNode >= 0 && splineHover is { } point)
            splineNodes[draggedSplineNode] = point;
        ShowPlace(at);
    }

    private void SplineUp(ToolPoint at)
    {
        if (!Active)
            return;
        Active = false;
        if (draggedSplineNode >= 0)
            splineNodes[draggedSplineNode] = OnGround(at);
        draggedSplineNode = -1;
        if (commitSplineOnRelease)
            CommitSpline();
        else
            RefreshSplinePreview();
    }

    public bool RemoveLastSplineNode() => RemoveSplineNode(splineNodes.Count - 1);

    private bool RemoveSplineNode(int node)
    {
        if (node < 0)
            return false;
        splineNodes.RemoveAt(node);
        NodesTakenAway();
        return true;
    }

    public void ClearSpline()
    {
        if (splineNodes.Count == 0)
            return;
        splineNodes.Clear();
        NodesTakenAway();
    }

    private void NodesTakenAway()
    {
        draggedSplineNode = -1;
        SplineChanged?.Invoke();
        RefreshSplinePreview();
    }

    /// <summary>Paints the curve as a brush stroke along it, with the bank props, as one step; a closed one comes back to the start.</summary>
    public bool CommitSpline(bool closed = false)
    {
        if (WhyNoSpline() is { } why)
        {
            Refuse(why);
            return false;
        }
        var curve = SplineMath.Evaluate(splineNodes, closed: closed);
        if (curve.Length < 2)
            return false;
        start = new(splineNodes[0].X + Ground!.Place.Left, splineNodes[0].Y + Ground.Place.Top, false, false, false, false);
        var painting = stroke = NewStroke(start, "Spline");
        foreach (var point in curve.AsSpan()[..^1])
            Advance(painting, point);
        Draw(curve[^1]);
        var pool = BankPool();
        bool painted = !ReferenceEquals(Editor.State, painting.Edits.Before);
        var banks = pool.Count == 0 || !painted ? [] : BankCells(curve, painting.On.HasRim);
        var symmetry = Symmetry;
        if (!EndStroke(keep: true, s => PlaceBankProps(s, banks, pool, symmetry)))
            return false;
        ClearSpline();
        return painted;
    }

    private string? WhyNoSpline() => Ground is null ? "This map's ground is missing"
        : splineNodes.Count < 2 ? "Click at least 2 points on the map to paint a curve"
        : !Erase && Source is null && SourceName.Length == 0 ? "Choose a texture" : null;

    private IReadOnlyList<MapObject> BankPool() => !Erase && SplineProps ? SplinePropPool?.Invoke() ?? [] : [];

    private ImmutableArray<(int CellX, int CellY)> BankCells(ImmutableArray<Point> curve, bool rim)
    {
        var place = Ground!.Place;
        return SplineMath.SampleBankCells([.. curve.Select(p => (p.X + place.Left, p.Y + place.Top))], Editor.State.Places,
            rim ? Size + 2 * EdgeSize : Size, SplinePropSpacing);
    }

    private static MapState PlaceBankProps(MapState state, ImmutableArray<(int CellX, int CellY)> banks, IReadOnlyList<MapObject> pool,
        SymmetryMode symmetry)
    {
        var things = new List<MapThing>();
        var taken = new HashSet<(int X, int Y)>();
        for (int i = 0; i < banks.Length; i++)
        {
            var (cx, cy) = banks[i];
            // the same prop for the same place
            var proto = pool[(unchecked((cx * 73856093) ^ (cy * 19349663) ^ (i * 83492791)) & 0x7FFFFFFF) % pool.Count];
            foreach (var (x, y) in Editing.Symmetry.Cells(symmetry, state.Places, cx, cy, clampInside: true))
            {
                if (!taken.Add((x, y)) || state.Cells[x, y].IsBlocked || state.Flooded?[x, y].IsBlocked == true)
                    continue;
                var middle = state.Places.CellMiddle(x, y);
                MapThing placed = proto switch
                {
                    CoverObject c => c with { X = x, Y = y, OnGround = state.Version >= 1006 && c.OnGround },
                    SceneObject s => s with { X = x, Y = y },
                    EffectObject e => (e with { X = middle.X, Y = middle.Y }).FitTo(state.Version),
                    _ => proto,
                };
                if (ObjectEdits.WhyNot(state, [placed]) is null && ObjectEdits.Outside(state, [placed]) is null)
                    things.Add(placed);
            }
        }
        return things.Count == 0 ? state : ObjectEdits.Add(state, [.. things], out _);
    }

    /// <summary>The nearest node in reach, the first of equals; or -1.</summary>
    private int FindSplineNode(Point at) => splineNodes
        .Select((n, i) => (Index: i, Distance: (n.X - at.X) * (n.X - at.X) + (n.Y - at.Y) * (n.Y - at.Y)))
        .Where(n => n.Distance <= NodeHitRadiusPx * NodeHitRadiusPx)
        .OrderBy(n => n.Distance)
        .Select(n => n.Index)
        .DefaultIfEmpty(-1)
        .First();

    internal void LeaveSplineHover()
    {
        splineHover = null;
        RefreshSplinePreview();
    }

    /// <summary>Shows a spline being drawn anew, after the brush or its textures changed.</summary>
    public void RefreshPreview()
    {
        if (HasSplineInProgress)
            RefreshSplinePreview();
    }

    private void RefreshSplinePreview() => Show(Shape != PaintShape.Spline || WhyNot() is not null ? ToolPreview.None
        : ToolPreview.None with { Spline = BuildSplineShape(splineHover) });

    private SplineShape BuildSplineShape(Point? hover)
    {
        int active = draggedSplineNode >= 0 ? draggedSplineNode : hover is { } h ? FindSplineNode(h) : -1;
        var curve = PreviewCurve(!Active && active < 0 ? hover : null);
        var on = CanvasFor(Erase ? null : Source);
        var place = Ground!.Place;
        var banks = BankPool().Count == 0 ? [] : BankCells(curve, on.HasRim).Select(c => Editor.State.Places.CellMiddle(c.CellX, c.CellY))
            .Select(m => ((double)m.X - place.Left, (double)m.Y - place.Top)).ToImmutableArray();
        var (road, rim) = Bands(on);
        return new([.. splineNodes], curve, active, banks, road, rim, Strength, Symmetry);
    }

    /// <summary>The curve on to the mouse at <paramref name="tail"/>; before the first click, the brush there.</summary>
    private ImmutableArray<Point> PreviewCurve(Point? tail)
    {
        List<Point> nodes = [.. splineNodes];
        if (tail is { } t && (nodes.Count == 0 || Math.Abs(nodes[^1].X - t.X) + Math.Abs(nodes[^1].Y - t.Y) > 4))
            nodes.Add(t);
        return nodes.Count > 1 || splineNodes.Count == 0 ? SplineMath.Evaluate(nodes, stepPixels: 8.0) : [];
    }

    /// <summary>The road, and the rim or shore under it, as wide and soft as Apply paints them.</summary>
    private (SplineBand Road, SplineBand? Rim) Bands(Canvas on)
    {
        bool shore = on.ShoreUnderWater;
        int soft = shore ? Math.Clamp(Math.Max(Soft, 42), 28, 68) : Squares || on.OnCorners ? 0 : Soft;
        var road = new SplineBand(Erase ? new SplineInk.Erase() : SplineInk.Of(Styled(Source)), (shore ? Size + 0.55 * EdgeSize : Size) * MapGeometry.CellWidth, soft);
        return (road, on.HasRim ? new(SplineInk.Of(Styled(EdgeSource)), (Size + (shore ? 2.4 : 2) * EdgeSize) * MapGeometry.CellWidth, EdgeHard ? 0 : soft) : null);
    }
}
