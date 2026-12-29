using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

public sealed partial class Thumbnails
{
    private Thumbnail? Make(LibraryItem item, int size) => item.Kind switch
    {
        LibraryKind.Picture when item.Example is CoverObject picture => Draw(picture with { X = 0, Y = 0 }, size),
        LibraryKind.Scene when item.Example is SceneObject scene => Draw(scene with { X = 0, Y = 0 }, size),
        LibraryKind.Exit => Sign(MapPainter.ExitColour),
        LibraryKind.Effect => Sign(MapPainter.EffectColour),
        LibraryKind.Sound => Sign(MapPainter.SoundColour),
        _ => null,
    };

    private Thumbnail MakePicture(string path, int size)
    {
        var picture = Images.Read(files, path);
        double zoom = Math.Min(1, (double)size / Math.Max(picture.Width, picture.Height));
        var small = PictureReader.Halved(picture, PictureStore.LevelFor(zoom));
        using var image = Images.ToImage(small.Width, small.Height, small.Pixels);
        var place = SKRectI.Create(Math.Max(1, (int)Math.Round(picture.Width * zoom)), Math.Max(1, (int)Math.Round(picture.Height * zoom)));
        return Drawn(place.Width, place.Height, canvas => Images.Draw(canvas, image, place));
    }

    private Thumbnail? MakeGround(string path, int pieceSize)
    {
        var scene = LayOut(new(260, path), pieceSize);
        if (scene.GroundPlace is not { Width: > 0, Height: > 0 } all || scene.GroundPictures.All(p => p is null))
            return null;
        double zoom = Math.Min(1, (double)Size / Math.Max(all.Width, all.Height));
        int width = Math.Max(1, (int)Math.Round(all.Width * zoom)), height = Math.Max(1, (int)Math.Round(all.Height * zoom));
        using var pictures = new PictureStore(files) { Wait = true, Budget = 16L << 20 };
        using var painter = new GroundPainter(pictures);
        return Drawn(width, height,
            canvas => painter.Draw(canvas, new(all.Left, all.Top, zoom, width, height), scene, null, MapLayers.Pictures));
    }

    private MapScene LayOut(FixedText ground, int pieceSize, params MapObject[] things)
    {
        var map = new DMapFile(DMapFile.NewHead(1006), ground, 1, 1, [default(MapCell)], [], [], [.. things], []);
        return MapScene.Build(MapState.From(map), files, pieceSize);
    }

    /// <summary>Lays the thing out on a map, so that the parts of a scene lie as they do on real ones.</summary>
    private Thumbnail? Draw(MapObject thing, int size)
    {
        var scene = LayOut(new(260), 256, thing);
        Sprite[] sprites = [.. scene.Lying, .. scene.Standing];
        if (sprites.Length == 0)
            return null;
        using var pictures = new PictureStore(files) { Wait = true };
        var (left, top, width, height) = Around(s => s.Place);
        double zoom = Math.Min(1, size / Math.Max(width, height));
        // without the clear edges, which are most of many pictures
        foreach (var sprite in sprites)
            pictures.Get(sprite.Frames[0], PictureStore.LevelFor(zoom));
        (left, top, width, height) = Around(s => pictures.Visible(s.Frames[0], s.Place));
        zoom = Math.Min(1, size / Math.Max(width, height));
        bool any = false;
        var drawn = Drawn(Side(width), Side(height), canvas =>
        {
            foreach (var sprite in sprites)
                if (pictures.Get(sprite.Frames[0], PictureStore.LevelFor(zoom)) is { } image)
                {
                    canvas.DrawImage(image, SKRect.Create(image.Width, image.Height),
                        SKRect.Create((float)((sprite.Place.Left - left) * zoom), (float)((sprite.Place.Top - top) * zoom),
                        (float)(sprite.Place.Width * zoom), (float)(sprite.Place.Height * zoom)),
                            new SKSamplingOptions(SKFilterMode.Linear));
                    any = true;
                }
        });
        return any ? drawn : null; // the pictures may be there but broken

        // as double: damaged scenes have parts anywhere
        (double Left, double Top, double Width, double Height) Around(Func<Sprite, SKRectI> place)
        {
            var places = sprites.Select(place).ToList();
            double x = places.Min(p => p.Left), y = places.Min(p => p.Top);
            return (x, y, places.Max(p => p.Right) - x, places.Max(p => p.Bottom) - y);
        }

        int Side(double length) => Math.Clamp((int)Math.Round(length * zoom), 1, size);
    }

    private static Thumbnail Sign(SKColor colour) => Drawn(32, 32, canvas =>
    {
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        canvas.DrawCircle(16, 16, 12, paint);
        paint.Color = colour;
        canvas.DrawCircle(16, 16, 9, paint);
    });

    private static Thumbnail Drawn(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        draw(canvas);
        return new(width, height, bitmap.Bytes);
    }
}
