namespace OpenDMap.Formats;

/// <summary>A file that doesn't follow its format. The message says which file and what was wrong.</summary>
public sealed class GameFileException(string message) : Exception(message);
