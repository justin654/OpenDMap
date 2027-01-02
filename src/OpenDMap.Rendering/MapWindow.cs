using OpenDMap.Editing;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>The map pixel at the top left, and how many screen pixels a map pixel takes.</summary>
/// <param name="Line">How many screen pixels wide the lines on the map are.</param>
public readonly record struct MapWindow(double X, double Y, double Zoom, int Width, int Height, int Line = 1)
{
    internal double Right => X + Width / Zoom;
    internal double Bottom => Y + Height / Zoom;
    public int ScreenX(double x) => (int)Math.Round((x - X) * Zoom);
    public int ScreenY(double y) => (int)Math.Round((y - Y) * Zoom);
    /// <summary>Edges are rounded one by one, so pictures that touch on the map touch on the screen.</summary>
    public SKRectI Screen(SKRectI r) => Screen(r.Left, r.Top, r.Right, r.Bottom);
    internal SKRectI Screen(double left, double top, double right, double bottom) =>
        new(ScreenX(left), ScreenY(top), ScreenX(right), ScreenY(bottom));
    public (double X, double Y) MapAt(double x, double y) => (X + x / Zoom, Y + y / Zoom);
    /// <summary>If the middle lies on a whole screen pixel the corner does too, also with an odd width.</summary>
    public static MapWindow Around(double x, double y, double zoom, int width, int height) =>
        new(x - width / 2 / zoom, y - height / 2 / zoom, zoom, width, height);
    public bool Sees(SKRectI r) => r.Right > X && r.Bottom > Y && r.Left < Right && r.Top < Bottom;

    /// <summary>World-pixel shift of a parallax SceneLayer at (rateX, rateY), where 100 follows the ground and 0 stays fixed.</summary>
    public (double ShiftX, double ShiftY) ParallaxShift(MapGeometry places, int rateX, int rateY)
    {
        if (rateX == 100 && rateY == 100)
            return (0, 0);
        double seenX = (X + Right - places.PixelWidth) / 2, seenY = (Y + Bottom - places.PixelHeight) / 2;
        return (seenX * (100 - rateX) / 100, seenY * (100 - rateY) / 100);
    }

    /// <summary>A window shifted so world coordinates on a parallax SceneLayer draw and cull at (rateX, rateY).</summary>
    public MapWindow Parallax(MapGeometry places, int rateX, int rateY)
    {
        var (sx, sy) = ParallaxShift(places, rateX, rateY);
        return sx == 0 && sy == 0 ? this : this with { X = X - sx, Y = Y - sy };
    }

    /// <summary>From cells to the screen; a cell's top corner is at its whole numbers.</summary>
    internal SKMatrix CellMatrix(MapGeometry places)
    {
        float right = (float)(MapGeometry.CellWidth / 2 * Zoom), down = (float)(MapGeometry.CellHeight / 2 * Zoom);
        return new(right, -right, (float)((places.PixelWidth / 2 - X) * Zoom), down, down, (float)(-Y * Zoom), 0, 0, 1);
    }

    /// <summary>Right and bottom are the first cells beyond.</summary>
    internal bool SeesCells(MapGeometry places, int left, int top, int right, int bottom)
    {
        const int wide = MapGeometry.CellWidth / 2, high = MapGeometry.CellHeight / 2;
        int middle = places.PixelWidth / 2;
        return Sees(new(middle + (left - bottom) * wide, (left + top) * high, middle + (right - top) * wide, (right + bottom) * high));
    }
}
