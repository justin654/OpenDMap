using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenDMap.Formats;

/// <summary>
/// A rectangular map audio zone from <c>ini/MusicRegion.ini</c> in newer Conquer clients (6000+/7000+), where background music and
/// regional ambient <c>.mp3</c>/<c>.wav</c> tracks replaced <c>.DMap</c> point <see cref="SoundObject"/> emitters.
/// </summary>
public sealed record MusicRegion
{
    public MusicRegion(
        string section, uint mapId, int x, int y, int width, int height,
        string? titleMusic, ImmutableArray<string> tracks,
        int titleMusicTime = 0, ImmutableArray<int> trackTimes = default, int delayTime = 5,
        ImmutableArray<string> extraLines = default)
    {
        Section = section;
        MapId = mapId;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        TitleMusic = titleMusic;
        Tracks = tracks.IsDefault ? [] : tracks;
        TitleMusicTime = titleMusicTime;
        TrackTimes = trackTimes.IsDefault ? [] : trackTimes;
        DelayTime = delayTime;
        ExtraLines = extraLines.IsDefault ? [] : extraLines;
    }

    public string Section { get; init; }
    public uint MapId { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string? TitleMusic { get; init; }
    public ImmutableArray<string> Tracks { get; init; }
    public int TitleMusicTime { get; init; }
    public ImmutableArray<int> TrackTimes { get; init; }
    public int DelayTime { get; init; }
    public ImmutableArray<string> ExtraLines { get; init; }

    public string PrimaryTrack => Tracks.FirstOrDefault() ?? TitleMusic ?? "";

    public bool ContainsCell(int cellX, int cellY) =>
        Width > 0 && Height > 0 && cellX >= X && cellX < X + Width && cellY >= Y && cellY < Y + Height;

    public long Area => Math.Max(1L, Width) * Math.Max(1L, Height);

    public bool SameDefinition(MusicRegion other) =>
        Section == other.Section && MapId == other.MapId && X == other.X && Y == other.Y
        && Width == other.Width && Height == other.Height && TitleMusic == other.TitleMusic
        && Tracks.SequenceEqual(other.Tracks) && TitleMusicTime == other.TitleMusicTime
        && DelayTime == other.DelayTime
        && TrackTimes.SequenceEqual(other.TrackTimes)
        && ExtraLines.SequenceEqual(other.ExtraLines);

    public JsonObject ToJsonObject()
    {
        var obj = new JsonObject
        {
            ["map_id"] = MapId,
            ["begin_x"] = X,
            ["begin_y"] = Y,
            ["width"] = Width,
            ["height"] = Height,
        };
        if (TitleMusic is { Length: > 0 } title)
            obj["title"] = new JsonObject { ["path"] = title, ["time"] = TitleMusicTime > 0 ? TitleMusicTime : 30 };
        var other = new JsonArray();
        for (int i = 0; i < Tracks.Length; i++)
            other.Add(new JsonObject { ["path"] = Tracks[i], ["time"] = i < TrackTimes.Length && TrackTimes[i] > 0 ? TrackTimes[i] : 60 });
        obj["other"] = other;
        obj["interval"] = DelayTime >= 0 ? DelayTime : 5;
        return obj;
    }
}

public sealed class MusicRegionTable
{
    public static readonly MusicRegionTable Empty = new([]);

    private sealed record RawChunk(string LeadingText, string SectionText, MusicRegion? Parsed);

    public ImmutableArray<MusicRegion> Regions { get; }

    private MusicRegionTable(ImmutableArray<MusicRegion> regions) => Regions = regions;

    public static MusicRegionTable Read(Func<string, byte[]?> read)
    {
        if (read("ini/MusicRegion.json") is { Length: > 0 } json)
            return ParseJson(Encoding.UTF8.GetString(GameText.WithoutByteOrderMark(json).Span));
        return read("ini/MusicRegion.ini") is { Length: > 0 } data ? Parse(GameText.Encoding.GetString(data)) : Empty;
    }

