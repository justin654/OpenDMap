using OpenDMap.Client;

namespace OpenDMap.Tests;

/// <summary>A client whose files can be made to fail.</summary>
internal sealed class FailingFiles(GameFiles below) : GameFiles
{
    /// <summary>Gives the error for a path or a table, or null if it can be read.</summary>
    public volatile Func<string, Exception?> Fail = _ => null;
    public int Reads;

    private void Try(string path)
    {
        if (Fail(path) is { } error)
            throw error;
    }

    public override bool Has(string path) => below.Has(path);
    public override byte[]? Read(string path)
    {
        Interlocked.Increment(ref Reads);
        Try(path);
        return below.Read(path);
    }
    public override byte[]? ReadStart(string path, int length)
    {
        Try(path);
        return below.ReadStart(path, length);
    }
    public override string[]? Frames(string table, string key)
    {
        Try(table);
        return below.Frames(table, key);
    }
}
