using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Puts all acts of the window into its list, with their menus, names, keys and buttons.</summary>
internal sealed class WindowActs
{
    private readonly MainWindow window;
    private readonly ActList acts;
    private readonly Act history;

    public WindowActs(MainWindow window, ActList acts)
    {
        this.window = window;
        this.acts = acts;
        AddTools();
        AddStrips();
        acts.Add(window.UndoButton, "Edit", "Undo", () => NoEdit() ?? (Editor.UndoName is null ? "Nothing to undo" : null),
            window.Edits.Undo, "Ctrl+Z", now: () => window.Open?.Editor.UndoName is { } step ? $"Undo {step}" : null);
        acts.Add(window.RedoButton, "Edit", "Redo", () => NoEdit() ?? (Editor.RedoName is null ? "Nothing to redo" : null),
            window.Edits.Redo, "Ctrl+Y Ctrl+Shift+Z", now: () => window.Open?.Editor.RedoName is { } step ? $"Redo {step}" : null);
        (ForThings, SelectAll) = AddEdits();
        MakePreset = AddFiles();
        CopyCell = AddView();
        history = AddHistory();
        AddWorkspaces();
        window.MenuBar.Home = window.View;
        window.MenuBar.Used += acts.Use;
        window.MenuBar.Fill([.. acts.All.Where(a => a != history), .. OnlyInMenus()]);
    }

    /// <summary>Cut, Copy, Duplicate and Delete.</summary>
    public Act[] ForThings { get; }
    public Act SelectAll { get; }
    public Act CopyCell { get; }
    public Act MakePreset { get; }
    public Act MakeScene { get; private set; } = null!;
    public Act Transform { get; private set; } = null!;
    public Act FlipHorizontal { get; private set; } = null!;
    public Act FlipVertical { get; private set; } = null!;
    public Act Rotate90 { get; private set; } = null!;
    public Act JumpReach { get; private set; } = null!;
    public Act ServerSpawns { get; private set; } = null!;
    public Act PortalGraph { get; private set; } = null!;

    private MapEditor Editor => window.Open!.Editor;

    private string? NoMap() => window.Open is null ? ActList.NoMap : null;
    private string? Busy() => window.Commands.Busy || window.Projects.Loading ? ActList.StillBusy : null;
    /// <summary>For opening another client, which also stops a map that is still loading.</summary>
    private string? NoOther() => window.Commands.Busy ? ActList.StillBusy : null;
    private string? NoClient() => Busy() ?? (window.Client is null ? "No client folder open" : null);
    private string? NoOpenMap() => Busy() ?? NoMap();
    /// <summary>For what changes the map at once: unlike a command it may come while another map is still loading.</summary>
    private string? NoEdit() => NoMap() ?? (window.Slow.Runs ? ActList.StillBusy : null);
    private string? NoSelection() => NoEdit() ?? (Editor.Selection.IsEmpty ? "Nothing selected" : null);
    private string? NoThings() => NoSelection() ?? (window.Open!.Tools.ForThings ? null : "Choose Select first");
    private string? NoClip() => NoEdit() ?? (window.Edits.HasClip ? null : "Nothing copied");

    private void AddTools()
    {
        foreach (var (button, icon, name, kind, key) in window.ToolChoice.All)
            Tool(button, icon, name, () => window.ToolChoice.TakeByHand(kind, button == window.WaterButton), key);
        Tool(window.ExitButton, Icons.Exit, "Place an exit", window.ToolChoice.PlaceExits, "X");
        acts.Add(window.SymmetryButton, "Tools", "Symmetry", NoEdit, window.Extras.CycleSymmetry, "Ctrl+Shift+Y",
            isOn: () => window.Extras.Symmetry != SymmetryMode.Off);
        Command(null, "Tools", "MCP server", Busy, window.OpenMcpDialog, "Ctrl+Alt+M");

        void Tool(ToggleButton button, Geometry icon, string name, Action take, string key)
        {
            button.Content = new Panel { Children = { new Icon { Data = icon, Side = 20 }, new TextBlock { Text = key } } };
            acts.Add(button, "Tools", name, NoEdit, take, key);
        }
    }

