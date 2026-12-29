using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>
/// Files of ours that name each other, in memory. The pictures hold only a few letters: a project never looks into them.
/// </summary>
internal sealed class OwnFileSet : GameFiles
{
    public Dictionary<string, byte[]> Files { get; } = [];
    /// <summary>What was read.</summary>
    public List<string> Asked { get; } = [];
    public Func<string, Exception?> Fail { get; set; } = _ => null;

    public override bool Has(string path) => Files.ContainsKey(GameText.PathKey(path));
    public override byte[]? Read(string path)
    {
        Asked.Add(GameText.PathKey(path));
        return Fail(GameText.PathKey(path)) is { } error ? throw error : Files.GetValueOrDefault(GameText.PathKey(path));
    }
    public override byte[]? ReadStart(string path, int length) => throw new InvalidOperationException("nobody should ask");
    public override string[]? Frames(string table, string key) => throw new InvalidOperationException("nobody should ask");

    public string Picture(string content)
    {
        byte[] data = Encoding.ASCII.GetBytes(content);
        return Add(OwnFiles.Picture(data), data);
    }

    public string Table(params string[] frames) => Named(frames.Select((f, i) => ($"Puzzle{i}", (IReadOnlyList<string>)[f])));
    public string Object(string name, params string[] frames) => Named([(name, frames)]);

    public string Pieces(string table, int columns = 5, int rows = 2)
    {
        byte[] file = TinyClient.Ground(OwnFiles.InMaps(table), columns, rows, _ => 0);
        return Add(OwnFiles.Ground(file), file);
    }

    private string Named(IEnumerable<(string, IReadOnlyList<string>)> rows)
    {
        byte[] json = AniTable.Write(rows, TableForm.Json);
        return Add(OwnFiles.Table(json), json);
    }

    private string Add(string path, byte[] data)
    {
        Files[path] = data;
        return path;
    }
}