    public static MusicRegionTable ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Empty;
            var list = ImmutableArray.CreateBuilder<MusicRegion>();
            int idx = 1;
            foreach (var el in doc.RootElement.EnumerateArray())
                if (TryParseJsonItem(el, idx++) is { } r)
                    list.Add(r);
            return list.Count == 0 ? Empty : new(list.ToImmutable());
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public static string ReplaceForMapJson(string existingJson, uint mapId, IEnumerable<MusicRegion> mapRegions)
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

    private static MusicRegion? TryParseJsonItem(JsonElement el, int index)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("map_id", out var idProp) || !idProp.TryGetUInt32(out uint mapId))
            return null;
        var (title, titleTime) = ReadJsonTitle(el);
        var (tracks, times) = ReadJsonTracks(el);
        if (title is null && tracks.IsEmpty)
            return null;
        int x = JsonInt(el, "begin_x", 0), y = JsonInt(el, "begin_y", 0);
        int w = Math.Max(1, JsonInt(el, "width", 999)), h = Math.Max(1, JsonInt(el, "height", 999));
        int delay = JsonInt(el, "interval", 5);
        return new($"MusicRegion{index:D3}", mapId, x, y, w, h, title, tracks, titleTime, times, delay);
    }

    private static (string? Path, int Time) ReadJsonTitle(JsonElement el)
    {
        if (!el.TryGetProperty("title", out var t) || t.ValueKind != JsonValueKind.Object)
            return (null, 0);
        string? path = t.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? CleanTrack(p.GetString()) : null;
        return (path, path is null ? 0 : JsonInt(t, "time", 30));
    }

    private static (ImmutableArray<string> Tracks, ImmutableArray<int> Times) ReadJsonTracks(JsonElement el)
    {
        var tracks = ImmutableArray.CreateBuilder<string>();
        var times = ImmutableArray.CreateBuilder<int>();
        if (el.TryGetProperty("other", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
                    && CleanTrack(p.GetString()) is { } clean && !tracks.Contains(clean, StringComparer.OrdinalIgnoreCase))
                {
                    tracks.Add(clean);
                    times.Add(JsonInt(item, "time", 60));
                }
        return (tracks.ToImmutable(), times.ToImmutable());
    }

    private static int JsonInt(JsonElement el, string prop, int fallback) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : fallback;

    public static MusicRegionTable Parse(string text)
    {
        var list = ImmutableArray.CreateBuilder<MusicRegion>();
        foreach (var chunk in SplitChunks(text))
            if (chunk.Parsed is { } r)
                list.Add(r);
        return list.Count == 0 ? Empty : new(list.ToImmutable());
    }

    public ImmutableArray<MusicRegion> ForMap(IEnumerable<uint> mapIds)
    {
        var ids = mapIds.ToHashSet();
        return ids.Count == 0 || Regions.IsEmpty ? []
            : [.. Regions.Where(r => ids.Contains(r.MapId) && !string.IsNullOrWhiteSpace(r.PrimaryTrack))];
    }

    public IEnumerable<string> AllTracks() =>
        Regions.SelectMany(r => r.TitleMusic is { } title ? r.Tracks.Prepend(title) : r.Tracks)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    public static string FormatSection(MusicRegion r)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(r.Section).Append("]\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Mapid={r.MapId}\r\nBound_X={r.X}\r\nBound_Y={r.Y}\r\nBound_CX={r.Width}\r\nBound_CY={r.Height}\r\n");
        sb.Append("TitleMusic=").Append(r.TitleMusic ?? "NULL").Append("\r\n");
        int titleSecs = r.TitleMusic is null ? 0 : (r.TitleMusicTime > 0 ? r.TitleMusicTime : 30);
        sb.Append(CultureInfo.InvariantCulture, $"TitleMusicTime={titleSecs}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"Amount={r.Tracks.Length}\r\n");
        for (int i = 0; i < r.Tracks.Length; i++)
        {
            int secs = !r.TrackTimes.IsDefault && i < r.TrackTimes.Length && r.TrackTimes[i] > 0 ? r.TrackTimes[i] : 60;
            sb.Append(CultureInfo.InvariantCulture, $"Music{i}={r.Tracks[i]}\r\nMusicTime{i}={secs}\r\n");
        }
        sb.Append(CultureInfo.InvariantCulture, $"DelayTime={(r.DelayTime >= 0 ? r.DelayTime : 5)}\r\n");
        if (!r.ExtraLines.IsDefaultOrEmpty)
            foreach (string extra in r.ExtraLines)
                sb.Append(extra).Append("\r\n");
        sb.Append("\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// Surgically replaces only <paramref name="mapId"/>'s sections in <paramref name="existingText"/>, keeping all other maps'
    /// raw lines, durations, and comments 100% untouched byte-for-byte.
    /// </summary>
    public static string ReplaceForMap(string existingText, uint mapId, IEnumerable<MusicRegion> mapRegions)
    {
        var wanted = mapRegions.ToArray();
        var chunks = SplitChunks(existingText);
        var oldForMap = chunks.Where(c => c.Parsed?.MapId == mapId).ToList();
        var sb = new StringBuilder(existingText.Length + 256);
        bool inserted = false;
        foreach (var chunk in chunks)
        {
            if (chunk.Parsed?.MapId == mapId)
            {
                if (!inserted)
                {
                    AppendWanted(sb, wanted, oldForMap);
                    inserted = true;
                }
                continue;
            }
            sb.Append(chunk.LeadingText).Append(chunk.SectionText);
        }
        if (!inserted && wanted.Length > 0)
        {
            if (sb.Length > 0 && !existingText.EndsWith("\n", StringComparison.Ordinal))
                sb.Append("\r\n");
            AppendWanted(sb, wanted, oldForMap);
        }
        return sb.ToString();
    }

    private static void AppendWanted(StringBuilder sb, MusicRegion[] wanted, List<RawChunk> oldForMap)
    {
        foreach (var r in wanted)
        {
            var exact = oldForMap.FirstOrDefault(c => c.Parsed is not null && c.Parsed.SameDefinition(r));
            if (exact is not null)
            {
                sb.Append(exact.LeadingText).Append(exact.SectionText);
                continue;
            }
            var sameSection = oldForMap.FirstOrDefault(c => c.Parsed?.Section == r.Section);
            if (sameSection is not null)
                sb.Append(sameSection.LeadingText);
            sb.Append(FormatSection(r));
        }
    }

    private static List<RawChunk> SplitChunks(string text)
    {
        var chunks = new List<RawChunk>();
        if (text.Length == 0)
            return chunks;
        string[] lines = text.Split('\n');
        var pendingLead = new StringBuilder();
        var sectionBuf = new StringBuilder();
        string? sectionName = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var extras = new List<string>();
        string currentLead = "";

        for (int i = 0; i < lines.Length; i++)
        {
            bool last = i == lines.Length - 1;
            if (last && lines[i].Length == 0)
                break;
            string rawWithEol = last ? lines[i] : lines[i] + "\n";
            string trimmed = StripComment(lines[i]).Trim();
            if (trimmed is ['[', .. var header, ']'])
            {
                if (sectionName is not null)
                    chunks.Add(new(currentLead, sectionBuf.ToString(), BuildRegion(sectionName, fields, extras)));
                currentLead = pendingLead.ToString();
                pendingLead.Clear();
                sectionBuf.Clear().Append(rawWithEol);
                sectionName = header.Trim();
                fields.Clear();
                extras.Clear();
                continue;
            }
            if (sectionName is null)
            {
                pendingLead.Append(rawWithEol);
                continue;
            }
            if (trimmed.Length == 0 || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                pendingLead.Append(rawWithEol);
                continue;
            }
            if (pendingLead.Length > 0)
            {
                sectionBuf.Append(pendingLead);
                pendingLead.Clear();
            }
            sectionBuf.Append(rawWithEol);
            RecordField(trimmed, fields, extras);
        }
        if (sectionName is not null)
        {
            sectionBuf.Append(pendingLead);
            chunks.Add(new(currentLead, sectionBuf.ToString(), BuildRegion(sectionName, fields, extras)));
        }
        else if (pendingLead.Length > 0)
            chunks.Add(new(pendingLead.ToString(), "", null));
        return chunks;
    }

    private static void RecordField(string trimmed, Dictionary<string, string> fields, List<string> extras)
    {
        int eq = trimmed.IndexOf('=');
        if (eq <= 0)
            return;
        string key = trimmed[..eq].Trim();
        fields[key] = trimmed[(eq + 1)..].Trim();
        if (!IsKnownKey(key))
            extras.Add(trimmed);
    }

    private static bool IsKnownKey(string key) =>
        key.Equals("Mapid", StringComparison.OrdinalIgnoreCase)
        || key.Equals("Bound_X", StringComparison.OrdinalIgnoreCase)
        || key.Equals("Bound_Y", StringComparison.OrdinalIgnoreCase)
        || key.Equals("Bound_CX", StringComparison.OrdinalIgnoreCase)
        || key.Equals("Bound_CY", StringComparison.OrdinalIgnoreCase)
        || key.Equals("TitleMusic", StringComparison.OrdinalIgnoreCase)
        || key.Equals("TitleMusicTime", StringComparison.OrdinalIgnoreCase)
        || key.Equals("Amount", StringComparison.OrdinalIgnoreCase)
        || key.Equals("DelayTime", StringComparison.OrdinalIgnoreCase)
        || IsNumberedKey(key, "Music") || IsNumberedKey(key, "MusicTime");

    private static bool IsNumberedKey(string key, string prefix) =>
        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && int.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < 16;

    private static MusicRegion? BuildRegion(string section, Dictionary<string, string> fields, List<string> extras)
    {
        if (string.IsNullOrWhiteSpace(section) || !TryUInt(fields, "Mapid", out uint mapId) || mapId == 0)
            return null;
        int x = IntOr(fields, "Bound_X", 0), y = IntOr(fields, "Bound_Y", 0);
        int cx = IntOr(fields, "Bound_CX", 999), cy = IntOr(fields, "Bound_CY", 999);
        string? title = CleanTrack(fields.GetValueOrDefault("TitleMusic"));
        int titleTime = IntOr(fields, "TitleMusicTime", 0);
        int delay = IntOr(fields, "DelayTime", 5);
        var (tracks, times) = CollectTracks(fields);
        return title is null && tracks.IsEmpty ? null
            : new(section, mapId, x, y, Math.Max(1, cx), Math.Max(1, cy), title, tracks, titleTime, times, delay, [.. extras]);
    }

    private static (ImmutableArray<string> Tracks, ImmutableArray<int> Times) CollectTracks(Dictionary<string, string> fields)
    {
        var tracks = ImmutableArray.CreateBuilder<string>();
        var times = ImmutableArray.CreateBuilder<int>();
        for (int i = 0; i < 16; i++)
        {
            if (CleanTrack(fields.GetValueOrDefault($"Music{i}")) is not { } track
                || tracks.Contains(track, StringComparer.OrdinalIgnoreCase))
                continue;
            tracks.Add(track);
            times.Add(IntOr(fields, $"MusicTime{i}", 60));
        }
        return (tracks.ToImmutable(), times.ToImmutable());
    }

    private static string StripComment(string line)
    {
        int slash = line.IndexOf("//", StringComparison.Ordinal);
        return slash >= 0 ? line[..slash] : line;
    }

    private static string? CleanTrack(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string trimmed = value.Trim().Replace('\\', '/');
        return trimmed.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    private static bool TryUInt(Dictionary<string, string> fields, string key, out uint value)
    {
        value = 0;
        return fields.TryGetValue(key, out string? raw)
            && uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static int IntOr(Dictionary<string, string> fields, string key, int fallback) =>
        fields.TryGetValue(key, out string? raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v : fallback;
}
