using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace OpenDMap.Formats;

/// <summary>One mesh or particle layer inside a Conquer 3D effect definition.</summary>
public sealed record EffectPart(string ShapeId, string TextureId, int Asb = 5, int Adb = 6, float OffsetX = 0, float OffsetY = 0, float OffsetZ = 0);

/// <summary>A named Conquer 3D effect from ini/3DEffect.ini or ini/3DEffect.json.</summary>
public sealed record EffectDefinition(string Name, ImmutableArray<EffectPart> Parts, int FrameInterval = 33, int Delay = 0, int LoopInterval = 0);

/// <summary>Reads Conquer Online 3D effect catalogs (.ini/.dbc/.json/c3.wdb) and shares INI/JSON/ID helpers with <see cref="NpcTable"/>.</summary>
public sealed class EffectTable
{
    private readonly Dictionary<string, EffectDefinition> effects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> textures = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, EffectDefinition> Effects => effects;
    public EffectDefinition? Find(string name) => effects.GetValueOrDefault(name.Trim());
    public string? FindShape(string id) => shapes.GetValueOrDefault(NormalizeId(id));
    public string? FindTexture(string id) => textures.GetValueOrDefault(NormalizeId(id));

    public static EffectTable Read(Func<string, byte[]?> read)
    {
        var t = new EffectTable();
        ReadCatalog(read, ["ini/3DObj.ini", "ini/3DObj.dbc", "ini/3DObj.json", "ini/3DEffectObj.ini", "ini/3DEffectObj.dbc", "ini/3DEffectObj.json"], t.shapes);
        ReadCatalog(read, ["ini/3DTexture.ini", "ini/3DTexture.dbc", "ini/3DTexture.json"], t.textures);
        if (read("ini/3DEffect.ini") is { } ini)
            foreach (var (name, fields) in ReadIniSections(ini))
                if (name.Length > 0 && BuildFromFields(name, fields) is { } def)
                    t.effects[name] = def;
        if (read("ini/c3.wdb") is { } wdb)
            WdbArchive.ReadForEffects(wdb, t.shapes, t.textures, t.effects);
        if (read("ini/3DEffect.json") is { } json)
            ReadEffectsJson(json, t.effects);
        return t;
    }

