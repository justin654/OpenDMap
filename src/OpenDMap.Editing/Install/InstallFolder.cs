using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The client's folder as an install works with it: what is there, whether it can be written, and the kept old files.</summary>
internal sealed class InstallFolder(GameClient client)
{
    /// <summary>Behind the name of a new file until it is moved over the old one.</summary>
    public const string Half = ".opendmap-new";

    private InstallStore? opened;
    public InstallStore Store => opened ??= new(client.Root, AfterStep);

    public Action<string> AfterStep { get; set; } = _ => { };
    public Func<long?> FreeSpace { get; set; } = () => SafeFiles.FreeSpace(client.Root);
    public int AtOnce { get; set; } = 8;

    /// <summary>Null if the folder can be written to.</summary>
    public string? NoAccess()
    {
        try
        {
            foreach (string folder in (string[])["", "ini", "map", "map/map", "map/puzzle", "map/puzzlesave", "ani", "data/map/puzzle"])
                if (Path.Combine(client.Root, folder) is var full && Directory.Exists(full))
                    using (new FileStream(Path.Combine(full, $"opendmap-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 1, FileOptions.DeleteOnClose))
                    {
                    }
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return Installer.AccessDenied;
        }
        catch (IOException e)
        {
            return $"OpenDMap can't write into this folder: {e.Message}";
        }
    }

    public byte[]? Present(string path)
    {
        try
        {
            return File.Exists(Store.Target(path)) ? SafeFiles.Read(Store.Target(path)) : null;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            throw new GameFileException($"{path} can't be read now. {e.Message}");
        }
    }

    /// <summary>Why these files can't be written now.</summary>
    public IEnumerable<string> InTheWay(IEnumerable<string> paths, long bytes)
    {
        foreach (string name in SafeFiles.RunningFrom(client.Root))
            yield return $"Close the game first: {name} is running from this folder.";
        foreach (string path in paths)
            if (SafeFiles.Locked(Store.Target(path)) is { } reason)
                yield return $"{path} {reason}";
        if (FreeSpace() is { } free && free < bytes + (1 << 20))
            yield return $"There is too little space on the disk: {bytes / (1 << 20) + 1} MB are needed.";
    }

    /// <summary>Several files of one role at once: no file ever names one that isn't there yet.</summary>
    public void Each<T>(IEnumerable<T> files, Func<T, FileRole> role, Action<T> work, CancellationToken stop = default)
    {
        foreach (var some in files.GroupBy(role))
            ParallelWork.Run(some, AtOnce, work, stop);
    }

    /// <summary>If the list can't be read just then, the message about the install matters more.</summary>
    public void LookAgain()
    {
        try
        {
            SafeFiles.Retry(client.Refresh);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // the next plan looks again anyway
        }
    }
}
