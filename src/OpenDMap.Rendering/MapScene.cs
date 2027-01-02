using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>
/// Where everything is, and in what order it is drawn. It never changes; exits, paint and the map's own cells are in the
/// <see cref="MapFrame"/>. See docs/formats/places.md.
/// </summary>
public sealed partial class MapScene
{
    private readonly GameFiles files;
    private readonly Known known;
    private readonly Dictionary<string, int> missing = [];
    private readonly Dictionary<Placed, Sprite[]> made = new(ReferenceEqualityComparer.Instance);

    public MapState State { get; }
    public int PieceSize { get; }
    public GroundFile? Ground { get; }
    /// <summary>The ground to paint on, the same object for all scenes of a map. Null if none can be read now.</summary>
    public GroundPixels? Pixels { get; }
    /// <summary>For ground of pieces: the picture of each number. For painted ground: the picture of each texture.</summary>
    public string?[] GroundPictures { get; } = [];
    public SKRectI GroundPlace { get; }
    public LookColor GroundLook { get; }
    public ImmutableArray<Background> Backgrounds { get; }
    public ImmutableArray<ParallaxSprite> LayerSprites { get; }
    public ImmutableArray<Sprite> Lying { get; }
    public ImmutableArray<Sprite> Standing { get; }
    public ImmutableArray<PlacedEffect> Effects { get; }
    public (ResolvedEffect Model, SKRectI LocalBounds)? ExitEffect { get; }
    public ImmutableArray<Marker> Markers { get; }
    public SceneGrid SceneCells { get; }
    /// <summary>What can't be shown, in words for the user, with how often.</summary>
    public IReadOnlyDictionary<string, int> Missing => missing;
    /// <summary>A file can't be read now, mostly because another program has it open. The next scene looks again.</summary>
    public bool InUse { get; private set; }

    /// <summary>
    /// <paramref name="pieceSize"/> is 0 if the client's list doesn't say. <paramref name="previous"/> is an earlier scene of the same map;
    /// its files must not have changed since.
    /// </summary>
    public static MapScene Build(MapState state, GameFiles files, int pieceSize, MapScene? previous = null) =>
        new(state, files, pieceSize, previous);

    private MapScene(MapState state, GameFiles files, int pieceSize, MapScene? previous)
    {
        State = state;
        this.files = files;
        if (previous is not null
            && (previous.files != files || previous.State.Files != state.Files || previous.State.Places != state.Places))
            previous = null;
        known = previous?.known ?? new();

        var look = LookAt(state.Ground.Value, "The ground file");
        Ground = look?.Ground;
        GroundLook = state.Looks?.GroundLook ?? LookColor.Neutral;
        PieceSize = pieceSize > 0 ? pieceSize : state.Places.GuessPieceSize(Ground);
        if (look is not null)
        {
            GroundPictures = look.Pictures;
            foreach (string what in look.Missing)
                Miss(what);
            var place = state.Places.GroundPlace(look.Ground.Columns, look.Ground.Rows, Ground is PaintedGround
                ? PaintedGround.BlockSize : PieceSize);
            GroundPlace = new(place.Left, place.Top, place.Right, place.Bottom);
            Pixels = known.Pixels ??= OpenPixels();
        }

        List<Sprite> lying = [], standing = [];
        var effects = new List<PlacedEffect>();
        var markers = new List<Marker>();
        var backgrounds = new List<Background>();
        var layerSprites = new List<ParallaxSprite>();
        foreach (var item in state.Lying)
            if (item.Thing is CoverObject)
                lying.AddRange(SpritesOf(item, MapLayers.Lying, previous, markers));
            else
                AddMarker(item, markers, effects);
        foreach (var item in state.Objects)
            if (item.Thing is CoverObject { OnGround: true })
                lying.AddRange(SpritesOf(item, MapLayers.Lying, previous, markers));
            else if (item.Thing is CoverObject or SceneObject)
                standing.AddRange(SpritesOf(item, MapLayers.Standing, previous, markers));
            else
                AddMarker(item, markers, effects);
        var over = BackgroundPlace.BelowGround;
        foreach (int layer in LayerOrder.Of([.. state.Layers.Select(l => l.Info.Index)]))
            if (layer < 0)
                over++; // past the ground, the lying things, the standing ones
            else
            {
                var info = state.Layers[layer].Info;
                var layerLook = state.Looks?.SceneLayerSpritesLook(info.Index) ?? LookColor.Neutral;
                foreach (var item in state.Layers[layer].Items)
                    if (item.Thing is BackgroundObject back)
                        AddBackground(item.Id, back, info, over, backgrounds);
                    else if (item.Thing is CoverObject)
                        foreach (var sp in SpritesOf(item, MapLayers.Backgrounds, previous, markers, layerLook))
                            layerSprites.Add(new(sp, over, info.MoveRateX, info.MoveRateY));
                    else
                        AddMarker(item, markers, effects, (over, info.MoveRateX, info.MoveRateY));
            }

        SceneCells = SceneGrid.Build(state, path => known.Scenes.GetValueOrDefault(GameText.PathKey(path)), previous?.SceneCells);
        Lying = LyingInOrder(lying);
        Standing = InOrder(standing, false);
        Effects = [.. effects];
        ExitEffect = ResolveEffect("Exit") is { } exitModel
            ? (exitModel, EffectPainter.BoundsOf(new() { Name = new(64, "Exit") }, exitModel)) : null;
        Markers = [.. markers];
        Backgrounds = [.. backgrounds];
        LayerSprites = [.. layerSprites];
    }

