using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public enum OwnKind { Object, Texture, Picture, Background }

/// <summary>
/// Something imported. <paramref name="Files"/> are the pictures of its frames, or the one .pul of a Background. Only an Object has a
/// <paramref name="Table"/>; its foot is the pixel on the middle of the cell.
/// </summary>
public sealed record OwnThing(OwnKind Kind, string Name, ImmutableArray<string> Files, string? Table = null, int FrameTime = 100,
    int FootX = 0, int FootY = 0)
{
    /// <summary>Only version 1006 can hold one that is <paramref name="lying"/>.</summary>
    public CoverObject OnMap(bool lying = false) => new()
    {
        OnGround = lying, Ani = new(260, OwnFiles.InMaps(Table ?? throw new InvalidOperationException($"{Name} is no object."))),
            Key = new(128, Name),
        OffsetX = FootX, OffsetY = FootY, FrameInterval = FrameTime,
    };
}
