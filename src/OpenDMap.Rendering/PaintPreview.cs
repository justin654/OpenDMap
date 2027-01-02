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

    /// <summary>
    /// The material of a spline, tiled in world space with its rim or shore under it, drawn below the sprites so that roads and rivers
    /// already pass under bridges, trees and buildings before Apply.
    /// </summary>
    public static void DrawSplineMaterial(SKCanvas canvas, MapWindow window, MapGeometry places, PixelRect ground, SplineShape spline,
        PictureStore pictures)
    {
        if (spline.Curve.IsEmpty)
            return;
        // drawn twice as high and squashed, so that round caps and joins become isometric ovals
        var paths = Spines(window, places, ground, spline, 2f).Select(line => Path([line])).ToArray();
        canvas.Save();
        canvas.Scale(1f, 0.5f);
        canvas.ClipRect(new((float)((ground.Left - window.X) * window.Zoom), (float)(2.0 * (ground.Top - window.Y) * window.Zoom),
            (float)((ground.Right - window.X) * window.Zoom), (float)(2.0 * (ground.Bottom - window.Y) * window.Zoom)));
        if (spline.Rim is { } rim)
            DrawBand(canvas, paths, rim, true, spline.Strength, window, ground, pictures);
        DrawBand(canvas, paths, spline.Road, false, spline.Strength, window, ground, pictures);
        canvas.Restore();
        foreach (var path in paths)
            path.Dispose();
    }

    /// <summary>Each mirror on its own, so that where they cross the preview is as strong as both.</summary>
    private static void DrawBand(SKCanvas canvas, SKPath[] paths, SplineBand band, bool rim, int strength, MapWindow window, PixelRect ground,
        PictureStore pictures)
    {
        float width = (float)(band.Width * window.Zoom), soft = Math.Clamp(band.Soft, 0, 100) / 100f;
        if (width < 1f)
            return;
        var texture = band.Ink as SplineInk.Texture;
        var image = texture is null ? null : pictures.Get(texture.Path, PictureStore.LevelFor(window.Zoom), texture.Stochastic);
        double tileSize = texture?.Stochastic == true ? StochasticTile.Size : PaintPlane.Size;
        using var shader = image is null ? null : SKShader.CreateImage(image, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat,
            SKMatrix.CreateScaleTranslation((float)(tileSize * window.Zoom / image.Width), (float)(2.0 * tileSize * window.Zoom / image.Height),
                (float)((ground.Left - window.X) * window.Zoom), (float)(2.0 * (ground.Top - window.Y) * window.Zoom)));
        using var tint = shader is null || texture is not { Tint: not 0 and var water } ? null
            : SKColorFilter.CreateBlendMode(Rgb(water).WithAlpha(110), SKBlendMode.SrcATop);
        using var blur = soft > 0 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Clamp(width * soft * 0.18f, 0.5f, 32f)) : null;
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true,
            StrokeWidth = Math.Max(1f, width * (1f - 0.16f * soft)), Color = Colour(band.Ink, rim, shader is not null, strength),
            Shader = shader, ColorFilter = tint, MaskFilter = blur,
        };
        foreach (var path in paths)
            canvas.DrawPath(path, paint);
    }

    /// <summary>The colour of a band, which is the opacity of its texture when <paramref name="loaded"/>.</summary>
    private static SKColor Colour(SplineInk ink, bool rim, bool loaded, int strength)
    {
        float strong = Math.Clamp(strength, 1, 100) / 100f;
        byte Alpha(uint most, int least) => (byte)Math.Clamp(Math.Round(most * strong), least, 255);
        return ink switch
        {
            SplineInk.Erase => new(235, 95, 85, (byte)Math.Clamp(strength * 0.9, 30, 110)),
            SplineInk.Hole => new(12, 14, 20, (byte)Math.Clamp(strength * 2.1, 40, 215)),
            SplineInk.FlatWater(var water) => Rgb(water).WithAlpha(Alpha(water >> 24, 20)),
            SplineInk.Texture(_, var water, _) when loaded => SKColors.White.WithAlpha(water >> 24 > 0 ? Alpha(water >> 24, 20) : Alpha(255, 1)),
            SplineInk.Texture => rim ? new(255, 198, 88, 72) : new(120, 220, 255, 72),
            _ => rim ? new(255, 198, 88, 56) : new(255, 255, 255, 68), // Original, Untextured
        };
    }

    private static SKColor Rgb(uint argb) => new((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    /// <summary>
    /// The centerline of a spline with its symmetry mirrors dashed, the bank prop places, and the nodes, over the sprites; or before the
    /// first click the brush outline.
    /// </summary>
    public static void DrawSpline(SKCanvas canvas, MapWindow window, MapGeometry places, PixelRect ground, SplineShape spline)
    {
        SKPoint On((double X, double Y) p) =>
            new((float)((ground.Left + p.X - window.X) * window.Zoom), (float)((ground.Top + p.Y - window.Y) * window.Zoom));

        if (spline.Curve is [var (x, y)])
            DrawBrush(canvas, window, ground, new(x, y, spline.Road.Width, 0, [], OuterWidth: spline.Rim?.Width ?? 0));
        else if (Spines(window, places, ground, spline, 1f) is [var middle, .. var mirrors])
            DrawSpines(canvas, window, middle, mirrors, spline.Road.Ink);
        using var dot = new SKPaint { IsAntialias = true };
        float radius = Math.Clamp((float)(window.Zoom * 4.2), 2.5f, 5f);
        foreach (var bank in spline.BankProps)
            Dot(On(bank), [(new(0, 0, 0, 175), radius + 1.2f), (new(74, 222, 128, 235), radius)]);
        for (int i = 0; i < spline.Nodes.Length; i++)
        {
            bool active = i == spline.ActiveNode;
            float r = (active ? 6.5f : 5.0f) * Math.Max(1f, window.Line * 0.85f);
            var ring = active ? new SKColor(255, 198, 88) : i >= 1 && i == spline.Nodes.Length - 1 ? new SKColor(74, 222, 128) : SKColors.White;
            Dot(On(spline.Nodes[i]), [(new(12, 14, 18, 235), r + 1.8f), (ring, r), (new(18, 22, 28), r * 0.42f)]);
        }

        void Dot(SKPoint at, ReadOnlySpan<(SKColor Colour, float Radius)> circles)
        {
            foreach (var (colour, r) in circles)
            {
                dot.Color = colour;
                canvas.DrawCircle(at, r, dot);
            }
        }
    }

    /// <summary>Solid, or dashed when the spline takes paint away.</summary>
    private static void DrawSpines(SKCanvas canvas, MapWindow window, SKPoint[] middle, SKPoint[][] mirrors, SplineInk ink)
    {
        using var line = Path([middle]);
        if (ink is SplineInk.Erase or SplineInk.Original)
            Dashed(line, 6f, Math.Max(1.4f, window.Line * 1.2f), ink is SplineInk.Erase ? new(245, 110, 100, 225) : new(255, 255, 255, 185));
        else
            Outline.Draw(canvas, line, Math.Max(1.1f, window.Line), new SKColor(80, 225, 255, 195));
        using var mirrored = Path(mirrors);
        Dashed(mirrored, 5f, Math.Max(1f, window.Line * 0.9f), new(80, 225, 255, 145));

        void Dashed(SKPath path, float dash, float width, SKColor colour)
        {
            using var effect = SKPathEffect.CreateDash([dash * window.Line, 4f * window.Line], 0);
            using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = colour, PathEffect = effect, IsAntialias = true };
            canvas.DrawPath(path, paint);
        }
    }

    /// <summary>The curve on screen and then each of its symmetry mirrors, with y times <paramref name="high"/>.</summary>
    private static SKPoint[][] Spines(MapWindow window, MapGeometry places, PixelRect ground, SplineShape spline, float high)
    {
        var mode = spline.Curve.Length > 1 ? spline.Symmetry : SymmetryMode.Off;
        var mirrored = spline.Curve.Select(p => Symmetry.WorldPixels(mode, places, ground.Left + p.X, ground.Top + p.Y)).ToArray();
        return [.. Enumerable.Range(0, mirrored.Length == 0 ? 0 : mirrored[0].Length).Select(m => mirrored
            .Select(p => new SKPoint((float)((p[m].X - window.X) * window.Zoom), (float)(high * (p[m].Y - window.Y) * window.Zoom))).ToArray())];
    }

    /// <summary>Open lines; one point is a dot, for round caps to draw.</summary>
    private static SKPath Path(IEnumerable<SKPoint[]> lines)
    {
        var path = new SKPath();
        foreach (var line in lines)
            path.AddPoly(line.Length > 1 ? line : [line[0], line[0] + new SKPoint(0.01f, 0)], close: false);
        return path;
    }


    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose()
    {
        laid.Wait();
        tiles.Dispose();
    }
}
