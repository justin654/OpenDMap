using System.Collections.Concurrent;
using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <param name="Water">The picture of where its water is, if it has any; see <see cref="WaterMarks"/>.</param>
internal sealed record PieceRow(string[] Frames, string? Water);

/// <summary>The files made for a painted ground so far. Counts while they grow, so that too much stops early.</summary>
internal sealed class BakedFiles
{
    private readonly ConcurrentDictionary<string, byte[]> files = new();
    private long bytes;
    private int pictures;

    /// <param name="isPiece">It gets a number in the ground, of which there are only so many.</param>
    public string AddPicture(byte[] dds, bool isPiece = true)
    {
        string path = OwnFiles.Picture(dds);
        if (files.TryAdd(path, dds))
        {
            if (isPiece && Interlocked.Increment(ref pictures) > GroundBaker.MostRows)
                throw new GameFileException(GroundBaker.TooManyPieces);
            if (Interlocked.Add(ref bytes, dds.Length) > GroundBaker.MostBytes)
                throw new GameFileException($"The painted ground would need more than {GroundBaker.MostBytes >> 20} MB of pictures.");
        }
        return path;
    }

    public string AddTable(IReadOnlyList<PieceRow> rows)
    {
        var pieces = rows.Select((row, i) => ($"Puzzle{i}", (IReadOnlyList<string>)row.Frames));
        var water = rows.Index().Where(r => r.Item.Water is not null)
            .Select(r => (WaterMarks.KeyOf(r.Index), (IReadOnlyList<string>)[r.Item.Water!]));
        byte[] json = AniTable.Write(pieces.Concat(water), TableForm.Json);
        string path = OwnFiles.Table(json);
        files[path] = json;
        return OwnFiles.InMaps(path);
    }

    public BakedGround Done(byte[] ground)
    {
        string path = OwnFiles.Ground(ground);
        files[path] = ground;
        return new(path, files.ToImmutableDictionary());
    }
}
