using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

internal sealed partial record PaintFile
{
    /// <summary>Only a damaged file has more.</summary>
    private const int MaxLength = 1 << 20, MaxMove = 1 << 24;

    /// <summary>To add up the weights, and 4 more for each plane there is: a few KB could ask for hours.</summary>
    private const int MaxUnpacked = 1_000_000;

    /// <summary>
    /// Nothing in it is trusted. Throws <see cref="InvalidDataException"/>, <see cref="JsonException"/> or <see cref="ArgumentException"/>.
    /// </summary>
    /// <param name="isWater">It is a <see cref="GroundPaint.Water"/>.</param>
    public GroundPaint Read(CancellationToken stop = default, bool isWater = false)
    {
        try
        {
            return ReadAll(isWater, stop);
        }
        catch (GameFileException) // one of the two files is too short
        {
            throw Damaged();
        }
    }

    private GroundPaint ReadAll(bool isWater, CancellationToken stop)
    {
        var (under, sources) = JsonSerializer.Deserialize<Start>(Head, ProjectFile.Options) ?? throw Damaged();
        Check(IsPath(under.Path) && (under.PieceSize == PaintedGround.BlockSize || under is { PieceSize: 128, Blended: false })
            && PaintBase.IsPossible(under.Columns, under.Rows, under.PieceSize) && under.Blended == Corners is not null);
        Check(sources.Length <= ushort.MaxValue - GroundPaint.FirstSource && sources.All(IsPossible));
        Check(isWater ? sources.All(s => s.Kind == PaintKind.Water) : sources.All(s => s.Kind != PaintKind.Water));
        var paint = GroundPaint.None(under) with { Sources = sources };
        paint = paint with { Tiles = ReadTiles(paint, stop), Corners = Corners is null ? [] : ReadCorners(paint, Corners) };
        Check(!isWater || !paint.HasCorners && !paint.IsEmpty);
        return paint;
    }

    private static bool IsPossible(PaintSource source) =>
        source is { X: >= -MaxMove and <= MaxMove, Y: >= -MaxMove and <= MaxMove, Width: >= 0 and <= MaxLength,
        Height: >= 0 and <= MaxLength }
        && (!source.Stochastic || source.CanStochastic)
        && source.Paths.All(IsPath) && source.Kind switch
        {
            PaintKind.Texture => source.Paths.Length > 0,
            PaintKind.Picture => source is { Paths.Length: 1, Width: > 0, Height: > 0 },
            PaintKind.Ground => source is { Paths.Length: 1, Width: 128 or 256 },
            PaintKind.Water => source.Paths.Length <= 1 && (source.Tint != 0 || source.Paths.Length == 1),
            PaintKind.Empty => source == PaintSource.Hole,
            _ => false,
        };

    /// <summary>A line break in it would write rows of its own into a table.</summary>
    private static bool IsPath(string? path) => !string.IsNullOrWhiteSpace(path) && !path.Any(char.IsControl)
        && new FixedText(260, path).Value == path;

    private ImmutableArray<ImmutableArray<PaintTile?>> ReadTiles(GroundPaint paint, CancellationToken stop)
    {
        var stops = new ParallelOptions { CancellationToken = stop };
        var r = new ByteReader(Tiles, "tiles.bin");
        var (planes, most) = ReadPlanes(r, stops);
        var rows = paint.Tiles.ToBuilder();
        PaintTile?[]? now = null;
        int before = -1;
        var mixed = new List<PaintTile>();
        long unpacked = 0;
        for (int n = r.Count(9, "tiles"); n > 0; n--)
        {
            int column = r.I32(), row = r.I32();
            Check((uint)column < (uint)paint.Columns && (uint)row < (uint)paint.Rows && row * paint.Columns + column > before);
            if (now is null || row != before / paint.Columns)
            {
                Close();
                now = new PaintTile?[paint.Columns];
            }
            before = row * paint.Columns + column;
            var parts = ImmutableArray.CreateBuilder<PaintPart>();
            int sum = 0;
            for (int part = r.U8(); part > 0; part--)
            {
                int source = r.I32(), plane = r.I32();
                Check((uint)source < (uint)paint.Sources.Length && (uint)plane < (uint)planes.Length);
                if (planes[plane] is { } weight)
                {
                    parts.Add(new(source, weight));
                    sum += most[plane];
                }
            }
            if (parts.Count > 0)
                now[column] = new([.. parts]);
            if (sum > 255 && parts.Count > 1)
            {
                Check((unpacked += parts.Count) <= MaxUnpacked + 4L * planes.Length);
                mixed.Add(now[column]!);
            }
        }
        Close();
        Check(r.Remaining == 0);
        bool wrong = false;
        Parallel.ForEach(mixed, stops, (tile, loop) =>
        {
            if (IsTooMuch(tile))
            {
                wrong = true;
                loop.Stop();
            }
        });
        Check(!wrong);
        return rows.ToImmutable();

        void Close()
        {
            if (now is not null)
                rows[before / paint.Columns] = [.. now];
        }
    }

