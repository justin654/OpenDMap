using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>A light line on a dark one, so that it is seen on any ground.</summary>
internal static class Outline
{
    /// <param name="smooth">Would only blur a line that runs straight along whole pixels.</param>
    public static void Draw(SKCanvas canvas, SKPath line, float width, SKColor colour, bool smooth = true)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = smooth };
        paint.StrokeWidth = width + 2;
        paint.Color = SKColors.Black.WithAlpha((byte)(colour.Alpha * 5 / 8));
        canvas.DrawPath(line, paint);
        paint.StrokeWidth = width;
        paint.Color = colour;
        canvas.DrawPath(line, paint);
    }
}
