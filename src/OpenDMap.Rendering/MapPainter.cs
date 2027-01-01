using System.Collections.Immutable;
using OpenDMap.Editing;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>Use one for each map and thread that draws.</summary>
public sealed partial class MapPainter : IDisposable
{
    internal static readonly SKColor ExitColour = new(80, 200, 255), EffectColour = new(224, 150, 255), SoundColour = new(150, 255, 130),
        NpcColour = new(255, 210, 70), MonsterColour = new(255, 110, 140);
    private static readonly SKColor Selected = new(255, 160, 48), Missing = new(255, 90, 90);
    private readonly PictureStore pictures;
    private readonly GroundPainter ground;
    private readonly CellPainter cells = new();
    private readonly PaintPreview paint;

    /// <summary>What <see cref="Draw"/> works on now.</summary>
    private MapFrame frame = null!;
    private MapScene scene = null!;
    private MapGeometry places;

    public MapPainter(PictureStore pictures)
    {
        this.pictures = pictures;
        ground = new(pictures);
        paint = new(pictures.Wait);
        ground.Tiles.Loaded += () => Loaded?.Invoke();
        paint.Loaded += () => Loaded?.Invoke();
    }

    /// <summary>On a background thread, when there is more of the ground to draw; the pictures have an event of their own.</summary>
    public event Action? Loaded;
    public bool Busy => ground.Tiles.Busy;

    /// <summary>
    /// Gives true if it should be called again soon, since some squares of the overlays are old or missing. Never with a store that waits.
    /// </summary>
    /// <param name="hidden">Backgrounds that aren't drawn, by their Id.</param>
    public bool Draw(SKCanvas canvas, MapWindow window, MapFrame frame, MapLayers layers, long time, ImmutableHashSet<int>? hidden = null)
    {
        this.frame = frame;
        scene = frame.Scene;
        places = frame.Scene.State.Places;
        canvas.Clear(SKColors.Black);
        Backgrounds(BackgroundPlace.BelowGround);
        if ((layers & (MapLayers.Ground | MapLayers.Water)) != 0)
            ground.Draw(canvas, window, scene, frame.Paint, layers, frame.Preview.Brush is { } brush ? (brush.X, brush.Y) : null);
        if (frame.Preview.Stamp is { } stamp && scene.Pixels is { } pixels)
            paint.DrawStamp(canvas, window, places, stamp, pixels.Files);
        if ((layers & (MapLayers.Ground | MapLayers.Water)) != 0
            && frame.Preview.Spline is { } spline && scene.Pixels?.Base is { } splineGround)
            PaintPreview.DrawSplineMaterial(canvas, window, places, splineGround.Place, spline, pictures);
        Backgrounds(BackgroundPlace.OverGround);
        if (layers.HasFlag(MapLayers.Lying))
            DrawSprites(canvas, window, scene.Lying, time);
        Backgrounds(BackgroundPlace.OverLying);
        if (layers.HasFlag(MapLayers.Standing))
        {
            DrawSprites(canvas, window, scene.Standing, time);
            if (!frame.SpawnSprites.IsDefaultOrEmpty)
                DrawSprites(canvas, window, frame.SpawnSprites, time);
            if (!frame.Actors.IsDefaultOrEmpty)
                DrawActors(canvas, window, frame.Actors, time);
        }
        if (layers.HasFlag(MapLayers.Effects))
            DrawEffects(canvas, window, scene.Effects, time);
        Backgrounds(BackgroundPlace.InFront);
        DrawAmbientLight(canvas, window, frame.AmbientLight);
        bool more = cells.Draw(canvas, window, frame, layers, pictures.Wait ? int.MaxValue : 32);
        if (layers.HasFlag(MapLayers.Grid))
            DrawGrid(canvas, window);
        if (layers.HasFlag(MapLayers.Edge))
            DrawEdge(canvas, window);
        DrawJumpReach(canvas, window);
        DrawSymmetryAxes(canvas, window);
        DrawServerSpawns(canvas, window, layers);
        DrawGhosts(canvas, window, time);
        DrawSelection(canvas, window, layers);
        DrawMarkers(canvas, window, layers);
        DrawPreview(canvas, window);
        pictures.EndFrame();
        return more;

        void Backgrounds(BackgroundPlace place)
        {
            if (layers.HasFlag(MapLayers.Backgrounds))
                ground.DrawBackgrounds(canvas, window, scene, place, time, hidden ?? []);
        }
    }

    private static void DrawAmbientLight(SKCanvas canvas, MapWindow window, uint ambientLight)
    {
        uint rgb = ambientLight & 0xFFFFFFu;
        if (rgb == 0xFFFFFFu)
            return;
        using var paint = new SKPaint
        {
            Color = new SKColor((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF), 255),
            BlendMode = SKBlendMode.Modulate,
        };
        canvas.DrawRect(0, 0, window.Width, window.Height, paint);
    }

