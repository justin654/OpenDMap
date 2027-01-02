using System.Collections.Immutable;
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
            new()) { }

    internal MainWindow(Settings settings, Autosave autosave, Dialogs dialogs)
    {
        this.settings = settings;
        Dialogs = dialogs;
        InitializeComponent();
        foreach (var (kind, tools) in ((PanelKind, Control)[])[(PanelKind.Layers, LayerPanel.HeadTools),
            (PanelKind.Textures, Textures.Tools), (PanelKind.Library, Things.Tools), (PanelKind.Maps, Maps.Search)])
            Area.Panels.Single(p => p.Kind == kind).Tools = tools;
        WindowPlace.Take(this, settings);
        string dir = Path.GetDirectoryName(settings.File)!;
        Workspaces = new(Area, Path.Combine(dir, "panels.json"), Height);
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
        Presets = new(this, Path.Combine(dir, "presets.json"));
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
        acts.Refused += why => { ToolChoice.Show(); PaintOptions.Refresh(); Hint(why); };
        Slow.Failed += why => Hint(why);
        Slow.Changed += () => { View.UpdateCursor(); acts.Calm = Slow.Runs; acts.Update(); };
        Opened += async (_, _) => { Workspaces.Show(ClientSize.Height); await Start(); };
        Closed += (_, _) => { Hint(null); KeepSettings(); Mcp.Dispose(); Sounds.Dispose(); Projects.End(); };
    }

    private void JoinPanels()
    {
        Maps.Picked += async item => await Projects.Pick(item);
        LayerPanel.Shown = Layers;
        LayerPanel.ToolWanted += (kind, water) => WithMap(_ => ToolChoice.TakeByHand(kind, water, atSide: true));
        foreach (var panel in (Control[])[Properties, LayerPanel, LayerPanel.HeadTools, History])
            panel.AddHandler(PointerPressedEvent, BlockWhileSlow, RoutingStrategies.Tunnel);
        History.StepWanted += done => { if (Slow.Runs) Hint(ActList.StillBusy); else Edits.GoTo(done); };
        JoinLibrary();
        PaintOptions.TexturesWanted += () =>
        {
            Workspaces.Reveal(Painting.PaintsWater ? PanelKind.Layers : PanelKind.Textures, open: true);
            if (Painting.PaintsWater && LayerPanel.Water.IsVisible) LayerPanel.Water.OpenColours();
        };
        Painting.Wanted += () => WithMap(map => { if (map.Tools.Kind != ToolKind.Paint) ToolChoice.Choose(ToolKind.Paint); });
        Painting.Changed += ToolChoice.Show;
        Painting.Refused += why => Hint(why);
        Properties.Entered += () => View.Focus();
        Properties.SoundPreviewWanted += sound => Sounds.Preview(sound, toggleIfSame: true);
        Properties.RegionsWanted += () => Commands.Run(Extras.OpenRegionsEditor);
    }

    private void BlockWhileSlow(object? sender, PointerPressedEventArgs e)
    {
        if (!Slow.Runs || (e.Source as Visual)?.FindAncestorOfType<CheckBox>(true) is not null) return;
        e.Handled = true;
        Hint(ActList.StillBusy);
    }

    private void JoinLibrary()
    {
        Things.Chosen += item => { ToolChoice.PlaceItem(item); if (Sounds.Playing && item.Example is SoundObject s) Sounds.Preview(s); };
        Things.Dragged += (item, e) => { ToolChoice.PlaceItem(item); View.Carry(e); };
        Things.ScatterAddWanted += (item, own) => WithMap(map =>
        {
            if (item.Example is not MapObject obj) return;
            EnsurePlaceTool(map);
            map.Tools.Place.AddToScatterPool(obj, own);
            ShowScatterMix(map, [obj], null);
        });
        Things.ScatterFamilyWanted += (item, replace) => Commands.Run(() => LoadScatterFamily(item, replace));
        PlaceOptions.ScatterFamilyWanted += () =>
        {
            if (Open?.Tools.Place is { Thing: { } t, Own: null } && LibraryItem.Of(t) is { } seed)
                Commands.Run(() => LoadScatterFamily(seed, replace: false));
        };
        SymmetryButton.ContextRequested += (_, e) => { Extras.ShowSymmetryMenu(SymmetryButton); e.Handled = true; };
        Things.ImportWanted += () => Commands.Run(() => Things.IsPresetsGroup ? Presets.Import() : Importing.Pick(ImportKind.Object));
        Things.DeleteWanted += Importing.Delete;
        Textures.ImportWanted += () => Commands.Run(() => Importing.Pick(ImportKind.Texture));
        Textures.DeleteWanted += Importing.Delete;
        Textures.SizeChosen += ShowSize;
        Things.SizeChosen += ShowSize;
    }

    private void WithMap(Action<OpenMap> action) { if (Open is { } map) action(map); else Hint(ActList.NoMap); }
    private void EnsurePlaceTool(OpenMap map) { if (map.Tools.Kind != ToolKind.Place) ToolChoice.Choose(ToolKind.Place); }

    private void ShowScatterMix(OpenMap map, IEnumerable<MapObject> objects, string? singleHint)
    {
        foreach (var obj in objects) Layers.Show(obj);
        ToolChoice.Show();
        View.UpdateCursor();
        int total = map.Tools.Place.EffectiveScatterPool.Length;
        Hint(singleHint ?? $"Scatter mix: {total} {(total == 1 ? "object" : "objects")}");
    }

    internal Task OpenMcpDialog() => Dialogs.ShowMcp(this, new McpDialog(settings, Mcp, Client?.Files.Root));

    internal async Task LoadScatterFamily(LibraryItem seed, bool replace)
    {
        if (Open is not { } map) { Hint(ActList.NoMap); return; }
        if (seed.Example is not MapObject) return;
        var objects = await FindScatterObjects(map, seed);
        if (Open != map || objects.Length == 0) return;
        EnsurePlaceTool(map);
        int delta = map.Tools.Place.LoadScatterPool(objects, replace);
        if (replace) Things.Used(objects[0]);
        ShowScatterMix(map, objects, objects.Length <= 1 && !replace && delta == 0 ? $"No other matching variants found for {seed.Title}" : null);
    }

    private async Task<MapObject[]> FindScatterObjects(OpenMap map, LibraryItem seed)
    {
        var library = Things.Library ?? (Client is { } openClient ? await openClient.Library : null);
        GameFiles? files = (GameFiles?)map.Files ?? Client?.Files;
        var state = map.State;
        var family = await Task.Run(() => AutoKitFinder.FindScatterFamily(seed, library, state, files));
        return [.. family.Select(i => i.Example).OfType<MapObject>()];
    }

    private async Task Start()
    {
        bool isProject = StartFolder?.EndsWith(".odmap", StringComparison.OrdinalIgnoreCase) == true;
        string? client = isProject ? (StartMap is { } given && Directory.Exists(given) ? given : null) : StartFolder;
        if (isProject) Projects.Pending = StartFolder;
        if ((client ?? settings.Clients.FirstOrDefault(Directory.Exists)) is { } folder)
            await Commands.Do(() => Clients.OpenFolder(folder));
        if (Open is null && !isProject && StartMap is not null) Maps.Pick(StartMap);
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (!e.Handled) e.Handled = Keys.Down(e); }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); Keys.Up(e); }

    internal void Show(OpenMap map)
    {
        Open = map;
        map.Edited += () => { Status.EndHint(); Extras.RecomputeJumpReach(); Extras.RefreshExitLabels(); UpdateState(); Sounds.Sync(); };
        map.SceneChanged += () => { Missing.Show(); Extras.RecomputeJumpReach(); };
        map.Failed += why => Hint("The picture of the map could not be brought up to date: " + why);
        map.Tools.Refused += why => Hint(why);
        View.Map = Overview.Map = map;
        ShowPictures();
        GiveToPanels(map);
        ShowLayers();
        ToolChoice.TakeFirst(map);
        Message.IsVisible = false;
        if (FocusManager?.GetFocusedElement() is null) View.Focus(); // keep focus in map list when browsing
        Maps.Open = map.Item;
        Missing.Map = map;
        Extras.ApplySymmetryToTools();
        Extras.RefreshExitLabels();
        Sounds.Sync();
        UpdateState();
    }

    private void GiveToPanels(OpenMap map)
    {
        Properties.Map = Painting.Map = map;
        History.Editor = map.Editor;
        LayerPanel.MusicRegions = map.MusicRegions.Length;
        Things.Map = LayerPanel.Map = map.State;
        LayerPanel.PieceSize = map.Project.Info.PieceSize;
        LayerPanel.Files = map.Files;
        map.Tools.Paint.SplinePropPool = () =>
            map.Tools.Place.EffectiveScatterPool is { Length: > 0 } pool ? pool
            : map.Tools.Place.Thing is MapObject single ? [single] : [];
        map.Tools.Cells.Picked += CellOptions.Choose;
        map.Tools.Wait = () => Slow.Runs;
        map.Tools.Stopped += () => ToolChoice.Choose(ToolKind.Select);
        map.Tools.Beginning += () => OnToolBeginning(map);
        map.Tools.PreviewChanged += () =>
        {
            Status.ShowCell();
            Sounds.Sync();
            if (map.Tools is { Kind: ToolKind.Place, Place.IsKit: true }) ToolChoice.Show();
        };
        var before = map.Editor.Selection;
        map.Edited += () => before = OnMapEdited(map, before);
    }

    private void OnToolBeginning(OpenMap map)
    {
        LayerPanel.Finish();
        LayerPanel.LetGo();
        ToolChoice.ShowWhatChanges();
        if (map.Tools.Place.Thing is { } thing) Layers.Show(thing);
        if (map.Tools.Place.Preset is { } preset)
            foreach (var obj in preset.AllObjects()) Layers.Show(obj);
    }

    private ImmutableHashSet<int> OnMapEdited(OpenMap map, ImmutableHashSet<int> before)
    {
        Things.Map = map.State;
        if (!map.Editor.Busy)
        {
            LayerPanel.MusicRegions = map.MusicRegions.Length;
            LayerPanel.Map = map.State;
            ToolChoice.ShowLayer();
            Sounds.Sync();
        }
        var now = map.Editor.Selection;
        if (now == before) return before;
        Things.Selected = now.Count == 1 ? map.Tools.Selected().FirstOrDefault()?.Thing : null;
        if (map.Tools.Place.Thing is Exit) ToolChoice.Show(); // updated exit number
        if (!now.IsEmpty) LayerPanel.LetGo();
        if (!now.IsEmpty && before.IsEmpty && map.Tools.Kind < ToolKind.Paint)
            Workspaces.Reveal(PanelKind.Properties, open: false);
        return now;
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
        LayerPanel.MusicRegions = 0;
        Things.Map = LayerPanel.Map = null;
        Things.Selected = null;
        LayerPanel.Files = null;
        Things.PutAway();
        Layers.Forget();
        View.Map = Overview.Map = Missing.Map = null;
        Maps.Open = null;
        Open = null;
        Extras.ClearJumpReach();
        Sounds.StopAll();
        ShowPictures();
        ToolChoice.Show();
        UpdateState();
    }

    internal void ShowPictures() => Things.Pictures = Textures.Pictures = LayerPanel.Pictures = Properties.Pictures =
        PaintOptions.Pictures = Open?.Thumbnails ?? Client?.Pictures;

    internal void Finish()
    {
        if (FocusManager?.GetFocusedElement() is TextBox box && Properties.IsVisualAncestorOf(box)) View.Focus();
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

    internal void ShowMessage(string head, string text)
    {
        if (Open is not null) { Hint(head, stay: true); return; }
        (MessageHead.Text, MessageText.Text, Message.IsVisible) = (head, text, true);
    }

    internal async Task SayWhy(string head, string why)
    {
        Hint(null);
        if (Open is null) ShowMessage(head, why);
        else await ShowInfo($"{head}.\n\n{why}");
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

    private void ShowSize(double size)
    {
        Things.TileSize = Textures.TileSize = size;
        settings.TileSize = Textures.TileSize; // clamped to what they allow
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
