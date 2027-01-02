using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Rendering;

/// <summary>
/// All that one drawing of the map needs; it never changes. The Id of a sprite in <paramref name="Ghosts"/> is the place of its thing among
/// the preview's Ghosts.
/// </summary>
public sealed record MapFrame(MapScene Scene, CellGrid Cells, ImmutableArray<Placed> Exits, GroundPaint? Paint,
    ImmutableHashSet<int> Selection, ToolPreview Preview,
    ImmutableArray<Sprite> Ghosts, ImmutableArray<PlacedEffect> GhostEffects = default,
    SymmetryMode Symmetry = SymmetryMode.Off, JumpReachResult? JumpReach = null,
    ImmutableArray<Placed> Spawns = default, ImmutableArray<PlacedActor> Actors = default,
    ImmutableArray<PlacedActor> GhostActors = default, ImmutableArray<Sprite> SpawnSprites = default,
    uint AmbientLight = 0xFFFFFFFF, IReadOnlyDictionary<int, string>? ExitTargets = null,
    ImmutableArray<MusicRegion> MusicRegions = default, ImmutableArray<MapRegion> MapRegions = default);

/// <summary>
/// The scene comes a moment after an edit; until then the ghosts of a drop are held, so that the thing doesn't jump back. For the UI
/// thread.
/// </summary>
public sealed class FrameMaker(MapScene first)
{
    private MapState state = first.State;
    private ToolPreview last = ToolPreview.None;
    /// <summary>The preview whose ghosts were dropped last, and all that is held.</summary>
    private ToolPreview dropped = ToolPreview.None, held = ToolPreview.None;
    /// <summary>The states since the drop: a scene of any of them shows the dropped things in their real place.</summary>
    private readonly HashSet<MapState> since = new(ReferenceEqualityComparer.Instance);

    public MapScene Scene { get; private set; } = first;

    /// <summary>For after every change. The edit that drops things has to come before the preview is emptied.</summary>
    public MapFrame Make(MapState state, ImmutableHashSet<int> selection, ToolPreview preview)
    {
        if (Scene.FitsObjectsOf(state))
            GiveUp();
        else if (!last.Ghosts.IsEmpty && !MapScene.SameObjects(this.state, state)
            && (!last.Hidden.IsEmpty || Added(this.state, state, last.Ghosts)))
        {
            // things dropped before stay held, unless these are the same ones dragged on
            if (held.Hidden.Overlaps(last.Hidden))
                held = ToolPreview.None;
            held = Together(held, last);
            dropped = last;
            since.Clear();
        }
        if (!held.Ghosts.IsEmpty)
            since.Add(state);
        this.state = state;
        last = preview;
        // right after the drop the tool may still show the same ghosts
        var shown = held.Ghosts.IsEmpty ? preview
            : Together(ReferenceEquals(preview, dropped) ? preview with { Ghosts = [] } : preview, held);
        return new(Scene, state.Cells, state.Exits, state.Paint, selection, shown, Scene.SpritesFor(shown.Ghosts),
            Scene.EffectsFor(shown.Ghosts), Spawns: state.PlacedSpawns, Actors: Scene.ActorsFor(state.PlacedSpawns),
            GhostActors: Scene.ActorsFor(shown.Ghosts), SpawnSprites: Scene.TerrainSpawnSpritesFor(state.PlacedSpawns),
            AmbientLight: state.AmbientLight);
    }

    /// <summary>One of the ghosts is on the map now. While the next thing hovers over the map an undo or Delete drops nothing.</summary>
    private static bool Added(MapState before, MapState now, ImmutableArray<MapThing> ghosts)
    {
        var old = Things(before).ToHashSet(ReferenceEqualityComparer.Instance);
        var added = Things(now).Where(p => !old.Contains(p)).Select(p => p.Thing).ToHashSet();
        return ghosts.Any(g => added.Contains(g) || g is EffectObject effect && added.Contains(effect.FitTo(now.Version)));

        static IEnumerable<Placed> Things(MapState map) => map.Lying.Concat(map.Objects).Concat(map.Layers.SelectMany(l => l.Items));
    }

    private static ToolPreview Together(ToolPreview one, ToolPreview held) =>
        one with { Ghosts = [.. one.Ghosts, .. held.Ghosts], Hidden = one.Hidden.Union(held.Hidden) };

    /// <summary>Shown even if a newer one is on its way, but not if an undo has overtaken it.</summary>
    public void Arrived(MapScene scene)
    {
        if (Scene.FitsObjectsOf(state) && !scene.FitsObjectsOf(state))
            return;
        Scene = scene;
        if (since.Contains(scene.State) || scene.FitsObjectsOf(state))
            GiveUp();
    }

    /// <summary>Also for after a scene could not be built.</summary>
    public void GiveUp()
    {
        held = ToolPreview.None;
        dropped = ToolPreview.None;
        since.Clear();
    }
}
