using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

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
/// OpenDMap .json exports, and .csv tables. Every format is first read into <see cref="Table"/>s of text cells.
/// </summary>
public static partial class ServerImporter
{
    public static ImmutableArray<PortalLink> ParsePortals(string text, uint defaultMapId = 0)
    {
        var (tables, mapId) = Read(text, defaultMapId);
        return
        [
            .. tables
                .Where(t => t.Name.Length == 0 || t.Name.EndsWith("passway", StringComparison.Ordinal))
                .SelectMany(t => Links(t, mapId))
                .GroupBy(l => (l.SourceMapId, l.ExitNumber))
                .Select(g => g.Last())
                .OrderBy(l => l.SourceMapId)
                .ThenBy(l => l.ExitNumber),
        ];
    }

    public static ImmutableArray<ServerSpawn> ParseSpawnsForMap(string text, uint targetMapId) =>
        text.TrimStart() is ['{' or '[', ..] json
            ? SpawnsJson(json, targetMapId)
            : [.. Read(text, targetMapId).Tables.SelectMany(t => Spawns(t, targetMapId))];

    /// <summary>Rows of cells with lower-case column names (none for headerless CSV). Name is the SQL table, empty for CSV and JSON.</summary>
    private sealed record Table(string Name, string[] Columns, IReadOnlyList<string[]> Rows)
    {
        public int Col(params string[] names) => names.Select(n => Array.IndexOf(Columns, n)).FirstOrDefault(i => i >= 0, -1);
        public IEnumerable<string[]> RowsOn(uint mapId) => Col("mapid", "map_id") is var m and >= 0 ? Rows.Where(r => Num(r, m, 0u) == mapId) : [];
    }

    private static (IEnumerable<Table> Tables, uint MapId) Read(string text, uint mapId) => text.TrimStart() switch
    {
        { Length: 0 } => ([], mapId),
        ['{' or '[', ..] json => JsonTable(json, mapId),
        var t when LooksLikeSql(t) => (SqlTables(t), mapId),
        var t => ([CsvTable(t)], mapId),
    };

    private static readonly string[] SqlHints = ["INSERT ", "REPLACE ", "cq_passway", "cq_npc", "cq_generator"];

