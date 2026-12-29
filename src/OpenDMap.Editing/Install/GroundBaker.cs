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
        var made = new BakedFiles();
        string?[] pictures = Pictures(ground, paint, strict, made, progress, stop);
        strict.ThrowIfOneWasInUse();
        return made.Done(ground.File is PieceGround pieces ? Pieces(pieces, pictures, files, made)
            : Blocks((PaintedGround)ground.File, paint, pictures, made));
    }

    private static List<(int Column, int Row, PaintTile Tile)> TilesOf(GroundPaint paint) =>
        [.. from row in Enumerable.Range(0, paint.Rows) from column in Enumerable.Range(0, paint.Columns)
            let tile = paint.Tile(column, row) where tile is not null select (column, row, tile)];

    /// <summary>For every place its picture, <see cref="Clear"/>, or null where nobody painted.</summary>
    private static string?[] Pictures(PaintBase ground, GroundPaint paint, GameFiles files, BakedFiles made, IProgress<double>? progress,
        CancellationToken stop)
    {
        int size = ground.Stamp.PieceSize, inTile = PaintPlane.Size / size, done = 0;
        string?[] pictures = new string?[ground.File.Columns * ground.File.Rows];
        var tiles = TilesOf(paint);
        var cache = new PixelCache(files);
        var pixels = new GroundPixels(files, cache, ground);
        var repeats = new ConcurrentDictionary<(int, string, int, int), string>();
        ParallelWork.Run(tiles, Math.Min(16, Environment.ProcessorCount), () => new byte[PaintPlane.Count * 4], (at, colours) =>
        {
            Span<int> covers = stackalloc int[inTile * inTile];
            PaintPlaces.Covers(at.Tile, covers, colours.AsSpan(0, PaintPlane.Count));
            bool drawn = false;
            for (int i = 0; i < covers.Length; i++)
            {
                int x = at.Column * inTile + i % inTile, y = at.Row * inTile + i / inTile, cover = covers[i];
                if (cover == PaintPlaces.Bare || x >= ground.File.Columns || y >= ground.File.Rows)
                    continue;
                pictures[y * ground.File.Columns + x] = cover == PaintPlaces.Mixed ? Draw() : paint.Sources[cover].Kind switch
                {
                    PaintKind.Empty => Clear,
                    PaintKind.Texture when PaintPlaces.Repeat(paint.Sources[cover], x, y, size, files) is var (path, left, top) =>
                        IsItself(paint.Sources[cover], path, ground.Stamp, cache) ? path
                        : repeats.GetOrAdd((cover, path, left, top), _ => Draw()),
                    _ => Draw(),
                };

                string Draw()
                {
                    if (!drawn)
                        pixels.Tile(paint, at.Column, at.Row, colours);
                    drawn = true;
                    return Cut(colours, i % inTile * size, i / inTile * size, size, made);
                }
            }
            progress?.Report((double)Interlocked.Increment(ref done) / tiles.Count);
        }, stop);
        return pictures;
    }

    /// <summary>The client's own picture can be used there. Not with clear parts, for paint has none.</summary>
    private static bool IsItself(PaintSource texture, string path, GroundStamp under, PixelCache cache)
    {
        if (cache.Find(path) is not { Picture: { } picture, Opaque: true })
            return false;
        return under.Blended && texture.Paths.Length == 1
            || (picture.Width, picture.Height) == (under.PieceSize, under.PieceSize) && cache.Get(texture.Paths[0]) is { } first
            && (first.Width, first.Height) == (picture.Width, picture.Height);
    }

    private static string Cut(byte[] tile, int left, int top, int size, BakedFiles made)
    {
        byte[] piece = new byte[size * size * 4];
        for (int line = 0; line < size; line++)
            tile.AsSpan(((top + line) * PaintPlane.Size + left) * 4, size * 4).CopyTo(piece.AsSpan(line * size * 4));
        for (int i = 3; i < piece.Length; i += 4)
            if (piece[i] != 0)
                return made.AddPicture(DdsWriter.Write(new(size, size, piece)));
        return Clear;
    }

    private static byte[] Pieces(PieceGround original, string?[] pictures, GameFiles files, BakedFiles made)
    {
        var rows = new List<string[]>();
        var numbers = new Dictionary<string, ushort>();
        var kept = new Dictionary<ushort, ushort> { [PieceGround.Empty] = PieceGround.Empty };
        ushort[] pieces = [.. original.Pieces.Select((old, i) => pictures[i] switch
        {
            null => kept.TryGetValue(old, out ushort number) ? number
                : kept[old] = Number(files.Frames(original.Ani.Value, $"Puzzle{old}") ?? []),
            Clear => PieceGround.Empty,
            var path => Number([path]),
        })];
        return original.With(made.AddTable(rows), pieces).Write();

        ushort Number(string[] frames)
        {
            if (frames.Length == 0) // the client's table lacks it
                return PieceGround.Empty;
            string all = string.Join('|', frames);
            if (numbers.TryGetValue(all, out ushort number))
                return number;
            if (rows.Count == MostRows)
                throw new GameFileException(TooManyPieces);
            rows.Add(frames);
            return numbers[all] = (ushort)(rows.Count - 1);
        }
    }

    private static byte[] Blocks(PaintedGround original, GroundPaint paint, string?[] pictures, BakedFiles made)
    {
        var rows = new List<string[]>();
        var numbers = new Dictionary<string, ushort>();
        PaintedPart[][] blocks = [.. original.Blocks.Select((parts, i) => pictures[i] switch
        {
            null => CornerPaint.Block(parts, paint, i % original.Columns, i / original.Columns,
                source => Number(paint.Sources[source].Paths[0])),
            Clear => [],
            var path => [new(Number(path), AllCorners)],
        })];
        if (rows.Count == 0)
            return original.With([], blocks).Write();
        string table = made.AddTable(rows);
        // the settings that every texture in the clients has
        var textures = rows.Select((_, i) => new GroundTexture("odm"u8.ToArray(), table, $"Puzzle{i}", [5, 6, 4, 1, -1]));
        return original.With(textures, blocks).Write();

        ushort Number(string path)
        {
            if (numbers.TryGetValue(path, out ushort number))
                return number;
            if (original.Textures.Count + rows.Count == MostRows)
                throw new GameFileException(TooManyPieces);
            rows.Add([path]);
            return numbers[path] = (ushort)(original.Textures.Count + rows.Count - 1);
        }
    }

    private static bool HasTooManyParts(PaintBase ground, GroundPaint paint) =>
        ground.File is PaintedGround blended && Enumerable.Range(0, blended.Blocks.Length).Any(i =>
        blended.Blocks[i].Length + paint.Sources.Length + 1 > byte.MaxValue && paint.Tile(i % blended.Columns, i / blended.Columns) is null
        && CornerPaint.Block(blended.Blocks[i], paint, i % blended.Columns, i / blended.Columns, _ => 0).Length > byte.MaxValue);
}
