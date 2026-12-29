using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Puts all acts of the window into its list: the names, the keys, and the buttons or menu entries for them.</summary>
internal sealed class WindowActs
{
    private readonly MainWindow window;
    private readonly ActList acts;

    public WindowActs(MainWindow window, ActList acts)
    {
        this.window = window;
        this.acts = acts;
        AddTools();
        AddStrips();
        acts.Add(window.UndoButton, "Undo", () => NoEdit() ?? (Editor.UndoName is null ? "Nothing to undo" : null), window.Edits.Undo,
            "Ctrl+Z", now: () => window.Open?.Editor.UndoName is { } step ? $"Undo {step}" : null);
        acts.Add(window.RedoButton, "Redo", () => NoEdit() ?? (Editor.RedoName is null ? "Nothing to redo" : null), window.Edits.Redo,
            "Ctrl+Y Ctrl+Shift+Z", now: () => window.Open?.Editor.RedoName is { } step ? $"Redo {step}" : null);
        (ForThings, SelectAll) = AddEdits();
        AddFiles();
        AddView();
    }

    /// <summary>Cut, Copy, Duplicate and Delete.</summary>
    public Act[] ForThings { get; }
    public Act SelectAll { get; }

    private MapEditor Editor => window.Open!.Editor;

    private string? NoMap() => window.Open is null ? ActList.NoMap : null;
    private string? Busy() => window.Commands.Busy || window.Projects.Loading ? ActList.StillBusy : null;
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
            Tool(button, icon, name, () => window.ToolChoice.TakeByHand(kind), key);
        Tool(window.ExitButton, Icons.Exit, "Place an exit", () => window.ToolChoice.Place(new Exit(0, 0, 0)), "X");

