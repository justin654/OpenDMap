using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using OpenDMap.App;

namespace OpenDMap.Tests;

/// <summary>The colours of the window. A name the theme doesn't ask for changes nothing and says nothing, so this looks.</summary>
public sealed class LookTests
{
    [Fact]
    public Task The_theme_knows_every_name() => Headless.Run(() =>
    {
        IResourceNode theme = new FluentTheme { DensityStyle = DensityStyle.Compact };
        foreach (var (name, value) in new FluentLook())
        {
            Assert.True(theme.TryGetResource(name, ThemeVariant.Dark, out object? theirs), $"There is no {name}");
            bool alike = value is IBrush ? theirs is IBrush : theirs?.GetType() == value?.GetType();
            Assert.True(alike, $"{name} is a {theirs?.GetType().Name}");
        }
        var app = Application.Current!;
        Assert.Equal(Colours.Accent.Color, app.FindResource(ThemeVariant.Dark, "SystemAccentColor"));
        Assert.Equal(Colours.Panel.Color, app.FindResource(ThemeVariant.Dark, "SystemRegionColor"));
        Assert.Equal(Colours.Error.Color, app.FindResource(ThemeVariant.Dark, "SystemErrorTextColor"));
        return Task.CompletedTask;
    });

    /// <summary>What a part of a control's template is filled with.</summary>
    private static IBrush? Fill<T>(Control control, string part) where T : Control =>
        control.GetVisualDescendants().OfType<T>().First(c => c.Name == part) switch
        {
            Border border => border.Background,
            ContentPresenter presenter => presenter.Background,
            Shape shape => shape.Fill,
            _ => throw new ArgumentException(part + " has no filling"),
        };

