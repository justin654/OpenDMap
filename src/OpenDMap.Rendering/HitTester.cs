using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>Goes by the pixels that are really shown. For the UI thread.</summary>
public sealed class HitTester(GameFiles files) : IHitTest
{
    /// <summary>A sign answers this many screen pixels around its middle.</summary>
    private const int SignRadius = 8;

    private readonly PictureMasks masks = new(files);
    private (MapState? Of, HashSet<int> Ids) there = (null, []);

    public MapFrame? Frame { get; set; }
    public MapState? State { get; set; }
    /// <summary>What is shown; hidden things don't answer. The signs of missing pictures need <see cref="MapLayers.Edge"/>.</summary>
    public MapLayers Layers { get; set; }
    public double Zoom { get; set; } = 1;

    /// <summary>Signs first, the nearest before the others; then standing pictures from front to back, then lying ones.</summary>
    public IReadOnlyList<int> At(double x, double y)
    {
        if (Frame is not { } frame)
            return [];
        var found = new List<int>();
        double most = SignRadius / Zoom;
        found.AddRange(Signs(frame).Select(s => (s.Id, Away: Math.Sqrt((s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y))))
            .Where(s => s.Away <= most).OrderBy(s => s.Away).Select(s => s.Id));
        var (atX, atY) = ((int)Math.Floor(x), (int)Math.Floor(y));
        if (Layers.HasFlag(MapLayers.Standing) && !frame.Actors.IsDefaultOrEmpty)
            for (int i = frame.Actors.Length - 1; i >= 0; i--)
            {
                var actor = frame.Actors[i];
                if (frame.Preview.Hidden.Contains(actor.Id) || !IsThere(actor.Id))
                    continue;
                var box = ActorPainter.TightScreenBox(actor.Model, actor.Facing);
                if (x >= actor.WorldX + box.Left && x <= actor.WorldX + box.Right
                    && y >= actor.WorldY + box.Top && y <= actor.WorldY + box.Bottom)
                    found.Add(actor.Id);
            }
        foreach (var sprite in Pictures(frame))
            if (sprite.Place.Contains(atX, atY) && IsThere(sprite.Id)
                && masks.Has(sprite.Frames[0], atX - sprite.Place.Left, atY - sprite.Place.Top))
                found.Add(sprite.Id);
        return [.. found.Distinct()];
    }

    /// <summary>Signs inside the box, and pictures and scenes whose middle is inside.</summary>
    public IReadOnlyList<int> In(double left, double top, double right, double bottom)
    {
        if (Frame is not { } frame)
            return [];
        (left, right, top, bottom) = (Math.Min(left, right), Math.Max(left, right), Math.Min(top, bottom), Math.Max(top, bottom));
        var places = new Dictionary<int, SKRectI>();
        var order = new List<int>();
        foreach (var sprite in Pictures(frame))
            if (places.TryGetValue(sprite.Id, out var other))
                places[sprite.Id] = SKRectI.Union(other, sprite.Place);
            else
            {
                places[sprite.Id] = sprite.Place;
                order.Add(sprite.Id);
            }
        return [.. Signs(frame).Where(s => Inside(s.X, s.Y)).Select(s => s.Id)
            .Concat(order.Where(id => Inside(places[id].MidX, places[id].MidY) && IsThere(id))).Distinct()];

        bool Inside(double x, double y) => x >= left && x <= right && y >= top && y <= bottom;
    }

    private IEnumerable<Sprite> Pictures(MapFrame frame)
    {
        var hidden = frame.Preview.Hidden;
        foreach (var (kind, sprites) in new[]
        {
            (MapLayers.Standing, frame.SpawnSprites.IsDefault ? [] : frame.SpawnSprites),
            (MapLayers.Standing, frame.Scene.Standing),
            (MapLayers.Lying, frame.Scene.Lying),
        })
            if (!sprites.IsEmpty && Layers.HasFlag(kind))
                for (int i = sprites.Length - 1; i >= 0; i--)
                    if (!hidden.Contains(sprites[i].Id))
                        yield return sprites[i];
    }

    private IEnumerable<(int Id, int X, int Y)> Signs(MapFrame frame)
    {
        var hidden = frame.Preview.Hidden;
        if (Layers.HasFlag(MapLayers.Exits))
        {
            foreach (var item in frame.Exits)
                if (item.Thing is Exit exit && !hidden.Contains(item.Id) && IsThere(item.Id))
                {
                    var (x, y) = frame.Scene.State.Places.CellMiddle(exit.X, exit.Y);
                    yield return (item.Id, x, y);
                }
            var spawns = frame.Spawns.IsDefault ? frame.Scene.State.PlacedSpawns : frame.Spawns;
            foreach (var item in spawns)
                if (item.Thing is ServerSpawn sp && !hidden.Contains(item.Id) && IsThere(item.Id))
                {
                    var (x, y) = frame.Scene.State.Places.CellMiddle(sp.X, sp.Y);
                    yield return (item.Id, x, y);
                }
        }
        foreach (var marker in frame.Scene.Markers)
            if (Layers.HasFlag(marker.Kind) && (marker.Kind is MapLayers.Effects or MapLayers.Sounds || Layers.HasFlag(MapLayers.Edge))
                && !hidden.Contains(marker.Id) && IsThere(marker.Id))
                yield return (marker.Id, marker.X, marker.Y);
    }

    /// <summary>The scene on screen can be older than the map, so it may still show things that are gone.</summary>
    private bool IsThere(int id)
    {
        if (State is not { } state)
            return false;
        if (!ReferenceEquals(there.Of, state))
            there = (state, [.. state.All.Select(p => p.Id)]);
        return there.Ids.Contains(id);
    }
}
