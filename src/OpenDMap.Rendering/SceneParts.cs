using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>A picture standing or lying on the map, in map pixels. A scene has one for each part, all with the scene's Id.</summary>
public sealed record Sprite(int Id, string[] Frames, int FrameInterval, SKRectI Place, Footprint Feet,
    uint Tint = 0xFFFFFFFF, byte Light = 128)
{
    public LookColor Look => new(Tint, Light);
}

/// <summary>An effect, a sound, or something whose picture is missing. X and Y are map pixels.</summary>
public sealed record Marker(int Id, MapLayers Kind, int X, int Y, string Text, int RateX = 100, int RateY = 100);

/// <summary>A resolved 3D effect placed on the map in map pixels (or on a parallax SceneLayer when <paramref name="LayerPlace"/> is set).</summary>
public sealed record PlacedEffect(int Id, EffectObject Effect, ResolvedEffect Model, SKRectI Bounds,
    BackgroundPlace? LayerPlace = null, int RateX = 100, int RateY = 100);

public enum BackgroundPlace { BelowGround, OverGround, OverLying, InFront }

/// <summary>At a rate of 100 it goes with the ground, at 0 it stands still.</summary>
public sealed record Background(int Id, PieceGround Ground, string?[] Pictures, int RateX, int RateY, BackgroundPlace Place,
    uint Tint = 0xFFFFFFFF, byte Light = 128)
{
    public LookColor Look => new(Tint, Light);
}

/// <summary>A Type 3 sprite (<c>C2DMapSceneObj</c>) placed inside a parallax SceneLayer.</summary>
public sealed record ParallaxSprite(Sprite Sprite, BackgroundPlace Place, int RateX, int RateY);
