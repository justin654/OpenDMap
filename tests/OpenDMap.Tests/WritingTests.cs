using System.Diagnostics;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Archives and the list of maps: what is written comes back, and nothing else changes.</summary>
public class WritingTests(ITestOutputHelper output)
{
    [Fact]
    public void A_packed_map_comes_back_and_keeps_its_name()
    {
        byte[] map = TinyClient.Map(1006).Write();
        byte[] archive = PackedMap.Pack(map, "Newplain.DMap");
        Assert.True(PackedMap.IsPacked(archive));
        Assert.Equal(map, PackedMap.Unpack(archive));
        Assert.Equal("Newplain.DMap", PackedMap.NameInside(archive));
        Assert.Equal("Other.dmap", PackedMap.NameInside(TinyClient.SevenZip(map, "Other.dmap")));
    }

    [Fact]
    public void The_name_in_a_damaged_archive_is_refused_in_our_own_words()
    {
        byte[] whole = PackedMap.Pack(TinyClient.Map().Write(), "a.DMap");
        int refused = 0;
        for (int i = 0; i < whole.Length; i++)
        {
            byte[] changed = [.. whole];
            changed[i] ^= 0xFF;
            foreach (byte[] data in (byte[][])[whole[..i], changed])
                try
                {
                    PackedMap.NameInside(data);
                }
                catch (GameFileException)
                {
                    refused++;
                }
        }
        Assert.True(refused > whole.Length / 2, $"only {refused} were refused");
    }

    private static readonly MapEntry[] Rows = [new(1002, "map/map/plain.DMap", 256), new(1003, "map/map/cave.DMap", 128),
        new(1002, "map/map/other.DMap", 256)];
    private static readonly MapEntry New = new(10000, "map/map/new.DMap", 128);

    private static byte[] Json(int rows, bool mark = false, string end = "\r\n]") =>
        [.. mark ? new byte[] { 0xEF, 0xBB, 0xBF } : [], .. Encoding.UTF8.GetBytes(
        "[" + string.Join(",", Rows.Take(rows)
            .Select(m =>
            $"\r\n  {{\r\n    \"DocumentId\": {m.Id},\r\n    \"FileName\": \"{m.File}\",\r\n    \"Note\": {{ \"DocumentId\": 7 }},\r\n"
                + $"    \"PuzzleGridSize\": {m.PieceSize}\r\n  }}")) + end)];

