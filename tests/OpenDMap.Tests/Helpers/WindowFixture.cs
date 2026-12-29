using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using Dialogs = OpenDMap.App.Dialogs;

namespace OpenDMap.Tests;

/// <summary>The real dialogs of the window, except those that belong to Windows: there each test says what was picked.</summary>
internal class Pickers : Dialogs
{
    public string? Client, Project, SavePlace, ServerPlace;
    public string[] Pictures = [];
    /// <summary>The test is over; nothing is asked or saved any more.</summary>
    public bool Over;

    public override Task<int> Choose(Window owner, string text, params string[] buttons) =>
        Over ? Task.FromResult(1) : base.Choose(owner, text, buttons);
    public override Task<string?> PickClient(Window owner, string? start) => Task.FromResult(Client);
    public override Task<string?> PickProject(Window owner) => Task.FromResult(Project);
    public override Task<string?> PickSave(Window owner, string name, string? folder) => Task.FromResult(SavePlace);
    public override Task<string?> PickServerMap(Window owner, string name) => Task.FromResult(ServerPlace);
    public override Task<IReadOnlyList<string>> PickPictures(Window owner) => Task.FromResult<IReadOnlyList<string>>(Pictures);
}

/// <summary>Answers the window's questions as each test wants, and notes what was asked.</summary>
internal sealed class Answers : Pickers
{
    public List<string> Asked { get; } = [];
    public Func<string, Task<int>> OnChoose = text => Task.FromException<int>(new InvalidOperationException("Not expected: " + text));
    public Func<GameClient, ClientFacts, NewMap?> OnNewMap = (_, _) => null;
    public Func<string, (string, uint)?> OnCopyMap = _ => null;
    public Func<MapProject, GameClient, ClientFacts, InstallResult> OnInstall = (_, _, _) => InstallResult.Cancelled;
    public Func<GameClient, MapProject?, bool> OnInstalls = (_, _) => false;
    public Func<IReadOnlyList<LostProject>, (LostProject?, LostChoice)> OnBringBack = _ => (null, LostChoice.Later);
    public Task<IReadOnlyList<Finding>>? Findings;
    public Action<Finding>? GoTo;

    public int Choice
    {
        set => OnChoose = _ => Task.FromResult(value);
    }

    public override Task<int> Choose(Window owner, string text, params string[] buttons)
    {
        Asked.Add(text);
        return OnChoose(text);
    }

    private T Note<T>(string what, T answer)
    {
        Asked.Add(what);
        return answer;
    }

    public override Task<NewMap?> NewMap(Window owner, GameClient client, ClientFacts facts) =>
        Task.FromResult(Note("new", OnNewMap(client, facts)));
    public override Task<(string Name, uint Number)?> CopyMap(Window owner, GameClient client, string from) =>
        Task.FromResult(Note("copy", OnCopyMap(from)));
    public override Task Export(Window owner, MapProject project, GameClient client, Task<IReadOnlyList<Finding>> findings) =>
        Note("export", Findings = findings);
    public override Task<InstallResult> Install(Window owner, MapProject project, GameClient client, ClientFacts facts,
        Task<IReadOnlyList<Finding>> findings) =>
        Task.Run(() => Note("install", OnInstall(project, client, facts)));
    public override Task<bool> Installs(Window owner, GameClient client, MapProject? open) =>
        Task.FromResult(Note("installs", OnInstalls(client, open)));
    public override Task<(LostProject? Which, LostChoice Choice)> BringBack(Window owner, IReadOnlyList<LostProject> lost) =>
        Task.FromResult(Note("bring back", OnBringBack(lost)));
    public override Window? Check(Window owner, Task<IReadOnlyList<Finding>> findings, Action<Finding> goTo)
    {
        (Findings, GoTo) = (Note("check", findings), goTo);
        return null;
    }
    public override Task<string?> PickSave(Window owner, string name, string? folder) =>
        Task.FromResult(Note("save as " + name, SavePlace));
}

