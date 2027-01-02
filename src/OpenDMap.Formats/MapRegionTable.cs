using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenDMap.Formats;

/// <summary>
/// One rectangular map zone from <c>ini/region.ini</c> (13-column v4330 or 14-column v6090+/v7878) or <c>ini/region.json</c>
/// (Classic JSON clients): Safe/PK zones, Booth grids, City/Area Callout banners, Weather zones, CTF bases, and trigger regions.
/// </summary>
public sealed record MapRegion(
    uint MapId, int RegionType, int X, int Y, int Width, int Height,
    string Title = "none", string SubTitle = "none",
    int Data0 = 0, int Data1 = 0, int Data2 = 0, int Data3 = 0,
    string Extra1 = "none", string Extra2 = "none")
{
    public string KindName => RegionType switch
    {
        1 => "Weather",
        2 => "Global Weather",
        3 => "Statuary",
        4 => "City Banner",
        5 => "Map Banner",
        6 => "Safe / PK",
        8 => "Booth",
        9 => "Dance",
        24 => "CTF Arena",
        25 => "CTF Base",
        27 or 28 or 29 => "Area Callout",
        30 or 31 or 33 or 35 => "Trigger",
        _ => $"Type {RegionType}",
    };

    public string DisplayLabel =>
        HasText(Title) ? Title : HasText(SubTitle) ? SubTitle : KindName;

    public bool ContainsCell(int cellX, int cellY) =>
        Width > 0 && Height > 0 && cellX >= X && cellX < X + Width && cellY >= Y && cellY < Y + Height;

    public string FormatRow(int columns = 14)
    {
        string row13 = string.Create(CultureInfo.InvariantCulture,
            $"{MapId} {RegionType} {X} {Y} {Width} {Height} {Token(Title)} {Token(SubTitle)} {Data0} {Data1} {Data2} {Data3} {Token(Extra1)}");
        return columns <= 13 ? row13 : $"{row13} {Token(Extra2)}";
    }

    public JsonObject ToJsonObject() => new()
    {
        ["map_id"] = MapId,
        ["type"] = TypeToJson(RegionType),
        ["begin_x"] = X,
        ["begin_y"] = Y,
        ["width"] = Width,
        ["height"] = Height,
        ["string0"] = Token(Title),
        ["string1"] = Token(SubTitle),
        ["data0"] = Data0,
        ["data1"] = Data1,
        ["data2"] = Data2,
        ["data3"] = Data3,
        ["music"] = Token(Extra1),
    };

    private static JsonNode TypeToJson(int type) => type switch
    {
        1 => "city",
        2 => "weather",
        3 => "statuary",
        4 => "desc",
        5 => "global_desc",
        _ => type,
    };

    internal static int TypeFromJson(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number when el.TryGetInt32(out int n) => n,
        JsonValueKind.String => el.GetString() switch
        {
            "city" => 1,
            "weather" => 2,
            "statuary" => 3,
            "desc" => 4,
            "global_desc" => 5,
            var s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) => n,
            _ => 4,
        },
        _ => 4,
    };

    private static bool HasText(string? s) =>
        !string.IsNullOrWhiteSpace(s) && !s.Equals("none", StringComparison.OrdinalIgnoreCase) && !s.Equals("NULL", StringComparison.OrdinalIgnoreCase);

    private static string Token(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "none" : s.Trim().Replace(' ', '_');
}

public sealed class MapRegionTable
{
    public static readonly MapRegionTable Empty = new([]);

    public ImmutableArray<MapRegion> Regions { get; }

    private MapRegionTable(ImmutableArray<MapRegion> regions) => Regions = regions;

    public static MapRegionTable Read(Func<string, byte[]?> read)
    {
        if (read("ini/region.json") is { Length: > 0 } json)
            return ParseJson(Encoding.UTF8.GetString(GameText.WithoutByteOrderMark(json).Span));
        return read("ini/region.ini") is { Length: > 0 } ini ? Parse(GameText.Encoding.GetString(ini)) : Empty;
    }

    public static MapRegionTable Parse(string text)
    {
        var list = ImmutableArray.CreateBuilder<MapRegion>();
        foreach (string rawLine in text.Split('\n'))
            if (TryParseRow(rawLine, out _) is { } region)
                list.Add(region);
        return list.Count == 0 ? Empty : new(list.ToImmutable());
    }

    public static MapRegionTable ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Empty;
            var list = ImmutableArray.CreateBuilder<MapRegion>();
            foreach (var el in doc.RootElement.EnumerateArray())
                if (TryParseJsonItem(el) is { } r)
                    list.Add(r);
            return list.Count == 0 ? Empty : new(list.ToImmutable());
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public ImmutableArray<MapRegion> ForMap(IEnumerable<uint> mapIds)
    {
        var ids = mapIds.ToHashSet();
        return ids.Count == 0 || Regions.IsEmpty ? [] : [.. Regions.Where(r => ids.Contains(r.MapId))];
    }

