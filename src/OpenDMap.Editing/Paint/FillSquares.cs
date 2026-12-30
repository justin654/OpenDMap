namespace OpenDMap.Editing;

/// <summary>A grid in which a fill spreads from square to square, numbered row by row.</summary>
internal sealed class FillSquares(int columns, int rows, bool withWater = false)
{
    /// <summary>In squares: flowers, tufts and stones that a fill goes over.</summary>
    private const int LargestHole = 400;

    /// <summary>
    /// There: the square has some of what is filled. Fits: the fill can spread over it. Inside: it is filled. Below: what is filled lies
    /// under water there that can be seen through.
    /// </summary>
    [Flags]
    private enum Is : byte { None = 0, There = 1, Fits = 2, Inside = 4, Seen = 8, Below = 16 }

    private readonly Is[] squares = new Is[columns * rows];
    /// <summary>How much water each square has.</summary>
    private readonly int[] water = withWater ? new int[columns * rows] : [];

    public int Columns => columns;
    public int Rows => rows;

    public void SetThere(int x, int y, bool fits) => squares[y * columns + x] = fits ? Is.There | Is.Fits : Is.There;
    public void SetWater(int x, int y, int amount, bool below)
    {
        water[y * columns + x] = amount;
        if (below)
            squares[y * columns + x] |= Is.Below;
    }

    public bool IsInside(int x, int y) => squares[y * columns + x].HasFlag(Is.Inside);
    public IEnumerable<int> Inside => Enumerable.Range(0, squares.Length).Where(i => squares[i].HasFlag(Is.Inside));

    /// <summary>
    /// How much of what is there around a square is filled. Squares with nothing of it don't count: beside a road the fill reaches under
    /// its soft edge. Below half-clear water that would be seen.
    /// </summary>
    public float ShareAround(int x, int y)
    {
        if ((squares[y * columns + x] & (Is.Below | Is.Inside)) == Is.Below)
            return 0;
        int there = 0, inside = 0;
        for (int row = Math.Max(0, y - 1); row <= Math.Min(rows - 1, y + 1); row++)
            for (int column = Math.Max(0, x - 1); column <= Math.Min(columns - 1, x + 1); column++)
            {
                var square = squares[row * columns + column];
                if (!square.HasFlag(Is.There))
                    continue;
                there++;
                if (square.HasFlag(Is.Inside))
                    inside++;
            }
        return there == 0 ? 0 : (float)inside / there;
    }

    /// <summary>Fills from one square on, or everything that fits.</summary>
    public void Spread(int startX, int startY, bool everywhere, CancellationToken stop)
    {
        if (everywhere)
        {
            for (int i = 0; i < squares.Length; i++)
                if (squares[i].HasFlag(Is.Fits))
                    squares[i] |= Is.Inside;
            return;
        }
        Walk(startY * columns + startX, Is.Fits | Is.Inside, Is.Fits, Is.Inside, stop, null);
    }

    /// <summary>Small places that the fill goes all around are filled too.</summary>
    /// <param name="ponds">Also where water is.</param>
    /// <param name="onlyThere">Not where nothing of what is filled is.</param>
    public void CloseHoles(bool ponds, bool onlyThere, CancellationToken stop)
    {
        var hole = new List<int>();
        for (int i = 0; i < squares.Length; i++)
        {
            if ((squares[i] & (Is.Inside | Is.Seen)) != 0)
                continue;
            hole.Clear();
            bool open = false;
            Walk(i, Is.Inside | Is.Seen, Is.None, Is.Seen, stop, at =>
            {
                int x = at % columns, y = at / columns;
                open |= x == 0 || y == 0 || x == columns - 1 || y == rows - 1;
                if (hole.Count <= LargestHole)
                    hole.Add(at);
            });
            if (!open && hole.Count <= LargestHole)
                foreach (int at in hole)
                    if ((ponds || !withWater || water[at] == 0) && (!onlyThere || squares[at].HasFlag(Is.There)))
                        squares[at] |= Is.Inside;
        }
    }

    /// <summary>From the edge of the water on, the land below is filled too, as long as the water gets stronger.</summary>
    public void SpreadBelow(CancellationToken stop)
    {
        if (!withWater)
            return;
        var next = new Stack<int>(Inside);
        for (int n = 0; next.TryPop(out int at); n++)
        {
            if ((n & 0xFFFF) == 0)
                stop.ThrowIfCancellationRequested();
            if (squares[at].HasFlag(Is.Below))
                squares[at] |= Is.There;
            int x = at % columns, y = at / columns;
            if (x > 0)
                Look(at - 1, water[at]);
            if (x < columns - 1)
                Look(at + 1, water[at]);
            if (y > 0)
                Look(at - columns, water[at]);
            if (y < rows - 1)
                Look(at + columns, water[at]);
        }

        void Look(int at, int least)
        {
            if ((squares[at] & (Is.Below | Is.Inside)) != Is.Below || water[at] <= least)
                return;
            squares[at] |= Is.Inside;
            next.Push(at);
        }
    }

    /// <summary>
    /// All squares that hang together and have just <paramref name="wanted"/> of the flags <paramref name="of"/> get
    /// <paramref name="mark"/>, one of these.
    /// </summary>
    private void Walk(int start, Is of, Is wanted, Is mark, CancellationToken stop, Action<int>? found)
    {
        if ((squares[start] & of) != wanted)
            return;
        var next = new Stack<int>([start]);
        squares[start] |= mark;
        for (int n = 0; next.TryPop(out int at); n++)
        {
            if ((n & 0xFFFF) == 0)
                stop.ThrowIfCancellationRequested();
            found?.Invoke(at);
            int x = at % columns, y = at / columns;
            if (x > 0)
                Look(at - 1);
            if (x < columns - 1)
                Look(at + 1);
            if (y > 0)
                Look(at - columns);
            if (y < rows - 1)
                Look(at + columns);
        }

        void Look(int at)
        {
            if ((squares[at] & of) != wanted)
                return;
            squares[at] |= mark;
            next.Push(at);
        }
    }
}
