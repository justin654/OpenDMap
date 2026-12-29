using System.Runtime.InteropServices;

namespace OpenDMap.Editing;

internal static class WaterPixels
{
    public static void Draw(PixelCache pictures, PaintSource water, Target to)
    {
        if (water.Paths.IsEmpty)
        {
            MemoryMarshal.Cast<byte, uint>(to.Pixels).Fill(water.Tint);
            return;
        }
        RepeatedTextures.Draw(pictures, water.Paths, to);
        if (water.Tint == 0 || pictures.Get(water.Paths[0]) is not { } picture)
            return;
        // the picture's light and dark places stay as far from the mean as they were
        uint mean = PictureMix.MeanOf(picture);
        int blue = At(water.Tint, 0) - At(mean, 0), green = At(water.Tint, 8) - At(mean, 8), red = At(water.Tint, 16) - At(mean, 16);
        byte alpha = (byte)At(water.Tint, 24);
        for (int i = 0; i < to.Pixels.Length; i += 4)
        {
            var pixel = to.Pixels.Slice(i, 4);
            pixel[0] = (byte)Math.Clamp(pixel[0] + blue, 0, 255);
            pixel[1] = (byte)Math.Clamp(pixel[1] + green, 0, 255);
            pixel[2] = (byte)Math.Clamp(pixel[2] + red, 0, 255);
            pixel[3] = alpha;
        }

        static int At(uint colour, int shift) => (int)(colour >> shift & 255);
    }
}
