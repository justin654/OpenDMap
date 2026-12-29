using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;

namespace OpenDMap.Formats;

/// <summary>A map packed as .7z: one .DMap file in the archive.</summary>
public static class PackedMap
{
    public static bool IsPacked(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]);

    public static byte[] Unpack(byte[] data, string name = "map") => Open(data, name, entry =>
    {
        using var stream = entry.OpenEntryStream();
        var result = new MemoryStream();
        stream.CopyTo(result);
        return result.ToArray();
    });

    /// <summary>An archive like the clients' own: LZMA, a plain list of files, one entry.</summary>
    public static byte[] Pack(byte[] map, string entryName)
    {
        var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.SevenZip,
            new SevenZipWriterOptions(CompressionType.LZMA) { CompressHeader = false }))
            writer.Write(entryName, new MemoryStream(map), DateTime.UtcNow);
        return stream.ToArray();
    }

    /// <summary>The name of the map's entry, so that a replaced archive can keep it.</summary>
    public static string? NameInside(byte[] archive) => Open(archive, "map", entry => entry.Key);

    /// <summary>Opens the map's entry: the first .dmap, or the first file if there is none.</summary>
    private static T Open<T>(byte[] data, string name, Func<SevenZipArchiveEntry, T> use)
    {
        try
        {
            using var archive = SevenZipArchive.OpenArchive(new MemoryStream(data));
            var files = archive.Entries.Where(e => !e.IsDirectory).Cast<SevenZipArchiveEntry>().ToList();
            var map = files.Find(e => (e.Key ?? "").EndsWith(".dmap", StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
            return use(map ?? throw new GameFileException($"{name}: the archive is empty."));
        }
        catch (SharpCompressException e)
        {
            throw new GameFileException($"{name}: the archive is damaged ({e.Message}).");
        }
    }
}