    private Sprite[] SpritesOf(Placed item, MapLayers kind, MapScene? previous, List<Marker> markers, LookColor? overrideLook = null)
    {
        LookColor wantLook = overrideLook ?? (item.Thing is CoverObject cover
            ? (State.Looks?.SpriteLookOf(item.Id, cover.OnGround) ?? LookColor.Neutral) : LookColor.Neutral);
        if (previous?.made.GetValueOrDefault(item) is not { } sprites
            || (sprites.Length > 0 && sprites[0].Look != wantLook))
        {
            bool whole = true;
            sprites = [.. SpritesOf(item.Id, item.Thing, (problem, x, y, name) =>
            {
                whole = false;
                Miss(problem);
                var (atX, atY) = State.Places.CellMiddle(x, y);
                markers.Add(new(item.Id, kind, atX, atY, name));
            }, overrideLook)];
            if (!whole)
                return sprites; // looked for again the next time
        }
        return made[item] = sprites;
    }

    private void AddMarker(Placed item, List<Marker> markers, List<PlacedEffect> effects,
        (BackgroundPlace Place, int RateX, int RateY)? layer = null)
    {
        int rx = layer?.RateX ?? 100, ry = layer?.RateY ?? 100;
        if (item.Thing is EffectObject effect)
        {
            markers.Add(new(item.Id, MapLayers.Effects, effect.X, effect.Y, effect.Name.Value, rx, ry));
            if (ResolveEffect(effect.Name.Value) is { } model)
                effects.Add(new(item.Id, effect, model, EffectPainter.BoundsOf(effect, model), layer?.Place, rx, ry));
        }
        else if (item.Thing is SoundObject sound)
            markers.Add(new(item.Id, MapLayers.Sounds, sound.X, sound.Y, NameOf(sound.File.Value), rx, ry));
        else
            Miss($"An object of kind {(item.Thing as MapObject)?.Type} in an unexpected place");
    }

    /// <summary>Nothing differs but what a <see cref="MapFrame"/> has itself (cells, exits, paint) or nobody sees.</summary>
    public bool FitsObjectsOf(MapState state) => SameObjects(State, state);

    internal static bool SameObjects(MapState one, MapState other) =>
        other.SameAs(one with { Cells = other.Cells, Exits = other.Exits, PlacedSpawns = other.PlacedSpawns, Paint = other.Paint,
            Flooded = other.Flooded, Own = other.Own, AmbientLight = other.AmbientLight, Regions = other.Regions });

