using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using OpenDMap.Formats;

namespace OpenDMap.Client;

/// <summary>Where the files of the game are read from. Any thread may use it.</summary>
public abstract class GameFiles
{
    private ConcurrentDictionary<string, (int Width, int Height)?> sizes = new();

    public abstract bool Has(string path);
    public abstract byte[]? Read(string path);
    /// <summary>The first bytes of a file; from a package it may give the whole file.</summary>
    public abstract byte[]? ReadStart(string path, int length);
    /// <summary>The pictures behind a name in a table, or null if the table or the name isn't there.</summary>
    public abstract string[]? Frames(string table, string key);

    /// <summary>A .msk only holds which pixels can be clicked; the picture lies beside it as .dds.</summary>
    public string? FindPicture(string path)
    {
        string dds = Path.ChangeExtension(path, ".dds");
        if (path.EndsWith(".msk", StringComparison.OrdinalIgnoreCase))
            return Has(dds) ? dds : null;
        return Has(path) ? path : Has(dds) ? dds : null;
    }

    public GroundFile? ReadGround(string path) => Read(path) is { } data ? GroundFile.Read(data, Path.GetFileName(path)) : null;
    public SceneFile? ReadScene(string path) => Read(path) is { } data ? SceneFile.Read(data, Path.GetFileName(path)) : null;

    /// <summary>From the picture's first bytes, and remembered. Null if it isn't there or can't be read.</summary>
    public virtual (int Width, int Height)? SizeOf(string picture)
    {
        string key = GameText.PathKey(picture);
        var known = sizes;
        if (known.TryGetValue(key, out var size))
            return size;
        try
        {
            size = FindPicture(key) is { } found && ReadStart(found, 1 << 12) is { } data ? SizeIn(data, found) : null;
        }
        catch (GameFileException)
        {
            size = null;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return null; // another program may hold it only for a moment, so this isn't remembered
        }
        known[key] = size;
        return size;
    }

    /// <summary>
    /// Throws the <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> if the picture is there and only can't be read
    /// now.
    /// </summary>
    public (int Width, int Height)? SizeOrWhyNot(string picture)
    {
        if (SizeOf(picture) is { } size)
            return size;
        if (FindPicture(picture) is { } there)
            ReadStart(there, 1);
        return SizeOf(picture);
    }

    private protected void ForgetSizes() => sizes = new();

    private static (int, int)? SizeIn(byte[] data, string name)
    {
        if (PictureReader.IsDds(data))
            return PictureReader.DdsSize(data, name);
        if (data.Length >= 24 && data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return PictureReader.Possible(BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)),
                BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)), name);
        return name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) && data.Length >= 18
            ? PictureReader.Possible(data[12] | data[13] << 8, data[14] | data[15] << 8, name) : null;
    }

    /// <summary>A picture table; its .json form wins over the .ani. A broken one counts as missing.</summary>
    private protected static AniTable? ReadTable(string path, Func<string, byte[]?> read)
    {
        try
        {
            if (read(Path.ChangeExtension(path, ".json")) is { } json)
                return AniTable.ReadJson(json);
            return read(path) is { } ani ? AniTable.ReadAni(ani) : null;
        }
        catch (Exception e) when (e is JsonException or GameFileException or InvalidOperationException) // the last: a frame isn't text
        {
            return null;
        }
    }
}
