using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Layers with backgrounds, and maps with nothing but them.</summary>
internal static class LayerHelpers
{
    public const int G = LayerOrder.Ground, L = LayerOrder.Lying, S = LayerOrder.Standing;

    public static BackgroundObject Back(string name) => new() { File = new(260, $@"map\puzzle\{name}.pul") };
    public static EffectObject Fire(int version) => (EffectObject)new EffectObject { Name = new(64, "fire"), X = 5, Y = 6 }.FitTo(version);
    public static MapLayer Layer(int version, int index, params ImmutableArray<MapObject> things) =>
        new(index, 4, 30 + index, 100, version >= 1005 ? [160, 3, 1] : [], things);

    /// <summary>A map whose layers have these numbers and one background each: "a", "b" and so on.</summary>
    public static MapState Map(int version, params int[] indexes) =>
        Map(version, [.. indexes.Select((index, i) => Layer(version, index, Back($"{(char)('a' + i)}")))]);

    public static MapState Map(int version, ImmutableArray<MapLayer> layers)
    {
        var map = TinyClient.Map(version);
        return MapState.From(new(map.Head, map.Ground, map.Width, map.Height, map.Cells, map.Exits, map.GroundObjects,
            map.Objects, layers));
    }

    /// <summary>
    /// A client with a sky that maps of 128 have slowly, one that goes with the ground, one for 256, a broken one, and one of ours
    /// from another map.
    /// </summary>
    public static TinyClient Skies()
    {
        var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var map = DMapFile.Read(tiny.Read("map/map/mud.DMap"));
        DMapFile With(params ImmutableArray<MapLayer> layers) =>
            new(map.Head, map.Ground, map.Width, map.Height, map.Cells, map.Exits, map.GroundObjects, map.Objects, layers);
        MapLayer One(string name, int speed) => new(0, 4, speed, speed, [], [Back(name)]);
        foreach (string name in (string[])["clouds", "near", "odm-0123456789abcdef"])
            tiny.Write($"map/puzzle/{name}.pul", TinyClient.Ground("ani/sky.ani", 4, 3, _ => 0));
        tiny.Write("map/puzzle/broken.pul", [1, 2, 3]);
        tiny.WriteMap("mud", With(One("sky", 30), One("clouds", 20), One("near", 100), One("broken", 30), One("odm-0123456789abcdef", 30)),
            twin: false);
        tiny.WriteMap("plain", With(One("clouds", 20), One("a", 20)), twin: false); // pieces of 256
        tiny.Write("map/puzzle/a.pul", TinyClient.Ground("ani/sky.ani", 4, 3, _ => 0));
        return tiny;
    }
}
