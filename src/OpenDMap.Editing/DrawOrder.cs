namespace OpenDMap.Editing;

/// <summary>
/// Decides which picture goes over which: overlapping pairs form a graph that is walked from back to front. Where it leaves a choice, the
/// one further back goes first, then the one later in the file.
/// </summary>
public static class DrawOrder
{
    public static int[] Sort(IReadOnlyList<PixelRect> pictures, IReadOnlyList<Footprint> feet, bool lying)
    {
        int count = pictures.Count;
        var infront = new List<int>[count];
        int[] waiting = new int[count];
        for (int i = 0; i < count; i++)
            infront[i] = [];

        foreach (var (i, j) in Overlapping(pictures))
        {
            bool behind = IsBehind(feet[i], feet[j], i > j, lying);
            infront[behind ? i : j].Add(behind ? j : i);
            waiting[behind ? j : i]++;
        }

        var ready = new PriorityQueue<int, (int, int)>();
        var rest = new PriorityQueue<int, (int, int)>();
        for (int i = 0; i < count; i++)
        {
            rest.Enqueue(i, (feet[i].Front, -i));
            if (waiting[i] == 0)
                ready.Enqueue(i, (feet[i].Front, -i));
        }
        int[] order = new int[count];
        bool[] done = new bool[count];
        for (int n = 0; n < count;)
        {
            // only circles are left (a behind b behind c behind a): the one furthest back opens one
            int next = ready.Count > 0 ? ready.Dequeue() : rest.Dequeue();
            if (done[next])
                continue;
            done[next] = true;
            order[n++] = next;
            foreach (int other in infront[next])
                if (--waiting[other] == 0 && !done[other])
                    ready.Enqueue(other, (feet[other].Front, -other));
        }
        return order;
    }

    /// <summary>Of the overlapping pairs whose cells leave no doubt, how many have the one behind first in the file, 0 to 1.</summary>
    public static (double Fit, int ClearPairs) FileOrderFit(IReadOnlyList<PixelRect> pictures, IReadOnlyList<Footprint> feet)
    {
        int right = 0, all = 0;
        foreach (var (later, earlier) in Overlapping(pictures))
        {
            Footprint a = feet[earlier], b = feet[later];
            bool behind = a.Right < b.Left || a.Bottom < b.Top, front = b.Right < a.Left || b.Bottom < a.Top;
            if (behind == front)
                continue;
            all++;
            if (behind)
                right++;
        }
        return (all == 0 ? 1 : (double)right / all, all);
    }

    /// <summary>Each pair once, the picture later in the list first.</summary>
    private static IEnumerable<(int, int)> Overlapping(IReadOnlyList<PixelRect> pictures)
    {
        // found through squares of 512 pixels; a pair counts only in the square where its overlap begins
        var squares = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < pictures.Count; i++)
        {
            var a = pictures[i];
            for (int y = a.Top >> 9; y <= (a.Bottom - 1) >> 9; y++)
                for (int x = a.Left >> 9; x <= (a.Right - 1) >> 9; x++)
                {
                    if (!squares.TryGetValue((x, y), out var others))
                        squares[(x, y)] = others = [];
                    foreach (int j in others)
                    {
                        var b = pictures[j];
                        int left = Math.Max(a.Left, b.Left), top = Math.Max(a.Top, b.Top);
                        if (left < Math.Min(a.Right, b.Right) && top < Math.Min(a.Bottom, b.Bottom) && left >> 9 == x && top >> 9 == y)
                            yield return (i, j);
                    }
                    others.Add(i);
                }
        }
    }

    /// <summary>
    /// Where the cells of both overlap, clients let the row decide, then the column (seen in fairylandPK-04). Where the axes disagree, the
    /// column decides for lying pictures (seen in ninja01) and the nearer front corner for standing ones.
    /// </summary>
    private static bool IsBehind(Footprint a, Footprint b, bool later, bool lying)
    {
        bool behind = a.Right < b.Left || a.Bottom < b.Top, front = b.Right < a.Left || b.Bottom < a.Top;
        if (behind != front)
            return behind;
        if (behind && lying)
            return a.Right < b.Left;
        if (behind)
            return a.Front != b.Front ? a.Front < b.Front : later;
        return a.Bottom != b.Bottom ? a.Bottom < b.Bottom : a.Right != b.Right ? a.Right < b.Right : later;
    }
}
