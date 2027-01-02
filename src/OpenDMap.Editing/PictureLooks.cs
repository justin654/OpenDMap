using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record PictureLook(ImmutableArray<(string Section, ImmutableArray<(string Key, string Value)> Values)> Entries);

/// <summary>
/// Conquer .OtherData 5-channel color and brightness: ARGB (0xAARRGGBB) plus Light (0..255, where 128 = 1.0x neutral and 255 = 2.0x overbright).
/// </summary>
public readonly record struct LookColor(uint Argb, byte Light = 128)
{
    public static readonly LookColor Neutral = new(0xFFFFFFFFu, 128);
    public bool IsNeutral => Argb == 0xFFFFFFFFu && Light == 128;
    public byte A => (byte)(Argb >> 24);
    public byte R => (byte)(Argb >> 16);
    public byte G => (byte)(Argb >> 8);
    public byte B => (byte)Argb;

    public LookColor Combine(LookColor layer)
    {
        if (layer.IsNeutral) return this;
        if (IsNeutral) return layer;
        static uint Mul(byte a, byte b) => (uint)((a * b + 127) / 255);
        int light = (int)MathF.Round(Light * layer.Light / 128f);
        return new((Mul(A, layer.A) << 24) | (Mul(R, layer.R) << 16) | (Mul(G, layer.G) << 8) | Mul(B, layer.B),
            (byte)Math.Clamp(light, 0, 255));
    }
}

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
    private static readonly ImmutableArray<string> DefaultColorLayerLines =
    [
        "Alpha=255", "Light=128", "Red=255", "Green=255", "Blue=255",
        "PuzzleAlpha=255", "PuzzleLight=128", "PuzzleRed=255", "PuzzleGreen=255", "PuzzleBlue=255",
    ];
    private static readonly ImmutableArray<string> DefaultColorEntryKeys = ["Alpha", "Light", "Red", "Green", "Blue"];
    private static readonly string[] TintKeys = ["Alpha", "Light", "Red", "Green", "Blue"];

    [GeneratedRegex(@"^(Terrain|Interactive)Layer(PicSize)?0$")]
    private static partial Regex WithPictures();

    [GeneratedRegex(@"^SceneLayer(\d+)$")]
    private static partial Regex SceneLayerName();

    private readonly byte[] raw;
    private readonly ImmutableArray<Section> sections;

    private PictureLooks(byte[] raw, ImmutableArray<Section> sections)
    {
        this.raw = raw;
        this.sections = sections;
    }

    /// <summary>The file prints back the same. If not, only its bytes are kept.</summary>
    public bool Understood => !sections.IsDefault;

    private static Section HeaderSection() =>
        new("Header", ["SenceLayerAmount=0", "TerrainLayerAmount=1", "InteractiveLayerAmount=1"], false, [], [], true);
    private static Section SizesSection(string name) => new(name, [], true, [], [], true);
    private static Section ColorsSection(string name) => new(name, DefaultColorLayerLines, true, [], DefaultColorEntryKeys, true);

    public static PictureLooks Read(byte[] data, IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects)
    {
        byte[] raw = [.. data];
        var looks = new PictureLooks(raw, Parse(GameText.Encoding.GetString(raw), lying, objects));
        return looks.Understood && !looks.Write(lying, objects, null).AsSpan().SequenceEqual(raw) ? new(raw, default) : looks;
    }

    /// <summary>Most of 7878's files are exactly this, down to the head.</summary>
    internal static byte[] OnlySizes(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects,
        Func<string, string, (int Width, int Height)?> sizeOf) =>
        new PictureLooks([], [HeaderSection(), SizesSection("TerrainLayerPicSize0"), SizesSection("InteractiveLayerPicSize0")])
            .Write(lying, objects, sizeOf);

    /// <summary>Creates a standard Conquer .OtherData structure so maps without an existing .OtherData file can hold per-sprite tints.</summary>
    public static PictureLooks CreateEmpty() =>
        new([], [HeaderSection(), ColorsSection("TerrainLayer0"), ColorsSection("InteractiveLayer0"),
            SizesSection("TerrainLayerPicSize0"), SizesSection("InteractiveLayerPicSize0")]);

    /// <summary>Default if something isn't as we know it.</summary>
    private static ImmutableArray<Section> Parse(string text, IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects)
    {
        var sections = ImmutableArray.CreateBuilder<Section>();
        string[] lines = text.Split("\r\n");
        for (int i = 0; i < lines.Length && lines[i].Length > 0; i++)
        {
            if (ParseSection(lines, ref i, lying, objects, sections) is not { } section)
                return default;
            sections.Add(section);
        }
        return sections.ToImmutable();
    }

    private static Section? ParseSection(string[] lines, ref int i, IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects,
        ImmutableArray<Section>.Builder existing)
    {
        if (lines[i] is not ['[', .. var name, ']'])
            return null;
        var head = ImmutableArray.CreateBuilder<string>();
        for (i++; i < lines.Length && lines[i].Length > 0 && !lines[i].StartsWith(Amount, StringComparison.Ordinal); i++)
            head.Add(lines[i]);
        bool hasList = i < lines.Length && lines[i].StartsWith(Amount, StringComparison.Ordinal);
        var entries = new List<Entry>();
        var positions = new List<int>();
        if (hasList && !TryParseSectionList(name, lines, ref i, lying, objects, existing, entries, positions))
            return null;
        var keys = entries.Count > 0 ? entries[0].Values.Select(v => v.Key).ToImmutableArray() : [];
        bool inOrder = positions.Zip(positions.Skip(1), (a, b) => a < b).All(rising => rising);
        return new(name, head.ToImmutable(), hasList, [.. entries], keys, inOrder);
    }

    private static bool TryParseSectionList(string name, string[] lines, ref int i, IReadOnlyList<Placed> lying,
        IReadOnlyList<Placed> objects, ImmutableArray<Section>.Builder existing, List<Entry> entries, List<int> positions)
    {
        bool isScene = SceneLayerName().IsMatch(name);
        if ((!WithPictures().IsMatch(name) && !isScene) || existing.Any(s => s.Name == name))
            return false;
        var pool = isScene ? [] : name.StartsWith("Terrain", StringComparison.Ordinal) ? lying : objects;
        return ParseList(lines, ref i, pool, entries, positions);
    }

    /// <param name="i">The line with the amount; then the one behind the list.</param>
    private static bool ParseList(string[] lines, ref int i, IReadOnlyList<Placed> pictures, List<Entry> entries, List<int> positions)
    {
        for (i++; i < lines.Length && lines[i].Length > 0;)
        {
            string number = entries.Count.ToString(CultureInfo.InvariantCulture);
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
        static Dictionary<int, int> Positions(IReadOnlyList<Placed> list) => Enumerable.Range(0, list.Count).ToDictionary(i => list[i].Id);
        Dictionary<int, int> lyingAt = Positions(lying), objectsAt = Positions(objects);
        var text = new StringBuilder();
        foreach (var section in sections)
            WriteSection(text, section, section.Lying ? lying : objects, section.Lying ? lyingAt : objectsAt, sizeOf);
        return GameText.Encoding.GetBytes(text.ToString());
    }

    private void WriteSection(StringBuilder text, Section section, IReadOnlyList<Placed> things,
        Dictionary<int, int> at, Func<string, string, (int Width, int Height)?>? sizeOf)
    {
        text.Append('[').Append(section.Name).Append("]\r\n");
        foreach (string line in section.Lines)
            text.Append(line).Append("\r\n");
        if (section.HasList)
        {
            IEnumerable<Entry> all = section.Entries.Where(e => at.ContainsKey(e.Id));
            if (section.Sizes && sizeOf is not null)
                all = all.Concat(SizesOf(section, things, sizeOf));
            if (section.InOrder)
                all = all.OrderBy(e => at[e.Id]);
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
        return !sections.Any(s => s.HasList && added.Contains(s.Name)) ? this
            : new(raw, [.. sections.Select(s => s.HasList && added.Contains(s.Name) ? MergeSection(s, added[s.Name]) : s)]);
    }

    private Section MergeSection(Section section, IEnumerable<(string Section, int Id, ImmutableArray<(string Key, string Value)> Values)> incoming)
    {
        var list = incoming.ToArray();
        var keys = KeysOf(section) is { Length: > 0 } known ? known : [.. list[0].Values.Select(v => v.Key)];
        var told = list.Select(e => e.Id).ToHashSet();
        return section with
        {
            Entries = section.Entries.RemoveAll(e => told.Contains(e.Id)).AddRange(list
                .Select(e => new Entry(e.Id, [.. keys.Select(k => (k, e.Values.FirstOrDefault(v => v.Key == k).Value ?? "0"))]))),
            Keys = keys,
        };
    }

    public PictureLooks Remove(IReadOnlySet<int> ids) => !Understood || !sections.Any(s => s.Entries.Any(e => ids.Contains(e.Id))) ? this
        : new(raw, [.. sections.Select(s => s with { Entries = s.Entries.RemoveAll(e => ids.Contains(e.Id)) })]);

    /// <summary>Reads the per-sprite ARGB modulation tint (0xAARRGGBB, default 0xFFFFFFFF) from TerrainLayer0 or InteractiveLayer0.</summary>
    public uint TintOf(int id, bool isLying) => OwnSpriteLookOf(id, isLying).Argb;

    /// <summary>Reads the per-sprite .OtherData Light value (0..255, default 128 = 1.0x) from TerrainLayer0 or InteractiveLayer0.</summary>
    public byte LightOf(int id, bool isLying) => OwnSpriteLookOf(id, isLying).Light;

    /// <summary>The sprite's own .OtherData entry color &amp; light without layer-header multiplication.</summary>
    public LookColor OwnSpriteLookOf(int id, bool isLying)
    {
        if (!Understood)
            return LookColor.Neutral;
        string targetSection = isLying ? "TerrainLayer0" : "InteractiveLayer0";
        var entry = sections.FirstOrDefault(s => s.Name == targetSection)?.Entries.FirstOrDefault(e => e.Id == id);
        return entry is null ? LookColor.Neutral : ParseEntryLook(entry.Values);
    }

    /// <summary>Effective sprite color &amp; light in Conquer.exe: own entry multiplied by its layer header color &amp; light.</summary>
    public LookColor SpriteLookOf(int id, bool isLying) => OwnSpriteLookOf(id, isLying).Combine(LayerSpritesLook(isLying));

    /// <summary>Ground terrain (.pul/.pux) Puzzle* tint &amp; light from [TerrainLayer0].</summary>
    public LookColor GroundLook => HeaderLookOf("TerrainLayer0", puzzle: true);

    /// <summary>Layer-wide sprite tint &amp; light from [TerrainLayer0] or [InteractiveLayer0] header lines.</summary>
    public LookColor LayerSpritesLook(bool isLying) => HeaderLookOf(isLying ? "TerrainLayer0" : "InteractiveLayer0", puzzle: false);

    /// <summary>Parallax background .pul tint &amp; light from [SceneLayer{index}] (Puzzle* combined with layer Alpha/Light/RGB).</summary>
    public LookColor SceneLayerLook(int layerIndex) =>
        HeaderLookOf($"SceneLayer{layerIndex}", puzzle: true).Combine(HeaderLookOf($"SceneLayer{layerIndex}", puzzle: false));

    /// <summary>Parallax sprite (Type 3) tint &amp; light from [SceneLayer{index}] header Alpha/Light/RGB.</summary>
    public LookColor SceneLayerSpritesLook(int layerIndex) => HeaderLookOf($"SceneLayer{layerIndex}", puzzle: false);

    private LookColor HeaderLookOf(string sectionName, bool puzzle) =>
        !Understood || sections.FirstOrDefault(s => s.Name == sectionName) is not { } sec
            ? LookColor.Neutral : ParseLinesLook(sec.Lines, puzzle ? "Puzzle" : "");

    private static LookColor ParseLinesLook(ImmutableArray<string> lines, string prefix)
    {
        int a = 255, l = 128, r = 255, g = 255, b = 255;
        foreach (string line in lines)
        {
            int eq = line.IndexOf('=');
            if (eq <= prefix.Length || !line.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            if (!int.TryParse(line.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                continue;
            AssignChannel(line.AsSpan(prefix.Length, eq - prefix.Length), Math.Clamp(num, 0, 255), ref a, ref l, ref r, ref g, ref b);
        }
        return new(((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b, (byte)l);
    }

    private static LookColor ParseEntryLook(ImmutableArray<(string Key, string Value)> values)
    {
        int a = 255, l = 128, r = 255, g = 255, b = 255;
        foreach (var (k, v) in values)
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                AssignChannel(k, Math.Clamp(num, 0, 255), ref a, ref l, ref r, ref g, ref b);
        return new(((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b, (byte)l);
    }

    private static void AssignChannel(ReadOnlySpan<char> key, int c, ref int a, ref int l, ref int r, ref int g, ref int b)
    {
        switch (key)
        {
            case "Alpha": a = c; break;
            case "Light": l = c; break;
            case "Red": r = c; break;
            case "Green": g = c; break;
            case "Blue": b = c; break;
        }
    }

    /// <summary>
    /// Sets or clears (when <paramref name="argb"/> is 0xFFFFFFFF and existing Light is 128) per-sprite ARGB tint &amp; alpha.
    /// </summary>
    public PictureLooks WithTint(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects, IReadOnlySet<int> ids, uint argb) =>
        WithLook(lying, objects, ids, argb, light: null);

    /// <summary>Sets per-sprite ARGB tint and/or Light (0..255, 128 = 1.0x) on the given <see cref="CoverObject"/> IDs.</summary>
    public PictureLooks WithLook(IReadOnlyList<Placed> lying, IReadOnlyList<Placed> objects, IReadOnlySet<int> ids, uint? argb, byte? light)
    {
        if (!Understood || (argb is null && light is null))
            return this;
        var lyingTargets = CoverTargets(lying, ids);
        var standingTargets = CoverTargets(objects, ids);
        var list = sections.ToList();
        bool addSection = argb is not (null or 0xFFFFFFFFu) || light is not (null or 128);
        bool changed = ApplySectionLooks(list, "TerrainLayer0", lyingTargets, argb, light, addSection)
            | ApplySectionLooks(list, "InteractiveLayer0", standingTargets, argb, light, addSection);
        return changed ? new(raw, [.. list]) : this;
    }

    private static bool ApplySectionLooks(List<Section> list, string name, HashSet<int> targets, uint? argb, byte? light, bool addSection)
    {
        if (targets.Count == 0)
            return false;
        if (addSection)
            EnsureColorSection(list, name);
        int idx = list.FindIndex(s => s.Name == name);
        if (idx < 0)
            return false;
        var updated = UpdateLookEntries(list[idx], targets, argb, light);
        if (updated == list[idx] && !addSection)
            return false;
        list[idx] = updated;
        return true;
    }

    private static HashSet<int> CoverTargets(IReadOnlyList<Placed> items, IReadOnlySet<int> ids) =>
        items.Where(p => ids.Contains(p.Id) && p.Thing is CoverObject).Select(p => p.Id).ToHashSet();

    private static void EnsureColorSection(List<Section> list, string name)
    {
        if (list.Any(s => s.Name == name))
            return;
        int at = list.FindIndex(s => s.Sizes);
        var created = ColorsSection(name);
        if (at >= 0) list.Insert(at, created);
        else list.Add(created);
    }

    private static Section UpdateLookEntries(Section sec, HashSet<int> targets, uint? argb, byte? light)
    {
        var prevById = sec.Entries.Where(e => targets.Contains(e.Id)).ToDictionary(e => e.Id);
        var pruned = sec.Entries.RemoveAll(e => targets.Contains(e.Id));
        var keys = sec.Keys.Length > 0 ? sec.Keys : DefaultColorEntryKeys;
        foreach (string req in TintKeys)
            if (!keys.Contains(req))
                keys = keys.Add(req);

        var added = new List<Entry>();
        foreach (int id in targets)
        {
            var prev = prevById.GetValueOrDefault(id);
            var old = prev is null ? LookColor.Neutral : ParseEntryLook(prev.Values);
            var next = new LookColor(argb ?? old.Argb, light ?? old.Light);
            if (!next.IsNeutral)
                added.Add(FormatLookEntry(id, prev, keys, next));
        }
        var entries = added.Count == 0 ? pruned : pruned.AddRange(added);
        return entries == sec.Entries ? sec : sec with { Entries = entries, Keys = added.Count > 0 ? keys : sec.Keys };
    }

    private static Entry FormatLookEntry(int id, Entry? prev, ImmutableArray<string> keys, LookColor look) =>
        new(id, [.. keys.Select(k => (k, k switch
        {
            "Alpha" => look.A.ToString(CultureInfo.InvariantCulture),
            "Light" => look.Light.ToString(CultureInfo.InvariantCulture),
            "Red" => look.R.ToString(CultureInfo.InvariantCulture),
            "Green" => look.G.ToString(CultureInfo.InvariantCulture),
            "Blue" => look.B.ToString(CultureInfo.InvariantCulture),
            _ => prev?.Values.FirstOrDefault(v => v.Key == k).Value ?? "255",
        }))]);

    public PictureLooks WithHeaderLook(string sectionName, bool puzzle, LookColor look, bool isSceneLayer = false)
    {
        if (!Understood)
            return this;
        var list = sections.ToList();
        int idx = EnsureHeaderSection(list, sectionName, look.IsNeutral, isSceneLayer);
        if (idx < 0)
            return this;

        var sec = list[idx];
        var newLines = SetHeaderLines(sec.Lines, puzzle ? "Puzzle" : "", look);
        if (isSceneLayer && puzzle)
            newLines = SetHeaderLines(newLines, "", LookColor.Neutral);
        if (newLines.SequenceEqual(sec.Lines) && list.Count == sections.Length)
            return this;
        list[idx] = sec with { Lines = newLines };
        if (isSceneLayer)
            UpdateSceneLayerCount(list);
        return new(raw, [.. list]);
    }

    private static int EnsureHeaderSection(List<Section> list, string sectionName, bool isNeutral, bool isSceneLayer)
    {
        int idx = list.FindIndex(s => s.Name == sectionName);
        if (idx >= 0 || isNeutral)
            return idx;
        if (!isSceneLayer)
        {
            EnsureColorSection(list, sectionName);
            return list.FindIndex(s => s.Name == sectionName);
        }
        int insertAt = list.FindIndex(IsAfterSceneLayers);
        int target = insertAt >= 0 ? insertAt : list.Count;
        list.Insert(target, new Section(sectionName, DefaultColorLayerLines, false, [], [], true));
        return target;
    }

    private static bool IsAfterSceneLayers(Section s) =>
        s.Sizes || s.Name.StartsWith("Terrain", StringComparison.Ordinal) || s.Name.StartsWith("Interactive", StringComparison.Ordinal);

    public PictureLooks RemapSceneLayers(IReadOnlyDictionary<int, int> indexMap)
    {
        if (!Understood || sections.All(s => !SceneLayerName().IsMatch(s.Name)))
            return this;
        var list = new List<Section>(sections.Length);
        bool changed = false;
        foreach (var sec in sections)
        {
            var m = SceneLayerName().Match(sec.Name);
            if (!m.Success)
            {
                list.Add(sec);
                continue;
            }
            int oldIdx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!indexMap.TryGetValue(oldIdx, out int newIdx))
            {
                changed = true;
                continue;
            }
            string newName = $"SceneLayer{newIdx}";
            if (newName != sec.Name)
                changed = true;
            list.Add(sec with { Name = newName });
        }
        if (!changed)
            return this;
        UpdateSceneLayerCount(list);
        return new(raw, [.. list]);
    }

    private static void UpdateSceneLayerCount(List<Section> list)
    {
        int count = list.Count(s => SceneLayerName().IsMatch(s.Name));
        int hIdx = list.FindIndex(s => s.Name == "Header");
        if (hIdx < 0)
            return;
        var h = list[hIdx];
        var lines = h.Lines.Select(l => l.StartsWith("SenceLayerAmount=", StringComparison.Ordinal) ? $"SenceLayerAmount={count}" : l)
            .ToImmutableArray();
        list[hIdx] = h with { Lines = lines };
    }

    private static ImmutableArray<string> SetHeaderLines(ImmutableArray<string> lines, string prefix, LookColor look)
    {
        (string Key, byte Val)[] pairs =
            [($"{prefix}Alpha", look.A), ($"{prefix}Light", look.Light), ($"{prefix}Red", look.R), ($"{prefix}Green", look.G), ($"{prefix}Blue", look.B)];
        var list = lines.IsEmpty ? [.. DefaultColorLayerLines] : lines.ToList();
        foreach (var (key, val) in pairs)
        {
            string formatted = $"{key}={val.ToString(CultureInfo.InvariantCulture)}";
            int at = list.FindIndex(l => l.StartsWith($"{key}=", StringComparison.Ordinal));
            if (at >= 0) list[at] = formatted;
            else list.Add(formatted);
        }
        return [.. list];
    }

    public static MapState SetPictureTint(MapState state, IReadOnlySet<int> ids, uint argb) =>
        SetPictureLook(state, ids, argb, light: null);

    public static MapState SetPictureLight(MapState state, IReadOnlySet<int> ids, byte light) =>
        SetPictureLook(state, ids, argb: null, light);

    public static MapState SetPictureLook(MapState state, IReadOnlySet<int> ids, uint? argb, byte? light)
    {
        if (state.Looks is null && (argb is null or 0xFFFFFFFFu) && (light is null or 128))
            return state;
        var baseLooks = state.Looks ?? CreateEmpty();
        if (!baseLooks.Understood)
            return state;
        var updated = baseLooks.WithLook(state.Lying, state.Objects, ids, argb, light);
        return ReferenceEquals(updated, state.Looks) ? state : state with { Looks = updated };
    }

    public static MapState SetGroundLook(MapState state, LookColor look) =>
        ApplyHeaderLook(state, "TerrainLayer0", puzzle: true, look, isSceneLayer: false);

    public static MapState SetLayerSpritesLook(MapState state, bool isLying, LookColor look) =>
        ApplyHeaderLook(state, isLying ? "TerrainLayer0" : "InteractiveLayer0", puzzle: false, look, isSceneLayer: false);

    public static MapState SetSceneLayerLook(MapState state, int layerIndex, LookColor look) =>
        ApplyHeaderLook(state, $"SceneLayer{layerIndex}", puzzle: true, look, isSceneLayer: true);

    private static MapState ApplyHeaderLook(MapState state, string section, bool puzzle, LookColor look, bool isSceneLayer)
    {
        if (state.Looks is null && look.IsNeutral)
            return state;
        var baseLooks = state.Looks ?? CreateEmpty();
        if (!baseLooks.Understood)
            return state;
        var updated = baseLooks.WithHeaderLook(section, puzzle, look, isSceneLayer);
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
