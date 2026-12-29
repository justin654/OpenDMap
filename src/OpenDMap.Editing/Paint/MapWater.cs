using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Water that a ground of the client has already: pieces that are see-through all over.</summary>
/// <param name="Look">The picture that most of it has.</param>
/// <param name="Pieces">Their numbers in the ground.</param>
public sealed record MapWater(PaintSource Look, ImmutableHashSet<ushort> Pieces)
{
    /// <summary>
    /// Lakes and rivers take many equal pieces. Right for all grounds of the three clients: it finds only pictures of water.
    /// </summary>
    internal const int LeastUses = 8, MostKinds = 40;

    internal static bool IsClear(byte alpha) => alpha is >= 64 and < 250;

    internal static bool IsWater(Picture picture)
    {
        for (int i = 3; i < picture.Pixels.Length; i += 4)
            if (!IsClear(picture.Pixels[i]))
                return false;
        return true;
    }

    internal static MapWater? Of(PaintBase ground, GameFiles files, PixelCache pictures)
    {
        if (ground.File is not PieceGround pieces)
            return null;
        var found = pieces.Pieces.CountBy(p => p).Where(p => p.Key != PieceGround.Empty && p.Value >= LeastUses)
            .OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(MostKinds)
            .Select(p => (Piece: p.Key,
                Path: files.Frames(pieces.Ani.Value, $"Puzzle{p.Key}") is [var only] ? files.FindPicture(only) : null))
            .Where(p => p.Path is not null && pictures.Get(p.Path) is { } picture && IsWater(picture)).ToList();
        return found.Count == 0 ? null
            : new(new(PaintKind.Water, [GameText.PathKey(found[0].Path!)]), [.. found.Select(p => p.Piece)]);
    }
}