    private static bool LooksLikeSql(string text) => SqlHints.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] MapCols = ["sourcemapid", "source_mapid", "mapid", "map_id"];
    private static readonly string[] ExitCols = ["exitnumber", "passway_idx", "typeorlook", "portal_idx", "exit_idx", "idx", "index"];
    private static readonly string[] TargetCols = ["targetmapid", "portal_mapid", "target_mapid", "portal_map", "target_map", "dest_mapid"];
    private static readonly string[] TargetXCols = ["targetx", "portal_x", "target_x", "portal_cellx", "dest_x", "x"];
    private static readonly string[] TargetYCols = ["targety", "portal_y", "target_y", "portal_celly", "dest_y", "y"];

    /// <summary>
    /// Portal rows by column name, else positional: (id, mapid, passway_idx, portal_mapid, portal_x, portal_y) or the same without id.
    /// A non-empty kind other than Passway (OpenDMap exports) is skipped.
    /// </summary>
    private static IEnumerable<PortalLink> Links(Table t, uint defaultMapId)
    {
        int[] named = [t.Col(MapCols), t.Col(ExitCols), t.Col(TargetCols), t.Col(TargetXCols), t.Col(TargetYCols)];
        int kind = t.Col("kind"), name = t.Col("name");
        bool byName = named.Skip(1).All(i => i >= 0);
        return t.Rows
            .Where(r => r.ElementAtOrDefault(kind) is not { Length: > 0 } k || k.Equals("Passway", StringComparison.OrdinalIgnoreCase))
            .Select(r => byName
                ? Link(r, named, defaultMapId, r.ElementAtOrDefault(name))
                : Link(r, [1, 2, 3, 4, 5], 0, null) ?? Link(r, [0, 1, 2, 3, 4], 0, null))
            .OfType<PortalLink>();
    }

    private static PortalLink? Link(string[] row, int[] at, uint defaultMapId, string? label)
    {
        uint src = Num(row, at[0], defaultMapId);
        bool ok = TryNum(row, at[1], out int exit) & TryNum(row, at[2], out uint dst) & TryNum(row, at[3], out int x) & TryNum(row, at[4], out int y);
        return ok && src > 0 && dst > 0
            ? new(src, exit, dst, Math.Max(0, x), Math.Max(0, y), string.IsNullOrWhiteSpace(label) ? $"Exit {exit}" : label)
            : null;
    }

    private static IEnumerable<ServerSpawn> Spawns(Table t, uint mapId) => t.Name switch
    {
        "" when t.Col("kind") >= 0 => Exported(t, mapId),
        var n when n.Length == 0 || n.EndsWith("passway", StringComparison.Ordinal) => Links(t, mapId).Where(l => l.SourceMapId == mapId).Select(l => new ServerSpawn
        {
            Kind = ServerSpawnKind.Passway,
            Name = l.Label,
            TypeOrLook = l.ExitNumber,
            TargetMapId = l.TargetMapId,
            TargetX = l.TargetX,
            TargetY = l.TargetY,
        }.Sanitize()),
        var n when n.EndsWith("npc", StringComparison.Ordinal) => Npcs(t, mapId),
        var n when n.EndsWith("generator", StringComparison.Ordinal) => Generators(t, mapId),
        _ => [],
    };

    /// <summary>cq_npc: lookface is mesh * 10 + facing.</summary>
    private static IEnumerable<ServerSpawn> Npcs(Table t, uint mapId)
    {
        int id = t.Col("id"), name = t.Col("name"), type = t.Col("type"), look = t.Col("lookface", "look"), x = t.Col("cellx", "x"), y = t.Col("celly", "y");
        return t.RowsOn(mapId).Select(r =>
        {
            int raw = Num(r, look, 1000);
            return new ServerSpawn
            {
                Kind = ServerSpawnKind.Npc,
                EntityId = Num(r, id, 0),
                Name = r.ElementAtOrDefault(name) ?? "NPC",
                SubTypeOrCount = Num(r, type, 2),
                TypeOrLook = raw >= 10 ? raw / 10 : raw,
                DirectionOrRest = raw >= 10 ? Math.Clamp(raw % 10, 0, 7) : 2,
                X = Num(r, x, 0),
                Y = Num(r, y, 0),
            }.Sanitize();
        });
    }

    private static IEnumerable<ServerSpawn> Generators(Table t, uint mapId)
    {
        int id = t.Col("id"), x = t.Col("bound_x", "x"), y = t.Col("bound_y", "y"), cx = t.Col("bound_cx", "cx", "width"), cy = t.Col("bound_cy", "cy", "height");
        int max = t.Col("max_per_gen", "maxnpc", "max_count"), rest = t.Col("rest_secs", "rest"), monster = t.Col("npctype", "monster_id", "monstertype");
        return t.RowsOn(mapId).Select(r => new ServerSpawn
        {
            Kind = ServerSpawnKind.Generator,
            EntityId = Num(r, id, 0),
            Name = $"Monster {Num(r, monster, 1)}",
            X = Num(r, x, 0),
            Y = Num(r, y, 0),
            Width = Math.Max(1, Num(r, cx, 8)),
            Height = Math.Max(1, Num(r, cy, 8)),
            SubTypeOrCount = Math.Max(1, Num(r, max, 10)),
            DirectionOrRest = Math.Max(1, Num(r, rest, 30)),
            TypeOrLook = Num(r, monster, 1),
        }.Sanitize());
    }

    /// <summary>OpenDMap's own CSV export (<see cref="ServerExporter.ToCsv"/>): one spawn of any kind per row.</summary>
    private static IEnumerable<ServerSpawn> Exported(Table t, uint mapId)
    {
        int map = t.Col("mapid"), kind = t.Col("kind");
        foreach (var r in t.Rows.Where(r => r.Length >= 10 && !(TryNum(r, map, out uint m) && m != 0 && m != mapId)))
        {
            if (!Enum.TryParse<ServerSpawnKind>(r.ElementAtOrDefault(kind), ignoreCase: true, out var k))
                continue;
            yield return new ServerSpawn
            {
                Kind = k,
                EntityId = Num(r, t.Col("entityid"), 0),
                Name = r.ElementAtOrDefault(t.Col("name")) ?? k.ToString(),
                X = Num(r, t.Col("x"), 0),
                Y = Num(r, t.Col("y"), 0),
                Width = Math.Max(1, Num(r, t.Col("width"), 1)),
                Height = Math.Max(1, Num(r, t.Col("height"), 1)),
                TypeOrLook = Num(r, t.Col("typeorlook"), 0),
                SubTypeOrCount = Num(r, t.Col("countorsubtype"), 0),
                DirectionOrRest = Num(r, t.Col("directionorrest"), 0),
                TargetMapId = Num(r, t.Col("targetmapid"), 1002u),
                TargetX = Num(r, t.Col("targetx"), 0),
                TargetY = Num(r, t.Col("targety"), 0),
            }.Sanitize();
        }
    }

    // ---- JSON: { "mapId": ..., "spawns": [ ... ] } or a bare array of objects ----

    private static (JsonElement Items, uint? FileMap) Unwrap(JsonElement root) => root.ValueKind == JsonValueKind.Object
        ? (root.TryGetProperty("spawns", out var s) ? s : default, root.TryGetProperty("mapId", out var m) && m.TryGetUInt32(out uint id) ? id : null)
        : (root, null);

    /// <summary>Flattens the objects into one table: a column per property name, cells as text.</summary>
    private static (IEnumerable<Table>, uint) JsonTable(string json, uint mapId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var (items, fileMap) = Unwrap(doc.RootElement);
            if (items.ValueKind != JsonValueKind.Array)
                return ([], mapId);
            var objects = items.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Object)
                .Select(e => e.EnumerateObject()
                    .GroupBy(p => p.Name.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First().Value is var v && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText()))
                .ToArray();
            string[] columns = [.. objects.SelectMany(o => o.Keys).Distinct()];
            return ([new Table("", columns, [.. objects.Select(o => columns.Select(c => o.GetValueOrDefault(c, "")).ToArray())])], fileMap ?? mapId);
        }
        catch (JsonException)
        {
            return ([], mapId);
        }
    }

    private static ImmutableArray<ServerSpawn> SpawnsJson(string json, uint mapId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var (items, fileMap) = Unwrap(doc.RootElement);
            return items.ValueKind != JsonValueKind.Array || fileMap is { } f && f != 0 && f != mapId
                ? []
                : [.. (JsonSerializer.Deserialize<ServerSpawn?[]>(items.GetRawText(), ServerExporter.JsonOpts) ?? []).OfType<ServerSpawn>().Select(s => s.Sanitize())];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ---- CSV: header row when the first line has letters ----

    [GeneratedRegex("""(?<=^|,)\s*(?:"(?<v>(?:[^"]|"")*)"[^,]*|(?<v>[^,]*))""")]
    private static partial Regex CsvField();

    private static string[] CsvLine(string line) => [.. CsvField().Matches(line).Select(m => m.Groups["v"].Value.Replace("\"\"", "\"", StringComparison.Ordinal).Trim())];

    private static Table CsvTable(string csv)
    {
        string[][] lines = [.. csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(CsvLine)];
        bool header = lines.Length > 0 && lines[0].Any(c => c.Any(char.IsLetter));
        return header ? new("", [.. lines[0].Select(Clean)], lines[1..]) : new("", [], lines);
    }

    // ---- SQL: one tokenizer, then INSERT/REPLACE INTO name [(columns)] VALUES (row), (row)... ----

    private abstract record Token;
    /// <summary>A bare keyword, identifier or number.</summary>
    private sealed record Word(string Text) : Token;
    /// <summary>A quoted string or identifier, unescaped.</summary>
    private sealed record Quoted(string Text) : Token;
    private sealed record Mark(char Char) : Token;

    [GeneratedRegex("""\s+|(?:--|\#)[^\n]*|/\*.*?(?:\*/|$)|(?<q>['"`])(?<s>(?:\\.|\k<q>\k<q>|(?!\k<q>).)*)\k<q>?|\[(?<s>[^\]]*)\]?|(?<w>[\w.]+)|(?<m>.)""", RegexOptions.Singleline)]
    private static partial Regex SqlToken();

    [GeneratedRegex("""\\(.)|(['"`])\2""", RegexOptions.Singleline)]
    private static partial Regex SqlEscape();

    private static List<Token> Lex(string sql) =>
    [
        .. SqlToken().Matches(sql).Select(m => m.Groups switch
        {
            var g when g["s"].Success => new Quoted(SqlEscape().Replace(g["s"].Value, "$1$2")),
            var g when g["w"].Success => new Word(g["w"].Value),
            var g when g["m"].Success => new Mark(g["m"].Value[0]),
            _ => (Token?)null,
        }).OfType<Token>(),
    ];

    private static string TextOf(Token token) => token switch
    {
        Word w => w.Text,
        Quoted q => q.Text,
        Mark m => m.Char.ToString(),
        _ => throw new ArgumentOutOfRangeException(nameof(token)),
    };

    private static List<Table> SqlTables(string sql)
    {
        var tokens = Lex(sql);
        var tables = new List<Table>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is Word { Text: var w } && w.Equals("INTO", StringComparison.OrdinalIgnoreCase) && Insert(tokens, ref i) is { } table)
                tables.Add(table);
        }
        return tables;
    }

    /// <summary>From INTO: the last name before the column list or VALUES is the table (so schema.table works). A ';' first means no VALUES.</summary>
    private static Table? Insert(List<Token> tokens, ref int i)
    {
        string name = "";
        string[] columns = [];
        for (i++; i < tokens.Count; i++)
        {
            switch (tokens[i])
            {
                case Word { Text: var w } when w.Equals("VALUES", StringComparison.OrdinalIgnoreCase):
                    return new(Clean(name.Split('.')[^1]), [.. columns.Select(Clean)], Rows(tokens, ref i));
                case Mark { Char: ';' }:
                    return null;
                case Mark { Char: '(' }:
                    columns = Group(tokens, ref i);
                    break;
                case Word or Quoted:
                    name = TextOf(tokens[i]);
                    break;
            }
        }
        return null;
    }

    private static List<string[]> Rows(List<Token> tokens, ref int i)
    {
        var rows = new List<string[]>();
        for (i++; i < tokens.Count && tokens[i] is Mark { Char: '(' or ',' } mark; i++)
        {
            if (mark.Char == '(')
                rows.Add(Group(tokens, ref i));
        }
        return rows;
    }

    /// <summary>The comma-separated cells of a parenthesised group starting at i; leaves i on its closing parenthesis.</summary>
    private static string[] Group(List<Token> tokens, ref int i)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        int depth = 0;
        for (; i < tokens.Count; i++)
        {
            depth += tokens[i] switch { Mark { Char: '(' } => 1, Mark { Char: ')' } => -1, _ => 0 };
            if (depth == 0 || tokens[i] is Mark { Char: ',' })
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else if (depth > 1 || tokens[i] is not Mark { Char: '(' })
            {
                cell.Append(TextOf(tokens[i]));
            }
            if (depth == 0)
                break;
        }
        return [.. cells];
    }

    // ---- cells ----

    private static string Clean(string s) => s.Trim().Trim('`', '"', '\'', '[', ']').ToLowerInvariant();

    private static T Num<T>(string[] row, int index, T missing) where T : struct, IBinaryInteger<T> => TryNum(row, index, out T v) ? v : missing;

    /// <summary>A decimal or 0x-hex cell; false when the index is out of range or the cell is not a number.</summary>
    private static bool TryNum<T>(string[] row, int index, out T value) where T : struct, IBinaryInteger<T>
    {
        var s = row.ElementAtOrDefault(index).AsSpan().Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? T.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
            : T.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