/// <summary>A window on a client, with folders of its own for settings, autosaves and projects.</summary>
internal sealed class WindowFixture : IDisposable
{
    private readonly bool ownFolder;
    public string Folder { get; }
    public string Autosaves => Path.Combine(Folder, "autosave");
    public Pickers Pickers { get; }
    /// <summary>What stands in for the dialogs, unless the real ones are used.</summary>
    public Answers Answers => (Answers)Pickers;
    public MainWindow Window { get; }
    public MapView View { get; }
    public OpenMap Map => View.Map ?? throw new InvalidOperationException("No map is open.");
    public MapState State => Map.State;
    public MapEditor Editor => Map.Editor;

    /// <param name="client">Opened at the start; null: the one the settings know, if any.</param>
    /// <param name="realDialogs">With the real dialogs, and an autosave that doesn't wait 5 seconds.</param>
    public WindowFixture(string? client, string? folder = null, bool realDialogs = false)
    {
        Pickers = realDialogs ? new Pickers() : new Answers();
        (Folder, ownFolder) = (folder ?? Directory.CreateTempSubdirectory("opendmap-window").FullName, folder is null);
        var autosave = realDialogs
            ? new Autosave(Autosaves) { Every = TimeSpan.FromMilliseconds(20), Quiet = TimeSpan.FromMilliseconds(40) } : new(Autosaves);
        var settings = Settings.Load(Path.Combine(Folder, "settings.json"));
        if (!File.Exists(settings.File)) // so that the map is as high as it was before there were panels below it
            (settings.Height, settings.X, settings.Y) = (settings.Height + UsualPanels.BottomHeight, 0, 0);
        Window = new(settings, autosave, Pickers) { StartFolder = client };
        View = Get<MapView>("View");
        Window.Show();
    }

    /// <summary>A test in a window that shows a map of a made-up client.</summary>
    /// <param name="before">What is done to the client before it is opened.</param>
    public static Task On(string map, Func<WindowFixture, TinyClient, Task> test, Action<TinyClient>? before = null,
        bool realDialogs = false) =>
        On(TinyKind.Json, map, test, before, realDialogs);

    public static Task On(TinyKind kind, string map, Func<WindowFixture, TinyClient, Task> test, Action<TinyClient>? before = null,
        bool realDialogs = false) => Headless.Run(async () =>
    {
        using var client = new TinyClient(kind);
        before?.Invoke(client);
        using var fixture = new WindowFixture(client.Folder, realDialogs: realDialogs);
        await fixture.Open(map);
        await test(fixture, client);
    });

    /// <summary>A control by its name, also one that a panel or strip has made for itself.</summary>
    public T Get<T>(string name) where T : Control => Window.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new InvalidOperationException("There is no " + name);

    public void Size(double width, double height = 852)
    {
        (Window.Width, Window.Height) = (width, height);
        Dispatcher.UIThread.RunJobs();
        Window.UpdateLayout();
    }

    internal void Reveal(PanelKind kind) => Window.Workspaces.Reveal(kind, open: true);
    internal bool InFront(PanelKind kind) => Window.Workspaces.InFront(kind);

    /// <summary>Two rows of panels as wide as they can be, one at each side.</summary>
    internal void WideSides()
    {
        Window.Area.Change(layout => layout.Move([PanelKind.Layers], new(DropKind.Row, new(PanelSide.Left, 0, 0), 0))
            .SetSize(PanelSide.Left, 0, PanelLimits.MostSide).SetSize(PanelSide.Right, 0, PanelLimits.MostSide));
        Window.UpdateLayout();
    }

    public Task Ready() => Until(() => Window.Acts.All(a => a.WhyNot() != "Still busy"), "for the window");

    /// <summary>The map is drawn as it is now.</summary>
    public Task Settled() => Until(() => Map.Scene.FitsObjectsOf(State) && Map.Frame.Ghosts.IsEmpty, "for the scene");

