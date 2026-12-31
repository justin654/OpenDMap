using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace OpenDMap.Formats;

/// <summary>One mesh or particle layer inside a Conquer 3D effect definition.</summary>
public sealed record EffectPart(
    string ShapeId,
    string TextureId,
    int Asb = 5,
    int Adb = 6,
    float OffsetX = 0,
    float OffsetY = 0,
    float OffsetZ = 0);

/// <summary>A named Conquer 3D effect from ini/3DEffect.ini or ini/3DEffect.json.</summary>
public sealed record EffectDefinition(
    string Name,
    ImmutableArray<EffectPart> Parts,
    int FrameInterval = 33,
    int Delay = 0,
    int LoopInterval = 0);

/// <summary>
/// Reads Conquer Online's 3D effect catalogs: ini/3DEffect (.ini/.json), ini/3DEffectObj (.ini/.json, with ini/3DObj fallback),
/// and ini/3DTexture (.ini/.json).
/// </summary>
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
        var table = new EffectTable();

        // Shape catalogs: 3DObj first as fallback (.ini, .dbc, .json), then 3DEffectObj overrides
        foreach (string path in (ReadOnlySpan<string>)
            ["ini/3DObj.ini", "ini/3DObj.dbc", "ini/3DObj.json", "ini/3DEffectObj.ini", "ini/3DEffectObj.dbc", "ini/3DEffectObj.json"])
            if (read(path) is { } data)
            {
                if (path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase))
                    NpcTable.ReadRsdb(data, table.shapes);
                else
                    ReadIdMap(data, path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), table.shapes);
            }

        // Texture catalogs (.ini, .dbc, .json)
        foreach (string path in (ReadOnlySpan<string>)["ini/3DTexture.ini", "ini/3DTexture.dbc", "ini/3DTexture.json"])
            if (read(path) is { } data)
            {
                if (path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase))
                    NpcTable.ReadRsdb(data, table.textures);
                else
                    ReadIdMap(data, path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), table.textures);
            }

        // Effect master table: .ini first, then Conquer 7000+ ini/c3.wdb (BDMG), then .json overrides/adds
        if (read("ini/3DEffect.ini") is { } ini)
            ReadEffectsIni(ini, table.effects);
        if (read("ini/c3.wdb") is { } wdb)
            WdbArchive.ReadForEffects(wdb, table.shapes, table.textures, table.effects);
        if (read("ini/3DEffect.json") is { } json)
            ReadEffectsJson(json, table.effects);

        return table;
    }

    private static string NormalizeId(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
            return hex.ToString(CultureInfo.InvariantCulture);
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long num))
            return num.ToString(CultureInfo.InvariantCulture);
        return trimmed;
    }

    private static void ReadIdMap(byte[] data, bool isJson, Dictionary<string, string> target)
    {
        if (isJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } val)
                            target[NormalizeId(prop.Name)] = CleanPath(val);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            continue;
                        string? id = GetString(item, "Id", "ID", "EffectObjId", "ShapeId", "TextureId");
                        string? file = GetString(item, "File", "FileName", "Path", "Value");
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(file))
                            target[NormalizeId(id)] = CleanPath(file);
                    }
                }
            }
            catch (JsonException)
            {
            }
            return;
        }

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0 || line.StartsWith('['))
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            string key = line[..eq].Trim();
            string val = CleanPath(line[(eq + 1)..]);
            if (key.Length > 0 && val.Length > 0)
                target[NormalizeId(key)] = val;
        }
    }

    private static void ReadEffectsIni(byte[] data, Dictionary<string, EffectDefinition> target)
    {
        string? section = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                FlushSection();
                int end = line.IndexOf(']');
                section = (end < 0 ? line[1..] : line[1..end]).Trim();
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        FlushSection();

        void FlushSection()
        {
            if (!string.IsNullOrWhiteSpace(section) && BuildFromFields(section, fields) is { } def)
                target[section] = def;
            fields.Clear();
        }
    }

    private static EffectDefinition? BuildFromFields(string name, Dictionary<string, string> fields)
    {
        int amount = IntField(fields, 0, "Amount", "PartAmount", "Count");
        float baseOffX = FloatField(fields, 0, "OffsetX"), baseOffY = FloatField(fields, 0, "OffsetY"),
            baseOffZ = FloatField(fields, 0, "OffsetZ");
        int baseAsb = IntField(fields, 5, "ASB"), baseAdb = IntField(fields, 6, "ADB");

        var parts = ImmutableArray.CreateBuilder<EffectPart>();
        int limit = Math.Clamp(amount > 0 ? amount : 16, 1, 64);
        for (int i = 0; i < limit; i++)
        {
            string? shape = StringField(fields, $"EffectId{i}", $"ShapeId{i}", $"EffectObjId{i}", $"ObjId{i}");
            if (shape is null && i == 0 && amount <= 1)
                shape = StringField(fields, "EffectId", "ShapeId", "EffectObjId", "ObjId");
            if (string.IsNullOrWhiteSpace(shape))
            {
                if (amount <= 0 && i > 0)
                    break;
                continue;
            }
            string tex = StringField(fields, $"TextureId{i}", $"TexId{i}")
                ?? (i == 0 ? StringField(fields, "TextureId", "TexId") : null) ?? "-1";
            int asb = IntField(fields, baseAsb, $"ASB{i}");
            int adb = IntField(fields, baseAdb, $"ADB{i}");
            float ox = FloatField(fields, baseOffX, $"OffsetX{i}");
            float oy = FloatField(fields, baseOffY, $"OffsetY{i}");
            float oz = FloatField(fields, baseOffZ, $"OffsetZ{i}");
            parts.Add(new(shape, tex, asb, adb, ox, oy, oz));
        }

        if (parts.Count == 0)
            return null;

        int interval = Math.Clamp(IntField(fields, 33, "FrameInterval", "Interval"), 10, 5000);
        int delay = Math.Max(0, IntField(fields, 0, "Delay"));
        int loopInterval = Math.Max(0, IntField(fields, 0, "LoopInterval"));
        return new(name, parts.ToImmutable(), interval, delay, loopInterval);
    }

    private static void ReadEffectsJson(byte[] data, Dictionary<string, EffectDefinition> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && GetString(item, "Name", "Key") is { Length: > 0 } name
                        && ParseJsonEffect(name, item) is { } def)
                        target[name] = def;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.Object && ParseJsonEffect(prop.Name, prop.Value) is { } def)
                        target[prop.Name] = def;
            }
        }
        catch (JsonException)
        {
        }
    }

    private static EffectDefinition? ParseJsonEffect(string name, JsonElement obj)
    {
        var parts = ImmutableArray.CreateBuilder<EffectPart>();
        float baseOffX = GetFloat(obj, 0, "OffsetX"), baseOffY = GetFloat(obj, 0, "OffsetY"), baseOffZ = GetFloat(obj, 0, "OffsetZ");
        int baseAsb = GetInt(obj, 5, "ASB", "Asb"), baseAdb = GetInt(obj, 6, "ADB", "Adb");

        foreach (string arrayName in (ReadOnlySpan<string>)["Parts", "Effects", "SubEffects", "Items", "Layers"])
            if (TryProp(obj, arrayName, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sub in arr.EnumerateArray())
                {
                    if (sub.ValueKind != JsonValueKind.Object)
                        continue;
                    string? shape = GetString(sub, "EffectId", "ShapeId", "EffectObjId", "ObjId");
                    if (string.IsNullOrWhiteSpace(shape))
                        continue;
                    string tex = GetString(sub, "TextureId", "TexId") ?? "-1";
                    parts.Add(new(shape, tex,
                        GetInt(sub, baseAsb, "ASB", "Asb"),
                        GetInt(sub, baseAdb, "ADB", "Adb"),
                        GetFloat(sub, baseOffX, "OffsetX"),
                        GetFloat(sub, baseOffY, "OffsetY"),
                        GetFloat(sub, baseOffZ, "OffsetZ")));
                }
            }

        if (parts.Count == 0)
        {
            var flat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in obj.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    flat[p.Name] = p.Value.ToString();
            return BuildFromFields(name, flat);
        }

        int interval = Math.Clamp(GetInt(obj, 33, "FrameInterval", "Interval"), 10, 5000);
        int delay = Math.Max(0, GetInt(obj, 0, "Delay"));
        int loopInterval = Math.Max(0, GetInt(obj, 0, "LoopInterval"));
        return new(name, parts.ToImmutable(), interval, delay, loopInterval);
    }

    private static bool TryProp(JsonElement obj, string wanted, out JsonElement value)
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

    private static string? GetString(JsonElement obj, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
            if (TryProp(obj, name, out var val))
            {
                if (val.ValueKind == JsonValueKind.String)
                    return val.GetString()?.Trim();
                if (val.ValueKind == JsonValueKind.Number)
                    return val.ToString();
            }
        return null;
    }

    private static int GetInt(JsonElement obj, int fallback, params ReadOnlySpan<string> names) =>
        GetString(obj, names) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static float GetFloat(JsonElement obj, float fallback, params ReadOnlySpan<string> names) =>
        GetString(obj, names) is { } s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
            && float.IsFinite(v) ? v : fallback;

    private static string? StringField(Dictionary<string, string> fields, params ReadOnlySpan<string> keys)
    {
        foreach (string k in keys)
            if (fields.TryGetValue(k, out string? v) && !string.IsNullOrWhiteSpace(v))
                return v;
        return null;
    }

    private static int IntField(Dictionary<string, string> fields, int fallback, params ReadOnlySpan<string> keys) =>
        StringField(fields, keys) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v : fallback;

    private static float FloatField(Dictionary<string, string> fields, float fallback, params ReadOnlySpan<string> keys) =>
        StringField(fields, keys) is { } s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
            && float.IsFinite(v) ? v : fallback;

    private static string StripComment(string line)
    {
        int semi = line.IndexOf(';');
        if (semi >= 0)
            line = line[..semi];
        int slash = line.IndexOf("//", StringComparison.Ordinal);
        return slash >= 0 ? line[..slash] : line;
    }

    private static string CleanPath(string path) => path.Trim().Trim('"').Replace('\\', '/');
}
