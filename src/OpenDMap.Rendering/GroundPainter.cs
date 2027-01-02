using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

internal sealed class GroundPainter(PictureStore pictures) : IDisposable
{
    /// <summary>From this level of <see cref="PictureStore"/> on the pieces are put together before they are drawn.</summary>
    internal const int FarAway = 2;

    /// <summary>Blended ground and painted tiles. All other pieces are drawn from their own pictures.</summary>
    public TileStore Tiles { get; } = new() { Wait = pictures.Wait, Budget = pictures.Budget / 2, Workers = pictures.TileWorkers };

    private readonly Mosaic mosaic = new();
    private readonly List<Mosaic> behind = [];
    /// <summary>One layer of a paint. It is kept because tiles are compared only when there is another one.</summary>
    private (GroundPaint? Of, bool Wet, GroundPaint? Part) last;

    /// <param name="layers">With only one of ground and water, only that part.</param>
    /// <param name="hand">The ground pixel under the mouse, if something is painted there.</param>
    public void Draw(SKCanvas canvas, MapWindow window, MapScene scene, GroundPaint? paint, MapLayers layers,
        (double X, double Y)? hand = null)
    {
        var place = scene.GroundPlace;
        var (pixels, ground) = (scene.Pixels, scene.Ground);
        if (pixels is null || paint?.Under.Fits(pixels.Base.Stamp) != true)
            paint = null;
        if (pixels is not null && !layers.HasFlag(MapLayers.Ground | MapLayers.Water))
        {
            bool wet = layers.HasFlag(MapLayers.Water);
            pixels = pixels.Part(wet);
            ground = pixels.Base.File;
            paint = PartOf(paint, wet);
        }
        if (pixels is not null)
            Tiles.Ask(pixels, paint, window, pixels.Base.Place, ground is PieceGround, hand);
        SKPaint? lookPaint = scene.GroundLook.IsNeutral ? null : Images.MakeLookPaint(scene.GroundLook);
        try
        {
            if (ground is PieceGround pieces)
                DrawPieces(canvas, window, pieces, scene.GroundPictures, scene.PieceSize, place.Left, place.Top, mosaic, pixels is null ? null
                    : (x, y) => IsShown(x * scene.PieceSize / PaintPlane.Size, y * scene.PieceSize / PaintPlane.Size), lookPaint);
            if (pixels is not null)
                Tiles.Draw(canvas, lookPaint);
        }
        finally
        {
            Images.DisposeLookPaint(lookPaint);
        }

        bool IsShown(int column, int row) =>
            paint?.HasTile(column, row) != true && !pixels.HasShore(column, row) || !Tiles.Covers(column, row);
    }

    private GroundPaint? PartOf(GroundPaint? paint, bool wet)
    {
        if (!ReferenceEquals(last.Of, paint) || last.Wet != wet)
            last = (paint, wet, !wet ? paint?.Water is null ? paint : paint with { Water = null }
                : paint?.Water is { } water ? GroundPaint.None(paint.Under) with { Water = water } : null);
        return last.Part;
    }

    public void DrawBackgrounds(SKCanvas canvas, MapWindow window, MapScene scene, BackgroundPlace place, long time,
        ImmutableHashSet<int> hidden)
    {
        while (behind.Count < scene.Backgrounds.Length)
            behind.Add(new());
        for (int i = 0; i < scene.Backgrounds.Length; i++)
            if (scene.Backgrounds[i].Place == place && !hidden.Contains(scene.Backgrounds[i].Id))
                DrawBackground(canvas, window, scene, scene.Backgrounds[i], time, behind[i]);
    }

    /// <summary>A background follows the view more slowly than the ground: at rate 30 it moves 30 pixels for every 100.</summary>
    private void DrawBackground(SKCanvas canvas, MapWindow window, MapScene scene, Background background, long time, Mosaic mosaic)
    {
        var (ground, places) = (background.Ground, scene.State.Places);
        int width = ground.Columns * scene.PieceSize, height = ground.Rows * scene.PieceSize;
        var (shiftX, shiftY) = window.ParallaxShift(places, background.RateX, background.RateY);
        double left = places.PixelWidth / 2 - width / 2 + shiftX;
        double top = places.PixelHeight / 2 - height / 2 + shiftY;
        left += (double)ground.RollX * background.RateX * time / 100_000;
        top += (double)ground.RollY * background.RateY * time / 100_000;
        SKPaint? lookPaint = background.Look.IsNeutral ? null : Images.MakeLookPaint(background.Look);
        try
        {
            DrawPieces(canvas, window, ground, background.Pictures, scene.PieceSize, left, top, mosaic, null, lookPaint);
        }
        finally
        {
            Images.DisposeLookPaint(lookPaint);
        }
    }

    /// <summary>With a roll the ground repeats in all directions.</summary>
    private void DrawPieces(SKCanvas canvas, MapWindow window, PieceGround ground, string?[] paths, int size, double left, double top,
        Mosaic mosaic, Func<int, int, bool>? shown, SKPaint? paint = null)
    {
        if (ground.Columns == 0 || ground.Rows == 0)
            return;
        int level = PictureStore.LevelFor(window.Zoom);
        var grid = new MosaicGrid(ground.Columns, ground.Rows, size, left, top, ground.RollX != 0 || ground.RollY != 0);
        // most pieces are there many times, but each picture is asked for once
        var (images, asked) = (new SKImage?[paths.Length], new bool[paths.Length]);
        if (level >= FarAway)
        {
            mosaic.Draw(canvas, window, grid, size >> level, ImageAt, paint);
            return;
        }
        var seen = grid.Seen(window);
        for (int y = seen.Top; y <= seen.Bottom; y++)
            for (int x = seen.Left; x <= seen.Right; x++)
                if (ImageAt(Wrap(x, ground.Columns), Wrap(y, ground.Rows)) is { } image)
                {
                    double atX = left + x * size, atY = top + y * size;
                    Images.Draw(canvas, image, window.Screen(atX, atY, atX + size, atY + size), paint);
                }

        SKImage? ImageAt(int x, int y)
        {
            ushort piece = ground.Pieces[y * ground.Columns + x];
            if (piece == PieceGround.Empty || paths[piece] is not { } path || shown?.Invoke(x, y) == false)
                return null;
            if (!asked[piece])
            {
                asked[piece] = true;
                images[piece] = pictures.Get(path, level);
            }
            return images[piece];
        }
    }

    private static int Wrap(int value, int size) => (value % size + size) % size;

    public void Dispose()
    {
        Tiles.Dispose();
        mosaic.Dispose();
        behind.ForEach(m => m.Dispose());
    }
}
