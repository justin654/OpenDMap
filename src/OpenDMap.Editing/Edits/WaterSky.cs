using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>What the light on the water comes from: a background that moves behind it, as in the clients' own maps.</summary>
public static class WaterSky
{
    private static readonly string[] Files =
        ["map/puzzle/skybg-move.pul", "map/puzzle/d-pond-move.pul", "map/puzzle/newplainbg-move.pul", "map/puzzle/bravebg-move.pul"];

    /// <summary>
    /// One of those. Their pieces have 256 pixels, but the clients also have a map of 128 with such a background, so that is no mistake.
    /// </summary>
    internal static bool Is(string path) => Files.Contains(GameText.PathKey(path));

    /// <summary>
    /// Adds one if the map has none behind the ground, unless the ground has holes in which it would be seen too. A map that begins without
    /// any ground is only holes yet, so it always gets one.
    /// </summary>
    public static MapState Add(MapState s, GroundPixels pixels, Func<GroundColours> colours)
    {
        if (HasBackground(s) || Files.FirstOrDefault(pixels.Files.Has) is not { } sky)
            return s;
        var land = s.Paint is { } paint ? paint with { Water = null } : null;
        if (pixels.Base.HasPieces && !colours().AreWhole(land))
            return s;
        s = LayerEdits.Add(s, sky);
        return s with { Sky = Behind(s).First().Item };
    }

    /// <summary>When the last water goes, what came with the first goes too.</summary>
    internal static MapState Remove(MapState s) =>
        s.Sky is { } sky && s.Paint?.Water is null ? LayerEdits.Delete(s, sky) with { Sky = null } : s;

    /// <summary>The one that gives the water its movement: the nearest behind it that drifts or is made for it.</summary>
    /// <param name="read">Null for what can't be read.</param>
    public static (int Item, PieceGround Ground)? Of(MapState s, Func<string, PieceGround?> read) => Behind(s)
        .Select(b => read(b.File) is { } ground && Moves(b.File, ground) ? (b.Item, ground) : ((int, PieceGround)?)null)
        .FirstOrDefault(found => found is not null);

    public static bool HasBackground(MapState s) => Behind(s).Any();

    /// <summary>
    /// What is seen through water would be a part of the picture, such as rocks or stars, and not a sky. The clients' water isn't
    /// see-through on such maps.
    /// </summary>
    public static bool IsScenery(MapState s, GameFiles files) =>
        Behind(s).FirstOrDefault().File is { } file && Read(files, file) is { } ground && !Moves(file, ground);

    internal static PieceGround? Read(GameFiles files, string path) => Library.Try(() => files.ReadGround(path) as PieceGround);

    private static bool Moves(string file, PieceGround ground) => ground.RollX != 0 || ground.RollY != 0 || Is(file);

    /// <summary>The backgrounds behind the ground, the nearest first.</summary>
    internal static IEnumerable<(int Item, MapLayer Layer, string File)> Behind(MapState s) =>
        LayerEdits.Rows(s).TakeWhile(row => row != LayerOrder.Ground).Where(row => row >= 0).Reverse()
            .SelectMany(row => s.Layers[row].Items.Reverse().Where(p => p.Thing is BackgroundObject)
                .Select(p => (p.Id, s.Layers[row].Info, ((BackgroundObject)p.Thing).File.Value)));
}
