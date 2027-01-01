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
    public sealed record Data(
        ImmutableDictionary<uint, string> DisplayNames,
        ImmutableArray<PortalLink> Portals)
    {
        public static readonly Data Empty = new(ImmutableDictionary<uint, string>.Empty, []);
    }

    public static Data Read(GameFiles files)
    {
        var names = ReadDisplayNames(files);
        var portals = ReadMapRelations(files);
        return new(names, portals);
    }

    private static ImmutableDictionary<uint, string> ReadDisplayNames(GameFiles files)
    {
        byte[]? raw = TryRead(files, "ini/GameMapEx.ini");
        if (raw is null || raw.Length == 0)
            return ImmutableDictionary<uint, string>.Empty;

        var builder = ImmutableDictionary.CreateBuilder<uint, string>();
        string text = GameText.Encoding.GetString(raw);
        uint currentMap = 0;

        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('/'))
                continue;
            if (line is ['[', .. var sec, ']'])
            {
                string cleanSec = sec.Trim();
                if (cleanSec.StartsWith("Map", StringComparison.OrdinalIgnoreCase))
                    cleanSec = cleanSec[3..].Trim();
                currentMap = uint.TryParse(cleanSec, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) ? id : 0;
                continue;
            }
            if (currentMap == 0)
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            string key = line[..eq].Trim();
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                string val = line[(eq + 1)..].Trim();
                if (val.Length > 0 && !builder.ContainsKey(currentMap))
                    builder[currentMap] = val;
            }
        }
        return builder.ToImmutable();
    }

    private sealed record RelationRow(uint MapId, int Index, uint LinkMapId, int LinkIndex, int CellX, int CellY);

    private static ImmutableArray<PortalLink> ReadMapRelations(GameFiles files)
    {
        byte[]? raw = TryRead(files, "ini/MapRelationInfo.ini");
        if (raw is null || raw.Length == 0)
            return [];

        string text = GameText.Encoding.GetString(raw);
        var rows = new List<RelationRow>();
        bool inSection = false;
        uint mapId = 0, linkMapId = 0;
        int index = -1, linkIndex = -1, cellX = 0, cellY = 0;

        void Flush()
        {
            if (inSection && mapId > 0 && linkMapId > 0 && index >= 0)
                rows.Add(new(mapId, index, linkMapId, linkIndex, cellX, cellY));
            mapId = linkMapId = 0;
            index = linkIndex = -1;
            cellX = cellY = 0;
        }

        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('/'))
                continue;
            if (line is ['[', .., ']'])
            {
                Flush();
                inSection = true;
                continue;
            }
            if (!inSection)
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            string k = line[..eq].Trim();
            string v = line[(eq + 1)..].Trim();
            if (k.Equals("MapID", StringComparison.OrdinalIgnoreCase))
                _ = uint.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out mapId);
            else if (k.Equals("Index", StringComparison.OrdinalIgnoreCase))
                _ = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
            else if (k.Equals("LinkMapID", StringComparison.OrdinalIgnoreCase))
                _ = uint.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out linkMapId);
            else if (k.Equals("LinkIndex", StringComparison.OrdinalIgnoreCase))
                _ = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out linkIndex);
            else if (k.Equals("CellX", StringComparison.OrdinalIgnoreCase))
                _ = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cellX);
            else if (k.Equals("CellY", StringComparison.OrdinalIgnoreCase))
                _ = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cellY);
        }
        Flush();

        if (rows.Count == 0)
            return [];

        // Partner lookup: (LinkMapId, LinkIndex) gives the arrival (CellX, CellY) on the destination map
        var byMapAndIdx = new Dictionary<(uint Map, int Idx), RelationRow>();
        foreach (var r in rows)
            byMapAndIdx.TryAdd((r.MapId, r.Index), r);

        var links = new Dictionary<(uint Src, int Exit), PortalLink>();
        foreach (var r in rows)
        {
            int dstX = 0, dstY = 0;
            if (r.LinkIndex >= 0 && byMapAndIdx.TryGetValue((r.LinkMapId, r.LinkIndex), out var partner))
            {
                dstX = partner.CellX;
                dstY = partner.CellY;
            }
            else if (rows.FirstOrDefault(o => o.MapId == r.LinkMapId && o.LinkMapId == r.MapId) is { } reverse)
            {
                dstX = reverse.CellX;
                dstY = reverse.CellY;
            }

            string label = r.Index >= 1000 ? $"Teleporter {r.Index}" : $"Exit {r.Index}";
            links[(r.MapId, r.Index)] = new(
                r.MapId,
                r.Index,
                r.LinkMapId,
                Math.Max(0, dstX),
                Math.Max(0, dstY),
                label,
                SourceX: r.CellX > 0 ? r.CellX : null,
                SourceY: r.CellY > 0 ? r.CellY : null);
        }

        return [.. links.Values.OrderBy(l => l.SourceMapId).ThenBy(l => l.ExitNumber)];
    }

    private static byte[]? TryRead(GameFiles files, string path)
    {
        try
        {
            return files.Read(path);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }
}