    private void DrawSprites(SKCanvas canvas, MapWindow window, ImmutableArray<Sprite> sprites, long time)
    {
        var hidden = frame.Preview.Hidden;
        uint cachedTint = 0xFFFFFFFFu;
        SKPaint? tintPaint = null;
        try
        {
            foreach (var sprite in sprites)
            {
                if (!window.Sees(sprite.Place) || hidden.Contains(sprite.Id) || window.Screen(sprite.Place) is not { Width: > 0, Height: > 0 } to)
                    continue;
                if (sprite.Tint == 0xFFFFFFFFu)
                {
                    pictures.Draw(canvas, sprite.Frames[FrameAt(sprite, time)], to, window.Zoom);
                    continue;
                }
                if (tintPaint is null || cachedTint != sprite.Tint)
                {
                    tintPaint?.ColorFilter?.Dispose();
                    tintPaint?.Dispose();
                    cachedTint = sprite.Tint;
                    tintPaint = MakeTintPaint(cachedTint);
                }
                pictures.Draw(canvas, sprite.Frames[FrameAt(sprite, time)], to, window.Zoom, tintPaint);
            }
        }
        finally
        {
            tintPaint?.ColorFilter?.Dispose();
            tintPaint?.Dispose();
        }
    }

    private static SKPaint MakeTintPaint(uint argb)
    {
        float a = ((argb >> 24) & 0xFF) / 255f;
        float r = ((argb >> 16) & 0xFF) / 255f;
        float g = ((argb >> 8) & 0xFF) / 255f;
        float b = (argb & 0xFF) / 255f;
        return new SKPaint
        {
            ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                r, 0, 0, 0, 0,
                0, g, 0, 0, 0,
                0, 0, b, 0, 0,
                0, 0, 0, a, 0,
            ]),
        };
    }

    private void DrawEffects(SKCanvas canvas, MapWindow window, ImmutableArray<PlacedEffect> effects, long time)
    {
        if (effects.IsEmpty)
            return;
        var hidden = frame.Preview.Hidden;
        foreach (var effect in effects)
            if (!hidden.Contains(effect.Id) && window.Sees(effect.Bounds))
                EffectPainter.Draw(canvas, window, pictures, effect, time);
    }

    private void DrawActors(SKCanvas canvas, MapWindow window, ImmutableArray<PlacedActor> actors, long time)
    {
        if (actors.IsDefaultOrEmpty)
            return;
        var hidden = frame.Preview.Hidden;
        foreach (var actor in actors)
            if (!hidden.Contains(actor.Id) && window.Sees(actor.Bounds))
                ActorPainter.Draw(canvas, window, pictures, actor, time);
    }

    private static int FrameAt(Sprite sprite, long time) =>
        sprite.Frames.Length > 1 && sprite.FrameInterval > 0 ? (int)(time / sprite.FrameInterval % sprite.Frames.Length) : 0;

    private void DrawGrid(SKCanvas canvas, MapWindow window)
    {
        int step = window.Zoom >= 0.35 ? 1 : window.Zoom >= 0.05 ? 10 : 100;
        using var lines = new SKPath();
        for (int x = 0; x <= places.Width; x += step)
        {
            lines.MoveTo(x, 0);
            lines.LineTo(x, places.Height);
        }
        for (int y = 0; y <= places.Height; y += step)
        {
            lines.MoveTo(0, y);
            lines.LineTo(places.Width, y);
        }
        lines.Transform(window.CellMatrix(places));
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, Color = new(255, 255, 255, 70), IsAntialias = true };
        canvas.DrawPath(lines, paint);
    }

    /// <summary>Always seen, so that a map without a ground isn't just black.</summary>
    private void DrawEdge(SKCanvas canvas, MapWindow window)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, Color = new(255, 255, 255, 150), IsAntialias = true };
        using var line = Around(window, new(0, 0, places.Width - 1, places.Height - 1));
        canvas.DrawPath(line, paint);
    }

    private SKPath Around(MapWindow window, CellRect cells)
    {
        var line = new SKPath();
        line.MoveTo(cells.Left, cells.Top);
        line.LineTo(cells.Right + 1, cells.Top);
        line.LineTo(cells.Right + 1, cells.Bottom + 1);
        line.LineTo(cells.Left, cells.Bottom + 1);
        line.Close();
        line.Transform(window.CellMatrix(places));
        return line;
    }

    public void Dispose()
    {
        ground.Dispose();
        cells.Dispose();
        paint.Dispose();
    }
}
