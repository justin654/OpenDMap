using OpenDMap.App;
using static OpenDMap.App.PanelKind;
using static OpenDMap.App.PanelSide;

namespace OpenDMap.Tests;

public sealed class PanelFileTests : IDisposable
{
    private const string Usual = "Right SmallMap / Properties / Layers / History  Bottom Textures+Library+Maps";
    private readonly TestFolder folder = new();
    private string Panels => folder.In("panels.json");

    public void Dispose() => folder.Dispose();

    private PanelFile Read(string text)
    {
        File.WriteAllText(Panels, text);
        return PanelFile.Load(Panels);
    }

    /// <summary>What is made of the inside of a layout.</summary>
    private PanelLayout Repaired(string inside) =>
        Read("{\"Layouts\":{\"Objects\":{" + inside.Replace('\'', '"') + "}}}").Kept[Workspace.Objects];

    [Fact]
    public void Written_and_read_again()
    {
        File.WriteAllText(folder.In("settings.json"), "mine");
        var file = PanelFile.Load(Panels);
        Assert.Equal(Workspace.Objects, file.Workspace);
        file.Workspace = Workspace.Cells;
        var layout = UsualPanels.For(Workspace.Objects, 1000).Move([Layers], new(DropKind.Row, new(Left, 0, 0), 0)).Close(Maps)
            .SetOpen(new(Bottom, 0, 0), false).SetSize(Left, 0, 401.5).SetSizes(Right, 0, [null, 77, null]).ToFront(Textures)
            .Squeeze(Right, 0, new(956, 250.5));
        file.Kept[Workspace.Objects] = layout;
        file.Save();

        var again = PanelFile.Load(Panels);
        Assert.Equal(Workspace.Cells, again.Workspace);
        var read = Assert.Single(again.Kept).Value;
        Assert.Equal(layout.ToString(), read.ToString());
        Assert.Equal(layout.Closed, read.Closed);
        foreach (var side in PanelLayout.Sides)
        {
            Assert.Equal(layout[side].Select(r => (r.Size, r.Squeezed)), read[side].Select(r => (r.Size, r.Squeezed)));
            Assert.Equal(layout[side].SelectMany(r => r.Groups).Select(g => (g.Front, g.Open, g.Size)),
                read[side].SelectMany(r => r.Groups).Select(g => (g.Front, g.Open, g.Size)));
        }
        Assert.Equal("mine", File.ReadAllText(folder.In("settings.json")));
    }

    [Theory, InlineData(""), InlineData("panels"), InlineData("null"), InlineData("[]"), InlineData("{}"), InlineData("{\"Layouts\":null}"),
        InlineData("{\"Layouts\":[]}"), InlineData("{\"Workspace\":7}"),
        InlineData("{\"Workspace\":\"Castle\",\"Layouts\":{\"Castle\":{}}}"),
        InlineData("{\"Layouts\":{\"Objects\":null}}"), InlineData("{\"Layouts\":{\"Objects\":5}}")]
    public void Nothing_in_it_that_can_be_read(string text)
    {
        var file = Read(text);
        Assert.Empty(file.Kept);
        Assert.Equal(Workspace.Objects, file.Workspace);
    }

    [Theory]
    [InlineData("", Usual)]
    [InlineData("'Left':null,'Right':null,'Bottom':null,'Closed':null", Usual)]
    [InlineData("'Left':[null,{'Groups':[null,{'Panels':null},{'Panels':['Maps']}]},{'Groups':null}]",
        "Left Maps  Right SmallMap / Properties / Layers / History  Bottom Textures+Library")]
    [InlineData("'Left':[{'Groups':[{'Panels':['Maps','Maps','Layers']},{'Panels':['Layers']}]}]",
        "Left Maps+Layers  Right SmallMap / Properties / History  Bottom Textures+Library")]
    [InlineData("'Left':[{'Groups':[{'Panels':['Castle',null,'Library']}]}],'Closed':['Castle',null,'SmallMap']",
        "Left Library  Right Properties / Layers / History  Bottom Textures+Maps")]
    [InlineData("'Right':[{'Groups':[{'Panels':['Layers']}]},{'Groups':[{'Panels':['SmallMap']}]},{'Groups':[{'Panels':['Properties']}]}]",
        "Right Layers | SmallMap / Properties / History  Bottom Textures+Library+Maps")]
    [InlineData("'Bottom':[{'Groups':[{'Panels':['Maps']}]},{'Groups':[{'Panels':['Library']}]}]",
        "Right SmallMap / Properties / Layers / History  Bottom Maps+Textures / Library")]
    public void Odd_layouts_are_put_right(string inside, string layout) => Assert.Equal(layout, Repaired(inside).ToString());

