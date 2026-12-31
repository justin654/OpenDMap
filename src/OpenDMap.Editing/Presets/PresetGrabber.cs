using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Builds a multi-piece Prefab or infers an Autotile Kit (slots, stacked slices, and cell strides) from objects selected on a map.
/// </summary>
public static class PresetGrabber
{
    private sealed record Located(MapObject Thing, int X, int Y);

    public static string SuggestName(IEnumerable<Placed> selected)
    {
        var first = selected.Select(p => p.Thing).OfType<MapObject>().FirstOrDefault();
        if (first is null || LibraryItem.Of(first) is not { } item)
            return "New preset";
        string stem = item.Title.TrimEnd("0123456789_- ".ToCharArray());
        return stem.Length >= 2 ? stem : item.Title;
    }

    public static PresetUnit GrabPrefab(MapState state, IEnumerable<Placed> selected, bool includeBlocked = true)
    {
        Located[] items = [.. Locate(state, selected)];
        if (items.Length == 0)
            return PresetUnit.Empty;
        // Anchor at the bounding box center so placing puts the structure right under the cursor
        int minX = items.Min(i => i.X), maxX = items.Max(i => i.X);
        int minY = items.Min(i => i.Y), maxY = items.Max(i => i.Y);
        int anchorX = (minX + maxX) / 2, anchorY = (minY + maxY) / 2;
        ImmutableArray<PresetPiece> pieces = [.. items.Select(i => new PresetPiece(PresetUnit.Normalized(i.Thing),
            i.X - anchorX, i.Y - anchorY))];
        var blocked = new List<(int DX, int DY)>();
        if (includeBlocked)
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                    if (state.Places.Contains(x, y) && state.Cells[x, y].IsBlocked)
                        blocked.Add((x - anchorX, y - anchorY));
        return new(pieces, [.. blocked]);
    }

    /// <summary>
    /// Inspects selected objects on a map: merges stacked slices on the same cell (e.g. wall11a + wall11b), detects repeating runs along
    /// X (\) and Y (/) with their exact cell step sizes, classifies corners, and separates lying floor tiles.
    /// </summary>
    public static Preset GuessKit(MapState state, IEnumerable<Placed> selected, string name)
    {
        Located[] all = [.. Locate(state, selected)];
        if (all.Length == 0)
            return new() { Name = name, Kind = PresetKind.Kit };

        bool hasStanding = all.Any(a => a.Thing is not CoverObject { OnGround: true });
        Located[] floorItems = hasStanding ? [.. all.Where(a => a.Thing is CoverObject { OnGround: true })] : [];
        Located[] wallItems = hasStanding ? [.. all.Where(a => a.Thing is not CoverObject { OnGround: true })] : all;

        if (wallItems.Length == 1 && floorItems.Length == 0)
        {
            var only = wallItems[0].Thing;
            var unit = PresetUnit.OfSingle(only);
            if (only is CoverObject { OnGround: true })
                return new()
                {
                    Name = name, Kind = PresetKind.Kit, Floors = [unit],
                    FloorStepX = Math.Max(1, ((CoverObject)only).BaseWidth),
                    FloorStepY = Math.Max(1, ((CoverObject)only).BaseHeight),
                    Blocks = false,
                };
            int bw = (only as CoverObject)?.BaseWidth ?? 1, bh = (only as CoverObject)?.BaseHeight ?? 1;
            return bw > bh
                ? new() { Name = name, Kind = PresetKind.Kit, AlongX = unit, StepX = Math.Max(1, bw) }
                : new() { Name = name, Kind = PresetKind.Kit, AlongY = unit, StepY = Math.Max(1, bh) };
        }

        // Group stacked pieces sharing the exact same cell (e.g. base wall + roof slice) into one PresetUnit
        var cells = wallItems.GroupBy(i => (i.X, i.Y))
            .Select(g => (g.Key.X, g.Key.Y,
                Unit: new PresetUnit([.. g.Select(i => new PresetPiece(PresetUnit.Normalized(i.Thing)))]),
                Signature: string.Join("+", g.Select(i => SignatureOf(i.Thing)).Order(StringComparer.Ordinal))))
            .ToArray();

        int minX = cells.Min(c => c.X), maxX = cells.Max(c => c.X);
        int minY = cells.Min(c => c.Y), maxY = cells.Max(c => c.Y);

        PresetUnit? alongX = null, alongY = null, top = null, right = null, bottom = null, left = null, post = null;
        int stepX = 1, stepY = 1;
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in cells.GroupBy(c => c.Signature).OrderByDescending(g => g.Count()))
        {
            var places = group.Select(g => (g.X, g.Y)).OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
            if (places.Length < 2)
                continue;
            // Count pairs aligned on same Y (running along X) vs same X (running along Y)
            var dxSteps = StepsAlong(places, sameAxis: p => p.Y, varyAxis: p => p.X);
            var dySteps = StepsAlong(places, sameAxis: p => p.X, varyAxis: p => p.Y);
            if (dxSteps.Count >= dySteps.Count && dxSteps.Count > 0 && alongX is null)
            {
                alongX = group.First().Unit;
                stepX = MedianStep(dxSteps);
                claimed.Add(group.Key);
            }
            else if (dySteps.Count > 0 && alongY is null)
            {
                alongY = group.First().Unit;
                stepY = MedianStep(dySteps);
                claimed.Add(group.Key);
            }
        }

