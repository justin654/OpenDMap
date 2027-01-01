using Avalonia.Threading;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The map project open in an MCP target.</summary>
internal sealed record McpMapSnapshot(MapProject Project, LayeredFiles Files, MapScene Scene)
{
    public MapState State => Project.Editor.State;
}

/// <summary>Which map <see cref="IMcpTarget.OpenMapAsync"/> opens; <c>Discard</c> drops unsaved work on the open one.</summary>
internal abstract record MapRequest(bool Discard)
{
    public sealed record File(string Path, bool Discard) : MapRequest(Discard);
    public sealed record Create(NewMap Map, bool Discard) : MapRequest(Discard);
    public sealed record FromClient(MapItem Item, uint? Number, bool Discard) : MapRequest(Discard);
}

/// <summary>
/// Where <see cref="McpToolExecutor"/> finds its client and map: the running <see cref="MainWindow"/> (with redraws and undo steps)
/// or the in-process <see cref="HeadlessMcpTarget"/>.
/// </summary>
internal interface IMcpTarget
{
    string Mode { get; }
    bool AllowEdits { get; }
    bool AllowExports { get; }

    Task<(OpenClient? Client, IReadOnlyList<Preset> Presets)> GetClientAsync();
    Task<string> OpenClientFolderAsync(string folder);
    Task<McpMapSnapshot?> GetMapAsync();
    Task<McpMapSnapshot> OpenMapAsync(MapRequest request);

    /// <summary>Runs <paramref name="edit"/> on the open map where the map lives; <paramref name="step"/> names it for the user.</summary>
    Task EditAsync(string step, Action<McpMapSnapshot> edit);

    Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, int[]? selectIds);
}

/// <summary>In-process MCP target, used when no OpenDMap window is listening (or <c>--headless</c> is passed).</summary>
internal sealed class HeadlessMcpTarget : IMcpTarget, IDisposable
{
    private readonly Settings settings;
    private readonly McpCommand.McpOptions options;
    private readonly List<Preset> presets;
    private OpenClient? client;
    private MapProject? project;
    private LayeredFiles? files;
    private McpMapSnapshot? snapshot;

    public HeadlessMcpTarget(McpCommand.McpOptions options, Settings? customSettings = null)
    {
        this.options = options;
        settings = customSettings ?? Settings.Load(Settings.UsualFile);
        presets = PresetStore.LoadOrEmpty(Path.Combine(Path.GetDirectoryName(settings.File) ?? AppContext.BaseDirectory, "presets.json"));
        string? folder = options.ClientFolder ?? settings.Clients.FirstOrDefault(Directory.Exists);
        try
        {
            if (Directory.Exists(folder))
                client = new OpenClient(folder);
            if (client is { } c && File.Exists(options.ProjectPath))
                Open(c, MapProject.Open(options.ProjectPath, () => c.Library.GetAwaiter().GetResult().Facts.SortsLying, CancellationToken.None));
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
        }
    }

    public string Mode => "headless";
    public bool AllowEdits => options.ForceReadOnly != true && settings.McpAllowEdits;
    public bool AllowExports => options.ForceAllowExports ?? settings.McpAllowExports;

    public Task<(OpenClient? Client, IReadOnlyList<Preset> Presets)> GetClientAsync() => Task.FromResult<(OpenClient?, IReadOnlyList<Preset>)>((client, presets));

    public Task<string> OpenClientFolderAsync(string folder)
    {
        if (!Directory.Exists(folder))
            throw new GameFileException($"Client folder does not exist: {folder}");
        var opened = new OpenClient(folder);
        client?.Dispose();
        client = opened;
        (project, files, snapshot) = (null, null, null);
        return Task.FromResult(opened.Files.Root);
    }

    public Task<McpMapSnapshot?> GetMapAsync() => Task.FromResult(Snapshot());

    public async Task<McpMapSnapshot> OpenMapAsync(MapRequest request)
    {
        var c = client ?? throw new InvalidOperationException("No Conquer client folder is open. Pass clientFolder to open_map or --client on launch.");
        var lib = await c.Library;
        Func<bool> sortsLying = () => lib.Facts.SortsLying;
        return Open(c, request switch
        {
            MapRequest.File f => MapProject.Open(f.Path, sortsLying, CancellationToken.None),
            MapRequest.Create n => MapProject.Create(c.Files, n.Map, sortsLying),
            MapRequest.FromClient m => MapProject.FromClient(c.Files, m.Item.File, m.Number, m.Item.PieceSize, sortsLying),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        });
    }