    /// <summary>The number keys mean something else with each tool.</summary>
    private void AddStrips()
    {
        var (cells, paint, place) = (window.CellOptions, window.PaintOptions, window.PlaceOptions);
        foreach (var (button, shape) in cells.Shapes)
            Number(button, $"{shape}", () => window.Open?.Tools.Kind >= ToolKind.Blocked, () => cells.Choose(shape), 1 + (int)shape);
        Number(cells.Erase, "Erase", () => window.Open?.Tools.Kind is ToolKind.Blocked or ToolKind.GroundTypes, cells.SwitchErase, 4,
            () => cells.EraseMode);
        foreach (var (button, mode) in cells.Modes)
            Number(button, $"{mode}", () => window.Open?.Tools.Kind == ToolKind.Heights, () => cells.Choose(mode), 4 + (int)mode);
        foreach (var (button, shape) in paint.Shapes)
            Number(button, $"{shape}", Paints, () => paint.Choose(shape), shape == PaintShape.Spline ? 8 : 1 + (int)shape);
        Number(paint.Erase, "Erase", () => Paints() && !paint.IsStamp, paint.SwitchErase, 7, () => paint.EraseMode);
        foreach (var (button, shape) in place.Shapes)
            Number(button, $"{shape}", PlacesKit, () => place.Choose(shape), 1 + (int)shape);
        Number(place.Scatter, "Scatter", CanScatter, place.ToggleScatter, 4, () => place.Scatter.IsChecked == true);
        Number(place.Blocks, "Block", PlacesBlockable, () => place.Blocks.IsChecked = place.Blocks.IsChecked != true, 5,
            () => place.Blocks.IsChecked == true);
        Number(paint.Fine, "Fine", () => Paints() && paint.HasFine, paint.SwitchFine, 5, () => paint.Fine.IsChecked == true);
        Tick(paint.Ground, 5);
        Tick(paint.Cells, 6);
        Tick(paint.Things, 7);
        Number(paint.Blocks, "Block", () => Paints() && paint.HasBlocks, () => paint.Blocks.IsChecked = paint.Blocks.IsChecked != true, 5,
            () => paint.Blocks.IsChecked == true, () => paint.WhyNotBlock);
        Number(paint.Squares, "Squares", () => Paints() && paint.HasSquares,
            () => paint.Squares.IsChecked = paint.Squares.IsChecked != true, 6,
            () => paint.Squares.IsChecked == true, () => paint.WhyNotSquares);

        bool Paints() => window.Open?.Tools.Kind == ToolKind.Paint;
        bool CanScatter() => window.Open?.Tools is { Kind: ToolKind.Place, Place.CanScatter: true };
        bool PlacesBlockable() => window.Open?.Tools is { Kind: ToolKind.Place } t && (t.Place.Preset is not null || t.Place.IsScattering);
        bool PlacesKit() => window.Open?.Tools is { Kind: ToolKind.Place, Place.IsKit: true };
        void Tick(CheckBox box, int key) =>
            Number(box, (string)box.Content!, () => Paints() && paint.HasTicks, () => box.IsChecked = box.IsChecked != true, key,
                () => box.IsChecked == true);
        void Number(Control control, string name, Func<bool> fits, Action action, int key, Func<bool>? isOn = null,
            Func<string?>? whyNot = null) =>
            acts.Add(control, "Tools", name, () => !fits() ? "" : window.Slow.Runs ? ActList.StillBusy : whyNot?.Invoke(), action,
                $"D{key} NumPad{key}", isOn: isOn);
    }

