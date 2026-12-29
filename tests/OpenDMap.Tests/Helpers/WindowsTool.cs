using System.Diagnostics;

namespace OpenDMap.Tests;

/// <summary>Links and rights, which only the tools of Windows can make.</summary>
internal static class WindowsTool
{
    /// <param name="kind">/H: a hard link, /J: a folder that is really another.</param>
    public static void Link(string kind, string from, string to) =>
        Run("cmd", "/c", "mklink", kind, Path.GetFullPath(from), Path.GetFullPath(to));

    public static void Lock(string folder) => Run("icacls", folder, "/deny", $"{Me}:(WD,AD)");
    public static void Unlock(string folder) => Run("icacls", folder, "/remove:d", Me);

    private static string Me => $"{Environment.UserDomainName}\\{Environment.UserName}";

    private static void Run(string tool, params string[] arguments)
    {
        using var run = Process.Start(new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
    }
}
