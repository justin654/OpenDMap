using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public static partial class OwnPictures
{
    /// <summary>Small letters, digits, '-' and '_'. Null if the text has other letters, or none.</summary>
    public static string? TableName(string text)
    {
        var name = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c) || c == '_')
                name.Append(c);
            else if (char.IsLetterOrDigit(c))
                return null;
            else if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue; // an accent just goes
            else if (name.Length > 0 && name[^1] != '-')
                name.Append('-');
        if (name.Length > NameLength)
            name.Length = NameLength;
        return name.ToString().Trim('-') is { Length: > 0 } found ? found : null;
    }

    public static string Free(string name, OwnKind kind, IEnumerable<string> taken)
    {
        var known = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string free = name;
        for (int i = 2; known.Contains(free); i++)
            free = kind == OwnKind.Object ? $"{name[..Math.Min(name.Length, NameLength - $"-{i}".Length)]}-{i}" : $"{name} {i}";
        return free;
    }

    /// <summary>The same thing is there only once, whatever its name.</summary>
    public static MapState Add(MapState s, OwnThing thing) =>
        s.Own.Any(t => Same(t, thing with { Name = t.Name })) ? s : s with { Own = s.Own.Add(thing) };

    /// <summary>Null if it can be deleted.</summary>
    public static string? WhyNotDelete(MapState s, OwnThing thing)
    {
        var files = thing.Files.Select(GameText.PathKey).ToHashSet();
        bool used = thing.Kind switch
        {
            OwnKind.Object => Among([thing], s.Lying.Concat(s.Objects)).Length > 0,
            OwnKind.Background => s.Layers.SelectMany(l => l.Items).Any(p => p.Thing is BackgroundObject back && Ours(back.File.Value)),
            _ => TextureLibrary.PaintedWith(s.Paint).Any(p => p.Source.Paths.Any(Ours)),
        };
        return used ? "Used on this map" : null;

        bool Ours(string path) => files.Contains(GameText.PathKey(path));
    }

    /// <summary>Only the thing goes, not its files.</summary>
    public static MapState Delete(MapState s, OwnThing thing) =>
        s.Own.RemoveAll(t => Same(t, thing)) is var left && left.Length < s.Own.Length ? s with { Own = left } : s;

    /// <summary>Two that differ only in their foot or their time have one table.</summary>
    internal static ImmutableArray<OwnThing> Among(ImmutableArray<OwnThing> own, IEnumerable<Placed> placed)
    {
        var tables = placed.Select(p => p.Thing).OfType<CoverObject>().Select(c => GameText.PathKey(c.Ani.Value)).ToHashSet();
        return own.RemoveAll(t => t.Table is not { } table || !tables.Contains(GameText.PathKey(OwnFiles.InMaps(table))));
    }

    public static OwnThing? Of(ImmutableArray<OwnThing> own, MapThing thing) => Among(own, [new(0, thing)]).FirstOrDefault();

    private static bool Same(OwnThing a, OwnThing b) => a.Files.SequenceEqual(b.Files) && a == b with { Files = a.Files };
}
