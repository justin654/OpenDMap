using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>What the undo list calls a change of things: "Move tree", "Delete 12 things".</summary>
public static class StepName
{
    public static string Of(string what, IEnumerable<MapThing> things)
    {
        MapThing[] all = [.. things];
        return $"{what} {(all is [var one] ? NameOf(one) : $"{all.Length} things")}";
    }

    public static string NameOf(MapThing thing) => LibraryItem.Of(thing) switch
    {
        { Kind: LibraryKind.Exit } => "exit",
        { } item => item.Title,
        _ => "",
    };
}
