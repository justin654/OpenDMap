using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class SceneGridTests
{
    private static Placed Scene(string file, int x, int y) => new(Placed.NewId(), new SceneObject { File = new(260, file), X = x, Y = y });
    private static MapState With(params Placed[] scenes) => MapState.From(TinyClient.Map(1004, 100, 80)) with { Objects = [.. scenes] };

    private static SceneFile? Read(string path) => path switch
    {
        "a" => SceneFile.Read(TinyClient.Scene("t", "n", 3, 2, new(1, 5, 40))),
        "b" => SceneFile.Read(TinyClient.Scene("t", "n", 1, 1, new(0, 6, -70))),
        _ => null,
    };

    [Fact]
    public void Scenes_lie_over_the_cells_and_the_last_wins()
    {
        var state = With(Scene("a", 10, 10), Scene("b", 9, 10), Scene("none", 20, 20));
        var grid = SceneGrid.Build(state, Read, null);
        foreach (var (x, y) in ((int, int)[])[(8, 9), (9, 9), (10, 9), (8, 10), (10, 10)])
            Assert.Equal(new SceneCell(1, 5, 40), grid.At(x, y));
        Assert.Equal(new SceneCell(0, 6, -70), grid.At(9, 10));
        Assert.Null(grid.At(11, 10));
        Assert.Null(grid.At(-1, 0));
        Assert.Null(grid.At(100, 0));
        Assert.Equal((new SceneCell(0, 6, -70), true), SceneGrid.Seen(state.Cells, grid, 9, 10));
        Assert.Equal((new SceneCell(0, 0, 0), false), SceneGrid.Seen(state.Cells, grid, 11, 10));
        Assert.Equal((-70, 40), (grid.Chunk(0, 0)!.Low, grid.Chunk(0, 0)!.High));
        Assert.Null(grid.Chunk(1, 1));
        Assert.Equal(new SceneCell(1, 5, 40), grid.Chunk(0, 0)!.At(9 * 64 + 8));
        Assert.Equal(new SceneCell(1, 5, 40), SceneGrid.Build(With([.. state.Objects.Take(2).Reverse()]), Read, null).At(9, 10));
    }

    [Fact]
    public void Parts_beyond_the_map_are_cut_off()
    {
        var grid = SceneGrid.Build(With(Scene("a", 1, 0), Scene("a", 101, 79)), Read, null);
        Assert.NotNull(grid.At(0, 0));
        Assert.NotNull(grid.At(1, 0));
        Assert.NotNull(grid.At(99, 79));
        Assert.Null(grid.At(98, 79));
    }

    [Fact]
    public void What_stays_the_same_is_the_same_object()
    {
        Placed one = Scene("a", 10, 10), two = Scene("a", 80, 10);
        var first = SceneGrid.Build(With(one, two), Read, null);
        Assert.Same(first, SceneGrid.Build(With(one, two), Read, first));
        var moved = SceneGrid.Build(With(one, Scene("a", 81, 10)), Read, first);
        Assert.Same(first.Chunk(0, 0), moved.Chunk(0, 0));
        Assert.NotSame(first.Chunk(1, 0), moved.Chunk(1, 0));
        var gone = SceneGrid.Build(With(one), Read, moved);
        Assert.NotSame(moved, gone);
        Assert.Null(gone.Chunk(1, 0));
    }

    [Fact]
    public void Each_file_is_read_once()
    {
        int reads = 0;
        SceneGrid.Build(With(Scene("a", 10, 10), Scene("A", 20, 10), Scene("none", 1, 1), Scene("none", 2, 1)),
            path => { reads++; return Read(path); }, null);
        Assert.Equal(2, reads);
    }
}
