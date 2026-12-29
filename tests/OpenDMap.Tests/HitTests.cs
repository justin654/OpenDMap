using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public sealed class HitTests : LiveMap
{
    private HitTester Tester(MapState state, MapLayers layers = All) =>
        new(client) { Frame = Still(MapScene.Build(state, client, 256)), State = state, Layers = layers, Zoom = 1 };

    /// <summary>The tree's picture has an edge of 8 see-through pixels.</summary>
    [Fact]
    public void Clicks_go_through_see_through_pixels()
    {
        var state = Objects(State(), TinyClient.Picture("Tree", 8, 8), TinyClient.Picture("House", 7, 7));
        int tree = state.Objects[0].Id, house = state.Objects[1].Id;
        var hits = Tester(state);
        var place = hits.Frame!.Scene.Standing.Single(s => s.Id == tree).Place;
        Assert.Equal([house], hits.At(place.Left + 7.9, place.Top + 30));
        Assert.Equal([tree, house], hits.At(place.Left + 8, place.Top + 30));
        Assert.Equal([tree, house], hits.At(place.Right - 8.1, place.Top + 30));
        Assert.Equal([house], hits.At(place.Right - 8, place.Top + 30));
        Assert.Empty(hits.At(place.Left + 7, place.Bottom - 1));
        Assert.Empty(hits.At(-50, -50));
    }

    [Fact]
    public void On_twins_the_first_in_the_file_is_on_top()
    {
        var state = Objects(State(), TinyClient.Picture("Bush", 8, 8), TinyClient.Picture("Bush", 8, 8), TinyClient.Picture("Bush", 8, 8));
        Assert.Equal(state.Objects.Select(o => o.Id), Tester(state).At(640, 256));
    }

    [Fact]
    public void Lying_pictures_come_after_standing_ones()
    {
        var state = State(1006) with { Objects = [New(TinyClient.Picture("Bush", 4, 7))] };
        var (x, y) = state.Places.CellMiddle(4, 7);
        Assert.Equal([state.Objects[0].Id, state.Lying[0].Id], Tester(state).At(x - 10, y - 5));
        Assert.Equal([state.Lying[0].Id], Tester(state, MapLayers.Lying).At(x - 10, y - 5));
    }

    [Fact]
    public void Signs_answer_near_their_middle_on_the_screen()
    {
        var state = State();
        state = state with { Objects = [.. state.Objects.Where(o => o.Thing is EffectObject or SoundObject)] };
        var hits = Tester(state);
        var (x, y) = state.Places.CellMiddle(3, 3);
        Assert.Equal([state.Exits[0].Id], hits.At(x + 7, y));
        Assert.Empty(hits.At(x + 9, y));
        hits.Zoom = 0.5; // smaller, so the same way on the screen is further on the map
        Assert.Equal([state.Exits[0].Id], hits.At(x + 15, y));
        hits.Zoom = 4;
        Assert.Empty(hits.At(x + 7, y));
        hits.Zoom = 1;
        Assert.Equal([state.Objects[0].Id], hits.At(640, 256)); // the effect
        Assert.Equal([state.Objects[1].Id], hits.At(600, 200)); // the sound
        hits.Layers &= ~(MapLayers.Exits | MapLayers.Effects | MapLayers.Sounds);
        Assert.Empty(hits.At(x, y).Concat(hits.At(640, 256)).Concat(hits.At(600, 200)));
    }

    [Fact]
    public void A_missing_picture_and_a_missing_scene_can_be_clicked()
    {
        var state = Objects(State(), TinyClient.Picture("Gone", 5, 5),
            new SceneObject { File = new(260, "map/scene/gone.scene"), X = 9, Y = 9 });
        Assert.Equal([state.Objects[0].Id], Tester(state).At(640, 176));
        Assert.Equal([state.Objects[1].Id], Tester(state).At(640, 304));
        Assert.Empty(Tester(state, MapLayers.Pictures).At(640, 176)); // without the edge there is no sign
        Assert.Empty(Tester(state, MapLayers.Lying | MapLayers.Edge).At(640, 176));
    }

    [Fact]
    public void Part_of_a_scene_stands_for_the_scene()
    {
        var state = State();
        var (x, y) = state.Places.CellMiddle(12, 9);
        Assert.Equal([state.Objects[2].Id], Tester(state).At(x, y - 40));
    }

    [Fact]
    public void Things_that_are_gone_or_on_their_way_dont_answer()
    {
        var state = Objects(State(), TinyClient.Picture("Bush", 8, 8));
        var hits = Tester(state);
        Assert.Single(hits.At(640, 256));
        hits.State = state with { Objects = [] };
        Assert.Empty(hits.At(640, 256));
        Assert.Empty(hits.In(0, 0, 1280, 512).Except(state.Exits.Select(e => e.Id)));
        hits.State = state;
        hits.Frame = hits.Frame! with { Preview = ToolPreview.None with { Hidden = [state.Objects[0].Id] } };
        Assert.Empty(hits.At(640, 256));
        hits.State = null;
        Assert.Empty(hits.In(0, 0, 1280, 512));
        hits.Frame = null;
        Assert.Empty(hits.At(640, 256).Concat(hits.In(0, 0, 1280, 512)));
    }

    [Fact]
    public void A_box_takes_what_has_its_middle_inside()
    {
        var state = State();
        var hits = Tester(state);
        Assert.Equal(state.Exits.Concat(state.Objects).Select(p => p.Id).Order(), hits.In(0, -100, 1280, 600).Order());
        var tree = hits.Frame!.Scene.Standing.Single(s => s.Id == state.Objects[0].Id).Place;
        // drawn from the lower right
        Assert.Contains(state.Objects[0].Id, hits.In(tree.MidX + 1, tree.MidY + 1, tree.MidX - 1, tree.MidY - 1));
        Assert.DoesNotContain(state.Objects[0].Id, hits.In(tree.Left - 5, tree.Top - 5, tree.MidX - 1, tree.Bottom));
    }

    /// <summary>A picture whose file is broken is not seen, but its place answers, so that it can be selected and deleted.</summary>
    [Fact]
    public void A_broken_picture_answers_in_its_whole_place()
    {
        tiny.Write("data/bush.tga", TinyClient.Tga(32, 32, 0xFF000000)[..40]);
        client.Refresh();
        var state = Objects(State(), TinyClient.Picture("Bush", 8, 8));
        Assert.Equal([state.Objects[0].Id], Tester(state).At(640 - 16, 272 - 32));
    }
}
