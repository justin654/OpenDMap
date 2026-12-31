using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record ClipThing(MapThing Thing, PictureLook? Look);

/// <summary>
/// <paramref name="X"/> and <paramref name="Y"/> are the first thing's cell. Effects and sounds count their pixels from the middle of the
/// map, so that they stay with the rest on a map of another size.
/// </summary>
public sealed record Clip(ImmutableArray<ClipThing> Things, int X, int Y)
{
    /// <summary>Files of ours that the things need. They go into <see cref="MapProject.Files"/> before anything is pasted.</summary>
    public ImmutableDictionary<string, byte[]> Files { get; init; } = ImmutableDictionary<string, byte[]>.Empty;
    public ImmutableArray<OwnThing> Own { get; init; } = [];
}

/// <summary>Edits of things on the map: from a state to a new one, or the same one if nothing changes.</summary>
public static class ObjectEdits
{
    /// <summary>Throws <see cref="InvalidOperationException"/> with the text of <see cref="WhyNot"/> if one can't be placed.</summary>
    public static MapState Add(MapState s, IEnumerable<MapThing> things, out ImmutableArray<int> ids)
    {
        MapThing[] all = [.. things];
        if (WhyNot(s, all) is { } reason)
            throw new InvalidOperationException(reason);
        List<Placed> exits = [], spawns = [], lying = [], standing = [], others = [];
        var given = ImmutableArray.CreateBuilder<int>(all.Length);
        foreach (var thing in all)
        {
            var adapted = thing switch
            {
                MapObject item => (MapThing)item.FitTo(s.Version),
                ServerSpawn sp => sp with { Id = Guid.NewGuid() },
                _ => thing,
            };
            var placed = new Placed(Placed.NewId(), adapted);
            given.Add(placed.Id);
            (thing switch
            {
                Exit => exits,
                ServerSpawn => spawns,
                CoverObject { OnGround: true } => lying,
                CoverObject => standing,
                _ => others,
            }).Add(placed);
        }
        ids = given.MoveToImmutable();
        // new things go on top: that is the first of two standing pictures that tie, the last of lying ones unless the client sorts them,
        // and the last of two scenes
        return Same(s, s with
        {
            Exits = s.Exits.AddRange(exits),
            PlacedSpawns = s.PlacedSpawns.AddRange(spawns),
            Lying = s.SortsLying ? s.Lying.InsertRange(0, lying) : s.Lying.AddRange(lying),
            Objects = s.Objects.InsertRange(0, standing).AddRange(others),
        });
    }

    /// <summary>Effects and sounds go the same distance in pixels.</summary>
    public static MapState Move(MapState s, IReadOnlySet<int> ids, int cellsX, int cellsY) =>
        Change(s, ids, t => Shifted(t, cellsX, cellsY));

    /// <summary>Scenes and exits stand on whole cells and stay.</summary>
    public static MapState Nudge(MapState s, IReadOnlySet<int> ids, int pixelsX, int pixelsY) => Change(s, ids, t => t is CoverObject cover
        ? cover with { OffsetX = cover.OffsetX - pixelsX, OffsetY = cover.OffsetY - pixelsY } : Pushed(t, pixelsX, pixelsY));

    public static MapState Copy(MapState s, IReadOnlySet<int> ids, int cellsX, int cellsY, out ImmutableArray<int> newIds)
    {
        var clip = ToClip(s, ids);
        return Paste(s, clip, clip.X + cellsX, clip.Y + cellsY, out newIds);
    }

    public static MapState Delete(MapState s, IReadOnlySet<int> ids)
    {
        var next = Each(s, list => list.RemoveAll(p => ids.Contains(p.Id)));
        return ReferenceEquals(next, s) ? s : next with { Looks = s.Looks?.Remove(ids) };
    }

    /// <summary>It stays at its place in the list.</summary>
    public static MapState Replace(MapState s, int id, MapThing thing) => Replace(s, ImmutableHashSet.Create(id), _ => thing);

    public static MapState Replace(MapState s, IReadOnlySet<int> ids, Func<MapThing, MapThing> other) => Change(s, ids, old =>
        other(old) is var thing && old.GetType() == thing.GetType()
            && (old as CoverObject)?.OnGround == (thing as CoverObject)?.OnGround ? thing
        : throw new ArgumentException("A thing can only be replaced by one of its own kind."));

