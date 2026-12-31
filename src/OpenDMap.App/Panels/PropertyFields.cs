using System.Globalization;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// A value of a thing as text, with one number for each of its parts. <paramref name="With"/> gives the thing with another value, or
/// throws a <see cref="FormatException"/> with words for the user. With <paramref name="IsPlace"/> several things shouldn't get the same.
/// </summary>
internal sealed record PropertyField(string Name, string Unit, string[] Parts, Func<MapThing, string> Show,
    Func<MapThing, string, MapThing> With, bool IsPlace = false);

/// <summary>What can be changed about each kind of thing.</summary>
internal static class PropertyFields
{
    private static readonly string[] One = [""], Pair = ["x", "y"], Three = ["x", "y", "z"];

    public static string[] Split(string text) => text.Split([',', ' ', ';', 'x', '×'], StringSplitOptions.RemoveEmptyEntries);

    /// <param name="places">Of the map it lies on.</param>
    public static PropertyField[] Of(MapThing thing, MapGeometry places) => thing switch
    {
        CoverObject =>
        [
            Cell<CoverObject>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<CoverObject>("Stands on", "cells", ["width", "height"], t => $"{t.BaseWidth}, {t.BaseHeight}",
                (t, text) => Whole(text, 0, 999, t.BaseWidth, t.BaseHeight) is var n ? t with { BaseWidth = n[0], BaseHeight = n[1] } : t),
            Of<CoverObject>("Fine position", "px", Pair, t => $"{-t.OffsetX}, {-t.OffsetY}",
                (t, text) => Whole(text, -99999, 99999, -t.OffsetX, -t.OffsetY) is var n ? t with { OffsetX = -n[0], OffsetY = -n[1] } : t),
            Of<CoverObject>("Time per picture", "ms", One, t => $"{t.FrameInterval}",
                (t, text) => t with { FrameInterval = Whole(text, 0, 999999, t.FrameInterval)[0] }),
        ],
        SceneObject => [Cell<SceneObject>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y })],
        Exit =>
        [
            Of<Exit>("Number", "", One, t => $"{t.Number}", (t, text) => t with { Number = Whole(text, 0, int.MaxValue, t.Number)[0] }),
            Cell<Exit>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
        ],
        ServerSpawn { Kind: ServerSpawnKind.Generator } =>
        [
            Cell<ServerSpawn>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<ServerSpawn>("Zone size", "cells", ["width", "height"], t => $"{t.Width}, {t.Height}",
                (t, text) => Whole(text, 1, 999, t.Width, t.Height) is var n ? t with { Width = n[0], Height = n[1] } : t),
            Of<ServerSpawn>("Max count", "", One, t => $"{t.SubTypeOrCount}",
                (t, text) => t with { SubTypeOrCount = Whole(text, 1, 9999, t.SubTypeOrCount)[0] }),
            Of<ServerSpawn>("Rest time", "s", One, t => $"{t.DirectionOrRest}",
                (t, text) => t with { DirectionOrRest = Whole(text, 1, 999999, t.DirectionOrRest)[0] }),
            Of<ServerSpawn>("Monster ID", "", One, t => $"{t.TypeOrLook}",
                (t, text) => t with { TypeOrLook = Whole(text, 0, int.MaxValue, t.TypeOrLook)[0] }),
        ],
        ServerSpawn { Kind: ServerSpawnKind.Npc } =>
        [
            Cell<ServerSpawn>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<ServerSpawn>("Facing", "0–7", One, t => $"{t.DirectionOrRest}",
                (t, text) => t with { DirectionOrRest = Whole(text, 0, 7, t.DirectionOrRest)[0] }),
            Of<ServerSpawn>("NPC ID", "", One, t => $"{t.TypeOrLook}",
                (t, text) => t with { TypeOrLook = Whole(text, -999999, int.MaxValue, t.TypeOrLook)[0] }),
            Of<ServerSpawn>("NPC type", "", One, t => $"{t.SubTypeOrCount}",
                (t, text) => t with { SubTypeOrCount = Whole(text, 0, 9999, t.SubTypeOrCount)[0] }),
        ],
        ServerSpawn =>
        [
            Cell<ServerSpawn>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
        ],
        EffectObject effect =>
        [
            Position<EffectObject>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            .. effect.Turn is null ? (PropertyField[])[] :
            [
                Turn("Turn", t => [t.RotateX, t.RotateY, t.RotateZ], (t, n) => t with { RotateX = n[0], RotateY = n[1], RotateZ = n[2] }),
                Turn("Size", t => [t.ScaleX, t.ScaleY, t.ScaleZ], (t, n) => t with { ScaleX = n[0], ScaleY = n[1], ScaleZ = n[2] }),
            ],
        ],
        SoundObject =>
        [
            Position<SoundObject>(places, t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<SoundObject>("Range", "px", One, t => $"{t.Range}", (t, text) => t with { Range = Whole(text, 0, 999999, t.Range)[0] }),
            Of<SoundObject>("Volume", "", One, t => $"{t.Volume}", (t, text) => t with { Volume = Whole(text, 0, 999999, t.Volume)[0] }),
        ],
        _ => [],
    };

    private static PropertyField Of<T>(string name, string unit, string[] parts, Func<T, string> show, Func<T, string, T> with,
        bool isPlace = false) where T : MapThing =>
        new(name, unit, parts, t => show((T)t), (t, text) => with((T)t, text), isPlace);

    private static PropertyField Cell<T>(MapGeometry places, Func<T, (int X, int Y)> at, Func<T, int, int, T> with) where T : MapThing =>
        Place("Cell", "", at, with, places.Width, places.Height);

    private static PropertyField Position<T>(MapGeometry places, Func<T, (int X, int Y)> at, Func<T, int, int, T> with)
        where T : MapThing => Place("Position", "px", at, with, places.PixelWidth, places.PixelHeight);

    private static PropertyField Place<T>(string name, string unit, Func<T, (int X, int Y)> at, Func<T, int, int, T> with,
        int width, int height) where T : MapThing =>
        Of<T>(name, unit, Pair, t => $"{at(t).X}, {at(t).Y}", (t, text) =>
        {
            int[] n = Whole(text, int.MinValue, int.MaxValue, 0, 0);
            return n[0] >= 0 && n[1] >= 0 && n[0] < width && n[1] < height ? with(t, n[0], n[1])
                : throw new FormatException($"0, 0 to {width - 1}, {height - 1}");
        }, isPlace: true);

    private static PropertyField Turn(string name, Func<EffectTurn, float[]> numbers, Func<EffectTurn, float[], EffectTurn> with) =>
        Of<EffectObject>(name, "", Three,
            t => string.Join(", ", numbers(t.Turn!).Select(n => n.ToString(CultureInfo.InvariantCulture))),
            (t, text) => t with { Turn = with(t.Turn!, Numbers(text)) });

    /// <param name="own">What the thing has now. That stays allowed, for the client's own numbers may lie outside the limits.</param>
    private static int[] Whole(string text, int least, int most, params int[] own)
    {
        string[] parts = Split(text);
        int[] numbers = [.. parts.Select(p => int.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n
            : (int?)null).OfType<int>()];
        if (numbers.Length != parts.Length || numbers.Length != own.Length)
            throw new FormatException(own.Length == 1 ? "One whole number" : "Two whole numbers, such as 3, 5");
        return numbers.Zip(own).All(n => n.First == n.Second || n.First >= least && n.First <= most) ? numbers
            : throw new FormatException(most == int.MaxValue ? $"{least} or more" : $"{least} to {most}");
    }

    private static float[] Numbers(string text)
    {
        string[] parts = Split(text);
        float[] numbers = [.. parts.Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out float n)
            && float.IsFinite(n) ? n : (float?)null).OfType<float>()];
        return numbers.Length == 3 && parts.Length == 3 ? numbers : throw new FormatException("Three numbers, such as 1, 1, 0.5");
    }
}
