using System.Collections.Immutable;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public enum PaintKind { Texture, Picture, Ground, Empty, Water }

/// <summary>
/// Where the colour of a ground pixel comes from. The same source gives the same colour at the same place, always.
/// Texture: repeats on the ground's own grid from its top left; several <paramref name="Paths"/> are a family, one is taken
/// for each repeat. Picture: one path, stretched over the rectangle X, Y, Width, Height (ground pixels); nothing outside it.
/// Ground: one path of a .pul or .pux; pixel (x, y) shows that ground's pixel (x + X, y + Y), and Width is its piece size. The
/// path is always the real one; if it is that of <see cref="GroundPaint.Under"/>, it is this map's own original ground,
/// without paint. Empty for a hole, where the backgrounds show. Water: repeats like a texture, but the backgrounds show through it.
/// <paramref name="Tint"/>, as 0xAARRGGBB, is the mean colour and the alpha it has instead of those of its picture; 0 leaves them. Without
/// a path all of it has this one colour.
/// </summary>
public sealed record PaintSource(PaintKind Kind, ImmutableArray<string> Paths, int X = 0, int Y = 0, int Width = 0, int Height = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint Tint = 0)
{
    public static readonly PaintSource Hole = new(PaintKind.Empty, []);

    internal PixelRect Place => new(X, Y, X + Width, Y + Height);

    /// <summary>Textures stay on the ground's own grid.</summary>
    internal PaintSource Moved(int right, int down) => Kind switch
    {
        PaintKind.Picture => this with { X = X + right, Y = Y + down },
        PaintKind.Ground => this with { X = X - right, Y = Y - down },
        _ => this,
    };

    public bool Equals(PaintSource? other) => ReferenceEquals(this, other)
        || other is not null && (Kind, X, Y, Width, Height, Tint) == (other.Kind, other.X, other.Y, other.Width, other.Height, other.Tint)
        && Paths.Select(GameText.PathKey).SequenceEqual(other.Paths.Select(GameText.PathKey));

    public override int GetHashCode() =>
        Paths.Aggregate(HashCode.Combine(Kind, X, Y, Width, Height, Tint), (hash, path) => HashCode.Combine(hash, GameText.PathKey(path)));
}
