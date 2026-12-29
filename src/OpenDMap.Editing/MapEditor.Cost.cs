using System.Collections.Immutable;

namespace OpenDMap.Editing;

public sealed partial class MapEditor
{
    private const int BytesPerCell = 6;

    /// <summary>Roughly the memory a step holds that the state beside it doesn't share.</summary>
    private static long Cost(MapState before, MapState after)
    {
        long chunks = before.Cells.ChangedChunks(after.Cells);
        if (after.Flooded is { } flooded)
            chunks += before.Flooded is { } old ? old.ChangedChunks(flooded) : flooded.ChunkCount;
        long cost = chunks * CellGrid.ChunkSize * CellGrid.ChunkSize * BytesPerCell;
        cost += Cost(before.Exits, after.Exits) + Cost(before.Lying, after.Lying) + Cost(before.Objects, after.Objects);
        if (before.Layers != after.Layers)
            cost += before.Layers.Zip(after.Layers).Sum(l => Cost(l.First.Items, l.Second.Items));
        if (after.Looks is { } looks && before.Looks is { } oldLooks && !ReferenceEquals(looks, oldLooks))
            cost += looks.Cost(oldLooks);
        if (after.Paint is { } paint && !ReferenceEquals(paint, before.Paint))
            cost += Cost(before.Paint, paint);
        if (!ReferenceEquals(before.Files, after.Files))
            cost += before.Files.Where(f => after.Files.GetValueOrDefault(f.Key) != f.Value).Sum(f => (long)f.Value.Length);
        return cost;
    }

    private static long Cost(GroundPaint? before, GroundPaint after)
    {
        if (before?.Under != after.Under)
            before = null;
        long cost = after.Water is { } water && !ReferenceEquals(water, before?.Water) ? Cost(before?.Water, water) : 0;
        for (int y = 0; y < after.Tiles.Length; y++)
        {
            var row = after.Tiles[y];
            if (row == before?.Tiles[y] || y > 0 && row == after.Tiles[y - 1]) // where nothing is painted all rows are the same array
                continue;
            cost += 8L * row.Length;
            for (int x = 0; x < row.Length; x++)
            {
                var old = before?.Tiles[y][x];
                if (row[x] is { } tile && !ReferenceEquals(tile, old))
                    cost += 100 + tile.Parts.Where(p => old is null || !old.Parts.Any(o => ReferenceEquals(o.Weight, p.Weight)))
                        .Sum(p => (long)p.Weight.Bytes);
            }
        }
        for (int y = 0; y < after.Corners.Length; y++)
            if (after.Corners[y] != before?.Corners[y] && (y == 0 || after.Corners[y] != after.Corners[y - 1]))
                cost += 2L * after.Corners[y].Length;
        return cost;
    }

    /// <summary>About 100 bytes for each thing that is new in the list. Deleted ones were counted when they came.</summary>
    internal static long Cost<T>(ImmutableArray<T> before, ImmutableArray<T> after) where T : class
    {
        if (before == after)
            return 0;
        int start = 0, end = 0, most = Math.Min(before.Length, after.Length);
        while (start < most && ReferenceEquals(before[start], after[start]))
            start++;
        while (end < most - start && ReferenceEquals(before[^(end + 1)], after[^(end + 1)]))
            end++;
        var old = new HashSet<T>(before.AsSpan()[start..^end].ToArray(), ReferenceEqualityComparer.Instance);
        int added = 0;
        foreach (var thing in after.AsSpan()[start..^end])
            if (!old.Contains(thing))
                added++;
        return 8L * Math.Max(before.Length, after.Length) + 100L * added;
    }
}