    private static (PaintPlane?[] Planes, byte[] Most) ReadPlanes(ByteReader r, ParallelOptions stops)
    {
        byte[][] packed = new byte[r.Count(4, "planes")][];
        for (int i = 0; i < packed.Length; i++)
            packed[i] = r.Take(r.I32()).ToArray();
        var planes = new PaintPlane?[packed.Length];
        byte[] most = new byte[packed.Length];
        bool wrong = false;
        Parallel.For(0, packed.Length, stops, (i, loop) =>
        {
            try
            {
                planes[i] = PaintPlane.FromPacked(packed[i], out most[i]);
            }
            catch (InvalidDataException)
            {
                wrong = true;
                loop.Stop();
            }
        });
        Check(!wrong);
        return (planes, most);
    }

    /// <summary>The weights of a pixel sum to more than 255.</summary>
    private static bool IsTooMuch(PaintTile tile)
    {
        byte[] weights = ArrayPool<byte>.Shared.Rent(PaintPlane.Count), left = ArrayPool<byte>.Shared.Rent(PaintPlane.Count);
        try
        {
            left.AsSpan(0, PaintPlane.Count).Fill(255);
            // many at once: this is most of the time that a painted map takes to open
            var some = MemoryMarshal.Cast<byte, Vector<byte>>(weights.AsSpan(0, PaintPlane.Count));
            var rest = MemoryMarshal.Cast<byte, Vector<byte>>(left.AsSpan(0, PaintPlane.Count));
            foreach (var part in tile.Parts)
            {
                part.Weight.Read(weights.AsSpan(0, PaintPlane.Count));
                for (int i = 0; i < some.Length; i++)
                {
                    if (Vector.GreaterThanAny(some[i], rest[i]))
                        return true;
                    rest[i] -= some[i];
                }
            }
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(weights);
            ArrayPool<byte>.Shared.Return(left);
        }
    }

    private static ImmutableArray<ImmutableArray<ushort>> ReadCorners(GroundPaint paint, byte[] file)
    {
        var r = new ByteReader(file, "corners.bin");
        var rows = paint.Corners.ToBuilder();
        int count = 0;
        ushort number = 0;
        for (int y = 0; y < rows.Count; y++)
        {
            ushort[] row = new ushort[paint.CornerColumns];
            for (int x = 0; x < row.Length;)
            {
                if (count == 0)
                {
                    count = r.I32();
                    number = r.U16();
                    Check(count > 0 && (number < GroundPaint.FirstSource || number - GroundPaint.FirstSource < paint.Sources.Length
                        && paint.Sources[number - GroundPaint.FirstSource].Kind == PaintKind.Texture));
                }
                int here = Math.Min(count, row.Length - x);
                row.AsSpan(x, here).Fill(number);
                x += here;
                count -= here;
            }
            if (row.AsSpan().ContainsAnyExcept(GroundPaint.NotPainted))
                rows[y] = [.. row];
        }
        Check(count == 0 && r.Remaining == 0);
        return rows.ToImmutable();
    }

    private static void Check(bool right)
    {
        if (!right)
            throw Damaged();
    }

    private static InvalidDataException Damaged() => new("The paint is damaged.");
}
