using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The list of maps by itself, in columns or as one.</summary>
public sealed class MapPickerTests
{
    private sealed class Fixture : IDisposable
    {
        public Fixture(int maps, double width = 900, double height = 220)
        {
            var all = Enumerable.Range(0, maps).Select(i => new MapItem($"map/map/m{i}.dmap", $"m{i}", [(uint)(1000 + i)], 256));
            Picker = new() { Maps = [.. all] };
            Picker.Picked += item => Picked.Add(item.Name);
            var parts = new DockPanel { Children = { Picker.Search, Picker } };
            DockPanel.SetDock(Picker.Search, Dock.Top);
            Window = new() { Width = width, Height = height, Content = parts };
            Window.Show();
            Update();
        }

        public Window Window { get; }
        public MapPicker Picker { get; }
        public List<string> Picked { get; } = [];
        public ListBox List => (ListBox)Picker.Content!;
        public Control Row(int number) => List.ContainerFromIndex(number)!;
        public int High => (int)(List.Bounds.Height - 12) / 24;

        public void Update()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        /// <summary>The number of the map that a key leads to.</summary>
        public int After(Key key)
        {
            Press(Window, key);
            Update();
            var row = Row(List.SelectedIndex);
            Assert.Equal((true, $"m{List.SelectedIndex}"), (row.IsFocused, Picked[^1]));
            Rect place = new(row.TranslatePoint(default, List)!.Value, row.Bounds.Size);
            Assert.True(new Rect(List.Bounds.Size).Contains(place), $"m{List.SelectedIndex} is at {place}");
            return List.SelectedIndex;
        }

        public void Dispose() => Window.Close();
    }

    private static Task On(int maps, double width, Action<Fixture> test) => Headless.Run(() =>
    {
        using var f = new Fixture(maps, width);
        test(f);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Down_is_the_next_map_and_right_the_column_beside() => On(47, 900, f =>
    {
        int high = f.High;
        Assert.InRange(high, 5, 9);
        Click(f.Window, f.Row(0));
        for (int i = 1; i <= high; i++)
            Assert.Equal(i, f.After(Key.Down));
        var (first, next) = (f.Row(high).TranslatePoint(default, f.List)!.Value, f.Row(high - 1).TranslatePoint(default, f.List)!.Value);
        Assert.True(first.X > next.X && first.Y < next.Y); // at the foot it goes on at the top of the next column
        Assert.Equal(high - 1, f.After(Key.Up));
        for (int at = 2 * high - 1; at < 46; at += high)
            Assert.Equal(at, f.After(Key.Right));
        Assert.Equal(46, f.After(Key.Right)); // the last column is shorter
        Assert.Equal(46, f.After(Key.Right));
        Assert.Equal(46 - high, f.After(Key.Left));
        Assert.Equal(0, f.After(Key.Home));
        Assert.Equal(0, f.After(Key.Left));
        Assert.Equal(46, f.After(Key.End));
    });

    [Fact]
    public Task The_wheel_goes_through_the_columns_and_only_those_in_view_exist() => On(5000, 900, f =>
    {
        Assert.InRange(f.List.GetRealizedContainers().Count(), 4 * f.High, 6 * f.High);
        var at = f.Row(0).TranslatePoint(new(50, 10), f.Window)!.Value;
        f.Window.MouseWheel(at, new(0, -1));
        f.Window.MouseWheel(at, new(0, -2));
        f.Update();
        Assert.Equal(3 * f.High, f.List.IndexFromContainer(f.List.GetRealizedContainers().MinBy(f.List.IndexFromContainer)!));
        f.Window.MouseMove(at);
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Assert.Equal($"m{3 * f.High}", f.Picked[^1]);
        f.Window.MouseWheel(at, new(0, 100));
        f.Update();
        Assert.Equal(new(12, 6), f.Row(0).TranslatePoint(default, f.List)!.Value + new Point(12, 0));
        Assert.Same(f.Picker.Maps[3 * f.High], f.List.SelectedItem);
        f.Window.MouseWheel(at, new(-1, 0)); // sideways, as on a touchpad
        f.Update();
        Assert.True(f.Row(f.High).TranslatePoint(default, f.List)!.Value.X < f.Row(f.High).Bounds.Width);
        f.Window.MouseWheel(at, new(1, 0));
        f.Update();
        Assert.InRange(f.List.GetRealizedContainers().Count(), 4 * f.High, 6 * f.High + 1);
        Assert.Equal(3 * f.High + 1, f.After(Key.Down)); // the row with the keys was out of view and still had them
    });

    [Fact]
    public Task A_narrow_list_has_one_column() => On(200, 300, f =>
    {
        Click(f.Window, f.Row(3));
        Assert.Equal(4, f.After(Key.Down));
        Assert.Equal(f.Row(3).Bounds.X, f.Row(4).Bounds.X);
        f.Window.Width = 900;
        f.Update();
        Assert.Equal((4, 1), (f.List.SelectedIndex, f.Picked.Count(m => m == "m4")));
        Assert.True(f.Row(f.High).Bounds.X > f.Row(0).Bounds.X);
        double inside = f.List.GetVisualDescendants().OfType<ScrollViewer>().First().Viewport.Width;
        Assert.Equal(inside / 4, f.Row(0).Bounds.Width, 1.0); // the fourth column isn't cut off
    });

    [Fact]
    public Task The_search_fits_a_narrow_panel() => On(5, 140, f =>
    {
        double left = f.Picker.Search.TranslatePoint(default, f.Window)!.Value.X;
        Assert.InRange(left, 0, 20);
        Assert.InRange(left + f.Picker.Search.Bounds.Width, 60, 140);
        f.Window.Width = 900;
        f.Update();
        Assert.Equal(190, f.Picker.Search.Bounds.Width);
    });

    [Fact]
    public Task Names_that_begin_with_it_come_first() => On(0, 900, f =>
    {
        f.Picker.Maps = [.. new[] { "arena", "desert", "newplain", "old-newplain", "new-canyon" }
            .Select(name => new MapItem($"map/map/{name}.dmap", name, [], 256))];
        Type(f.Window, f.Picker.Search, "ne");
        Assert.Equal(["newplain", "new-canyon", "old-newplain"], f.List.Items.Cast<MapItem>().Select(m => m.Name));
        Type(f.Window, f.Picker.Search, "old");
        Assert.Equal(["old-newplain"], f.List.Items.Cast<MapItem>().Select(m => m.Name));
    });

    [Fact]
    public Task What_is_found_begins_in_view() => On(500, 900, f =>
    {
        f.Picker.Open = f.Picker.Maps[450];
        f.Update();
        Assert.NotNull(f.Row(450));
        Type(f.Window, f.Picker.Search, "m1");
        f.Update();
        Assert.Equal("m1", ((MapItem)f.List.Items[0]!).Name);
        Assert.True(f.Row(0).TranslatePoint(default, f.List)!.Value.X >= 0);
        Press(f.Window, Key.Down);
        f.Update();
        Assert.Equal("m1", Assert.Single(f.Picked));
        Assert.True(f.Row(0).IsFocused);
        Type(f.Window, f.Picker.Search, "1450"); // the number
        f.Update();
        Assert.Equal("m450", ((MapItem)Assert.Single(f.List.Items)!).Name);
        Assert.Equal(1450u, f.Picker.NumberOf(f.Picker.Maps[450]));
    });
}
