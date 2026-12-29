using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The original ground of the open map, read once.</summary>
public sealed class PaintBase
{
    public GroundFile File { get; }
    public GroundStamp Stamp { get; }
    /// <summary>Where it lies on the map.</summary>
    public PixelRect Place { get; }

    /// <summary>A new map starts with a ground of nothing but holes.</summary>
    internal bool HasPieces => File is not PieceGround pieces || pieces.Pieces.AsSpan().ContainsAnyExcept(PieceGround.Empty);

    /// <summary>Only a damaged file says more, and drawing that could take a gigabyte.</summary>
    private const int MaxSide = 1 << 18;

    internal static bool IsPossible(int columns, int rows, int pieceSize) =>
        columns >= 1 && rows >= 1 && columns <= MaxSide / pieceSize && rows <= MaxSide / pieceSize;

    private PaintBase(GroundFile file, GroundStamp stamp, PixelRect place)
    {
        File = file;
        Stamp = stamp;
        Place = place;
    }

    /// <summary>
    /// Null if the ground is missing or damaged. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> if another
    /// program holds the file.
    /// </summary>
    /// <param name="pieceSize">128 or 256; not used for a blended ground.</param>
    public static PaintBase? Of(MapState state, GameFiles files, int pieceSize)
    {
        string path = state.Ground.Value;
        try
        {
            if (files.Read(path) is not { } data)
                return null;
            var file = GroundFile.Read(data, Path.GetFileName(path));
            bool blended = file is PaintedGround;
            int size = blended ? PaintedGround.BlockSize : pieceSize;
            if (!IsPossible(file.Columns, file.Rows, size))
                return null;
            return new(file, new(path, blended, file.Columns, file.Rows, size, OwnFiles.Hash(data)),
                state.Places.GroundPlace(file.Columns, file.Rows, size));
        }
        catch (GameFileException)
        {
            return null;
        }
    }

    /// <summary>The same with only some of its pieces, or as a blended ground without any texture.</summary>
    internal PaintBase Only(Predicate<ushort> piece) => new(File switch
    {
        PieceGround pieces => pieces.With(pieces.Ani.Value, [.. pieces.Pieces.Select(p => piece(p) ? p : PieceGround.Empty)]),
        PaintedGround blended => blended.With([], [.. blended.Blocks.Select(_ => Array.Empty<PaintedPart>())]),
        _ => File,
    }, Stamp, Place);

    /// <summary>The pixel of the ground below the middle of a cell; null where no ground lies.</summary>
    internal (int X, int Y)? Below(MapGeometry places, int cellX, int cellY)
    {
        var (x, y) = places.CellMiddle(cellX, cellY);
        (x, y) = (x - Place.Left, y - Place.Top);
        return x >= 0 && y >= 0 && x < Place.Width && y < Place.Height ? (x, y) : null;
    }
}
