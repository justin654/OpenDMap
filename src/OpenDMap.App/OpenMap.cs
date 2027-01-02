using System.Collections.Immutable;
using Avalonia.Threading;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>
/// A map being shown and edited, with its drawing: tools change the editor, scenes are built in the background, and
/// <see cref="Frame"/> is always what the view should show now. For the UI thread, except where a member says otherwise.
/// </summary>
public sealed class OpenMap : IDisposable
{
    private readonly Lock gate = new(), smallGate = new();
    private readonly PictureStore pictures, smallPictures;
    private readonly MapPainter painter, smallPainter;
    private readonly SceneUpdater updater;
    private readonly FrameMaker maker;
    private volatile bool closed;
    private volatile MapFrame frame = null!;
    private MapState shown;
    /// <summary>No scene could be made of this state; it isn't tried again before the next edit.</summary>
    private MapState? failed;
    /// <summary>How long to wait before trying files again that another program has open; longer each time.</summary>
    private TimeSpan lookAgainAfter = TimeSpan.FromSeconds(1);
    private bool lookingAgain;
    private readonly CancellationTokenSource closing = new();
    private Task<GroundColours>? colours;
    private (ImmutableArray<PlacedLayer> Layers, WaterBehind? Water, bool Scenery) behind;

    /// <summary>The row of the client's list it belongs to. Null for a map the client doesn't have.</summary>
    public MapItem? Item { get; set; }
    public MapProject Project { get; }
    /// <summary>The client's files with those of the project on top. It stays the same object, so that scenes can reuse parts.</summary>
    public LayeredFiles Files { get; }
    /// <summary>
    /// The original ground, to paint on, and how it looks. Null if the map has none. If another program holds its file they
    /// come later, with <see cref="SceneChanged"/>; after that they stay the same objects.
    /// </summary>
    public GroundPixels? Pixels => Scene.Pixels;
    public PaintBase? Ground => Pixels?.Base;
    /// <summary>The client's water that shows through the holes of the ground, or null.</summary>
    public WaterBehind? WaterBehind => Behind().Water;
    /// <summary>A still picture lies behind the ground.</summary>
    public bool HasScenery => Behind().Scenery;
    /// <summary>For the lists of the window, with the pictures of the project.</summary>
    public Thumbnails Thumbnails { get; }
    public HitTester Hits { get; }
    public MapTools Tools { get; }
    public MapEditor Editor => Project.Editor;
    public MapState State => Editor.State;
    public MapScene Scene => maker.Scene;
    public MapFrame Frame => frame;
    /// <summary>Something on it moves by itself.</summary>
    public bool Moves { get; private set; }
    public SymmetryMode Symmetry { get; set; }
    public JumpReachResult? JumpReach { get; set; }
    public IReadOnlyDictionary<int, string>? ExitTargets { get; set; }
    /// <summary>Regional BGM / ambient audio zones from <c>ini/MusicRegion.ini</c> (overlaid with project edits).</summary>
    public ImmutableArray<MusicRegion> MusicRegions => ResolveMusicRegions();
    /// <summary>Client zones from <c>ini/region.ini</c> (overlaid with project edits).</summary>
    public ImmutableArray<MapRegion> MapRegions => ResolveMapRegions();
    private ImmutableArray<MusicRegion> clientMusicRegions;
    private ImmutableArray<MapRegion> clientMapRegions;
    private readonly HashSet<uint> knownMapIds = [];
    public uint? PrimaryMapId => Project.Info.Number ?? (Item is { Numbers: [var first, ..] } ? first : null);
    public bool HasAnyAudio => !MusicRegions.IsEmpty || State.Objects.Any(p => p.Thing is SoundObject)
        || State.Layers.Any(l => l.Items.Any(i => i.Thing is SoundObject));

    /// <summary>There is a new <see cref="Frame"/>.</summary>
    public event Action? FrameChanged;
    /// <summary>The map or the selection is another now.</summary>
    public event Action? Edited;
    /// <summary>A scene with other objects has come in.</summary>
    public event Action? SceneChanged;
    /// <summary>The picture of the map could not be brought up to date.</summary>
    public event Action<string>? Failed;
    /// <summary>Raised on a background thread.</summary>
    public event Action? PictureLoaded;