    /// <summary>
    /// In drawing order, for things that aren't on the map (yet). The Id of each is the place of its thing among <paramref name="things"/>.
    /// What has no picture is left out.
    /// </summary>
    public ImmutableArray<Sprite> SpritesFor(IEnumerable<MapThing> things)
    {
        List<Sprite> lying = [], standing = [];
        int id = 0;
        foreach (var thing in things)
            (thing is CoverObject { OnGround: true } ? lying : standing).AddRange(SpritesOf(id++, thing, null));
        return [.. LyingInOrder(lying), .. InOrder(standing, false)];
    }

    public ImmutableArray<PlacedEffect> EffectsFor(IEnumerable<MapThing> things)
    {
        var list = ImmutableArray.CreateBuilder<PlacedEffect>();
        int id = 0;
        foreach (var thing in things)
        {
            if (thing is EffectObject effect && ResolveEffect(effect.Name.Value) is { } model)
                list.Add(new(id, effect, model, EffectPainter.BoundsOf(effect, model)));
            id++;
        }
        return list.ToImmutable();
    }

    public ImmutableArray<PlacedActor> ActorsFor(IEnumerable<Placed> placedSpawns)
    {
        var list = new List<PlacedActor>();
        foreach (var item in placedSpawns)
            if (item.Thing is ServerSpawn sp && ResolveActor(sp) is { } model)
            {
                var (wx, wy) = State.Places.CellMiddle(sp.X, sp.Y);
                int facing = sp.Kind == ServerSpawnKind.Npc ? sp.DirectionOrRest : 1;
                list.Add(new(item.Id, sp, model, wx, wy, facing, ActorPainter.BoundsOf(wx, wy, model)));
            }
        list.Sort(static (a, b) => a.WorldY.CompareTo(b.WorldY));
        return [.. list];
    }

    public ImmutableArray<PlacedActor> ActorsFor(IEnumerable<MapThing> things)
    {
        var list = new List<PlacedActor>();
        int id = 0;
        foreach (var thing in things)
        {
            if (thing is ServerSpawn sp && ResolveActor(sp) is { } model)
            {
                var (wx, wy) = State.Places.CellMiddle(sp.X, sp.Y);
                int facing = sp.Kind == ServerSpawnKind.Npc ? sp.DirectionOrRest : 1;
                list.Add(new(id, sp, model, wx, wy, facing, ActorPainter.BoundsOf(wx, wy, model)));
            }
            id++;
        }
        list.Sort(static (a, b) => a.WorldY.CompareTo(b.WorldY));
        return [.. list];
    }

    public ImmutableArray<Sprite> TerrainSpawnSpritesFor(IEnumerable<Placed> placedSpawns)
    {
        var standing = new List<Sprite>();
        foreach (var item in placedSpawns)
            if (item.Thing is ServerSpawn { Kind: ServerSpawnKind.Npc } sp)
                standing.AddRange(SpritesOf(item.Id, sp, null));
        return standing.Count == 0 ? [] : InOrder(standing, false);
    }

    private ImmutableArray<Sprite> LyingInOrder(List<Sprite> lying) => State.SortsLying ? InOrder(lying, true) : [.. lying];

    private static ImmutableArray<Sprite> InOrder(List<Sprite> sprites, bool lying) =>
        [.. DrawOrder.Sort([.. sprites.Select(s => new PixelRect(s.Place.Left, s.Place.Top, s.Place.Right, s.Place.Bottom))],
            [.. sprites.Select(s => s.Feet)], lying).Select(i => sprites[i])];

    internal static string NameOf(string path) => Path.GetFileName(path.Replace('\\', '/'));

    private void AddBackground(int id, BackgroundObject back, MapLayer layer, BackgroundPlace place, List<Background> to)
    {
        if (LookAt(back.File.Value, "The background") is not { } look)
            return;
        if (look.Ground is not PieceGround pieces)
        {
            Miss($"The painted background {back.File.Value} (only grounds can be painted)");
            return;
        }
        foreach (string what in look.Missing)
            Miss(what);
        var tint = State.Looks?.SceneLayerLook(layer.Index) ?? LookColor.Neutral;
        to.Add(new(id, pieces, look.Pictures, layer.MoveRateX, layer.MoveRateY, place, tint.Argb, tint.Light));
    }
}
