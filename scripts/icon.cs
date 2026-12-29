#:package SkiaSharp@3.119.4
// Draws the program's icon, a tile of ground with a road on it:  dotnet run scripts/icon.cs src/OpenDMap.App/Assets/icon.ico
using SkiaSharp;

const float half = 0.48f, high = 0.27f, top = 0.11f, thick = 0.24f; // parts of the icon's side
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
byte[][] pictures = [.. sizes.Select(Draw)];

using var icon = new BinaryWriter(File.Create(args[0]));
icon.Write([0, 0, 1, 0, (byte)sizes.Length, 0]);
int at = 6 + 16 * sizes.Length;
foreach (var (size, picture) in sizes.Zip(pictures))
{
    icon.Write([(byte)size, (byte)size, 0, 0, 1, 0, 32, 0]); // 256 is written as 0
    icon.Write(picture.Length);
    icon.Write(at);
    at += picture.Length;
}
foreach (byte[] picture in pictures)
    icon.Write(picture);

static byte[] Draw(int size)
{
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    var canvas = surface.Canvas;
    canvas.Scale(size);
    var (left, right, front, back) = (new SKPoint(0.5f - half, top + high), new SKPoint(0.5f + half, top + high),
        new SKPoint(0.5f, top + 2 * high), new SKPoint(0.5f, top));
    var down = new SKPoint(0, thick);
    Fill(0xFF6B4A2E, left, back, right, right + down, front + down, left + down);
    Fill(0xFF4E3521, front, right, right + down, front + down);
    Fill(0xFF6FA548, back, right, front, left);

    // from here on 0 to 1 along both sides of the tile
    canvas.Concat(new SKMatrix(half, -half, 0.5f, high, high, top, 0, 0, 1));
    canvas.ClipRect(new SKRect(0, 0, 1, 1), antialias: true);
    using var road = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.34f, Color = 0xFFE3B466 };
    using var way = new SKPath();
    way.MoveTo(-0.1f, 0.68f);
    way.CubicTo(0.45f, 0.75f, 0.5f, 0.25f, 1.1f, 0.32f);
    canvas.DrawPath(way, road);

    using var image = surface.Snapshot();
    using var png = image.Encode(SKEncodedImageFormat.Png, 100);
    return png.ToArray();

    void Fill(uint colour, params SKPoint[] corners)
    {
        using var side = new SKPath();
        side.AddPoly(corners);
        using var paint = new SKPaint { IsAntialias = true, Color = colour };
        canvas.DrawPath(side, paint);
    }
}
