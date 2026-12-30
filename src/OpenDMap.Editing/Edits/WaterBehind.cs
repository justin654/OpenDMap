using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// The water of the newer clients: the ground has holes over a background of one moving picture, often with a see-through one between.
/// </summary>
public sealed class WaterBehind
{
    private readonly PieceGround ground;
    private readonly ushort piece;
    private readonly PixelRect place;
    private readonly int size;

    /// <summary>A still picture in the colour that is seen there.</summary>
    public PaintSource Look { get; }

    private WaterBehind(PieceGround ground, ushort piece, PixelRect place, int size, PaintSource look) =>
        (this.ground, this.piece, this.place, this.size, Look) = (ground, piece, place, size, look);

    /// <summary>It is seen at this pixel of the map if the ground has a hole there.</summary>
    public bool IsAt(double x, double y) => x >= place.Left && y >= place.Top && x < place.Right && y < place.Bottom
        && ground.Pieces[((int)y - place.Top) / size * ground.Columns + ((int)x - place.Left) / size] == piece;

    /// <summary>Null if the map has none.</summary>
    /// <param name="pieceSize">Of the backgrounds.</param>
    public static WaterBehind? Of(MapState s, GroundPixels pixels, int pieceSize)
    {
        var files = pixels.Files;
        // only what goes along with the ground
        var backs = WaterSky.Behind(s).Where(b => (b.Layer.MoveRateX, b.Layer.MoveRateY) == (100, 100))
            .Select(b => WaterSky.Read(files, b.File)).OfType<PieceGround>().ToList();
        for (int i = 0; i < backs.Count; i++)
            if (MovingPiece(backs[i], files) is { } piece)
            {
                var ground = backs[i];
                var over = backs.Take(i).Reverse().Where(b => (b.Columns, b.Rows) == (ground.Columns, ground.Rows));
                return new(ground, piece, s.Places.GroundPlace(ground.Columns, ground.Rows, pieceSize), pieceSize,
                    LookOf(ground, piece, over, files, pixels.Pictures));
            }
        return null;
    }

    /// <summary>The only one with several frames. Lava and ice have many of them, each another part of the picture.</summary>
    private static ushort? MovingPiece(PieceGround ground, GameFiles files) =>
        ground.Pieces.CountBy(p => p).Where(p => p.Key != PieceGround.Empty && files.Frames(ground.Ani.Value, $"Puzzle{p.Key}")?.Length > 1)
            .Take(2).ToList() is [{ Key: var only, Value: >= MapWater.LeastUses }] ? only : null;

    /// <param name="over">The backgrounds in front of it, the nearest to it first.</param>
    private static PaintSource LookOf(PieceGround ground, ushort piece, IEnumerable<PieceGround> over, GameFiles files, PixelCache pictures)
    {
        string look = files.Frames(ground.Ani.Value, $"Puzzle{piece}")![0];
        uint colour = pictures.MeanOf(look) ?? WaterEdits.Flat.Tint;
        foreach (var other in over)
        {
            var most = Enumerable.Range(0, ground.Pieces.Length).Where(i => ground.Pieces[i] == piece).CountBy(i => other.Pieces[i])
                .MaxBy(p => p.Value).Key;
            if (files.Frames(other.Ani.Value, $"Puzzle{most}") is not [var first, ..] || pictures.MeanOf(first) is not { } mean)
                continue;
            look = first;
            colour = Over(mean, colour);
        }
        return new(PaintKind.Water, [GameText.PathKey(look)], Tint: 0xFF000000 | colour);
    }

    private static uint Over(uint upper, uint lower)
    {
        uint alpha = upper >> 24, mixed = 0;
        for (int shift = 0; shift < 24; shift += 8)
            mixed |= ((upper >> shift & 255) * alpha + (lower >> shift & 255) * (255 - alpha)) / 255 << shift;
        return mixed;
    }
}