    /// <summary>Slow; for a background thread.</summary>
    public OpenMap(GameClient client, MapProject project, MapItem? item = null)
    {
        Project = project;
        Item = item;
        Files = project.FilesOver(client);
        project.BringFiles(State);
        if (project.Info.Number is { } num) knownMapIds.Add(num);
        if (item is not null) foreach (uint n in item.Numbers) knownMapIds.Add(n);
        clientMusicRegions = MusicRegionTable.Read(Files.Read).ForMap(knownMapIds);
        clientMapRegions = MapRegionTable.Read(Files.Read).ForMap(knownMapIds);
        shown = State;
        maker = new(MapScene.Build(State, Files, project.Info.PieceSize));
        updater = new(Files, Scene);
        int few = Math.Max(1, Environment.ProcessorCount / 4); // the large view goes first
        pictures = new(Files);
        smallPictures = new(Files) { Budget = 64L << 20, Workers = few, TileWorkers = few };
        painter = new(pictures);
        smallPainter = new(smallPictures);
        Hits = new(Files);
        Thumbnails = new(Files);
        Tools = new(Editor, Hits);
        Moves = AnyMoves(Scene);
        MakeFrame();
        _ = (Pixels?.Water, WaterBehind); // slow the first time, and the window asks for them
        pictures.Loaded += () => PictureLoaded?.Invoke();
        painter.Loaded += () => PictureLoaded?.Invoke();
        Editor.Changed += OnEdited;
        Tools.PreviewChanged += MakeFrame;
        // post, never invoke: closing waits for the worker, so the worker must not wait for the window
        updater.Ready += scene => Dispatcher.UIThread.Post(() => Arrived(scene));
        updater.Failed += e => Dispatcher.UIThread.Post(() => GiveUp(e));
        LookAgain();
    }

    private (ImmutableArray<PlacedLayer> Layers, WaterBehind? Water, bool Scenery) Behind()
    {
        if (Pixels is { } pixels && behind.Layers != State.Layers)
            behind = (State.Layers, WaterBehind.Of(State, pixels, Scene.PieceSize), WaterSky.IsScenery(State, Files));
        return behind;
    }

