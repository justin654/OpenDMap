using System.Collections.Immutable;
using Avalonia.Threading;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>Snapshot of the active map project exposed to MCP tools.</summary>
internal sealed record McpMapSnapshot(
    MapProject Project,
    LayeredFiles Files,
    MapScene Scene);

/// <summary>
/// Unified target interface allowing <see cref="McpToolExecutor"/> to run identically against either a live running
/// <see cref="MainWindow"/> (with UI redraws and Ctrl+Z Undo steps) or a standalone <see cref="HeadlessMcpTarget"/>.
/// </summary>
internal interface IMcpTarget
{
    string Mode { get; }
    bool AllowEdits { get; }
    bool AllowExports { get; }

    Task<(OpenClient? Client, Library? Library, TextureLibrary? Textures, IReadOnlyList<Preset> Presets)> GetClientContextAsync(CancellationToken stop);
    Task<string> OpenClientFolderAsync(string folder, CancellationToken stop);
    Task<McpMapSnapshot?> GetMapAsync(CancellationToken stop);
    Task<McpMapSnapshot> OpenOrCreateMapAsync(
        string? mapNameOrId,
        string? projectPath,
        NewMap? createNew,
        bool discardUnsaved,
        CancellationToken stop);
    Task<MapState> ApplyEditAsync(
        string stepName,
        Func<McpMapSnapshot, MapState> transform,
        ImmutableDictionary<string, byte[]>? extraOwnFiles,
        ImmutableArray<int>? newSelection,
        CancellationToken stop);
    Task RunToolEditAsync(string hintText, Action<MapEditor, LayeredFiles, MapScene> runOnEditor, CancellationToken stop);
    Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, ImmutableArray<int>? selectIds, CancellationToken stop);
    Task<byte[]> RenderPreviewPngAsync(
        int width,
        int height,
        (double X, double Y, double Zoom)? view,
        MapLayers layers,
        (int StartX, int StartY)? jumpReachOrigin,
        long timeMs,
        CancellationToken stop);
    Task SaveProjectAsync(string path, CancellationToken stop);
}

/// <summary>Standalone in-process MCP target used when no OpenDMap GUI window bridge is active (or <c>--headless</c> is passed).</summary>
internal sealed class HeadlessMcpTarget : IMcpTarget, IDisposable
{
    private readonly SemaphoreSlim mutex = new(1, 1);
    private readonly Settings settings;
    private readonly McpCommand.McpOptions options;
    private readonly List<Preset> presets;
    private OpenClient? client;
    private MapProject? project;
    private LayeredFiles? layeredFiles;
    private MapScene? cachedScene;
    private MapState? cachedSceneState;

