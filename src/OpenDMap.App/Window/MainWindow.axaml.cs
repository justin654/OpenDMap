using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
    internal MapInfo Info { get; }
    internal ShownLayers Layers { get; } = new();
    internal (CheckBox Box, MapLayers Layer)[] LayerBoxes { get; }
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
    internal Backgrounds Backgrounds { get; }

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
        WindowPlace.Take(this, settings);
        Workspaces = new(Area, Path.Combine(Path.GetDirectoryName(settings.File)!, "panels.json"), Height);
        Status = new(this);
        Info = new(InfoHead, InfoText, MissingButton);
        Keys = new(this, acts);
        Commands = new(this);
        Clients = new(this, settings);
        Projects = new(this, autosave);
        Installing = new(this, new MessageBar(Bar, BarText, BarButton, BarClose, Commands));
        Painting = new(PaintOptions, Textures, Slow);
        Importing = new(this);
        Backgrounds = new(BackgroundPanel, this);
        ToolChoice = new(this);
        Edits = new(this);
        LayerBoxes = [(BackgroundsBox, MapLayers.Backgrounds), (GroundBox, MapLayers.Ground), (LyingBox, MapLayers.Lying),
            (StandingBox, MapLayers.Standing), (GridBox, MapLayers.Grid), (BlockedBox, MapLayers.Blocked), (HeightsBox, MapLayers.Heights),
            (GroundTypesBox, MapLayers.GroundTypes), (ExitsBox, MapLayers.Exits), (EffectsBox, MapLayers.Effects),
            (SoundsBox, MapLayers.Sounds)];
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
        foreach (var (box, layer) in LayerBoxes)
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked != Layers.On.HasFlag(layer))
                    Layers.Switch(layer);
            };
        MovingBox.IsCheckedChanged += (_, _) => View.Moving = MovingBox.IsChecked == true;
        Overview.View = View;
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
            Projects.End();
        };
    }

    private void JoinPanels()
    {
        Maps.Picked += async item => await Projects.Pick(item);
        foreach (var panel in (Control[])[Properties, BackgroundPanel])
            panel.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!Slow.Runs)
                    return;
                e.Handled = true;
                Hint(ActList.StillBusy);
            }, RoutingStrategies.Tunnel);
        Things.Chosen += item => ToolChoice.Place(item.Example);
        Things.Dragged += (item, e) =>
        {
            ToolChoice.Place(item.Example);
            View.Carry(e);
        };
        Things.ImportWanted += () => Commands.Run(() => Importing.Pick(ImportKind.Object));
        Things.DeleteWanted += Importing.Delete;
        Textures.ImportWanted += () => Commands.Run(() => Importing.Pick(ImportKind.Texture));
        Textures.DeleteWanted += Importing.Delete;
        PaintOptions.TexturesWanted += () => Workspaces.Reveal(PanelKind.Textures, open: true);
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
        Properties.DeleteWanted += () => Open?.Tools.Delete();
    }

    private async Task Start()
    {
        if ((StartFolder ?? settings.Clients.FirstOrDefault(Directory.Exists)) is { } folder)
            await Commands.Do(() => Clients.OpenFolder(folder));
        if (Open is null && StartMap is not null)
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
            UpdateState();
        };
        map.SceneChanged += Info.Show;
        map.Failed += why => Hint("The picture of the map could not be brought up to date: " + why);
        map.Tools.Refused += why => Hint(why);
        View.Map = map;
        Overview.Map = map;
        ShowPictures();
        GiveToPanels(map);
        ToolChoice.TakeFirst(map);
        Message.IsVisible = false;
        if (FocusManager?.GetFocusedElement() is null)
            View.Focus(); // the list of maps keeps it, to go on looking through them
        Maps.Open = map.Item;
        Info.Map = map;
        UpdateState();
        Status.ShowZoom();
    }

    private void GiveToPanels(OpenMap map)
    {
        Properties.Editor = map.Editor;
        Things.Map = map.State;
        BackgroundPanel.PieceSize = map.Project.Info.PieceSize;
        BackgroundPanel.Files = map.Files;
        BackgroundPanel.Map = map.State;
        Painting.Map = map;
        map.Tools.Cells.Picked += CellOptions.Choose;
        map.Tools.Wait = () => Slow.Runs;
        map.Tools.Stopped += () => ToolChoice.Choose(ToolKind.Select);
        map.Tools.Beginning += () =>
        {
            Layers.ShowFor(map.Tools.Kind); // it may have been hidden since the tool was taken
            if (map.Tools.Place.Thing is { } thing)
                Layers.Show(thing);
        };
        bool any = false;
        map.Edited += () =>
        {
            Things.Map = BackgroundPanel.Map = map.State;
            // when something gets selected its fields come to the front, but only then
            bool now = !map.Editor.Selection.IsEmpty;
            if (now && !any && map.Tools.Kind < ToolKind.Paint)
                Workspaces.Reveal(PanelKind.Properties, open: false);
            any = now;
        };
    }

    internal void LetGoOfMap()
    {
        Installing.LetGoOfMap();
        Slow.Stop();
        Popups.Hide();
        Keys.ReleaseArrows();
        Painting.Map = null;
        Properties.Editor = null;
        Things.Map = BackgroundPanel.Map = null;
        BackgroundPanel.Files = null;
        Things.PutAway();
        Layers.Forget();
        View.Map = null;
        Overview.Map = null;
        Maps.Open = null;
        Open = null;
        Info.Map = null;
        ShowPictures();
        Status.ShowZoom();
        ToolChoice.Show();
        UpdateState();
    }

    /// <summary>With a map open they also have the pictures of its project.</summary>
    internal void ShowPictures() => Things.Pictures = Textures.Pictures = BackgroundPanel.Pictures = Properties.Pictures =
        PaintOptions.Pictures = Open?.Thumbnails ?? Client?.Pictures;

    /// <summary>Ends what the user is in the middle of: a field being typed in, held arrow keys, a mouse action.</summary>
    internal void Finish()
    {
        if (FocusManager?.GetFocusedElement() is TextBox box && Properties.IsVisualAncestorOf(box))
            View.Focus();
        Keys.ReleaseArrows();
        Open?.Tools.Finish();
        BackgroundPanel.Finish();
    }

    internal void ShowBackgrounds()
    {
        Workspaces.Reveal(PanelKind.Layers, open: true);
        RightTabs.SelectedItem = BackgroundsTab;
    }

    private void ShowLayers()
    {
        View.Layers = MapLayers.Edge | Layers.On;
        View.Hidden = Layers.Hidden;
        foreach (var (box, layer) in LayerBoxes)
            box.IsChecked = Layers.On.HasFlag(layer);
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
        Info.AfterEdit();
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
        MovingBox.IsChecked = settings.Moving;
        CellOptions.Settings = PaintOptions.Settings = settings;
        Things.Recent = settings.Recent;
        Textures.Recent = settings.RecentTextures;
    }

    private void KeepSettings()
    {
        settings.Layers = Layers.Wanted;
        settings.Moving = MovingBox.IsChecked == true;
        settings.Save();
        Workspaces.Save();
    }
}
