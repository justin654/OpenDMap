using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>Autosaves in a folder of the test.</summary>
public abstract class AutosaveTestBase : ProjectTestBase
{
    protected string Saves => Directory.CreateDirectory(PathOf("autosave")).FullName;
    protected string[] Copies => Directory.GetFiles(Saves, "*.odmap");
    /// <summary>Without its clock: the tests say when it looks, in milliseconds.</summary>
    protected Autosave New(string? folder = null, Action<string>? step = null) =>
        new(folder ?? Saves) { Every = Timeout.InfiniteTimeSpan, Clock = () => 0, Step = step };

    /// <summary>Looks twice, so that whatever is unsaved is written.</summary>
    protected static void Settle(Autosave autosave, long at)
    {
        autosave.SaveDue(at);
        autosave.SaveDue(at + 5000);
    }
}
