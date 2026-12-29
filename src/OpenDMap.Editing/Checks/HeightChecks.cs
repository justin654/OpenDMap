namespace OpenDMap.Editing;

/// <summary>Steps between free cells side by side that are too high for a slope. Those that touch are one finding.</summary>
internal static class HeightChecks
{
    /// <summary>Slopes in the games' maps end here, and above it are cliffs and mistakes.</summary>
    private const int Slope = 32;

    public static IEnumerable<Finding> Of(MapState state, SceneGrid scenes, MapState? original, SceneGrid? before, CancellationToken stop)
    {
        // for each cell its largest jump. What the original had is kept apart, or a new jump beside an old cliff would pass for old
        Dictionary<(int X, int Y), long> added = [], old = [];
        long?[] row = new long?[state.Cells.Width], above = new long?[row.Length];
        for (int y = 0; y < state.Cells.Height; y++)
        {
            stop.ThrowIfCancellationRequested();
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = Height(state, scenes, x, y);
                if (x > 0)
                    Compare(x, y, x - 1, y, row[x] - row[x - 1]);
                Compare(x, y, x, y - 1, row[x] - above[x]);
            }
            (row, above) = (above, row);
        }
        return [.. Groups(added, false), .. Groups(old, true)];

        void Compare(int x, int y, int besideX, int besideY, long? difference)
        {
            if (difference is not { } signed || Math.Abs(signed) <= Slope)
                return;
            long jump = Math.Abs(signed);
            long? then = original is null ? null
                : Height(original, before!, x, y) - Height(original, before!, besideX, besideY);
            var jumps = then is { } was && Math.Abs(was) >= jump ? old : added;
            jumps[(besideX, besideY)] = Math.Max(jump, jumps.GetValueOrDefault((besideX, besideY)));
            jumps[(x, y)] = Math.Max(jump, jumps.GetValueOrDefault((x, y)));
        }
    }

    /// <summary>The height of a cell as the game sees it. Null if it is blocked or not on the map.</summary>
    private static long? Height(MapState state, SceneGrid scenes, int x, int y) =>
        state.Places.Contains(x, y) && SceneGrid.Seen(state.Cells, scenes, x, y).Cell is { Blocked: 0 } cell ? cell.Height : null;

    private static IEnumerable<Finding> Groups(Dictionary<(int X, int Y), long> jumps, bool wasThere)
    {
        var next = new Stack<(int X, int Y)>();
        foreach (var start in jumps.Keys.ToArray())
        {
            if (!jumps.TryGetValue(start, out long largest))
                continue; // in an earlier group
            var at = start;
            int cells = 0;
            next.Push(start);
            while (next.TryPop(out var cell))
            {
                if (!jumps.Remove(cell, out long jump))
                    continue;
                cells++;
                if (jump > largest)
                {
                    largest = jump;
                    at = cell;
                }
                next.Push((cell.X - 1, cell.Y));
                next.Push((cell.X + 1, cell.Y));
                next.Push((cell.X, cell.Y - 1));
                next.Push((cell.X, cell.Y + 1));
            }
            yield return new(Severity.Hint,
                $"The height jumps by {(cells > 2 ? "up to " : "")}{largest} between free cells ({cells} cells).", at, null, wasThere);
        }
    }
}