        // Remaining unassigned units near the bounding box corners become corners or posts
        foreach (var c in cells.Where(c => !claimed.Contains(c.Signature)))
        {
            bool atMinX = c.X == minX, atMaxX = c.X == maxX, atMinY = c.Y == minY, atMaxY = c.Y == maxY;
            if (atMinX && atMinY && top is null)
                top = c.Unit;
            else if (atMaxX && atMinY && right is null)
                right = c.Unit;
            else if (atMaxX && atMaxY && bottom is null)
                bottom = c.Unit;
            else if (atMinX && atMaxY && left is null)
                left = c.Unit;
            else if (alongX is null)
                (alongX, stepX) = (c.Unit, DefaultStep(c.Unit, alongXAxis: true));
            else if (alongY is null)
                (alongY, stepY) = (c.Unit, DefaultStep(c.Unit, alongXAxis: false));
            else
                post ??= c.Unit;
        }

        var (floors, floorStepX, floorStepY) = GrabFloors(floorItems);
        return new()
        {
            Name = name,
            Kind = PresetKind.Kit,
            AlongX = alongX,
            StepX = stepX,
            AlongY = alongY,
            StepY = stepY,
            CornerTop = top,
            CornerRight = right,
            CornerBottom = bottom,
            CornerLeft = left,
            Post = post,
            Floors = floors,
            FloorStepX = floorStepX,
            FloorStepY = floorStepY,
            Blocks = alongX is not null || alongY is not null || top is not null || bottom is not null,
        };
    }

    private static (ImmutableArray<PresetUnit> Units, int StepX, int StepY) GrabFloors(Located[] items)
    {
        if (items.Length == 0)
            return ([], 1, 1);
        var distinct = items.GroupBy(i => SignatureOf(i.Thing))
            .OrderByDescending(g => g.Count())
            .Take(4)
            .Select(g => PresetUnit.OfSingle(g.First().Thing))
            .ToImmutableArray();
        var places = items.Select(i => (i.X, i.Y)).Distinct().ToArray();
        var dx = StepsAlong(places, p => p.Y, p => p.X);
        var dy = StepsAlong(places, p => p.X, p => p.Y);
        int firstW = (items[0].Thing as CoverObject)?.BaseWidth ?? 1;
        int firstH = (items[0].Thing as CoverObject)?.BaseHeight ?? 1;
        int sx = dx.Count > 0 ? MedianStep(dx) : Math.Max(1, firstW);
        int sy = dy.Count > 0 ? MedianStep(dy) : Math.Max(1, firstH);
        return (distinct, sx, sy);
    }

    private static List<int> StepsAlong((int X, int Y)[] places, Func<(int X, int Y), int> sameAxis, Func<(int X, int Y), int> varyAxis)
    {
        var steps = new List<int>();
        foreach (var line in places.GroupBy(sameAxis))
        {
            int[] xs = [.. line.Select(varyAxis).Distinct().Order()];
            for (int i = 1; i < xs.Length; i++)
                if (xs[i] - xs[i - 1] is > 0 and <= 16 and var d)
                    steps.Add(d);
        }
        return steps;
    }

    private static int MedianStep(List<int> steps)
    {
        steps.Sort();
        return Math.Clamp(steps[steps.Count / 2], 1, 32);
    }

    private static int DefaultStep(PresetUnit unit, bool alongXAxis)
    {
        var cover = unit.Pieces.Select(p => p.Thing).OfType<CoverObject>().FirstOrDefault();
        return cover is null ? 1 : Math.Clamp(alongXAxis ? cover.BaseWidth : cover.BaseHeight, 1, 32);
    }

    private static string SignatureOf(MapObject thing) => LibraryItem.Of(thing) is { } item
        ? $"{item.Kind}|{GameText.PathKey(item.Table)}|{GameText.PathKey(item.Name)}" : "";

    private static IEnumerable<Located> Locate(MapState state, IEnumerable<Placed> selected)
    {
        foreach (var placed in selected)
            switch (placed.Thing)
            {
                case CoverObject c: yield return new(c, c.X, c.Y); break;
                case SceneObject s: yield return new(s, s.X, s.Y); break;
                case EffectObject e:
                    var (ex, ey) = state.Places.CellAt(e.X, e.Y);
                    yield return new(e, ex, ey);
                    break;
                case SoundObject s:
                    var (sx, sy) = state.Places.CellAt(s.X, s.Y);
                    yield return new(s, sx, sy);
                    break;
            }
    }
}