        void Tool(ToggleButton button, Geometry icon, string name, Action take, string key)
        {
            button.Content = new Panel { Children = { new Icon { Data = icon, Side = 20 }, new TextBlock { Text = key } } };
            acts.Add(button, name, NoEdit, take, key);
        }
    }

    /// <summary>The number keys mean something else with each tool.</summary>
    private void AddStrips()
    {
        var (cells, paint) = (window.CellOptions, window.PaintOptions);
        foreach (var (button, shape) in cells.Shapes)
            Number(button, $"{shape}", () => window.Open?.Tools.Kind >= ToolKind.Blocked, () => cells.Choose(shape), 1 + (int)shape);
        foreach (var (button, mode) in cells.Modes)
            Number(button, $"{mode}", () => window.Open?.Tools.Kind == ToolKind.Heights, () => cells.Choose(mode), 4 + (int)mode);
        foreach (var (button, shape) in paint.Shapes)
            Number(button, $"{shape}", Paints, () => paint.Choose(shape), 1 + (int)shape);
        Number(paint.Fine, "Fine", () => Paints() && paint.HasFine, paint.SwitchFine, 5);
        Tick(paint.Ground, 5);
        Tick(paint.Cells, 6);
        Tick(paint.Things, 7);

        bool Paints() => window.Open?.Tools.Kind == ToolKind.Paint;
        void Tick(CheckBox box, int key) =>
            Number(box, (string)box.Content!, () => Paints() && paint.HasTicks, () => box.IsChecked = box.IsChecked != true, key);
        void Number(Control control, string name, Func<bool> fits, Action action, int key) =>
            acts.Add(control, name, () => fits() ? window.Slow.Runs ? ActList.StillBusy : null : "", action,
                $"D{key} NumPad{key}");
    }

    private (Act[] ForThings, Act SelectAll) AddEdits()
    {
        var edits = window.Edits;
        var cut = acts.Add(window.CutButton, "Cut", NoThings, () => edits.Copy(cut: true), "Ctrl+X");
        var copy = acts.Add(window.CopyButton, "Copy", NoSelection, () => edits.Copy(cut: false), "Ctrl+C");
        acts.Add(window.PasteButton, "Paste", NoClip, () => edits.Paste(window.View.Mouse ?? window.View.Middle), "Ctrl+V");
        var duplicate = acts.Add(window.DuplicateButton, "Duplicate", NoThings, edits.Duplicate, "Ctrl+D");
        var delete = acts.Add(window.DeleteButton, "Delete", NoThings, () => window.Open!.Tools.Delete(), "Delete", notInLists: true);
        var all = acts.Add(window.AllButton, "Select all", NoEdit, edits.SelectAll, "Ctrl+A");
        Command(null, "Add background", NoOpenMap, window.Backgrounds.Add, "Ctrl+B"); // the panel has the button
        return ([cut, copy, duplicate, delete], all);
    }

    private void AddFiles()
    {
        var (projects, installing) = (window.Projects, window.Installing);
        Command(window.SaveButton, "Save", NoOpenMap, () => projects.Save(elsewhere: false), "Ctrl+S");
        var check = Command(window.CheckButton, "Check", NoOpenMap, installing.Check, "F8");
        var export = Command(window.ExportButton, "Export", NoOpenMap, installing.Export, "Ctrl+E");
        Command(window.InstallButton, "Install", NoOpenMap, installing.Install, "Ctrl+I");
        Command(window.OpenButton, "Open a client folder", () => window.Commands.Busy ? ActList.StillBusy : null, window.Clients.Pick,
            "Ctrl+Shift+O", evenLoading: true);

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        window.MenuButton.Flyout = menu;
        Entry("New map…", NoClient, projects.New, "Ctrl+N");
        Entry("Copy under a new number…", NoOpenMap, projects.Copy, "Ctrl+Shift+N");
        Entry("Open project…", NoClient, projects.OpenFile, "Ctrl+O");
        menu.Items.Add(new Separator());
        Entry("Save as…", NoOpenMap, () => projects.Save(elsewhere: true), "Ctrl+Shift+S");
        Entry("Import pictures…", NoOpenMap, () => window.Importing.Pick(), "Ctrl+P");
        Entry("Block where there is no ground", NoOpenMap, window.Edits.BlockHoles, "Ctrl+K");
        acts.Add(Item("History"), "History", NoEdit, () => window.Popups.ShowHistory(), "Ctrl+H");
        menu.Items.Add(new Separator());
        MoveIntoMenu((window.CheckButton, Item("Check"), check), (window.ExportButton, Item("Export…"), export));
        Entry("Export for a server…", NoOpenMap, installing.ExportForServer, "Ctrl+Shift+E");
        menu.Items.Add(new Separator());
        Entry("Installs…", NoClient, installing.ShowInstalls, "Ctrl+Shift+I");
        Entry("Bring back unsaved work…", () => NoClient() ?? (projects.AnyLost ? null : "Nothing to bring back"),
            () => projects.OfferLost(again: true), "Ctrl+Shift+B");
        menu.Items.Add(new Separator());
        acts.Add(Item("Guide"), "Guide", () => null, () => window.Hint(GuidePage.Open()), "F1", inText: true);
        Entry("About", Busy, () => new AboutDialog().ShowDialog(window), "Shift+F1");

        MenuItem Item(string text)
        {
            var item = new MenuItem { Header = text };
            menu.Items.Add(item);
            return item;
        }
        void Entry(string text, Func<string?> whyNot, Func<Task> command, string keys) =>
            Command(Item(text), text.TrimEnd('…'), whyNot, command, keys);
    }

    private Act Command(Control? control, string name, Func<string?> whyNot, Func<Task> command, string keys, bool evenLoading = false) =>
        acts.Add(control, name, whyNot, () => window.Commands.Run(command, evenLoading), keys, inText: true);

    /// <summary>In a narrow window there is no room for these in the toolbar.</summary>
    private void MoveIntoMenu(params (Button Button, MenuItem Item, Act Act)[] both)
    {
        foreach (var (_, item, act) in both)
            acts.Tie(item, act);
        window.Toolbar.SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= 1060;
            foreach (var (button, item, _) in both)
            {
                button.IsVisible = wide;
                item.IsVisible = !wide;
            }
        };
    }

    private void AddView()
    {
        var view = window.View;
        acts.Tie(window.MoveWhole, Zooming(window.WholeButton, "Whole map", view.ShowWhole, "Home"));
        acts.Tie(window.MoveTrueSize, Zooming(window.TrueSizeButton, "True size",
            () => view.CenterOn(view.Middle.X, view.Middle.Y, 1), "Ctrl+D0 Ctrl+NumPad0"));
        Zooming(window.OutButton, "Zoom out", () => view.ZoomAtMiddle(0.8), "OemMinus Subtract Ctrl+OemMinus Ctrl+Subtract Shift+OemMinus");
        Zooming(window.InButton, "Zoom in", () => view.ZoomAtMiddle(1.25), "OemPlus Add Ctrl+OemPlus Ctrl+Add Shift+OemPlus");
        acts.Add(window.GoBox, "Go to a cell", NoMap, () =>
        {
            window.GoBox.Focus();
            window.GoBox.SelectAll();
        }, "Ctrl+G", inText: true);
        acts.Add(window.Maps.Search, "Find", () => window.Client is null ? "No client folder open" : null, () =>
        {
            if (window.LeftTabs.SelectedItem == window.LibraryTab)
                window.Things.Find();
            else if (window.LeftTabs.SelectedItem == window.TexturesTab)
                window.Textures.Find();
            else
                window.Maps.Find();
        }, "Ctrl+F", inText: true);
        acts.Add(window.MissingButton, "Missing", () => NoMap() ?? (window.MissingButton.IsVisible ? null : ""), window.Info.ShowMissing,
            "Ctrl+M");

        // the letter of a tool with Shift shows what the tool changes
        Switch(window.GridBox, "Shift+R");
        Switch(window.BlockedBox, "Shift+B");
        Switch(window.HeightsBox, "Shift+E");
        Switch(window.GroundTypesBox, "Shift+G");
        CheckBox[] rest = [window.BackgroundsBox, window.GroundBox, window.LyingBox, window.StandingBox, window.MovingBox, window.ExitsBox,
            window.EffectsBox, window.SoundsBox];
        for (int i = 0; i < rest.Length; i++)
            Switch(rest[i], $"Shift+D{i + 1}");

        Act Zooming(Control control, string name, Action action, string keys) =>
            acts.Add(control, name, NoMap, action, keys, inDrag: true, notInLists: true);
        void Switch(CheckBox box, string keys) =>
            acts.Add(box, (string)box.Content!, () => null, () => window.Layers.Switch(box), keys);
    }
}