    /// <summary>Opens a map by a click into the list and looks at its middle in true size.</summary>
    public async Task Open(string name)
    {
        await Until(() => Get<ListBox>("MapList").ItemCount > 0 && Get<Button>("OpenButton").IsEnabled, "for the client");
        PickMap(name);
        await Until(() => View.Map?.Project.Info.Name == name, "for the map");
        await Ready();
        View.CenterOn(State.Places.PixelWidth / 2, State.Places.PixelHeight / 2, 1);
    }

    /// <summary>Where a cell is in the window; <paramref name="up"/>: so many map pixels above its middle.</summary>
    public Point At(int x, int y, int up = 0)
    {
        var (atX, atY) = State.Places.CellMiddle(x, y);
        var seen = View.Window;
        return View.TranslatePoint(new((atX - seen.X) * seen.Zoom, (atY - up - seen.Y) * seen.Zoom), Window)!.Value;
    }

    public void Move(Point at, RawInputModifiers keys = 0) => Window.MouseMove(at, keys);
    public void Down(Point at, MouseButton button = MouseButton.Left, RawInputModifiers keys = 0)
    {
        Window.MouseMove(at, keys);
        Window.MouseDown(at, button, keys);
    }
    public void Up(Point at, MouseButton button = MouseButton.Left, RawInputModifiers keys = 0) => Window.MouseUp(at, button, keys);

    public void Click(Point at, MouseButton button = MouseButton.Left, RawInputModifiers keys = 0)
    {
        Down(at, button, keys);
        Up(at, button, keys);
    }

    public void Drag(Point from, Point to, MouseButton button = MouseButton.Left, RawInputModifiers keys = 0)
    {
        var held = keys | (button == MouseButton.Left ? RawInputModifiers.LeftMouseButton : RawInputModifiers.RightMouseButton);
        Down(from, button, keys);
        for (int i = 1; i <= 8; i++)
            Window.MouseMove(from + (to - from) * i / 8, held);
        Up(to, button, keys);
    }

