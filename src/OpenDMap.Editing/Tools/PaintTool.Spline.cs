using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Interactive Catmull-Rom curved road, trail, and river spline mode on <see cref="PaintTool"/>.</summary>
public sealed partial class PaintTool
{
    private const double NodeHitRadiusPx = 20.0;
    private const long DoubleClickMs = 420;

    private readonly List<(double X, double Y)> splineNodes = [];
    private int draggedSplineNode = -1;
    private bool commitSplineOnRelease;
    private long lastSplineNodeClickTick;
    private int lastSplineNodeClicked = -1;
    private (double X, double Y)? splineHover;

    /// <summary>Optional roadside / riverbank prop placement enabled when committing a spline.</summary>
    public bool SplineProps { get; set; }
    /// <summary>Minimum cell spacing between roadside / riverbank props.</summary>
    public int SplinePropSpacing { get; set => field = Math.Clamp(value, 2, 24); } = 4;
    /// <summary>Supplies candidate <see cref="MapObject"/>s (from Scatter pool or selected Library item) for roadside props.</summary>
    public Func<IReadOnlyList<MapObject>>? SplinePropPool { get; set; }

    public int SplineNodeCount => splineNodes.Count;
    public bool HasSplineInProgress => Shape == PaintShape.Spline && splineNodes.Count > 0;
    /// <summary>Raised whenever spline control points are added, moved, removed, cleared, or committed.</summary>
    public event Action? SplineChanged;

    private void SplineDown(ToolPoint at)
    {
        var gp = OnGround(at);
        int hit = FindSplineNode(gp);

        if (at.Right)
        {
            if (hit >= 0)
                splineNodes.RemoveAt(hit);
            else if (splineNodes.Count > 0)
                splineNodes.RemoveAt(splineNodes.Count - 1);
            draggedSplineNode = -1;
            commitSplineOnRelease = false;
            SplineChanged?.Invoke();
            ShowPlace(at);
            return;
        }

        long now = Environment.TickCount64;
        if (hit >= 0)
        {
            // Double-clicking the final node commits the curve cleanly
            if (hit == splineNodes.Count - 1 && splineNodes.Count >= 2
                && lastSplineNodeClicked == hit && now - lastSplineNodeClickTick <= DoubleClickMs)
            {
                commitSplineOnRelease = true;
                draggedSplineNode = -1;
                Active = true;
                return;
            }
            lastSplineNodeClicked = hit;
            lastSplineNodeClickTick = now;
            draggedSplineNode = hit;
            Active = true;
            ShowPlace(at);
            return;
        }

        splineNodes.Add(gp);
        draggedSplineNode = splineNodes.Count - 1;
        lastSplineNodeClicked = draggedSplineNode;
        lastSplineNodeClickTick = now;
        commitSplineOnRelease = false;
        Active = true;
        SplineChanged?.Invoke();
        ShowPlace(at);
    }

    private void SplineMove(ToolPoint at)
    {
        if (Ground is null)
        {
            ShowPlace(at);
            return;
        }
        var gp = OnGround(at);
        splineHover = gp;
        if (Active && draggedSplineNode >= 0 && draggedSplineNode < splineNodes.Count)
            splineNodes[draggedSplineNode] = gp;
        ShowPlace(at);
    }

    private void SplineUp(ToolPoint at)
    {
        if (!Active)
            return;
        if (Ground is null)
        {
            Active = false;
            return;
        }
        var gp = OnGround(at);
        if (draggedSplineNode >= 0 && draggedSplineNode < splineNodes.Count)
            splineNodes[draggedSplineNode] = gp;
        draggedSplineNode = -1;
        Active = false;

        if (commitSplineOnRelease)
        {
            commitSplineOnRelease = false;
            CommitSpline();
            return;
        }
        ShowPlace(at);
    }

    public bool RemoveLastSplineNode()
    {
        if (splineNodes.Count == 0)
            return false;
        splineNodes.RemoveAt(splineNodes.Count - 1);
        draggedSplineNode = -1;
        SplineChanged?.Invoke();
        RefreshSplinePreview();
        return true;
    }

    public void ClearSpline()
    {
        if (splineNodes.Count == 0 && draggedSplineNode < 0)
            return;
        splineNodes.Clear();
        draggedSplineNode = -1;
        commitSplineOnRelease = false;
        SplineChanged?.Invoke();
        RefreshSplinePreview();
    }

