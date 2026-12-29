using System.Text.Json;

namespace OpenDMap.Formats;

/// <summary>A map's number, its file, and how many pixels wide a piece of its ground is.</summary>
public sealed record MapEntry(uint Id, string File, int PieceSize);

/// <summary>The client's list of maps: ini/GameMap.dat, or ini/GameMap.json. See docs/formats/gamemap.md.</summary>
public static class MapList
{
    /// <summary>A map of the list with the bytes of the file that are about it.</summary>
    private readonly record struct Row(MapEntry Entry, int Start, int End);

    /// <summary>The maps of either kind of list. Throws <see cref="GameFileException"/> if it can't be read.</summary>
    public static List<MapEntry> Read(byte[] list, bool json) => [.. Rows(list, json).Select(r => r.Entry)];

    public static List<MapEntry> ReadDat(byte[] data) => [.. DatRows(data).Select(r => r.Entry)];

    public static List<MapEntry> ReadJson(byte[] data)
    {
        using var document = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
        return [.. document.RootElement.EnumerateArray().Select(e => new MapEntry(e.GetProperty("DocumentId").GetUInt32(),
            e.GetProperty("FileName").GetString() ?? "", e.GetProperty("PuzzleGridSize").GetInt32()))];
    }

    /// <summary>The list with one more row at its end; no other byte changes.</summary>
    public static byte[] Add(byte[] list, bool json, MapEntry entry)
    {
        GameText.Bytes(entry.File); // also in a .json list: the game's own paths are GBK
        var rows = Rows(list, json);
        byte[] result = json ? AddToJson(list, rows, entry) : AddToDat(list, rows, entry);
        return Checked(result, json, [.. rows.Select(r => r.Entry), entry]);
    }

    private static byte[] AddToDat(byte[] list, List<Row> rows, MapEntry entry)
    {
        int end = rows.Count == 0 ? 4 : rows[^1].End;
        return [.. BitConverter.GetBytes(rows.Count + 1), .. list[4..end], .. DatRow(entry), .. list[end..]];
    }

    /// <summary>The new row is the last one's text with other values, after the same separator, so it looks like its neighbours.</summary>
    private static byte[] AddToJson(byte[] list, List<Row> rows, MapEntry entry)
    {
        int first = Array.IndexOf(list, (byte)'[') + 1;
        if (rows.Count == 0)
        {
            byte[] only = JsonSerializer.SerializeToUtf8Bytes(
                new { DocumentId = entry.Id, FileName = entry.File, PuzzleGridSize = entry.PieceSize });
            return [.. list[..first], .. only, .. list[first..]];
        }
        var last = rows[^1];
        byte[] separator = rows.Count == 1 ? [(byte)',', .. list[first..last.Start]] : list[rows[^2].End..last.Start];
        return [.. list[..last.End], .. separator, .. JsonRow(list[last.Start..last.End], entry), .. list[last.End..]];
    }

    /// <summary>The list without exactly this row; no other byte changes. Null if that row isn't there.</summary>
    public static byte[]? Remove(byte[] list, bool json, MapEntry entry)
    {
        var rows = Rows(list, json);
        int at = rows.FindLastIndex(r => r.Entry == entry); // of two that are the same, the one added later
        if (at < 0)
            return null;
        var (_, start, end) = rows[at];
        // in .json with the separator before it, which Add put there; the first row only has one after it
        if (json && at > 0)
            start = rows[at - 1].End;
        else if (json && rows.Count > 1)
            end = rows[1].Start;
        byte[] result = [.. list[..start], .. list[end..]];
        if (!json)
            BitConverter.TryWriteBytes(result, rows.Count - 1);
        rows.RemoveAt(at);
        return Checked(result, json, rows.Select(r => r.Entry));
    }

    private static List<Row> Rows(byte[] list, bool json)
    {
        if (!json)
            return DatRows(list);
        try
        {
            return JsonRows(list);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new GameFileException($"The list of maps can't be read: {e.Message}");
        }
    }

    private static List<Row> DatRows(byte[] data)
    {
        var r = new ByteReader(data, "GameMap.dat");
        var rows = new List<Row>();
        for (int left = r.Count(12, "maps"); left > 0; left--)
        {
            int start = r.Position;
            uint id = r.U32();
            string file = GameText.Encoding.GetString(r.Take(r.I32())).TrimEnd('\0');
            var entry = new MapEntry(id, file, r.I32());
            rows.Add(new(entry, start, r.Position));
        }
        return rows;
    }

    private static List<Row> JsonRows(byte[] list)
    {
        var entries = ReadJson(list);
        var rows = new List<Row>();
        int skipped = list.Length - GameText.WithoutByteOrderMark(list).Length;
        var r = new Utf8JsonReader(list.AsSpan(skipped));
        r.Read();
        while (r.Read() && r.TokenType == JsonTokenType.StartObject)
        {
            int start = skipped + (int)r.TokenStartIndex;
            r.Skip();
            rows.Add(new(entries[rows.Count], start, skipped + (int)r.BytesConsumed));
        }
        return rows;
    }

    private static byte[] DatRow(MapEntry map)
    {
        var w = new ByteWriter();
        byte[] file = GameText.Bytes(map.File);
        w.U32(map.Id);
        w.I32(file.Length);
        w.Bytes(file);
        w.I32(map.PieceSize);
        return w.ToArray();
    }

    /// <summary>A row's text with the values of another map in it.</summary>
    private static byte[] JsonRow(byte[] row, MapEntry entry)
    {
        var result = new ByteWriter();
        int copied = 0;
        var r = new Utf8JsonReader(row);
        while (r.Read())
        {
            if (r.TokenType != JsonTokenType.PropertyName || r.CurrentDepth != 1)
                continue;
            byte[]? value = r.ValueTextEquals("DocumentId") ? JsonSerializer.SerializeToUtf8Bytes(entry.Id)
                : r.ValueTextEquals("FileName") ? JsonSerializer.SerializeToUtf8Bytes(entry.File)
                : r.ValueTextEquals("PuzzleGridSize") ? JsonSerializer.SerializeToUtf8Bytes(entry.PieceSize) : null;
            r.Read();
            if (value is null)
            {
                r.Skip();
                continue;
            }
            result.Bytes(row.AsSpan(copied, (int)r.TokenStartIndex - copied));
            result.Bytes(value);
            copied = (int)r.BytesConsumed;
        }
        result.Bytes(row.AsSpan(copied));
        return result.ToArray();
    }

    /// <summary>With a list it can't read the game has no maps at all, so what was made is read back first.</summary>
    private static byte[] Checked(byte[] list, bool json, IEnumerable<MapEntry> wanted) => Read(list, json).SequenceEqual(wanted) ? list
        : throw new GameFileException("The list of maps can't be changed: it came out wrong.");
}