    private (Act[] ForThings, Act SelectAll) AddEdits()
    {
        var edits = window.Edits;
        var cut = acts.Add(window.CutButton, "Edit", "Cut", NoThings, () => edits.Copy(cut: true), "Ctrl+X");
        var copy = acts.Add(window.CopyButton, "Edit", "Copy", NoSelection, () => edits.Copy(cut: false), "Ctrl+C");
        acts.Add(window.PasteButton, "Edit", "Paste", NoClip, () => edits.Paste(window.View.Mouse ?? window.View.Middle), "Ctrl+V");
        var duplicate = acts.Add(window.DuplicateButton, "Edit", "Duplicate", NoThings, edits.Duplicate, "Ctrl+D");
        var delete = acts.Add(window.DeleteButton, "Edit", "Delete", NoThings, () => window.Open!.Tools.Delete(), "Delete",
            notInLists: true);
        var all = acts.Add(window.AllButton, "Edit", "Select all", NoEdit, edits.SelectAll, "Ctrl+A");
        Transform = acts.Add(window.TransformButton, "Edit", "Transform", window.Extras.WhyNotTransform,
            () => window.Commands.Run(window.Extras.OpenTransformDialog), "Ctrl+T", inText: true);
        FlipHorizontal = acts.Add(window.FlipHorizontalButton, "Edit", "Flip horizontal", window.Extras.WhyNotTransform,
            () => window.Commands.Run(window.Extras.FlipHorizontal), "Ctrl+Shift+H", inText: true);
        FlipVertical = acts.Add(window.FlipVerticalButton, "Edit", "Flip vertical", window.Extras.WhyNotTransform,
            () => window.Commands.Run(window.Extras.FlipVertical), "Ctrl+Shift+V", inText: true);
        Rotate90 = acts.Add(window.RotateButton, "Edit", "Rotate 90°", window.Extras.WhyNotTransform,
            () => window.Commands.Run(window.Extras.RotateClockwise), "Ctrl+R", inText: true);
        return ([cut, copy, duplicate, delete], all);
    }

    private Act AddFiles()
    {
        var (projects, installing) = (window.Projects, window.Installing);
        Command(null, "File", "New map", NoClient, projects.New, "Ctrl+N");
        Command(null, "File", "Copy under a new number", NoOpenMap, projects.Copy, "Ctrl+Shift+N");
        Command(window.OpenButton, "File", "Open a client folder", NoOther, window.Clients.Pick, "Ctrl+Shift+O", evenLoading: true);
        Command(null, "File", "Open project", NoClient, projects.OpenFile, "Ctrl+O");
        Command(null, "File", "Bring back unsaved work", () => NoClient() ?? (projects.AnyLost ? null : "Nothing to bring back"),
            () => projects.OfferLost(again: true), "Ctrl+Shift+B");
        Command(null, "File", "Save", NoOpenMap, () => projects.Save(elsewhere: false), "Ctrl+S");
        Command(null, "File", "Save as", NoOpenMap, () => projects.Save(elsewhere: true), "Ctrl+Shift+S");
        Command(null, "File", "Import pictures", NoOpenMap, () => window.Importing.Pick(), "Ctrl+P");
        Command(window.ExportButton, "File", "Export", NoOpenMap, installing.Export, "Ctrl+E");
        Command(null, "File", "Export for a server", NoOpenMap, installing.ExportForServer, "Ctrl+Shift+E");
        Command(null, "File", "Export picture", NoOpenMap, installing.ExportPicture, "Ctrl+Shift+P");
        Command(window.InstallButton, "File", "Install", NoOpenMap, installing.Install, "Ctrl+I");
        Command(null, "File", "Installs", NoClient, installing.ShowInstalls, "Ctrl+Shift+I");
        Command(null, "Map", "Check", NoOpenMap, installing.Check, "F8");
        Command(null, "Map", "Add background", NoOpenMap, window.Backgrounds.Add, "Ctrl+B"); // the panel has the button
        Command(null, "Map", "Block where there is no ground", NoOpenMap, window.Edits.BlockHoles, "Ctrl+K");
        var makePreset = acts.Add(window.MakePresetButton, "Map", "Make preset", NoClient,
            () => window.Commands.Run(window.Presets.Make), "Ctrl+Shift+K", inText: true);
        acts.Add(null, "Map", "Auto-find kits", NoClient, () => window.Commands.Run(window.Presets.AutoFind),
            "Ctrl+Alt+K", inText: true);
        MakeScene = acts.Add(window.MakeSceneButton, "Map", "Make scene", window.Extras.WhyNotMakeScene,
            () => window.Commands.Run(window.Extras.MakeScene), "Ctrl+Shift+L", inText: true);
        ServerSpawns = acts.Add(null, "Map", "Server spawns", NoOpenMap,
            () => window.Commands.Run(() => window.Extras.OpenServerPlanner()), "Ctrl+Shift+M", inText: true);
        PortalGraph = acts.Add(null, "Map", "Portal graph", NoOpenMap,
            () => window.Commands.Run(() => window.Extras.OpenPortalGraph()), "Ctrl+Shift+G", inText: true);
        JumpReach = acts.Add(window.MoveJump, "View", "Jump reachability", NoMap, () => window.Extras.ToggleJumpReach(), "Ctrl+J",
            inText: true, isOn: () => window.Extras.HasJumpOverlay);
        acts.Add(null, "Help", "Guide", () => null, () => window.Hint(GuidePage.Open()), "F1", inText: true);
        Command(null, "Help", "About", Busy, () => new AboutDialog().ShowDialog(window), "Shift+F1");
        return makePreset;
    }