    private static IBrush? Letters(Control control) =>
        control.GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text is not null).Foreground;

    private static void Show(Window window, Control content)
    {
        window.Content = content;
        window.UpdateLayout();
        window.MouseMove(new(299, 299));
    }

    private static void Over(Window window, Control control)
    {
        window.UpdateLayout();
        window.MouseMove(control.TranslatePoint(new(8, 8), window)!.Value);
    }

    private static Task InWindow(Action<Window> test) => Headless.Run(() =>
    {
        var window = new Window { Width = 300, Height = 300 };
        window.Show();
        test(window);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Buttons_have_their_colours() => InWindow(window =>
    {
        const string part = "PART_ContentPresenter";
        Button button = new() { Content = "Save" }, main = new() { Content = "Install", Classes = { "accent" } };
        ToggleButton tool = new() { Content = "Paint" }, chosen = new() { Content = "Place", IsChecked = true };
        Show(window, new StackPanel { Children = { button, main, tool, chosen } });
        Assert.Equal((Colours.Button, Colours.Text), (Fill<ContentPresenter>(button, part), Letters(button)));
        Assert.Equal((Colours.Accent, Colours.OnAccent), (Fill<ContentPresenter>(main, part), Letters(main)));
        Assert.Equal((Brushes.Transparent, Colours.TextSoft), (Fill<ContentPresenter>(tool, part), Letters(tool)));
        Assert.Equal((Colours.Chosen, Colours.White), (Fill<ContentPresenter>(chosen, part), Letters(chosen)));
        Over(window, button);
        Assert.Equal((Colours.ButtonHover, Colours.White), (Fill<ContentPresenter>(button, part), Letters(button)));
        Over(window, tool);
        Assert.Equal((Colours.Hover, Colours.Text), (Fill<ContentPresenter>(tool, part), Letters(tool)));
        button.IsEnabled = main.IsEnabled = tool.IsEnabled = false;
        Assert.Equal((Colours.Panel, Colours.TextOff), (Fill<ContentPresenter>(button, part), Letters(button)));
        Assert.Equal((Colours.Panel, Colours.TextOff), (Fill<ContentPresenter>(main, part), Letters(main)));
        Assert.Equal((Brushes.Transparent, Colours.TextOff), (Fill<ContentPresenter>(tool, part), Letters(tool)));
    });

    [Fact]
    public Task Fields_and_ticks_have_their_colours() => InWindow(window =>
    {
        TextBox field = new() { Text = "5" }, other = new() { PlaceholderText = "Find" };
        CheckBox on = new() { Content = "Grid", IsChecked = true }, off = new() { Content = "Exits" };
        var choice = new RadioButton { Content = "Object", IsChecked = true };
        var slider = new Slider { Value = 40 };
        var groups = new ComboBox { ItemsSource = new[] { "All", "Own" }, SelectedIndex = 0 };
        Show(window, new StackPanel { Children = { field, other, on, off, choice, slider, groups } });
        Border Frame(TextBox box) => box.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_BorderElement");

        Assert.Equal((Colours.Well, Colours.Edge), (Frame(field).Background, Frame(field).BorderBrush));
        field.Focus();
        Assert.Equal((Colours.Well, Colours.TextSoft), (Frame(field).Background, Frame(field).BorderBrush));
        Assert.Equal(new(1), Frame(field).BorderThickness);
        Assert.Equal(24, field.Bounds.Height);
        Assert.Equal((Colours.Track, Colours.White, Colours.Text),
            (Fill<Border>(on, "NormalRectangle"), Fill<Shape>(on, "CheckGlyph"), Letters(on)));
        Assert.Equal((Colours.Well, Colours.Text), (Fill<Border>(off, "NormalRectangle"), Letters(off)));
        Assert.Equal((Colours.Track, Colours.Text), (Fill<Ellipse>(choice, "CheckOuterEllipse"), Letters(choice)));
        var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
        Assert.Equal(Colours.Thumb, thumb.GetVisualDescendants().OfType<Border>().First().Background);
        Assert.Equal((Colours.Button, Colours.Text), (Fill<Border>(groups, "Background"), Letters(groups)));
    });

    [Fact]
    public Task Lists_tabs_and_menus_have_their_colours() => InWindow(window =>
    {
        const string part = "PART_ContentPresenter";
        var list = new ListBox { ItemsSource = new[] { "one", "two" }, SelectedIndex = 0 };
        var tabs = new TabControl { ItemsSource = new[] { new TabItem { Header = "Maps" }, new TabItem { Header = "Library" } } };
        MenuItem entry = new() { Header = "Undo" }, head = new() { Header = "Edit", Items = { entry } };
        Show(window, new StackPanel { Children = { new Menu { Items = { head } }, list, tabs } });
        Control one = list.ContainerFromIndex(0)!, two = list.ContainerFromIndex(1)!, front = tabs.ContainerFromIndex(0)!;
        Assert.Equal((Colours.Chosen, Colours.White, 24), (Fill<ContentPresenter>(one, part), Letters(one), one.Bounds.Height));
        Assert.Equal(Colours.Text, Letters(two));
        Over(window, two);
        Assert.Equal(Colours.Hover, Fill<ContentPresenter>(two, part));
        Over(window, one);
        Assert.Equal(Colours.Chosen, Fill<ContentPresenter>(one, part));

        Assert.Equal((Colours.Panel, Colours.White), (Fill<Border>(front, "PART_LayoutRoot"), Letters(front)));
        Assert.Equal(Colours.TextSoft, Letters(tabs.ContainerFromIndex(1)!));
        var line = front.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_SelectedPipe");
        Assert.Equal((Colours.Accent, new Point(), front.Bounds.Width),
            (line.Background, line.TranslatePoint(default, front)!.Value, line.Bounds.Width));

        Hand.Click(window, head);
        Over(window, entry);
        Assert.Equal((Colours.Chosen, Colours.White), (Fill<Border>(entry, "PART_LayoutRoot"), Letters(entry)));
        Assert.Contains(entry.GetVisualAncestors().OfType<Border>(), b => b.Background == Colours.Raised && b.BorderBrush == Colours.Edge);
    });

    [Fact]
    public Task Buttons_with_an_icon_have_their_colours() => InWindow(window =>
    {
        const string part = "PART_ContentPresenter";
        Button cut = new() { Content = new Icon { Data = Icons.Cut }, Classes = { "icon" } };
        ToggleButton area = new() { Content = new Icon { Data = Icons.Area }, Classes = { "icon" }, IsChecked = true };
        Show(window, new StackPanel { Children = { cut, new Border { Classes = { "segments" }, Child = area } } });
        static IBrush? Lines(Control control) => TextElement.GetForeground(control.GetVisualDescendants().OfType<Icon>().Single());
        Assert.Equal((Brushes.Transparent, Colours.TextSoft), (Fill<ContentPresenter>(cut, part), Lines(cut)));
        Assert.Equal((Colours.Chosen, Colours.White), (Fill<ContentPresenter>(area, part), Lines(area)));
        Assert.Equal(Colours.Well, ((Border)area.Parent!).Background);
        Over(window, cut);
        Assert.Equal((Colours.Hover, Colours.Text), (Fill<ContentPresenter>(cut, part), Lines(cut)));
        window.MouseDown(cut.TranslatePoint(new(8, 8), window)!.Value, MouseButton.Left);
        Assert.Equal((Colours.Chosen, Colours.White), (Fill<ContentPresenter>(cut, part), Lines(cut)));
        window.MouseUp(new(299, 299), MouseButton.Left);
        cut.IsEnabled = false;
        Assert.Equal((Brushes.Transparent, Colours.TextOff), (Fill<ContentPresenter>(cut, part), Lines(cut)));
    });

    [Fact]
    public Task Every_icon_lies_on_its_grid() => Headless.Run(() =>
    {
        var all = typeof(Icons).GetFields().Select(f => (f.Name, Lines: (Geometry)f.GetValue(null)!)).ToArray();
        Assert.True(all.Length > 40);
        foreach (var (name, lines) in all)
        {
            var box = lines.Bounds;
            Assert.True(box is { Left: >= 1, Top: >= 1, Right: <= 23, Bottom: <= 23 } && box.Width + box.Height > 12, $"{name}: {box}");
        }
        return Task.CompletedTask;
    });

    private static double Light(ISolidColorBrush brush)
    {
        static double Part(byte value) => value / 255.0 is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(brush.Color.R) + 0.7152 * Part(brush.Color.G) + 0.0722 * Part(brush.Color.B);
    }

    [Fact]
    public void Text_can_be_read_on_every_ground()
    {
        ISolidColorBrush[] areas = [Colours.Canvas, Colours.Well, Colours.Panel, Colours.Raised, Colours.Hover];
        (ISolidColorBrush Text, ISolidColorBrush[] Grounds)[] pairs =
        [
            (Colours.Text, [.. areas, Colours.Button, Colours.ButtonHover]),
            (Colours.White, [.. areas, Colours.Button, Colours.ButtonHover, Colours.Chosen]),
            (Colours.TextSoft, areas), (Colours.TextDim, areas), (Colours.Error, areas),
            (Colours.OnAccent, [Colours.Accent, Colours.AccentHover, Colours.AccentPressed]),
        ];
        foreach (var (text, grounds) in pairs)
            foreach (var ground in grounds)
            {
                double[] both = [Light(text), Light(ground)];
                double contrast = (both.Max() + 0.05) / (both.Min() + 0.05);
                Assert.True(contrast >= 4.5, $"{text.Color} on {ground.Color}: {contrast:0.0}");
            }
    }

    [Theory, InlineData(1400, 860), InlineData(1920, 1000), InlineData(1093, 534), InlineData(920, 520)]
    public Task The_window_is_grey_in_every_size(int width, int height) => PaintWindow.With("mud", (b, _) =>
    {
        b.Size(width, height);
        b.Window.Workspaces.Show(height); // as if it had been opened like this
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Objects[0].Id];
        b.Picture($"window-{width}x{height}-select");
        b.Key(Key.T);
        b.Picture($"window-{width}x{height}-paint");
        Assert.Equal(Colours.Raised, b.Get<SlowWork>("Slow").Background);
        foreach (var area in b.Window.GetVisualDescendants().OfType<Border>().Where(a => a.Bounds.Width * a.Bounds.Height > 10_000))
            if (area.Background is ISolidColorBrush { Color: { A: 255 } colour })
                Assert.True(colour.R == colour.G && colour.G == colour.B, $"{area.Name} is {colour}");
        return Task.CompletedTask;
    });
}
