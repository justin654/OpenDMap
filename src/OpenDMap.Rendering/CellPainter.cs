using System.Runtime.InteropServices;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

internal sealed class CellPainter : IDisposable
{
    private readonly Dictionary<(MapLayers Kind, int Column, int Row), CellImage> images = [];
    private CellGrid cells = null!;
    private SceneGrid scenes = null!;
    /// <summary>The heights that the colours go over, and what they were last widened for.</summary>
    private (int Low, int High)? heights;
    private (CellGrid Cells, SceneGrid Scenes) heightsOf;

    /// <summary>One pixel for each cell. What it was made from never changes, so another reference means it has to be made again.</summary>
    private sealed class CellImage(SKImage image, CellChunk[] own, SceneChunk?[] over, (int, int) heights) : IDisposable
    {
        public const int Chunks = 4, Size = Chunks * CellGrid.ChunkSize;

        public SKImage Image => image;
        public bool IsFrom(ReadOnlySpan<CellChunk> nowOwn, ReadOnlySpan<SceneChunk?> nowOver, (int, int) nowHeights)
        {
            if (heights != nowHeights || nowOwn.Length != own.Length)
                return false;
            for (int i = 0; i < own.Length; i++)
                if (!ReferenceEquals(own[i], nowOwn[i]) || !ReferenceEquals(over[i], nowOver[i]))
                    return false;
            return true;
        }
        public void Dispose() => image.Dispose();
    }

    /// <summary>
    /// Makes at most <paramref name="left"/> images again, so that a change of the whole map doesn't hold up the drawing. Gives true if
    /// some are left.
    /// </summary>
    public bool Draw(SKCanvas canvas, MapWindow window, MapFrame frame, MapLayers layers, int left)
    {
        cells = frame.Cells;
        scenes = frame.Scene.SceneCells;
        var places = frame.Scene.State.Places;
        bool more = false;
        foreach (var kind in (ReadOnlySpan<MapLayers>)[MapLayers.Heights, MapLayers.GroundTypes, MapLayers.Blocked])
            if (layers.HasFlag(kind))
                more |= Draw(canvas, window, places, kind, ref left);
        return more;
    }

    private bool Draw(SKCanvas canvas, MapWindow window, MapGeometry places, MapLayers kind, ref int left)
    {
        const int size = CellImage.Size;
        var range = kind == MapLayers.Heights ? Heights() : default;
        var own = new CellChunk[CellImage.Chunks * CellImage.Chunks];
        var over = new SceneChunk?[own.Length];
        bool more = false;
        using var paint = new SKPaint();
        canvas.Save();
        canvas.Concat(window.CellMatrix(places));
        for (int row = 0; row * size < cells.Height; row++)
            for (int column = 0; column * size < cells.Width; column++)
            {
                int x = column * size, y = row * size, wide = Math.Min(size, cells.Width - x), high = Math.Min(size, cells.Height - y);
                if (!window.SeesCells(places, x, y, x + wide, y + high))
                    continue;
                int count = 0;
                for (int j = row * CellImage.Chunks; j < Math.Min(cells.ChunkRows, (row + 1) * CellImage.Chunks); j++)
                    for (int i = column * CellImage.Chunks; i < Math.Min(cells.ChunkColumns, (column + 1) * CellImage.Chunks); i++, count++)
                    {
                        own[count] = cells.Chunk(i, j);
                        over[count] = scenes.Chunk(i, j);
                    }
                images.TryGetValue((kind, column, row), out var image);
                if (image?.IsFrom(own.AsSpan(0, count), over.AsSpan(0, count), range) != true)
                    if (left > 0)
                    {
                        left--;
                        image?.Dispose();
                        image = new(MakeCells(kind, own, over, wide, high, range), own[..count], over[..count], range);
                        images[(kind, column, row)] = image;
                    }
                    else
                        more = true;
                if (image is not null)
                    canvas.DrawImage(image.Image, x, y, window.Zoom < 0.05 ? Images.Smooth : Images.Sharp, paint);
            }
        canvas.Restore();
        return more;
    }

    /// <summary>
    /// In steps of 16. It only widens as long as the map is open, so that the colours don't jump while heights are painted.
    /// </summary>
    private (int Low, int High) Heights()
    {
        if (heights is { } known && heightsOf == (cells, scenes))
            return known;
        var (low, high) = heights ?? (int.MaxValue, int.MinValue);
        for (int row = 0; row < cells.ChunkRows; row++)
            for (int column = 0; column < cells.ChunkColumns; column++)
            {
                var own = cells.Chunk(column, row);
                (low, high) = (Math.Min(low, own.Low), Math.Max(high, own.High));
                if (scenes.Chunk(column, row) is { } over)
                    (low, high) = (Math.Min(low, over.Low), Math.Max(high, over.High));
            }
        // a broken scene can hold any number
        const int most = 1 << 24;
        (low, high) = (Math.Clamp(low, -most, most), Math.Clamp(high, -most, most));
        heightsOf = (cells, scenes);
        heights = (low & ~15, (high + 15) & ~15);
        return heights.Value;
    }

    private static readonly uint[] HeightColours = [.. Enumerable.Range(0, 256)
        .Select(i => Pixel(SKColor.FromHsv(240f * (255 - i) / 255, 90, 100, 120)))];

    /// <summary>Blue, green, red and alpha in one number, the colours multiplied by the alpha.</summary>
    private static uint Pixel(SKColor c)
    {
        return (uint)(c.Alpha << 24 | Times(c.Red) << 16 | Times(c.Green) << 8 | Times(c.Blue));
        int Times(byte part) => (part * c.Alpha + 127) / 255;
    }

    private static readonly uint BlockedColour = Pixel(new(255, 40, 40, 110));

    private static uint HeightColour(int height, int low, int high) =>
        low == high ? 0 : HeightColours[(Math.Clamp(height, low, high) - low) * 255L / (high - low)];

    private static readonly uint[] TypeColours = [.. Enumerable.Range(0, 360).Select(i => Pixel(SKColor.FromHsv(i, 80, 100, 130)))];

    private static uint TypeColour(int type) => type == 0 ? 0 : TypeColours[CellColours.HueOf(type)];

    private static SKImage MakeCells(MapLayers kind, CellChunk[] own, SceneChunk?[] over, int width, int height, (int Low, int High) range)
    {
        const int size = CellGrid.ChunkSize;
        byte[] bytes = new byte[width * height * 4];
        var pixels = MemoryMarshal.Cast<byte, uint>(bytes.AsSpan());
        int columns = (width + size - 1) / size;
        for (int y = 0; y < height; y++)
            for (int column = 0; column < columns; column++)
            {
                int chunk = y / size * columns + column, at = y % size * size, wide = Math.Min(size, width - column * size);
                var cells = own[chunk].Cells.Slice(at, wide);
                var to = pixels.Slice(y * width + column * size, wide);
                var scene = over[chunk];
                for (int x = 0; x < wide; x++)
                {
                    var cell = scene?.At(at + x) ?? new SceneCell(cells[x].Blocked, cells[x].GroundType, cells[x].Height);
                    to[x] = kind switch
                    {
                        MapLayers.Blocked => cell.Blocked != 0 ? BlockedColour : 0,
                        MapLayers.Heights => HeightColour(cell.Height, range.Low, range.High),
                        _ => TypeColour(cell.GroundType),
                    };
                }
            }
        return SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), bytes);
    }

    public void Dispose()
    {
        foreach (var image in images.Values)
            image.Dispose();
        images.Clear();
    }
}
