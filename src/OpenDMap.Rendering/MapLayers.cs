using OpenDMap.Editing;

namespace OpenDMap.Rendering;

[Flags]
public enum MapLayers
{
    None = 0, Backgrounds = 1, Ground = 2, Lying = 4, Standing = 8, Grid = 16, Blocked = 32, Heights = 64, GroundTypes = 128, Exits = 256,
    Effects = 512, Sounds = 1024,
    /// <summary>The outline of all cells, and a sign where a picture is missing: what only someone editing the map needs to see.</summary>
    Edge = 2048,
    Pictures = Backgrounds | Ground | Lying | Standing,
}
