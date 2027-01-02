using System.Collections.Concurrent;
using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record BakedGround(string Path, ImmutableDictionary<string, byte[]> Files);

/// <summary>Makes the files of a painted ground. What nobody painted on stays as it is, so moving water still moves.</summary>
public static partial class GroundBaker
{
    /// <summary>The last number that a ground can hold means a hole.</summary>
    internal const int MostRows = PieceGround.Empty;
    internal const long MostBytes = 768L << 20;
    private const uint AllCorners = (1u << PaintedGround.Corners * PaintedGround.Corners) - 1;
    internal const string TooManyPieces = "The ground has too many different pieces.";
    private const string TooManyTextures = "Too many textures here.";
    /// <summary>In place of a picture's path: nothing is seen there.</summary>
    private const string Clear = "";

    /// <summary>
    /// Slow, for a background thread. The same paint on the same ground always gives the same files. A picture in use throws an
    /// <see cref="IOException"/>, and too much paint a <see cref="GameFileException"/> for the user.
    /// </summary>
    public static BakedGround Bake(PaintBase ground, GroundPaint paint, GameFiles files, IProgress<double>? progress,
        CancellationToken stop)
    {
        if (HasTooManyParts(ground, paint))
            throw new GameFileException(TooManyTextures);
        var strict = new StrictFiles(files);
        var cache = new PixelCache(strict);
        var made = new BakedFiles();
        var places = Pictures(ground, paint, strict, cache, made, progress, stop);
        strict.ThrowIfOneWasInUse();
        return made.Done(ground.File is PieceGround pieces ? Pieces(pieces, places, files, made)
            : Blocks((PaintedGround)ground.File, paint, places, cache, made));
    }

    /// <summary>What a place gets.</summary>
    /// <param name="Picture"><see cref="Clear"/> for a hole, or null where nobody painted.</param>
    private readonly record struct Baked(string? Picture, string? Water);

    private static List<(int Column, int Row)> TilesOf(GroundPaint paint) =>
        [.. from row in Enumerable.Range(0, paint.Rows) from column in Enumerable.Range(0, paint.Columns)
            where paint.HasTile(column, row) select (column, row)];

    private static Baked[] Pictures(PaintBase ground, GroundPaint paint, GameFiles files, PixelCache cache, BakedFiles made,
        IProgress<double>? progress, CancellationToken stop)
    {
        int size = ground.Stamp.PieceSize, inTile = PaintPlane.Size / size, done = 0;
        var places = new Baked[ground.File.Columns * ground.File.Rows];
        var tiles = TilesOf(paint);
        var pixels = new GroundPixels(files, cache, ground);
        var repeats = new ConcurrentDictionary<(int, string, int, int), string>();
        var marks = new WaterMarks(made, size);
        ParallelWork.Run(tiles, Math.Min(16, Environment.ProcessorCount),
            () => (Colours: new byte[PaintPlane.Count * 4], Weights: new byte[PaintPlane.Count]), (at, room) =>
        {
            Span<int> covers = stackalloc int[inTile * inTile], wet = stackalloc int[inTile * inTile];
            PaintPlaces.Covers(paint.Tile(at.Column, at.Row), covers, room.Weights);
            var water = paint.Water?.Tile(at.Column, at.Row);
            PaintPlaces.Covers(water, wet, room.Weights);
            if (water?.Parts.Length > 1)
                WaterEdits.Total(water, room.Weights);
            bool drawn = false;
            for (int i = 0; i < covers.Length; i++)
            {
                int x = at.Column * inTile + i % inTile, y = at.Row * inTile + i / inTile, cover = PaintPlaces.Seen(covers[i], wet[i]);
                if (cover == PaintPlaces.Bare || x >= ground.File.Columns || y >= ground.File.Rows)
                    continue;
                int left = i % inTile * size, top = i / inTile * size;
                bool isWet = wet[i] != PaintPlaces.Bare;
                var source = cover == PaintPlaces.Mixed ? null : PaintPlaces.SourceOf(paint, cover);
                places[y * ground.File.Columns + x] = new(source?.Kind switch
                {
                    PaintKind.Empty => Clear,
                    PaintKind.Texture or PaintKind.Water when PaintPlaces.Repeat(source, x, y, size, files) is var (path, u, v) =>
                        IsItself(source, path, ground.Stamp, cache) ? path : repeats.GetOrAdd((cover, path, u, v), _ => Draw()),
                    _ => Draw(),
                }, isWet ? marks.Of(wet[i], room.Weights, left, top) : null);

                string Draw()
                {
                    if (!drawn)
                        pixels.Tile(paint, at.Column, at.Row, room.Colours);
                    drawn = true;
                    return Cut(room.Colours, left, top, size, isWet, made);
                }
            }
            progress?.Report((double)Interlocked.Increment(ref done) / tiles.Count);
        }, stop);
        return places;
    }

