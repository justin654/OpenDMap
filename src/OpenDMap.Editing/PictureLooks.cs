using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record PictureLook(ImmutableArray<(string Section, ImmutableArray<(string Key, string Value)> Values)> Entries);

/// <summary>A map's .OtherData, tied to the Ids of its pictures instead of their positions. See docs/formats/dmap.md.</summary>
public sealed partial class PictureLooks
{
    private sealed record Entry(int Id, ImmutableArray<(string Key, string Value)> Values);

    /// <summary>
    /// <paramref name="Lines"/> are what comes before the pictures. With <paramref name="InOrder"/> the pictures go by position.
    /// </summary>
    private sealed record Section(string Name, ImmutableArray<string> Lines, bool HasList, ImmutableArray<Entry> Entries,
        ImmutableArray<string> Keys, bool InOrder)
    {
        public bool Lying => Name.StartsWith("Terrain", StringComparison.Ordinal);
        public bool Sizes => Name.Contains("PicSize", StringComparison.Ordinal);
    }

    private const string Index = "MapObjIndex", Amount = "MapObjAmount=";
    [GeneratedRegex(@"^(Terrain|Interactive)Layer(PicSize)?0$")]
    private static partial Regex WithPictures();

    private readonly byte[] raw;
    private readonly ImmutableArray<Section> sections;

    private PictureLooks(byte[] raw, ImmutableArray<Section> sections)
    {
        this.raw = raw;
        this.sections = sections;
    }

    /// <summary>The file prints back the same. If not, only its bytes are kept.</summary>
    public bool Understood => !sections.IsDefault;

    public static PictureLooks Read(byte[] data, IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects)
    {
        byte[] raw = [.. data];
        var looks = new PictureLooks(raw, Parse(GameText.Encoding.GetString(raw), lying, objects));
        return looks.Understood && !looks.Write(lying, objects, null).AsSpan().SequenceEqual(raw) ? new(raw, default) : looks;
    }

    /// <summary>Most of 7878's files are exactly this, down to the head.</summary>
    internal static byte[] OnlySizes(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects,
        Func<string, string, (int Width, int Height)?> sizeOf)
    {
        Section Sizes(string name) => new(name, [], true, [], [], true);
        return new PictureLooks([],
            [new("Header", ["SenceLayerAmount=0", "TerrainLayerAmount=1", "InteractiveLayerAmount=1"], false, [], [], true),
            Sizes("TerrainLayerPicSize0"), Sizes("InteractiveLayerPicSize0")]).Write(lying, objects, sizeOf);
    }

    /// <summary>Default if something isn't as we know it.</summary>
    private static ImmutableArray<Section> Parse(string text, IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects)
    {
        var sections = ImmutableArray.CreateBuilder<Section>();
        string[] lines = text.Split("\r\n");
        for (int i = 0; i < lines.Length && lines[i].Length > 0; i++)
        {
            if (lines[i] is not ['[', .. var name, ']'])
                return default;
            var head = ImmutableArray.CreateBuilder<string>();
            for (i++; i < lines.Length && lines[i].Length > 0 && !lines[i].StartsWith(Amount, StringComparison.Ordinal); i++)
                head.Add(lines[i]);
            bool hasList = i < lines.Length && lines[i].StartsWith(Amount, StringComparison.Ordinal);
            var entries = new List<Entry>();
            var positions = new List<int>();
            if (hasList && (!WithPictures().IsMatch(name) || sections.Any(s => s.Name == name)
                || !ParseList(lines, ref i, name.StartsWith("Terrain", StringComparison.Ordinal) ? lying : objects, entries, positions)))
                return default;
            sections.Add(new(name, head.ToImmutable(), hasList, [.. entries],
                entries.Count > 0 ? [.. entries[0].Values.Select(v => v.Key)] : [],
                positions.Zip(positions.Skip(1), (a, b) => a < b).All(rising => rising)));
        }
        return sections.ToImmutable();
    }

