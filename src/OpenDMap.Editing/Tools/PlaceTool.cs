using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Puts down one thing after another, scatters a multi-prop foliage mix, stamps a multi-piece prefab, or draws an autotiling wall / fence /
/// floor kit — all with optional live 2-way or 4-way map symmetry. The right button stops.
/// </summary>
public sealed class PlaceTool(MapEditor editor) : Tool(editor)
{
    private readonly List<(int X, int Y)> pathPoints = [];
    private readonly List<MapThing> scatteredStroke = [];
    private readonly List<(int X, int Y)> scatteredAnchors = [];
    private (int X, int Y) startCell;
    private ToolPoint lastAt;
    private bool hasLastAt;

    public MapThing? Thing
    {
        get;
        set
        {
            field = value;
            if (value is not null) preset = null;
            if (value is Exit) Scatter = false;
            ResetGesture();
        }
    }

    private Preset? preset;
    public Preset? Preset
    {
        get => preset;
        set
        {
            preset = value;
            if (value is not null)
            {
                Thing = null;
                Own = null;
                Scatter = false;
            }
            ResetGesture();
        }
    }

    private KitShape shape;
    public KitShape Shape
    {
        get => shape;
        set { if (shape != value) { shape = value; pathPoints.Clear(); Cancel(); } }
    }

    private bool scatter;
    /// <summary>Brush-drag foliage / rock / prop scattering mode.</summary>
    public bool Scatter
    {
        get => scatter;
        set { if (scatter != value) { scatter = value; ResetScatterStroke(); Cancel(); } }
    }

    public int ScatterSize { get; set => field = Math.Clamp(value, 1, 30); } = 5;
    public int ScatterSpacing { get; set => field = Math.Clamp(value, 1, 20); } = 3;

    /// <summary>Additional objects mixed into the Scatter Brush alongside <see cref="Thing"/>.</summary>
    public ImmutableArray<MapObject> ScatterPool { get; set; } = [];

    /// <summary>Deterministic RNG hook for automated scatter tests (defaults to <see cref="Random.Shared"/>).</summary>
    public Random Rng { get; set; } = Random.Shared;

    public SymmetryMode Symmetry { get; set; }

    /// <summary>Blocks cells under walls, blocked prefab cells, or scattered object trunks when placed.</summary>
    public bool Blocks { get; set; } = true;

    /// <summary>Set if <see cref="Thing"/> is the user's own: it comes along, even if its import was undone.</summary>
    public OwnThing? Own { get; set; }

    /// <summary>User-imported objects referenced by <see cref="Preset"/> or <see cref="ScatterPool"/>.</summary>
    public ImmutableArray<OwnThing> OwnThings { get; set; } = [];

    public bool IsKit => preset is { Kind: PresetKind.Kit };
    private bool IsPathKit => IsKit && Shape == KitShape.Path;
    public bool CanScatter => preset is null && (Thing is MapObject and not BackgroundObject || !ScatterPool.IsEmpty);
    public bool IsScattering => Scatter && CanScatter;
    public bool HasPathInProgress => pathPoints.Count > 0;

    public ImmutableArray<MapObject> EffectiveScatterPool =>
        [.. (Thing is MapObject primary and not BackgroundObject ? [primary, .. ScatterPool] : ScatterPool).Distinct()];

    public void AddToScatterPool(MapObject obj, OwnThing? own = null)
    {
        if (obj is BackgroundObject)
            return;
        if (Thing is null && preset is null) Thing = obj;
        else if (!ScatterPool.Contains(obj) && !Equals(Thing, obj)) ScatterPool = [.. ScatterPool, obj];
        if (own is not null && !OwnThings.Contains(own))
            OwnThings = [.. OwnThings, own];
        Preset = null;
        Scatter = true;
    }

    /// <summary>Loads a family of sibling variants into the scatter brush, either replacing or appending to the current mix.</summary>
    public int LoadScatterPool(IEnumerable<MapObject> objects, bool replace = true)
    {
        var valid = objects.Where(o => o is not BackgroundObject).Distinct().ToList();
        if (valid.Count == 0)
            return 0;
        if (replace)
        {
            Own = null;
            OwnThings = [];
            Preset = null;
            Thing = valid[0];
            ScatterPool = valid.Count > 1 ? [.. valid.Skip(1)] : [];
            Scatter = true;
            return valid.Count;
        }
        int before = EffectiveScatterPool.Length;
        foreach (var obj in valid)
            AddToScatterPool(obj);
        return EffectiveScatterPool.Length - before;
    }

    public bool RemoveFromScatterPool(MapObject obj)
    {
        if (ScatterPool.Contains(obj))
        {
            ScatterPool = ScatterPool.Remove(obj);
            ResetScatterStroke();
            return true;
        }
        if (Equals(Thing, obj) && !ScatterPool.IsEmpty)
        {
            var next = ScatterPool[0];
            ScatterPool = ScatterPool.RemoveAt(0);
            Thing = next;
            return true;
        }
        return false;
    }

