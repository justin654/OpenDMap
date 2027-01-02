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
            DrawEffects(canvas, window, scene.Effects, null, time);
        if (layers.HasFlag(MapLayers.Exits)
            && (layers.HasFlag(MapLayers.Effects) || time > 0 || frame.Preview.Ghosts.Any(g => g is Formats.Exit)))
            DrawExitEffects(canvas, window, time);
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
            {
                ground.DrawBackgrounds(canvas, window, scene, place, time, hidden ?? []);
                DrawParallaxSprites(canvas, window, place, time);
            }
            if (layers.HasFlag(MapLayers.Effects))
                DrawEffects(canvas, window, scene.Effects, place, time);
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
        var cachedLook = LookColor.Neutral;
        SKPaint? tintPaint = null;
        try
        {
            foreach (var sprite in sprites)
            {
                if (!window.Sees(sprite.Place) || hidden.Contains(sprite.Id) || window.Screen(sprite.Place) is not { Width: > 0, Height: > 0 } to)
                    continue;
                if (sprite.Look.IsNeutral)
                {
                    pictures.Draw(canvas, sprite.Frames[FrameAt(sprite, time)], to, window.Zoom);
                    continue;
                }
                if (tintPaint is null || cachedLook != sprite.Look)
                {
                    Images.DisposeLookPaint(tintPaint);
                    cachedLook = sprite.Look;
                    tintPaint = Images.MakeLookPaint(cachedLook);
                }
                pictures.Draw(canvas, sprite.Frames[FrameAt(sprite, time)], to, window.Zoom, tintPaint);
            }
        }
        finally
        {
            Images.DisposeLookPaint(tintPaint);
        }
    }

    private void DrawParallaxSprites(SKCanvas canvas, MapWindow window, BackgroundPlace place, long time)
    {
        if (scene.LayerSprites.IsEmpty)
            return;
        foreach (var ps in scene.LayerSprites)
            if (ps.Place == place)
                DrawSprites(canvas, window.Parallax(places, ps.RateX, ps.RateY), [ps.Sprite], time);
    }

    /// <summary>Conquer.exe CTerrainLayer::LoadDataMap (0x00c77a8c) spawns the "Exit" 3D portal whirlpool at every .DMap Exit cell.</summary>
    private void DrawExitEffects(SKCanvas canvas, MapWindow window, long time)
    {
        if (scene.ExitEffect is not var (model, localBounds))
            return;
        var hidden = frame.Preview.Hidden;
        foreach (var item in frame.Exits)
            if (!hidden.Contains(item.Id) && item.Thing is Formats.Exit exit)
                DrawSingleExitEffect(canvas, window, exit, model, localBounds, time, opacity: 1f);
        foreach (var ghost in frame.Preview.Ghosts)
            if (ghost is Formats.Exit ghostExit)
                DrawSingleExitEffect(canvas, window, ghostExit, model, localBounds, time, opacity: 0.85f);
    }

    private void DrawSingleExitEffect(SKCanvas canvas, MapWindow window, Formats.Exit exit, ResolvedEffect model, SKRectI localBounds,
        long time, float opacity)
    {
        var (wx, wy) = places.CellMiddle(exit.X, exit.Y);
        var bounds = new SKRectI(localBounds.Left + wx, localBounds.Top + wy, localBounds.Right + wx, localBounds.Bottom + wy);
        if (!window.Sees(bounds))
            return;
        var obj = new Formats.EffectObject { Name = new(64, "Exit"), X = wx, Y = wy };
        EffectPainter.Draw(canvas, window, pictures, new PlacedEffect(0, obj, model, bounds), time, opacity);
    }

    private void DrawEffects(SKCanvas canvas, MapWindow window, ImmutableArray<PlacedEffect> effects, BackgroundPlace? layerPlace, long time)
    {
        if (effects.IsEmpty)
            return;
        var hidden = frame.Preview.Hidden;
        foreach (var effect in effects)
        {
            if (effect.LayerPlace != layerPlace || hidden.Contains(effect.Id))
                continue;
            var view = window.Parallax(places, effect.RateX, effect.RateY);
            if (view.Sees(effect.Bounds))
                EffectPainter.Draw(canvas, view, pictures, effect, time);
        }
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
