using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>The curve mode of the paint tool, without the window.</summary>
public sealed class PaintToolSplineTests : PaintToolTestBase
{
    [Theory, MemberData(nameof(Grounds))]
    public void A_spline_paints_what_a_brush_stroke_along_its_curve_paints(string map, bool fine)
    {
        Open(map, fine);
        tool.Shape = PaintShape.Spline;
        (double X, double Y)[] nodes = [(150, 300), (400, 200), (650, 350)];
        foreach (var (x, y) in nodes)
            Drag(At(x, y));
        var before = editor.State;
        Assert.True(tool.CommitSpline(closed: fine));
        AssertSame(Stroke(null, PaintFixture.Road, [.. SplineMath.Evaluate(nodes, closed: fine)]), Paint);
        AssertUndone("Spline road", before);
        Assert.Equal(0, tool.SplineNodeCount);
        Assert.Empty(refused);
    }

    [Fact]
    public void Nodes_are_added_dragged_removed_and_applied_with_a_double_click()
    {
        Open("mud");
        tool.Shape = PaintShape.Spline;
        tool.EdgeSource = PaintFixture.Road with { Paths = ["data/map/puzzle/edge.dds"] };
        tool.Move(At(100, 100));
        var brush = tool.Preview.Spline!.Value;
        Assert.Empty(brush.Nodes);
        Assert.Equal((100.0, 100.0), Assert.Single(brush.Curve)); // before the first click the curve is the brush
        Assert.Equal(SplineInk.Of(tool.EdgeSource), brush.Rim!.Value.Ink);
        Assert.True(brush.Rim.Value.Width > brush.Road.Width);

        Drag(At(100, 100));
        Drag(At(300, 100), At(300, 200)); // a new node is dragged on
        Drag(At(500, 100));
        Assert.Equal([(100.0, 100.0), (300.0, 200.0), (500.0, 100.0)], tool.Preview.Spline!.Value.Nodes.ToArray());

        tool.Down(At(305, 205, right: true)); // takes the node under the mouse away, not the last
        tool.Up(At(305, 205, right: true));
        Assert.Equal([(100.0, 100.0), (500.0, 100.0)], tool.Preview.Spline!.Value.Nodes.ToArray());

        var before = editor.State;
        Drag(At(500, 100));
        Assert.Equal(2, tool.SplineNodeCount);
        Drag(At(500, 100));
        Assert.Equal(0, tool.SplineNodeCount);
        AssertUndone("Spline road", before);

        Drag(At(100, 100));
        Drag(At(200, 100));
        tool.Leave();
        Assert.Equal(2, tool.SplineNodeCount);
        tool.Cancel();
        Assert.Equal(0, tool.SplineNodeCount);
        Assert.Null(tool.Preview.Spline);
    }

    [Fact]
    public void The_preview_says_what_a_band_is_filled_with()
    {
        Assert.IsType<SplineInk.Original>(SplineInk.Of(null));
        Assert.IsType<SplineInk.Hole>(SplineInk.Of(PaintSource.Hole));
        Assert.Equal(new SplineInk.FlatWater(0x8040A0FF), SplineInk.Of(new(PaintKind.Water, [], Tint: 0x8040A0FF)));
        Assert.Equal(new SplineInk.Texture("w.dds", 0x8040A0FF), SplineInk.Of(new(PaintKind.Water, ["w.dds"], Tint: 0x8040A0FF)));
        Assert.Equal(new SplineInk.Texture("road.dds", 0), SplineInk.Of(new(PaintKind.Texture, ["road.dds"], Tint: 0x8040A0FF)));
        Assert.IsType<SplineInk.Untextured>(SplineInk.Of(new(PaintKind.Ground, [])));
    }
}
