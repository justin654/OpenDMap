using OpenDMap.Formats;

namespace OpenDMap.App;

internal static class Problems
{
    /// <summary>
    /// The user is told: a file problem, also in work on several threads, and work that was stopped or whose files were closed.
    /// </summary>
    public static bool ForUser(Exception e) =>
        FileProblems.Is(e) || e is ObjectDisposedException or OperationCanceledException or AggregateException;
}