    /// <param name="i">The line with the amount; then the one behind the list.</param>
    private static bool ParseList(string[] lines, ref int i, IReadOnlyList<Placed> pictures, List<Entry> entries, List<int> positions)
    {
        for (i++; i < lines.Length && lines[i].Length > 0;)
        {
            string number = entries.Count.ToString();
            if (!lines[i].StartsWith($"{Index}{number}=", StringComparison.Ordinal)
                || !int.TryParse(lines[i].AsSpan(Index.Length + number.Length + 1), out int position)
                || (uint)position >= (uint)pictures.Count)
                return false;
            var values = ImmutableArray.CreateBuilder<(string, string)>();
            for (i++; i < lines.Length && lines[i].Length > 0 && !lines[i].StartsWith(Index, StringComparison.Ordinal); i++)
            {
                int equals = lines[i].IndexOf('=');
                if (equals < 0 || !lines[i].AsSpan(0, equals).EndsWith(number))
                    return false;
                values.Add((lines[i][..(equals - number.Length)], lines[i][(equals + 1)..]));
            }
            entries.Add(new(pictures[position].Id, values.ToImmutable()));
            positions.Add(position);
        }
        return true;
    }

    /// <summary>
    /// Entries of things that are gone are left out. With <paramref name="sizeOf"/> every picture is also in the list of sizes, as 0 x 0 if
    /// it is missing.
    /// </summary>
    public byte[] Write(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects, Func<string, string, (int Width, int Height)?>? sizeOf)
    {
        if (!Understood)
            return [.. raw];
        Dictionary<int, int> Positions(IReadOnlyList<Placed> list) => Enumerable.Range(0, list.Count).ToDictionary(i => list[i].Id);
        Dictionary<int, int> lyingAt = Positions(lying), objectsAt = Positions(objects);
        var text = new StringBuilder();
        foreach (var section in sections)
        {
            text.Append('[').Append(section.Name).Append("]\r\n");
            foreach (string line in section.Lines)
                text.Append(line).Append("\r\n");
            if (section.HasList)
            {
                var at = section.Lying ? lyingAt : objectsAt;
                IEnumerable<Entry> all = section.Entries.Where(e => at.ContainsKey(e.Id));
                if (section.Sizes && sizeOf is not null)
                    all = all.Concat(SizesOf(section, section.Lying ? lying : objects, sizeOf));
                if (section.InOrder)
                    all = all.OrderBy(e => at[e.Id]); // as in all real files; new pictures come first in the map's list
                Entry[] entries = [.. all];
                text.Append(Amount).Append(entries.Length).Append("\r\n");
                for (int i = 0; i < entries.Length; i++)
                {
                    text.Append(Index).Append(i).Append('=').Append(at[entries[i].Id]).Append("\r\n");
                    foreach (var (key, value) in entries[i].Values)
                        text.Append(key).Append(i).Append('=').Append(value).Append("\r\n");
                }
            }
            text.Append("\r\n");
        }
        return GameText.Encoding.GetBytes(text.ToString());
    }

    private IEnumerable<Entry> SizesOf(Section section, IReadOnlyList<Placed> things,
        Func<string, string, (int Width, int Height)?> sizeOf)
    {
        var known = section.Entries.Select(e => e.Id).ToHashSet();
        var keys = KeysOf(section);
        foreach (var thing in things)
            if (thing.Thing is CoverObject picture && !known.Contains(thing.Id))
            {
                var (width, height) = sizeOf(picture.Ani.Value, picture.Key.Value) ?? (0, 0);
                yield return new(thing.Id,
                    [.. keys.Select(k => (k, k switch { "Width" => $"{width}", "Height" => $"{height}", _ => "0" }))]);
            }
    }

    /// <summary>A section without pictures doesn't show its keys, but the other one may: some clients have a ZFInterface there.</summary>
    private ImmutableArray<string> KeysOf(Section section) => section.Keys.Length > 0 || !section.Sizes ? section.Keys
        : sections.FirstOrDefault(s => s.Sizes && s.Keys.Length > 0)?.Keys ?? ["Width", "Height"];

    public PictureLook? Of(int id) => Of(new HashSet<int> { id }).GetValueOrDefault(id);

    internal Dictionary<int, PictureLook> Of(IReadOnlySet<int> ids) => !Understood ? []
        : (from s in sections from e in s.Entries where ids.Contains(e.Id) select (e.Id, Entry: (s.Name, e.Values)))
        .GroupBy(f => f.Id, f => f.Entry).ToDictionary(g => g.Key, g => new PictureLook([.. g]));

