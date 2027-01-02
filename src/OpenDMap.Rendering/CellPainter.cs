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
        foreach (var kind in (ReadOnlySpan<MapLayers>)[MapLayers.Heights, MapLayers.GroundTypes, MapLayers.CellFlags, MapLayers.Blocked])
            if (layers.HasFlag(kind))
                more |= Draw(canvas, window, places, kind, ref left);
        if (window.Zoom >= 1.5 && (layers & (MapLayers.Heights | MapLayers.GroundTypes)) != 0)
            DrawNumbers(canvas, window, places, layers);
        return more;
    }

    private bool Draw(SKCanvas canvas, MapWindow window, MapGeometry places, MapLayers kind, ref int left)
    {
        const int size = CellImage.Size;
        var range = kind == MapLayers.Heights ? Heights() : default;
        var own = new CellChunk[CellImage.Chunks * CellImage.Chunks];
        var over = new SceneChunk?[own.Length];
        bool more = false;
        bool hatch = kind == MapLayers.Blocked && window.Zoom >= 0.75;
        using var paint = new SKPaint();
        if (hatch)
            canvas.SaveLayer();
        else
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
        if (hatch)
            DrawHatch(canvas, window);
        canvas.Restore();
        return more;
    }

    /// <summary>Diagonal stripes inside blocked cells so they stand out on red or dark ground too.</summary>
    private static void DrawHatch(SKCanvas canvas, MapWindow window)
    {
        const float step = 10f;
        canvas.ResetMatrix();
        using var stripes = new SKPath();
        float span = window.Width + window.Height;
        for (float at = -window.Height; at < span; at += step)
        {
            stripes.MoveTo(at, 0);
            stripes.LineTo(at + window.Height, window.Height);
        }
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = new(255, 180, 180, 90), IsAntialias = true,
            BlendMode = SKBlendMode.SrcATop,
        };
        canvas.DrawPath(stripes, paint);
    }

    private void DrawNumbers(SKCanvas canvas, MapWindow window, MapGeometry places, MapLayers layers)
    {
        ReadOnlySpan<(double X, double Y)> corners =
            [window.MapAt(0, 0), window.MapAt(window.Width, 0), window.MapAt(0, window.Height), window.MapAt(window.Width, window.Height)];
        int minX = cells.Width - 1, maxX = 0, minY = cells.Height - 1, maxY = 0;
        foreach (var (mx, my) in corners)
        {
            var (cx, cy) = places.CellAt(mx, my);
            minX = Math.Min(minX, cx);
            maxX = Math.Max(maxX, cx);
            minY = Math.Min(minY, cy);
            maxY = Math.Max(maxY, cy);
        }
        minX = Math.Clamp(minX - 1, 0, cells.Width - 1);
        maxX = Math.Clamp(maxX + 1, 0, cells.Width - 1);
        minY = Math.Clamp(minY - 1, 0, cells.Height - 1);
        maxY = Math.Clamp(maxY + 1, 0, cells.Height - 1);

        bool both = layers.HasFlag(MapLayers.Heights) && layers.HasFlag(MapLayers.GroundTypes);
        bool heights = layers.HasFlag(MapLayers.Heights);
        using var font = new SKFont(SKTypeface.Default, 11);
        using var shadow = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var light = new SKPaint { Color = SKColors.White, IsAntialias = true };
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                var seen = SceneGrid.Seen(cells, scenes, x, y).Cell;
                string? text = both ? ((seen.Height, seen.GroundType) is (0, 0) ? null : $"{seen.Height}/{seen.GroundType}")
                    : heights ? (seen.Height == 0 ? null : $"{seen.Height}")
                    : (seen.GroundType == 0 ? null : $"{seen.GroundType}");
                if (text is null)
                    continue;
                var (mx, my) = places.CellMiddle(x, y);
                float sx = window.ScreenX(mx), sy = window.ScreenY(my) + 4;
                if (sx < -40 || sy < -20 || sx > window.Width + 40 || sy > window.Height + 20)
                    continue;
                canvas.DrawText(text, sx + 1, sy + 1, SKTextAlign.Center, font, shadow);
                canvas.DrawText(text, sx, sy, SKTextAlign.Center, font, light);
            }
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
    private static readonly uint FlagColour = Pixel(new(45, 145, 255, 115));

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
                        MapLayers.Blocked => cell.IsBlocked ? BlockedColour : 0,
                        MapLayers.CellFlags => cell.HasSurfaceFlag ? FlagColour : 0,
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
