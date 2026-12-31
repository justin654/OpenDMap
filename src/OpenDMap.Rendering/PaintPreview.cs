using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

internal sealed class PaintPreview : IDisposable
{
    /// <summary>A pick laid out on an empty map of its own, where all paint is the pick.</summary>
    private sealed record Laid(MapGeometry Places, GroundPixels Pixels, GroundPaint? Paint);

    private readonly TileStore tiles;
    private GroundPick? pick;
    private Task<Laid?> laid = Task.FromResult<Laid?>(null);

    public event Action? Loaded;

    public PaintPreview(bool wait)
    {
        tiles = new() { Wait = wait, Budget = 96L << 20 };
        tiles.Loaded += () => Loaded?.Invoke();
    }

    public void DrawStamp(SKCanvas canvas, MapWindow window, MapGeometry places, StampShape stamp, GameFiles files)
    {
        if (!ReferenceEquals(stamp.Pick, pick) || laid is { IsCompletedSuccessfully: true, Result: null })
        {
            pick = stamp.Pick;
            laid = laid.ContinueWith(_ => LayOut(stamp.Pick, files), TaskScheduler.Default); // one by one, so that the last one ends last
            if (tiles.Wait)
                laid.Wait();
            else
                laid.ContinueWith(done =>
                {
                    if (done.Result is not null) // else the next picture tries again
                        Loaded?.Invoke();
                }, TaskContinuationOptions.OnlyOnRanToCompletion);
        }
        if (!laid.IsCompleted || laid.Result is not { } there)
            return;
        // from where it lies on its own map to where it is held
        PixelRect from = stamp.Pick.Place(there.Places, 0, 0), to = stamp.Pick.Place(places, stamp.CellX, stamp.CellY);
        int across = to.Left - from.Left, down = to.Top - from.Top;
        var place = there.Pixels.Base.Place;
        PixelRect ground = new(place.Left + across, place.Top + down, place.Right + across, place.Bottom + down);
        tiles.Ask(there.Pixels, there.Paint, window, ground, onlyPainted: true);
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(204) };
        tiles.Draw(canvas, paint);
    }

    /// <summary>Null if a file it needs is in use now.</summary>
    private static Laid? LayOut(GroundPick pick, GameFiles files)
    {
        const string path = "map/puzzle/stamp.pul";
        const int size = PaintPlane.Size;
        int cells = Math.Max(pick.CellsX, pick.CellsY);
        byte[] empty = PieceGround.Create(cells * MapGeometry.CellWidth / size + 2, cells * MapGeometry.CellHeight / size + 2, "").Write();
        var map = MapState.From(new(DMapFile.NewHead(1004), new(260, path), cells, cells, [.. new MapCell[cells * cells]], [], [], [], []));
        try
        {
            var ground = PaintBase.Of(map, new LayeredFiles(files, new Dictionary<string, byte[]> { [path] = empty }), size)!;
            var pixels = new GroundPixels(files, new(files, 64L << 20), ground);
            return new(map.Places, pixels, StampEdits.Stamp(map, pixels, pick, 0, 0, 0, StampParts.Ground | StampParts.Water).Paint);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    /// <summary>
    /// The rim of the brush, and thinner where its soft part begins; or the squares or corners it takes. And the line to it.
    /// </summary>
    public static void DrawBrush(SKCanvas canvas, MapWindow window, PixelRect ground, BrushShape brush)
    {
        SKPoint On(double x, double y) =>
            new((float)((ground.Left + x - window.X) * window.Zoom), (float)((ground.Top + y - window.Y) * window.Zoom));
        using var line = new SKPath();
        var middle = On(brush.X, brush.Y);
        if (brush.From is var (fromX, fromY))
        {
            line.MoveTo(On(fromX, fromY));
            line.LineTo(middle);
        }
        if (!brush.Rows.IsDefaultOrEmpty)
        {
            var rows = brush.Rows;
            line.MoveTo(On(rows[0].Left, rows[0].Top));
            foreach (var row in rows)
            {
                line.LineTo(On(row.Right, row.Top));
                line.LineTo(On(row.Right, row.Top + SquareRow.Height));
            }
            foreach (var row in rows.Reverse())
            {
                line.LineTo(On(row.Left, row.Top + SquareRow.Height));
                line.LineTo(On(row.Left, row.Top));
            }
            line.Close();
        }
        else if (brush.Corners.IsDefaultOrEmpty)
        {
            Ellipse(line, brush.Width);
            if (brush.Soft is > 0 and < 1)
            {
                using var core = new SKPath();
                Ellipse(core, brush.Width * (1 - brush.Soft));
                Outline.Draw(canvas, core, window.Line / 2f, SKColors.White.WithAlpha(140));
            }
            if (brush.OuterWidth > brush.Width)
            {
                using var outer = new SKPath();
                Ellipse(outer, brush.OuterWidth);
                Outline.Draw(canvas, outer, window.Line * 0.9f, new SKColor(255, 198, 88, 220));
            }
        }
        Outline.Draw(canvas, line, window.Line, SKColors.White);
        using var dots = new SKPaint { IsAntialias = true };
        // so small from far away that they don't run together
        float radius = (float)Math.Clamp(window.Zoom * 16, 1, 4);
        const int apart = PaintedGround.BlockSize / (PaintedGround.Corners - 1);
        foreach (var (x, y) in brush.Corners.IsDefault ? [] : brush.Corners)
            foreach (var (colour, half) in (ReadOnlySpan<(SKColor, float)>)[(SKColors.Black, radius + 1), (SKColors.White, radius)])
            {
                dots.Color = colour;
                canvas.DrawCircle(On(x * apart, y * apart), half, dots);
            }

        void Ellipse(SKPath path, double width)
        {
            float wide = (float)(width / 2 * window.Zoom);
            path.AddOval(new(middle.X - wide, middle.Y - wide / 2, middle.X + wide, middle.Y + wide / 2));
        }
    }

    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose()
    {
        laid.Wait();
        tiles.Dispose();
    }
}
