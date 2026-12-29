using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What the editor reads through: a client's folder, and a project's files over it.</summary>
public class ClientTests
{
    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Twins), InlineData(TinyKind.Packed), InlineData(TinyKind.NoList),
        InlineData(TinyKind.Ani)]
    public void Every_kind_of_client_opens(TinyKind kind)
    {
        using var tiny = new TinyClient(kind);
        var client = tiny.Open();
        Assert.Empty(client.Problems);
        Assert.Equal(kind == TinyKind.NoList ? [] : [1002u, 1003u, 1036u], client.Maps.Select(m => m.Id));
        Assert.Equal(kind switch { TinyKind.Json or TinyKind.Ani => ("ini/GameMap.json", true), TinyKind.NoList => null,
            _ => ("ini/GameMap.dat", false) }, client.ListFile);
        string[] plain = kind switch { TinyKind.Twins => ["plain.7z", "plain.dmap"], TinyKind.Packed => ["plain.7z"], _ => ["plain.DMap"] };
        Assert.Equal(plain, client.MapForms("map/map/plain.7z").Select(Path.GetFileName));
        Assert.Empty(client.MapForms("map/map/none.7z"));
        foreach (string name in (string[])["plain", "cave", "old"])
            foreach (string extension in (string[])[".7z", ".DMap"])
                Assert.Equal(20, client.ReadMap($"map/map/{name}{extension}")!.Width);
        Assert.Equal(TinyClient.NewestVersion(kind), client.ReadMap("map/map/cave.7z")!.Version);
        Assert.Null(client.FindMap("map/map/none.7z"));
        Assert.Null(client.FindMap(""));
    }

    [Fact]
    public void The_listed_form_of_a_map_is_read_first()
    {
        using var tiny = new TinyClient(TinyKind.Twins);
        var client = tiny.Open();
        tiny.Write("map/map/plain.dmap", TinyClient.Map(1004, 8, 8).Write());
        Assert.Equal("map/map/plain.7z", client.FindMap("map/map/plain.7z"));
        Assert.Equal(20, client.ReadMap("map/map/plain.7z")!.Width);
        Assert.Equal(8, client.ReadMap("map/map/plain.dmap")!.Width);
        Assert.Equal("map/map/cave.7z", client.FindMap("map/map/cave.dmap"));
    }

    [Fact]
    public void A_broken_table_counts_as_missing()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        tiny.Write("ani/broken.json", "{\"Tree\":["u8.ToArray());
        tiny.Write("ani/odd.json", "{\"Tree\":[1]}"u8.ToArray());
        var client = tiny.Open();
        Assert.Null(client.Frames("ani/broken.ani", "Tree"));
        Assert.Null(client.Frames("ani/odd.ani", "Tree"));
        Assert.Null(client.Frames("ani/none.ani", "Tree"));
        Assert.Null(client.Frames("", "Tree"));
        Assert.Equal(["data/tree.tga"], client.Frames("ani\\TEST.ani", "tree")!);
        Assert.Empty(client.Names("ani/broken.ani"));
        Assert.Empty(client.Names("ani/none.ani"));
        Assert.Empty(client.Names(""));
        Assert.Equal(["Puzzle0", "Puzzle1", "Tree", "Bush", "Leaf", "House", "Water", "Gone"], client.Names("ani\\TEST.ani"));
    }

    [Fact]
    public void A_table_has_the_form_that_the_client_has()
    {
        foreach (var kind in Enum.GetValues<TinyKind>())
        {
            using var tiny = new TinyClient(kind);
            var client = tiny.Open();
            var form = kind == TinyKind.Json ? TableForm.Json : TableForm.Ani;
            foreach (string? table in (string?[])["ani\\TEST.ani", "ani/none.ani", "", null])
                Assert.Equal(form, client.FormOf(table));

            // one of the other form counts for itself, not for the rest
            string other = $"ani/other.{(form == TableForm.Json ? "ani" : "json")}";
            tiny.Write(other, AniTable.Write([("A", ["data/tree.tga"])], form == TableForm.Json ? TableForm.Ani : TableForm.Json));
            tiny.Write($"ani/more.{form}", AniTable.Write([("A", ["data/tree.tga"])], form));
            client.Refresh();
            Assert.NotEqual(form, client.FormOf("ani/other.ani"));
            Assert.Equal(form, client.FormOf(null));

            // where both are there, the one that is read
            tiny.Write("ani/test.ani", tiny.Read(tiny.TableFile("test")));
            tiny.Write("ani/test.json", "{}"u8.ToArray());
            client.Refresh();
            Assert.Equal(TableForm.Json, client.FormOf("ani/test.ani"));
            Assert.Null(client.Frames("ani/test.ani", "Tree"));
        }
    }

    [Fact]
    public void A_client_without_tables_gets_json_and_one_in_a_package_is_found()
    {
        using var tiny = new TinyClient(TinyKind.Twins);
        File.Delete(tiny.PathOf("ani/test.ani"));
        var w = new ByteWriter();
        w.Bytes("PFDW"u8);
        w.I32(1);
        w.I32(12);
        foreach (uint value in (uint[])[WdfPackage.NameNumber("ani/packed.ani"), 0, 4, 0])
            w.U32(value);
        tiny.Write("a.wdf", w.ToArray());
        var client = tiny.Open();
        Assert.Equal(TableForm.Json, client.FormOf(null));
        Assert.Equal(TableForm.Json, client.FormOf("ani/test.ani"));
        Assert.Equal(TableForm.Ani, client.FormOf("ani\\Packed.ani"));
    }

    [Fact]
    public void A_file_that_is_in_use_for_a_moment_is_read_the_next_time()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        using (File.Open(tiny.PathOf("ani/test.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(tiny.PathOf("data/tree.tga"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => client.Frames("ani/test.ani", "Tree"));
            Assert.Null(client.SizeOf("data/tree.tga"));
        }
        Assert.NotNull(client.Frames("ani/test.ani", "Tree"));
        Assert.Equal((64, 96), client.SizeOf("data/tree.tga"));
    }

    [Fact]
    public void Sizes_come_from_the_first_bytes()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 1, 2, 0, 0, 0, 7, 8, 6, 0, 0, 0];
        tiny.Write("data/a.png", png);
        tiny.Write("data/b.tga", [1, 2, 3]);
        tiny.Write("data/c.dds", "DDS too short"u8.ToArray());
        var client = tiny.Open();
        Assert.Equal((258, 7), client.SizeOf("data/a.png"));
        Assert.Null(client.SizeOf("data/b.tga"));
        Assert.Null(client.SizeOf("data/c.tga")); // its .dds is found but broken
        Assert.Null(client.SizeOf("data/none.dds"));
    }

    /// <summary>Laying out a map goes through every square of a picture, so a damaged size must not get that far.</summary>
    [Fact]
    public void Impossible_sizes_count_as_missing()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        foreach (var (name, width, height) in ((string, int, int)[])[("huge", 0x20000000, 0x20000000), ("negative", -5, 7), ("empty", 0, 7),
            ("over", 16385, 1), ("most", 16384, 1)])
        {
            var png = new ByteWriter();
            png.Bytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8]);
            png.I32(BinaryPrimitives.ReverseEndianness(width));
            png.I32(BinaryPrimitives.ReverseEndianness(height));
            tiny.Write($"data/{name}.png", png.ToArray());
        }
        byte[] tga = TinyClient.Tga(1, 1, 0);
        tga.AsSpan(12, 4).Fill(0xFF);
        tiny.Write("data/huge.tga", tga);
        tiny.Write("data/empty.tga", TinyClient.Tga(0, 4, 0));
        var client = tiny.Open();
        foreach (string name in (string[])["huge.png", "negative.png", "empty.png", "over.png", "huge.tga", "empty.tga"])
            Assert.Null(client.SizeOf("data/" + name));
        Assert.Equal((16384, 1), client.SizeOf("data/most.png"));
    }

    [Fact]
    public void Refresh_sees_what_was_changed_in_the_folder()
    {
        using var tiny = new TinyClient(TinyKind.Twins);
        var client = tiny.Open();
        Assert.Null(client.FindMap("map/map/new.7z"));
        Assert.Null(client.Frames("ani/new.ani", "A"));
        Assert.Null(client.SizeOf("data/new.tga"));
        tiny.WriteMap("new", TinyClient.Map(), twin: false);
        tiny.Write("ani/new.ani", "[A]\r\nFrame0=data/new.tga\r\n"u8.ToArray());
        tiny.Write("data/new.tga", TinyClient.Tga(3, 4, 0));
        tiny.Write("ini/GameMap.dat", TinyClient.MapDat([.. client.Maps, new(5, "map/map/new.7z", 128)]));
        client.Refresh();
        Assert.Equal("map/map/new.7z", client.FindMap("map/map/new.7z"));
        Assert.Equal(["data/new.tga"], client.Frames("ani/new.ani", "A")!);
        Assert.Equal((3, 4), client.SizeOf("data/new.tga"));
        Assert.Equal(new(5, "map/map/new.7z", 128), client.Maps[^1]);
        tiny.Write("ini/GameMap.dat", [9, 0, 0, 0]);
        client.Refresh();
        Assert.Empty(client.Maps);
        Assert.Single(client.Problems);
        client.Refresh();
        Assert.Single(client.Problems);
    }

    [Fact]
    public void A_projects_files_lie_over_the_client()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var files = new LayeredFiles(client, ImmutableDictionary<string, byte[]>.Empty
            .Add("Map\\puzzle\\New.pul", TinyClient.Ground("ani/own.ani", 1, 1, _ => 0)).Add("data/tree.tga", TinyClient.Tga(5, 6, 0))
            .Add("ani/own.ani", "[Puzzle0]\r\nFrame0=data/bush.tga\r\n"u8.ToArray()));
        Assert.True(files.Has("map/puzzle/new.pul"));
        Assert.False(client.Has("map/puzzle/new.pul"));
        Assert.Equal("ani/own.ani", Assert.IsType<PieceGround>(files.ReadGround("map/puzzle/new.pul")).Ani.Value);
        Assert.Equal(6, files.ReadStart("map/puzzle/new.pul", 6)!.Length);
        Assert.Equal(["data/bush.tga"], files.Frames("ani/own.ani", "Puzzle0")!);
        Assert.Equal(["data/tree.tga"], files.Frames("ani/test.ani", "Tree")!);
        Assert.Equal((5, 6), files.SizeOf("data/tree.tga"));
        Assert.Equal((64, 96), client.SizeOf("data/tree.tga"));
        Assert.Equal((32, 32), files.SizeOf("data/bush.tga"));
        Assert.Single(files.ReadScene("map/scene/house.scene")!.Parts);
        Assert.Null(files.Read("none"));
    }
}