    /// <summary>Tries again a moment later if another program had a file open.</summary>
    private void LookAgain()
    {
        if (lookingAgain || !Scene.InUse)
            return;
        lookingAgain = true;
        Task.Delay(lookAgainAfter).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            lookingAgain = false;
            if (!closed && Scene.InUse)
                updater.Show(State);
        }), TaskScheduler.Default);
        if (lookAgainAfter < TimeSpan.FromSeconds(30))
            lookAgainAfter *= 2;
    }

    private static bool AnyMoves(MapScene scene) => scene.Backgrounds.Any(b => b.Ground.RollX != 0 || b.Ground.RollY != 0)
        || scene.Standing.Any(s => s.Frames.Length > 1) || scene.Lying.Any(s => s.Frames.Length > 1)
        || scene.LayerSprites.Any(ps => ps.Sprite.Frames.Length > 1) || !scene.Effects.IsEmpty || !scene.State.PlacedSpawns.IsEmpty
        || (scene.ExitEffect is not null && !scene.State.Exits.IsEmpty);

    private void OnEdited()
    {
        MakeFrame();
        if (!ReferenceEquals(shown, State))
        {
            shown = State;
            BringUpToDate();
        }
        Edited?.Invoke();
    }

    private void BringUpToDate()
    {
        if (!ReferenceEquals(failed, State) && !Scene.FitsObjectsOf(State))
            updater.Show(State);
    }

    public void ReloadRegions()
    {
        if (Project.Info.Number is { } num) knownMapIds.Add(num);
        if (Item is not null) foreach (uint n in Item.Numbers) knownMapIds.Add(n);
        clientMusicRegions = MusicRegionTable.Read(Files.Read).ForMap(knownMapIds);
        clientMapRegions = MapRegionTable.Read(Files.Read).ForMap(knownMapIds);
        MakeFrame();
    }

    private ImmutableArray<MusicRegion> ResolveMusicRegions() => State.Regions is not { } ed ? clientMusicRegions
        : [.. clientMusicRegions.Where(m => m.MapId != ed.MapId), .. ed.Music.Where(m => !string.IsNullOrWhiteSpace(m.PrimaryTrack))];

    private ImmutableArray<MapRegion> ResolveMapRegions() => State.Regions is not { } ed ? clientMapRegions
        : [.. clientMapRegions.Where(r => r.MapId != ed.MapId), .. ed.Map];

    public void RefreshOverlay() => MakeFrame();

    private void MakeFrame()
    {
        // the frame around a selected thing would only be in the way of painting
        frame = maker.Make(State, Tools.Kind >= ToolKind.Paint ? [] : Editor.Selection, Tools.Preview)
            with { Symmetry = Symmetry, JumpReach = JumpReach, ExitTargets = ExitTargets, MusicRegions = MusicRegions, MapRegions = MapRegions };
        Moves = AnyMoves(Scene) || (!frame.Actors.IsDefaultOrEmpty && frame.Actors.Any(a => a.Model.TotalFrames > 1));
        Hits.Frame = frame;
        Hits.State = State;
        FrameChanged?.Invoke();
    }

    private void Arrived(MapScene scene)
    {
        if (closed)
            return;
        var before = Scene;
        maker.Arrived(scene);
        Moves = AnyMoves(Scene);
        MakeFrame();
        BringUpToDate();
        LookAgain();
        if (Scene != before)
            SceneChanged?.Invoke();
    }

    private void GiveUp(Exception why)
    {
        if (closed)
            return;
        failed = State;
        maker.GiveUp();
        MakeFrame();
        Failed?.Invoke(why.Message);
    }

    /// <summary>A scene with nothing selected and no tool at work. The scene may be older than the paint, so that is given apart.</summary>
    public static MapFrame Still(MapScene scene, GroundPaint? paint) =>
        new(scene, scene.State.Cells, scene.State.Exits, paint, [], ToolPreview.None, [],
            Spawns: scene.State.PlacedSpawns,
            Actors: scene.ActorsFor(scene.State.PlacedSpawns),
            SpawnSprites: scene.TerrainSpawnSpritesFor(scene.State.PlacedSpawns),
            AmbientLight: scene.State.AmbientLight);

    /// <summary>For the drawing thread. Gives true if it should be called again soon, since not all is drawn yet.</summary>
    public bool Draw(SKCanvas canvas, MapWindow window, MapLayers layers, ImmutableHashSet<int> hidden, long time)
    {
        lock (gate)
            return !closed && painter.Draw(canvas, window, frame, layers, time, hidden);
    }

    /// <summary>A small picture of the whole ground, as PNG, or null if the map was closed. Slow; for a background thread.</summary>
    public byte[]? Overview(MapScene scene, GroundPaint? paint, int width, int height)
    {
        lock (smallGate)
        {
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            // the first drawing only asks for the pictures, the second has them
            for (int i = 0; i < 2; i++)
            {
                if (closed)
                    return null;
                smallPainter.Draw(surface.Canvas, OverviewWindow(scene, width, height), Still(scene, paint), MapLayers.Pictures, 0);
                SpinWait.SpinUntil(() => closed || !smallPictures.Busy && !smallPainter.Busy);
            }
            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 90);
            return png.ToArray();
        }
    }

    public static MapWindow OverviewWindow(MapScene scene, int width, int height)
    {
        var all = Whole(scene);
        return MapWindow.Around(all.MidX, all.MidY, Math.Min((double)width / all.Width, (double)height / all.Height), width, height);
    }

    /// <summary>The ground, or all cells of a map without one.</summary>
    public static SKRectI Whole(MapScene scene) => scene.GroundPlace is { Width: > 0, Height: > 0 } ground ? ground
        : new(0, 0, scene.State.Places.PixelWidth, scene.State.Places.PixelHeight);

    /// <summary>
    /// The ground's colours, for Fill; only for a map with a <see cref="Ground"/>. Worked out in the background from the first call
    /// on. Later calls give the same task, unless it failed because a file was in use. Closing the map cancels it.
    /// </summary>
    public Task<GroundColours> Colours()
    {
        if (Pixels is not { } pixels)
            throw new InvalidOperationException("The map has no ground.");
        if (colours is null or { IsFaulted: true })
            colours = Task.Run(() => GroundColours.Of(pixels, closing.Token), closing.Token);
        return colours;
    }

    /// <summary>Waits for all that still reads from the client; for a background thread. The view must have let go of the map.</summary>
    public void Dispose()
    {
        closed = true;
        closing.Cancel();
        updater.Dispose();
        Thumbnails.Dispose();
        if (colours is not null)
            Task.WaitAny(colours);
        lock (gate)
        {
            painter.Dispose();
            pictures.Dispose();
        }
        lock (smallGate)
        {
            smallPainter.Dispose();
            smallPictures.Dispose();
        }
    }
}
