using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>What the values of cells look like on the map.</summary>
public static class CellColours
{
    /// <summary>In degrees. Types beside each other get hues far apart.</summary>
    internal static int HueOf(int type) => (int)((uint)type * 47L % 360);

    /// <summary>As 0xAARRGGBB; type 0 is clear.</summary>
    public static uint OfType(int type) => type == 0 ? 0 : (uint)SKColor.FromHsv(HueOf(type), 80, 100);
}
