namespace OpenDMap.Formats;

/// <summary>A file that holds many game files.</summary>
public interface IPackage : IDisposable
{
    int Count { get; }
    bool Contains(string path);
    byte[]? Read(string path);
}

internal static class PackageFile
{
    /// <summary>Fills the whole buffer, from any thread. Gives false if the file ends before.</summary>
    public static bool TryReadAt(this FileStream file, long offset, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            int count = RandomAccess.Read(file.SafeFileHandle, buffer, offset);
            if (count == 0)
                return false;
            offset += count;
            buffer = buffer[count..];
        }
        return true;
    }
}
