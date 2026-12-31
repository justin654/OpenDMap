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
            if (value is not null)
                preset = null;
            if (value is Exit)
                Scatter = false;
            pathPoints.Clear();
            ResetScatterStroke();
            Cancel(); // the ghost of the last one goes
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
            pathPoints.Clear();
            ResetScatterStroke();
            Cancel();
        }
    }

    private KitShape shape;
    public KitShape Shape
    {
        get => shape;
        set
        {
            if (shape == value)
                return;
            shape = value;
            pathPoints.Clear();
            Cancel();
        }
    }

    private bool scatter;
    /// <summary>Brush-drag foliage / rock / prop scattering mode.</summary>
    public bool Scatter
    {
        get => scatter;
        set
        {
            if (scatter == value)
                return;
            scatter = value;
            ResetScatterStroke();
            Cancel();
        }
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
    public bool CanScatter => preset is null && (Thing is MapObject and not BackgroundObject || !ScatterPool.IsEmpty);
    public bool IsScattering => Scatter && CanScatter;
    public bool HasPathInProgress => pathPoints.Count > 0;

    public ImmutableArray<MapObject> EffectiveScatterPool
    {
        get
        {
            var list = new List<MapObject>(ScatterPool.Length + 1);
            if (Thing is MapObject primary and not BackgroundObject)
                list.Add(primary);
            foreach (var extra in ScatterPool)
                if (!list.Contains(extra))
                    list.Add(extra);
            return [.. list];
        }
    }

    public void AddToScatterPool(MapObject obj, OwnThing? own = null)
    {
        if (obj is BackgroundObject)
            return;
        if (Thing is null && preset is null)
            Thing = obj;
        else if (!ScatterPool.Contains(obj) && !Equals(Thing, obj))
            ScatterPool = [.. ScatterPool, obj];
        if (own is not null && !OwnThings.Contains(own))
            OwnThings = [.. OwnThings, own];
        Preset = null;
        Scatter = true;
    }

    /// <summary>Loads a family of sibling variants into the scatter brush, either replacing or appending to the current mix.</summary>
    public int LoadScatterPool(IEnumerable<MapObject> objects, bool replace = true)
    {
        var valid = new List<MapObject>();
        foreach (var obj in objects)
            if (obj is not BackgroundObject && !valid.Contains(obj))
                valid.Add(obj);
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

    public void ClearScatterPool()
    {
        ScatterPool = [];
    }

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        lastAt = at;
        hasLastAt = true;
        if (at.Right)
        {
            if (IsKit && Shape == KitShape.Path && pathPoints.Count > 0)
            {
                FinishPath();
                return;
            }
            Thing = null;
            Preset = null;
            Scatter = false;
            ScatterPool = [];
            Own = null;
            OwnThings = [];
            return;
        }
        if (IsKit && Shape == KitShape.Path)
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
            return;
        }
        if (IsScattering)
        {
            ResetScatterStroke();
            Active = true;
            ScatterStep(at);
            return;
        }
        startCell = Editor.State.Places.CellAt(at.X, at.Y);
        Active = Thing is not null || preset is not null;
        Move(at);
    }

    public override void Move(ToolPoint at)
    {
        lastAt = at;
        hasLastAt = true;
        if (preset is not null)
        {
            UpdatePresetPreview(at);
            return;
        }
        if (IsScattering)
        {
            if (Active)
                ScatterStep(at);
            else
                ShowScatterHover(at);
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
        lastAt = at;
        hasLastAt = true;
        if (IsKit && Shape == KitShape.Path)
            return;
        if (!Active)
            return;
        if (IsScattering)
        {
            ScatterStep(at);
            Active = false;
            CommitScatterStroke();
            ShowScatterHover(at);
            return;
        }
        if (preset is not null)
        {
            Active = false;
            var plan = PlanFor(at, activeDrag: true);
            ApplyPlan(plan);
            Show(ToolPreview.None);
            return;
        }
        if (Thing is null)
        {
            Active = false;
            return;
        }
        Active = false;
        Move(at);
        var things = PlacedSymmetric(Thing, at);
        if (!Allowed(things))
            return;
        ImmutableArray<int> ids = [];
        Editor.Apply(StepName.Of("Place", things), s =>
        {
            if (Own is not null)
                s = OwnPictures.Add(s, Own);
            return ObjectEdits.Add(s, things, out ids);
        });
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
        if (!IsKit || Shape != KitShape.Path || pathPoints.Count == 0)
            return false;
        if (pathPoints.Count >= 1)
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
        if (hasLastAt)
            UpdatePresetPreview(lastAt);
        else
            Show(ToolPreview.None);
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
            return;
        }
        if (IsKit && Shape == KitShape.Path && pathPoints.Count >= 2)
            FinishPath();
        else
            Cancel();
    }

    private void ResetScatterStroke()
    {
        scatteredStroke.Clear();
        scatteredAnchors.Clear();
    }

    private void ShowScatterHover(ToolPoint at)
    {
        var cell = Editor.State.Places.CellAt(at.X, at.Y);
        int r = ScatterSize / 2;
        var area = CellEdits.OnMap(Editor.State, new(cell.X - r, cell.Y - r, cell.X - r + ScatterSize - 1, cell.Y - r + ScatterSize - 1));
        bool valid = area.Left <= area.Right && area.Top <= area.Bottom;
        Show(ToolPreview.None with { Area = valid ? area : null });
    }

    private void ScatterStep(ToolPoint at)
    {
        var pool = EffectiveScatterPool;
        if (pool.IsEmpty)
            return;

        var state = Editor.State;
        var places = state.Places;
        var center = places.CellAt(at.X, at.Y);
        int half = ScatterSize / 2;
        int minX = center.X - half, maxX = minX + ScatterSize - 1;
        int minY = center.Y - half, maxY = minY + ScatterSize - 1;
        double radSq = Math.Max(0.6, ScatterSize * 0.5) * Math.Max(0.6, ScatterSize * 0.5);
        double midX = (minX + maxX) * 0.5, midY = (minY + maxY) * 0.5;
        int spacingSq = ScatterSpacing * ScatterSpacing;

        // Collect candidate cells inside the brush circle
        var candidates = new List<(int X, int Y)>();
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                if (!places.Contains(x, y))
                    continue;
                double dx = x - midX, dy = y - midY;
                if (ScatterSize > 1 && dx * dx + dy * dy > radSq)
                    continue;
                if (state.Cells[x, y].IsBlocked || state.Flooded?[x, y].IsBlocked == true)
                    continue;
                candidates.Add((x, y));
            }

        // Shuffle candidates so placement looks organic rather than grid-ordered
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = Rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        foreach (var (cx, cy) in candidates)
        {
            if (TooCloseToScatter(cx, cy, spacingSq))
                continue;
            var chosen = AdaptSingleVersion(pool[Rng.Next(pool.Length)]);
            foreach (var (mx, my) in Editing.Symmetry.Cells(Symmetry, places, cx, cy, clampInside: true))
            {
                if (state.Cells[mx, my].IsBlocked || state.Flooded?[mx, my].IsBlocked == true || TooCloseToScatter(mx, my, spacingSq))
                    continue;
                scatteredAnchors.Add((mx, my));
                var (px, py) = places.CellMiddle(mx, my);
                MapThing placed = chosen switch
                {
                    CoverObject c => c with { X = mx, Y = my },
                    SceneObject s => s with { X = mx, Y = my },
                    EffectObject e => e with { X = px, Y = py },
                    SoundObject s => s with { X = px, Y = py },
                    _ => chosen,
                };
                scatteredStroke.Add(placed);
            }
        }

        var area = CellEdits.OnMap(state, new(minX, minY, maxX, maxY));
        bool valid = area.Left <= area.Right && area.Top <= area.Bottom;
        Show(ToolPreview.None with
        {
            Ghosts = [.. scatteredStroke],
            Cells = Blocks ? [.. scatteredAnchors] : [],
            Area = valid ? area : null,
        });
    }

    private bool TooCloseToScatter(int x, int y, int spacingSq)
    {
        foreach (var (ax, ay) in scatteredAnchors)
        {
            int dx = x - ax, dy = y - ay;
            if (dx * dx + dy * dy < spacingSq)
                return true;
        }
        return false;
    }

    private void CommitScatterStroke()
    {
        if (scatteredStroke.Count == 0)
            return;
        ImmutableArray<MapThing> things = [.. scatteredStroke];
        ImmutableArray<(int X, int Y)> blocked = [.. scatteredAnchors];
        ResetScatterStroke();
        if (!Allowed(things))
            return;

        ImmutableArray<int> ids = [];
        Editor.Apply($"Scatter {things.Length} {(things.Length == 1 ? "object" : "objects")}", s =>
        {
            if (Own is not null)
                s = OwnPictures.Add(s, Own);
            foreach (var own in OwnThings)
                s = OwnPictures.Add(s, own);
            s = ObjectEdits.Add(s, things, out ids);
            if (Blocks && !blocked.IsEmpty)
                s = CellEdits.Set(s, blocked, new(CellField.Blocked, 1));
            return s;
        });
        Editor.Selection = [.. ids];
    }

    private void UpdatePresetPreview(ToolPoint at)
    {
        var cell = Editor.State.Places.CellAt(at.X, at.Y);
        var plan = PlanFor(at, Active);
        var adapted = AdaptVersion(plan.Things);
        CellRect? area = IsKit && Shape == KitShape.Room && Active
            ? new(Math.Min(startCell.X, cell.X), Math.Min(startCell.Y, cell.Y), Math.Max(startCell.X, cell.X), Math.Max(startCell.Y, cell.Y))
            : null;
        Show(ToolPreview.None with
        {
            Ghosts = adapted,
            Cells = Blocks ? plan.BlockedCells : [],
            Area = area,
        });
    }

    private PresetPlan PlanFor(ToolPoint at, bool activeDrag)
    {
        var places = Editor.State.Places;
        var cell = places.CellAt(at.X, at.Y);
        if (preset!.Kind == PresetKind.Prefab)
        {
            var plans = Editing.Symmetry.Cells(Symmetry, places, cell.X, cell.Y, clampInside: false)
                .Select(c => KitBuilder.BuildPrefab(preset, places, c.X, c.Y, Blocks));
            return MergePlans(plans);
        }
        if (Shape == KitShape.Path)
        {
            List<(int X, int Y)> pts = pathPoints.Count == 0 ? [cell]
                : pathPoints[^1] == cell ? [.. pathPoints] : [.. pathPoints, cell];
            bool closing = pathPoints.Count >= 3 && cell == pathPoints[0];
            return BuildSymmetricPath(closing ? pathPoints : pts, closed: closing);
        }
        var from = activeDrag ? startCell : cell;
        if (Shape == KitShape.Room)
        {
            var rect = new CellRect(from.X, from.Y, cell.X, cell.Y);
            return MergePlans(Editing.Symmetry.Areas(Symmetry, places, rect)
                .Select(r => KitBuilder.BuildRoom(preset, places, r, Blocks)));
        }
        return MergePlans(Editing.Symmetry.Lines(Symmetry, places, from, cell)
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
        var seenThings = new HashSet<MapThing>();
        var blocked = new HashSet<(int X, int Y)>();
        foreach (var p in list)
        {
            foreach (var t in p.Things)
                if (seenThings.Add(t))
                    things.Add(t);
            foreach (var b in p.BlockedCells)
                blocked.Add(b);
        }
        return new([.. things], [.. blocked]);
    }

    private MapObject AdaptSingleVersion(MapObject obj) =>
        Editor.State.Version >= 1006 ? obj
        : obj is CoverObject { OnGround: true } c ? c with { OnGround = false } : obj;

    private ImmutableArray<MapThing> AdaptVersion(ImmutableArray<MapThing> things) =>
        Editor.State.Version >= 1006 ? things
        : [.. things.Select(t => t is CoverObject { OnGround: true } c ? c with { OnGround = false } : t)];

    private void ApplyPlan(PresetPlan plan)
    {
        if (plan.IsEmpty || preset is null)
            return;
        var things = AdaptVersion(plan.Things);
        if (!things.IsEmpty && !Allowed(things))
            return;
        string verb = preset.Kind == PresetKind.Kit ? "Build" : "Place";
        ImmutableArray<int> ids = [];
        Editor.Apply($"{verb} {preset.Name}", s =>
        {
            foreach (var own in OwnThings)
                s = OwnPictures.Add(s, own);
            if (!things.IsEmpty)
                s = ObjectEdits.Add(s, things, out ids);
            if (Blocks && !plan.BlockedCells.IsEmpty)
                s = CellEdits.Set(s, plan.BlockedCells, new(CellField.Blocked, 1));
            return s;
        });
        Editor.Selection = [.. ids];
    }

    private ImmutableArray<MapThing> PlacedSymmetric(MapThing thing, ToolPoint at)
    {
        var places = Editor.State.Places;
        if (thing is EffectObject or SoundObject)
        {
            var mirrors = Editing.Symmetry.WorldPixels(Symmetry, places, at.X, at.Y);
            var pixelSet = new List<(int X, int Y)>(mirrors.Length);
            foreach (var m in mirrors)
            {
                var pt = ((int)Math.Round(m.X), (int)Math.Round(m.Y));
                if (!pixelSet.Contains(pt))
                    pixelSet.Add(pt);
            }
            return [.. pixelSet.Select(pt => thing switch
            {
                EffectObject e => (MapThing)(e with { X = pt.X, Y = pt.Y }),
                SoundObject s => s with { X = pt.X, Y = pt.Y },
                _ => thing,
            })];
        }

        var (cx, cy) = places.CellAt(at.X, at.Y);
        var cells = Editing.Symmetry.Cells(Symmetry, places, cx, cy, clampInside: false);
        if (thing is Exit exit)
        {
            var exits = new List<MapThing>(cells.Count);
            int nextNum = exit.Number;
            var used = Editor.State.Exits.Select(p => ((Exit)p.Thing).Number).ToHashSet();
            foreach (var (mx, my) in cells)
            {
                while (used.Contains(nextNum))
                    nextNum++;
                used.Add(nextNum);
                exits.Add(exit with { X = mx, Y = my, Number = nextNum++ });
            }
            return [.. exits];
        }

        return [.. cells.Select(c => thing switch
        {
            SceneObject p => (MapThing)(p with { X = c.X, Y = c.Y }),
            CoverObject p => p with { X = c.X, Y = c.Y },
            ServerSpawn p => p with { X = c.X, Y = c.Y },
            _ => thing,
        })];
    }
}
