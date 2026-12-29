using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>What the tests of projects and autosave share: a folder of their own and a few edits.</summary>
public abstract class ProjectTestBase : IDisposable
{
    protected static readonly Func<bool> NotAsked = () => throw new InvalidOperationException("nobody should ask");
    protected static readonly Func<bool> No = () => false;

    protected static MapProject Opened(string path, Func<bool> sortsLying) =>
        MapProject.Open(path, sortsLying, Stop);
    protected static MapProject BroughtBack(LostProject lost, Func<bool> sortsLying) =>
        MapProject.BringBack(lost, sortsLying, Stop);
    protected static readonly byte[] Other = "[Header]\r\nA=1\r\n"u8.ToArray();
    protected const int DiskFull = unchecked((int)0x80070070);

    private readonly TestFolder folder = new();
    protected string Folder => folder.Path;
    protected string PathOf(string name) => folder.In(name);

    public void Dispose() => folder.Dispose();

    protected static void Block(MapProject project, int x, int y, ushort value = 1) => project.Editor.Apply("Block", s =>
    {
        var writer = s.Cells.Edit();
        writer[x, y] = writer[x, y] with { Blocked = value };
        return s with { Cells = writer.Done() };
    });

    protected static void Place(MapProject project, int x, int y) =>
        project.Editor.Apply("Place",
            s => s with { Objects = [new(Placed.NewId(), TinyClient.Picture("Bush", x, y).FitTo(s.Version)), .. s.Objects] });

    protected static byte[] Bytes(MapState state) => state.ToFile().Write();
    protected static int Blocked(MapProject project) => project.Editor.State.Cells.ToArray().Count(c => c.IsBlocked);

    /// <summary>A project on the plain map of a tiny client.</summary>
    protected static MapProject Plain(TinyClient tiny) => MapProject.FromClient(tiny.Open(), "map/map/plain.DMap", 1002, 256, NotAsked);

    /// <summary>The files of a folder as a crash at this moment would leave them. Locks can't be read, but they are empty.</summary>
    protected static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.GetFiles(folder).ToDictionary(f => Path.GetFileName(f), f =>
    {
        if (f.EndsWith(".lock"))
            return [];
        using var file = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new MemoryStream();
        file.CopyTo(data);
        return data.ToArray();
    });

    /// <summary>The project as a file, changed by <paramref name="change"/> after its entries were read.</summary>
    protected string Changed(MapProject project, Action<Dictionary<string, byte[]>, JsonObject> change)
    {
        project.Save(PathOf("good.odmap"));
        var entries = new Dictionary<string, byte[]>();
        using (var zip = ZipFile.OpenRead(PathOf("good.odmap")))
            foreach (var entry in zip.Entries)
            {
                var data = new MemoryStream();
                using var stream = entry.Open();
                stream.CopyTo(data);
                entries[entry.FullName] = data.ToArray();
            }
        var json = JsonNode.Parse(entries["project.json"])!.AsObject();
        change(entries, json);
        if (entries.ContainsKey("project.json") && entries["project.json"].Length > 0)
            entries["project.json"] = Encoding.UTF8.GetBytes(json.ToJsonString());
        return Zip([.. entries.Select(e => (e.Key, e.Value))]);
    }

    protected string Zip(params (string Name, byte[] Data)[] entries)
    {
        string path = PathOf("changed.odmap");
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        return path;
    }

    protected string PutBack(Dictionary<string, byte[]> files)
    {
        string folder = Directory.CreateDirectory(PathOf(Guid.NewGuid().ToString("N"))).FullName;
        foreach (var (name, data) in files)
            File.WriteAllBytes(Path.Combine(folder, name), data);
        return folder;
    }
}
