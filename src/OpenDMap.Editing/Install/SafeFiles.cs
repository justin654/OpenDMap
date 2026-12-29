using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

internal static class SafeFiles
{
    public static string Inside(string root, string path)
    {
        if (path.Length == 0 || path.Contains(':')
            || path.Split('/', '\\').Any(part => part.Trim().TrimEnd('.').Length == 0 || part != part.TrimEnd('.', ' ')))
            throw new GameFileException($"\"{path}\" is not a path inside a client.");
        return Path.GetFullPath(Path.Combine(root, path));
    }

    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    /// <summary>A virus scanner or the like may hold a file for a moment.</summary>
    public static void Retry(Action action)
    {
        for (int tries = 1; ; tries++)
            try
            {
                action();
                return;
            }
            catch (Exception e) when (tries < 6 && FileProblems.OnDisk(e))
            {
                Thread.Sleep(40);
            }
    }

    public static byte[] Read(string file)
    {
        byte[] data = [];
        Retry(() => data = File.ReadAllBytes(file));
        return data;
    }

    /// <summary>Writes to the disk itself, not only to Windows' memory, and reads it back.</summary>
    public static void Write(string file, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Retry(() =>
        {
            using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.Write(data);
            stream.Flush(true);
        });
        if (!Read(file).AsSpan().SequenceEqual(data))
            throw new IOException($"{Path.GetFileName(file)} came back different from the disk.");
    }

    /// <summary>One step: whole or not at all. Hard links elsewhere keep the old file.</summary>
    public static void Move(string from, string to) => Retry(() => File.Move(from, to, true));
    public static void Delete(string file) => Retry(() => File.Delete(file));

    public static void TryDelete(string file)
    {
        try
        {
            if (File.Exists(file))
                Delete(file);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // a leftover
        }
    }

    public static void TryDeleteEmptyFolder(string folder)
    {
        try
        {
            if (new DirectoryInfo(folder) is { Exists: true, LinkTarget: null } && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // a leftover
        }
    }

    /// <summary>Why a file can't be replaced now, or null.</summary>
    public static string? Locked(string file)
    {
        if (!File.Exists(file))
            return null;
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly))
            return "is marked read-only.";
        try
        {
            Retry(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None).Dispose());
            return null;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return "is in use by another program.";
        }
    }

    public static long? FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is ArgumentException)
        {
            return null; // a network folder has no drive
        }
    }

    /// <summary>Names of the programs, other than this one, that were started from inside a folder.</summary>
    public static IReadOnlyList<string> RunningFrom(string folder)
    {
        string inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var names = new List<string>();
        foreach (var process in Process.GetProcesses())
            using (process)
                if (process.Id != Environment.ProcessId && FileOf(process) is { } file
                    && file.StartsWith(inside, StringComparison.OrdinalIgnoreCase))
                    names.Add(Path.GetFileName(file));
        return [.. names.Distinct()];
    }

    private static string? FileOf(Process process)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                return process.MainModule?.FileName;
            // Process.MainModule is refused for programs started as administrator, and the game often is
            nint handle = OpenProcess(0x1000, false, process.Id); // PROCESS_QUERY_LIMITED_INFORMATION
            if (handle == 0)
                return null;
            char[] name = new char[1024];
            int length = name.Length;
            bool found = QueryFullProcessImageName(handle, 0, name, ref length);
            CloseHandle(handle);
            return found ? new(name, 0, length) : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null; // it has just ended, or belongs to the system
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint process, int flags, [Out] char[] name, ref int length);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
