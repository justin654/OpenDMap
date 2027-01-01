using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenDMap.Editing;

/// <summary>A directed portal link from an Exit index on <paramref name="SourceMapId"/> to a destination map and cell.</summary>
public sealed record PortalLink(
    uint SourceMapId,
    int ExitNumber,
    uint TargetMapId,
    int TargetX,
    int TargetY,
    string Label = "",
    int? SourceX = null,
    int? SourceY = null);

/// <summary>
/// Parses Conquer server portal links (cq_passway) and map spawns (cq_npc, cq_generator, cq_passway) from MySQL .sql dumps,
/// OpenDMap .json exports, and .csv tables.
/// </summary>
public static class ServerImporter
{
    public static ImmutableArray<PortalLink> ParsePortals(string text, uint defaultMapId = 0)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return ParsePortalsJson(trimmed, defaultMapId);

        if (LooksLikeSql(trimmed))
            return ParsePortalsSql(text);

        return ParsePortalsCsv(text, defaultMapId);
    }

    public static ImmutableArray<ServerSpawn> ParseSpawnsForMap(string text, uint targetMapId)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return ParseSpawnsJson(trimmed, targetMapId);

        if (LooksLikeSql(trimmed))
            return ParseSpawnsSql(text, targetMapId);

        return ParseSpawnsCsv(text, targetMapId);
    }

    private static bool LooksLikeSql(string text) =>
        text.Contains("INSERT ", StringComparison.OrdinalIgnoreCase)
        || text.Contains("REPLACE ", StringComparison.OrdinalIgnoreCase)
        || text.Contains("cq_passway", StringComparison.OrdinalIgnoreCase)
        || text.Contains("cq_npc", StringComparison.OrdinalIgnoreCase)
        || text.Contains("cq_generator", StringComparison.OrdinalIgnoreCase);

    private static ImmutableArray<PortalLink> ParsePortalsSql(string sql)
    {
        var links = new List<PortalLink>();
        foreach (var stmt in ReadInsertStatements(sql))
        {
            if (!stmt.Table.EndsWith("passway", StringComparison.OrdinalIgnoreCase))
                continue;

            int idxMap = FindCol(stmt.Columns, "mapid", "map_id", "source_mapid");
            int idxExit = FindCol(stmt.Columns, "passway_idx", "idx", "portal_idx", "exit_idx", "index");
            int idxTargetMap = FindCol(stmt.Columns, "portal_mapid", "target_mapid", "portal_map", "target_map", "dest_mapid");
            int idxTargetX = FindCol(stmt.Columns, "portal_x", "target_x", "portal_cellx", "dest_x", "x");
            int idxTargetY = FindCol(stmt.Columns, "portal_y", "target_y", "portal_celly", "dest_y", "y");

            foreach (var row in stmt.Rows)
            {
                uint srcMap;
                int exitNum;
                uint dstMap;
                int dstX, dstY;

                if (stmt.Columns.Length > 0 && idxMap >= 0 && idxExit >= 0 && idxTargetMap >= 0 && idxTargetX >= 0 && idxTargetY >= 0)
                {
                    if (!TryUint(row, idxMap, out srcMap) || !TryInt(row, idxExit, out exitNum)
                        || !TryUint(row, idxTargetMap, out dstMap) || !TryInt(row, idxTargetX, out dstX)
                        || !TryInt(row, idxTargetY, out dstY))
                        continue;
                }
                else if (row.Length >= 6)
                {
                    // Standard 6-column cq_passway: (id, mapid, passway_idx, portal_mapid, portal_x, portal_y)
                    if (!TryUint(row, 1, out srcMap) || !TryInt(row, 2, out exitNum)
                        || !TryUint(row, 3, out dstMap) || !TryInt(row, 4, out dstX) || !TryInt(row, 5, out dstY))
                        continue;
                }
                else if (row.Length == 5)
                {
                    // 5-column cq_passway without id: (mapid, passway_idx, portal_mapid, portal_x, portal_y)
                    if (!TryUint(row, 0, out srcMap) || !TryInt(row, 1, out exitNum)
                        || !TryUint(row, 2, out dstMap) || !TryInt(row, 3, out dstX) || !TryInt(row, 4, out dstY))
                        continue;
                }
                else
                {
                    continue;
                }

                if (srcMap > 0 && dstMap > 0)
                    links.Add(new(srcMap, exitNum, dstMap, Math.Max(0, dstX), Math.Max(0, dstY), $"Exit {exitNum}"));
            }
        }
        return DeduplicateLinks(links);
    }

    private static ImmutableArray<ServerSpawn> ParseSpawnsSql(string sql, uint targetMapId)
    {
        var spawns = new List<ServerSpawn>();
        foreach (var stmt in ReadInsertStatements(sql))
        {
            if (stmt.Table.EndsWith("passway", StringComparison.OrdinalIgnoreCase))
            {
                int idxMap = FindCol(stmt.Columns, "mapid", "map_id");
                int idxExit = FindCol(stmt.Columns, "passway_idx", "idx", "portal_idx");
                int idxTargetMap = FindCol(stmt.Columns, "portal_mapid", "target_mapid", "portal_map");
                int idxTargetX = FindCol(stmt.Columns, "portal_x", "target_x");
                int idxTargetY = FindCol(stmt.Columns, "portal_y", "target_y");

                foreach (var row in stmt.Rows)
                {
                    int off = stmt.Columns.Length == 0 && row.Length >= 6 ? 1 : 0;
                    uint srcMap = idxMap >= 0 ? UintOr(row, idxMap) : UintOr(row, off);
                    if (srcMap != targetMapId)
                        continue;
                    int exitNum = idxExit >= 0 ? IntOr(row, idxExit) : IntOr(row, off + 1);
                    uint dstMap = idxTargetMap >= 0 ? UintOr(row, idxTargetMap) : UintOr(row, off + 2);
                    int dstX = idxTargetX >= 0 ? IntOr(row, idxTargetX) : IntOr(row, off + 3);
                    int dstY = idxTargetY >= 0 ? IntOr(row, idxTargetY) : IntOr(row, off + 4);
                    spawns.Add(new ServerSpawn
                    {
                        Kind = ServerSpawnKind.Passway,
                        Name = $"Exit {exitNum}",
                        TypeOrLook = exitNum,
                        TargetMapId = dstMap,
                        TargetX = dstX,
                        TargetY = dstY,
                    }.Sanitize());
                }
            }
            else if (stmt.Table.EndsWith("npc", StringComparison.OrdinalIgnoreCase)
                && !stmt.Table.EndsWith("npctype", StringComparison.OrdinalIgnoreCase))
            {
                int idxId = FindCol(stmt.Columns, "id");
                int idxName = FindCol(stmt.Columns, "name");
                int idxType = FindCol(stmt.Columns, "type");
                int idxLook = FindCol(stmt.Columns, "lookface", "look");
                int idxMap = FindCol(stmt.Columns, "mapid", "map_id");
                int idxX = FindCol(stmt.Columns, "cellx", "x");
                int idxY = FindCol(stmt.Columns, "celly", "y");

                foreach (var row in stmt.Rows)
                {
                    if (idxMap < 0 || UintOr(row, idxMap) != targetMapId)
                        continue;
                    int rawLook = idxLook >= 0 ? IntOr(row, idxLook, 1000) : 1000;
                    int mesh = rawLook >= 10 ? rawLook / 10 : rawLook;
                    int dir = rawLook >= 10 ? rawLook % 10 : 2;
                    spawns.Add(new ServerSpawn
                    {
                        Kind = ServerSpawnKind.Npc,
                        EntityId = idxId >= 0 ? IntOr(row, idxId) : 0,
                        Name = idxName >= 0 && idxName < row.Length ? row[idxName] : "NPC",
                        SubTypeOrCount = idxType >= 0 ? IntOr(row, idxType, 2) : 2,
                        TypeOrLook = mesh,
                        DirectionOrRest = Math.Clamp(dir, 0, 7),
                        X = idxX >= 0 ? IntOr(row, idxX) : 0,
                        Y = idxY >= 0 ? IntOr(row, idxY) : 0,
                    }.Sanitize());
                }
            }
            else if (stmt.Table.EndsWith("generator", StringComparison.OrdinalIgnoreCase))
            {
                int idxId = FindCol(stmt.Columns, "id");
                int idxMap = FindCol(stmt.Columns, "mapid", "map_id");
                int idxX = FindCol(stmt.Columns, "bound_x", "x");
                int idxY = FindCol(stmt.Columns, "bound_y", "y");
                int idxCx = FindCol(stmt.Columns, "bound_cx", "cx", "width");
                int idxCy = FindCol(stmt.Columns, "bound_cy", "cy", "height");
                int idxMax = FindCol(stmt.Columns, "max_per_gen", "maxnpc", "max_count");
                int idxRest = FindCol(stmt.Columns, "rest_secs", "rest");
                int idxMonster = FindCol(stmt.Columns, "npctype", "monster_id", "monstertype");

                foreach (var row in stmt.Rows)
                {
                    if (idxMap < 0 || UintOr(row, idxMap) != targetMapId)
                        continue;
                    int monId = idxMonster >= 0 ? IntOr(row, idxMonster, 1) : 1;
                    spawns.Add(new ServerSpawn
                    {
                        Kind = ServerSpawnKind.Generator,
                        EntityId = idxId >= 0 ? IntOr(row, idxId) : 0,
                        Name = $"Monster {monId}",
                        X = idxX >= 0 ? IntOr(row, idxX) : 0,
                        Y = idxY >= 0 ? IntOr(row, idxY) : 0,
                        Width = idxCx >= 0 ? Math.Max(1, IntOr(row, idxCx, 8)) : 8,
                        Height = idxCy >= 0 ? Math.Max(1, IntOr(row, idxCy, 8)) : 8,
                        SubTypeOrCount = idxMax >= 0 ? Math.Max(1, IntOr(row, idxMax, 10)) : 10,
                        DirectionOrRest = idxRest >= 0 ? Math.Max(1, IntOr(row, idxRest, 30)) : 30,
                        TypeOrLook = monId,
                    }.Sanitize());
                }
            }
        }
        return [.. spawns];
    }

    private static ImmutableArray<PortalLink> ParsePortalsJson(string json, uint defaultMapId)
    {
        var links = new List<PortalLink>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                uint mapId = doc.RootElement.TryGetProperty("mapId", out var mProp) && mProp.TryGetUInt32(out uint m) ? m : defaultMapId;
                if (doc.RootElement.TryGetProperty("spawns", out var sProp) && sProp.ValueKind == JsonValueKind.Array)
                    ReadJsonSpawnArray(sProp, mapId, links);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                ReadJsonSpawnArray(doc.RootElement, defaultMapId, links);
            }
        }
        catch (JsonException)
        {
        }
        return DeduplicateLinks(links);

        static void ReadJsonSpawnArray(JsonElement arr, uint fallbackMapId, List<PortalLink> into)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object)
                    continue;
                // Either OpenDMap ServerSpawn format or direct { sourceMapId/mapId, exitNumber/passway_idx, targetMapId/portal_mapid, ... }
                if (TryGetStr(el, "kind") is { } kindStr && !kindStr.Equals("Passway", StringComparison.OrdinalIgnoreCase))
                    continue;
                uint src = TryGetUint(el, "sourceMapId") ?? TryGetUint(el, "mapId") ?? TryGetUint(el, "mapid") ?? fallbackMapId;
                int exitNum = TryGetInt(el, "exitNumber") ?? TryGetInt(el, "typeOrLook") ?? TryGetInt(el, "passway_idx") ?? 0;
                uint dst = TryGetUint(el, "targetMapId") ?? TryGetUint(el, "portal_mapid") ?? TryGetUint(el, "target_mapid") ?? 0;
                int tx = TryGetInt(el, "targetX") ?? TryGetInt(el, "portal_x") ?? TryGetInt(el, "target_x") ?? 0;
                int ty = TryGetInt(el, "targetY") ?? TryGetInt(el, "portal_y") ?? TryGetInt(el, "target_y") ?? 0;
                string name = TryGetStr(el, "name") ?? $"Exit {exitNum}";
                if (src > 0 && dst > 0 && exitNum >= 0)
                    into.Add(new(src, exitNum, dst, Math.Max(0, tx), Math.Max(0, ty), name));
            }
        }
    }

    private static ImmutableArray<ServerSpawn> ParseSpawnsJson(string json, uint targetMapId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement arr = doc.RootElement;
            if (arr.ValueKind == JsonValueKind.Object)
            {
                if (TryGetUint(arr, "mapId") is { } fileMap && fileMap != 0 && fileMap != targetMapId)
                    return [];
                if (!arr.TryGetProperty("spawns", out arr))
                    return [];
            }
            if (arr.ValueKind != JsonValueKind.Array)
                return [];
            var raw = JsonSerializer.Deserialize<ServerSpawn?[]>(arr.GetRawText(), ServerExporter.JsonOpts) ?? [];
            return [.. raw.OfType<ServerSpawn>().Select(s => s.Sanitize())];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static ImmutableArray<PortalLink> ParsePortalsCsv(string csv, uint defaultMapId)
    {
        var links = new List<PortalLink>();
        string[] lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return [];

        string[] first = SplitCsvLine(lines[0]);
        bool hasHeader = first.Any(c => c.Any(char.IsLetter));
        string[] cols = hasHeader ? [.. first.Select(CleanIdent)] : [];
        int idxKind = FindCol(cols, "kind");
        int idxMap = FindCol(cols, "mapid", "map_id", "sourcemapid");
        int idxExit = FindCol(cols, "typeorlook", "passway_idx", "exitnumber", "idx");
        int idxName = FindCol(cols, "name");
        int idxDst = FindCol(cols, "targetmapid", "portal_mapid", "target_mapid");
        int idxTx = FindCol(cols, "targetx", "portal_x", "target_x");
        int idxTy = FindCol(cols, "targety", "portal_y", "target_y");

        for (int i = hasHeader ? 1 : 0; i < lines.Length; i++)
        {
            string[] row = SplitCsvLine(lines[i]);
            if (row.Length < 4)
                continue;
            if (idxKind >= 0 && idxKind < row.Length && !row[idxKind].Equals("Passway", StringComparison.OrdinalIgnoreCase))
                continue;

            uint src;
            int exitNum, tx, ty;
            uint dst;
            string label = "";

            if (hasHeader && idxExit >= 0 && idxDst >= 0 && idxTx >= 0 && idxTy >= 0)
            {
                src = idxMap >= 0 && TryUint(row, idxMap, out uint m) ? m : defaultMapId;
                if (!TryInt(row, idxExit, out exitNum) || !TryUint(row, idxDst, out dst)
                    || !TryInt(row, idxTx, out tx) || !TryInt(row, idxTy, out ty))
                    continue;
                if (idxName >= 0 && idxName < row.Length)
                    label = row[idxName];
            }
            else if (row.Length >= 6 && TryUint(row, 1, out src) && TryInt(row, 2, out exitNum)
                && TryUint(row, 3, out dst) && TryInt(row, 4, out tx) && TryInt(row, 5, out ty))
            {
                // 6-col raw CSV (id, mapid, passway_idx, portal_mapid, portal_x, portal_y)
            }
            else if (row.Length >= 5 && TryUint(row, 0, out src) && TryInt(row, 1, out exitNum)
                && TryUint(row, 2, out dst) && TryInt(row, 3, out tx) && TryInt(row, 4, out ty))
            {
                // 5-col raw CSV (mapid, passway_idx, portal_mapid, portal_x, portal_y)
            }
            else
            {
                continue;
            }

            if (src > 0 && dst > 0)
                links.Add(new(src, exitNum, dst, Math.Max(0, tx), Math.Max(0, ty), string.IsNullOrWhiteSpace(label) ? $"Exit {exitNum}" : label));
        }

        return DeduplicateLinks(links);
    }

    private static ImmutableArray<ServerSpawn> ParseSpawnsCsv(string csv, uint targetMapId)
    {
        var spawns = new List<ServerSpawn>();
        string[] lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
            return [];

        string[] header = [.. SplitCsvLine(lines[0]).Select(CleanIdent)];
        int idxMap = FindCol(header, "mapid");
        int idxKind = FindCol(header, "kind");
        if (idxKind < 0)
        {
            // Treat as passway CSV
            foreach (var link in ParsePortalsCsv(csv, targetMapId).Where(l => l.SourceMapId == targetMapId))
                spawns.Add(new ServerSpawn
                {
                    Kind = ServerSpawnKind.Passway,
                    Name = link.Label,
                    TypeOrLook = link.ExitNumber,
                    TargetMapId = link.TargetMapId,
                    TargetX = link.TargetX,
                    TargetY = link.TargetY,
                }.Sanitize());
            return [.. spawns];
        }

        for (int i = 1; i < lines.Length; i++)
        {
            string[] r = SplitCsvLine(lines[i]);
            if (r.Length < 10)
                continue;
            if (idxMap >= 0 && TryUint(r, idxMap, out uint rowMap) && rowMap != 0 && rowMap != targetMapId)
                continue;
            if (!Enum.TryParse<ServerSpawnKind>(r[idxKind], ignoreCase: true, out var kind))
                continue;

            spawns.Add(new ServerSpawn
            {
                Kind = kind,
                EntityId = IntOr(r, FindCol(header, "entityid")),
                Name = FindCol(header, "name") is >= 0 and int nIdx && nIdx < r.Length ? r[nIdx] : kind.ToString(),
                X = IntOr(r, FindCol(header, "x")),
                Y = IntOr(r, FindCol(header, "y")),
                Width = Math.Max(1, IntOr(r, FindCol(header, "width"), 1)),
                Height = Math.Max(1, IntOr(r, FindCol(header, "height"), 1)),
                TypeOrLook = IntOr(r, FindCol(header, "typeorlook")),
                SubTypeOrCount = IntOr(r, FindCol(header, "countorsubtype")),
                DirectionOrRest = IntOr(r, FindCol(header, "directionorrest")),
                TargetMapId = UintOr(r, FindCol(header, "targetmapid"), 1002),
                TargetX = IntOr(r, FindCol(header, "targetx")),
                TargetY = IntOr(r, FindCol(header, "targety")),
            }.Sanitize());
        }
        return [.. spawns];
    }

    private static ImmutableArray<PortalLink> DeduplicateLinks(List<PortalLink> links)
    {
        var byKey = new Dictionary<(uint Source, int Exit), PortalLink>();
        foreach (var l in links)
            byKey[(l.SourceMapId, l.ExitNumber)] = l;
        return [.. byKey.Values.OrderBy(l => l.SourceMapId).ThenBy(l => l.ExitNumber)];
    }

    private sealed record SqlInsert(string Table, string[] Columns, List<string[]> Rows);

    private static List<SqlInsert> ReadInsertStatements(string sql)
    {
        var results = new List<SqlInsert>();
        string clean = StripSqlComments(sql);
        int pos = 0;
        while (pos < clean.Length)
        {
            int ins = IndexOfKeyword(clean, "INTO", pos);
            if (ins < 0)
                break;
            pos = ins + 4;
            SkipWs(clean, ref pos);

            string table = ReadSqlIdent(clean, ref pos);
            if (table.Length == 0)
                continue;
            // Handle schema.table
            SkipWs(clean, ref pos);
            if (pos < clean.Length && clean[pos] == '.')
            {
                pos++;
                table = ReadSqlIdent(clean, ref pos);
            }
            SkipWs(clean, ref pos);

            string[] cols = [];
            if (pos < clean.Length && clean[pos] == '(')
            {
                // Make sure this isn't VALUES (...) without keyword
                string group = ReadParenGroup(clean, ref pos);
                cols = [.. SplitSqlTuple(group).Select(CleanIdent)];
                SkipWs(clean, ref pos);
            }

            int valKw = IndexOfKeyword(clean, "VALUES", pos);
            if (valKw < 0)
                break;
            // Ensure no semicolon stands between table and VALUES
            if (clean.AsSpan(pos, valKw - pos).IndexOf(';') >= 0)
                continue;

            pos = valKw + 6;
            var rows = new List<string[]>();
            while (pos < clean.Length)
            {
                SkipWs(clean, ref pos);
                if (pos >= clean.Length || clean[pos] == ';')
                {
                    pos++;
                    break;
                }
                if (clean[pos] == ',')
                {
                    pos++;
                    continue;
                }
                if (clean[pos] != '(')
                {
                    // E.g. ON DUPLICATE KEY UPDATE ... ;
                    int semi = clean.IndexOf(';', pos);
                    pos = semi < 0 ? clean.Length : semi + 1;
                    break;
                }
                string tuple = ReadParenGroup(clean, ref pos);
                rows.Add(SplitSqlTuple(tuple));
            }

            if (rows.Count > 0)
                results.Add(new(CleanIdent(table), cols, rows));
        }
        return results;
    }

    private static string StripSqlComments(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            if (c is '\'' or '"' or '`')
            {
                char quote = c;
                sb.Append(c);
                i++;
                while (i < sql.Length)
                {
                    sb.Append(sql[i]);
                    if (sql[i] == '\\' && i + 1 < sql.Length)
                    {
                        i++;
                        sb.Append(sql[i]);
                    }
                    else if (sql[i] == quote)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == quote)
                        {
                            i++;
                            sb.Append(sql[i]);
                        }
                        else
                        {
                            i++;
                            break;
                        }
                    }
                    i++;
                }
                continue;
            }
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;
                continue;
            }
            if (c == '#')
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i += 2;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static int IndexOfKeyword(string text, string kw, int start)
    {
        int at = start;
        while (at < text.Length)
        {
            int idx = text.IndexOf(kw, at, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return -1;
            bool leftOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]) && text[idx - 1] != '_';
            int end = idx + kw.Length;
            bool rightOk = end >= text.Length || !char.IsLetterOrDigit(text[end]) && text[end] != '_';
            if (leftOk && rightOk && !IsInsideQuotes(text, start, idx))
                return idx;
            at = idx + 1;
        }
        return -1;
    }

    private static bool IsInsideQuotes(string text, int from, int to)
    {
        char quote = '\0';
        for (int i = from; i < to; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
            }
            else if (c is '\'' or '"' or '`')
            {
                quote = c;
            }
        }
        return quote != '\0';
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos]))
            pos++;
    }

    private static string ReadSqlIdent(string s, ref int pos)
    {
        if (pos >= s.Length)
            return "";
        if (s[pos] is '`' or '"' or '[')
        {
            char end = s[pos] == '[' ? ']' : s[pos];
            pos++;
            int start = pos;
            while (pos < s.Length && s[pos] != end)
                pos++;
            string id = s[start..pos];
            if (pos < s.Length)
                pos++;
            return id;
        }
        int st = pos;
        while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_'))
            pos++;
        return s[st..pos];
    }

    private static string ReadParenGroup(string s, ref int pos)
    {
        if (pos >= s.Length || s[pos] != '(')
            return "";
        pos++;
        int start = pos;
        int depth = 1;
        char quote = '\0';
        while (pos < s.Length && depth > 0)
        {
            char c = s[pos];
            if (quote != '\0')
            {
                if (c == '\\') pos++;
                else if (c == quote)
                {
                    if (pos + 1 < s.Length && s[pos + 1] == quote) pos++;
                    else quote = '\0';
                }
            }
            else if (c is '\'' or '"' or '`')
                quote = c;
            else if (c == '(')
                depth++;
            else if (c == ')')
                depth--;
            pos++;
        }
        return depth == 0 ? s[start..(pos - 1)] : s[start..pos];
    }

    private static string[] SplitSqlTuple(string tuple)
    {
        var parts = new List<string>();
        var cur = new StringBuilder();
        char quote = '\0';
        for (int i = 0; i < tuple.Length; i++)
        {
            char c = tuple[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < tuple.Length)
                {
                    cur.Append(tuple[++i]);
                }
                else if (c == quote)
                {
                    if (i + 1 < tuple.Length && tuple[i + 1] == quote)
                        cur.Append(tuple[++i]);
                    else
                        quote = '\0';
                }
                else
                {
                    cur.Append(c);
                }
            }
            else if (c is '\'' or '"' or '`')
            {
                quote = c;
            }
            else if (c == ',')
            {
                parts.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
            {
                cur.Append(c);
            }
        }
        if (cur.Length > 0 || parts.Count > 0)
            parts.Add(cur.ToString().Trim());
        return [.. parts];
    }

    private static string[] SplitCsvLine(string line)
    {
        var parts = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                        cur.Append(line[++i]);
                    else
                        inQuotes = false;
                }
                else
                    cur.Append(c);
            }
            else if (c == '"')
                inQuotes = true;
            else if (c == ',')
            {
                parts.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
                cur.Append(c);
        }
        parts.Add(cur.ToString().Trim());
        return [.. parts];
    }

    private static string CleanIdent(string s) =>
        s.Trim().Trim('`', '"', '\'', '[', ']').ToLowerInvariant();

    private static int FindCol(string[] cols, params string[] candidates)
    {
        foreach (string cand in candidates)
            for (int i = 0; i < cols.Length; i++)
                if (cols[i].Equals(cand, StringComparison.OrdinalIgnoreCase))
                    return i;
        return -1;
    }

    private static bool TryInt(string[] row, int idx, out int val)
    {
        val = 0;
        if (idx < 0 || idx >= row.Length)
            return false;
        string s = row[idx].Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val);
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
    }

    private static bool TryUint(string[] row, int idx, out uint val)
    {
        val = 0;
        if (idx < 0 || idx >= row.Length)
            return false;
        string s = row[idx].Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val);
        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
    }

    private static int IntOr(string[] row, int idx, int fallback = 0) => TryInt(row, idx, out int v) ? v : fallback;
    private static uint UintOr(string[] row, int idx, uint fallback = 0) => TryUint(row, idx, out uint v) ? v : fallback;

    private static string? TryGetStr(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                return p.Value.GetString();
        return null;
    }

    private static int? TryGetInt(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int v))
                    return v;
                if (p.Value.ValueKind == JsonValueKind.String && int.TryParse(p.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv))
                    return sv;
            }
        return null;
    }

    private static uint? TryGetUint(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetUInt32(out uint v))
                    return v;
                if (p.Value.ValueKind == JsonValueKind.String && uint.TryParse(p.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint sv))
                    return sv;
            }
        return null;
    }
}
