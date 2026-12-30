using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Water that a ground of the client has already: pieces that are see-through all over, and the shores beside them.</summary>
/// <param name="Look">The picture that most of it has.</param>
/// <param name="Pieces">Their numbers in the ground.</param>
/// <param name="Shores">The numbers of pieces that hold both water and land.</param>
/// <param name="Clearness">255 minus the mean alpha of the look.</param>
public sealed record MapWater(PaintSource Look, ImmutableHashSet<ushort> Pieces, ImmutableHashSet<ushort> Shores, int Clearness)
{
    /// <summary>
    /// Lakes and rivers take many equal pieces. Right for all grounds of the three clients: it finds only pictures of water.
    /// </summary>
    internal const int LeastUses = 8, MostKinds = 40;

    internal static bool IsClear(byte alpha) => alpha is >= 64 and < 250;

    /// <summary>How much of a shore's pixel is water. Half as clear as the water is enough for all of it.</summary>
    internal byte ShareAt(byte alpha) => IsClear(alpha) ? (byte)Math.Min(255, 2 * 255 * (255 - alpha) / Clearness) : (byte)0;

    internal static bool IsWater(Picture picture)
    {
        for (int i = 3; i < picture.Pixels.Length; i += 4)
            if (!IsClear(picture.Pixels[i]))
                return false;
        return true;
    }

    private static bool HasClear(Picture picture)
    {
        for (int i = 3; i < picture.Pixels.Length; i += 4)
            if (IsClear(picture.Pixels[i]))
                return true;
        return false;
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
        if (found.Count == 0)
            return null;
        var water = found.Select(p => p.Piece).ToImmutableHashSet();
        var shores = ShoresOf(pieces, water, files, pictures);
        return new(new(PaintKind.Water, [GameText.PathKey(found[0].Path!)]), water, shores,
            255 - (int)(pictures.MeanOf(found[0].Path!)!.Value >> 24));
    }

    /// <summary>Pieces with something clear that touch the water, or another shore.</summary>
    private static ImmutableHashSet<ushort> ShoresOf(PieceGround ground, ImmutableHashSet<ushort> water, GameFiles files,
        PixelCache pictures)
    {
        var known = new Dictionary<ushort, bool>();
        bool[] seen = [.. ground.Pieces.Select(water.Contains)];
        int[] at = [.. Enumerable.Range(0, seen.Length).Where(i => seen[i])];
        while (at.Length > 0)
        {
            int[] beside = [.. at.SelectMany(i => Beside(ground, i)).Distinct()
                .Where(i => !seen[i] && ground.Pieces[i] != PieceGround.Empty)];
            foreach (int i in beside)
                seen[i] = true;
            var read = beside.Select(i => ground.Pieces[i]).Distinct().Where(p => !known.ContainsKey(p))
                .Select(p => (Piece: p, Path: files.Frames(ground.Ani.Value, $"Puzzle{p}")?[0])).ToList();
            // most of the time goes into the pictures
            foreach (var (piece, isShore) in read.AsParallel()
                .Select(p => (p.Piece, p.Path is not null && pictures.Get(p.Path) is { } picture && HasClear(picture))))
                known[piece] = isShore;
            at = [.. beside.Where(i => known[ground.Pieces[i]])];
        }
        return [.. known.Where(p => p.Value).Select(p => p.Key)];
    }

    private static IEnumerable<int> Beside(PieceGround ground, int at)
    {
        int column = at % ground.Columns, row = at / ground.Columns;
        for (int y = Math.Max(0, row - 1); y <= Math.Min(ground.Rows - 1, row + 1); y++)
            for (int x = Math.Max(0, column - 1); x <= Math.Min(ground.Columns - 1, column + 1); x++)
                yield return y * ground.Columns + x;
    }
}
