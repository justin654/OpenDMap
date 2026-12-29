using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>What a check may have found, for the windows that show it.</summary>
internal static class Findings
{
    public static readonly Task<IReadOnlyList<Finding>> None = Task.FromResult<IReadOnlyList<Finding>>([]);

    public static readonly Finding[] Some =
    [
        new(Severity.Problem, "The exit lies outside the map.", (40, 3), 7, false),
        new(Severity.Problem, "The picture Gone of ani/test.ani is missing. (381 times)", (5, 5), 8, true),
        new(Severity.Hint,
            "The ground jumps by 40 between two free cells that lie side by side, which is more than any slope on the game's own maps has.",
            (9, 9), null, false),
        new(Severity.Hint, "The sound sound/none.wav is missing.", null, 9, true),
    ];
}
