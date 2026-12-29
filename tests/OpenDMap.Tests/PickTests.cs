using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class PickTests
{
    private static GroundPick Pick(PaintFixture fixture, MapState s, CellRect area) =>
        GroundPick.Of(s, fixture.Ground, area, fixture.Files);

    [Fact]
    public void Put_down_again_on_the_same_place_nothing_changes()
    {
        using var fixture = new PaintFixture("mud");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 300, 80, 100, false).To(500, 350);
        var s = PaintEdits.SetPaint(fixture.State, paint);
        var pick = Pick(fixture, s, new(5, 6, 9, 12));
        Assert.Equal((5, 7, 384, 192), (pick.CellsX, pick.CellsY, pick.Width, pick.Height));
        var again = StampEdits.Stamp(s, fixture.Pixels, pick, 5, 6, 0, StampParts.Ground | StampParts.Cells);
        fixture.AssertLooksSame(paint, again.Paint);
        Assert.Equal(s.Cells.ToArray(), again.Cells.ToArray());
        // unpainted ground on its own place is the original, so nothing is painted at all
        var bare = Pick(fixture, fixture.State, new(5, 6, 9, 12));
        Assert.Null(StampEdits.Stamp(fixture.State, fixture.Pixels, bare, 5, 6, 30, StampParts.Ground).Paint);
    }

    [Fact]
    public void Moved_it_brings_its_ground_along()
    {
        using var fixture = new PaintFixture("mud");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 130, 30, 100, false).To(420, 300);
        var s = PaintEdits.SetPaint(fixture.State, paint);
        var (cx, cy) = s.Places.CellAt(fixture.Ground.Place.Left + 420, fixture.Ground.Place.Top + 300);
        var pick = Pick(fixture, s, new(cx - 2, cy - 2, cx + 2, cy + 2));
        var moved = StampEdits.Stamp(s, fixture.Pixels, pick, cx - 2 + 3, cy - 2 + 1, 0, StampParts.Ground).Paint!;
        // 3 cells down to the right and 1 down to the left: 64 across, 64 down; the mud comes along, the road stays on its grid
        for (int i = -60; i <= 60; i += 4)
        {
            Assert.Equal(PaintFixture.Share(paint, 0, 420 + i, 300), PaintFixture.Share(moved, 0, 484 + i, 364));
            if (PaintFixture.Share(paint, 0, 420 + i, 300) == 0)
                Assert.Equal(fixture.At(null, 420 + i, 300), fixture.At(moved, 484 + i, 364));
        }
        Assert.Same(paint.Tile(3, 0), moved.Tile(3, 0));
    }

    [Fact]
    public void Onto_another_map_it_looks_the_same()
    {
        using var from = new PaintFixture("blend");
        using var to = new PaintFixture("mud");
        // painted on corners and on pixels
        var paint = new PaintStroke(from.With(PaintFixture.Road, PaintSource.Hole), from.Pixels, 0, 300, 50, 100,
            true).To(384, 300);
        paint = new PaintStroke(paint, from.Pixels, 1, 100, 50, 100, false).To(330, 384);
        var s = PaintEdits.SetPaint(from.State, paint);
        CellRect area = new(4, 9, 8, 14);
        var pick = Pick(from, s, area);
        Assert.Contains(pick.Sources, s => s.Kind == PaintKind.Ground && s.Paths[0].Contains("blend"));
        var stamped = StampEdits.Stamp(to.State, to.Pixels, pick, 6, 8, 0, StampParts.Ground).Paint!;
        var (place, there) = (pick.Place(s.Places, 4, 9), pick.Place(to.State.Places, 6, 8));
        int compared = 0;
        for (int y = 2; y < pick.Height; y += 21)
            for (int x = 2; x < pick.Width; x += 21)
            {
                var (cx, cy) = s.Places.CellAt(place.Left + x + 0.5, place.Top + y + 0.5);
                int hereX = place.Left - from.Ground.Place.Left + x, hereY = place.Top - from.Ground.Place.Top + y,
                    thereX = there.Left - to.Ground.Place.Left + x, thereY = there.Top - to.Ground.Place.Top + y;
                bool inside = cx >= area.Left && cx <= area.Right && cy >= area.Top && cy <= area.Bottom;
                // a texture stays on its new ground's own grid, so only its share can be compared
                if (!inside)
                    Assert.Equal(to.At(null, thereX, thereY), to.At(stamped, thereX, thereY));
                else if (PaintFixture.Share(stamped, stamped.Sources.IndexOf(PaintFixture.Road), thereX, thereY) == 0)
                {
                    Assert.All(from.At(paint, hereX, hereY).Zip(to.At(stamped, thereX, thereY)),
                        p => Assert.InRange(Math.Abs(p.First - p.Second), 0, 30));
                    compared++;
                }
            }
        Assert.True(compared > 10);
    }

    [Fact]
    public void An_empty_ground_gives_holes()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/mud.ani", 8, 6, _ => PieceGround.Empty));
        var pick = Pick(fixture, fixture.State, new(5, 5, 6, 6));
        Assert.Equal(PaintSource.Hole, Assert.Single(pick.Sources));
        Assert.Empty(pick.Tiles);
        var road = PaintEdits.SetPaint(fixture.State, new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 300, 80, 100,
            false).To(500, 350));
        Assert.Contains(PaintFixture.Road, Pick(fixture, road, new(5, 5, 12, 12)).Sources);
        Assert.Empty(pick.Files);
    }

    [Fact]
    public void Cells_and_things_come_along_but_no_exits()
    {
        using var fixture = new PaintFixture("mud");
        var s = CellEdits.Area(fixture.State, new(4, 4, 5, 5), new(CellField.Height, 40));
        var pick = Pick(fixture, s, new(2, 2, 6, 6)); // the exit at 3, 3 and the tree at 5, 5
        Assert.Equal(25, pick.Cells.Length);
        Assert.IsType<CoverObject>(Assert.Single(pick.Things.Things).Thing);
        var all = StampEdits.Stamp(s, fixture.Pixels, pick, 8, 10, 0, StampParts.All);
        Assert.Equal((s.Exits.Length, s.Objects.Length + 1), (all.Exits.Length, all.Objects.Length));
        Assert.Contains(all.Objects, o => o.Thing is CoverObject { X: 11, Y: 13 });
        Assert.Equal((40, 40, 0), (all.Cells[10, 12].Height, all.Cells[11, 13].Height, all.Cells[12, 14].Height));
        var ground = StampEdits.Stamp(s, fixture.Pixels, pick, 8, 10, 0, StampParts.Ground);
        Assert.Same(s.Cells, ground.Cells);
        Assert.Equal(s.Objects.Length, ground.Objects.Length);
        Assert.Same(s, StampEdits.Stamp(s, fixture.Pixels, pick, 8, 10, 0, StampParts.None));
        // over the edge of the map the rest is left out
        var edge = StampEdits.Stamp(s, fixture.Pixels, pick, 14, 22, 0, StampParts.Ground | StampParts.Cells);
        Assert.Equal(40, edge.Cells[13, 21].Height + 40);
    }

    [Fact]
    public void Its_size_has_limits()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/mud.ani", 8, 6, _ => 0));
        Assert.Throws<ArgumentException>(() => Pick(fixture, fixture.State, new(50, 50, 60, 60)));
        Assert.Equal((16, 24), Pick(fixture, fixture.State, new(-5, -5, 90, 90)) is var pick ? (pick.CellsX, pick.CellsY) : default);
        var large = MapState.From(TinyClient.Map(1004, 150, 150));
        Assert.Throws<ArgumentException>(() => GroundPick.Of(large, fixture.Ground, new(0, 0, GroundPick.MaxCells, 5), fixture.Files));
        Assert.Equal(GroundPick.MaxCells,
            GroundPick.Of(large, fixture.Ground, new(0, 0, GroundPick.MaxCells - 1, 5), fixture.Files).CellsX);
    }

    [Fact]
    public void A_soft_edge_goes_inwards()
    {
        using var fixture = new PaintFixture("mud");
        var s = PaintEdits.SetPaint(fixture.State, PaintEdits.Area(fixture.With(PaintFixture.Road), fixture.Pixels, fixture.State.Places,
            new(0, 0, 9, 9), 0, 0, 100, false, Stop));
        var pick = Pick(fixture, s, new(2, 2, 7, 7));
        var hard = StampEdits.Stamp(fixture.State, fixture.Pixels, pick, 5, 12, 0, StampParts.Ground).Paint!;
        var soft = StampEdits.Stamp(fixture.State, fixture.Pixels, pick, 5, 12, 50, StampParts.Ground).Paint!;
        var place = pick.Place(fixture.State.Places, 5, 12);
        int x = place.Left - fixture.Ground.Place.Left + pick.Width / 2, y = place.Top - fixture.Ground.Place.Top + pick.Height / 2;
        int road = hard.Sources.IndexOf(PaintFixture.Road);
        Assert.Equal((255, 255), (PaintFixture.Share(hard, road, x, y), PaintFixture.Share(soft, road, x, y)));
        int nearRim = x - pick.Width / 2 + 20;
        Assert.Equal(255, PaintFixture.Share(hard, road, nearRim, y));
        Assert.InRange(PaintFixture.Share(soft, road, nearRim, y), 1, 100);
        Assert.Equal(0, PaintFixture.Share(hard, road, x - pick.Width / 2 - 5, y));
    }

    [Fact]
    public void An_own_picture_brings_its_file_and_lies_once_on_the_middle_of_its_cells()
    {
        using var fixture = new PaintFixture("mud");
        const string path = "data/map/puzzle/odm/0123456789abcdef.dds";
        byte[] data = TinyClient.Tga(200, 90, 0xFF123456, clear: 10); // only the start says what kind it is
        fixture.Files.Add(new Dictionary<string, byte[]> { [path] = data });
        var pick = GroundPick.OfPicture(path, 200, 90, fixture.Files);
        Assert.Equal((4, 4, 200, 90, false), (pick.CellsX, pick.CellsY, pick.Width, pick.Height, pick.FromMap));
        Assert.Same(data, Assert.Single(pick.Files).Value);
        Assert.Empty(GroundPick.OfPicture("data/red.tga", 256, 256, fixture.Files).Files);

        var stamped = StampEdits.Stamp(fixture.State, fixture.Pixels, pick, 6, 9, 0, StampParts.All);
        Assert.Same(fixture.State.Cells, stamped.Cells);
        var place = pick.Place(fixture.State.Places, 6, 9);
        int x = place.Left - fixture.Ground.Place.Left, y = place.Top - fixture.Ground.Place.Top;
        Assert.Equal([0x56, 0x34, 0x12, 255], fixture.At(stamped.Paint, x + 100, y + 45));
        Assert.Equal(fixture.At(null, x + 5, y + 45), fixture.At(stamped.Paint, x + 5, y + 45)); // its clear rim changes nothing
        Assert.Equal(fixture.At(null, x + 205, y + 45), fixture.At(stamped.Paint, x + 205, y + 45));
        // what was picked from a map with it names its file too
        Assert.Equal(path, Assert.Single(Pick(fixture, stamped, new(5, 8, 11, 14)).Files).Key);
    }
}
