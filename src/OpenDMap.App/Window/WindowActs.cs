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
    private static readonly Dictionary<MapLayers, string> LayerKeys = new()
    {
        [MapLayers.Grid] = "R", [MapLayers.Blocked] = "B", [MapLayers.CellFlags] = "F", [MapLayers.Heights] = "E", [MapLayers.GroundTypes] = "G",
        [MapLayers.Water] = "W", [MapLayers.Ground] = "D2", [MapLayers.Lying] = "D3", [MapLayers.Standing] = "D4",
        [MapLayers.Exits] = "D6", [MapLayers.Effects] = "D7", [MapLayers.Sounds] = "D8", [MapLayers.Regions] = "Z",
    };

    private readonly MainWindow window;
    private readonly ActList acts;
    private readonly Act history;

    public WindowActs(MainWindow window, ActList acts)
    {
        this.window = window;
        this.acts = acts;
        AddTools();
        AddCellStrip();
        AddPlaceStrip();
        AddPaintStrip();
        acts.Add(window.UndoButton, "Edit", "Undo", () => NoEdit() ?? (Editor.UndoName is null ? "Nothing to undo" : null),
            window.Edits.Undo, "Ctrl+Z", now: () => window.Open?.Editor.UndoName is { } step ? $"Undo {step}" : null);
        acts.Add(window.RedoButton, "Edit", "Redo", () => NoEdit() ?? (Editor.RedoName is null ? "Nothing to redo" : null),
            window.Edits.Redo, "Ctrl+Y Ctrl+Shift+Z", now: () => window.Open?.Editor.RedoName is { } step ? $"Redo {step}" : null);
        (ForThings, SelectAll, Transform, FlipHorizontal, FlipVertical, Rotate90) = AddEdits();
        (MakePreset, MakeScene, ServerSpawns, PortalGraph, JumpReach) = AddFiles();
        CopyCell = AddView();
        history = AddHistory();
        AddWorkspaces();
        window.MenuBar.Home = window.View;
        window.MenuBar.Used += acts.Use;
        window.MenuBar.Fill([.. acts.All.Where(a => a != history), .. OnlyInMenus()]);
    }

    public Act[] ForThings { get; }
    public Act SelectAll { get; }
    public Act CopyCell { get; }
    public Act MakePreset { get; }
    public Act MakeScene { get; }
    public Act Transform { get; }
    public Act FlipHorizontal { get; }
    public Act FlipVertical { get; }
    public Act Rotate90 { get; }
    public Act JumpReach { get; }
    public Act ServerSpawns { get; }
    public Act PortalGraph { get; }

    private MapEditor Editor => window.Open!.Editor;
    private string? NoMap() => window.Open is null ? ActList.NoMap : null;
    private string? Busy() => window.Commands.Busy || window.Projects.Loading ? ActList.StillBusy : null;
    private string? NoOther() => window.Commands.Busy ? ActList.StillBusy : null; // opening a client also stops a loading map
    private string? NoClient() => Busy() ?? (window.Client is null ? "No client folder open" : null);
    private string? NoOpenMap() => Busy() ?? NoMap();
    private string? NoEdit() => NoMap() ?? (window.Slow.Runs ? ActList.StillBusy : null); // allowed while another map loads
    private string? NoSelection() => NoEdit() ?? (Editor.Selection.IsEmpty ? "Nothing selected" : null);
    private string? NoThings() => NoSelection() ?? (window.Open!.Tools.ForThings ? null : "Choose Select first");
    private string? NoClip() => NoEdit() ?? (window.Edits.HasClip ? null : "Nothing copied");
    private bool Paints() => window.Open?.Tools.Kind == ToolKind.Paint;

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

    private void AddCellStrip()
    {
        var cells = window.CellOptions;
        foreach (var (button, shape) in cells.Shapes)
            Number(button, $"{shape}", () => window.Open?.Tools.Kind >= ToolKind.Blocked, () => cells.Choose(shape), 1 + (int)shape);
        Number(cells.Erase, "Erase", () => window.Open?.Tools.Kind is ToolKind.Blocked or ToolKind.GroundTypes, cells.SwitchErase, 4, () => cells.EraseMode);
        foreach (var (button, flag) in cells.Masks)
            Number(button, flag ? "Cell flag 0x04" : "Block mask", () => window.Open?.Tools.Kind == ToolKind.Blocked,
                () => cells.ChooseMask(flag), flag ? 6 : 5, () => cells.EditsFlag == flag);
        foreach (var (button, mode) in cells.Modes)
            Number(button, $"{mode}", () => window.Open?.Tools.Kind == ToolKind.Heights, () => cells.Choose(mode), 4 + (int)mode);
    }

    private void AddPlaceStrip()
    {
        var place = window.PlaceOptions;
        foreach (var (button, shape) in place.Shapes)
            Number(button, $"{shape}", () => window.Open?.Tools is { Kind: ToolKind.Place, Place.IsKit: true }, () => place.Choose(shape), 1 + (int)shape);
        Number(place.Scatter, "Scatter", () => window.Open?.Tools is { Kind: ToolKind.Place, Place.CanScatter: true },
            place.ToggleScatter, 4, () => place.Scatter.IsChecked == true);
        ToggleNumber(place.Blocks, "Block", () => window.Open?.Tools is { Kind: ToolKind.Place } t && (t.Place.Preset is not null || t.Place.IsScattering), 5);
    }

    private void AddPaintStrip()
    {
        var p = window.PaintOptions;
        foreach (var (button, shape) in p.Shapes)
            Number(button, $"{shape}", Paints, () => p.Choose(shape), shape == PaintShape.Spline ? 8 : 1 + (int)shape);
        Number(p.Erase, "Erase", () => Paints() && !p.IsStamp, p.SwitchErase, 7, () => p.EraseMode);
        Number(p.Fine, "Fine", () => Paints() && p.HasFine, p.SwitchFine, 5, () => p.Fine.IsChecked == true);
        foreach (var (box, key) in ((CheckBox, int)[])[(p.Ground, 5), (p.Cells, 6), (p.Things, 7)])
            ToggleNumber(box, (string)box.Content!, () => Paints() && p.HasTicks, key);
        ToggleNumber(p.Blocks, "Block", () => Paints() && p.HasBlocks, 5, () => p.WhyNotBlock);
        ToggleNumber(p.Squares, "Squares", () => Paints() && p.HasSquares, 6, () => p.WhyNotSquares);
        ToggleNumber(p.Stochastic, "Stochastic", () => Paints() && p.HasStochastic, 9, () => p.WhyNotStochastic,
            "Break up repeating 256px tile grid with a seamless 1024×1024 variation tile");
    }

    private void ToggleNumber(ToggleButton box, string name, Func<bool> fits, int key, Func<string?>? whyNot = null, string? detail = null) =>
        Number(box, name, fits, () => box.IsChecked = box.IsChecked != true, key, () => box.IsChecked == true, whyNot, detail);

    private void Number(Control control, string name, Func<bool> fits, Action action, int key, Func<bool>? isOn = null,
        Func<string?>? whyNot = null, string? detail = null) =>
        acts.Add(control, "Tools", name, () => !fits() ? "" : window.Slow.Runs ? ActList.StillBusy : whyNot?.Invoke(), action,
            $"D{key} NumPad{key}", isOn: isOn, detail: detail);

    private (Act[] ForThings, Act SelectAll, Act Transform, Act FlipH, Act FlipV, Act Rotate) AddEdits()
    {
        var (edits, extras) = (window.Edits, window.Extras);
        var cut = acts.Add(window.CutButton, "Edit", "Cut", NoThings, () => edits.Copy(cut: true), "Ctrl+X");
        var copy = acts.Add(window.CopyButton, "Edit", "Copy", NoSelection, () => edits.Copy(cut: false), "Ctrl+C");
        acts.Add(window.PasteButton, "Edit", "Paste", NoClip, () => edits.Paste(window.View.Mouse ?? window.View.Middle), "Ctrl+V");
        var dup = acts.Add(window.DuplicateButton, "Edit", "Duplicate", NoThings, edits.Duplicate, "Ctrl+D");
        var del = acts.Add(window.DeleteButton, "Edit", "Delete", NoThings, () => window.Open!.Tools.Delete(), "Delete", notInLists: true);
        var all = acts.Add(window.AllButton, "Edit", "Select all", NoEdit, edits.SelectAll, "Ctrl+A");
        return ([cut, copy, dup, del], all,
            Command(window.TransformButton, "Edit", "Transform", extras.WhyNotTransform, extras.OpenTransformDialog, "Ctrl+T"),
            Command(window.FlipHorizontalButton, "Edit", "Flip horizontal", extras.WhyNotTransform, extras.FlipHorizontal, "Ctrl+Shift+H"),
            Command(window.FlipVerticalButton, "Edit", "Flip vertical", extras.WhyNotTransform, extras.FlipVertical, "Ctrl+Shift+V"),
            Command(window.RotateButton, "Edit", "Rotate 90°", extras.WhyNotTransform, extras.RotateClockwise, "Ctrl+R"));
    }

    private (Act Preset, Act Scene, Act Spawns, Act Portals, Act Jump) AddFiles()
    {
        var (projects, installing, extras) = (window.Projects, window.Installing, window.Extras);
        Command(window.OpenButton, "File", "Open a client folder", NoOther, window.Clients.Pick, "Ctrl+Shift+O", evenLoading: true);
        foreach (var (control, menu, name, whyNot, work, keys) in ((Control?, string, string, Func<string?>, Func<Task>, string)[])[
            (null, "File", "New map", NoClient, projects.New, "Ctrl+N"),
            (null, "File", "Copy under a new number", NoOpenMap, projects.Copy, "Ctrl+Shift+N"),
            (null, "File", "Open project", NoClient, projects.OpenFile, "Ctrl+O"),
            (null, "File", "Bring back unsaved work", () => NoClient() ?? (projects.AnyLost ? null : "Nothing to bring back"),
                () => projects.OfferLost(again: true), "Ctrl+Shift+B"),
            (null, "File", "Save", NoOpenMap, () => projects.Save(elsewhere: false), "Ctrl+S"),
            (null, "File", "Save as", NoOpenMap, () => projects.Save(elsewhere: true), "Ctrl+Shift+S"),
            (null, "File", "Import pictures", NoOpenMap, () => window.Importing.Pick(), "Ctrl+P"),
            (window.ExportButton, "File", "Export", NoOpenMap, installing.Export, "Ctrl+E"),
            (null, "File", "Export for a server", NoOpenMap, installing.ExportForServer, "Ctrl+Shift+E"),
            (null, "File", "Export picture", NoOpenMap, installing.ExportPicture, "Ctrl+Shift+P"),
            (window.InstallButton, "File", "Install", NoOpenMap, installing.Install, "Ctrl+I"),
            (null, "File", "Installs", NoClient, installing.ShowInstalls, "Ctrl+Shift+I"),
            (null, "Map", "Check", NoOpenMap, installing.Check, "F8"),
            (null, "Map", "Add background", NoOpenMap, window.Backgrounds.Add, "Ctrl+B"),
            (null, "Map", "Block where there is no ground", NoOpenMap, window.Edits.BlockHoles, "Ctrl+K"),
            (null, "Map", "Map & music regions", extras.WhyNotRegions, extras.OpenRegionsEditor, "Ctrl+Shift+R"),
            (null, "Map", "Auto-find kits", NoClient, window.Presets.AutoFind, "Ctrl+Alt+K"),
            (null, "Help", "About", Busy, () => new AboutDialog().ShowDialog(window), "Shift+F1")])
            Command(control, menu, name, whyNot, work, keys);
        acts.Add(null, "Help", "Guide", () => null, () => window.Hint(GuidePage.Open()), "F1", inText: true);
        return (Command(window.MakePresetButton, "Map", "Make preset", NoClient, window.Presets.Make, "Ctrl+Shift+K"),
            Command(window.MakeSceneButton, "Map", "Make scene", extras.WhyNotMakeScene, extras.MakeScene, "Ctrl+Shift+L"),
            Command(null, "Map", "Server spawns", NoOpenMap, () => extras.OpenServerPlanner(), "Ctrl+Shift+M"),
            Command(null, "Map", "Portal graph", NoOpenMap, extras.OpenPortalGraph, "Ctrl+Shift+G"),
            acts.Add(window.MoveJump, "View", "Jump reachability", NoMap, () => extras.ToggleJumpReach(), "Ctrl+J",
                inText: true, isOn: () => extras.HasJumpOverlay));
    }

    private Act AddHistory()
    {
        foreach (var button in (Button[])[window.UndoButton, window.RedoButton])
            button.ContextRequested += (_, e) => { Show(); e.Handled = true; };
        return acts.Add(null, "Window", "History", () => null, Show, "Ctrl+H");

        void Show() { window.Finish(); window.Workspaces.Reveal(PanelKind.History, open: true); window.History.TakeKeys(); }
    }

    private void AddWorkspaces()
    {
        var panels = window.Workspaces;
        (ToggleButton Button, Workspace Workspace)[] all =
            [(window.PaintSpace, Workspace.Paint), (window.ObjectsSpace, Workspace.Objects), (window.CellsSpace, Workspace.Cells)];
        foreach (var (n, (button, ws)) in all.Index())
            acts.Add(button, "Window", (string)button.Content!, () => null, () => Choose(ws),
                $"Ctrl+D{n + 1} Ctrl+NumPad{n + 1}", inText: true, isOn: () => panels.Now == ws);
        acts.Add(null, "Window", "Browser", () => panels.HasBottom ? null : "Nothing below", panels.SwitchBottom, "F9", inText: true, isOn: () => panels.BottomIsOpen);
        acts.Add(null, "Window", "Only the map", () => null, () => { window.Finish(); panels.OnlyMap = !panels.OnlyMap; }, "F11", inText: true, isOn: () => panels.OnlyMap);
        panels.Changed += Light;
        Light();

        void Light() { foreach (var (button, ws) in all) button.IsChecked = ws == panels.Now; }
        void Choose(Workspace ws) { window.Finish(); panels.Choose(ws, window.ClientSize.Height); if (NoEdit() is null) window.ToolChoice.TakeFor(ws); }
    }

    private Act Command(Control? control, string menu, string name, Func<string?> whyNot, Func<Task> command, string keys, bool evenLoading = false) =>
        acts.Add(control, menu, name, whyNot, () => window.Commands.Run(command, evenLoading), keys, inText: true);

    private IEnumerable<Act> OnlyInMenus() =>
    [
        new("File", "Recent clients", () => Recent().Any() ? null : "", () => { }, []) { Inside = Recent },
        new("File", "Recent projects", () => RecentProjects().Any() ? NoClient() : "", () => { }, []) { Inside = RecentProjects },
        new("File", "Exit", () => null, window.Close, []),
        new("Window", "Reset workspace", () => null, () => { window.Finish(); window.Workspaces.Reset(window.ClientSize.Height); }, []),
        .. window.Area.Panels.Select(p => new Act("Window", p.Title, () => null, () => window.Workspaces.Switch(p.Kind),
            p.Kind == PanelKind.History ? history.Keys : []) { IsOn = () => window.Workspaces.InFront(p.Kind) }),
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
        acts.Tie(window.MoveTrueSize, Zooming(window.TrueSizeButton, "True size", () => view.CenterOn(view.Middle.X, view.Middle.Y, 1), "Ctrl+D0 Ctrl+NumPad0"));
        Zooming(window.Zooms.Out, "Zoom out", () => view.ZoomAtMiddle(0.8), "OemMinus Subtract Ctrl+OemMinus Ctrl+Subtract Shift+OemMinus");
        Zooming(window.Zooms.In, "Zoom in", () => view.ZoomAtMiddle(1.25), "OemPlus Add Ctrl+OemPlus Ctrl+Add Shift+OemPlus");
        acts.Add(window.GoBox, "View", "Go to a cell", NoMap, () => { window.GoBox.Focus(); window.GoBox.SelectAll(); }, "Ctrl+G", inText: true);
        var copyCell = acts.Add(null, "Edit", "Copy cell", NoMap, () => window.Edits.CopyCell(window.View.Mouse ?? window.View.Middle), "Ctrl+Shift+C");
        acts.Add(window.Maps.Search, "Edit", "Find", () => window.Client is null ? "No client folder open" : null, FindInPanel, "Ctrl+F", inText: true);
        acts.Add(window.MissingButton, "Map", "Missing", () => NoMap() ?? (window.MissingButton.IsVisible ? null : ""), window.Missing.ShowList, "Ctrl+M");
        foreach (var (eye, layer) in window.LayerPanel.Eyes)
        {
            var act = Layer(eye, (string)eye.Content!, layer, LayerKeys[layer]);
            if (layer == MapLayers.Grid) acts.Tie(window.MoveGrid, act);
        }
        Layer(null, "Backgrounds", MapLayers.Backgrounds, "D1");
        Layer(null, "Cell flags", MapLayers.CellFlags, "F");
        Layer(null, "Regions", MapLayers.Regions, "Z");
        Switch(window.AnimateButton, "Animate", ToggleAnimate, "D5", () => view.Moving);
        Switch(window.SoundButton, "Play sounds", window.Sounds.Toggle, "D9", () => window.Sounds.Playing);
        return copyCell;

        Act Zooming(Control control, string name, Action action, string keys) =>
            acts.Add(control, "View", name, NoMap, action, keys, inDrag: true, notInLists: true);
        Act Layer(CheckBox? eye, string name, MapLayers layer, string key) =>
            Switch(eye, name, () => { window.Layers.Switch(layer); window.UpdateActs(); }, key, () => window.Layers.On.HasFlag(layer));
        Act Switch(Control? control, string name, Action action, string key, Func<bool> isOn) =>
            acts.Add(control, "View", name, () => null, action, "Shift+" + key, isOn: isOn);
    }

    private void FindInPanel()
    {
        var panel = window.Workspaces.ToFindIn(window.Open?.Tools.Kind);
        window.Workspaces.Reveal(panel, open: true);
        if (panel == PanelKind.Library) window.Things.Find();
        else if (panel == PanelKind.Textures) window.Textures.Find();
        else window.Maps.Find();
    }

    private void ToggleAnimate()
    {
        window.View.Moving = !window.View.Moving;
        if (window.View.Moving && window.Open?.State is { } s
            && (s.Objects.Any(p => p.Thing is EffectObject) || s.Layers.Any(l => l.Items.Any(i => i.Thing is EffectObject))))
            window.Layers.Show(MapLayers.Effects);
        window.UpdateActs();
    }
}
