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
    internal LayerBoxes Layers { get; }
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
        Status = new(View, GoBox, ToolText, HintText, CellText, ZoomText);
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
        Layers = new((BackgroundsBox, MapLayers.Backgrounds), (GroundBox, MapLayers.Ground), (LyingBox, MapLayers.Lying),
            (StandingBox, MapLayers.Standing), (GridBox, MapLayers.Grid), (BlockedBox, MapLayers.Blocked), (HeightsBox, MapLayers.Heights),
            (GroundTypesBox, MapLayers.GroundTypes), (ExitsBox, MapLayers.Exits),
            (EffectsBox, MapLayers.Effects), (SoundsBox, MapLayers.Sounds));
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
        MovingBox.IsCheckedChanged += (_, _) => View.Moving = MovingBox.IsChecked == true;
        Overview.View = View;
        Parts.SizeChanged += (_, e) => LimitSides(e.NewSize.Width);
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
        Opened += async (_, _) => await Start();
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
        PaintOptions.TexturesWanted += () => LeftTabs.SelectedItem = TexturesTab;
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
                RightTabs.SelectedItem = PropertiesTab;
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
        Layers.ShowFor(ToolKind.View);
        Layers.TurnOff(MapLayers.Grid);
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

    private void ShowLayers()
    {
        View.Layers = MapLayers.Edge | Layers.On;
        Edits.LetGoOfHidden();
    }

    /// <summary>What goes with every edit and command: the title, what can be done now, and the status line.</summary>
    internal void UpdateState()
    {
        acts.Update();
        SelectedText.Text = $"{Open?.Editor.Selection.Count} selected";
        string name = Open?.Project.Info.Name ?? "";
        bool unsaved = Open?.Editor.Unsaved == true;
        Title = Open is null ? "OpenDMap" : $"{name}{(unsaved ? " *" : "")} - OpenDMap";
        ProjectText.Text = unsaved ? $"{name}, not saved" : name;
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
        Width = Math.Max(settings.Width, MinWidth);
        Height = Math.Max(settings.Height, MinHeight);
        if (settings.Maximized)
            WindowState = WindowState.Maximized;
        SetWidth(Parts.ColumnDefinitions[0], settings.Left);
        SetWidth(Parts.ColumnDefinitions[2], settings.Right);
        Layers.On = settings.Layers;
        MovingBox.IsChecked = settings.Moving;
        CellOptions.Settings = PaintOptions.Settings = settings;
        Things.Recent = settings.Recent;
        Textures.Recent = settings.RecentTextures;

        static void SetWidth(ColumnDefinition side, double width) => side.Width = new(Math.Clamp(width, side.MinWidth, side.MaxWidth));
    }

    private void KeepSettings()
    {
        settings.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.Width = Width;
            settings.Height = Height;
        }
        settings.Left = Parts.ColumnDefinitions[0].Width.Value;
        settings.Right = Parts.ColumnDefinitions[2].Width.Value;
        settings.Layers = Layers.Wanted;
        settings.Moving = MovingBox.IsChecked == true;
        settings.Save();
    }

    /// <summary>In a small window, wide side panels would push buttons out of it.</summary>
    private void LimitSides(double width)
    {
        const double most = 500;
        foreach (var side in (ColumnDefinition[])[Parts.ColumnDefinitions[0], Parts.ColumnDefinitions[2]])
            side.MaxWidth = Math.Clamp((width - Parts.ColumnDefinitions[1].MinWidth) / 2, side.MinWidth, most);
    }
}