    /// <param name="files">Null if the clip stays on its map and takes no files along.</param>
    public static Clip ToClip(MapState s, IReadOnlySet<int> ids, GameFiles? files = null)
    {
        Placed[] items = [.. Those(s, ids)];
        var (x, y) = items.FirstOrDefault()?.Thing switch
        {
            Exit p => (p.X, p.Y),
            ServerSpawn p => (p.X, p.Y),
            SceneObject p => (p.X, p.Y),
            CoverObject p => (p.X, p.Y),
            EffectObject p => s.Places.CellAt(p.X, p.Y),
            SoundObject p => s.Places.CellAt(p.X, p.Y),
            _ => (0, 0),
        };
        var looks = s.Looks?.Of(items.Where(p => p.Thing is CoverObject).Select(p => p.Id).ToHashSet()) ?? [];
        var alone = s with { Ground = new(260), Paint = null, Lying = [], Objects = [.. items], Layers = [], Own = [] };
        return new([.. items.Select(p => new ClipThing(Pushed(p.Thing, -s.Places.PixelWidth / 2, 0), looks.GetValueOrDefault(p.Id)))], x, y)
        {
            Own = OwnPictures.Among(s.Own, items),
            Files = files is null ? ImmutableDictionary<string, byte[]>.Empty : OwnFiles.Needed(alone, files).Files,
        };
    }

    /// <summary>The files of ours must be there already. Throws like <see cref="Add"/>.</summary>
    public static MapState Paste(MapState s, Clip clip, int x, int y, out ImmutableArray<int> ids)
    {
        var next = Add(s, clip.Things.Select(t => Pushed(Shifted(t.Thing, x - clip.X, y - clip.Y), s.Places.PixelWidth / 2, 0)), out ids);
        var looks = next.Looks?.With([.. ids.Zip(clip.Things, (id, t) => (Id: id, t.Look)).Where(t => t.Look is not null)
            .Select(t => (t.Id, t.Look!))]);
        return clip.Own.Aggregate(ReferenceEquals(looks, next.Looks) ? next : next with { Looks = looks }, OwnPictures.Add);
    }

    public static string? WhyNot(MapState s, IEnumerable<MapThing> things)
    {
        foreach (var thing in things)
            try
            {
                if (thing is BackgroundObject)
                    return "Backgrounds can't be placed or copied.";
                (thing as MapObject)?.FitTo(s.Version);
            }
            catch (InvalidOperationException e)
            {
                return e.Message;
            }
        return null;
    }

    /// <summary>The first number from here on that no exit of the map has.</summary>
    public static int FreeNumber(MapState s, int from)
    {
        var used = s.Exits.Select(p => p.Thing).OfType<Exit>().Select(e => e.Number).ToHashSet();
        while (used.Contains(from) && from < int.MaxValue)
            from++;
        return from;
    }

    /// <summary>Nobody could reach an exit or spawn outside the map. Pictures may stand there: they can still show at the edge.</summary>
    public static string? Outside(MapState s, IEnumerable<MapThing> things)
    {
        var list = things as IReadOnlyCollection<MapThing> ?? [.. things];
        if (!list.OfType<Exit>().All(p => s.Places.Contains(p.X, p.Y)))
            return "Exits can't lie outside the map";
        if (!list.OfType<ServerSpawn>().All(p => s.Places.Contains(p.X, p.Y)))
            return "NPCs and spawns can't lie outside the map";
        return null;
    }

    internal static IEnumerable<Placed> Those(MapState s, IReadOnlySet<int> ids) =>
        s.All.Where(p => ids.Contains(p.Id));

    public static MapThing Shifted(MapThing thing, int x, int y) => thing switch
    {
        Exit p => p with { X = p.X + x, Y = p.Y + y },
        ServerSpawn p => p with { X = p.X + x, Y = p.Y + y },
        SceneObject p => p with { X = p.X + x, Y = p.Y + y },
        CoverObject p => p with { X = p.X + x, Y = p.Y + y },
        _ => Pushed(thing, (x - y) * MapGeometry.CellWidth / 2, (x + y) * MapGeometry.CellHeight / 2),
    };

    private static MapThing Pushed(MapThing thing, int x, int y) => thing switch
    {
        EffectObject p => p with { X = p.X + x, Y = p.Y + y },
        SoundObject p => p with { X = p.X + x, Y = p.Y + y },
        _ => thing,
    };

    private static MapState Change(MapState s, IReadOnlySet<int> ids, Func<MapThing, MapThing> change) => Each(s, list =>
    {
        ImmutableArray<Placed>.Builder? next = null;
        for (int i = 0; i < list.Length; i++)
            if (ids.Contains(list[i].Id) && change(list[i].Thing) is var thing && thing != list[i].Thing)
                (next ??= list.ToBuilder())[i] = list[i] with { Thing = thing };
        return next?.MoveToImmutable() ?? list;
    });

    /// <summary>The edit gives back the list itself where it changes nothing.</summary>
    private static MapState Each(MapState s, Func<ImmutableArray<Placed>, ImmutableArray<Placed>> edit)
    {
        var layers = s.Layers;
        for (int i = 0; i < layers.Length; i++)
            if (edit(layers[i].Items) is var items && items != layers[i].Items)
                layers = layers.SetItem(i, layers[i] with { Items = items });
        return Same(s, s with
        {
            Exits = edit(s.Exits),
            PlacedSpawns = edit(s.PlacedSpawns),
            Lying = edit(s.Lying),
            Objects = edit(s.Objects),
            Layers = layers,
        });
    }

    private static MapState Same(MapState s, MapState next) => next.SameAs(s) ? s : next;
}
