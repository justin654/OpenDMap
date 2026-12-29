using System.Collections.Immutable;
using System.Numerics;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The files go into <see cref="MapProject.Files"/> before the state names the thing.</summary>
public sealed record MadeThing(OwnThing Thing, ImmutableDictionary<string, byte[]> Files);

/// <summary>
/// Makes files for the game out of the user's pictures. Slow, for a background thread. Throws <see cref="GameFileException"/> if a picture
/// shows nothing.
/// </summary>
public static partial class OwnPictures
{
    public const int MaxSide = 1024;
    public const int NameLength = 20;
    /// <summary>What a player can see beyond the rim of a map.</summary>
    private const int ViewWidth = 1920, ViewHeight = 1080;

    private static GameFileException Empty => new("This picture is empty");

    /// <summary>Cuts off the clear rim, and makes the rest smaller if it is larger than <see cref="MaxSide"/>.</summary>
    /// <param name="foot">In pixels of the frames. Null takes <see cref="FootOf"/>.</param>
    /// <param name="size">1: as large as the frames.</param>
    public static MadeThing Object(string name, IReadOnlyList<Picture> frames, int frameTime,
        (double X, double Y)? foot = null, double size = 1)
    {
        var box = PictureEdits.Seen(frames) ?? throw Empty;
        var (footX, footY) = foot ?? FootOf(box);
        size = PossibleSize(box, size);
        int width = Scaled(box.Right - box.Left), height = Scaled(box.Bottom - box.Top);
        var full = new PixelRect(0, 0, Side(width), Side(height));
        var files = ImmutableDictionary.CreateBuilder<string, byte[]>();
        var paths = frames.Distinct().ToDictionary(f => f, frame =>
        {
            var picture = PictureEdits.Cut(PictureEdits.Scale(PictureEdits.Cut(frame, box), width, height), full);
            PictureEdits.ColourClear(picture);
            return AddPicture(files, picture);
        });
        ImmutableArray<string> all = [.. frames.Select(f => paths[f])];
        string table = AddTable(files, [(name, all)]);
        int right = (int)Math.Round((footX - box.Left) * size), below = (int)Math.Round((footY - box.Top) * size);
        return new(new(OwnKind.Object, name, all, table, frameTime, right, below), files.ToImmutable());

        int Scaled(int side) => Math.Max(1, (int)Math.Round(side * size));
        static int Side(int length) => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, length)); // as nearly all of the game's own
    }

    public static (double X, double Y) FootOf(PixelRect seen) => ((seen.Left + seen.Right) / 2.0, seen.Bottom);

    /// <param name="seen">The part of its pictures that isn't clear.</param>
    public static double PossibleSize(PixelRect seen, double wanted) =>
        Math.Min(wanted, (double)MaxSide / Math.Max(seen.Right - seen.Left, seen.Bottom - seen.Top));

    /// <param name="size">The longer side in pixels.</param>
    public static MadeThing Texture(string name, Picture picture, int size) =>
        OfOnePicture(OwnKind.Texture, name, Repeating(picture, size));

    public static MadeThing Picture(string name, Picture picture) =>
        OfOnePicture(OwnKind.Picture, name, PictureEdits.Seen([picture]) is null ? throw Empty : picture);

    private static MadeThing OfOnePicture(OwnKind kind, string name, Picture picture)
    {
        var files = ImmutableDictionary.CreateBuilder<string, byte[]>();
        return new(new(kind, name, [AddPicture(files, picture)]), files.ToImmutable());
    }

    /// <summary>
    /// The middle of the picture as an opaque texture. If its rims don't join, the last quarter of each direction fades into what lies
    /// before the first pixels.
    /// </summary>
    public static Picture Repeating(Picture picture, int size)
    {
        double shape = (double)picture.Width / picture.Height;
        int width = shape < Math.Sqrt(0.5) ? size / 2 : size, height = shape > Math.Sqrt(2) ? size / 2 : size;
        var plain = OnBlack(Middle(picture, width, height));
        var seams = new Seams(plain);
        return seams.Fits(seams) ? plain : Joined(OnBlack(Middle(picture, width + width / 4, height + height / 4)), width, height);
    }

    private static Picture Middle(Picture picture, int width, int height)
    {
        int wide = Math.Clamp((int)Math.Round((double)picture.Height * width / height), 1, picture.Width);
        int high = Math.Clamp((int)Math.Round((double)picture.Width * height / width), 1, picture.Height);
        int left = (picture.Width - wide) / 2, top = (picture.Height - high) / 2;
        return PictureEdits.Scale(PictureEdits.Cut(picture, new(left, top, left + wide, top + high)), width, height);
    }

    private static Picture OnBlack(Picture picture)
    {
        byte[] pixels = [.. picture.Pixels];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
                pixels[i + c] = (byte)((pixels[i + c] * pixels[i + 3] + 127) / 255);
            pixels[i + 3] = 255;
        }
        return new(picture.Width, picture.Height, pixels);
    }

    /// <summary>The given picture is a quarter larger, at the left and at the top.</summary>
    private static Picture Joined(Picture picture, int width, int height)
    {
        byte[] from = picture.Pixels, to = new byte[width * height * 4];
        int leftOf = width / 4, above = height / 4;
        for (int y = 0, at = 0; y < height; y++)
            for (int x = 0; x < width; x++, at += 4)
            {
                float across = Math.Max(0, (x + 1f - (width - leftOf)) / leftOf), down = Math.Max(0, (y + 1f - (height - above)) / above);
                int here = ((y + above) * picture.Width + x + leftOf) * 4;
                int left = across > 0 ? width * 4 : 0, up = down > 0 ? height * picture.Width * 4 : 0;
                for (int c = 0; c < 4; c++)
                {
                    float level = Mixed(from[here + c], from[here - left + c], across);
                    to[at + c] = (byte)(Mixed(level, Mixed(from[here - up + c], from[here - up - left + c], across), down) + 0.5f);
                }
            }
        return new(width, height, to);

        static float Mixed(float a, float b, float share) => a + (b - a) * share;
    }

    /// <param name="ground">The size of the map's ground in pixels.</param>
    /// <param name="repeat">Fills the view everywhere on the map. Else the picture is there once, in the middle.</param>
    /// <param name="across">As <paramref name="down"/> the movement by itself; see <see cref="PieceGround.RollX"/>.</param>
    public static MadeThing Background(string name, Picture picture, int pieceSize, (int Width, int Height) ground,
        bool repeat, int across, int down)
    {
        picture = InPieces(picture, pieceSize, repeat);
        int wide = picture.Width / pieceSize, high = picture.Height / pieceSize;
        byte[]?[] cut = new byte[]?[wide * high];
        Parallel.For(0, cut.Length, i =>
        {
            int left = i % wide * pieceSize, top = i / wide * pieceSize;
            var piece = PictureEdits.Cut(picture, new(left, top, left + pieceSize, top + pieceSize));
            cut[i] = PictureEdits.Seen([piece]) is null ? null : DdsWriter.Write(piece);
        });
        var files = ImmutableDictionary.CreateBuilder<string, byte[]>();
        var paths = new Dictionary<string, ushort>();
        ushort[] numbers = [.. cut.Select(piece => piece is null ? PieceGround.Empty : NumberOf(piece))];
        if (paths.Count == 0)
            throw Empty;
        string table = AddTable(files, paths.OrderBy(p => p.Value).Select(p => ($"Puzzle{p.Value}", (IReadOnlyList<string>)[p.Key])));

        int columns = wide * (repeat ? Times(ground.Width + ViewWidth, picture.Width) : 1);
        int rows = high * (repeat ? Times(ground.Height + ViewHeight, picture.Height) : 1);
        ushort[] pieces = [.. Enumerable.Range(0, columns * rows).Select(i => numbers[i / columns % high * wide + i % columns % wide])];
        string ani = OwnFiles.InMaps(table);
        byte[] file = PieceGround.Create(columns, rows, ani).With(ani, pieces).WithRoll(across, down).Write();
        files[OwnFiles.Ground(file)] = file;
        return new(new(OwnKind.Background, name, [OwnFiles.Ground(file)]), files.ToImmutable());

        ushort NumberOf(byte[] piece)
        {
            string path = OwnFiles.Picture(piece);
            files[path] = piece;
            paths.TryAdd(path, (ushort)paths.Count);
            return paths[path];
        }

        // odd, so that one of them is in the middle of the map
        static int Times(int length, int side) => (length + side - 1) / side | 1;
    }

    /// <summary>A picture that is repeated loses a little at its sides, any other is filled up clear.</summary>
    private static Picture InPieces(Picture picture, int pieceSize, bool repeat)
    {
        if (repeat)
            picture = PictureEdits.Scale(picture, Math.Max(pieceSize, picture.Width), Math.Max(pieceSize, picture.Height));
        int width = Whole(picture.Width), height = Whole(picture.Height);
        int left = (picture.Width - width) / 2, top = (picture.Height - height) / 2;
        return PictureEdits.Cut(picture, new(left, top, left + width, top + height));

        int Whole(int side) => repeat ? RepeatedSide(side, pieceSize) : (side + pieceSize - 1) / pieceSize * pieceSize;
    }

    /// <summary>After how many pixels a background made of a picture with this side repeats.</summary>
    public static int RepeatedSide(int side, int pieceSize) => Math.Max(1, side / pieceSize) * pieceSize;

    private static string AddPicture(ImmutableDictionary<string, byte[]>.Builder files, Picture picture)
    {
        byte[] data = DdsWriter.Write(picture);
        string path = OwnFiles.Picture(data);
        files[path] = data;
        return path;
    }

    private static string AddTable(ImmutableDictionary<string, byte[]>.Builder files, IEnumerable<(string, IReadOnlyList<string>)> rows)
    {
        byte[] data = AniTable.Write(rows, TableForm.Json);
        string path = OwnFiles.Table(data);
        files[path] = data;
        return path;
    }
}
