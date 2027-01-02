using OpenDMap.Client;

namespace OpenDMap.Editing;

/// <summary>What the paint covers, piece by piece. The pieces of a blended ground are its blocks.</summary>
internal static class PaintPlaces
{
    /// <summary>In place of a source's number. The sources of the water count down from the last one.</summary>
    public const int Mixed = -1, Bare = -2, Water = -3;

    /// <summary>What is seen, from the covers of the ground and of the water that lies over it.</summary>
    public static int Seen(int land, int water) => water switch { Bare => land, Mixed => Mixed, _ => Water - water };

    public static PaintSource SourceOf(GroundPaint paint, int cover) => 
        cover <= Water ? paint.Water!.Sources[Water - cover] : paint.Sources[cover];

    /// <param name="weights">Room for a plane. If a single part doesn't cover all of the tile, its weights are in there then.</param>
    public static void Covers(PaintTile? tile, Span<int> covers, Span<byte> weights)
    {
        if (tile?.Parts is [var only] && ReferenceEquals(only.Weight, PaintPlane.Full))
        {
            covers.Fill(only.Source);
            return;
        }
        int inTile = (int)Math.Sqrt(covers.Length), size = PaintPlane.Size / inTile;
        covers.Fill(Bare);
        foreach (var part in tile?.Parts ?? [])
        {
            part.Weight.Read(weights);
            for (int i = 0; i < covers.Length; i++)
            {
                bool any = false, all = true;
                for (int line = 0; line < size; line++)
                {
                    var strengths = weights.Slice((i / inTile * size + line) * PaintPlane.Size + i % inTile * size, size);
                    any |= strengths.ContainsAnyExcept((byte)0);
                    all &= !strengths.ContainsAnyExcept((byte)255);
                }
                if (any)
                    covers[i] = all ? part.Source : Mixed;
            }
        }
    }

    /// <summary>Which part of which picture a texture shows at a place, or null if that can't be told.</summary>
    /// <param name="files">Without them, or without the picture, it counts as being as large as a piece.</param>
    public static (string Path, int X, int Y)? Repeat(PaintSource texture, int x, int y, int size, GameFiles? files)
    {
        if (texture.Paths.IsEmpty) // one colour
            return ("", 0, 0);
        var (width, height) = texture.Stochastic
            ? (StochasticTile.Size, StochasticTile.Size)
            : files?.SizeOf(texture.Paths[0]) ?? (size, size);
        if (!texture.Stochastic && texture.Paths.Length > 1 && (width % size != 0 || height % size != 0)) // several of the family lie on one piece
            return null;
        string path = texture.Stochastic || texture.Paths.Length == 1
            ? texture.Paths[0]
            : texture.Paths[(int)(GroundPixels.Hash(x * size / width, y * size / height) % texture.Paths.Length)];
        return (path, x * size % width, y * size % height);
    }

    public static bool IsSolid(PaintSource source, int x, int y, int size) =>
        source.Kind == PaintKind.Texture || source.Kind == PaintKind.Picture
        && x * size >= source.X && y * size >= source.Y && (x + 1) * size <= source.X + source.Width
        && (y + 1) * size <= source.Y + source.Height;
}
