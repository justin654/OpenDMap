using System.Collections.Immutable;
using OpenDMap.App;
using static OpenDMap.App.PanelKind;
using static OpenDMap.App.PanelSide;

namespace OpenDMap.Tests;

public class PanelLayoutTests
{
    private const string Usual = "Right SmallMap / Properties / Layers / History  Bottom Textures+Library+Maps";

    private static PanelLayout Objects(bool full = true) => UsualPanels.For(Workspace.Objects, full ? 1000 : 600);
    private static PanelDrop Tab(PanelSide side, int row, int group, int index) => new(DropKind.Tab, new(side, row, group), index);
    private static PanelDrop Group(PanelSide side, int row, int index) => new(DropKind.Group, new(side, row, 0), index);
    private static PanelDrop Row(PanelSide side, int index) => new(DropKind.Row, new(side, 0, 0), index);

    private static void AssertSound(PanelLayout layout)
    {
        var rows = PanelLayout.Sides.SelectMany(side => layout[side]).ToList();
        var groups = rows.SelectMany(r => r.Groups).ToList();
        Assert.Equal(Enum.GetValues<PanelKind>(), groups.SelectMany(g => g.Panels).Order());
        Assert.DoesNotContain(rows, r => r.Groups.IsEmpty);
        Assert.All(groups, g => Assert.Contains(g.Front, layout.Shown(g) is { IsEmpty: false } shown ? shown : g.Panels));
        Assert.All(PanelLayout.Sides, side => Assert.InRange(layout[side].Length, 0, PanelMoves.MostRows(side)));
        Assert.True(layout.Bottom.SelectMany(r => r.Groups).DistinctBy(g => g.Open).Count() <= 1);
    }

    /// <summary>Everything the mouse could be offered, and more.</summary>
    private static IEnumerable<PanelDrop> Drops(PanelLayout layout)
    {
        foreach (var side in PanelLayout.Sides)
        {
            for (int row = 0; row < layout[side].Length; row++)
            {
                for (int group = 0; group < layout[side][row].Groups.Length; group++)
                    for (int tab = 0; tab <= layout[side][row].Groups[group].Panels.Length; tab++)
                        yield return Tab(side, row, group, tab);
                for (int group = 0; group <= layout[side][row].Groups.Length; group++)
                    yield return Group(side, row, group);
            }
            if (layout[side].Count(layout.Shows) < PanelMoves.MostRows(side))
            {
                yield return Row(side, 0);
                yield return Row(side, layout[side].Length);
            }
        }
    }

    private static string Places(PanelLayout layout) => string.Join(" ", Enum.GetValues<PanelKind>().Select(k => layout.Find(k)));

