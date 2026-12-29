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
        return !pixels.Base.HasPieces || colours().AreWhole(land) ? LayerEdits.Add(s, sky) : s;
    }

    /// <summary>The one that gives the water its movement: the nearest behind it that drifts or is made for it.</summary>
    /// <param name="read">Null for what can't be read.</param>
    public static (int Item, PieceGround Ground)? Of(MapState s, Func<string, PieceGround?> read) =>
        LayerEdits.Rows(s).TakeWhile(row => row != LayerOrder.Ground).Where(row => row >= 0).Reverse()
            .SelectMany(row => s.Layers[row].Items.Reverse())
            .Select(p => p.Thing is BackgroundObject { File.Value: var file } && read(file) is { } ground
                && (ground.RollX != 0 || ground.RollY != 0 || Is(file)) ? (p.Id, ground) : ((int, PieceGround)?)null)
            .FirstOrDefault(found => found is not null);

    public static bool HasBackground(MapState s) => LayerEdits.Rows(s).TakeWhile(row => row != LayerOrder.Ground)
        .Any(row => row >= 0 && s.Layers[row].Items.Any(p => p.Thing is BackgroundObject));
}
