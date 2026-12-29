namespace OpenDMap.Editing;

public static partial class WaterEdits
{
    /// <summary>In pixels. The alpha of the clients' shores goes up in three steps, and with another colour each would be seen.</summary>
    private const int Blur = 8;
    private const int Size = PaintPlane.Size, Wide = Size + 2 * Blur;

    /// <summary>
    /// The water that the original has already becomes a part of the layer, shores by how clear they are. What is painted there stays.
    /// </summary>
    /// <param name="look">For a map without painted water.</param>
    /// <returns>The same paint if there is nothing more to take.</returns>
    public static GroundPaint Take(GroundPaint paint, GroundPixels pixels, PaintSource look, CancellationToken stop,
        IProgress<double>? progress = null)
    {
        if (pixels.Water is not { } own)
            return paint;
        int clearest = 255 - (int)(pixels.ColourOf(own.Look) >> 24);
        return With(paint, PaintTiles.Change(Of(paint, look), PaintTiles.Everywhere, (column, row, tile) =>
        {
            using var rented = new RentedBytes(Count);
            var cover = rented.Span;
            if (!ReadOwn(pixels, column, row, clearest, cover))
                return tile;
            LeaveLand(paint, column, row, cover);
            byte[]? before = WeightsOn(paint, column, row);
            for (int i = 0; i < before?.Length; i++)
                cover[i] = Math.Max(cover[i], before[i]);
            return cover.SequenceEqual(before) ? tile : PaintPlane.Of(cover) is { } weight ? new([new(0, weight)]) : null;
        }, stop, progress));
    }

    /// <summary>False if there is none on this tile.</summary>
    private static bool ReadOwn(GroundPixels pixels, int column, int row, int clearest, Span<byte> cover)
    {
        using var rented = new RentedBytes(Wide * Wide);
        var around = rented.Span;
        pixels.OriginalAlpha(column * Size - Blur, row * Size - Blur, Wide, Wide, around);
        foreach (ref byte one in around)
            one = MapWater.IsClear(one) ? (byte)Math.Min(255, 2 * 255 * (255 - one) / clearest) : (byte)0;
        if (!around.ContainsAnyExcept((byte)0))
            return false;
        Soften(around, cover);
        return true;
    }

    /// <summary>Each pixel becomes the mean of the square around it.</summary>
    private static void Soften(ReadOnlySpan<byte> around, Span<byte> to)
    {
        const int before = 2 * Blur, side = before + 1;
        Span<int> sums = stackalloc int[Wide]; // of so many lines, for each column
        for (int y = 0; y < before; y++)
            Add(around.Slice(y * Wide, Wide), sums, 1);
        for (int y = 0; y < Size; y++)
        {
            Add(around.Slice((y + before) * Wide, Wide), sums, 1);
            int sum = 0;
            foreach (int one in sums[..before])
                sum += one;
            for (int x = 0; x < Size; x++)
            {
                sum += sums[x + before];
                to[y * Size + x] = (byte)(sum / (side * side));
                sum -= sums[x];
            }
            Add(around.Slice(y * Wide, Wide), sums, -1);
        }

        static void Add(ReadOnlySpan<byte> line, Span<int> sums, int times)
        {
            for (int x = 0; x < line.Length; x++)
                sums[x] += times * line[x];
        }
    }

    private static void LeaveLand(GroundPaint paint, int column, int row, Span<byte> cover)
    {
        using var rented = new RentedBytes(Count);
        using var land = new RentedBytes(Count);
        land.Span.Clear();
        foreach (var part in paint.Tile(column, row)?.Parts ?? [])
            if (!PaintFill.IsOwn(paint, part.Source))
            {
                part.Weight.Read(rented.Span);
                TileBytes.Add(land.Span, rented.Span);
            }
        for (int i = 0; i < Count; i++)
            cover[i] = (byte)(cover[i] * (255 - land.Span[i]) / 255);
    }
}
