using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class StepNameTests
{
    [Fact]
    public void A_step_says_what_it_was_done_to()
    {
        var tree = TinyClient.Picture("Tree", 1, 1);
        var gate = TinyClient.House(4, 4) with { File = new(260, @"map\Scene\gate.scene") };
        Assert.Equal("Place Tree", StepName.Of("Place", [tree]));
        Assert.Equal("Copy gate", StepName.Of("Copy", [gate]));
        Assert.Equal("Move 12 things", StepName.Of("Move", Enumerable.Repeat(tree, 12)));
        Assert.Equal("Delete exit", StepName.Of("Delete", [new Exit(1, 1, 3)]));
    }
}