    [Fact]
    public void The_usual_places()
    {
        Assert.Equal(Usual, Objects().ToString());
        Assert.Equal(Usual.Replace(" / History", "+History"), Objects(full: false).ToString());
        Assert.Equal(Layers, Objects(full: false).At(Objects(full: false).Find(History)).Front);
        Assert.Equal((Library, true, 252), Known(Objects()));
        Assert.Equal((Library, false, 136), Known(Objects(full: false)));
        Assert.Equal(376, UsualPanels.For(Workspace.Objects, 1200).Bottom[0].Size);
        Assert.All(Enum.GetValues<Workspace>(), w => AssertSound(UsualPanels.For(w, 1000)));

        static (PanelKind, bool, double) Known(PanelLayout layout) =>
            (layout.Bottom[0].Groups[0].Front, layout.At(layout.Find(PanelKind.SmallMap)).Open, layout.Bottom[0].Size);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Every_panel_goes_to_every_place(bool full)
    {
        var random = new Random(5);
        var starts = new List<PanelLayout> { Objects(full), Objects(full).Close(Layers).Close(Library) };
        for (int i = 0; i < 40; i++) // and from wherever that leads to
        {
            var from = starts[i];
            ImmutableArray<PanelKind>[] moves =
            [
                .. Enum.GetValues<PanelKind>().Where(k => !from.Closed.Contains(k)).Select(ImmutableArray.Create),
                .. PanelLayout.Sides.SelectMany(s => from[s]).SelectMany(r => r.Groups).Select(from.Shown).Where(g => g.Length > 1),
            ];
            var after = moves.SelectMany(m => Drops(from).Select(d => (Panels: m, After: from.Move(m, d)))).ToList();
            foreach (var (panels, layout) in after)
            {
                AssertSound(layout);
                Assert.Contains(layout.At(layout.Find(panels[0])).Front, panels);
                Assert.Equal(from.Closed, layout.Closed);
            }
            starts.Add(random.GetItems(after.ToArray(), 1)[0].After);
        }
    }

    [Theory]
    [InlineData(Textures, 3, "Library+Maps+Textures"), InlineData(Textures, 2, "Library+Textures+Maps")]
    [InlineData(Textures, 0, "Textures+Library+Maps"), InlineData(Textures, 1, "Textures+Library+Maps")]
    [InlineData(Maps, 0, "Maps+Textures+Library"), InlineData(Maps, 1, "Textures+Maps+Library")]
    public void Tabs_change_places(PanelKind which, int index, string tabs)
    {
        var after = Objects().Move([which], Tab(Bottom, 0, 0, index));
        Assert.EndsWith("Bottom " + tabs, after.ToString());
        Assert.Equal(which, after.Bottom[0].Groups[0].Front);
    }

    [Fact]
    public void The_last_one_takes_its_group_and_its_row_along()
    {
        var after = Objects().Move([Layers], Row(Left, 0));
        Assert.Equal("Left Layers  Right SmallMap / Properties / History  Bottom Textures+Library+Maps", after.ToString());
        after = after.SetSize(Left, 0, 400).Move([Layers], Row(Right, 1));
        Assert.Equal("Right SmallMap / Properties / History | Layers  Bottom Textures+Library+Maps", after.ToString());
        Assert.Equal(400, after.Right[1].Size);
        after = after.Move([Textures, Library, Maps], Group(Right, 1, 0));
        Assert.Equal("Right SmallMap / Properties / History | Textures+Library+Maps / Layers", after.ToString());
        Assert.Equal(Library, after.At(after.Find(Maps)).Front);
        Assert.Empty(after.Bottom);
        Assert.Equal(UsualPanels.BottomHeight, after.Move([Maps], Row(Bottom, 0)).Bottom[0].Size);
    }

    [Fact]
    public void A_folded_group_opens_for_a_panel_but_stays_folded_when_it_moves()
    {
        var folded = Objects().SetOpen(new(Right, 0, 1), false);
        Assert.False(folded.At(folded.Find(Properties)).Open);
        Assert.False(folded.Move([Properties], Row(Left, 0)).Left[0].Groups[0].Open);
        Assert.True(folded.Move([Layers], Tab(Right, 0, 1, 1)).At(new(Right, 0, 1)).Open);
        Assert.True(folded.Move([Properties], Group(Bottom, 0, 0)).Bottom[0].Groups[0].Open);

        var below = Objects().SetOpen(new(Bottom, 0, 0), false);
        Assert.True(below.Move([Maps], Row(Left, 0)).Left[0].Groups[0].Open);
        Assert.All(below.Move([Maps], Group(Bottom, 0, 1)).Bottom[0].Groups, g => Assert.True(g.Open));
    }

    [Fact]
    public void Who_comes_to_the_front_when_the_front_one_leaves()
    {
        var bottom = new PanelPlace(Bottom, 0, 0);
        Assert.Equal(Maps, Objects().Close(Library).At(bottom).Front);
        Assert.Equal(Textures, Objects().Close(Maps).Close(Library).At(bottom).Front);
        Assert.Equal(Maps, Objects().Move([Library], Row(Left, 0)).At(bottom).Front);
        Assert.Equal(Library, Objects().Move([Maps], Row(Left, 0)).At(bottom).Front);
    }

    [Fact]
    public void A_closed_panel_comes_back_where_it_was()
    {
        var closed = Objects().Close(Layers).Close(Textures).Close(Library).Close(Maps);
        Assert.Equal("Right SmallMap / Properties / History", closed.ToString());
        Assert.Equal(closed, closed.ToFront(Library));
        Assert.Equal("Right SmallMap / Properties / History  Bottom Library", closed.Open(Library).ToString());
        Assert.Equal(Usual, closed.Open(Maps).Open(Layers).Open(Library).Open(Textures).ToString());

        var folded = Objects().SetOpen(new(Bottom, 0, 0), false);
        Assert.Equal((Maps, false), Front(folded.ToFront(Maps)));
        Assert.Equal((Maps, true), Front(folded.Open(Maps)));

        static (PanelKind, bool) Front(PanelLayout layout) => (layout.Bottom[0].Groups[0].Front, layout.Bottom[0].Groups[0].Open);
    }

    [Theory, InlineData(0), InlineData(2)]
    public void A_row_of_closed_panels_makes_room_for_a_second_one(int index)
    {
        var closed = Objects().Move([Layers], Row(Right, 1)).Close(Layers).SetSize(Right, 0, 333);
        var after = closed.Move([Maps], Row(Right, index));
        Assert.StartsWith(index == 0 ? "Right Maps | SmallMap / Properties / History " : "Right SmallMap / Properties / History | Maps ",
            after.ToString());
        Assert.Equal(333, after.Right[1 - index / 2].Size);
        Assert.Contains("SmallMap / Properties / History / Layers", after.Open(Layers).ToString());

        var empty = Objects().Close(Textures).Close(Library).Close(Maps).Move([Layers], Row(Bottom, 0));
        Assert.Equal("Right SmallMap / Properties / History  Bottom Layers", empty.ToString());
        Assert.Equal("Right SmallMap / Properties / History  Bottom Layers / Maps", empty.Open(Maps).ToString());
    }

    /// <summary>The program brought a panel back that the user has closed, so only one of the two layouts shows it.</summary>
    [Fact]
    public void What_the_user_does_fits_what_is_shown_and_what_is_kept()
    {
        foreach (var closed in Enum.GetValues<PanelKind>())
        {
            var start = Objects().Move([Layers], Row(Right, 1)).Move([Maps], Row(Left, 0));
            var kept = start.Close(closed);
            var shown = kept.Open(closed).ToFront(Textures);
            foreach (var kind in Enum.GetValues<PanelKind>())
                foreach (var drop in Drops(shown))
                    Assert.Equal(Places(shown.Move([kind], drop)), Places(kept.Move([kind], drop)));
        }
    }

    [Fact]
    public void Sizes()
    {
        var after = Objects().SetSizes(Right, 0, [null, 100, 200, null]).SetSize(Bottom, 0, 300);
        Assert.Equal([null, 100, 200, null], after.Right[0].Groups.Select(g => g.Size));
        Assert.Equal(300, after.Bottom[0].Size);
        Assert.Equal(100, after.SetSizes(Right, 0, [null, null, 5, null]).Right[0].Groups[1].Size);
        Assert.Null(after.Move([Layers], Row(Left, 0)).Left[0].Groups[0].Size);
    }
}
