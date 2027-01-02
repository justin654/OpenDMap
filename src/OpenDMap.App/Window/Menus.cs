namespace OpenDMap.App;

/// <summary>What stands in each menu of the window, and in which order. "-" is a line.</summary>
internal static class Menus
{
    /// <summary>Nested submenus inside top-level menus, keeping top-level dropdowns compact and domain-pure.</summary>
    public static readonly IReadOnlyDictionary<(string Menu, string Submenu), string[]> Submenus =
        new Dictionary<(string, string), string[]>
        {
            [("Edit", "Transform")] =
            [
                "Transform…",
                "-", "Flip horizontal", "Flip vertical", "Rotate 90°",
            ],
            [("Map", "Backgrounds")] =
            [
                "Add background…",
                "-", "Change background…", "Move background up", "Move background down", "Delete background",
            ],
            [("Map", "Presets")] =
            [
                "Make preset…", "Auto-find kits…",
                "-", "Import presets…", "Export presets…",
            ],
            [("View", "Map layers")] =
            [
                "Backgrounds", "Ground", "Water", "Lying objects", "Standing objects and scenes",
                "-", "Exits", "Effects", "Sounds", "Regions",
            ],
        };

    /// <summary>
    /// The entries are the names of acts or submenus; three dots say that a dialog comes. Acts with the same name stand below each other,
    /// and only the one that fits the tool is shown.
    /// </summary>
    public static readonly (string Name, string[] Entries)[] All =
    [
        ("File",
        [
            "New map…", "Copy under a new number…",
            "-", "Open a client folder…", "Recent clients", "Open project…", "Recent projects", "Bring back unsaved work…",
            "-", "Save", "Save as…",
            "-", "Import pictures…",
            "-", "Export…", "Export for a server…", "Export picture…",
            "-", "Install…", "Installs…",
            "-", "Exit",
        ]),
        ("Edit",
        [
            "Undo", "Redo",
            "-", "Cut", "Copy", "Paste", "Duplicate", "Delete", "Select all",
            "-", "Transform",
            "-", "Copy cell",
            "-", "Find",
        ]),
        ("Map",
        [
            "Check", "Missing",
            "-", "Take map's water", "Block where there is no ground",
            "-", "Backgrounds", "Presets", "Make scene…",
            "-", "Server spawns…", "Map & music regions…", "Portal graph…",
        ]),
        ("Tools",
        [
            "Move view", "Select", "Place",
            "-", "Paint", "Water", "Blocked cells", "Heights", "Ground types",
            "-", "Place an exit", "Symmetry",
            "-", "Brush", "Area", "Fill", "Line", "Path", "Room", "Stamp", "Scatter", "Set", "Block", "Fine", "Raise", "Ground", "Squares", "Erase", "Block mask", "Lower", "Cells", "Cell flag 0x04", "Things", "Spline", "Stochastic",
            "-", "MCP server…",
        ]),
        ("View",
        [
            "Zoom in", "Zoom out", "Whole map", "True size", "Go to a cell",
            "-", "Grid", "Blocked", "Cell flags", "Heights", "Ground types", "Jump reachability",
            "-", "Map layers",
            "-", "Animate", "Play sounds",
        ]),
        ("Window",
        [
            "Paint", "Objects", "Cells", "Reset workspace",
            "-", "Small map", "Properties", "Layers", "History", "Textures", "Library", "Maps",
            "-", "Browser", "Only the map",
        ]),
        ("Help", ["Guide", "About"]),
    ];

    /// <summary>Every leaf act entry in <paramref name="menuName"/>, flattening submenus.</summary>
    public static IEnumerable<string> LeafEntries(string menuName)
    {
        var entries = All.Single(m => m.Name == menuName).Entries;
        foreach (string entry in entries)
        {
            if (entry == "-")
                continue;
            if (Submenus.TryGetValue((menuName, entry), out var sub))
            {
                foreach (string child in sub)
                    if (child != "-")
                        yield return child;
            }
            else
            {
                yield return entry;
            }
        }
    }

    /// <summary>Finds which top-level menu (and optional submenu) holds <paramref name="entry"/>.</summary>
    public static (string Menu, string? Submenu) Find(string entry)
    {
        foreach (var (name, entries) in All)
        {
            if (entries.Contains(entry) && !Submenus.ContainsKey((name, entry)))
                return (name, null);
            foreach (string top in entries)
                if (Submenus.TryGetValue((name, top), out var sub) && sub.Contains(entry))
                    return (name, top);
        }
        throw new InvalidOperationException($"No menu entry named '{entry}'.");
    }

    /// <summary>What the entry for this act says.</summary>
    public static string TextOf(Act act) =>
        All.SelectMany(m => LeafEntries(m.Name)).First(e => e.TrimEnd('…') == act.Name);
}
