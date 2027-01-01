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
    /// Draws the live, world-space tiled material preview (edge/shore rim + inner texture/water/hole/erase) underneath sprites
    /// so roads and rivers flow naturally beneath bridges, trees, and buildings before Apply is clicked.
    /// </summary>
    public static void DrawSplineMaterial(
        SKCanvas canvas,
        MapWindow window,
        MapGeometry places,
        PixelRect ground,
        SplineShape spline,
        PictureStore pictures)
    {
        bool hasCurve = !spline.Curve.IsDefaultOrEmpty && spline.Curve.Length >= 2;
        bool hasHover = !hasCurve && spline.Nodes.IsDefaultOrEmpty && spline.HoverPoint is not null;
        if (!hasCurve && !hasHover)
            return;

        float innerPx = (float)(spline.Width * window.Zoom);
        float outerPx = (float)(spline.OuterWidth * window.Zoom);
        if (innerPx < 1f && outerPx < 1f)
            return;

        var paths = BuildIsoSplinePaths(window, places, ground, spline, hasCurve);
        if (paths.Count == 0)
            return;

        float gLeft = (float)((ground.Left - window.X) * window.Zoom);
        float gTop = (float)(2.0 * (ground.Top - window.Y) * window.Zoom);
        float gRight = (float)((ground.Right - window.X) * window.Zoom);
        float gBottom = (float)(2.0 * (ground.Bottom - window.Y) * window.Zoom);

        canvas.Save();
        canvas.Scale(1f, 0.5f);
        canvas.ClipRect(new SKRect(gLeft, gTop, gRight, gBottom));

        try
        {
            // Outer edge / shoreline bank first, underneath the inner road or river ribbon
            if (!spline.Erase && spline.EdgeMaterial is not null && outerPx > innerPx && outerPx >= 2f)
                DrawMaterialPass(canvas, paths, spline.EdgeMaterial, isEdge: true, erase: false, outerPx, spline.Soft, spline.Strength, spline.HardEdge, window, ground, pictures);

            if (innerPx >= 1f)
                DrawMaterialPass(canvas, paths, spline.Material, isEdge: false, spline.Erase, innerPx, spline.Soft, spline.Strength, spline.HardEdge, window, ground, pictures);
        }
        finally
        {
            canvas.Restore();
            foreach (var p in paths)
                p.Dispose();
        }
    }

    private static List<SKPath> BuildIsoSplinePaths(
        MapWindow window,
        MapGeometry places,
        PixelRect ground,
        SplineShape spline,
        bool hasCurve)
    {
        var paths = new List<SKPath>();
        if (!hasCurve)
        {
            var (hx, hy) = spline.HoverPoint!.Value;
            float cx = (float)((ground.Left + hx - window.X) * window.Zoom);
            float cy = (float)(2.0 * (ground.Top + hy - window.Y) * window.Zoom);
            // Zero-length line with Round cap becomes an exact isometric disc/oval after Scale(1, 0.5)
            var dot = new SKPath();
            dot.MoveTo(cx, cy);
            dot.LineTo(cx + 0.01f, cy);
            paths.Add(dot);
            return paths;
        }

        if (spline.Symmetry == SymmetryMode.Off)
        {
            var path = new SKPath();
            for (int i = 0; i < spline.Curve.Length; i++)
            {
                float sx = (float)((ground.Left + spline.Curve[i].X - window.X) * window.Zoom);
                float sy = (float)(2.0 * (ground.Top + spline.Curve[i].Y - window.Y) * window.Zoom);
                if (i == 0)
                    path.MoveTo(sx, sy);
                else
                    path.LineTo(sx, sy);
            }
            paths.Add(path);
            return paths;
        }

        for (int i = 0; i < spline.Curve.Length; i++)
        {
            var mirrors = Symmetry.WorldPixels(spline.Symmetry, places, spline.Curve[i].X + ground.Left, spline.Curve[i].Y + ground.Top);
            if (i == 0)
            {
                for (int m = 0; m < mirrors.Length; m++)
                {
                    var p = new SKPath();
                    p.MoveTo((float)((mirrors[m].X - window.X) * window.Zoom), (float)(2.0 * (mirrors[m].Y - window.Y) * window.Zoom));
                    paths.Add(p);
                }
            }
            else
            {
                for (int m = 0; m < Math.Min(paths.Count, mirrors.Length); m++)
                    paths[m].LineTo((float)((mirrors[m].X - window.X) * window.Zoom), (float)(2.0 * (mirrors[m].Y - window.Y) * window.Zoom));
            }
        }
        return paths;
    }

    private static void DrawMaterialPass(
        SKCanvas canvas,
        List<SKPath> paths,
        PaintSource? source,
        bool isEdge,
        bool erase,
        float strokeWidthPx,
        int soft,
        int strength,
        bool hardEdge,
        MapWindow window,
        PixelRect ground,
        PictureStore pictures)
    {
        float strengthFactor = Math.Clamp(strength, 1, 100) / 100f;
        byte alpha = (byte)Math.Clamp(Math.Round(strengthFactor * 255f), 1, 255);
        float drawWidth = strokeWidthPx;

        SKShader? shader = null;
        SKMaskFilter? maskFilter = null;
        SKColorFilter? colorFilter = null;
        try
        {
            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true,
            };

            if (erase)
            {
                paint.Color = new SKColor(235, 95, 85, (byte)Math.Clamp(strength * 0.9, 30, 110));
            }
            else if (source is { Kind: PaintKind.Empty })
            {
                paint.Color = new SKColor(12, 14, 20, (byte)Math.Clamp(strength * 2.1, 40, 215));
            }
            else if (source is { Kind: PaintKind.Water, Paths.IsEmpty: true })
            {
                uint tint = source.Tint;
                byte ta = (byte)Math.Clamp(Math.Round(((tint >> 24) & 0xFF) * strengthFactor), 20, 255);
                paint.Color = new SKColor((byte)((tint >> 16) & 0xFF), (byte)((tint >> 8) & 0xFF), (byte)(tint & 0xFF), ta);
            }
            else if (source is { Paths: [var path, ..] })
            {
                var img = pictures.Get(path, PictureStore.LevelFor(window.Zoom));
                if (img is not null)
                {
                    float tx = (float)((ground.Left - window.X) * window.Zoom);
                    float ty = (float)(2.0 * (ground.Top - window.Y) * window.Zoom);
                    float sx = (float)(PaintPlane.Size * window.Zoom / img.Width);
                    float sy = (float)(2.0 * PaintPlane.Size * window.Zoom / img.Height);
                    shader = SKShader.CreateImage(img, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat,
                        SKMatrix.CreateScaleTranslation(sx, sy, tx, ty));
                    paint.Shader = shader;

                    if (source.Kind == PaintKind.Water && source.Tint != 0)
                    {
                        uint tint = source.Tint;
                        byte waterAlpha = (byte)((tint >> 24) & 0xFF);
                        byte combined = waterAlpha > 0
                            ? (byte)Math.Clamp(Math.Round(waterAlpha * strengthFactor), 20, 255)
                            : alpha;
                        paint.Color = SKColors.White.WithAlpha(combined);
                        colorFilter = SKColorFilter.CreateBlendMode(
                            new SKColor((byte)((tint >> 16) & 0xFF), (byte)((tint >> 8) & 0xFF), (byte)(tint & 0xFF), 110),
                            SKBlendMode.SrcATop);
                        paint.ColorFilter = colorFilter;
                    }
                    else
                    {
                        paint.Color = SKColors.White.WithAlpha(alpha);
                    }
                }
                else
                {
                    paint.Color = isEdge ? new SKColor(255, 198, 88, 72) : new SKColor(120, 220, 255, 72);
                }
            }
            else
            {
                paint.Color = isEdge ? new SKColor(255, 198, 88, 56) : new SKColor(255, 255, 255, 68);
            }

            if (soft > 0 && !(isEdge && hardEdge))
            {
                float blurRatio = Math.Clamp(soft, 0, 100) / 100f;
                float sigma = Math.Clamp(strokeWidthPx * blurRatio * 0.18f, 0.5f, 32f);
                drawWidth = Math.Max(1f, strokeWidthPx * (1f - 0.16f * blurRatio));
                maskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma);
                paint.MaskFilter = maskFilter;
            }

            paint.StrokeWidth = drawWidth;
            foreach (var p in paths)
                canvas.DrawPath(p, paint);
        }
        finally
        {
            colorFilter?.Dispose();
            maskFilter?.Dispose();
            shader?.Dispose();
        }
    }

    /// <summary>Draws the live Catmull-Rom road/river spline centerline, optional bank prop markers, hover rings, and control nodes on top of sprites.</summary>
    public static void DrawSpline(SKCanvas canvas, MapWindow window, MapGeometry places, PixelRect ground, SplineShape spline)
    {
        SKPoint On(double x, double y) =>
            new((float)((ground.Left + x - window.X) * window.Zoom), (float)((ground.Top + y - window.Y) * window.Zoom));

        if (!spline.Curve.IsDefaultOrEmpty && spline.Curve.Length >= 2)
        {
            // When erasing or when no material texture is selected, show a subtle dashed centerline
            bool subtle = spline.Erase || spline.Material is null;
            using var centerPath = new SKPath();
            centerPath.MoveTo(On(spline.Curve[0].X, spline.Curve[0].Y));
            for (int i = 1; i < spline.Curve.Length; i++)
                centerPath.LineTo(On(spline.Curve[i].X, spline.Curve[i].Y));

            if (subtle)
            {
                using var dash = SKPathEffect.CreateDash([6f * window.Line, 4f * window.Line], 0);
                using var stroke = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = Math.Max(1.4f, window.Line * 1.2f),
                    Color = spline.Erase ? new SKColor(245, 110, 100, 225) : new SKColor(255, 255, 255, 185),
                    PathEffect = dash,
                    IsAntialias = true,
                };
                canvas.DrawPath(centerPath, stroke);
            }
            else
            {
                Outline.Draw(canvas, centerPath, Math.Max(1.1f, window.Line * 1.0f), new SKColor(80, 225, 255, 195));
            }

            if (spline.Symmetry != SymmetryMode.Off)
            {
                var mirrorPaths = new List<SKPath>();
                for (int i = 0; i < spline.Curve.Length; i++)
                {
                    var mirrors = Symmetry.WorldPixels(spline.Symmetry, places, spline.Curve[i].X + ground.Left, spline.Curve[i].Y + ground.Top);
                    if (i == 0)
                    {
                        for (int m = 1; m < mirrors.Length; m++)
                        {
                            var mp = new SKPath();
                            mp.MoveTo((float)((mirrors[m].X - window.X) * window.Zoom), (float)((mirrors[m].Y - window.Y) * window.Zoom));
                            mirrorPaths.Add(mp);
                        }
                    }
                    else
                    {
                        for (int m = 1; m < Math.Min(mirrorPaths.Count + 1, mirrors.Length); m++)
                            mirrorPaths[m - 1].LineTo((float)((mirrors[m].X - window.X) * window.Zoom), (float)((mirrors[m].Y - window.Y) * window.Zoom));
                    }
                }
                using var mirrorDash = SKPathEffect.CreateDash([5f * window.Line, 4f * window.Line], 0);
                using var mirrorPaint = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = Math.Max(1f, window.Line * 0.9f),
                    Color = new SKColor(80, 225, 255, 145),
                    PathEffect = mirrorDash,
                    IsAntialias = true,
                };
                foreach (var mp in mirrorPaths)
                {
                    canvas.DrawPath(mp, mirrorPaint);
                    mp.Dispose();
                }
            }
        }
        else if (spline.Nodes.IsDefaultOrEmpty && spline.HoverPoint is var (hx, hy))
        {
            // Before the first point is clicked, show crisp brush outline rings around the live material oval
            var mid = On(hx, hy);
            float wide = (float)(spline.Width / 2 * window.Zoom);
            using var oval = new SKPath();
            oval.AddOval(new(mid.X - wide, mid.Y - wide / 2, mid.X + wide, mid.Y + wide / 2));
            Outline.Draw(canvas, oval, window.Line, SKColors.White);
            if (spline.OuterWidth > spline.Width)
            {
                float outWide = (float)(spline.OuterWidth / 2 * window.Zoom);
                using var outOval = new SKPath();
                outOval.AddOval(new(mid.X - outWide, mid.Y - outWide / 2, mid.X + outWide, mid.Y + outWide / 2));
                Outline.Draw(canvas, outOval, window.Line * 0.9f, new SKColor(255, 198, 88, 220));
            }
        }

        // Optional roadside / riverbank prop placement preview dots
        if (!spline.BankProps.IsDefaultOrEmpty)
        {
            using var propPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            float r = Math.Clamp((float)(window.Zoom * 4.2), 2.5f, 5f);
            foreach (var (bx, by) in spline.BankProps)
            {
                var pt = On(bx, by);
                propPaint.Color = new SKColor(0, 0, 0, 175);
                canvas.DrawCircle(pt, r + 1.2f, propPaint);
                propPaint.Color = new SKColor(74, 222, 128, 235);
                canvas.DrawCircle(pt, r, propPaint);
            }
        }

        // Control node handles
        if (!spline.Nodes.IsDefaultOrEmpty)
        {
            using var nodePaint = new SKPaint { IsAntialias = true };
            for (int i = 0; i < spline.Nodes.Length; i++)
            {
                var pt = On(spline.Nodes[i].X, spline.Nodes[i].Y);
                bool active = i == spline.ActiveNode;
                bool last = i == spline.Nodes.Length - 1 && spline.Nodes.Length >= 2;
                float r = (active ? 6.5f : 5.0f) * Math.Max(1f, window.Line * 0.85f);

                nodePaint.Style = SKPaintStyle.Fill;
                nodePaint.Color = new SKColor(12, 14, 18, 235);
                canvas.DrawCircle(pt, r + 1.8f, nodePaint);

                nodePaint.Color = active ? new SKColor(255, 198, 88)
                    : last ? new SKColor(74, 222, 128)
                    : SKColors.White;
                canvas.DrawCircle(pt, r, nodePaint);

                nodePaint.Color = new SKColor(18, 22, 28);
                canvas.DrawCircle(pt, r * 0.42f, nodePaint);
            }
        }
    }

    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose()
    {
        laid.Wait();
        tiles.Dispose();
    }
}
