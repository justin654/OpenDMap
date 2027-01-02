using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static partial class GroundBaker
{
    /// <summary>At most so many rows (or textures) and bytes of pictures. Equal pictures aren't found, so it can be much less.</summary>
    public static (int Rows, long Bytes) Estimate(PaintBase ground, GroundPaint paint, GameFiles? files = null)
    {
        int size = ground.Stamp.PieceSize, inTile = PaintPlane.Size / size, solid = 0, soft = 0, marks = 0;
        bool[] painted = new bool[ground.File.Columns * ground.File.Rows];
        var repeats = new ConcurrentDictionary<(int Cover, string, int, int), byte>();
        var pictures = files is null ? null : new PixelCache(files);
        ParallelWork.Run(TilesOf(paint), Environment.ProcessorCount, () => new byte[PaintPlane.Count], (at, weights) =>
        {
            Span<int> covers = stackalloc int[inTile * inTile], wet = stackalloc int[inTile * inTile];
            var tile = paint.Tile(at.Column, at.Row);
            PaintPlaces.Covers(tile, covers, weights);
            PaintPlaces.Covers(paint.Water?.Tile(at.Column, at.Row), wet, weights);
            for (int i = 0; i < covers.Length; i++)
            {
                int x = at.Column * inTile + i % inTile, y = at.Row * inTile + i / inTile, cover = PaintPlaces.Seen(covers[i], wet[i]);
                if (cover == PaintPlaces.Bare || x >= ground.File.Columns || y >= ground.File.Rows)
                    continue;
                painted[y * ground.File.Columns + x] = true;
                if (wet[i] == PaintPlaces.Mixed)
                    Interlocked.Increment(ref marks);
                var source = cover == PaintPlaces.Mixed ? null : PaintPlaces.SourceOf(paint, cover);
                if (source?.Kind == PaintKind.Empty)
                    continue;
                if (source?.Kind is PaintKind.Texture or PaintKind.Water
                    && PaintPlaces.Repeat(source, x, y, size, files) is var (path, left, top))
                    repeats[(cover, path, left, top)] = 0;
                else if (source is null ? wet[i] == PaintPlaces.Bare && IsThere(x, y)
                        && tile!.Parts.All(p => PaintPlaces.IsSolid(paint.Sources[p.Source], x, y, size))
                    : PaintPlaces.IsSolid(source, x, y, size))
                    Interlocked.Increment(ref solid);
                else
                    Interlocked.Increment(ref soft);
            }
        });
        int[] cornerSources = ground.File is PaintedGround
            ? [.. paint.Corners.Distinct().SelectMany(r => r).Where(c => c >= GroundPaint.FirstSource).Distinct()
                .Select(c => c - GroundPaint.FirstSource)]
            : [];
        int kept = ground.File is PieceGround pieces
            ? pieces.Pieces.Where((p, i) => !painted[i] && p != PieceGround.Empty).Distinct().Count()
            : ((PaintedGround)ground.File).Textures.Count + cornerSources.Length;
        long cornerStochasticBytes = cornerSources.Count(s => paint.Sources[s].Stochastic)
            * (128L + StochasticTile.Size * StochasticTile.Size / 2);
        int water = repeats.Keys.Count(k => k.Cover <= PaintPlaces.Water);
        marks += water > 0 ? 1 : 0; // the white one
        // half a byte for a pixel, or one where something is clear
        return (kept + repeats.Count + solid + soft, (repeats.Count - water + solid) * (128L + size * size / 2)
            + (water + soft) * (128L + size * size) + marks * (long)WaterMarks.BytesFor(size) + cornerStochasticBytes);

        bool IsThere(int x, int y) => ground.File is PieceGround of ? of.Pieces[y * of.Columns + x] is not PieceGround.Empty and var piece
                && (pictures is null || files!.Frames(of.Ani.Value, $"Puzzle{piece}") is [var first, ..] && pictures.Find(first).Opaque)
            : CornerPaint.FirstBits(CornerPaint.Block(((PaintedGround)ground.File).Blocks[y * ground.File.Columns + x], paint, x, y,
                _ => 0)) == AllCorners;
    }

    /// <summary>Quick, but <see cref="Bake"/> can still find that it fits.</summary>
    public static string? WhyNot(PaintBase ground, GroundPaint paint, GameFiles? files = null)
    {
        if (HasTooManyParts(ground, paint))
            return TooManyTextures;
        int size = ground.Stamp.PieceSize, own = ground.File is PieceGround pieces ? pieces.Pieces.Distinct().Count()
            : ((PaintedGround)ground.File).Textures.Count;
        long places = TilesOf(paint).Count * (long)(PaintPlane.Count / (size * size));
        if (own + paint.Sources.Length + places <= MostRows && places * (128 + size * size + WaterMarks.BytesFor(size)) <= MostBytes)
            return null; // it fits whatever is painted there
        var (rows, bytes) = Estimate(ground, paint, files);
        return rows > MostRows ? TooManyPieces : bytes > MostBytes ? $"The painted ground would need {bytes >> 20} MB of pictures." : null;
    }
}