    /// <summary>Its entry in the menu opens and closes the panel like those of the others; the key goes into it.</summary>
    private Act AddHistory()
    {
        foreach (var button in (Button[])[window.UndoButton, window.RedoButton])
            button.ContextRequested += (_, e) =>
            {
                Show();
                e.Handled = true;
            };
        return acts.Add(null, "Window", "History", () => null, Show, "Ctrl+H");

        void Show()
        {
            window.Finish();
            window.Workspaces.Reveal(PanelKind.History, open: true);
            window.History.TakeKeys();
        }
    }

    private void AddWorkspaces()
    {
        var panels = window.Workspaces;
        (ToggleButton Button, Workspace Workspace)[] all =
            [(window.PaintSpace, Workspace.Paint), (window.ObjectsSpace, Workspace.Objects), (window.CellsSpace, Workspace.Cells)];
        foreach (var (number, (button, workspace)) in all.Index())
            acts.Add(button, "Window", (string)button.Content!, () => null, () => Choose(workspace),
                $"Ctrl+D{number + 1} Ctrl+NumPad{number + 1}", inText: true, isOn: () => panels.Now == workspace);
        acts.Add(null, "Window", "Browser", () => panels.HasBottom ? null : "Nothing below", panels.SwitchBottom, "F9", inText: true,
            isOn: () => panels.BottomIsOpen);
        acts.Add(null, "Window", "Only the map", () => null, () =>
        {
            window.Finish();
            panels.OnlyMap = !panels.OnlyMap;
        }, "F11", inText: true, isOn: () => panels.OnlyMap);
        panels.Changed += Light;
        Light();

        void Light()
        {
            foreach (var (button, workspace) in all)
                button.IsChecked = workspace == panels.Now;
        }
        void Choose(Workspace workspace)
        {
            window.Finish();
            panels.Choose(workspace, window.ClientSize.Height);
            if (NoEdit() is null)
                window.ToolChoice.TakeFor(workspace);
        }
    }

    private void Command(Control? control, string menu, string name, Func<string?> whyNot, Func<Task> command, string keys,
        bool evenLoading = false) =>
        acts.Add(control, menu, name, whyNot, () => window.Commands.Run(command, evenLoading), keys, inText: true);

    /// <summary>What stands in the menus only, since no key does it everywhere.</summary>
    private IEnumerable<Act> OnlyInMenus() =>
    [
        new("File", "Recent clients", () => Recent().Any() ? null : "", () => { }, []) { Inside = Recent },
        new("File", "Recent projects", () => RecentProjects().Any() ? NoClient() : "", () => { }, []) { Inside = RecentProjects },
        new("File", "Exit", () => null, window.Close, []),
        new("Window", "Reset workspace", () => null, () =>
        {
            window.Finish();
            window.Workspaces.Reset(window.ClientSize.Height);
        }, []),
        .. window.Area.Panels.Select(p => new Act("Window", p.Title, () => null, () => window.Workspaces.Switch(p.Kind),
            p.Kind == PanelKind.History ? history.Keys : [])
        {
            IsOn = () => window.Workspaces.InFront(p.Kind),
        }),
        .. window.LayerPanel.Acts().Select(a => a with { WhyNot = () => NoOpenMap() ?? a.WhyNot() }),
        new("Map", "Take map's water", () => NoOpenMap() ?? window.Waters.WhyNotTake(), () => window.Commands.Run(window.Waters.Take), []),
        new("Map", "Import presets", Busy, () => window.Commands.Run(window.Presets.Import), []),
        new("Map", "Export presets", () => Busy() ?? (window.Presets.All.Count > 0 ? null : "No presets yet"),
            () => window.Commands.Run(() => window.Presets.Export()), []),
    ];

