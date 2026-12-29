using System.IO.Compression;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Writes a plan's files with the client's paths. If it fails or is stopped, what it wrote is taken away again.</summary>
public static class Exporter
{
    /// <summary>Only into an empty or new folder, so that nothing is overwritten.</summary>
    public static void ToFolder(FilePlan plan, string folder, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        Check(plan);
        bool wasThere = Directory.Exists(folder);
        if (wasThere && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new GameFileException($"{folder} is not empty. Choose an empty folder.");
        var written = new List<string>();
        Write(() => All(plan, progress, stop, (path, data) =>
        {
            string full = SafeFiles.Inside(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            written.Add(full);
            File.WriteAllBytes(full, data);
        }), () =>
        {
            written.ForEach(SafeFiles.TryDelete);
            if (!Directory.Exists(folder))
                return;
            foreach (string made in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                SafeFiles.TryDeleteEmptyFolder(made);
            if (!wasThere)
                SafeFiles.TryDeleteEmptyFolder(folder);
        });
    }

    /// <summary>Written beside the file first, so an older ZIP is only replaced by a whole one.</summary>
    public static void ToZip(FilePlan plan, string file, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        Check(plan);
        Beside(file, half =>
        {
            using var stream = File.Create(half);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            All(plan, progress, stop, (path, data) =>
            {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(data);
            });
        });
    }

    /// <summary>The plain .DMap alone. A server needs only the cells, so the paint is left out.</summary>
    public static void ToServer(MapProject project, MapState state, string file)
    {
        byte[] map;
        try
        {
            map = project.MapBytes(state);
        }
        catch (InvalidOperationException)
        {
            throw new GameFileException(Planner.CouldNotWrite);
        }
        Beside(file, half => File.WriteAllBytes(half, map));
    }

    private static void Beside(string file, Action<string> write)
    {
        string half = file + ".tmp";
        Write(() =>
        {
            write(half);
            File.Move(half, file, true);
        }, () => SafeFiles.TryDelete(half));
    }

    private static void Write(Action write, Action takeAway)
    {
        try
        {
            write();
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is OperationCanceledException)
        {
            takeAway();
            if (e is OperationCanceledException)
                throw;
            throw new GameFileException($"The export could not be written. {e.Message}");
        }
    }

    private static void All(FilePlan plan, IProgress<double>? progress, CancellationToken stop, Action<string, byte[]> write)
    {
        long all = plan.Files.Sum(f => (long)f.New.Length), done = 0;
        foreach (var file in plan.Files)
        {
            stop.ThrowIfCancellationRequested();
            write(file.Path, file.New);
            progress?.Report((double)(done += file.New.Length) / Math.Max(1, all));
        }
    }

    private static void Check(FilePlan plan)
    {
        if (plan.Blockers.Length > 0)
            throw new GameFileException(plan.Blockers[0]);
        foreach (var file in plan.Files)
            SafeFiles.Inside(Path.GetTempPath(), file.Path);
    }
}
