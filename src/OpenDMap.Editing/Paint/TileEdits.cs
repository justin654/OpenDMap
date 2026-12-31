using System.Buffers;
using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>Changes of a single tile. Covers are <see cref="PaintPlane.Count"/> strengths.</summary>
public static class TileEdits
{
    private const int Count = PaintPlane.Count;

    /// <param name="strength">In percent.</param>
    internal static int MostOf(int strength) => (Math.Clamp(strength, 0, 100) * 255 + 50) / 100;

    /// <summary>Lays a source over a tile. A source of -1 brings the original back.</summary>
    public static PaintTile? Put(PaintTile? tile, int source, ReadOnlySpan<byte> cover)
    {
        if (tile is null)
            return source >= 0 && PaintPlane.Of(cover) is { } weight ? new([new(source, weight)]) : null;
        if (!cover.ContainsAnyExcept((byte)255))
        {
            if (source < 0)
                return null;
            return IsOnly(tile, source) ? tile : new([new(source, PaintPlane.Full)]);
        }
        return Change(tile, null, cover, source, []);
    }

    /// <summary>Several at once, for a stamp: the covers of a pixel sum to at most 255.</summary>
    public static PaintTile? Put(PaintTile? tile, IReadOnlyList<(int Source, byte[] Cover)> sources)
    {
        if (sources is [var (source, only)])
            return Put(tile, source, only);
        byte[] all = new byte[Count];
        foreach (var (_, cover) in sources)
            for (int i = 0; i < Count; i++)
                all[i] = checked((byte)(all[i] + cover[i]));
        return Change(tile, null, all, -1, sources);
    }

    /// <summary>Lays <paramref name="to"/> over a tile without taking any share away from <paramref name="keepSource"/>.</summary>
    public static PaintTile? PutExcept(PaintTile? tile, int to, ReadOnlySpan<byte> cover, int keepSource)
    {
        if (to == keepSource)
            return tile;
        if (tile is null)
            return keepSource < 0 ? null : Put(null, to, cover);
        return Change(tile, null, cover, to, [], keepSource);
    }

    /// <summary>
    /// Lays an outer <paramref name="rimSource"/> border (<paramref name="outerCover"/>) without overwriting existing
    /// <paramref name="innerSource"/> pixels from earlier strokes, then lays <paramref name="innerSource"/> (<paramref name="innerCover"/>) inside.
    /// </summary>
    public static PaintTile? PutWithRim(PaintTile? tile, int innerSource, ReadOnlySpan<byte> innerCover,
        int rimSource, ReadOnlySpan<byte> outerCover)
    {
        if (rimSource < 0 || rimSource == innerSource)
            return Put(tile, innerSource, innerCover);
        var withRim = PutExcept(tile, rimSource, outerCover, keepSource: innerSource);
        return Put(withRim, innerSource, innerCover);
    }

    /// <summary>The share of one source goes over to another and nothing else changes. -1 is the original.</summary>
    public static PaintTile? Replace(PaintTile? tile, int from, int to, ReadOnlySpan<byte> cover)
    {
        if (from == to || tile is null && from >= 0)
            return tile;
        bool hasAll = tile is null || IsOnly(tile, from);
        return hasAll ? Put(tile, to, cover) : Change(tile, from, cover, to, []);
    }

    private static bool IsOnly(PaintTile tile, int source) => tile.Parts is [var part] && part.Source == source
        && ReferenceEquals(part.Weight, PaintPlane.Full);

