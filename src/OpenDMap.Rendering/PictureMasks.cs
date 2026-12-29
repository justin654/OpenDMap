using System.Collections;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Rendering;

/// <summary>Which pixels of the client's pictures can be clicked. For the UI thread.</summary>
internal sealed class PictureMasks(GameFiles files)
{
    private const int LeastAlpha = 32;
    private const long Budget = 32L << 20;

    /// <param name="pixels">Row by row. Null for all, since the picture can't be read.</param>
    private sealed class Mask(BitArray? pixels, int width, int height)
    {
        public long LastUse;
        public long Bytes => 64 + (pixels?.Length ?? 0) / 8;
        public bool Has(int x, int y) => pixels is null || x < width && y < height && pixels[y * width + x];
    }

    private readonly Dictionary<string, Mask> masks = [];
    private long bytes, uses;

    public bool Has(string path, int x, int y)
    {
        string key = GameText.PathKey(path);
        if (!masks.TryGetValue(key, out var mask))
        {
            (mask, bool inUse) = Read(path);
            if (!inUse)
                Keep(key, mask);
        }
        mask.LastUse = ++uses;
        return mask.Has(x, y);
    }

    private (Mask Mask, bool InUse) Read(string path)
    {
        try
        {
            var picture = Images.Read(files, path);
            var pixels = new BitArray(picture.Width * picture.Height);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = picture.Pixels[i * 4 + 3] >= LeastAlpha;
            return (new(pixels, picture.Width, picture.Height), false);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return (new(null, 0, 0), e is not GameFileException);
        }
    }

    private void Keep(string key, Mask mask)
    {
        masks[key] = mask;
        bytes += mask.Bytes;
        if (bytes <= Budget)
            return;
        foreach (var (old, dropped) in masks.Where(m => m.Value != mask).OrderBy(m => m.Value.LastUse).ToArray())
        {
            if (bytes <= Budget * 3 / 4)
                return;
            masks.Remove(old);
            bytes -= dropped.Bytes;
        }
    }
}
