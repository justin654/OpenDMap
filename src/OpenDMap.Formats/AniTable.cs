using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenDMap.Formats;

public enum TableForm { Ani, Json }

/// <summary>
/// A picture table: names, each with the pictures it shows one after another. Some clients have .ani files, others .json. Of rows
/// with the same name the last counts, as in the game.
/// </summary>
public sealed class AniTable
{
    private static readonly JsonSerializerOptions PlainLetters = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<string, string[]> entries = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string[]> Entries => entries;
    public string[]? Find(string key) => entries.GetValueOrDefault(key.Trim());

    public static AniTable ReadAni(byte[] data)
    {
        var table = new AniTable();
        string? name = null;
        var frames = new SortedDictionary<int, string>();
        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                CloseRow();
                int end = line.IndexOf(']');
                name = (end < 0 ? line[1..] : line[1..end]).Trim();
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals > 5 && line.StartsWith("Frame", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line.AsSpan(5, equals - 5), out int number))
                frames[number] = line[(equals + 1)..].Trim();
        }
        CloseRow();
        return table;

        void CloseRow()
        {
            if (name is not null)
                table.entries[name] = [.. frames.Values];
            frames.Clear();
        }
    }

    public static AniTable ReadJson(byte[] data)
    {
        var table = new AniTable();
        using var document = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
        if (document.RootElement.ValueKind == JsonValueKind.Object)
            foreach (var entry in document.RootElement.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Array)
                    table.entries[entry.Name.Trim()] = [.. entry.Value.EnumerateArray().Select(f => f.GetString() ?? "")];
        return table;
    }

    /// <summary>
    /// A table as the clients have them. Throws <see cref="ArgumentException"/> if an .ani can't hold one of the names: a letter
    /// isn't in GBK, or it would end the name or the line.
    /// </summary>
    public static byte[] Write(IEnumerable<(string Key, IReadOnlyList<string> Frames)> rows, TableForm form) =>
        form == TableForm.Json ? WriteJson(rows) : WriteAni(rows);

    private static byte[] WriteJson(IEnumerable<(string Key, IReadOnlyList<string> Frames)> rows)
    {
        var lines = rows.Select(r => $"  {Quoted(r.Key)}: [ {string.Join(", ", r.Frames.Select(Quoted))} ]");
        return Encoding.UTF8.GetBytes($"{{\r\n{string.Join(",\r\n", lines)}\r\n}}\r\n");

        static string Quoted(string text) => JsonSerializer.Serialize(text, PlainLetters);
    }

    private static byte[] WriteAni(IEnumerable<(string Key, IReadOnlyList<string> Frames)> rows)
    {
        var text = new StringBuilder();
        foreach (var (key, frames) in rows)
        {
            if (key.Contains(']') || frames.Prepend(key).Any(t => t.AsSpan().ContainsAny('\r', '\n')))
                throw new ArgumentException($"A table can't hold the name {key}.");
            text.Append($"[{key}]\r\nFrameAmount={frames.Count}\r\n");
            for (int i = 0; i < frames.Count; i++)
                text.Append($"Frame{i}={frames[i]}\r\n");
            text.Append("\r\n");
        }
        return GameText.Bytes(text.ToString());
    }
}
