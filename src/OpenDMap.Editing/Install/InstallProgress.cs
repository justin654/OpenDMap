namespace OpenDMap.Editing;

/// <summary>Each file counts the same, whatever its size. Most of an install is writing the new files; moving them takes no time.</summary>
internal sealed class InstallProgress(int files, IProgress<double>? progress)
{
    public const int WholeFile = 10, Written = 8, Moved = 1, Checked = WholeFile - Written - Moved;
    private int done;

    public void Add(int parts) =>
        progress?.Report(Math.Min(1, Interlocked.Add(ref done, parts) / ((double)files * WholeFile)));
}