    /// <summary>
    /// Replaces all rows belonging to <paramref name="mapId"/> while keeping comments, blank lines, other maps, and the client's
    /// 13- vs 14-column row width intact.
    /// </summary>
    public static string ReplaceForMap(string existingText, uint mapId, IEnumerable<MapRegion> mapRegions)
    {
        var wanted = mapRegions.ToArray();
        int columns = DetectColumns(existingText);
        string eol = existingText.Contains("\r\n", StringComparison.Ordinal) || existingText.Length == 0 ? "\r\n" : "\n";
        string[] lines = existingText.Length == 0 ? [] : existingText.Split('\n');
        int lastSlot = FindLastSlot(lines, mapId);

        var sb = new StringBuilder(existingText.Length + 128);
        int nextIdx = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string lineBody = lines[i].TrimEnd('\r');
            string lineEol = LineEol(lines, i);
            if (TryParseRow(lineBody, out _) is { } parsed && parsed.MapId == mapId)
            {
                nextIdx = EmitSlot(sb, wanted, nextIdx, i == lastSlot, parsed, lineBody, columns, lineEol, eol);
                continue;
            }
            sb.Append(lineBody).Append(lineEol);
        }
        if (lastSlot < 0 && wanted.Length > 0)
            AppendUnseenTail(sb, existingText, wanted, columns, eol);
        return sb.ToString();
    }

    private static int FindLastSlot(string[] lines, uint mapId)
    {
        int last = -1;
        for (int i = 0; i < lines.Length; i++)
            if (TryParseRow(lines[i], out _) is { } p && p.MapId == mapId)
                last = i;
        return last;
    }

    private static string LineEol(string[] lines, int i) =>
        i == lines.Length - 1 ? "" : lines[i].EndsWith('\r') ? "\r\n" : "\n";

    private static int EmitSlot(StringBuilder sb, MapRegion[] wanted, int nextIdx, bool isLastSlot,
        MapRegion existing, string existingRaw, int columns, string slotEol, string defaultEol)
    {
        if (nextIdx < wanted.Length)
        {
            var w = wanted[nextIdx++];
            sb.Append(w == existing ? existingRaw : w.FormatRow(columns)).Append(slotEol);
        }
        if (isLastSlot && nextIdx < wanted.Length)
        {
            if (slotEol.Length == 0 && sb.Length > 0)
                sb.Append(defaultEol);
            while (nextIdx < wanted.Length)
                sb.Append(wanted[nextIdx++].FormatRow(columns)).Append(defaultEol);
        }
        return nextIdx;
    }

    private static void AppendUnseenTail(StringBuilder sb, string existingText, MapRegion[] wanted, int columns, string eol)
    {
        if (sb.Length > 0 && !existingText.EndsWith('\n'))
            sb.Append(eol);
        foreach (var w in wanted)
            sb.Append(w.FormatRow(columns)).Append(eol);
    }

    public static string ReplaceForMapJson(string existingJson, uint mapId, IEnumerable<MapRegion> mapRegions)
    {
        var arr = string.IsNullOrWhiteSpace(existingJson) ? new JsonArray()
            : JsonNode.Parse(existingJson, documentOptions: new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonArray
                ?? new JsonArray();
        var kept = new JsonArray();
        bool inserted = false;
        foreach (var node in arr)
        {
            uint? id = (node as JsonObject)?["map_id"]?.GetValue<uint>();
            if (id == mapId)
            {
                if (!inserted)
                {
                    foreach (var r in mapRegions)
                        kept.Add(r.ToJsonObject());
                    inserted = true;
                }
                continue;
            }
            kept.Add(node?.DeepClone());
        }
        if (!inserted)
            foreach (var r in mapRegions)
                kept.Add(r.ToJsonObject());
        return kept.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\r\n";
    }

    private static int DetectColumns(string text)
    {
        int c13 = 0, c14 = 0;
        foreach (string line in text.Split('\n'))
        {
            if (TryParseRow(line, out int cols) is null)
                continue;
            if (cols <= 13) c13++;
            else c14++;
        }
        return c13 > 0 && c14 == 0 ? 13 : 14;
    }

    private static MapRegion? TryParseJsonItem(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("map_id", out var idProp) || !idProp.TryGetUInt32(out uint mapId))
            return null;
        int type = el.TryGetProperty("type", out var tProp) ? MapRegion.TypeFromJson(tProp) : 4;
        return new(mapId, type, JsonInt(el, "begin_x"), JsonInt(el, "begin_y"), JsonInt(el, "width"), JsonInt(el, "height"),
            JsonStr(el, "string0"), JsonStr(el, "string1"),
            JsonInt(el, "data0"), JsonInt(el, "data1"), JsonInt(el, "data2"), JsonInt(el, "data3"),
            JsonStr(el, "music"));
    }

    private static int JsonInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : 0;

    private static string JsonStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : "none";

    private static MapRegion? TryParseRow(string rawLine, out int columnCount)
    {
        columnCount = 0;
        int comment = rawLine.IndexOf("//", StringComparison.Ordinal);
        string line = (comment >= 0 ? rawLine[..comment] : rawLine).Trim();
        if (line.Length == 0 || line[0] == ';')
            return null;
        string[] p = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        columnCount = p.Length;
        if (p.Length < 8 || !uint.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint mapId)
            || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)
            || !int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
            || !int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cx)
            || !int.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cy))
            return null;
        return new(mapId, type, x, y, cx, cy, p[6], p[7],
            IntAt(p, 8), IntAt(p, 9), IntAt(p, 10), IntAt(p, 11),
            p.Length > 12 ? p[12] : "none", p.Length > 13 ? p[13] : "none");
    }

    private static int IntAt(string[] p, int idx) =>
        idx < p.Length && int.TryParse(p[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
}
