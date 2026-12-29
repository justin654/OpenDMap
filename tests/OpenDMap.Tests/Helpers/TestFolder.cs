using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>An empty temporary folder, gone after Dispose.</summary>
internal sealed class TestFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("opendmap-test").FullName;
    public string In(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>Of a whole folder, which a thread of the program or a virus scanner may still be reading.</summary>
    public static void Move(string from, string to) => SafeFiles.Retry(() => Directory.Move(from, to));

    public void Dispose() => SafeFiles.Retry(() => Directory.Delete(Path, true));
}
