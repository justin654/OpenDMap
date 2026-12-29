using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OpenDMap.App;

internal static class Bitmaps
{
    /// <summary>A picture for Avalonia from pixels of four bytes: blue, green, red, alpha.</summary>
    public static Bitmap Of(byte[] pixels, int width, int height, AlphaFormat alpha)
    {
        var held = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new(PixelFormat.Bgra8888, alpha, held.AddrOfPinnedObject(), new(width, height), new(96, 96), width * 4);
        }
        finally
        {
            held.Free();
        }
    }
}
