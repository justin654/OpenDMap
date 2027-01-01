using System.Collections.Immutable;
using System.Globalization;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Reads built-in Conquer client map titles (ini/GameMapEx.ini) and portal connections (ini/MapRelationInfo.ini)
/// so the Portal Graph and canvas Exit labels work out of the box even before importing a server cq_passway.sql file.
/// </summary>
public static class ClientPortals
{
    public sealed record Data(ImmutableDictionary<uint, string> DisplayNames, ImmutableArray<PortalLink> Portals)
    {
        public static readonly Data Empty = new(ImmutableDictionary<uint, string>.Empty, []);
    }

    public static Data Read(GameFiles files) =>
        new(DisplayNames(Sections(files, "ini/GameMapEx.ini")), Relations(Sections(files, "ini/MapRelationInfo.ini")));

    /// <summary>One [section] of an ini file; the first value of a key wins.</summary>
    private sealed record Section(string Name, Dictionary<string, string> Keys)
    {
        public uint Id(string key) => ParseId(Keys.GetValueOrDefault(key));
        public int Int(string key, int missing) =>
            Keys.TryGetValue(key, out string? s) ? int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0 : missing;
    }

    private sealed record Relation(uint MapId, int Index, uint LinkMapId, int LinkIndex, int CellX, int CellY);

    private static List<Section> Sections(GameFiles files, string path)
    {
        var sections = new List<Section>();
        foreach (string raw in ReadText(files, path).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line is ['[', .. var name, ']'])
                sections.Add(new(name.Trim(), new(StringComparer.OrdinalIgnoreCase)));
            else if (sections.Count > 0 && line.IndexOf('=') is > 0 and var eq && line[0] is not (';' or '/'))
                sections[^1].Keys.TryAdd(line[..eq].Trim(), line[(eq + 1)..].Trim());
        }
        return sections;
    }

    /// <summary>[1002] or [Map1002] sections with a Name; the first one per map wins.</summary>
    private static ImmutableDictionary<uint, string> DisplayNames(List<Section> sections) =>
        sections
            .Select(s => (Id: ParseId(s.Name.StartsWith("Map", StringComparison.OrdinalIgnoreCase) ? s.Name[3..].Trim() : s.Name),
                Name: s.Keys.GetValueOrDefault("Name") ?? ""))
            .Where(s => s.Id > 0 && s.Name.Length > 0)
            .GroupBy(s => s.Id)
            .ToImmutableDictionary(g => g.Key, g => g.First().Name);

    /// <summary>Each relation row is an exit; its partner row (LinkMapID, LinkIndex) or any reverse row gives the arrival cell.</summary>
    private static ImmutableArray<PortalLink> Relations(List<Section> sections)
    {
        Relation[] rows =
        [
            .. sections
                .Select(s => new Relation(s.Id("MapID"), s.Int("Index", -1), s.Id("LinkMapID"), s.Int("LinkIndex", -1), s.Int("CellX", 0), s.Int("CellY", 0)))
                .Where(r => r.MapId > 0 && r.LinkMapId > 0 && r.Index >= 0),
        ];
        var byIndex = rows.GroupBy(r => (r.MapId, r.Index)).ToDictionary(g => g.Key, g => g.First());
        return
        [
            .. rows
                .Select(r =>
                {
                    var arrival = byIndex.GetValueOrDefault((r.LinkMapId, r.LinkIndex)) ?? rows.FirstOrDefault(o => o.MapId == r.LinkMapId && o.LinkMapId == r.MapId);
                    return new PortalLink(r.MapId, r.Index, r.LinkMapId, Math.Max(0, arrival?.CellX ?? 0), Math.Max(0, arrival?.CellY ?? 0),
                        r.Index >= 1000 ? $"Teleporter {r.Index}" : $"Exit {r.Index}",
                        r.CellX > 0 ? r.CellX : null,
                        r.CellY > 0 ? r.CellY : null);
                })
                .GroupBy(l => (l.SourceMapId, l.ExitNumber))
                .Select(g => g.Last())
                .OrderBy(l => l.SourceMapId)
                .ThenBy(l => l.ExitNumber),
        ];
    }

    private static uint ParseId(string? s) => uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v) ? v : 0;

    private static string ReadText(GameFiles files, string path)
    {
        try
        {
            return files.Read(path) is { } raw ? GameText.Encoding.GetString(raw) : "";
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return "";
        }
    }
}
