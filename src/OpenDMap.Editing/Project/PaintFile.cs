using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// The paint of a map as the files of a project. paint.json has the ground it was made on and its sources. tiles.bin has the number of
/// planes, each with its length and its packed strengths (a length of 0 means full), then the number of tiles, each with its column, row,
/// number of parts (one byte) and for each part its source and its plane. corners.bin is only there for a blended ground: runs of equal
/// corners, row by row, each with its length (int32) and value (uint16). Its water is written as a paint of its own.
/// </summary>
internal sealed partial record PaintFile(byte[] Head, byte[] Tiles, byte[]? Corners)
{
    // written as it is: its names are the names in the file
    private sealed record Start(GroundStamp Ground, ImmutableArray<PaintSource> Sources);

    /// <summary>Without the sources that the paint doesn't use. The same object if it uses them all.</summary>
    public static GroundPaint OnlyUsed(GroundPaint paint)
    {
        if (paint.Water is { } water && OnlyUsed(water) is var less && !ReferenceEquals(less, water))
            paint = paint with { Water = less };
        bool[] used = new bool[paint.Sources.Length];
        foreach (var part in paint.Tiles.Distinct().SelectMany(r => r).OfType<PaintTile>().SelectMany(t => t.Parts))
            used[part.Source] = true;
        foreach (ushort corner in paint.Corners.Distinct().SelectMany(r => r.Distinct()))
            if (corner >= GroundPaint.FirstSource)
                used[corner - GroundPaint.FirstSource] = true;
        if (!used.Contains(false))
            return paint;
        int[] now = new int[used.Length];
        for (int i = 0, next = 0; i < now.Length; i++)
            now[i] = used[i] ? next++ : -1;
        return paint with
        {
            Sources = [.. paint.Sources.Where((_, i) => used[i])],
            Tiles = Rows(paint.Tiles, t => t is null ? null : new PaintTile([.. t.Parts.Select(p => p with { Source = now[p.Source] })])),
            Corners = Rows(paint.Corners, c => c < GroundPaint.FirstSource ? c
                : (ushort)(GroundPaint.FirstSource + now[c - GroundPaint.FirstSource])),
        };

        static ImmutableArray<ImmutableArray<T>> Rows<T>(ImmutableArray<ImmutableArray<T>> rows, Func<T, T> change)
        {
            var known = new Dictionary<ImmutableArray<T>, ImmutableArray<T>>();
            return [.. rows.Select(r => known.TryGetValue(r, out var row) ? row : known[r] = [.. r.Select(change)])];
        }
    }

    public static PaintFile Of(GroundPaint paint)
    {
        var planes = new List<byte[]>();
        var known = new Dictionary<string, int>();
        var places = new ByteWriter();
        int tiles = 0;
        for (int row = 0; row < paint.Rows; row++)
            for (int column = 0; column < paint.Columns; column++)
            {
                if (paint.Tile(column, row) is not { } tile)
                    continue;
                if (tile.Parts.Length > byte.MaxValue)
                    throw new InvalidOperationException("there are too many textures in one place");
                tiles++;
                places.I32(column);
                places.I32(row);
                places.U8((byte)tile.Parts.Length);
                foreach (var part in tile.Parts)
                {
                    string content = Convert.ToHexString(SHA256.HashData(part.Weight.Packed));
                    if (!known.TryGetValue(content, out int plane))
                    {
                        known[content] = plane = planes.Count;
                        planes.Add(part.Weight.Packed);
                    }
                    places.I32(part.Source);
                    places.I32(plane);
                }
            }
        // can be hundreds of megabytes, so it is made only once
        byte[] behind = places.ToArray(), all = new byte[8 + planes.Sum(p => 4 + p.Length) + behind.Length];
        var file = new BinaryWriter(new MemoryStream(all));
        file.Write(planes.Count);
        foreach (byte[] plane in planes)
        {
            file.Write(plane.Length);
            file.Write(plane);
        }
        file.Write(tiles);
        file.Write(behind);
        return new(JsonSerializer.SerializeToUtf8Bytes(new Start(paint.Under, paint.Sources), ProjectFile.Options), all, paint.Under.Blended
            ? Runs(paint.Corners) : null);
    }

    private static byte[] Runs(ImmutableArray<ImmutableArray<ushort>> rows)
    {
        var file = new ByteWriter();
        ushort number = 0;
        int count = 0;
        foreach (var row in rows)
            foreach (ushort corner in row)
            {
                if (corner != number && count > 0)
                    Write();
                number = corner;
                count++;
            }
        Write();
        return file.ToArray();

        void Write()
        {
            file.I32(count);
            file.U16(number);
            count = 0;
        }
    }

    public static bool Same(GroundPaint? one, GroundPaint? other)
    {
        return one is null || other is null ? one == other : one.Under == other.Under && one.Sources.SequenceEqual(other.Sources)
            && one.Corners.Length == other.Corners.Length
            && one.Corners.Zip(other.Corners).All(r => r.First.AsSpan().SequenceEqual(r.Second.AsSpan()))
            && one.Tiles.Length == other.Tiles.Length
            && one.Tiles.Zip(other.Tiles)
            .All(r => r.First.Length == r.Second.Length && r.First.Zip(r.Second).All(t => SameTile(t.First, t.Second)))
            && Same(one.Water, other.Water);

        static bool SameTile(PaintTile? a, PaintTile? b) => a is null || b is null ? a == b
            : a.Parts.Length == b.Parts.Length
            && a.Parts.Zip(b.Parts)
            .All(p => p.First.Source == p.Second.Source && p.First.Weight.Packed.AsSpan().SequenceEqual(p.Second.Weight.Packed));
    }
}