    private IEnumerable<Act> Recent() => window.Clients.Before.Select(folder => new Act("File", folder, NoOther,
        () => window.Commands.Run(() => window.Clients.OpenFolder(folder), evenLoading: true), []));

    private IEnumerable<Act> RecentProjects() => window.Projects.Before.Select(file => new Act("File", file, NoClient,
        () => window.Commands.Run(() => window.Projects.OpenPath(file)), []));

    private Act AddView()
    {
        var view = window.View;
        acts.Tie(window.MoveWhole, Zooming(window.WholeButton, "Whole map", view.ShowWhole, "Home"));
        acts.Tie(window.MoveTrueSize, Zooming(window.TrueSizeButton, "True size",
            () => view.CenterOn(view.Middle.X, view.Middle.Y, 1), "Ctrl+D0 Ctrl+NumPad0"));
        Zooming(window.Zooms.Out, "Zoom out", () => view.ZoomAtMiddle(0.8), "OemMinus Subtract Ctrl+OemMinus Ctrl+Subtract Shift+OemMinus");
        Zooming(window.Zooms.In, "Zoom in", () => view.ZoomAtMiddle(1.25), "OemPlus Add Ctrl+OemPlus Ctrl+Add Shift+OemPlus");
        acts.Add(window.GoBox, "View", "Go to a cell", NoMap, () =>
        {
            window.GoBox.Focus();
            window.GoBox.SelectAll();
        }, "Ctrl+G", inText: true);
        var copyCell = acts.Add(null, "Edit", "Copy cell", NoMap,
            () => window.Edits.CopyCell(window.View.Mouse ?? window.View.Middle), "Ctrl+Shift+C");
        acts.Add(window.Maps.Search, "Edit", "Find", () => window.Client is null ? "No client folder open" : null, () =>
        {
            var panel = window.Workspaces.ToFindIn(window.Open?.Tools.Kind);
            window.Workspaces.Reveal(panel, open: true);
            if (panel == PanelKind.Library)
                window.Things.Find();
            else if (panel == PanelKind.Textures)
                window.Textures.Find();
            else
                window.Maps.Find();
        }, "Ctrl+F", inText: true);
        acts.Add(window.MissingButton, "Map", "Missing", () => NoMap() ?? (window.MissingButton.IsVisible ? null : ""),
            window.Missing.ShowList, "Ctrl+M");

        // the letter of a tool with Shift shows what the tool changes
        Dictionary<MapLayers, string> keys = new()
        {
            [MapLayers.Grid] = "R", [MapLayers.Blocked] = "B", [MapLayers.Heights] = "E", [MapLayers.GroundTypes] = "G",
            [MapLayers.Water] = "W", [MapLayers.Ground] = "D2", [MapLayers.Lying] = "D3", [MapLayers.Standing] = "D4",
            [MapLayers.Exits] = "D6", [MapLayers.Effects] = "D7", [MapLayers.Sounds] = "D8",
        };
        foreach (var (eye, layer) in window.LayerPanel.Eyes)
        {
            var act = Layer(eye, (string)eye.Content!, layer, keys[layer]);
            if (layer == MapLayers.Grid)
                acts.Tie(window.MoveGrid, act);
        }
        Layer(null, "Backgrounds", MapLayers.Backgrounds, "D1");
        Switch(window.AnimateButton, "Animate", () =>
        {
            view.Moving = !view.Moving;
            if (view.Moving && window.Open?.State.Objects.Any(p => p.Thing is EffectObject) == true)
                window.Layers.Show(MapLayers.Effects);
            window.UpdateActs();
        }, "D5", () => view.Moving);
        Switch(window.SoundButton, "Play sounds", window.Sounds.Toggle, "D9", () => window.Sounds.Playing);
        return copyCell;

        Act Zooming(Control control, string name, Action action, string keys) =>
            acts.Add(control, "View", name, NoMap, action, keys, inDrag: true, notInLists: true);
        Act Layer(CheckBox? eye, string name, MapLayers layer, string key) =>
            Switch(eye, name, () =>
            {
                window.Layers.Switch(layer);
                window.UpdateActs();
            }, key, () => window.Layers.On.HasFlag(layer));
        Act Switch(Control? control, string name, Action action, string key, Func<bool> isOn) =>
            acts.Add(control, "View", name, () => null, action, "Shift+" + key, isOn: isOn);
    }
}
