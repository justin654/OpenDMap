using OpenDMap.Editing;

namespace OpenDMap.Rendering;

[Flags]
public enum MapLayers
{
    None = 0, Backgrounds = 1, Ground = 2, Lying = 4, Standing = 8, Grid = 16, Blocked = 32, Heights = 64, GroundTypes = 128, Exits = 256,
    Effects = 512, Sounds = 1024,
    /// <summary>The outline of all cells, and a sign where a picture is missing: what only someone editing the map needs to see.</summary>
    Edge = 2048,
    /// <summary>What is painted as water, and the pieces of the ground that hold nothing else.</summary>
    Water = 4096,
    /// <summary>Cells carrying the walkable secondary cell flag bit (0x04).</summary>
    CellFlags = 8192,
    /// <summary>Rectangular client zones from <c>ini/region.ini</c> (Safe/PK, Booth, City/Area Banners, Weather, CTF).</summary>
    Regions = 16384,
    Pictures = Backgrounds | Ground | Water | Lying | Standing,
}
