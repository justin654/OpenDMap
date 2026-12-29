using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static partial class CornerPaint
{
    /// <summary>Only a block with holes has any.</summary>
    internal static IEnumerable<PaintSource> AtHoles(PaintedGround ground, GameFiles files, int column, int row)
    {
        var parts = ground.Blocks[row * ground.Columns + column];
        return FirstBits(parts) == AllCorners ? [] : parts.Select(p => TextureOf(ground, p, files));
    }

    private static PaintSource TextureOf(PaintedGround ground, PaintedPart part, GameFiles files)
    {
        if (part.Texture >= ground.Textures.Count)
            return PaintSource.Hole;
        var (ani, key) = (ground.Textures[part.Texture].Ani, ground.Textures[part.Texture].Key);
        return files.Frames(ani, key) is [var first, ..] ? new(PaintKind.Texture, [first]) : PaintSource.Hole;
    }

    /// <summary>
    /// A tile with painted corners as weights only, that look the same: so one source can be taken away from below the others.
    /// </summary>
    internal static List<(PaintSource Source, PaintPlane Weight)> Flat(GroundPaint paint, PaintedGround ground, GameFiles files,
        int column, int row)
    {
        var weights = new Dictionary<PaintSource, byte[]>();
        byte[] rest = new byte[PaintPlane.Count], weight = new byte[PaintPlane.Count];
        rest.AsSpan().Fill(255);
        foreach (var part in paint.Tile(column, row)?.Parts ?? [])
        {
            part.Weight.Read(weight);
            TileBytes.Subtract(rest, weight);
            TileBytes.Add(WeightOf(paint.Sources[part.Source]), weight);
        }

        var painted = new List<PaintSource>();
        var original = ground.Blocks[row * ground.Columns + column];
        var parts = Block(original, paint, column, row, source =>
        {
            painted.Add(paint.Sources[source]);
            return 0;
        });
        // the original's parts count together as the first
        var lowest = parts.Length > painted.Count ? TextureOf(ground, parts[0], files) : PaintSource.Hole;
        PaintSource[] sources = [PaintEdits.OwnGround(paint.Under), .. painted, lowest, PaintSource.Hole];
        byte[][] to = [.. sources.Select(WeightOf)];
        DivideRest(rest, WithFirstEverywhere(parts), painted.Count, WithFirstEverywhere(original), to);

        var flat = new List<(PaintSource, PaintPlane)>();
        foreach (var (source, total) in weights)
            if (PaintPlane.Of(total) is { } plane)
                flat.Add((source, plane));
        return flat;

        byte[] WeightOf(PaintSource source)
        {
            if (!weights.TryGetValue(source, out byte[]? there))
                weights[source] = there = new byte[PaintPlane.Count];
            return there;
        }
    }

    /// <summary>The first part of a block is seen below all others.</summary>
    private static PaintedPart[] WithFirstEverywhere(PaintedPart[] parts) =>
        parts is [var first, .. var others] ? [first with { Corners = FirstBits(parts) }, .. others] : parts;

    /// <summary>
    /// Divides what the pixel paint leaves of each pixel. <paramref name="to"/> gets the shares of the original, the painted textures, the
    /// original's first texture and the hole.
    /// </summary>
    private static void DivideRest(byte[] rest, PaintedPart[] parts, int painted, PaintedPart[] original, byte[][] to)
    {
        Span<float> shares = stackalloc float[to.Length];
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == 0)
                continue;
            int x = i % PaintPlane.Size, y = i / PaintPlane.Size;
            SharesAt(parts, painted, original, x / Apart, y / Apart, y % Apart * Apart + x % Apart, shares);
            float sum = 0;
            int done = 0;
            for (int n = 0; n < to.Length; n++)
            {
                sum += shares[n];
                int now = n == to.Length - 1 ? rest[i] : Math.Min(rest[i], (int)(sum * rest[i] + 0.5f));
                to[n][i] += (byte)(now - done);
                done = now;
            }
        }
    }

    /// <summary>What each of them has of a pixel; 1 together, with what is missing for the hole.</summary>
    /// <param name="column">A square of the block, and with <paramref name="row"/> and <paramref name="pixel"/> a pixel in it.</param>
    private static void SharesAt(PaintedPart[] parts, int painted, PaintedPart[] original, int column, int row, int pixel,
        Span<float> shares)
    {
        shares.Clear();
        for (int n = 0; n < parts.Length; n++)
        {
            float share = Shares[Square(parts[n].Corners, column, row)][pixel];
            if (share == 0)
                continue;
            foreach (ref float other in shares)
                other *= 1 - share;
            shares[Math.Max(0, n - (parts.Length - painted) + 1)] += share;
        }
        // the original brings its own clear places along, so what it already lacks there mustn't be taken off twice
        float clear = 1;
        foreach (var part in original)
            clear *= 1 - Shares[Square(part.Corners, column, row)][pixel];
        float others = 0;
        foreach (float share in shares[1..])
            others += share;
        float seen = shares[0];
        shares[0] = clear < 1 ? Math.Min(1 - others, seen / (1 - clear)) : 0;
        // beside a hole its first texture can now reach further than in the original, which has nothing to give there
        float lacks = seen - shares[0] * (1 - clear);
        if (lacks > 0.001f)
        {
            shares[^2] = Math.Min(1 - others, lacks / clear);
            shares[0] = Math.Min(shares[0], 1 - others - shares[^2]);
        }
    }
}
