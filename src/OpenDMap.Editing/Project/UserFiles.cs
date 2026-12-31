using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static class UserFiles
{
    /// <summary>
    /// Whole or not at all: written beside its place as .tmp, read back, and only then renamed over the old one. The .tmp stays open until
    /// then, so of two editors that save the same file at once one is refused.
    /// </summary>
    public static void Replace(string path, ReadOnlySpan<byte> data, Action<string>? step = null)
    {
        string temporary = path + ".tmp";
        var file = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, bufferSize: 0);
        bool moved = false;
        try
        {
            step?.Invoke("made");
            file.Write(data);
            file.Flush(flushToDisk: true);
            step?.Invoke("written");
            byte[] again = new byte[Math.Min(data.Length, 1 << 20)];
            file.Position = 0;
            for (var left = data; left.Length > 0;)
            {
                var part = again.AsSpan(0, Math.Min(left.Length, again.Length));
                file.ReadExactly(part);
                if (!left.StartsWith(part))
                    throw new IOException("what was written could not be read back");
                left = left[part.Length..];
            }
            step?.Invoke("checked");
            File.Move(temporary, path, overwrite: true);
            moved = true;
            step?.Invoke("moved");
        }
        finally
        {
            file.Dispose();
            if (!moved)
                TryDelete(temporary);
        }
    }

    /// <summary>Atomically writes <paramref name="data"/> to <paramref name="path"/>, translating any OS disk/lock error into a clear <see cref="GameFileException"/>.</summary>
    public static void SaveAtomic(string path, ReadOnlySpan<byte> data)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            Replace(path, data);
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is ArgumentException or NotSupportedException)
        {
            throw new GameFileException($"{Path.GetFileName(path)} could not be saved: {Why(e)}.");
        }
    }

    /// <summary>True if the file is gone.</summary>
    public static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return false;
        }
    }

    /// <summary>Why a file couldn't be read or written, in words that fit behind a colon.</summary>
    public static string Why(Exception e) => e switch
    {
        FileNotFoundException => "the file isn't there",
        DirectoryNotFoundException => "the folder isn't there",
        UnauthorizedAccessException => "it is read-only, open in another program, or Windows doesn't allow it",
        IOException => (e.HResult & 0xFFFF) switch // Windows' own numbers
        {
            0x70 or 0x27 => "the disk is full",
            0x13 => "the disk is read-only",
            0x20 or 0x21 => "another program is using the file",
            _ => e.Message.TrimEnd('.'),
        },
        _ => e.Message.TrimEnd('.'),
    };
}
