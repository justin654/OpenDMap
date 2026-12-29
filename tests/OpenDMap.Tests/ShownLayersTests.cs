using OpenDMap.App;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

/// <summary>What the map shows, without a window.</summary>
public sealed class ShownLayersTests
{
    private const MapLayers Usual = MapLayers.Pictures | MapLayers.Exits;
    private readonly ShownLayers shown = new() { On = Usual };

    [Fact]
    public void What_a_tool_needs_comes_and_goes_with_it()
    {
        shown.ShowFor(ToolKind.Blocked);
        Assert.Equal((Usual | MapLayers.Blocked, Usual), (shown.On, shown.Wanted));
        shown.ShowFor(ToolKind.Heights);
        Assert.Equal(Usual | MapLayers.Heights, shown.On);
        shown.ShowFor(ToolKind.Select);
        Assert.Equal(Usual, shown.On);
    }

    [Fact]
    public void What_the_user_wants_stays()
    {
        shown.Switch(MapLayers.Blocked);
        shown.ShowFor(ToolKind.Blocked);
        shown.ShowFor(ToolKind.View);
        Assert.True(shown.On.HasFlag(MapLayers.Blocked)); // it was on before the tool

        shown.ShowFor(ToolKind.Heights);
        shown.Switch(MapLayers.Heights);
        Assert.False(shown.On.HasFlag(MapLayers.Heights)); // also while the tool is in the hand
        shown.Switch(MapLayers.Heights);
        shown.ShowFor(ToolKind.View);
        Assert.True(shown.On.HasFlag(MapLayers.Heights));
        Assert.Equal(shown.On, shown.Wanted);
    }

    [Fact]
    public void A_thing_is_shown_with_its_layer()
    {
        (MapThing, MapLayers)[] all = [(new Exit(1, 1, 0), MapLayers.Exits), (new EffectObject(), MapLayers.Effects),
            (new SoundObject(), MapLayers.Sounds), (new CoverObject(), MapLayers.Standing), (new SceneObject(), MapLayers.Standing),
            (new CoverObject { OnGround = true }, MapLayers.Lying)];
        foreach (var (thing, layer) in all)
        {
            shown.On = MapLayers.None;
            Assert.False(shown.Shows(thing));
            shown.Show(thing);
            Assert.Equal(layer, shown.On);
        }
    }

    [Fact]
    public void Backgrounds_are_hidden_one_by_one_or_all_at_once()
    {
        shown.SwitchBackground(2, [1, 2, 3]);
        Assert.Equal([2], shown.Hidden);
        shown.Switch(MapLayers.Backgrounds);
        Assert.All((int[])[1, 2, 3], item => Assert.False(shown.ShowsBackground(item)));
        shown.Switch(MapLayers.Backgrounds);
        Assert.Equal((true, false, true), (shown.ShowsBackground(1), shown.ShowsBackground(2), shown.ShowsBackground(3)));
        shown.SwitchBackground(2, [1, 2, 3]);
        Assert.Empty(shown.Hidden);

        // from none to just this one
        shown.Switch(MapLayers.Backgrounds);
        shown.SwitchBackground(2, [1, 2, 3]);
        Assert.Equal((false, true, false), (shown.ShowsBackground(1), shown.ShowsBackground(2), shown.ShowsBackground(3)));
    }

    [Fact]
    public void Another_map_begins_with_all_backgrounds()
    {
        shown.SwitchBackground(2, [1, 2]);
        shown.ShowFor(ToolKind.GroundTypes);
        shown.TurnOn(MapLayers.Grid);
        shown.Switch(MapLayers.Effects);
        shown.Forget();
        Assert.Empty(shown.Hidden);
        Assert.Equal(Usual | MapLayers.Effects, shown.On);
    }

    [Fact]
    public void It_says_when_something_changes_and_only_then()
    {
        int told = 0;
        shown.Changed += () => told++;
        shown.Show(MapLayers.Ground);
        shown.ShowFor(ToolKind.Paint);
        shown.ShowFor(ToolKind.View);
        shown.TurnOff(MapLayers.Grid);
        Assert.Equal(0, told);
        shown.Switch(MapLayers.Grid);
        shown.SwitchBackground(5, [5]);
        Assert.Equal(2, told);
    }
}
