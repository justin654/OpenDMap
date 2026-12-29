using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>What the drawing tests share: a tiny client, small edits, and pictures as plain pixels.</summary>
public abstract class LiveMap : IDisposable
{
    protected const MapLayers All = (MapLayers)4095;
    protected static readonly MapWindow Whole = new(0, -100, 1, 1280, 640);

    protected readonly TinyClient tiny = new(TinyKind.Json);
    protected readonly GameClient client;

    protected LiveMap() => client = tiny.Open();

    public void Dispose()
    {
        client.Dispose();
        tiny.Dispose();
    }

    protected static MapState State(int version = 1004, bool sorts = false) => MapState.From(TinyClient.Map(version), null, sorts);
    protected static Placed New(MapThing thing) => new(Placed.NewId(), thing);
    protected static MapState Objects(MapState s, params MapThing[] things) => s with { Objects = [.. things.Select(New)] };

    protected static MapState Move(MapState s, int id, int x, int y) => s with
    {
        Objects = [.. s.Objects.Select(p => p.Id != id ? p : p with
        {
            Thing = p.Thing switch { CoverObject c => c with { X = c.X + x, Y = c.Y + y },
                SceneObject c => c with { X = c.X + x, Y = c.Y + y }, var other => other },
        })],
    };

    protected static MapState SetCell(MapState s, int x, int y, MapCell cell)
    {
        var writer = s.Cells.Edit();
        writer[x, y] = cell;
        return s with { Cells = writer.Done() };
    }

    protected static MapFrame Still(MapScene scene, MapState? state = null) =>
        new(scene, (state ?? scene.State).Cells, (state ?? scene.State).Exits, (state ?? scene.State).Paint, [], ToolPreview.None, []);

    protected static SKColor[] Draw(MapPainter painter, MapFrame frame, MapLayers layers, MapWindow? window = null)
    {
        var seen = window ?? Whole;
        using var bitmap = new SKBitmap(new SKImageInfo(seen.Width, seen.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        painter.Draw(canvas, seen, frame, layers, 0);
        return bitmap.Pixels;
    }

    /// <summary>With a painter of its own, so nothing is left over from an earlier picture.</summary>
    protected SKColor[] Draw(MapFrame frame, MapLayers layers, MapWindow? window = null)
    {
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        return Draw(painter, frame, layers, window);
    }

    /// <summary>The colour at the middle of a cell.</summary>
    protected static SKColor At(SKColor[] picture, int x, int y, int up = 0) =>
        AtPixel(picture, 640 + (x - y) * 32, 16 + (x + y) * 16 - up);
    protected static SKColor AtPixel(SKColor[] picture, int x, int y) => picture[(y + 100) * 1280 + x];
}