    /// <summary>
    /// <paramref name="from"/>, or all if it is null, give their part of the cover to <paramref name="to"/>, or to
    /// <paramref name="several"/>.
    /// </summary>
    private static PaintTile? Change(PaintTile? tile, int? from, ReadOnlySpan<byte> cover, int to,
        IReadOnlyList<(int Source, byte[] Cover)> several, int? keepSource = null)
    {
        if (cover.Length != Count)
            throw new ArgumentException($"A tile takes {Count} strengths, not {cover.Length}.");
        if (!cover.ContainsAnyExcept((byte)0))
            return tile;
        using var shares = new TileShares(tile);
        using var rented = new RentedBytes(Count);
        var given = rented.Span;
        given.Clear();
        foreach (int source in shares.Sources)
            if (source != keepSource && (from is null ? several.Count > 0 || source != to : source == from))
                Give(shares[source], cover, given);
        if (several.Count == 0)
            TileBytes.Add(shares[to], given);
        else
            Divide(given, cover, [.. several.Select(s => (shares[s.Source], s.Cover))]);
        // what neither gave nor got stays the same object, so undo doesn't count it as new
        return shares.ToTile(source => source != keepSource && (from is null || source == from || source == to));
    }

    private sealed class TileShares : IDisposable
    {
        private sealed record Share(int Source, PaintPlane? Old, byte[] Weight);

        private readonly PaintTile? tile;
        private readonly List<Share> shares = [];
        private readonly byte[] rest = Rented(255);

        public TileShares(PaintTile? tile)
        {
            this.tile = tile;
            foreach (var part in tile?.Parts ?? [])
            {
                byte[] weight = ArrayPool<byte>.Shared.Rent(Count);
                shares.Add(new(part.Source, part.Weight, weight));
                part.Weight.Read(weight.AsSpan(0, Count));
                TileBytes.Subtract(rest, weight);
            }
        }

        /// <summary>Those of the tile, and -1 for the original.</summary>
        public int[] Sources => [.. shares.Select(s => s.Source), -1];

        public byte[] this[int source]
        {
            get
            {
                if (source < 0)
                    return rest;
                foreach (var share in shares)
                    if (share.Source == source)
                        return share.Weight;
                byte[] added = Rented(0);
                shares.Add(new(source, null, added));
                return added;
            }
        }

        /// <summary>The same tile if nothing is different.</summary>
        public PaintTile? ToTile(Func<int, bool> mayDiffer)
        {
            var parts = ImmutableArray.CreateBuilder<PaintPart>(shares.Count);
            foreach (var (source, old, weight) in shares)
                if (old is not null && !mayDiffer(source))
                    parts.Add(new(source, old));
                else if (PaintPlane.Of(weight.AsSpan(0, Count)) is { } plane)
                    parts.Add(new(source, old is not null && old.Packed.AsSpan().SequenceEqual(plane.Packed) ? old : plane));
            if (parts.Count == 0)
                return null;
            return tile is not null && parts.SequenceEqual(tile.Parts) ? tile : new(parts.ToImmutable());
        }

        public void Dispose()
        {
            foreach (var share in shares)
                ArrayPool<byte>.Shared.Return(share.Weight);
            ArrayPool<byte>.Shared.Return(rest);
        }

        private static byte[] Rented(byte value)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Count);
            buffer.AsSpan(0, Count).Fill(value);
            return buffer;
        }
    }

    /// <summary>Rounds up to 1, so that a weak brush also gets to the end.</summary>
    private static void Give(Span<byte> share, ReadOnlySpan<byte> cover, Span<byte> given)
    {
        share = share[..Count];
        for (int i = 0; i < share.Length; i++)
        {
            int has = share[i], wanted = cover[i];
            if (has == 0 || wanted == 0)
                continue;
            int part = Math.Max(1, (has * wanted + 127) / 255);
            share[i] = (byte)(has - part);
            given[i] += (byte)part;
        }
    }

    /// <summary>All that was given goes to these, in the proportion of their covers.</summary>
    private static void Divide(ReadOnlySpan<byte> given, ReadOnlySpan<byte> cover, (byte[] Share, byte[] Cover)[] to)
    {
        for (int i = 0; i < Count; i++)
        {
            if (given[i] == 0)
                continue;
            int sum = 0, done = 0;
            foreach (var (share, own) in to)
            {
                sum += own[i];
                int now = (given[i] * sum + cover[i] / 2) / cover[i];
                share[i] += (byte)(now - done);
                done = now;
            }
        }
    }
}