    /// <summary>The client's own picture can be used there. Only water may have clear parts.</summary>
    private static bool IsItself(PaintSource texture, string path, GroundStamp under, PixelCache cache)
    {
        if (texture.Stochastic || texture.Tint != 0 || cache.Find(path) is not { Picture: { } picture, Opaque: var opaque }
            || !opaque && texture.Kind != PaintKind.Water)
            return false;
        return under.Blended && texture.Paths.Length == 1
            || (picture.Width, picture.Height) == (under.PieceSize, under.PieceSize) && cache.Get(texture.Paths[0]) is { } first
            && (first.Width, first.Height) == (picture.Width, picture.Height);
    }

    private static string Cut(byte[] tile, int left, int top, int size, bool hasWater, BakedFiles made)
    {
        byte[] piece = new byte[size * size * 4];
        for (int line = 0; line < size; line++)
            tile.AsSpan(((top + line) * PaintPlane.Size + left) * 4, size * 4).CopyTo(piece.AsSpan(line * size * 4));
        if (hasWater)
            Dither(piece, size);
        for (int i = 3; i < piece.Length; i += 4)
            if (piece[i] != 0)
                return made.AddPicture(DdsWriter.Write(new(size, size, piece)));
        return Clear;
    }

    /// <summary>A file has only 16 strengths of alpha, and along a soft shore their steps would be seen as lines.</summary>
    private static void Dither(byte[] piece, int size)
    {
        ReadOnlySpan<byte> order = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        for (int i = 0; i < size * size; i++)
            piece[i * 4 + 3] = (byte)((piece[i * 4 + 3] * 16 + order[i / size % 4 * 4 + i % 4] * 17) / 272 * 17);
    }

    private static byte[] Pieces(PieceGround original, Baked[] places, GameFiles files, BakedFiles made)
    {
        var rows = new List<PieceRow>();
        var numbers = new Dictionary<string, ushort>();
        var kept = new Dictionary<ushort, ushort> { [PieceGround.Empty] = PieceGround.Empty };
        ushort[] pieces = [.. original.Pieces.Select((old, i) => places[i].Picture switch
        {
            null => kept.TryGetValue(old, out ushort number) ? number
                : kept[old] = Number(files.Frames(original.Ani.Value, $"Puzzle{old}") ?? [],
                    files.Frames(original.Ani.Value, WaterMarks.KeyOf(old))?.FirstOrDefault()),
            Clear => PieceGround.Empty,
            var path => Number([path], places[i].Water),
        })];
        return original.With(made.AddTable(rows), pieces).Write();

        ushort Number(string[] frames, string? water)
        {
            if (frames.Length == 0) // the client's table lacks it
                return PieceGround.Empty;
            string all = string.Join('|', water is null ? frames : [.. frames, "", water]);
            if (numbers.TryGetValue(all, out ushort number))
                return number;
            if (rows.Count == MostRows)
                throw new GameFileException(TooManyPieces);
            rows.Add(new(frames, water));
            return numbers[all] = (ushort)(rows.Count - 1);
        }
    }

    private static byte[] Blocks(PaintedGround original, GroundPaint paint, Baked[] places, PixelCache cache, BakedFiles made)
    {
        var rows = new List<PieceRow>();
        var numbers = new Dictionary<(string, string?), ushort>();
        var stochasticFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        PaintedPart[][] blocks = [.. original.Blocks.Select((parts, i) => places[i].Picture switch
        {
            null => CornerPaint.Block(parts, paint, i % original.Columns, i / original.Columns,
                source => Number(CornerPath(paint.Sources[source]), null)),
            Clear => [],
            var path => [new(Number(path, places[i].Water), AllCorners)],
        })];
        if (rows.Count == 0)
            return original.With([], blocks).Write();
        string table = made.AddTable(rows);
        // the settings that every texture in the clients has
        var textures = rows.Select((_, i) => new GroundTexture("odm"u8.ToArray(), table, $"Puzzle{i}", [5, 6, 4, 1, -1]));
        return original.With(textures, blocks).Write();

        string CornerPath(PaintSource src)
        {
            string raw = src.Paths[0];
            if (!src.Stochastic)
                return raw;
            if (stochasticFiles.TryGetValue(raw, out string? baked))
                return baked;
            var pic = cache.FindStochastic(raw).Picture ?? Decoded.Magenta.Picture!;
            return stochasticFiles[raw] = made.AddPicture(DdsWriter.Write(pic));
        }

        ushort Number(string path, string? water)
        {
            if (numbers.TryGetValue((path, water), out ushort number))
                return number;
            if (original.Textures.Count + rows.Count == MostRows)
                throw new GameFileException(TooManyPieces);
            rows.Add(new([path], water));
            return numbers[(path, water)] = (ushort)(original.Textures.Count + rows.Count - 1);
        }
    }

    private static bool HasTooManyParts(PaintBase ground, GroundPaint paint) =>
        ground.File is PaintedGround blended && Enumerable.Range(0, blended.Blocks.Length).Any(i =>
        blended.Blocks[i].Length + paint.Sources.Length + 1 > byte.MaxValue && paint.Tile(i % blended.Columns, i / blended.Columns) is null
        && CornerPaint.Block(blended.Blocks[i], paint, i % blended.Columns, i / blended.Columns, _ => 0).Length > byte.MaxValue);
}
