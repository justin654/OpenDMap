using System.Collections.Concurrent;
using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The files made for a painted ground so far. Counts while they grow, so that too much stops early.</summary>
internal sealed class BakedFiles
{
    private readonly ConcurrentDictionary<string, byte[]> files = new();
    private long bytes;
    private int pictures;

    public string AddPicture(byte[] dds)
    {
        string path = OwnFiles.Picture(dds);
        if (files.TryAdd(path, dds))
        {
            if (Interlocked.Increment(ref pictures) > GroundBaker.MostRows)
                throw new GameFileException(GroundBaker.TooManyPieces);
            if (Interlocked.Add(ref bytes, dds.Length) > GroundBaker.MostBytes)
                throw new GameFileException($"The painted ground would need more than {GroundBaker.MostBytes >> 20} MB of pictures.");
        }
        return path;
    }

    public string AddTable(IEnumerable<string[]> rows)
    {
        byte[] json = AniTable.Write(rows.Select((frames, i) => ($"Puzzle{i}", (IReadOnlyList<string>)frames)), TableForm.Json);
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