    /// <summary>Only into sections that the file has, with the keys that they have.</summary>
    internal PictureLooks With(IReadOnlyList<(int Id, PictureLook Look)> looks)
    {
        if (!Understood)
            return this;
        var added = (from l in looks from e in l.Look.Entries select (e.Section, l.Id, e.Values)).ToLookup(e => e.Section);
        if (!sections.Any(s => s.HasList && added.Contains(s.Name)))
            return this;
        return new(raw, [.. sections.Select(section =>
        {
            if (!section.HasList || !added.Contains(section.Name))
                return section;
            var keys = KeysOf(section) is { Length: > 0 } known ? known : [.. added[section.Name].First().Values.Select(v => v.Key)];
            var told = added[section.Name].Select(e => e.Id).ToHashSet();
            return section with
            {
                Entries = section.Entries.RemoveAll(e => told.Contains(e.Id)).AddRange(added[section.Name]
                    .Select(e => new Entry(e.Id, [.. keys.Select(k => (k, e.Values.FirstOrDefault(v => v.Key == k).Value ?? "0"))]))),
                Keys = keys,
            };
        })]);
    }

    public PictureLooks Remove(IReadOnlySet<int> ids) => !Understood || !sections.Any(s => s.Entries.Any(e => ids.Contains(e.Id))) ? this
        : new(raw, [.. sections.Select(s => s with { Entries = s.Entries.RemoveAll(e => ids.Contains(e.Id)) })]);

    private static readonly ImmutableArray<string> DefaultColorLayerLines =
    [
        "Alpha=255", "Light=128", "Red=255", "Green=255", "Blue=255",
        "PuzzleAlpha=255", "PuzzleLight=128", "PuzzleRed=255", "PuzzleGreen=255", "PuzzleBlue=255",
    ];
    private static readonly ImmutableArray<string> DefaultColorEntryKeys = ["Alpha", "Light", "Red", "Green", "Blue"];

    /// <summary>Creates a standard Conquer .OtherData structure so maps without an existing .OtherData file can hold per-sprite tints.</summary>
    public static PictureLooks CreateEmpty()
    {
        Section Sizes(string name) => new(name, [], true, [], [], true);
        Section Colors(string name) => new(name, DefaultColorLayerLines, true, [], DefaultColorEntryKeys, true);
        return new([],
        [
            new("Header", ["SenceLayerAmount=0", "TerrainLayerAmount=1", "InteractiveLayerAmount=1"], false, [], [], true),
            Colors("TerrainLayer0"),
            Colors("InteractiveLayer0"),
            Sizes("TerrainLayerPicSize0"),
            Sizes("InteractiveLayerPicSize0"),
        ]);
    }

