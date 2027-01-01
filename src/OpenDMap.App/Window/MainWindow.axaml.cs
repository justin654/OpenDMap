using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Joins the parts of the window, which do the work, and gives them the map that is open.</summary>
public sealed partial class MainWindow : Window
{
    private readonly Settings settings;
    private readonly ActList acts = new();

    internal Dialogs Dialogs { get; }
    internal StatusLine Status { get; }
    internal MissingFiles Missing { get; }
    internal ShownLayers Layers { get; } = new();
    internal Workspaces Workspaces { get; }
    internal WindowKeys Keys { get; }
    internal Commands Commands { get; }
    internal Clients Clients { get; }
    internal Projects Projects { get; }
    internal Installing Installing { get; }
    internal ToolChoice ToolChoice { get; }
    internal Edits Edits { get; }
    internal MapPopups Popups { get; }
    internal Painting Painting { get; }
    internal Importing Importing { get; }
    internal Presets Presets { get; }
    internal Extras Extras { get; }
    internal Sounds Sounds { get; }
    internal Backgrounds Backgrounds { get; }
    internal Waters Waters { get; }
    internal McpBridgeServer Mcp { get; }

    internal OpenClient? Client => Clients.Open;
    internal OpenMap? Open { get; private set; }
    internal IReadOnlyList<Act> Acts => acts.All;

    public string? StartFolder { get; init; }
    public string? StartMap { get; init; }

