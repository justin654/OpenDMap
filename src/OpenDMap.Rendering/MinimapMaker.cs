using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>Renders a Conquer Online in-game radar / Tab minimap .dds texture covering the map's drawable ground extent.</summary>
public static class MinimapMaker
{
    public static byte[] MakeDds(MapScene scene, GroundPaint? paint, GameFiles files, int maxSide = 512)
    {
        var all = scene.GroundPlace is { Width: > 0, Height: > 0 } gp ? gp
            : new SKRectI(0, 0, scene.State.Places.PixelWidth, scene.State.Places.PixelHeight);

        int targetMax = Math.Clamp(maxSide, 128, 1024);
        double scale = Math.Min(1.0, (double)targetMax / Math.Max(1, Math.Max(all.Width, all.Height)));
        // Round dimensions to multiples of 4 (minimum 64) for clean DXT1 4x4 blocks
        int width = Math.Max(64, ((int)Math.Round(all.Width * scale) + 3) / 4 * 4);
        int height = Math.Max(64, ((int)Math.Round(all.Height * scale) + 3) / 4 * 4);

        var win = MapWindow.Around(all.MidX, all.MidY, Math.Min((double)width / all.Width, (double)height / all.Height), width, height);
        var frame = new MapFrame(scene, scene.State.Cells, scene.State.Exits, paint, [], ToolPreview.None, []);

        using var store = new PictureStore(files) { Wait = true, Budget = 128L << 20 };
        using var painter = new MapPainter(store);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Black);
            painter.Draw(canvas, win, frame, MapLayers.Pictures, time: 0);
        }

        byte[] raw = bitmap.Bytes;
        // Force opaque alpha = 255 so DdsWriter emits compact DXT1 compatible with every Conquer client radar
        for (int i = 3; i < raw.Length; i += 4)
            raw[i] = 255;

        return DdsWriter.Write(new Picture(width, height, raw));
    }
}