    [Fact]
    public void Odd_values_are_put_right()
    {
        var layout = Repaired("""
            'Left':[{'Size':1e999,'Groups':[{'Panels':['Layers','Properties'],'Front':'Maps','Size':-5},{'Panels':['SmallMap']}]}],
            'Bottom':[{'Size':-5,'Groups':[{'Panels':['Maps'],'Open':false,'Size':1e999},
                {'Panels':['Library','Textures'],'Front':'Library'}]}],
            'Closed':['Library']
            """);
        Assert.Equal(PanelLimits.MostSide, layout.Left[0].Size);
        Assert.Equal((Layers, true, 1), (layout.Left[0].Groups[0].Front, layout.Left[0].Groups[0].Open, layout.Left[0].Groups[0].Size));
        Assert.Null(layout.Left[0].Groups[1].Size);
        Assert.Equal(PanelLimits.LeastBottom, layout.Bottom[0].Size);
        Assert.All(layout.Bottom[0].Groups, g => Assert.True(g.Open));
        Assert.Equal(PanelLimits.Screen, layout.Bottom[0].Groups[0].Size);
        Assert.Equal(Textures, layout.Bottom[0].Groups[1].Front);
        Assert.Equal(UsualPanels.SideWidth, Repaired("'Left':[{'Groups':[{'Panels':['Layers']}]}]").Left[0].Size);
    }

    [Theory, InlineData("[1e999,200]"), InlineData("[-1e999,200]"), InlineData("[900,1e999]"), InlineData("[]"), InlineData("null")]
    public void Whatever_was_read_can_be_written(string squeezed)
    {
        var file = Read("{\"Layouts\":{\"Objects\":{\"Right\":[{\"Squeezed\":" + squeezed + ",\"Groups\":[{\"Panels\":[\"Maps\"]}]}]}}}");
        file.Save();
        Assert.Single(PanelFile.Load(Panels).Kept);
    }

    [Theory, InlineData("7"), InlineData("null"), InlineData("{}"), InlineData("\"Castle\"")]
    public void A_workspace_that_is_wrong_leaves_the_layouts_alone(string workspace)
    {
        var file = Read("{\"Workspace\":" + workspace + ",\"Layouts\":{\"Objects\":{\"Closed\":[\"Maps\"]}}}");
        Assert.Equal(Workspace.Objects, file.Workspace);
        Assert.Equal([Maps], Assert.Single(file.Kept).Value.Closed);
    }

    [Fact]
    public void Layouts_that_are_wrong_leave_the_workspace_alone() =>
        Assert.Equal(Workspace.Cells, Read("{\"Workspace\":\"Cells\",\"Layouts\":[7]}").Workspace);

    [Fact]
    public void A_layout_that_is_wrong_leaves_the_others_alone()
    {
        var file = Read("""
            {"Workspace":"Paint","Layouts":{"Objects":{"Left":[{"Size":"wide"}]},"Castle":{},"Paint":{"Closed":["Maps"]}}}
            """);
        Assert.Equal(Workspace.Paint, file.Workspace);
        Assert.Equal([Maps], Assert.Single(file.Kept).Value.Closed);
        Assert.Equal(Workspace.Paint, Assert.Single(file.Kept).Key);
    }

    [Fact]
    public void A_file_in_use_or_none_at_all()
    {
        Assert.Empty(PanelFile.Load(folder.In("none/panels.json")).Kept);
        Read("{\"Layouts\":{\"Paint\":{}}}");
        using (File.Open(Panels, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var file = PanelFile.Load(Panels);
            Assert.Empty(file.Kept);
            file.Save(); // says nothing either
        }
        Assert.Single(PanelFile.Load(Panels).Kept);
    }
}
