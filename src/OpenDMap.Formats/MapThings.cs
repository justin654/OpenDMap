namespace OpenDMap.Formats;

public enum MapObjectType
{
    Scene = 1,
    SceneSprite = 3,
    Cover = 4,
    Background = 8,
    Effect = 10,
    Sound = 15,
    TurnedEffect = 19,
    GroundCover = 24,
    BlendedBackground = 28,
}

/// <summary>Anything a map holds besides its cells: an exit or an object. None of them ever change; an edit makes a new one.</summary>
public abstract record MapThing;

public sealed record Exit(int X, int Y, int Number) : MapThing;

public abstract record MapObject : MapThing
{
    public abstract MapObjectType Type { get; }

    /// <summary>
    /// The object as a map of this version can hold it; the same object if it fits already. Whatever is placed, copied or
    /// pasted goes through here; what was read from the map's own file never needs to. Throws
    /// <see cref="InvalidOperationException"/> if no form of it fits.
    /// </summary>
    public virtual MapObject FitTo(int version) => this;

    /// <summary>Why this can't be written into a map of this version, or null.</summary>
    internal virtual string? WhyNot(int version) => null;
    /// <param name="extended">With the longer records of version 1005.</param>
    internal abstract void Write(ByteWriter w, bool extended);
}

/// <summary>A .scene file placed on a cell: a bridge or a building, with walking cells of its own.</summary>
public sealed record SceneObject : MapObject
{
    public override MapObjectType Type => MapObjectType.Scene;
    public FixedText File { get; init; } = new(260);
    public int X { get; init; }
    public int Y { get; init; }

    internal override void Write(ByteWriter w, bool extended)
    {
        w.Text(File, 260);
        w.I32(X);
        w.I32(Y);
    }
}

/// <summary>
/// A picture standing on the map, lying on the ground (<see cref="OnGround"/>, from version 1006), or placed on a parallax
/// SceneLayer (<see cref="OnParallaxLayer"/>, Type 3 <c>C2DMapSceneObj</c>).
/// </summary>
public sealed record CoverObject : MapObject
{
    public override MapObjectType Type =>
        OnParallaxLayer ? MapObjectType.SceneSprite : OnGround ? MapObjectType.GroundCover : MapObjectType.Cover;
    public bool OnGround { get; init; }
    public bool OnParallaxLayer { get; init; }
    public FixedText Ani { get; init; } = new(260);
    public FixedText Key { get; init; } = new(128);
    public int X { get; init; }
    public int Y { get; init; }
    public int BaseWidth { get; init; } = 1;
    public int BaseHeight { get; init; } = 1;
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }
    public int FrameInterval { get; init; } = 100;
    /// <summary>One more number that versions 1005 and later have (or ShowWay on Type 3 parallax sprites).</summary>
    public int Extra { get; init; }

    public override MapObject FitTo(int version)
    {
        if (OnParallaxLayer)
            return this;
        if (OnGround && version < 1006)
            throw new InvalidOperationException($"This map's file format ({version}) can't hold lying pictures.");
        return version < 1005 && Extra != 0 ? this with { Extra = 0 } : this;
    }

    internal override string? WhyNot(int version) =>
        OnParallaxLayer && OnGround ? "a parallax sprite cannot lie on the ground"
        : !OnParallaxLayer && OnGround && version < 1006 ? "only version 1006 can hold lying pictures"
        : !OnParallaxLayer && version < 1005 && Extra != 0 ? "a picture has the extra number of version 1005" : null;

    internal override void Write(ByteWriter w, bool extended)
    {
        w.Text(Ani, 260);
        w.Text(Key, 128);
        if (OnParallaxLayer)
        {
            foreach (int value in (ReadOnlySpan<int>)[X, Y, OffsetX, OffsetY, FrameInterval, Extra])
                w.I32(value);
            return;
        }
        foreach (int value in (ReadOnlySpan<int>)[X, Y, BaseWidth, BaseHeight, OffsetX, OffsetY, FrameInterval])
            w.I32(value);
        if (extended)
            w.I32(Extra);
    }
}

/// <summary>How a turned effect stands: rotation, then size.</summary>
public sealed record EffectTurn(float RotateX, float RotateY, float RotateZ, float ScaleX, float ScaleY, float ScaleZ)
{
    /// <summary>Not turned, in its own size.</summary>
    public static readonly EffectTurn None = new(0, 0, 0, 1, 1, 1);
}

/// <summary>A named 3D effect at a place in the world's pixels.</summary>
public sealed record EffectObject : MapObject
{
    public override MapObjectType Type => Turned ? MapObjectType.TurnedEffect : MapObjectType.Effect;
    public FixedText Name { get; init; } = new(64);
    public int X { get; init; }
    public int Y { get; init; }
    /// <summary>Type 19 instead of 10.</summary>
    public bool Turned { get; init; }
    /// <summary>
    /// Only turned effects have it, and only from version 1005. 7878's newbie map is older and has turned ones without it.
    /// </summary>
    public EffectTurn? Turn { get; init; }

    /// <summary>Maps below 1005 only use the plain kind, later ones only the turned kind.</summary>
    public override MapObject FitTo(int version)
    {
        if (version < 1005)
            return Turned || Turn is not null ? this with { Turned = false, Turn = null } : this;
        return Turned && Turn is not null ? this : this with { Turned = true, Turn = Turn ?? EffectTurn.None };
    }

    internal override string? WhyNot(int version) => (Turn is not null) == (Turned && version >= 1005) ? null
        : Turn is null ? "a turned effect has no numbers for its turn" : "an effect has numbers for a turn that can't be written";

    internal override void Write(ByteWriter w, bool extended)
    {
        w.Text(Name, 64);
        w.I32(X);
        w.I32(Y);
        if (Turn is { } turn)
            foreach (float value in (ReadOnlySpan<float>)[turn.RotateX, turn.RotateY, turn.RotateZ, turn.ScaleX, turn.ScaleY, turn.ScaleZ])
                w.F32(value);
    }
}

public sealed record SoundObject : MapObject
{
    public override MapObjectType Type => MapObjectType.Sound;
    public FixedText File { get; init; } = new(260);
    public int X { get; init; }
    public int Y { get; init; }
    public int Range { get; init; }
    public int Volume { get; init; }

    internal override void Write(ByteWriter w, bool extended)
    {
        w.Text(File, 260);
        w.I32(X);
        w.I32(Y);
        w.I32(Range);
        w.I32(Volume);
    }
}

/// <summary>A second ground file that lies behind the map and moves, such as the sea or clouds.</summary>
public sealed record BackgroundObject : MapObject
{
    public override MapObjectType Type => Blended ? MapObjectType.BlendedBackground : MapObjectType.Background;
    public bool Blended { get; init; }
    public FixedText File { get; init; } = new(260);
    internal override void Write(ByteWriter w, bool extended) => w.Text(File, 260);
}
