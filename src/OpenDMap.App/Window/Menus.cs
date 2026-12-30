namespace OpenDMap.App;

/// <summary>What stands in each menu of the window, and in which order. "-" is a line.</summary>
internal static class Menus
{
    /// <summary>
    /// The entries are the names of acts; three dots say that a dialog comes. Acts with the same name stand below each other, and
    /// only the one that fits the tool is shown.
    /// </summary>
    public static readonly (string Name, string[] Entries)[] All =
    [
        ("File",
        [
            "New map…", "Copy under a new number…", "Open a client folder…", "Recent clients", "Open project…",
            "Bring back unsaved work…",
            "-", "Save", "Save as…",
            "-", "Import pictures…",
            "-", "Export…", "Export for a server…", "Install…", "Installs…",
            "-", "Exit",
        ]),
        ("Edit",
        [
            "Undo", "Redo",
            "-", "Cut", "Copy", "Paste", "Duplicate", "Delete", "Select all",
            "-", "Find",
        ]),
        ("Map",
        [
            "Check", "Missing", "Go to a cell",
            "-", "Add background…", "Change background…", "Move background up", "Move background down", "Delete background",
            "-", "Take map's water", "Block where there is no ground",
        ]),
        ("Tools",
        [
            "Move view", "Select", "Place",
            "-", "Paint", "Water", "Blocked cells", "Heights", "Ground types",
            "-", "Place an exit",
            "-", "Brush", "Area", "Fill", "Stamp", "Fine", "Block", "Squares", "Ground", "Cells", "Things", "Set", "Raise", "Lower",
        ]),
        ("View",
        [
            "Zoom in", "Zoom out", "Whole map", "True size",
            "-", "Exits", "Effects", "Sounds", "Grid", "Blocked", "Heights", "Ground types", "Standing objects and scenes",
            "Lying objects", "Water", "Ground", "Backgrounds",
            "-", "Animate",
        ]),
        ("Window",
        [
            "Paint", "Objects", "Cells", "Reset workspace",
            "-", "Small map", "Properties", "Layers", "History", "Textures", "Library", "Maps",
            "-", "Browser", "Only the map",
        ]),
        ("Help", ["Guide", "About"]),
    ];

    /// <summary>What the entry for this act says.</summary>
    public static string TextOf(Act act) => All.SelectMany(m => m.Entries).First(e => e.TrimEnd('…') == act.Name);
}
