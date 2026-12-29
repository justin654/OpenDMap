using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>A number with a name to drag and a slider.</summary>
public sealed class NumberRowTests
{
    private static Task With(int value, Action<Window, NumberRow, Point> test) => Headless.Run(() =>
    {
        var box = new NumberBox("Box", 44) { Minimum = 1, Maximum = 100 };
        var row = new NumberRow("Strength", box, withSlider: true) { Value = value, Usual = 50 };
        var window = new Window { Width = 300, Height = 100, Content = row };
        window.Show();
        window.UpdateLayout();
        test(window, row, row.Children[0].TranslatePoint(new(20, 10), window)!.Value);
        window.Close();
        return Task.CompletedTask;
    });

    private static void Drag(Window window, Point from, double by, RawInputModifiers keys = 0)
    {
        window.MouseDown(from, MouseButton.Left, keys);
        for (int i = 1; i <= Math.Abs(by); i++)
            window.MouseMove(from + new Point(i * Math.Sign(by), 0), keys | RawInputModifiers.LeftMouseButton);
    }

    [Theory]
    [InlineData(2, 20)] // a hand is never quite still
    [InlineData(3, 21)]
    [InlineData(20, 30)]
    [InlineData(-20, 10)]
    [InlineData(-90, 1)]
    public Task The_name_is_dragged(int by, int then) => With(20, (window, row, name) =>
    {
        int entered = 0;
        row.Entered += () => entered++;
        Drag(window, name, by);
        Assert.Equal((then, 0), (row.Value, entered));
        window.MouseUp(name + new Point(by, 0), MouseButton.Left);
        Assert.Equal((then, 1), (row.Value, entered));
        window.MouseMove(name + new Point(60, 0));
        Assert.Equal(then, row.Value);
    });

    [Fact]
    public Task With_shift_it_goes_in_tens() => With(20, (window, row, name) =>
    {
        Drag(window, name, 6, Shift);
        Assert.Equal(50, row.Value);
    });

    [Fact]
    public Task Past_the_end_it_turns_at_once() => With(98, (window, row, name) =>
    {
        Drag(window, name, 40);
        Assert.Equal(100, row.Value);
        window.MouseMove(name + new Point(36, 0), RawInputModifiers.LeftMouseButton);
        Assert.Equal(98, row.Value);
    });

    [Fact]
    public Task Escape_puts_the_old_number_back() => With(20, (window, row, name) =>
    {
        bool closed = false;
        window.KeyDown += (_, e) => closed |= e.Key == Key.Escape;
        Drag(window, name, 20);
        Press(window, Key.Escape);
        Assert.Equal((20, false), (row.Value, closed));
        window.MouseMove(name + new Point(50, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(name + new Point(50, 0), MouseButton.Left);
        Assert.Equal(20, row.Value);
        Press(window, Key.Escape);
        Assert.True(closed); // nothing is dragged any more
    });

    [Fact]
    public Task A_double_click_brings_the_usual_number() => With(20, (window, row, name) =>
    {
        Drag(window, name, 10); // a drag and a click right after it are no double click
        window.MouseUp(name + new Point(10, 0), MouseButton.Left);
        Click(window, row.Children[0]);
        Assert.Equal(25, row.Value);
        Click(window, row.Children[0], times: 2);
        Assert.Equal(50, row.Value);
    });

    [Fact]
    public Task Slider_and_box_go_together() => With(20, (window, row, _) =>
    {
        var slider = row.Children.OfType<Slider>().Single();
        Assert.Equal(20, slider.Value);
        var from = slider.TranslatePoint(new(4, 7), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(200, 0), RawInputModifiers.LeftMouseButton);
        Assert.Equal(100, row.Value);
        window.MouseUp(from + new Point(200, 0), MouseButton.Left);
        Type(window, row.Box.GetVisualDescendants().OfType<TextBox>().Single(), "7");
        Press(window, Key.Enter);
        Assert.Equal(7, slider.Value);
        Press(window, Key.Up);
        Assert.Equal((8, 8), (row.Value, slider.Value));
        row.IsEnabled = false;
        Click(window, slider);
        Drag(window, from - new Point(30, 0), 10);
        Assert.Equal(8, row.Value);
    });
}