    public Task EditAsync(string step, Action<McpMapSnapshot> edit)
    {
        edit(Snapshot() ?? throw new InvalidOperationException(McpToolExecutor.NoMap));
        return Task.CompletedTask;
    }

    public Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, int[]? selectIds) => Task.FromResult(false);

    public void Dispose() => client?.Dispose();

    private McpMapSnapshot Open(OpenClient c, MapProject opened)
    {
        (project, files) = (opened, opened.FilesOver(c.Files));
        opened.BringFiles(opened.Editor.State);
        return Snapshot()!;
    }

    /// <summary>The open map, with its scene rebuilt whenever an edit has replaced the state.</summary>
    private McpMapSnapshot? Snapshot()
    {
        if (project is null || files is null)
            return null;
        if (snapshot?.Project != project || !ReferenceEquals(snapshot.Scene.State, project.Editor.State))
            snapshot = new(project, files, MapScene.Build(project.Editor.State, files, project.Info.PieceSize));
        return snapshot;
    }
}

/// <summary>Runs MCP tools against the open <see cref="MainWindow"/> on the Avalonia UI thread.</summary>
internal sealed class LiveWindowMcpTarget(MainWindow window, Settings settings) : IMcpTarget
{
    public string Mode => "live_window";
    public bool AllowEdits => settings.McpAllowEdits;
    public bool AllowExports => settings.McpAllowExports;

    public Task<(OpenClient? Client, IReadOnlyList<Preset> Presets)> GetClientAsync() =>
        Dispatcher.UIThread.InvokeAsync(() => (window.Client, (IReadOnlyList<Preset>)[.. window.Presets.All])).GetTask();

    public Task<string> OpenClientFolderAsync(string folder) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (!Directory.Exists(folder))
            throw new GameFileException($"Client folder does not exist: {folder}");
        EnsureIdle();
        if (window.Open?.Editor.Unsaved == true)
            throw new InvalidOperationException("The open map in OpenDMap has unsaved changes. Ask the user to save or discard first.");
        await window.Commands.Do(() => window.Clients.OpenFolder(folder));
        return window.Client?.Files.Root ?? throw new GameFileException($"Could not open client folder: {folder}");
    });

    public Task<McpMapSnapshot?> GetMapAsync() => Dispatcher.UIThread.InvokeAsync(Snapshot).GetTask();

    public Task<McpMapSnapshot> OpenMapAsync(MapRequest request) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        EnsureIdle();
        await (request switch
        {
            MapRequest.File f => window.Projects.OpenPath(f.Path),
            MapRequest.Create n => window.Projects.OpenCreated(n.Map, holdsWork: n.Discard),
            MapRequest.FromClient m => window.Projects.OpenClientMap(m.Item, holdsWork: m.Discard),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        });
        var opened = Snapshot() ?? throw new InvalidOperationException("Map could not be opened in OpenDMap.");
        window.Hint($"MCP: Opened {opened.Project.Info.Name}");
        return opened;
    });

    public Task EditAsync(string step, Action<McpMapSnapshot> edit) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        EnsureIdle();
        edit(Snapshot() ?? throw new InvalidOperationException(McpToolExecutor.NoMap));
        window.UpdateState();
        window.Hint($"MCP: {step}");
    }).GetTask();

    public Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, int[]? selectIds) => Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (window.Open is not { } open)
            return false;
        var (x, y) = open.State.Places.CellMiddle(Math.Clamp(cellX, 0, open.State.Cells.Width - 1), Math.Clamp(cellY, 0, open.State.Cells.Height - 1));
        window.View.CenterOn(x, y, zoom);
        if (selectIds is not null)
            open.Editor.Selection = [.. selectIds];
        return true;
    }).GetTask();

    private McpMapSnapshot? Snapshot() => window.Open is { } open ? new(open.Project, open.Files, open.Scene) : null;

    private void EnsureIdle()
    {
        if (window.Slow.Runs || window.Commands.Busy || window.Projects.Loading)
            throw new InvalidOperationException("OpenDMap is currently busy with another task; retry in a moment.");
    }
}