    internal static void ReadCatalog(Func<string, byte[]?> read, ReadOnlySpan<string> paths, Dictionary<string, string> target)
    {
        foreach (string path in paths)
            if (read(path) is { } data)
            {
                if (path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase)) NpcTable.ReadRsdb(data, target);
                else if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) ReadIdMapJson(data, target);
                else ReadIdMapIni(data, target);
            }
    }

    private static void ReadIdMapIni(byte[] data, Dictionary<string, string> target)
    {
        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            int eq = line.Length > 0 && line[0] != '[' ? line.IndexOf('=') : -1;
            if (eq > 0 && line[..eq].Trim() is { Length: > 0 } k && CleanPath(line[(eq + 1)..]) is { Length: > 0 } v)
                target[NormalizeId(k)] = v;
        }
    }

    private static void ReadIdMapJson(byte[] data, Dictionary<string, string> target) => ReadJson(data, root =>
    {
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var p in root.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v)
                    target[NormalizeId(p.Name)] = CleanPath(v);
        if (root.ValueKind == JsonValueKind.Array)
            foreach (var item in root.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object
                    && JsonStr(item, "Id", "ID", "EffectObjId", "ShapeId", "TextureId", "MotionId") is { Length: > 0 } id
                    && JsonStr(item, "File", "FileName", "Path", "Value") is { Length: > 0 } file)
                    target[NormalizeId(id)] = CleanPath(file);
    });

    private static EffectDefinition? BuildFromFields(string name, Dictionary<string, string> f)
    {
        int amount = Int(f, 0, "Amount", "PartAmount", "Count");
        float bx = Float(f, 0, "OffsetX"), by = Float(f, 0, "OffsetY"), bz = Float(f, 0, "OffsetZ");
        int basb = Int(f, 5, "ASB"), badb = Int(f, 6, "ADB");
        var parts = ImmutableArray.CreateBuilder<EffectPart>();
        for (int i = 0, limit = Math.Clamp(amount > 0 ? amount : 16, 1, 64); i < limit; i++)
        {
            string? shape = PartShape(f, i, amount);
            if (string.IsNullOrWhiteSpace(shape))
            {
                if (amount <= 0 && i > 0) break;
                continue;
            }
            string tex = Field(f, $"TextureId{i}", $"TexId{i}") ?? (i == 0 ? Field(f, "TextureId", "TexId") : null) ?? "-1";
            parts.Add(new(shape, tex, Int(f, basb, $"ASB{i}"), Int(f, badb, $"ADB{i}"),
                Float(f, bx, $"OffsetX{i}"), Float(f, by, $"OffsetY{i}"), Float(f, bz, $"OffsetZ{i}")));
        }
        return parts.Count == 0 ? null : MakeEffect(name, parts.ToImmutable(),
            Int(f, 33, "FrameInterval", "Interval"), Int(f, 0, "Delay"), Int(f, 0, "LoopInterval"));
    }

    private static string? PartShape(Dictionary<string, string> f, int i, int amount) =>
        Field(f, $"EffectId{i}", $"ShapeId{i}", $"EffectObjId{i}", $"ObjId{i}")
        ?? (i == 0 && amount <= 1 ? Field(f, "EffectId", "ShapeId", "EffectObjId", "ObjId") : null);

    private static void ReadEffectsJson(byte[] data, Dictionary<string, EffectDefinition> target) => ReadJson(data, root =>
    {
        if (root.ValueKind == JsonValueKind.Array)
            foreach (var item in root.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && JsonStr(item, "Name", "Key") is { Length: > 0 } name && ParseJsonEffect(name, item) is { } def)
                    target[name] = def;
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var prop in root.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.Object && ParseJsonEffect(prop.Name, prop.Value) is { } def)
                    target[prop.Name] = def;
    });

    private static EffectDefinition? ParseJsonEffect(string name, JsonElement obj)
    {
        float bx = JsonFloat(obj, 0, "OffsetX"), by = JsonFloat(obj, 0, "OffsetY"), bz = JsonFloat(obj, 0, "OffsetZ");
        int basb = JsonInt(obj, 5, "ASB", "Asb"), badb = JsonInt(obj, 6, "ADB", "Adb");
        var parts = ImmutableArray.CreateBuilder<EffectPart>();
        foreach (string key in (ReadOnlySpan<string>)["Parts", "Effects", "SubEffects", "Items", "Layers"])
            if (TryProp(obj, key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var sub in arr.EnumerateArray())
                    if (sub.ValueKind == JsonValueKind.Object && JsonStr(sub, "EffectId", "ShapeId", "EffectObjId", "ObjId") is { Length: > 0 } shape)
                        parts.Add(new(shape, JsonStr(sub, "TextureId", "TexId") ?? "-1", JsonInt(sub, basb, "ASB", "Asb"),
                            JsonInt(sub, badb, "ADB", "Adb"), JsonFloat(sub, bx, "OffsetX"), JsonFloat(sub, by, "OffsetY"), JsonFloat(sub, bz, "OffsetZ")));
        if (parts.Count == 0)
        {
            var flat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in obj.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    flat[p.Name] = p.Value.ToString();
            return BuildFromFields(name, flat);
        }
        return MakeEffect(name, parts.ToImmutable(), JsonInt(obj, 33, "FrameInterval", "Interval"), JsonInt(obj, 0, "Delay"), JsonInt(obj, 0, "LoopInterval"));
    }

    private static EffectDefinition MakeEffect(string name, ImmutableArray<EffectPart> parts, int interval, int delay, int loop) =>
        new(name, parts, Math.Clamp(interval, 10, 5000), Math.Max(0, delay), Math.Max(0, loop));

    internal static IEnumerable<(string Section, Dictionary<string, string> Fields)> ReadIniSections(byte[] data)
    {
        string? section = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            if (line[0] == '[')
            {
                if (section is not null) yield return (section, fields);
                fields.Clear();
                int end = line.IndexOf(']');
                section = (end < 0 ? line[1..] : line[1..end]).Trim();
            }
            else if (section is not null && line.IndexOf('=') is > 0 and var eq)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        if (section is not null) yield return (section, fields);
    }

    internal static void ReadJson(byte[] data, Action<JsonElement> visit)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            visit(doc.RootElement);
        }
        catch (JsonException) { }
    }

    internal static void ForEachJsonObject(byte[] data, Action<JsonElement> visit) => ReadJson(data, root =>
    {
        if (root.ValueKind != JsonValueKind.Array) return;
        foreach (var item in root.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object)
                visit(item);
    });

    internal static bool TryProp(JsonElement obj, string wanted, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
            if (prop.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        value = default;
        return false;
    }

    internal static string? JsonStr(JsonElement obj, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
            if (TryProp(obj, name, out var v))
                return v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim()
                    : v.ValueKind == JsonValueKind.Number ? v.ToString() : null;
        return null;
    }

    internal static int JsonInt(JsonElement obj, int fallback, params ReadOnlySpan<string> names) => ParseInt(JsonStr(obj, names), fallback);
    internal static float JsonFloat(JsonElement obj, float fallback, params ReadOnlySpan<string> names) => ParseFloat(JsonStr(obj, names), fallback);

    internal static string? Field(Dictionary<string, string> f, params ReadOnlySpan<string> keys)
    {
        foreach (string k in keys)
            if (f.TryGetValue(k, out string? v) && !string.IsNullOrWhiteSpace(v))
                return v;
        return null;
    }

    internal static int Int(Dictionary<string, string> f, int fallback, params ReadOnlySpan<string> keys) => ParseInt(Field(f, keys), fallback);
    internal static float Float(Dictionary<string, string> f, float fallback, params ReadOnlySpan<string> keys) => ParseFloat(Field(f, keys), fallback);
    private static int ParseInt(string? s, int fb) => s is not null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fb;
    private static float ParseFloat(string? s, float fb) => s is not null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : fb;

    internal static string NormalizeId(string raw)
    {
        string t = raw.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(t.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
            return hex.ToString(CultureInfo.InvariantCulture);
        return long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out long num) ? num.ToString(CultureInfo.InvariantCulture) : t;
    }

    internal static string StripComment(string line)
    {
        if (line.IndexOf(';') is >= 0 and var semi) line = line[..semi];
        return line.IndexOf("//", StringComparison.Ordinal) is >= 0 and var slash ? line[..slash] : line;
    }

    internal static string CleanPath(string path) => path.Trim().Trim('"').Replace('\\', '/');
}
