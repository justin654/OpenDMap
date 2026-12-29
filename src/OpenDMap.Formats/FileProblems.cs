namespace OpenDMap.Formats;

/// <summary>Which exceptions are the fault of a file. All others are mistakes in the program and must not be hidden.</summary>
public static class FileProblems
{
    /// <summary>The file is damaged, missing, locked or not ours.</summary>
    public static bool Is(Exception e) => e is GameFileException || OnDisk(e);

    /// <summary>The file can't be read or written now; its content may be fine.</summary>
    public static bool OnDisk(Exception e) => e is IOException or UnauthorizedAccessException;
}