    /// <summary>Paints the active Catmull-Rom curve onto the map (and places optional roadside/riverbank props) as one undo step.</summary>
    public bool CommitSpline(bool closed = false)
    {
        if (Ground is null)
        {
            Refuse("This map's ground is missing");
            return false;
        }
        if (splineNodes.Count < 2)
        {
            Refuse("Click at least 2 points on the map to paint a curve");
            return false;
        }
        if (!Erase && Source is null && SourceName.Length == 0)
        {
            Refuse("Choose a texture");
            return false;
        }

        var curve = SplineMath.Evaluate(splineNodes, stepPixels: 6.0, closed: closed);
        if (curve.Length < 2)
            return false;

        var firstPt = new ToolPoint(splineNodes[0].X + Ground.Place.Left, splineNodes[0].Y + Ground.Place.Top, false, false, false, false);
        var source = SourceAt(firstPt);
        var on = CanvasFor(source);
        bool hasRim = on.RimSource >= 0 || on.ShoreUnderWater;
        var landBrush = on.Land is { } land ? LandBrushOn(on, land) : null;
        var waterBrush = on.Water is { } water ? WaterBrushOn(on, water) : null;
        var place = Ground.Place;

        GroundPaint paint = on.Paint;
        if (Symmetry == SymmetryMode.Off)
        {
            if (landBrush is not null)
                foreach (var pt in curve)
                    paint = landBrush.To(pt.X, pt.Y);
            if (waterBrush is not null)
            {
                GroundPaint wp = on.Water!;
                foreach (var pt in curve)
                    wp = waterBrush.To(pt.X, pt.Y);
                paint = WaterEdits.With(paint, wp);
            }
        }
        else
        {
            (double X, double Y)[]? prev = null;
            foreach (var pt in curve)
            {
                var worldMirrors = Editing.Symmetry.WorldPixels(Symmetry, Editor.State.Places, pt.X + place.Left, pt.Y + place.Top);
                var cur = Array.ConvertAll(worldMirrors, p => (X: p.X - place.Left, Y: p.Y - place.Top));
                var from = prev is { Length: var len } && len == cur.Length ? prev : cur;
                prev = cur;

                if (landBrush is not null)
                    for (int i = 0; i < cur.Length; i++)
                        paint = landBrush.Segment(from[i], cur[i]);
                if (waterBrush is not null)
                {
                    GroundPaint wp = paint.Water ?? on.Water!;
                    for (int i = 0; i < cur.Length; i++)
                        wp = waterBrush.Segment(from[i], cur[i]);
                    paint = WaterEdits.With(paint, wp);
                }
            }
        }

        if (ReferenceEquals(paint, on.Paint))
        {
            if (on is { Land: null, WaterSource: < 0 })
                Refuse(NothingToErase());
            ClearSpline();
            return false;
        }

        if (EdgeHard && landBrush?.TouchedBox is { } fullBox && ShouldExtrudeCliff(on))
            paint = CliffEdits.ExtrudeOverSky(paint, Pixels!, fullBox, WorldCliffMaterial(on, fullBox), EdgeSize, EdgeOrganic, CliffStyle, on.Paint);

        if (TooMany(Ground, on.Paint, paint))
        {
            Refuse(TooManyText);
            return false;
        }

        var (pixels, colours) = (Pixels!, ColoursOf(Pixels!));
        var own = source is null ? null : Own;
        var edgeOwn = hasRim ? EdgeOwn : null;
        var propPool = !Erase && SplineProps ? (SplinePropPool?.Invoke() ?? []) : [];
        var worldCurve = curve.Select(p => (X: p.X + place.Left, Y: p.Y + place.Top)).ToArray();
        double totalDiameterCells = hasRim ? Size + 2 * EdgeSize : Size;
        int propSpacing = SplinePropSpacing;
        var sym = Symmetry;

        string stepName = NameOf("Spline", source);
        Editor.Apply(stepName, before =>
        {
            var next = SetPaint(before, paint, own, edgeOwn);
            next = WaterCells.Follow(before, next, pixels.Base.Place, BlocksNow);
            next = WithSky(before, next, pixels, colours, default);

            if (propPool.Count > 0)
                next = PlaceBankProps(next, worldCurve, totalDiameterCells, propSpacing, propPool, sym);
            return next;
        });

        KeepEnd(curve[^1]);
        splineNodes.Clear();
        draggedSplineNode = -1;
        commitSplineOnRelease = false;
        SplineChanged?.Invoke();
        RefreshSplinePreview();
        return true;
    }

