using System.Collections.Concurrent;

namespace OpenDMap.Editing;

public static partial class WaterEdits
{
    /// <summary>In pixels. The alpha of the clients' shores goes up in three steps, and with another colour each would be seen.</summary>
    private const int Blur = 8;
    private const int Size = PaintPlane.Size, Wide = Size + 2 * Blur;

    /// <summary>
    /// The water that the original has already becomes a part of the layer, shores by how clear they are. Below it a hole is left, so that
    /// it isn't there twice. What is painted there stays.
    /// </summary>
    /// <param name="look">What it looks like from now on. Water that was painted there before keeps its own.</param>
    /// <returns>The same paint if there is nothing more to take.</returns>
    public static GroundPaint Take(GroundPaint paint, GroundPixels pixels, PaintSource look, CancellationToken stop,
        IProgress<double>? progress = null)
    {
        if (pixels.Water is null)
            return paint;
        var holes = new ConcurrentDictionary<(int Column, int Row), PaintPlane>();
        var (painted, own) = Of(paint, look);
        var water = PaintTiles.Change(painted, PaintTiles.Everywhere, (column, row, tile) =>
        {
            using var rented = new RentedBytes(Count);
            var cover = rented.Span;
            if (!ReadOwn(pixels, column, row, cover))
                return tile;
            LeaveLand(paint, column, row, cover);
            var hole = HoleBelow(cover);
            byte[]? before = WeightsOn(paint, column, row);
            for (int i = 0; i < before?.Length; i++)
                cover[i] = cover[i] <= before[i] ? (byte)0 : (byte)Math.Ceiling((cover[i] - before[i]) * 255.0 / (255 - before[i]));
            if (!cover.ContainsAnyExcept((byte)0))
                return tile;
            if (hole is not null)
                holes[(column, row)] = hole;
            return TileEdits.Replace(tile, -1, own, cover);
        }, stop, progress);
        var (land, number) = PaintEdits.With(paint, PaintSource.Hole);
        return With(holes.IsEmpty ? paint : PaintTiles.Change(land, PaintTiles.Everywhere, (column, row, tile) =>
        {
            if (!holes.TryGetValue((column, row), out var hole))
                return tile;
            using var cover = new RentedBytes(Count);
            hole.Read(cover.Span);
            return TileEdits.Put(tile, number, cover.Span);
        }, stop), water);
    }

    /// <summary>Only where the water is nearly full: along a soft shore the ground would shine through less than before.</summary>
    private static PaintPlane? HoleBelow(ReadOnlySpan<byte> cover)
    {
        const int from = 192;
        using var hole = new RentedBytes(Count);
        for (int i = 0; i < Count; i++)
            hole.Span[i] = (byte)Math.Clamp((cover[i] - from) * 255 / (255 - from), 0, 255);
        return PaintPlane.Of(hole.Span);
    }

    /// <summary>False if there is none on this tile.</summary>
    private static bool ReadOwn(GroundPixels pixels, int column, int row, Span<byte> cover)
    {
        using var around = new RentedBytes(Wide * Wide);
        if (!pixels.OwnWater(column * Size - Blur, row * Size - Blur, Wide, Wide, around.Span))
            return false;
        Soften(around.Span, cover);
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