    /// <summary>A click on a button of the window, wherever it is.</summary>
    public void Press(string name)
    {
        var button = Get<Control>(name);
        Window.UpdateLayout();
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, name + " can't be clicked");
        Hand.Click(Window, button);
    }

    /// <summary>The entries of the menu that is open, without the heads in the bar.</summary>
    public MenuItem[] Entries =>
        [.. Window.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible && m.Parent is not MenuBar)];

    /// <summary>Opens a menu of the bar.</summary>
    public async Task OpenMenu(string name)
    {
        Hand.Click(Window, Get<MenuBar>("MenuBar").Items.OfType<MenuItem>().Single(m => (string)m.Header! == "_" + name));
        await Until(() => Entries.Length > 0, "the menu");
    }

    /// <summary>An entry of the menu that is open.</summary>
    public MenuItem Entry(string text) => Entries.Single(e => (string)e.Header! == text);

    /// <summary>Something from the bar, in whichever menu it stands.</summary>
    public async Task Menu(string entry)
    {
        await OpenMenu(OpenDMap.App.Menus.All.Single(m => m.Entries.Contains(entry)).Name);
        Hand.Click(Window, Entry(entry));
    }

    /// <summary>Clicks on a thing in the library.</summary>
    public async Task Pick(string name)
    {
        var panel = Get<LibraryPanel>("Things");
        await Until(() => panel.Library is not null, "the library");
        Window.UpdateLayout();
        var list = panel.GetVisualDescendants().OfType<ListBox>().Single();
        var item = list.Items.OfType<LibraryItem>().Single(i => i.Name == name);
        list.ScrollIntoView(item);
        Window.UpdateLayout();
        Hand.Click(Window, list.ContainerFromItem(item)!);
    }

    /// <summary>A click on a texture of the panel, by the name in its tip.</summary>
    public async Task Texture(string name)
    {
        var panel = Get<TexturePanel>("Textures");
        await Until(() => panel.Textures is not null, "the textures");
        Window.UpdateLayout();
        var list = panel.GetVisualDescendants().OfType<ListBox>().Single();
        for (int line = 0; Shown() is null && line < list.ItemCount; line++)
        {
            list.ScrollIntoView(line);
            Window.UpdateLayout();
        }
        Hand.Click(Window, Shown() ?? throw new InvalidOperationException("There is no texture " + name));

        Control? Shown() => panel.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.IsEffectivelyVisible && ToolTip.GetTip(c) as string == name);
    }

    /// <summary>Chooses a map in the list, whatever the window is doing.</summary>
    public void PickMap(string name)
    {
        var list = Get<ListBox>("MapList");
        list.SelectedItem = list.Items.OfType<MapItem>().Single(m => m.Name == name);
    }

    /// <summary>A box for a property of what is selected; <paramref name="part"/>: which one of its line.</summary>
    public TextBox Field(string name, int part = 0)
    {
        Reveal(PanelKind.Properties);
        Window.UpdateLayout();
        return Fields.Where(f => AutomationProperties.GetName(f)!.StartsWith(name)).ElementAt(part);
    }

    /// <summary>All boxes that can be seen in Properties.</summary>
    public TextBox[] Fields => [.. Get<PropertyPanel>("Properties").GetVisualDescendants().OfType<TextBox>()];

    /// <summary>The row of the background that is the furthest back.</summary>
    public LayerRow Background()
    {
        Window.UpdateLayout();
        return Get<LayerPanel>("LayerPanel").GetVisualDescendants().OfType<LayerRow>().Last(r => r.Item != 0);
    }

    public void Type(string box, string text)
    {
        Window.UpdateLayout();
        Hand.Type(Window, Get<Control>(box).GetVisualDescendants().OfType<TextBox>().First(), text);
    }

    /// <summary>An edit like any other.</summary>
    public void Block(int x) => Editor.Apply("Block", s => CellEdits.Set(s, [(x, 1)], new(CellField.Blocked, 1)));

    /// <summary>What the status line says about what was just done.</summary>
    public string? Hint => Get<TextBlock>("HintText") is { IsVisible: true } hint ? hint.Text : null;
    /// <summary>What the left of the status line says.</summary>
    public string? Said => Hint ?? Get<TextBlock>("ToolText").Text;

    /// <summary>A dialog of the window, once it is there.</summary>
    public async Task<T> Dialog<T>() where T : Window
    {
        await Until(() => Window.OwnedWindows.OfType<T>().Any(), typeof(T).Name);
        return Window.OwnedWindows.OfType<T>().Single();
    }

    public void Key(Key key, RawInputModifiers keys = 0)
    {
        KeyDown(key, keys);
        KeyUp(key, keys);
    }
    public void KeyDown(Key key, RawInputModifiers keys = 0) => Window.KeyPress(key, keys, PhysicalKey.None, null);
    public void KeyUp(Key key, RawInputModifiers keys = 0) => Window.KeyRelease(key, keys, PhysicalKey.None, null);

    public Placed Thing(int x, int y) => State.Objects.Single(p => p.Thing is CoverObject c && (c.X, c.Y) == (x, y));

    /// <summary>Saves the window as a picture to look at, if a folder for them is given.</summary>
    public void Picture(string name)
    {
        Dispatcher.UIThread.RunJobs();
        Headless.Shoot(Window, name);
    }

    public async Task Close()
    {
        bool closed = false;
        Window.Closed += (_, _) => closed = true;
        Window.Close();
        await Until(() => closed, "for the window to close");
    }

    public void Dispose()
    {
        if (Window.IsVisible)
        {
            Pickers.Over = true;
            if (Pickers is Answers answers)
                answers.Choice = 1; // don't save
            foreach (var dialog in Window.OwnedWindows.ToList()) // left open by a test that failed
                dialog.Close();
            Window.Close();
            for (var time = Stopwatch.StartNew(); Window.IsVisible && time.Elapsed < TimeSpan.FromSeconds(10); Thread.Sleep(5))
                Dispatcher.UIThread.RunJobs();
        }
        if (ownFolder)
            SafeFiles.Retry(() => Directory.Delete(Folder, true));
    }
}