    [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3)]
    public void A_row_is_added_and_removed_without_touching_the_others(int count)
    {
        foreach (var (list, json) in (IEnumerable<(byte[], bool)>)[(TinyClient.MapDat(Rows[..count]), false),
            ([.. TinyClient.MapDat(Rows[..count]), 1, 2, 3], false), (Json(count), true), (Json(count, true, "]\n\n"), true)])
        {
            byte[] more = MapList.Add(list, json, New);
            Assert.Equal([.. Rows[..count], New], MapList.Read(more, json));
            Assert.Equal(list, MapList.Remove(more, json, New));
            Assert.Null(MapList.Remove(list, json, New));
            Assert.Null(MapList.Remove(more, json, New with { PieceSize = 256 }));
            Assert.Null(MapList.Remove(more, json, New with { File = "map/map/New.DMap" }));
            // every byte of the old list is still there, before and after the new row
            int start = json ? 0 : 4, same = start;
            while (same < list.Length && more[same] == list[same])
                same++;
            Assert.Equal(list[same..], more[^(list.Length - same)..]);
            // each row can go, also when others were added behind it
            for (int i = 0; i < count; i++)
                Assert.Equal([.. Rows[..count].Where((_, n) => n != i), New], MapList.Read(MapList.Remove(more, json, Rows[i])!, json));
        }
    }

    [Fact]
    public void An_added_json_row_looks_like_its_neighbours()
    {
        string text = Encoding.UTF8.GetString(MapList.Add(Json(2), true, New));
        Assert.EndsWith("""
              },
              {
                "DocumentId": 10000,
                "FileName": "map/map/new.DMap",
                "Note": { "DocumentId": 7 },
                "PuzzleGridSize": 128
              }
            ]
            """.ReplaceLineEndings("\r\n"), text);
    }

    [Fact]
    public void Of_two_equal_rows_the_later_one_goes()
    {
        byte[] list = Json(2), twice = MapList.Add(list, true, Rows[0]);
        Assert.Equal(list, MapList.Remove(twice, true, Rows[0]));
        byte[] dat = TinyClient.MapDat(Rows[..2]);
        Assert.Equal(dat, MapList.Remove(MapList.Add(dat, false, Rows[0]), false, Rows[0]));
    }

    [Fact]
    public void Names_in_other_letters_come_back_and_impossible_ones_are_refused()
    {
        var chinese = New with { File = "map/map/沙漠\"&.DMap" };
        foreach (bool json in (bool[])[true, false])
        {
            byte[] list = json ? Json(2) : TinyClient.MapDat(Rows[..2]);
            byte[] more = MapList.Add(list, json, chinese);
            Assert.Equal(chinese, MapList.Read(more, json)[^1]);
            Assert.Equal(list, MapList.Remove(more, json, chinese));
            Assert.Throws<ArgumentException>(() => MapList.Add(list, json, New with { File = "map/map/\U0001F600.DMap" }));
        }
    }

    [Fact]
    public void A_broken_list_is_refused()
    {
        foreach (byte[] list in (byte[][])[[], "{}"u8.ToArray(), "[1]"u8.ToArray(), "[{}]"u8.ToArray(), Json(2)[..^3],
            "[{\"DocumentId\":\"x\",\"FileName\":\"a\",\"PuzzleGridSize\":1}]"u8.ToArray()])
        {
            Assert.Throws<GameFileException>(() => MapList.Add(list, true, New));
            Assert.Throws<GameFileException>(() => MapList.Remove(list, true, New));
        }
        Assert.Throws<GameFileException>(() => MapList.Add(TinyClient.MapDat(Rows)[..^3], false, New));
        Assert.Throws<GameFileException>(() => MapList.Add([], false, New));
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_lists_take_a_row_and_give_it_back(string folder)
    {
        using var client = GameClient.Open(folder);
        if (client.ListFile is not var (path, json))
        {
            output.WriteLine("no list");
            return;
        }
        byte[] list = client.Read(path)!;
        MapEntry row = new(10000, client.Maps[^1].File.Replace(Path.GetFileNameWithoutExtension(client.Maps[^1].File), "opendmap"), 128);
        byte[] more = MapList.Add(list, json, row);
        Assert.Equal([.. client.Maps, row], MapList.Read(more, json));
        Assert.Equal(list, MapList.Remove(more, json, row));
        foreach (var entry in client.Maps.Take(5).Append(client.Maps[^1]))
            Assert.Equal(client.Maps.Count - 1, MapList.Read(MapList.Remove(list, json, entry)!, json).Count);
        output.WriteLine($"{path}: {client.Maps.Count} rows, {list.Length} bytes, {more.Length - list.Length} more with one row");
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_grounds_and_pictures_come_back_from_every_change(string folder)
    {
        using var client = GameClient.Open(folder);
        int pieces = 0, painted = 0, pictures = 0;
        var used = new HashSet<string>();
        foreach (string file in client.Loose.In("map/puzzle").Concat(client.Loose.In("map/puzzlesave"))
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".pul" or ".pux"))
        {
            byte[] data = File.ReadAllBytes(file);
            if (GroundFile.Read(data) is PieceGround ground)
            {
                Assert.Equal(data, ground.With(ground.Ani.Value, [.. ground.Pieces]).WithRoll(ground.RollX, ground.RollY).Write());
                if (!ground.Rolls || (ground.RollX, ground.RollY) != (0, 0))
                    Assert.Equal(data, ground.WithRoll(ground.RollX + 1, 5).WithRoll(ground.RollX, ground.RollY).Write());
                if (pieces++ % 15 == 0)
                    used.UnionWith(ground.Pieces.Distinct().Select(p => client.Frames(ground.Ani.Value, $"Puzzle{p}")?.FirstOrDefault())
                        .OfType<string>().Take(20));
            }
            else
            {
                var blend = (PaintedGround)GroundFile.Read(data);
                Assert.Equal(data, blend.With([], [.. blend.Blocks]).Write());
                painted++;
            }
        }
        double worst = double.MaxValue;
        string worstPath = "";
        foreach (string path in used)
        {
            if (client.FindPicture(path) is not { } found || client.Read(found) is not { } data || !PictureReader.IsDds(data))
                continue;
            var whole = PictureReader.ReadDds(data, path);
            int x = whole.Width / 3, y = whole.Height / 5, width = whole.Width / 2, height = whole.Height / 2;
            var part = PictureReader.ReadDds(data, x, y, width, height, path);
            for (int line = 0; line < height; line++)
                Assert.True(part.Pixels.AsSpan(line * width * 4, width * 4)
                    .SequenceEqual(whole.Pixels.AsSpan(((y + line) * whole.Width + x) * 4, width * 4)), path);
            byte[] again = PictureReader.ReadDds(DdsWriter.Write(whole)).Pixels;
            double off = 1e-3;
            for (int i = 0; i < again.Length; i++) // as they are seen: a clear pixel may have any colour
                off += Math.Pow(whole.Pixels[i] * (whole.Pixels[i | 3] / 255.0) - again[i] * (again[i | 3] / 255.0), 2) / again.Length;
            double decibels = 10 * Math.Log10(255 * 255 / off);
            if (decibels < worst)
                (worst, worstPath) = (decibels, path);
            pictures++;
        }
        output.WriteLine($"{pieces} .pul, {painted} .pux, {pictures} pictures, the worst {worst:0.0} dB when written again "
            + $"({worstPath}); tables are {client.FormOf(null)}");
        Assert.True(worst > 42, $"{worst}");
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_maps_pack_and_unpack(string folder)
    {
        using var client = GameClient.Open(folder);
        var files = client.Loose.In("map/map").Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dmap" or ".7z")
            .Select(f => (File: f, Data: File.ReadAllBytes(f)))
            .Select(f => (f.File, f.Data, Map: PackedMap.IsPacked(f.Data) ? PackedMap.Unpack(f.Data) : f.Data))
            .OrderByDescending(f => f.Map.Length).ToList();
        foreach (var (file, data, map) in files.Take(3).Append(files[files.Count / 2]))
        {
            string? name = PackedMap.IsPacked(data) ? PackedMap.NameInside(data) : null;
            var clock = Stopwatch.StartNew();
            byte[] packed = PackedMap.Pack(map, name ?? "a.DMap");
            long pack = clock.ElapsedMilliseconds;
            Assert.Equal(map, PackedMap.Unpack(packed));
            Assert.Equal(name ?? "a.DMap", PackedMap.NameInside(packed));
            output.WriteLine($"{Path.GetFileName(file)} ({name}): {map.Length} bytes, {data.Length} in the client, "
                + $"{packed.Length} packed in {pack} ms, unpacked in {clock.ElapsedMilliseconds - pack} ms");
        }
    }
}
