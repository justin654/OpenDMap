using OpenDMap.Editing;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <param name="Size">The sides of a cell on the map.</param>
/// <param name="Left">Where on the map it begins.</param>
/// <param name="Repeats">It goes on in all directions.</param>
internal readonly record struct MosaicGrid(int Columns, int Rows, int Size, double Left, double Top, bool Repeats = false)
{
    /// <summary>The last ones are in view too.</summary>
    public CellRect Seen(MapWindow window)
    {
        var seen = new CellRect((int)Math.Floor((window.X - Left) / Size), (int)Math.Floor((window.Y - Top) / Size),
            (int)Math.Floor((window.Right - Left) / Size), (int)Math.Floor((window.Bottom - Top) / Size));
        return Repeats ? seen
            : new(Math.Max(0, seen.Left), Math.Max(0, seen.Top), Math.Min(Columns - 1, seen.Right), Math.Min(Rows - 1, seen.Bottom));
    }
}

/// <summary>
/// A graphics card takes as long for a small picture as for a large one, and a ground from far away has tens of thousands. This puts them
/// together on a few large sheets first.
/// </summary>
internal sealed class Mosaic : IDisposable
{
    private const int Side = 512;

    private sealed class Sheet(int columns, int rows, int cell) : IDisposable
    {
        private static readonly SKPaint Instead = new() { BlendMode = SKBlendMode.Src };
        private readonly SKSurface surface =
            SKSurface.Create(new SKImageInfo(columns * cell, rows * cell, SKColorType.Bgra8888, SKAlphaType.Premul));
        private readonly SKImage?[] cells = new SKImage?[columns * rows];
        private SKImage? image;
        public int Columns => columns;
        public int Rows => rows;
        public long Frame;

        /// <summary>Two images are the same picture only if they are the same object.</summary>
        public void Set(int x, int y, SKImage? picture)
        {
            ref var old = ref cells[y * columns + x];
            if (ReferenceEquals(old, picture))
                return;
            old = picture;
            image?.Dispose();
            image = null;
            var place = SKRectI.Create(x * cell, y * cell, cell, cell);
            if (picture is not null)
                Images.Draw(surface.Canvas, picture, place, Instead);
            else
            {
                using var clear = new SKPaint { BlendMode = SKBlendMode.Clear };
                surface.Canvas.DrawRect(place, clear);
            }
        }

        public SKImage Image => image ??= surface.Snapshot();

        public void Dispose()
        {
            image?.Dispose();
            surface.Dispose();
        }
    }

    private readonly Dictionary<(int X, int Y), Sheet> sheets = [];
    private (int Columns, int Rows, int Cell) shape;
    private long frame;

    /// <param name="cell">The sides of a cell's picture.</param>
    public void Draw(SKCanvas canvas, MapWindow window, MosaicGrid grid, int cell, Func<int, int, SKImage?> imageAt, SKPaint? paint = null)
    {
        var (columns, rows, size, left, top, _) = grid;
        if (columns == 0 || rows == 0)
            return;
        if (shape != (columns, rows, cell))
            Forget();
        shape = (columns, rows, cell);
        frame++;
        var seen = grid.Seen(window);
        int cells = Side / cell;
        for (int y = seen.Top, nextY; y <= seen.Bottom; y = nextY)
        {
            int beginY = (int)Math.Floor((double)y / rows) * rows, sheetY = (y - beginY) / cells;
            nextY = beginY + Math.Min(rows, (sheetY + 1) * cells);
            for (int x = seen.Left, nextX; x <= seen.Right; x = nextX)
            {
                int beginX = (int)Math.Floor((double)x / columns) * columns, sheetX = (x - beginX) / cells;
                nextX = beginX + Math.Min(columns, (sheetX + 1) * cells);
                var sheet = SheetAt(sheetX, sheetY, cells);
                for (int row = y; row < nextY && row <= seen.Bottom; row++)
                    for (int column = x; column < nextX && column <= seen.Right; column++)
                        sheet.Set((column - beginX) % cells, (row - beginY) % cells, imageAt(column - beginX, row - beginY));
                double atX = left + (double)(nextX - sheet.Columns) * size, atY = top + (double)(nextY - sheet.Rows) * size;
                Images.Draw(canvas, sheet.Image, window.Screen(atX, atY, left + (double)nextX * size, top + (double)nextY * size),
                    paint);
            }
        }
        foreach (var (at, old) in sheets.Where(s => s.Value.Frame < frame).ToList())
        {
            old.Dispose();
            sheets.Remove(at);
        }
    }

    private Sheet SheetAt(int x, int y, int cells)
    {
        if (!sheets.TryGetValue((x, y), out var sheet))
            sheets[(x, y)] = sheet = new(Math.Min(cells, shape.Columns - x * cells), Math.Min(cells, shape.Rows - y * cells), shape.Cell);
        sheet.Frame = frame;
        return sheet;
    }

    private void Forget()
    {
        foreach (var sheet in sheets.Values)
            sheet.Dispose();
        sheets.Clear();
    }

    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose() => Forget();
}