    public HeadlessMcpTarget(McpCommand.McpOptions options, Settings? customSettings = null)
    {
        this.options = options;
        settings = customSettings ?? Settings.Load(Settings.UsualFile);
        string presetFile = Path.Combine(Path.GetDirectoryName(settings.File) ?? AppContext.BaseDirectory, "presets.json");
        presets = PresetStore.LoadOrEmpty(presetFile);

        string? initialClient = options.ClientFolder
            ?? settings.Clients.FirstOrDefault(Directory.Exists);
        if (!string.IsNullOrWhiteSpace(initialClient) && Directory.Exists(initialClient))
        {
            try
            {
                client = new OpenClient(initialClient);
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(options.ProjectPath) && File.Exists(options.ProjectPath) && client is not null)
        {
            try
            {
                var libTask = client.Library;
                project = MapProject.Open(options.ProjectPath, () => libTask.GetAwaiter().GetResult().Facts.SortsLying, CancellationToken.None);
                layeredFiles = project.FilesOver(client.Files);
                project.BringFiles(project.Editor.State);
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
            }
        }
    }

    public string Mode => "headless";
    public bool AllowEdits => options.ForceReadOnly != true && settings.McpAllowEdits;
    public bool AllowExports => options.ForceAllowExports ?? settings.McpAllowExports;

    public async Task<(OpenClient? Client, Library? Library, TextureLibrary? Textures, IReadOnlyList<Preset> Presets)> GetClientContextAsync(CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        OpenClient? c = client;
        mutex.Release();
        if (c is null)
            return (null, null, null, presets);
        var lib = await c.Library;
        var tex = await c.Textures;
        return (c, lib, tex, presets);
    }

    public async Task<string> OpenClientFolderAsync(string folder, CancellationToken stop)
    {
        if (!Directory.Exists(folder))
            throw new GameFileException($"Client folder does not exist: {folder}");
        await mutex.WaitAsync(stop);
        try
        {
            var opened = new OpenClient(folder);
            client?.Dispose();
            client = opened;
            project = null;
            layeredFiles = null;
            cachedScene = null;
            cachedSceneState = null;
            return opened.Files.Root;
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<McpMapSnapshot?> GetMapAsync(CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            return EnsureSnapshotLocked();
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<McpMapSnapshot> OpenOrCreateMapAsync(
        string? mapNameOrId,
        string? projectPath,
        NewMap? createNew,
        bool discardUnsaved,
        CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            if (client is null)
                throw new InvalidOperationException("No Conquer client folder is open. Pass clientFolder to open_map or --client on launch.");
            if (project?.Editor.Unsaved == true && !discardUnsaved)
                throw new InvalidOperationException("Current headless project has unsaved edits. Save it first or pass discardUnsaved=true.");

            var lib = await client.Library;
            Func<bool> sortsLying = () => lib.Facts.SortsLying;

            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                project = MapProject.Open(projectPath, sortsLying, stop);
            }
            else if (createNew is not null)
            {
                project = MapProject.Create(client.Files, createNew, sortsLying);
            }
            else if (!string.IsNullOrWhiteSpace(mapNameOrId))
            {
                var item = ResolveClientMap(client, mapNameOrId);
                uint? num = uint.TryParse(mapNameOrId, out uint parsed) ? parsed
                    : client.Files.Maps.FirstOrDefault(m => GameText.PathKey(m.File) == GameText.PathKey(item.File))?.Id;
                project = MapProject.FromClient(client.Files, item.File, num, item.PieceSize, sortsLying);
            }
            else
            {
                throw new ArgumentException("Specify mapNameOrId, projectPath, or createNew.");
            }

            layeredFiles = project.FilesOver(client.Files);
            project.BringFiles(project.Editor.State);
            cachedScene = null;
            cachedSceneState = null;
            return EnsureSnapshotLocked()!;
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<MapState> ApplyEditAsync(
        string stepName,
        Func<McpMapSnapshot, MapState> transform,
        ImmutableDictionary<string, byte[]>? extraOwnFiles,
        ImmutableArray<int>? newSelection,
        CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            var snap = EnsureSnapshotLocked() ?? throw new InvalidOperationException("No map is open. Call open_map first.");
            if (extraOwnFiles is { IsEmpty: false })
                snap.Files.Add(extraOwnFiles);
            snap.Project.Editor.Apply($"MCP: {stepName}", _ => transform(snap));
            if (newSelection is { } sel)
                snap.Project.Editor.Selection = [.. sel];
            cachedScene = null;
            cachedSceneState = null;
            return snap.Project.Editor.State;
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task RunToolEditAsync(string hintText, Action<MapEditor, LayeredFiles, MapScene> runOnEditor, CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            var snap = EnsureSnapshotLocked() ?? throw new InvalidOperationException("No map is open. Call open_map first.");
            runOnEditor(snap.Project.Editor, snap.Files, snap.Scene);
            cachedScene = null;
            cachedSceneState = null;
        }
        finally
        {
            mutex.Release();
        }
    }

    public Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, ImmutableArray<int>? selectIds, CancellationToken stop) =>
        Task.FromResult(false);

    public async Task<byte[]> RenderPreviewPngAsync(
        int width,
        int height,
        (double X, double Y, double Zoom)? view,
        MapLayers layers,
        (int StartX, int StartY)? jumpReachOrigin,
        long timeMs,
        CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            var snap = EnsureSnapshotLocked() ?? throw new InvalidOperationException("No map is open. Call open_map first.");
            return RenderSceneToPng(snap.Files, snap.Scene, width, height, view, layers, jumpReachOrigin, timeMs);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task SaveProjectAsync(string path, CancellationToken stop)
    {
        await mutex.WaitAsync(stop);
        try
        {
            var snap = EnsureSnapshotLocked() ?? throw new InvalidOperationException("No map is open. Call open_map first.");
            snap.Project.Save(path);
        }
        finally
        {
            mutex.Release();
        }
    }

    private McpMapSnapshot? EnsureSnapshotLocked()
    {
        if (project is null || layeredFiles is null)
            return null;
        var state = project.Editor.State;
        if (cachedScene is null || !ReferenceEquals(cachedSceneState, state))
        {
            cachedScene = MapScene.Build(state, layeredFiles, project.Info.PieceSize);
            cachedSceneState = state;
        }
        return new(project, layeredFiles, cachedScene);
    }

    internal static MapItem ResolveClientMap(OpenClient openClient, string query)
    {
        string q = query.Trim();
        if (uint.TryParse(q, out uint id)
            && openClient.Files.Maps.FirstOrDefault(m => m.Id == id) is { } byEntry
            && openClient.Maps.FirstOrDefault(i => GameText.PathKey(i.File) == GameText.PathKey(byEntry.File)) is { } matchedItem)
            return matchedItem;

        return openClient.Maps.FirstOrDefault(m => m.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? openClient.Maps.FirstOrDefault(m => GameText.NameOf(m.File).Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? openClient.Maps.FirstOrDefault(m => m.Numbers.Any(n => n.ToString().Equals(q, StringComparison.OrdinalIgnoreCase)))
            ?? openClient.Maps.FirstOrDefault(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            ?? throw new GameFileException($"No map matching '{query}' was found in this client.");
    }

    internal static byte[] RenderSceneToPng(
        GameFiles files,
        MapScene scene,
        int width,
        int height,
        (double X, double Y, double Zoom)? view,
        MapLayers layers,
        (int StartX, int StartY)? jumpReachOrigin,
        long timeMs = 1200)
    {
        var ground = scene.GroundPlace;
        double wholeZoom = Math.Min((double)width / Math.Max(1, ground.Width), (double)height / Math.Max(1, ground.Height));
        var mapWin = view is var (wx, wy, wz)
            ? MapWindow.Around(wx, wy, Math.Clamp(wz, 0.05, 8.0), width, height)
            : MapWindow.Around(ground.MidX, ground.MidY, wholeZoom, width, height);

        var maker = new FrameMaker(scene);
        var frame = maker.Make(scene.State, [], ToolPreview.None);
        if (jumpReachOrigin is var (jx, jy) && scene.State.Places.Contains(jx, jy))
            frame = frame with { JumpReach = JumpChecker.Analyze(scene.State, scene.SceneCells, jx, jy) };

        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(new SKColor(0x14, 0x14, 0x17));
        painter.Draw(surface.Canvas, mapWin, frame, layers, time: Math.Max(0, timeMs));
        using var img = surface.Snapshot();
        using var png = img.Encode(SKEncodedImageFormat.Png, 90);
        return png.ToArray();
    }

    public void Dispose()
    {
        client?.Dispose();
        mutex.Dispose();
    }
}

/// <summary>Executes MCP tools directly against the live open <see cref="MainWindow"/> on the Avalonia UI thread.</summary>
internal sealed class LiveWindowMcpTarget(MainWindow window, Settings settings) : IMcpTarget
{
    public string Mode => "live_window";
    public bool AllowEdits => settings.McpAllowEdits;
    public bool AllowExports => settings.McpAllowExports;

    public async Task<(OpenClient? Client, Library? Library, TextureLibrary? Textures, IReadOnlyList<Preset> Presets)> GetClientContextAsync(CancellationToken stop)
    {
        var (openClient, presets) = await Dispatcher.UIThread.InvokeAsync(() => (window.Client, (IReadOnlyList<Preset>)[.. window.Presets.All])).GetTask();
        if (openClient is null)
            return (null, null, null, presets);
        var lib = await openClient.Library;
        var tex = await openClient.Textures;
        return (openClient, lib, tex, presets);
    }

    public async Task<string> OpenClientFolderAsync(string folder, CancellationToken stop)
    {
        if (!Directory.Exists(folder))
            throw new GameFileException($"Client folder does not exist: {folder}");
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            EnsureNotBusyOnUi();
            if (window.Open?.Editor.Unsaved == true)
                throw new InvalidOperationException("The open map in OpenDMap has unsaved changes. Ask the user to save or discard first.");
            await window.Commands.Do(() => window.Clients.OpenFolder(folder));
            return window.Client?.Files.Root ?? throw new GameFileException($"Could not open client folder: {folder}");
        });
    }

    public Task<McpMapSnapshot?> GetMapAsync(CancellationToken stop) =>
        Dispatcher.UIThread.InvokeAsync<McpMapSnapshot?>(() =>
            window.Open is { } open ? new McpMapSnapshot(open.Project, open.Files, open.Scene) : null).GetTask();

    public async Task<McpMapSnapshot> OpenOrCreateMapAsync(
        string? mapNameOrId,
        string? projectPath,
        NewMap? createNew,
        bool discardUnsaved,
        CancellationToken stop)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            EnsureNotBusyOnUi();
            if (window.Client is not { } openClient)
                throw new InvalidOperationException("No client folder is open in OpenDMap. Pass clientFolder first.");
            if (window.Open?.Editor.Unsaved == true && !discardUnsaved)
                throw new InvalidOperationException("The open map in OpenDMap has unsaved work. Save first or pass discardUnsaved=true.");

            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                await window.Projects.OpenPath(projectPath);
            }
            else if (createNew is not null)
            {
                await window.Projects.OpenCreated(createNew, holdsWork: discardUnsaved);
            }
            else if (!string.IsNullOrWhiteSpace(mapNameOrId))
            {
                var item = HeadlessMcpTarget.ResolveClientMap(openClient, mapNameOrId);
                await window.Projects.OpenClientMap(item, holdsWork: discardUnsaved);
            }
            else
            {
                throw new ArgumentException("Specify mapNameOrId, projectPath, or createNew.");
            }

            if (window.Open is not { } opened)
                throw new InvalidOperationException("Map could not be opened in OpenDMap.");
            window.Hint($"MCP: Opened {opened.Project.Info.Name}");
            return new McpMapSnapshot(opened.Project, opened.Files, opened.Scene);
        });
    }

    public Task<MapState> ApplyEditAsync(
        string stepName,
        Func<McpMapSnapshot, MapState> transform,
        ImmutableDictionary<string, byte[]>? extraOwnFiles,
        ImmutableArray<int>? newSelection,
        CancellationToken stop) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            EnsureNotBusyOnUi();
            if (window.Open is not { } open)
                throw new InvalidOperationException("No map is open in OpenDMap. Call open_map first.");
            var snap = new McpMapSnapshot(open.Project, open.Files, open.Scene);
            if (extraOwnFiles is { IsEmpty: false })
                open.Files.Add(extraOwnFiles);
            open.Editor.Apply($"MCP: {stepName}", _ => transform(snap));
            if (newSelection is { } sel)
                open.Editor.Selection = [.. sel];
            window.Hint($"MCP: {stepName}");
            return open.Editor.State;
        }).GetTask();

    public Task RunToolEditAsync(string hintText, Action<MapEditor, LayeredFiles, MapScene> runOnEditor, CancellationToken stop) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            EnsureNotBusyOnUi();
            if (window.Open is not { } open)
                throw new InvalidOperationException("No map is open in OpenDMap. Call open_map first.");
            runOnEditor(open.Editor, open.Files, open.Scene);
            window.Hint($"MCP: {hintText}");
        }).GetTask();

    public Task<bool> FocusViewAsync(int cellX, int cellY, double? zoom, ImmutableArray<int>? selectIds, CancellationToken stop) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (window.Open is not { } open)
                return false;
            var (wx, wy) = open.State.Places.CellMiddle(
                Math.Clamp(cellX, 0, open.State.Cells.Width - 1),
                Math.Clamp(cellY, 0, open.State.Cells.Height - 1));
            window.View.CenterOn(wx, wy, zoom);
            if (selectIds is { } ids)
                open.Editor.Selection = [.. ids];
            return true;
        }).GetTask();

    public async Task<byte[]> RenderPreviewPngAsync(
        int width,
        int height,
        (double X, double Y, double Zoom)? view,
        MapLayers layers,
        (int StartX, int StartY)? jumpReachOrigin,
        long timeMs,
        CancellationToken stop)
    {
        var (files, state, pieceSize) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (window.Open is not { } open)
                throw new InvalidOperationException("No map is open in OpenDMap. Call open_map first.");
            return (open.Files, open.State, open.Project.Info.PieceSize);
        }).GetTask();
        return await Task.Run(() =>
        {
            var freshScene = MapScene.Build(state, files, pieceSize);
            return HeadlessMcpTarget.RenderSceneToPng(files, freshScene, width, height, view, layers, jumpReachOrigin, timeMs);
        }, stop);
    }

    public Task SaveProjectAsync(string path, CancellationToken stop) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            EnsureNotBusyOnUi();
            if (window.Open is not { } open)
                throw new InvalidOperationException("No map is open in OpenDMap. Call open_map first.");
            open.Project.Save(path);
            window.UpdateState();
            window.Hint($"MCP: Saved {Path.GetFileName(path)}");
        }).GetTask();

    private void EnsureNotBusyOnUi()
    {
        if (window.Slow.Runs || window.Commands.Busy || window.Projects.Loading)
            throw new InvalidOperationException("OpenDMap is currently busy with another task; retry in a moment.");
    }
}