    private static MapState PlaceBankProps(
        MapState state,
        IReadOnlyList<(double X, double Y)> worldCurve,
        double corridorDiameterCells,
        int spacingCells,
        IReadOnlyList<MapObject> pool,
        SymmetryMode sym)
    {
        var bankCells = SplineMath.SampleBankCells(worldCurve, state.Places, corridorDiameterCells, spacingCells);
        if (bankCells.IsEmpty)
            return state;

        var things = new List<MapThing>();
        var occupied = new HashSet<(int X, int Y)>();
        for (int i = 0; i < bankCells.Length; i++)
        {
            var (cx, cy) = bankCells[i];
            // Deterministic pseudo-random choice from pool based on cell coordinates
            int hash = unchecked((cx * 73856093) ^ (cy * 19349663) ^ (i * 83492791)) & 0x7FFFFFFF;
            var proto = pool[hash % pool.Count];

            foreach (var (mx, my) in Editing.Symmetry.Cells(sym, state.Places, cx, cy, clampInside: true))
            {
                if (!state.Places.Contains(mx, my) || !occupied.Add((mx, my)))
                    continue;
                if (state.Cells[mx, my].IsBlocked || state.Flooded?[mx, my].IsBlocked == true)
                    continue;

                MapThing placed = proto switch
                {
                    CoverObject c => c with { X = mx, Y = my, OnGround = state.Version >= 1006 && c.OnGround },
                    SceneObject sc => sc with { X = mx, Y = my },
                    EffectObject ef => state.Places.CellMiddle(mx, my) is var (ewx, ewy)
                        ? (ef with { X = ewx, Y = ewy }).FitTo(state.Version)
                        : ef,
                    _ => proto,
                };
                if (ObjectEdits.WhyNot(state, [placed]) is null && ObjectEdits.Outside(state, [placed]) is null)
                    things.Add(placed);
            }
        }

        return things.Count == 0 ? state : ObjectEdits.Add(state, [.. things], out _);
    }

    private int FindSplineNode((double X, double Y) gp)
    {
        double bestSq = NodeHitRadiusPx * NodeHitRadiusPx;
        int found = -1;
        for (int i = splineNodes.Count - 1; i >= 0; i--)
        {
            double dx = splineNodes[i].X - gp.X, dy = splineNodes[i].Y - gp.Y;
            double dSq = dx * dx + dy * dy;
            if (dSq <= bestSq)
            {
                bestSq = dSq;
                found = i;
            }
        }
        return found;
    }

    internal void LeaveSplineHover()
    {
        splineHover = null;
        RefreshSplinePreview();
    }

    /// <summary>Refreshes the live preview of an in-progress spline after brush settings or textures change.</summary>
    public void RefreshPreview()
    {
        if (HasSplineInProgress)
            RefreshSplinePreview();
    }

    private void RefreshSplinePreview()
    {
        if (Shape != PaintShape.Spline || Ground is null || WhyNot() is not null)
        {
            Show(ToolPreview.None);
            return;
        }
        Show(ToolPreview.None with { Spline = BuildSplineShape(splineHover) });
    }

    private SplineShape BuildSplineShape((double X, double Y)? hover)
    {
        var on = CanvasFor(Erase ? null : Source);
        bool showRim = (on.RimSource >= 0 || on.ShoreUnderWater) && !on.OnCorners;
        double width = (on.ShoreUnderWater ? Size + 0.55 * EdgeSize : Size) * MapGeometry.CellWidth;
        double outerWidth = showRim ? (on.ShoreUnderWater ? Size + 2.4 * EdgeSize : Size + 2 * EdgeSize) * MapGeometry.CellWidth : 0;
        int effectiveSoft = on.ShoreUnderWater ? Math.Clamp(Math.Max(Soft, 42), 28, 68) : (Squares || on.OnCorners ? 0 : Soft);

        int activeIdx = draggedSplineNode >= 0 ? draggedSplineNode : hover is { } hp ? FindSplineNode(hp) : -1;
        var previewNodes = new List<(double X, double Y)>(splineNodes.Count + 1);
        previewNodes.AddRange(splineNodes);
        if (!Active && activeIdx < 0 && hover is { } tail)
        {
            if (previewNodes.Count == 0 || (Math.Abs(previewNodes[^1].X - tail.X) + Math.Abs(previewNodes[^1].Y - tail.Y) > 4))
                previewNodes.Add(tail);
        }

        var curve = previewNodes.Count >= 2 ? SplineMath.Evaluate(previewNodes, stepPixels: 8.0) : [];
        ImmutableArray<(double X, double Y)> bankDots = [];
        if (!Erase && SplineProps && curve.Length >= 2 && Ground is not null && (SplinePropPool?.Invoke()?.Count ?? 0) > 0)
        {
            var place = Ground.Place;
            var worldCurve = curve.Select(p => (X: p.X + place.Left, Y: p.Y + place.Top)).ToArray();
            double totalCells = showRim ? Size + 2 * EdgeSize : Size;
            var cells = SplineMath.SampleBankCells(worldCurve, Editor.State.Places, totalCells, SplinePropSpacing);
            bankDots = [.. cells.Select(c =>
            {
                var (wx, wy) = Editor.State.Places.CellMiddle(c.CellX, c.CellY);
                return (wx - place.Left, wy - place.Top);
            })];
        }

        return new(
            [.. splineNodes],
            curve,
            width,
            outerWidth,
            activeIdx,
            hover,
            bankDots,
            Material: Erase ? null : Source,
            EdgeMaterial: showRim ? EdgeSource : null,
            Soft: effectiveSoft,
            Strength: Strength,
            Erase: Erase,
            HardEdge: EdgeHard,
            Symmetry: Symmetry);
    }
}
