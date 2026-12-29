using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The panel Small map with its zoom.</summary>
public sealed class SmallMapTests
{
    private static Slider Slider(WindowFixture b) => b.Get<Slider>("ZoomSlider");
    private static TextBox Box(WindowFixture b) => b.Get<TextBox>("ZoomBox");

    /// <summary>Where the thumb is for a zoom.</summary>
    private static Point On(WindowFixture b, double zoom)
    {
        var (slider, thumb) = (Slider(b), Slider(b).GetVisualDescendants().OfType<Thumb>().Single());
        double part = Math.Log(zoom / MapView.MinZoom) / Math.Log(MapView.MaxZoom / MapView.MinZoom);
        return slider.TranslatePoint(new(thumb.Bounds.Width / 2 + part * (slider.Bounds.Width - thumb.Bounds.Width),
            slider.Bounds.Height / 2), b.Window)!.Value;
    }

    [Fact]
    public Task The_slider_goes_with_the_zoom() => WindowFixture.On("plain", (b, _) =>
    {
        var middle = b.View.Middle;
        Assert.Equal("100%", Box(b).Text);
        b.Down(On(b, 1));
        foreach (double zoom in (double[])[0.5, 0.1, 0.01, 0.3, 4])
        {
            b.Move(On(b, zoom), RawInputModifiers.LeftMouseButton);
            Assert.Equal(1, b.View.Zoom / zoom, 0.06);
        }
        b.Move(On(b, 1.02), RawInputModifiers.LeftMouseButton);
        Assert.Equal(1, b.View.Zoom); // it catches there
        b.Up(On(b, 1.02));
        Assert.Equal(middle, b.View.Middle);
        Assert.True(b.View.IsFocused);

        int changes = 0;
        b.View.ViewChanged += () => changes++;
        b.Window.MouseWheel(b.At(8, 8), new(0, -1));
        Assert.Equal((0.8, 1, "80%"), (b.View.Zoom, changes, Box(b).Text));
        Assert.Equal(Math.Log(0.8), Slider(b).Value, 0.0001);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_typed_zoom() => WindowFixture.On("plain", (b, _) =>
    {
        var middle = b.View.Middle;
        foreach (var (text, zoom) in ((string, double)[])[("50", 0.5), ("200%", 2), ("nothing", 2), ("0", 2), ("9999", 4), ("100", 1)])
        {
            Type(b.Window, Box(b), text);
            b.Key(Key.Enter);
            Assert.Equal((zoom, $"{zoom * 100}%"), (b.View.Zoom, Box(b).Text));
            Assert.True(b.View.IsFocused);
        }
        Assert.Equal(middle, b.View.Middle);
        Type(b.Window, Box(b), "30");
        b.Key(Key.Escape);
        Assert.Equal((1, "100%"), (b.View.Zoom, Box(b).Text));
        b.Press("OutButton");
        Assert.Equal(0.8, b.View.Zoom);
        b.Press("InButton");
        Assert.Equal(1, b.View.Zoom);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_frame_stays_inside_the_picture() => WindowFixture.On("plain", async (b, _) =>
    {
        var image = b.Get<Image>("OverviewImage");
        await Until(() => image.Source is not null, "the small map");
        var small = b.Get<SmallMap>("Overview");
        var frame = small.GetVisualDescendants().OfType<Border>().Single(f => f.Name == "ViewFrame");
        foreach (var (x, y, zoom) in ((double, double, double)[])[(0, 0, 1), (9999, 9999, 1), (0, 0, 0.05), (-5000, 300, 4)])
        {
            b.View.CenterOn(x, y, zoom);
            b.Window.UpdateLayout();
            var (inside, all) = (Place(b, frame), Place(b, small).Inflate(0.5));
            Assert.True(all.Contains(inside) && inside.Width >= 4 && inside.Height >= 4, $"{x}, {y}, {zoom}: {inside} in {all}");
        }
    });

    [Fact]
    public Task Its_buttons_stay_while_it_is_folded() => WindowFixture.On("plain", (b, _) =>
    {
        Fold(b, PanelKind.SmallMap);
        b.Press("WholeButton");
        Assert.NotEqual(1, b.View.Zoom);
        b.Press("TrueSizeButton");
        Assert.Equal(1, b.View.Zoom);
        Assert.False(b.InFront(PanelKind.SmallMap));
        return Task.CompletedTask;
    });

    [Fact]
    public Task It_is_not_drawn_while_nobody_sees_it() => WindowFixture.On("plain", async (b, _) =>
    {
        var (small, image) = (b.Get<SmallMap>("Overview"), b.Get<Image>("OverviewImage"));
        await Until(() => image.Source is not null, "the small map");
        small.Delay = TimeSpan.FromMilliseconds(1);
        Fold(b, PanelKind.SmallMap);
        var before = image.Source;
        b.Editor.Selection = [b.Thing(5, 5).Id];
        b.Map.Tools.Delete();
        await b.Settled();
        await Task.Delay(300);
        Assert.Same(before, image.Source);
        Fold(b, PanelKind.SmallMap); // open again
        await Until(() => image.Source != before, "the new picture");
    });

    [Fact]
    public Task Without_a_map_there_is_nothing_to_zoom() => Headless.Run(() =>
    {
        using var b = new WindowFixture(null);
        Assert.False(Slider(b).IsEnabled || Box(b).IsEnabled || b.Get<Button>("InButton").IsEnabled);
        Assert.Equal("", Box(b).Text);
        b.Picture("small-map-empty");
        return Task.CompletedTask;
    });
}