    public MainWindow()
        : this(Settings.Load(Settings.UsualFile),
            new Autosave(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDMap", "autosave")),
            new())
    {
    }

    internal MainWindow(Settings settings, Autosave autosave, Dialogs dialogs)
    {
        this.settings = settings;
        Dialogs = dialogs;
        InitializeComponent();
        foreach (var (kind, tools) in ((PanelKind, Control)[])[(PanelKind.Layers, LayerPanel.HeadTools),
            (PanelKind.Textures, Textures.Tools), (PanelKind.Library, Things.Tools), (PanelKind.Maps, Maps.Search)])
            Area.Panels.Single(p => p.Kind == kind).Tools = tools;
        WindowPlace.Take(this, settings);
        Workspaces = new(Area, Path.Combine(Path.GetDirectoryName(settings.File)!, "panels.json"), Height);
        Status = new(this);
        Missing = new(MissingButton);
        Keys = new(this, acts);
        Commands = new(this);
        var bar = new MessageBar(Bar, BarText, BarButton, BarClose, Commands);
        Clients = new(this, settings);
        Projects = new(this, settings, autosave, bar);
        Installing = new(this, bar);
        Painting = new(PaintOptions, Textures, Slow);
        Importing = new(this);
        Presets = new(this, Path.Combine(Path.GetDirectoryName(settings.File)!, "presets.json"));
        Extras = new(this);
        Sounds = new(this);
        Backgrounds = new(LayerPanel, this);
        Waters = new(LayerPanel, this);
        Mcp = new(this, settings);
        ToolChoice = new(this);
        Edits = new(this);
        Popups = new(this, new WindowActs(this, acts));
        Join();
        JoinPanels();
        Remember();
        UpdateState();
    }

    private void Join()
    {
        Layers.Changed += ShowLayers;
        ShowLayers();
        Overview.View = Zooms.View = View;
        View.ThingActivated += id => Commands.Run(() => Extras.ActivatePortalThing(id));
        Area.Home = View;
        Area.Changing += Finish;
        Area.MiddleMoved += View.Stay;
        acts.Refused += why =>
        {
            ToolChoice.Show(); // the click has switched the button all the same
            PaintOptions.Refresh();
            Hint(why);
        };
        Slow.Failed += why => Hint(why);
        Slow.Changed += () =>
        {
            View.UpdateCursor();
            acts.Calm = Slow.Runs;
            acts.Update();
        };
        Opened += async (_, _) =>
        {
            Workspaces.Show(ClientSize.Height);
            await Start();
        };
        Closed += (_, _) =>
        {
            Hint(null);
            KeepSettings();
            Mcp.Dispose();
            Sounds.Dispose();
            Projects.End();
        };
    }

    private void JoinPanels()
    {
        Maps.Picked += async item => await Projects.Pick(item);
        LayerPanel.Shown = Layers;
        LayerPanel.ToolWanted += (kind, water) =>
        {
            if (Open is null)
                Hint(ActList.NoMap);
            else
                ToolChoice.TakeByHand(kind, water, atSide: true);
        };
        foreach (var panel in (Control[])[Properties, LayerPanel, LayerPanel.HeadTools, History])
            panel.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!Slow.Runs || (e.Source as Visual)?.FindAncestorOfType<CheckBox>(true) is not null) // what is shown can change
                    return;
                e.Handled = true;
                Hint(ActList.StillBusy);
            }, RoutingStrategies.Tunnel);
        History.StepWanted += done =>
        {
            if (Slow.Runs)
                Hint(ActList.StillBusy);
            else
                Edits.GoTo(done);
        };
        Things.Chosen += item =>
        {
            ToolChoice.PlaceItem(item);
            if (Sounds.Playing && item.Example is SoundObject sound)
                Sounds.Preview(sound);
        };
        Things.Dragged += (item, e) =>
        {
            ToolChoice.PlaceItem(item);
            View.Carry(e);
        };
        Things.ScatterAddWanted += (item, own) =>
        {
            if (Open is null)
            {
                Hint(ActList.NoMap);
                return;
            }
            if (item.Example is not MapObject obj)
                return;
            if (Open.Tools.Kind != ToolKind.Place)
                ToolChoice.Choose(ToolKind.Place);
            Open.Tools.Place.AddToScatterPool(obj, own);
            Layers.Show(obj);
            ToolChoice.Show();
            View.UpdateCursor();
            Hint($"Scatter mix: {Open.Tools.Place.EffectiveScatterPool.Length} objects");
        };
        Things.ScatterFamilyWanted += (item, replace) => Commands.Run(() => LoadScatterFamily(item, replace));
        PlaceOptions.ScatterFamilyWanted += () =>
        {
            if (Open?.Tools.Place is { Thing: { } t, Own: null } && LibraryItem.Of(t) is { } seed)
                Commands.Run(() => LoadScatterFamily(seed, replace: false));
        };
        SymmetryButton.ContextRequested += (_, e) =>
        {
            Extras.ShowSymmetryMenu(SymmetryButton);
            e.Handled = true;
        };
        Things.ImportWanted += () => Commands.Run(() => Things.IsPresetsGroup ? Presets.Import() : Importing.Pick(ImportKind.Object));
        Things.DeleteWanted += Importing.Delete;
        Textures.ImportWanted += () => Commands.Run(() => Importing.Pick(ImportKind.Texture));
        Textures.DeleteWanted += Importing.Delete;
        Textures.SizeChosen += ShowSize;
        Things.SizeChosen += ShowSize;
        PaintOptions.TexturesWanted += () =>
        {
            Workspaces.Reveal(Painting.PaintsWater ? PanelKind.Layers : PanelKind.Textures, open: true);
            if (Painting.PaintsWater && LayerPanel.Water.IsVisible)
                LayerPanel.Water.OpenColours();
        };
        Painting.Wanted += () =>
        {
            if (Open is null)
                Hint(ActList.NoMap);
            else if (Open.Tools.Kind != ToolKind.Paint)
                ToolChoice.Choose(ToolKind.Paint);
        };
        Painting.Changed += ToolChoice.Show;
        Painting.Refused += why => Hint(why);
        Properties.Entered += () => View.Focus();
        Properties.SoundPreviewWanted += sound => Sounds.Preview(sound, toggleIfSame: true);
    }

    internal Task OpenMcpDialog() => Dialogs.ShowMcp(this, new McpDialog(settings, Mcp, Client?.Files.Root));

    internal async Task LoadScatterFamily(LibraryItem seed, bool replace)
    {
        if (Open is not { } map)
        {
            Hint(ActList.NoMap);
            return;
        }
        if (seed.Example is not MapObject)
            return;
        var library = Things.Library;
        if (library is null && Client is { } openClient)
            library = await openClient.Library;
        GameFiles? files = (GameFiles?)map.Files ?? Client?.Files;
        var mapState = map.State;
        var family = await Task.Run(() => AutoKitFinder.FindScatterFamily(seed, library, mapState, files));
        if (Open != map)
            return;
        var objects = family.Select(i => i.Example).OfType<MapObject>().ToArray();
        if (objects.Length == 0)
            return;
        if (map.Tools.Kind != ToolKind.Place)
            ToolChoice.Choose(ToolKind.Place);
        int delta = map.Tools.Place.LoadScatterPool(objects, replace);
        if (replace)
            Things.Used(objects[0]);
        foreach (var obj in objects)
            Layers.Show(obj);
        ToolChoice.Show();
        View.UpdateCursor();
        int total = map.Tools.Place.EffectiveScatterPool.Length;
        Hint(family.Count <= 1 && !replace && delta == 0
            ? $"No other matching variants found for {seed.Title}"
            : $"Scatter mix: {total} {(total == 1 ? "object" : "objects")}");
    }

    private async Task Start()
    {
        bool isProject = StartFolder?.EndsWith(".odmap", StringComparison.OrdinalIgnoreCase) == true;
        string? client = isProject ? (StartMap is { } given && Directory.Exists(given) ? given : null) : StartFolder;
        if (isProject)
            Projects.Pending = StartFolder;
        if ((client ?? settings.Clients.FirstOrDefault(Directory.Exists)) is { } folder)
            await Commands.Do(() => Clients.OpenFolder(folder));
        if (Open is null && !isProject && StartMap is not null)
            Maps.Pick(StartMap);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
            e.Handled = Keys.Down(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        Keys.Up(e);
    }

    internal void Show(OpenMap map)
    {
        Open = map;
        map.Edited += () =>
        {
            Status.EndHint();
            Extras.RecomputeJumpReach();
            Extras.RefreshExitLabels();
            UpdateState();
            Sounds.Sync();
        };
        map.SceneChanged += () =>
        {
            Missing.Show();
            Extras.RecomputeJumpReach();
        };
        map.Tools.PreviewChanged += () =>
        {
            Status.ShowCell();
            Sounds.Sync();
        };
        map.Failed += why => Hint("The picture of the map could not be brought up to date: " + why);
        map.Tools.Refused += why => Hint(why);
        View.Map = map;
        Overview.Map = map;
        ShowPictures();
        GiveToPanels(map);
        ShowLayers();
        ToolChoice.TakeFirst(map);
        Message.IsVisible = false;
        if (FocusManager?.GetFocusedElement() is null)
            View.Focus(); // the list of maps keeps it, to go on looking through them
        Maps.Open = map.Item;
        Missing.Map = map;
        Extras.ApplySymmetryToTools();
        Extras.RefreshExitLabels();
        Sounds.Sync();
        UpdateState();
    }

    private void GiveToPanels(OpenMap map)
    {
        Properties.Map = map;
        History.Editor = map.Editor;
        Things.Map = map.State;
        LayerPanel.PieceSize = map.Project.Info.PieceSize;
        LayerPanel.Files = map.Files;
        LayerPanel.Map = map.State;
        Painting.Map = map;
        map.Tools.Paint.SplinePropPool = () =>
        {
            if (map.Tools.Place.EffectiveScatterPool is { Length: > 0 } pool)
                return pool;
            if (map.Tools.Place.Thing is MapObject single)
                return [single];
            return [];
        };
        map.Tools.Cells.Picked += CellOptions.Choose;
        map.Tools.Wait = () => Slow.Runs;
        map.Tools.Stopped += () => ToolChoice.Choose(ToolKind.Select);
        map.Tools.Beginning += () =>
        {
            LayerPanel.Finish();
            LayerPanel.LetGo();
            ToolChoice.ShowWhatChanges(); // it may have been hidden since the tool was taken
            if (map.Tools.Place.Thing is { } thing)
                Layers.Show(thing);
            if (map.Tools.Place.Preset is { } preset)
                foreach (var obj in preset.AllObjects())
                    Layers.Show(obj);
        };
        map.Tools.PreviewChanged += () =>
        {
            if (map.Tools is { Kind: ToolKind.Place, Place.IsKit: true })
                ToolChoice.Show();
        };
        var before = map.Editor.Selection;
        map.Edited += () =>
        {
            Things.Map = map.State;
            if (!map.Editor.Busy)
            {
                LayerPanel.Map = map.State;
                ToolChoice.ShowLayer();
            }
            var now = map.Editor.Selection;
            if (now == before)
                return;
            Things.Selected = now.Count == 1 ? map.Tools.Selected().FirstOrDefault()?.Thing : null;
            if (map.Tools.Place.Thing is Exit)
                ToolChoice.Show(); // it has another number now
            if (!now.IsEmpty)
                LayerPanel.LetGo();
            // when something gets selected its fields come to the front, but only then
            if (!now.IsEmpty && before.IsEmpty && map.Tools.Kind < ToolKind.Paint)
                Workspaces.Reveal(PanelKind.Properties, open: false);
            before = now;
        };
    }

    internal void LetGoOfMap()
    {
        Installing.LetGoOfMap();
        Slow.Stop();
        Popups.Hide();
        Keys.ReleaseArrows();
        Painting.Map = null;
        Properties.Map = null;
        History.Editor = null;
        Things.Map = LayerPanel.Map = null;
        Things.Selected = null;
        LayerPanel.Files = null;
        Things.PutAway();
        Layers.Forget();
        View.Map = null;
        Overview.Map = null;
        Maps.Open = null;
        Open = null;
        Missing.Map = null;
        Extras.ClearJumpReach();
        Sounds.StopAll();
        ShowPictures();
        ToolChoice.Show();
        UpdateState();
    }

    /// <summary>With a map open they also have the pictures of its project.</summary>
    internal void ShowPictures() => Things.Pictures = Textures.Pictures = LayerPanel.Pictures = Properties.Pictures =
        PaintOptions.Pictures = Open?.Thumbnails ?? Client?.Pictures;

    /// <summary>Ends what the user is in the middle of: a field being typed in, held arrow keys, a mouse action.</summary>
    internal void Finish()
    {
        if (FocusManager?.GetFocusedElement() is TextBox box && Properties.IsVisualAncestorOf(box))
            View.Focus();
        Keys.ReleaseArrows();
        Open?.Tools.Finish();
        LayerPanel.Finish();
    }

    private void ShowLayers()
    {
        View.Layers = MapLayers.Edge | Layers.On;
        View.Hidden = Layers.Hidden;
        Open?.Tools.Paint.SeesWater = Layers.On.HasFlag(MapLayers.Water);
        Edits.LetGoOfHidden();
    }

    /// <summary>What goes with every edit and command: the title, what can be done now, and the status line.</summary>
    internal void UpdateState()
    {
        acts.Update();
        SelectedText.Text = $"{Open?.Editor.Selection.Count} selected";
        string map = Open is null ? "" : $"{Open.Project.Info.Name}{(Open.Editor.Unsaved ? " *" : "")} - ";
        Title = map + "OpenDMap";
        OpenButton.IsVisible = Client is null;
        TitleText.Text = Client is null ? "" : map + Client.Name;
        Status.ShowMap();
        Status.ShowCell();
    }

    internal void UpdateActs() => acts.Update();

    internal void Hint(string? text, bool stay = false) => Status.Hint(text, stay);

    /// <summary>Shows a message in the middle of the view, or in the status line if a map is open.</summary>
    internal void ShowMessage(string head, string text)
    {
        if (Open is not null)
        {
            Hint(head, stay: true);
            return;
        }
        MessageHead.Text = head;
        MessageText.Text = text;
        Message.IsVisible = true;
    }

    /// <summary>A failure the user has to know about, whatever is open.</summary>
    internal async Task SayWhy(string head, string why)
    {
        Hint(null);
        if (Open is null)
            ShowMessage(head, why);
        else
            await ShowInfo($"{head}.\n\n{why}");
    }

    internal Task ShowInfo(string text) => Dialogs.Choose(this, text, "OK");

    private void Remember()
    {
        Layers.On = settings.Layers;
        View.Moving = settings.Moving;
        Sounds.Playing = settings.PlaySounds;
        PlaceOptions.Settings = CellOptions.Settings = PaintOptions.Settings = settings;
        ShowSize(settings.TileSize);
        Things.Recent = settings.Recent;
        Textures.Recent = settings.RecentTextures;
    }

    /// <summary>Both panels have pictures of one size.</summary>
    private void ShowSize(double size)
    {
        Things.TileSize = Textures.TileSize = size;
        settings.TileSize = Textures.TileSize; // what they allow
    }

    private void KeepSettings()
    {
        settings.Layers = Layers.Wanted;
        settings.Moving = View.Moving;
        settings.PlaySounds = Sounds.Playing;
        settings.Save();
        Workspaces.Save();
    }
}
