using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Scenes, tables of pictures and lists of maps.</summary>
public sealed class TableTests
{
    [Fact]
    public void Scenes_come_back()
    {
        var w = new ByteWriter();
        w.I32(1);
        w.Bytes(new byte[320]);
        foreach (int v in (int[])[-10, -20, 100, 2, 1, 0, 3, 4, 5, 1, 2, 3, 0, 0, -7])
            w.I32(v);
        var part = Assert.Single(SceneFile.Read(w.ToArray()).Parts);
        Assert.Equal((3, 4), (part.CellX, part.CellY));
        Assert.Equal(new SceneCell(0, 0, -7), part.Cells[1]);
        Assert.Equal(w.ToArray(), SceneFile.Read(w.ToArray()).Write());
    }

    [Fact]
    public void Picture_tables_are_read_in_both_kinds()
    {
        var ani = AniTable.ReadAni("[Tree]\r\nFrameAmount=2\r\nFrame1=b.dds\r\nFrame0=a.dds\r\n[Empty]\r\n"u8.ToArray());
        Assert.Equal(["a.dds", "b.dds"], ani.Find("tree")!);
        Assert.Empty(ani.Find("empty")!);
        Assert.Null(ani.Find("none"));
        Assert.Equal(["a.dds"], AniTable.ReadJson([0xEF, 0xBB, 0xBF, .. "{\"Tree\":[\"a.dds\"]}"u8]).Find("TREE")!);
    }

    /// <summary>So the game does it; seen with a .json.</summary>
    [Fact]
    public void Of_rows_with_the_same_name_the_last_counts()
    {
        (string, IReadOnlyList<string>)[] rows = [("Tree", ["a.dds", "b.dds"]), ("Bush", ["bush.dds"]), ("TREE", ["later.dds"])];
        foreach (var table in (AniTable[])[AniTable.ReadAni(AniTable.Write(rows, TableForm.Ani)),
            AniTable.ReadJson(AniTable.Write(rows, TableForm.Json))])
        {
            Assert.Equal(["later.dds"], table.Find("tree")!);
            Assert.Equal(["Tree", "Bush"], table.Entries.Keys);
        }
    }

    [Fact]
    public void A_name_that_an_ani_can_not_hold_is_refused()
    {
        foreach (var (key, frame) in new[] { ("fire [2]", "a.dds"), ("fire\r\n[Tree", "a.dds"), ("fire", "a.dds\nFrame1=b.dds"),
            ("fire \u20AC\uD83D\uDD25", "a.dds") })
        {
            (string, IReadOnlyList<string>)[] rows = [("Bush", ["bush.dds"]), (key, [frame])];
            Assert.ThrowsAny<ArgumentException>(() => AniTable.Write(rows, TableForm.Ani));
            Assert.Equal([frame], AniTable.ReadJson(AniTable.Write(rows, TableForm.Json)).Find(key)!);
        }
        Assert.Equal(["a.dds"], AniTable.ReadAni(AniTable.Write([("fire [2", ["a.dds"])], TableForm.Ani)).Find("fire [2")!);
    }

    [Fact]
    public void Map_lists_come_back()
    {
        MapEntry[] maps = [new(1002, "map/map/a.DMap", 256), new(9, "map/map/b.7z", 128)];
        Assert.Equal(maps, MapList.ReadDat(TinyClient.MapDat(maps)));
        Assert.Equal(maps[..1],
            MapList.ReadJson("[{\"DocumentId\":1002,\"FileName\":\"map/map/a.DMap\",\"PuzzleGridSize\":256}]"u8.ToArray()));
    }
}