    public void ClearScatterPool() => ScatterPool = [];

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        Remember(at);
        if (at.Right)
        {
            if (IsPathKit && pathPoints.Count > 0) FinishPath();
            else ClearAll();
            return;
        }
        if (IsPathKit) { AddPathPoint(at); return; }
        if (IsScattering) { ResetScatterStroke(); Active = true; ScatterStep(at); return; }
        startCell = Editor.State.Places.CellAt(at.X, at.Y);
        Active = Thing is not null || preset is not null;
        Move(at);
    }

    public override void Move(ToolPoint at)
    {
        Remember(at);
        if (preset is not null) { UpdatePresetPreview(at); return; }
        if (IsScattering)
        {
            if (Active) ScatterStep(at);
            else ShowScatterHover(at);
            return;
        }
        if (Thing is null)
            return;
        var ghosts = PlacedSymmetric(Thing, at);
        if (!ghosts.SequenceEqual(Preview.Ghosts))
            Show(ToolPreview.None with { Ghosts = ghosts });
    }

    public override void Up(ToolPoint at)
    {
        Remember(at);
        if (IsPathKit || !Active)
            return;
        if (IsScattering) { ScatterStep(at); Active = false; CommitScatterStroke(); ShowScatterHover(at); return; }
        Active = false;
        if (preset is not null) { ApplyPlan(PlanFor(at, activeDrag: true)); Show(ToolPreview.None); return; }
        if (Thing is null)
            return;
        Move(at);
        var things = PlacedSymmetric(Thing, at);
        if (Commit(StepName.Of("Place", things), things, [], includeOwn: true, includeOwnThings: false, checkEmpty: true) is not { } ids)
            return;
        if (Thing is Exit exit)
        {
            Thing = exit with { Number = ObjectEdits.FreeNumber(Editor.State, exit.Number) };
            Show(ToolPreview.None); // until the mouse moves, or one number would be drawn over the other
        }
        Editor.Selection = [.. ids]; // so its properties can be changed
    }

    /// <summary>Commits an in-progress click-to-click polygon path.</summary>
    public bool FinishPath()
    {
        if (!IsPathKit || pathPoints.Count == 0)
            return false;
        ApplyPlan(BuildSymmetricPath(pathPoints, closed: false));
        pathPoints.Clear();
        Show(ToolPreview.None);
        return true;
    }

    /// <summary>Aborts an in-progress click-to-click path while keeping the kit in hand.</summary>
    public bool CancelPath()
    {
        if (pathPoints.Count == 0)
            return false;
        pathPoints.Clear();
        if (hasLastAt) UpdatePresetPreview(lastAt);
        else Show(ToolPreview.None);
        return true;
    }

    public override void Cancel()
    {
        Active = false;
        pathPoints.Clear();
        ResetScatterStroke();
        Show(ToolPreview.None);
    }

    public override void Finish()
    {
        if (IsScattering && Active && scatteredStroke.Count > 0)
        {
            Active = false;
            CommitScatterStroke();
            Show(ToolPreview.None);
        }
        else if (IsPathKit && pathPoints.Count >= 2)
            FinishPath();
        else
            Cancel();
    }

    private void Remember(ToolPoint at) { lastAt = at; hasLastAt = true; }
    private void ResetGesture() { pathPoints.Clear(); ResetScatterStroke(); Cancel(); }
    private void ResetScatterStroke() { scatteredStroke.Clear(); scatteredAnchors.Clear(); }
    private void ClearAll() { Thing = null; Preset = null; Scatter = false; ScatterPool = []; Own = null; OwnThings = []; }

    private void AddPathPoint(ToolPoint at)
    {
        var cell = Editor.State.Places.CellAt(at.X, at.Y);
        if (pathPoints.Count >= 3 && cell == pathPoints[0])
        {
            ApplyPlan(BuildSymmetricPath(pathPoints, closed: true));
            pathPoints.Clear();
            Show(ToolPreview.None);
            return;
        }
        if (pathPoints.Count == 0 || pathPoints[^1] != cell)
            pathPoints.Add(cell);
        UpdatePresetPreview(at);
    }

    private static CellRect? BrushArea(MapState state, CellRect box)
    {
        var area = CellEdits.OnMap(state, box);
        return area.Left <= area.Right && area.Top <= area.Bottom ? area : null;
    }

    private CellRect BrushBox(ToolPoint at)
    {
        var c = Editor.State.Places.CellAt(at.X, at.Y);
        int minX = c.X - ScatterSize / 2, minY = c.Y - ScatterSize / 2;
        return new(minX, minY, minX + ScatterSize - 1, minY + ScatterSize - 1);
    }

    private void ShowScatterHover(ToolPoint at) =>
        Show(ToolPreview.None with { Area = BrushArea(Editor.State, BrushBox(at)) });

    private void ScatterStep(ToolPoint at)
    {
        var pool = EffectiveScatterPool;
        var state = Editor.State;
        var box = BrushBox(at);
        if (pool.IsEmpty)
            return;

        int spacingSq = ScatterSpacing * ScatterSpacing;
        foreach (var (cx, cy) in ScatterCandidates(state, box))
            if (!TooCloseToScatter(cx, cy, spacingSq))
                ScatterMirrors(state, cx, cy, (MapObject)AdaptThing(pool[Rng.Next(pool.Length)]), spacingSq);

        Show(ToolPreview.None with
        {
            Ghosts = [.. scatteredStroke],
            Cells = Blocks ? [.. scatteredAnchors] : [],
            Area = BrushArea(state, box),
        });
    }

    private List<(int X, int Y)> ScatterCandidates(MapState state, CellRect box)
    {
        double rad = Math.Max(0.6, ScatterSize * 0.5), radSq = rad * rad;
        double midX = (box.Left + box.Right) * 0.5, midY = (box.Top + box.Bottom) * 0.5;
        var list = new List<(int X, int Y)>();
        for (int y = box.Top; y <= box.Bottom; y++)
            for (int x = box.Left; x <= box.Right; x++)
            {
                double dx = x - midX, dy = y - midY;
                if (state.Places.Contains(x, y) && (ScatterSize <= 1 || dx * dx + dy * dy <= radSq) && !IsBlocked(state, x, y))
                    list.Add((x, y));
            }
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    private void ScatterMirrors(MapState state, int cx, int cy, MapObject chosen, int spacingSq)
    {
        foreach (var (mx, my) in Editing.Symmetry.Cells(Symmetry, state.Places, cx, cy, clampInside: true))
        {
            if (IsBlocked(state, mx, my) || TooCloseToScatter(mx, my, spacingSq))
                continue;
            scatteredAnchors.Add((mx, my));
            var (px, py) = state.Places.CellMiddle(mx, my);
            scatteredStroke.Add(chosen is EffectObject or SoundObject ? AtPixel(chosen, px, py) : AtCell(chosen, mx, my));
        }
    }

    private static bool IsBlocked(MapState state, int x, int y) => state.Cells[x, y].IsBlocked || state.Flooded?[x, y].IsBlocked == true;
    private bool TooCloseToScatter(int x, int y, int spacingSq) =>
        scatteredAnchors.Any(a => (x - a.X) * (x - a.X) + (y - a.Y) * (y - a.Y) < spacingSq);

    private void CommitScatterStroke()
    {
        if (scatteredStroke.Count == 0)
            return;
        ImmutableArray<MapThing> things = [.. scatteredStroke];
        ImmutableArray<(int X, int Y)> blocked = [.. scatteredAnchors];
        ResetScatterStroke();
        if (Commit($"Scatter {things.Length} {(things.Length == 1 ? "object" : "objects")}", things, blocked,
            includeOwn: true, includeOwnThings: true, checkEmpty: true) is { } ids)
            Editor.Selection = [.. ids];
    }

    private void UpdatePresetPreview(ToolPoint at)
    {
        var cell = Editor.State.Places.CellAt(at.X, at.Y);
        var plan = PlanFor(at, Active);
        CellRect? area = IsKit && Shape == KitShape.Room && Active
            ? new(Math.Min(startCell.X, cell.X), Math.Min(startCell.Y, cell.Y), Math.Max(startCell.X, cell.X), Math.Max(startCell.Y, cell.Y))
            : null;
        Show(ToolPreview.None with
        {
            Ghosts = AdaptVersion(plan.Things),
            Cells = Blocks ? plan.BlockedCells : [],
            Area = area,
        });
    }

    private PresetPlan PlanFor(ToolPoint at, bool activeDrag)
    {
        var places = Editor.State.Places;
        var cell = places.CellAt(at.X, at.Y);
        if (preset!.Kind == PresetKind.Prefab)
            return MergePlans(Editing.Symmetry.Cells(Symmetry, places, cell.X, cell.Y, clampInside: false)
                .Select(c => KitBuilder.BuildPrefab(preset, places, c.X, c.Y, Blocks)));
        if (Shape == KitShape.Path)
        {
            bool closing = pathPoints.Count >= 3 && cell == pathPoints[0];
            List<(int X, int Y)> pts = closing ? pathPoints : pathPoints.Count == 0 ? [cell]
                : pathPoints[^1] == cell ? [.. pathPoints] : [.. pathPoints, cell];
            return BuildSymmetricPath(pts, closed: closing);
        }
        var from = activeDrag ? startCell : cell;
        return Shape == KitShape.Room
            ? MergePlans(Editing.Symmetry.Areas(Symmetry, places, new(from.X, from.Y, cell.X, cell.Y))
                .Select(r => KitBuilder.BuildRoom(preset, places, r, Blocks)))
            : MergePlans(Editing.Symmetry.Lines(Symmetry, places, from, cell)
                .Select(seg => KitBuilder.BuildLine(preset, places, seg.From, seg.To, flipBend: at.Shift, Blocks)));
    }

    private PresetPlan BuildSymmetricPath(IReadOnlyList<(int X, int Y)> points, bool closed) =>
        MergePlans(Editing.Symmetry.Paths(Symmetry, Editor.State.Places, points)
            .Select(p => KitBuilder.BuildPath(preset!, Editor.State.Places, p, closed, Blocks)));

    private static PresetPlan MergePlans(IEnumerable<PresetPlan> plans)
    {
        var list = plans.ToArray();
        if (list.Length == 1)
            return list[0];
        var things = new List<MapThing>();
        var seen = new HashSet<MapThing>();
        var blocked = new HashSet<(int X, int Y)>();
        foreach (var p in list)
        {
            foreach (var t in p.Things)
                if (seen.Add(t)) things.Add(t);
            blocked.UnionWith(p.BlockedCells);
        }
        return new([.. things], [.. blocked]);
    }

    private MapThing AdaptThing(MapThing thing) =>
        Editor.State.Version >= 1006 ? thing
        : thing is CoverObject { OnGround: true } c ? c with { OnGround = false } : thing;

    private ImmutableArray<MapThing> AdaptVersion(ImmutableArray<MapThing> things) =>
        Editor.State.Version >= 1006 ? things : [.. things.Select(AdaptThing)];

    private void ApplyPlan(PresetPlan plan)
    {
        if (plan.IsEmpty || preset is null)
            return;
        if (Commit($"{(preset.Kind == PresetKind.Kit ? "Build" : "Place")} {preset.Name}",
            AdaptVersion(plan.Things), plan.BlockedCells, includeOwn: false, includeOwnThings: true, checkEmpty: false) is { } ids)
            Editor.Selection = [.. ids];
    }

    private ImmutableArray<int>? Commit(string label, ImmutableArray<MapThing> things, ImmutableArray<(int X, int Y)> blocked,
        bool includeOwn, bool includeOwnThings, bool checkEmpty)
    {
        if ((checkEmpty || !things.IsEmpty) && !Allowed(things))
            return null;
        ImmutableArray<int> ids = [];
        Editor.Apply(label, s =>
        {
            if (includeOwn && Own is not null)
                s = OwnPictures.Add(s, Own);
            if (includeOwnThings)
                foreach (var own in OwnThings)
                    s = OwnPictures.Add(s, own);
            if (!things.IsEmpty)
                s = ObjectEdits.Add(s, things, out ids);
            if (Blocks && !blocked.IsEmpty)
                s = CellEdits.Set(s, blocked, new(CellField.Blocked, 1));
            return s;
        });
        return ids;
    }

    private ImmutableArray<MapThing> PlacedSymmetric(MapThing thing, ToolPoint at)
    {
        var places = Editor.State.Places;
        if (thing is EffectObject or SoundObject)
            return [.. Editing.Symmetry.WorldPixels(Symmetry, places, at.X, at.Y)
                .Select(m => ((int)Math.Round(m.X), (int)Math.Round(m.Y))).Distinct()
                .Select(pt => AtPixel(thing, pt.Item1, pt.Item2))];

        var (cx, cy) = places.CellAt(at.X, at.Y);
        var cells = Editing.Symmetry.Cells(Symmetry, places, cx, cy, clampInside: false);
        if (thing is not Exit exit)
            return [.. cells.Select(c => AtCell(thing, c.X, c.Y))];

        int nextNum = exit.Number;
        var used = Editor.State.Exits.Select(p => ((Exit)p.Thing).Number).ToHashSet();
        var exits = new List<MapThing>(cells.Count);
        foreach (var (mx, my) in cells)
        {
            while (!used.Add(nextNum)) nextNum++;
            exits.Add(exit with { X = mx, Y = my, Number = nextNum++ });
        }
        return [.. exits];
    }

    private static MapThing AtPixel(MapThing thing, int x, int y) => thing switch
    {
        EffectObject e => e with { X = x, Y = y },
        SoundObject s => s with { X = x, Y = y },
        _ => thing,
    };

    private static MapThing AtCell(MapThing thing, int x, int y) => thing switch
    {
        CoverObject c => c with { X = x, Y = y },
        SceneObject s => s with { X = x, Y = y },
        ServerSpawn s => s with { X = x, Y = y },
        _ => thing,
    };
}
