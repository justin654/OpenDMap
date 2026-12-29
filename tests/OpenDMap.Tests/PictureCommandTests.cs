using OpenDMap.App;
using SkiaSharp;

namespace OpenDMap.Tests;

public sealed class PictureCommandTests : IDisposable
{
    private readonly TinyClient tiny = new(TinyKind.Twins);

    public void Dispose() => tiny.Dispose();

    private (int Code, SKBitmap? Picture) Run(string name, params string[] more)
    {
        string file = tiny.PathOf(name);
        int code = PictureCommand.Run([tiny.Folder, "plain", file, .. more]);
        return (code, File.Exists(file) ? SKBitmap.Decode(file) : null);
    }

    [Fact]
    public void A_picture_has_the_size_and_the_layers_that_were_asked_for()
    {
        var (code, plain) = Run("a.png", "300", "200");
        Assert.Equal((0, 300, 200), (code, plain!.Width, plain.Height));
        var (_, blocked) = Run("b.png", "300", "200", "blocked", "Exits");
        Assert.NotEqual(plain.Bytes, blocked!.Bytes);
        var (_, near) = Run("c.png", "300", "200", "100", "50", "2");
        Assert.NotEqual(plain.Bytes, near!.Bytes);
    }

    [Theory, InlineData("300"), InlineData("300", "0"), InlineData("300", "200", "5"), InlineData("300", "200", "5", "5", "0"),
        InlineData("Nothing"), InlineData("99999", "200")]
    public void Wrong_arguments_are_answered_with_the_right_ones(params string[] more) =>
        Assert.Equal((2, null), Run("a.png", more));

    [Fact]
    public void What_can_not_be_done_is_no_crash()
    {
        Assert.Equal(1, Run("no folder/a.png").Code);
        Assert.Equal(1, PictureCommand.Run([tiny.PathOf("no client"), "plain", tiny.PathOf("a.png")]));
        Assert.Equal(1, PictureCommand.Run([tiny.Folder, "nowhere", tiny.PathOf("a.png")]));
        Assert.Equal(2, PictureCommand.Run([tiny.Folder]));
    }
}
