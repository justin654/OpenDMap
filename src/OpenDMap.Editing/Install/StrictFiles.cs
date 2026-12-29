using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Remembers that a file could not be read because another program holds it: nothing may be written or deleted because of that.
/// </summary>
internal sealed class StrictFiles(GameFiles files) : GameFiles
{
    private volatile Exception? inUse;

    public override bool Has(string path) => files.Has(path);
    public override byte[]? Read(string path) => Try(() => files.Read(path));
    public override byte[]? ReadStart(string path, int length) => Try(() => files.ReadStart(path, length));
    public override string[]? Frames(string table, string key) => files.Frames(table, key);

    private byte[]? Try(Func<byte[]?> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            inUse = e;
            throw;
        }
    }

    public void ThrowIfOneWasInUse()
    {
        if (inUse is { } why)
            throw new IOException(why.Message, why);
    }
}
