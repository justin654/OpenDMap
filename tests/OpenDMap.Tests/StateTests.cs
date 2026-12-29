using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class StateTests
{
    [Theory, InlineData(1001), InlineData(1003), InlineData(1004), InlineData(1005), InlineData(1006)]
    public void A_file_comes_back_from_its_state_byte_for_byte(int version)
    {
        byte[] data = MapBytes.Of(version);
        var state = MapState.From(DMapFile.Read(data));
        Assert.Equal((version, new MapGeometry(3, 2)), (state.Version, state.Places));
        Assert.Equal(version == 1006 ? 1 : 0, state.Lying.Length);
        Assert.Empty(Assert.Single(state.Layers).Info.Objects);
        Assert.Equal(data, state.ToFile().Write());
    }

    [Fact]
    public void One_changed_cell_changes_only_its_bytes_and_its_row_check()
    {
        byte[] data = MapBytes.Of(1004);
        var state = MapState.From(DMapFile.Read(data));
        var writer = state.Cells.Edit();
        writer[0, 0] = writer[0, 0] with { Blocked = 1 };
        byte[] changed = (state with { Cells = writer.Done() }).ToFile().Write();
        var places = Enumerable.Range(0, data.Length).Where(i => data[i] != changed[i]).ToArray();
        Assert.All(places, i => Assert.True(i is 276 or 277 or (>= 294 and < 298)));
        Assert.Contains(276, places);
        Assert.Empty(DMapFile.Read(changed).WrongRows);
        Assert.Equal(data, state.ToFile().Write());
    }

    [Fact]
    public void One_moved_thing_changes_only_its_bytes()
    {
        byte[] data = MapBytes.Of(1006);
        var state = MapState.From(DMapFile.Read(data));
        var tree = state.Lying[0];
        byte[] changed = (state with { Lying = [tree with { Thing = (CoverObject)tree.Thing with { X = 2 } }] }).ToFile().Write();
        int at = Assert.Single(Enumerable.Range(0, data.Length), i => data[i] != changed[i]);
        Assert.Equal((1, 2), (data[at], changed[at]));
    }

    [Fact]
    public void Everything_has_its_own_id_and_is_found_by_it()
    {
        byte[] data = MapBytes.Of(1006);
        MapState one = MapState.From(DMapFile.Read(data)), two = MapState.From(DMapFile.Read(data));
        Placed[] all = [.. one.Exits, .. one.Lying, .. one.Objects, .. one.Layers.SelectMany(l => l.Items)];
        Assert.Equal(8, all.Length);
        Assert.Equal(16, all.Concat([.. two.Exits, .. two.Lying, .. two.Objects, .. two.Layers.SelectMany(l => l.Items)]).Select(p => p.Id)
            .Distinct().Count());
        Assert.All(all, p => Assert.Same(p, one.Find(p.Id)));
        Assert.All(all, p => Assert.Null(two.Find(p.Id)));
        Assert.Null(one.Find(0));
    }

    [Fact]
    public void Changed_means_another_reference()
    {
        var state = MapState.From(DMapFile.Read(MapBytes.Of(1006)));
        Assert.True(state.SameAs(state with { }));
        Assert.True(state.SameAs(state with { Objects = state.Objects }));
        Assert.False(state.SameAs(state with { Objects = [.. state.Objects] }));
        Assert.False(state.SameAs(state with { Exits = [] }));
        Assert.False(state.SameAs(state with { Ground = new(260, "x") }));
        Assert.False(state.SameAs(state with { Files = state.Files.Add("a", []) }));
        Assert.False(state.SameAs(MapState.From(state.ToFile())));
        Assert.Null(state.Paint);
        Assert.Empty(state.Own);
        var painted = state with { Paint = GroundPaint.None(new("x", false, 2, 2, 256, "")) };
        Assert.False(state.SameAs(painted));
        Assert.True(painted.SameAs(painted with { }));
        Assert.False(painted.SameAs(painted with { Paint = GroundPaint.None(painted.Paint!.Under) }));
        Assert.False(state.SameAs(state with { Own = [new(OwnKind.Picture, "a", ["a.dds"])] }));
    }

    [Fact]
    public void Other_data_that_was_not_touched_comes_back()
    {
        byte[] data = "[Header]\r\nA=1\r\n"u8.ToArray();
        var map = DMapFile.Read(MapBytes.Of(1006));
        Assert.Equal(data, MapState.From(map, data).OtherData(null));
        Assert.Null(MapState.From(map).OtherData(null));
    }

    [Fact]
    public void The_habit_of_the_client_is_not_part_of_the_file()
    {
        var map = DMapFile.Read(MapBytes.Of(1006));
        Assert.True(MapState.From(map, null, true).SortsLying);
        Assert.Equal(map.Write(), MapState.From(map, null, true).ToFile().Write());
    }
}
