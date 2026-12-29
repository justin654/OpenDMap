using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json.Nodes;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Project files that a later version, another program or a broken disk has written.</summary>
public sealed class DamagedProjectTests : ProjectTestBase
{
    private string Changed(Action<Dictionary<string, byte[]>, JsonObject> change)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        return Changed(Plain(tiny), change);
    }

    [Fact]
    public void What_this_version_does_not_know_is_kept()
    {
        string path = Changed((entries, json) =>
        {
            entries["paint/ground.pux"] = [1, 2, 3];
            entries["notes.txt"] = [];
            entries["folder/"] = [];
            json["author"] = JsonNode.Parse("""{ "name": "someone", "list": [1, null] }""");
        });
        var project = Opened(path, NotAsked);
        Block(project, 1, 1);
        project.Save(PathOf("again.odmap"));
        using var zip = ZipFile.OpenRead(PathOf("again.odmap"));
        using (var paint = zip.GetEntry("paint/ground.pux")!.Open())
            Assert.Equal((1, 2, 3, -1), (paint.ReadByte(), paint.ReadByte(), paint.ReadByte(), paint.ReadByte()));
        Assert.Equal(0, zip.GetEntry("notes.txt")!.Length);
        using var text = zip.GetEntry("project.json")!.Open();
        Assert.Equal("""{"name":"someone","list":[1,null]}""", JsonNode.Parse(text)!["author"]!.ToJsonString());
    }

    [Fact]
    public void A_newer_format_is_refused_before_anything_else_is_looked_at()
    {
        string path =
            Changed((entries, json) => { json["format"] = 4; json["kind"] = 7; json.Remove("file"); entries.Remove("map.dmap"); });
        Assert.Equal("This project was made with a newer OpenDMap.",
            Assert.Throws<GameFileException>(() => Opened(path, NotAsked)).Message);
    }

    public static TheoryData<string, string> BadFields => new()
    {
        { "format", "0" }, { "format", "\"1\"" }, { "format", "1.5" }, { "format", "null" },
        { "id", "\"x\"" }, { "id", "null" }, { "kind", "\"other\"" }, { "kind", "0" }, { "kind", "null" }, { "kind", "\"new\"" },
        { "name", "null" }, { "name", "\"\"" }, { "name", "\"other\"" }, { "name", "\"../plain\"" }, { "name", "5" },
        { "file", "null" }, { "file", "\"Conquer.exe\"" }, { "file", "\"map/map/../../Conquer.exe\"" }, { "file", "\"map/map/plain.exe\"" },
        { "file", "\"C:/map/map/plain.dmap\"" },
        { "file", "\"map/puzzle/plain.dmap\"" }, { "number", "-1" }, { "number", "4294967296" }, { "number", "\"a\"" },
        { "pieceSize", "0" }, { "pieceSize", "-256" }, { "pieceSize", "null" },
    };

    [Theory, MemberData(nameof(BadFields))]
    public void Wrong_fields_are_refused(string field, string value)
    {
        string path = Changed((_, json) => json[field] = JsonNode.Parse(value));
        Assert.StartsWith("changed.odmap", Assert.Throws<GameFileException>(() => Opened(path, NotAsked)).Message);
    }

    [Theory]
    [InlineData("format"), InlineData("id"), InlineData("kind"), InlineData("name"), InlineData("file"), InlineData("pieceSize")]
    public void Missing_fields_are_refused(string field) =>
        Assert.Throws<GameFileException>(() => Opened(Changed((_, json) => json.Remove(field)), NotAsked));

    [Theory]
    [InlineData("../evil.txt"), InlineData("paint/../../evil.txt"), InlineData("/evil.txt"), InlineData("C:/evil.txt"), InlineData("a:b"),
        InlineData("..\\evil.txt"), InlineData("a//b"), InlineData("./a")]
    [InlineData("files/map/puzzle/other.pul"), InlineData("files/Conquer.exe"), InlineData("files/map/map/plain.dmap"),
        InlineData("files/ini/GameMap.dat"), InlineData("MAP.DMAP"), InlineData("Project.json")]
    public void Entries_that_do_not_belong_are_refused(string name) =>
        Assert.Throws<GameFileException>(() => Opened(Changed((entries, _) => entries[name] = [1]), NotAsked));

    [Theory, InlineData("project.json"), InlineData("map.dmap"), InlineData("original.dmap")]
    public void Entries_that_must_be_there(string name)
    {
        Assert.Throws<GameFileException>(() => Opened(Changed((entries, _) => entries.Remove(name)), NotAsked));
        Assert.Throws<GameFileException>(() => Opened(Changed((entries, _) => entries[name] = []), NotAsked));
    }

    [Fact]
    public void Too_much_is_refused_without_unpacking_it_all()
    {
        string path = PathOf("huge.odmap");
        void Make(int entries, int megabytes)
        {
            File.Delete(path);
            File.Copy(Changed((_, _) => { }), path);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
            byte[] zeros = new byte[1 << 20];
            for (int i = 0; i < entries; i++)
            {
                using var stream = zip.CreateEntry($"paint/{i}", CompressionLevel.Fastest).Open();
                for (int m = 0; m < megabytes; m++)
                    stream.Write(zeros);
            }
        }
        Make(1, 257);
        Assert.Contains("too large", Assert.Throws<GameFileException>(() => Opened(path, NotAsked)).Message);
        Make(200_001, 0);
        Assert.Contains("too many", Assert.Throws<GameFileException>(() => Opened(path, NotAsked)).Message);
    }

    /// <summary>An entry that says it is small and unpacks to much more, and one that says it is large and is not.</summary>
    [Theory, InlineData(10u), InlineData(200u << 20), InlineData(uint.MaxValue)]
    public void An_entry_that_lies_about_its_length_is_refused(uint claimed)
    {
        string path = Changed((entries, _) => entries["paint/x"] = new byte[100_000]);
        byte[] data = File.ReadAllBytes(path);
        int at = data.AsSpan().LastIndexOf("paint/x"u8) - 46; // its record in the list at the end
        Assert.Equal(0x02014B50, BitConverter.ToInt32(data, at));
        BitConverter.TryWriteBytes(data.AsSpan(at + 24), claimed);
        File.WriteAllBytes(path, data);
        Assert.Throws<GameFileException>(() => Opened(path, NotAsked));
    }

    [Fact]
    public void A_damaged_file_is_refused_or_comes_back_whole()
    {
        string path = Changed((_, _) => { });
        byte[] good = File.ReadAllBytes(path);
        byte[] map = Bytes(Opened(path, NotAsked).Editor.State);
        for (int length = 0; length < good.Length; length += 1 + good.Length / 200)
            Refused(good[..length]);
        var random = new Random(4711);
        int whole = 0;
        for (int i = 0; i < 1500; i++)
        {
            byte[] bad = [.. good];
            for (int n = random.Next(1, 4); n > 0; n--)
                bad[random.Next(bad.Length)] = (byte)random.Next(256);
            try
            {
                if (Bytes(Open(bad).Editor.State).AsSpan().SequenceEqual(map))
                    whole++;
                else
                    Assert.Fail("a wrong map came back without a word");
            }
            catch (GameFileException)
            {
                // the only thing that may be thrown
            }
        }
        Assert.InRange(whole, 1, 1499); // times and the like don't matter

        void Refused(byte[] data) => Assert.Throws<GameFileException>(() => Open(data));
        MapProject Open(byte[] data)
        {
            File.WriteAllBytes(path, data);
            return Opened(path, NotAsked);
        }
    }

    [Fact]
    public void A_file_that_can_not_be_read_says_why()
    {
        Assert.Equal("none.odmap can't be opened: the file isn't there.",
            Assert.Throws<GameFileException>(() => Opened(PathOf("none.odmap"), NotAsked)).Message);
        string path = Changed((_, _) => { });
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<GameFileException>(() => Opened(path, NotAsked));
        Assert.Throws<GameFileException>(() => Opened(Folder, NotAsked));
    }
}
