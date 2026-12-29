using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

internal sealed class StretchedPictures(GameFiles files, PixelCache pictures)
{
    /// <summary>Of a picture with more pixels only the part that is needed is read.</summary>
    private const int Large = 1 << 20;

    /// <summary>The colours with their alpha; clear outside the picture.</summary>
    public void Draw(PaintSource source, Target to)
    {
        to.Pixels.Clear();
        var on = to.On(source.Place);
        if (on.Left >= on.Right || on.Top >= on.Bottom)
            return;
        string path = source.Paths[0];
        var size = files.SizeOf(path) ?? (0, 0);
        int halves = to.Halves == 0 || size.Width == 0 ? 0
            : HalvesFor(size.Width, size.Height, source.Width, source.Height, to.Halves);
        if (halves < 2 && IsLarge(path) && LargeFile(path) is { } data)
        {
            var part = PartFor(source, size, on, to);
            if (Part(data, part, path) is { } read)
                PictureMix.Scale(read, part, source.Place, size, to);
            else
                Whole(Decoded.Magenta.Picture!, to);
        }
        else
            Whole(pictures.Find(path, halves).Picture ?? Decoded.Magenta.Picture!, to);

        void Whole(Picture picture, Target to) =>
            PictureMix.Scale(picture, new(0, 0, picture.Width, picture.Height), source.Place, (picture.Width, picture.Height), to);
    }

    /// <summary>How often a picture may be halved and still has a pixel for each one of the tile.</summary>
    public static int HalvesFor(int width, int height, int wide, int high, int halves) =>
        Math.Max(0, (int)Math.Floor(Math.Log2(Math.Min((double)width / wide, (double)height / high)) + halves));

    public bool IsMissing(string path) =>
        IsLarge(path) && LargeFile(path) is { } data ? Part(data, new(0, 0, 1, 1), path) is null : pictures.Get(path) is null;

    /// <summary>The part of the picture for these pixels of the tile, with those that the first and the last one are mixed with.</summary>
    private static PixelRect PartFor(PaintSource source, (int Width, int Height) size, PixelRect on, Target to)
    {
        int left = to.Left + (on.Left << to.Halves) - source.X, right = to.Left + (on.Right << to.Halves) - source.X;
        int top = to.Top + (on.Top << to.Halves) - source.Y, bottom = to.Top + (on.Bottom << to.Halves) - source.Y;
        return new(Start(left, size.Width, source.Width), Start(top, size.Height, source.Height),
            End(right, size.Width, source.Width), End(bottom, size.Height, source.Height));

        static int Start(int at, int pixels, int over) => Math.Clamp((int)((double)at * pixels / over) - 1, 0, pixels - 1);
        static int End(int at, int pixels, int over) => Math.Clamp((int)((double)at * pixels / over) + 2, 1, pixels);
    }

    private bool IsLarge(string path) => files.SizeOf(path) is var (width, height) && (long)width * height > Large;

    /// <summary>Null if the file is damaged, wherever that is.</summary>
    private static Picture? Part(byte[] dds, PixelRect part, string name)
    {
        try
        {
            return PictureReader.ReadDds(dds, part.Left, part.Top, part.Width, part.Height, name);
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    private byte[]? LargeFile(string path)
    {
        try
        {
            return files.FindPicture(path) is { } found && files.Read(found) is { } data && PictureReader.IsDds(data) ? data : null;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }
}