    /// <summary>Reads the per-sprite ARGB modulation tint (0xAARRGGBB, default 0xFFFFFFFF) from TerrainLayer0 or InteractiveLayer0.</summary>
    public uint TintOf(int id, bool isLying)
    {
        if (!Understood)
            return 0xFFFFFFFFu;
        string targetSection = isLying ? "TerrainLayer0" : "InteractiveLayer0";
        foreach (var s in sections)
        {
            if (s.Name != targetSection)
                continue;
            foreach (var e in s.Entries)
            {
                if (e.Id != id)
                    continue;
                int a = 255, r = 255, g = 255, b = 255;
                foreach (var (k, v) in e.Values)
                {
                    if (!int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int num))
                        continue;
                    int clamped = Math.Clamp(num, 0, 255);
                    switch (k)
                    {
                        case "Alpha": a = clamped; break;
                        case "Red": r = clamped; break;
                        case "Green": g = clamped; break;
                        case "Blue": b = clamped; break;
                    }
                }
                return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
            }
        }
        return 0xFFFFFFFFu;
    }

    /// <summary>
    /// Sets or clears (when <paramref name="argb"/> is 0xFFFFFFFF) per-sprite ARGB tint &amp; alpha on the given <see cref="CoverObject"/> IDs.
    /// </summary>
    public PictureLooks WithTint(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects, IReadOnlySet<int> ids, uint argb)
    {
        if (!Understood)
            return this;

        var lyingTargets = lying.Where(p => ids.Contains(p.Id) && p.Thing is CoverObject).Select(p => p.Id).ToHashSet();
        var standingTargets = objects.Where(p => ids.Contains(p.Id) && p.Thing is CoverObject).Select(p => p.Id).ToHashSet();
        if (lyingTargets.Count == 0 && standingTargets.Count == 0)
            return this;

        var list = sections.ToList();
        if (argb != 0xFFFFFFFFu)
        {
            if (lyingTargets.Count > 0 && !list.Any(s => s.Name == "TerrainLayer0"))
                InsertColorSection(list, "TerrainLayer0");
            if (standingTargets.Count > 0 && !list.Any(s => s.Name == "InteractiveLayer0"))
                InsertColorSection(list, "InteractiveLayer0");
        }

        string aStr = ((argb >> 24) & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string rStr = ((argb >> 16) & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string gStr = ((argb >> 8) & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string bStr = (argb & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture);

        bool changed = list.Count != sections.Length;
        for (int idx = 0; idx < list.Count; idx++)
        {
            var sec = list[idx];
            var targets = sec.Name == "TerrainLayer0" ? lyingTargets : sec.Name == "InteractiveLayer0" ? standingTargets : null;
            if (targets is null || targets.Count == 0)
                continue;

            if (argb == 0xFFFFFFFFu)
            {
                var pruned = sec.Entries.RemoveAll(e => targets.Contains(e.Id));
                if (pruned != sec.Entries)
                {
                    list[idx] = sec with { Entries = pruned };
                    changed = true;
                }
                continue;
            }

            var keys = sec.Keys.Length > 0 ? sec.Keys : DefaultColorEntryKeys;
            // Ensure Alpha, Red, Green, Blue keys exist if an existing section only had a subset (e.g. Alpha + Red)
            foreach (string req in (string[])["Alpha", "Red", "Green", "Blue"])
                if (!keys.Contains(req))
                    keys = keys.Add(req);

            var existingById = sec.Entries.Where(e => targets.Contains(e.Id)).ToDictionary(e => e.Id);
            var updatedEntries = sec.Entries.RemoveAll(e => targets.Contains(e.Id));
            foreach (int id in targets)
            {
                var prev = existingById.GetValueOrDefault(id);
                var vals = ImmutableArray.CreateBuilder<(string Key, string Value)>(keys.Length);
                foreach (string k in keys)
                {
                    string prevVal = prev?.Values.FirstOrDefault(v => v.Key == k).Value ?? (k == "Light" ? "128" : "255");
                    string val = k switch
                    {
                        "Alpha" => aStr,
                        "Red" => rStr,
                        "Green" => gStr,
                        "Blue" => bStr,
                        _ => prevVal,
                    };
                    vals.Add((k, val));
                }
                updatedEntries = updatedEntries.Add(new(id, vals.MoveToImmutable()));
            }
            list[idx] = sec with { Entries = updatedEntries, Keys = keys };
            changed = true;
        }

        return changed ? new(raw, [.. list]) : this;

        static void InsertColorSection(List<Section> sectionsList, string name)
        {
            int beforePicSize = sectionsList.FindIndex(s => s.Sizes);
            var created = new Section(name, DefaultColorLayerLines, true, [], DefaultColorEntryKeys, true);
            if (beforePicSize >= 0)
                sectionsList.Insert(beforePicSize, created);
            else
                sectionsList.Add(created);
        }
    }

    public static MapState SetPictureTint(MapState state, IReadOnlySet<int> ids, uint argb)
    {
        if (state.Looks is null && argb == 0xFFFFFFFFu)
            return state;
        var baseLooks = state.Looks ?? CreateEmpty();
        if (!baseLooks.Understood)
            return state;
        var updated = baseLooks.WithTint(state.Lying, state.Objects, ids, argb);
        return ReferenceEquals(updated, state.Looks) ? state : state with { Looks = updated };
    }

    internal long Cost(PictureLooks before) => !Understood || !before.Understood ? 0
        : sections.Sum(s => MapEditor.Cost(before.sections.FirstOrDefault(b => b.Name == s.Name)?.Entries ?? [], s.Entries));

    /// <summary>Same count, kinds and picture names, so every picture still has its position.</summary>
    public static bool SamePositions(IReadOnlyList<Placed> before, IReadOnlyList<Placed> now) =>
        before.Select(Name).SequenceEqual(now.Select(Name));

    private static (Type, MapObjectType?, string?, string?) Name(Placed placed) =>
        (placed.Thing.GetType(), (placed.Thing as MapObject)?.Type, (placed.Thing as CoverObject)?.Ani.Value,
            (placed.Thing as CoverObject)?.Key.Value);
}
