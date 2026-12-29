using System.Collections.Immutable;
using System.Text.RegularExpressions;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>
/// The pictures as they were read: the first file, or, if they are one animation, one picture of each. <paramref name="Small"/> has
/// the same frames with at most <see cref="SmallSide"/> pixels a side, to show and to try things on.
/// </summary>
internal sealed partial record ImportSource(bool Together, ImportedPicture Picture, ImmutableArray<Picture> Small)
{
    private const int SmallSide = 1024, MapSide = 1024;
    private const long MaxFile = 1L << 30;

    /// <summary>Pixels of a frame for each pixel of the small one.</summary>
    public double Ratio => (double)Picture.Frames[0].Width / Small[0].Width;

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();

    /// <summary>The files in the order of their numbers if that is all their names differ in, else as they are.</summary>
    public static (ImmutableArray<string> Files, bool Alike) InOrder(IReadOnlyList<string> files)
    {
        bool alike = files.Count > 1 && files.Select(f => Named(f, _ => "0")).Distinct().Count() == 1;
        return (alike ? [.. files.OrderBy(f => Named(f, n => n.PadLeft(260, '0')), StringComparer.Ordinal)] : [.. files], alike);

        static string Named(string file, Func<string, string> number) =>
            Numbers().Replace(Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), n => number(n.Value));
    }

    /// <summary>Slow, as the others here; for a background thread.</summary>
    public static ImportSource Read(ImmutableArray<string> files, bool together, IProgress<double> progress, CancellationToken stop)
    {
        var picture = together ? ReadAll(files, progress, stop) : ReadFile(files[0], files.Length > 1, stop);
        return new(together, picture, Each(picture.Frames, Smaller));
    }

    /// <param name="named">Put the name of the file into error messages.</param>
    public static ImportedPicture ReadFile(string file, bool named, CancellationToken stop)
    {
        try
        {
            if (new FileInfo(file).Length > MaxFile)
                throw PictureImport.TooLarge;
            return PictureImport.Read(File.ReadAllBytes(file), file, stop);
        }
        catch (GameFileException e) when (named)
        {
            throw new GameFileException($"{Path.GetFileName(file)}: {e.Message}");
        }
    }

    /// <summary>
    /// The first picture of each file, or of as many as an animation can have. Those of another size stand on the same line.
    /// </summary>
    private static ImportedPicture ReadAll(ImmutableArray<string> files, IProgress<double> progress, CancellationToken stop)
    {
        var (which, _) = PictureImport.EvenTimes([.. files.Select(_ => 100)]);
        var frames = new List<Picture>();
        int width = 0, height = 0;
        foreach (int i in which)
        {
            stop.ThrowIfCancellationRequested();
            var frame = ReadFile(files[i], true, stop).Frames[0];
            frames.Add(frame);
            (width, height) = (Math.Max(width, frame.Width), Math.Max(height, frame.Height));
            if ((long)width * height * frames.Count > PictureImport.MaxPixels)
                throw new GameFileException("These pictures are too large");
            progress.Report((double)frames.Count / which.Length);
        }
        return new([.. frames.Select(f =>
        {
            int left = (f.Width - width) / 2, top = f.Height - height;
            return PictureEdits.Cut(f, new(left, top, left + width, top + height));
        })], 100);
    }

    private static Picture Smaller(Picture picture)
    {
        double part = Math.Min(1, (double)SmallSide / Math.Max(picture.Width, picture.Height));
        return PictureEdits.Scale(picture, Side(picture.Width), Side(picture.Height));

        int Side(int length) => Math.Max(1, (int)Math.Round(length * part));
    }

    /// <summary>Changes each frame. A picture that is there several times is changed only once.</summary>
    public static ImmutableArray<Picture> Each(ImmutableArray<Picture> frames, Func<Picture, Picture> change)
    {
        var made = frames.Distinct().ToDictionary(f => f, change);
        return [.. frames.Select(f => made[f])];
    }

    /// <summary>
    /// The map around a cell twice, with the zoom of each: first with room for a picture of this size, then in full size.
    /// </summary>
    public static (Picture Picture, double Zoom)[] DrawMap(GameFiles files, MapFrame frame, (int X, int Y) cell, int side,
        CancellationToken stop)
    {
        using var pictures = new PictureStore(files) { Wait = true, Budget = 64L << 20 };
        using var painter = new MapPainter(pictures);
        var (x, y) = frame.Scene.State.Places.CellMiddle(cell.X, cell.Y);
        return [Draw(MapSide / Math.Clamp(3.0 * side, 3 * OwnPictures.MaxSide, 8 * MapSide)), Draw(1)];

        (Picture, double) Draw(double zoom)
        {
            stop.ThrowIfCancellationRequested();
            using var bitmap = new SKBitmap(new SKImageInfo(MapSide, MapSide, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bitmap);
            painter.Draw(canvas, MapWindow.Around(x, y, zoom, MapSide, MapSide), frame, MapLayers.Pictures, 0);
            return (new(MapSide, MapSide, bitmap.Bytes), zoom);
        }
    }
}
