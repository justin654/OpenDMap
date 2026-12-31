using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>The strip with the options of the paint tool.</summary>
public sealed class PaintStripTests
{
    [Fact]
    public Task Every_new_act_has_a_control_a_key_and_a_tip() => With("blend", async (b, _) =>
    {
        (string Name, string Key)[] wanted = [("Paint", "T"), ("Import pictures", "Ctrl+P"), ("Add background", "Ctrl+B"),
            ("History", "Ctrl+H"), ("Block where there is no ground", "Ctrl+K"), ("Export for a server", "Ctrl+Shift+E")];
        var tips = b.Window.Acts.Select(a => a.Tip()).ToHashSet();
        Assert.All(wanted, w => Assert.Contains($"{w.Name}  {w.Key}", tips));
        Assert.Equal("Paint  T", ToolTip.GetTip(b.Get<Control>("PaintButton")));
        Assert.Equal("Add background  Ctrl+B", ToolTip.GetTip(b.Get<Control>("AddBackground")));
        foreach (var (name, key) in wanted)
        {
            var act = b.Window.Acts.First(a => a.Name == name);
            var (menu, sub) = Menus.Find(Menus.TextOf(act));
            await b.OpenMenu(menu);
            if (sub is not null)
            {
                Hand.Click(b.Window, b.Entry(sub));
                await Until(() => b.Entries.Any(e => ((string)e.Header!).TrimEnd('…') == name), sub);
            }
            Assert.Equal(KeyGesture.Parse(key), b.Entries.Single(e => ((string)e.Header!).TrimEnd('…') == name).InputGesture);
            b.Key(Key.Escape);
            await Until(() => b.Entries.Length == 0, "the menu to go");
        }

        b.Key(Key.T);
        Same("PaintBrush", "Brush  1");
        Same("PaintFine", "Fine  5");
        b.Key(Key.D4);
        b.Drag(b.At(4, 12), b.At(7, 15));
        Assert.True(Tool(b).Pick?.FromMap);
        Same("PaintStamp", "Stamp  4");
        Same("StampGround", "Ground  5");
        Same("StampThings", "Things  7");
        b.Key(Key.D6);
        Assert.False(Tool(b).WithCells);
        NoKeyTwice();
        b.Key(Key.D1);
        NoKeyTwice();
        b.Key(Key.E);
        NoKeyTwice();

        void Same(string control, string tip) => Assert.Equal(tip, ToolTip.GetTip(b.Get<Control>(control)));
        void NoKeyTwice()
        {
            var keys = b.Window.Acts.Where(a => a.WhyNot() != "").SelectMany(a => a.Keys).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }
    });

    /// <summary>All that is seen lies between the tool and Undo, nothing lies over anything else, and no word or number is cut.</summary>
    private static void AssertFits(WindowFixture b, string name)
    {
        var strip = b.Get<ToolStrip>(name);
        double width = b.Get<Control>("ToolOptions").Bounds.Width;
        strip.UpdateLayout();
        var parts = strip.GetLogicalChildren().OfType<Control>().Where(c => c.IsVisible).ToArray();
        double end = 0;
        foreach (var part in parts)
        {
            double left = part.TranslatePoint(default, strip)!.Value.X;
            Assert.True(left >= end, $"{part.Name} lies over the one before");
            end = left + part.Bounds.Width;
        }
        Assert.True(end <= width, $"{end} is more than {width}");
        AssertWhole(strip);
    }

    private static void AssertWhole(Control all)
    {
        foreach (var text in all.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }))
        {
            Assert.True(text.DesiredSize.Width <= text.Bounds.Width + text.Margin.Left + text.Margin.Right + 0.6, "cut: " + text.Text);
            var free = new TextBlock
            {
                Text = text.Text, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily,
            };
            free.Measure(Avalonia.Size.Infinity);
            Assert.True(text.TextWrapping != default || free.DesiredSize.Width <= text.Bounds.Width + 0.6, "cut: " + text.Text);
        }
        foreach (var number in all.GetVisualDescendants().OfType<TextPresenter>().Where(t => t.IsEffectivelyVisible))
        {
            double room = number.FindAncestorOfType<ScrollContentPresenter>()!.Bounds.Width;
            Assert.True(number.TextLayout.Width <= room + 0.6, "cut: " + number.Text);
        }
    }

    [Theory, InlineData(920), InlineData(1093), InlineData(1400)]
    public Task Every_state_of_the_strip_fits(int width) => With("blend", (b, _) =>
    {
        b.Size(width);
        b.Key(Key.T);
        foreach (string box in (string[])["PaintSoft", "PaintStrength", "PaintTolerance"])
            b.Get<NumericUpDown>(box).Value = 100;
        b.Get<NumericUpDown>("PaintSize").Value = 50;
        Look("brush-corners", "PaintBrush Swatch PaintSize PaintSoft PaintStrength PaintSquares PaintFine");
        Assert.False(b.Get<NumericUpDown>("PaintSoft").IsEffectivelyEnabled);
        Assert.Equal("Only with Fine", ToolTip.GetTip((Control)b.Get<NumericUpDown>("PaintStrength").Parent!));
        b.Key(Key.D5);
        Assert.True(b.Get<NumericUpDown>("PaintSoft").IsEffectivelyEnabled);
        Look("brush-fine", "Swatch PaintSize PaintSoft PaintStrength PaintSquares PaintFine");
        b.Click(Near(b, -4, -4), keys: Alt);
        Look("brush-taken", "Swatch PaintSize PaintSoft PaintStrength PaintSquares PaintFine");
        b.Key(Key.D2);
        Look("area", "Swatch PaintSoft PaintStrength PaintSquares PaintFine");
        b.Key(Key.D3);
        Look("fill", "Swatch PaintTolerance PaintStrength PaintSquares PaintFine");
        b.Key(Key.D1);
        b.Key(Key.D6);
        Look("brush-squares", "Swatch PaintSize PaintStrength PaintSquares PaintFine");
        b.Key(Key.D6);
        Look("brush-soft-again", "Swatch PaintSize PaintSoft PaintStrength PaintSquares PaintFine");
        b.Key(Key.D6);
        b.Key(Key.D5);
        Assert.False(b.Get<CheckBox>("PaintSquares").IsEffectivelyEnabled);
        Look("corners-squares", "Swatch PaintSize PaintSoft PaintStrength PaintSquares PaintFine");
        b.Key(Key.D5);
        b.Key(Key.D4);
        Look("stamp-empty", "Swatch PaintSoft");
        b.Drag(Near(b, -4, -4), Near(b, -2, -2));
        Look("stamp-map", "Swatch PaintSoft StampGround StampCells StampThings");
        b.Key(Key.B);
        AssertFits(b, "CellOptions");
        Assert.Single(Sliders("CellOptions"));
        return Task.CompletedTask;

        void Look(string name, string seen)
        {
            b.Picture($"strip-{width}-{name}");
            AssertFits(b, "PaintOptions");
            int numbers = seen.Split(' ').Count(n => b.Get<Control>(n) is NumberBox);
            if (width > 920) // where it is narrow, the last one may be a number only
                Assert.InRange(Sliders("PaintOptions").Count(), width > 1093 ? numbers : numbers - 1, numbers);
            string[] all = ["Swatch", "PaintSize", "PaintSoft", "PaintStrength", "PaintTolerance", "PaintSquares", "PaintFine",
                "StampGround", "StampCells", "StampThings"];
            Assert.Equal(all.Where(seen.Split(' ').Contains), all.Where(n => b.Get<Control>(n).IsEffectivelyVisible));
        }
        IEnumerable<Slider> Sliders(string strip) => b.Get<ToolStrip>(strip).GetVisualDescendants().OfType<Slider>()
            .Where(s => s.IsEffectivelyVisible);
    });

    [Fact]
    public Task The_first_number_stays_where_it_is() => With("mud", async (b, _) =>
    {
        b.Key(Key.T);
        var places = new HashSet<double>();
        foreach (var key in (Key[])[Key.D1, Key.D2, Key.D3, Key.D4, Key.D1])
        {
            b.Key(key);
            Note("PaintSize", "PaintSoft", "PaintTolerance");
        }
        await b.Texture("Original");
        Note("PaintSize");
        Assert.Single(places);

        void Note(params string[] boxes)
        {
            b.Window.UpdateLayout();
            var first = boxes.Select(b.Get<Control>).Where(c => c.IsEffectivelyVisible)
                .Min(c => ((Control)c.Parent!).TranslatePoint(default, b.Window)!.Value.X);
            places.Add(first);
        }
    });

    [Fact]
    public Task A_stamp_says_what_it_is() => With("mud", async (b, _) =>
    {
        b.Key(Key.T);
        b.Key(Key.D4);
        Assert.Equal("No piece", ToolTip.GetTip(b.Get<Control>("Swatch")));
        Assert.Empty(Browser.Chosen(b.Get<TexturePanel>("Textures")));
        b.Drag(b.At(4, 4), b.At(6, 7));
        await b.Ready();
        Assert.Equal("3 × 4 cells", ToolTip.GetTip(b.Get<Control>("Swatch")));
        Assert.Empty(Browser.Chosen(b.Get<TexturePanel>("Textures")));
        await Import(b, "Stamp", Picture(b, "well", 32, 32, (_, _) => 0xFF228833));
        Assert.Equal("well", ToolTip.GetTip(b.Get<Control>("Swatch")));
        b.Picture("strip-stamp-own");
    });

    [Fact]
    public Task On_a_ground_of_pieces_there_is_no_fine_and_the_words_fit_too() => With("mud", async (b, _) =>
    {
        b.Size(920);
        b.Key(Key.T);
        Assert.False(b.Get<Control>("PaintFine").IsEffectivelyVisible);
        Assert.True(b.Get<NumericUpDown>("PaintSoft").IsEffectivelyEnabled);
        b.Click(Near(b, -4, -4), keys: Alt);
        Assert.Equal("From here", ToolTip.GetTip(b.Get<Control>("Swatch")));
        AssertFits(b, "PaintOptions");
        await b.Texture("Original");
        Assert.Equal("Original", ToolTip.GetTip(b.Get<Control>("Swatch")));
        b.Size(920, 520);
        b.Window.Area.Change(layout => layout.SetSize(PanelSide.Right, 0, PanelLimits.LeastSide));
        b.Window.UpdateLayout();
        b.Picture("layers-narrow");
        var layers = b.Get<LayerPanel>("LayerPanel");
        Assert.InRange(layers.Bounds.Width, 200, PanelLimits.LeastSide);
        AssertWhole(layers);
    });

    [Fact]
    public Task The_brackets_change_size_and_soft_edge() => With("mud", (b, _) =>
    {
        b.Key(Key.T);
        b.Key(Key.OemCloseBrackets);
        Assert.Equal(6, Tool(b).Size);
        b.Key(Key.OemOpenBrackets);
        b.Key(Key.OemOpenBrackets);
        Assert.Equal(4, Tool(b).Size);
        b.Key(Key.OemCloseBrackets, Shift);
        Assert.Equal((4, 60), (Tool(b).Size, Tool(b).Soft));
        b.Key(Key.D4);
        b.Key(Key.OemCloseBrackets, Shift);
        b.Key(Key.OemCloseBrackets);
        Assert.Equal((4, 60, 10), (Tool(b).Size, Tool(b).Soft, Tool(b).StampSoft));
        // the cells have a size of their own
        b.Key(Key.B);
        b.Key(Key.OemCloseBrackets);
        Assert.Equal((2, 4), (b.Map.Tools.Cells.Size, Tool(b).Size));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_tip_leaves_its_button_free() => With("mud", (b, _) =>
    {
        b.Key(Key.H);
        string[] all = ["WholeButton", "TrueSizeButton", "InButton", "UndoButton", "MoveWhole", "MoveButton", "ExitButton"];
        foreach (string name in all)
        {
            var button = b.Get<Button>(name);
            b.Move(button.TranslatePoint(new(10, 10), b.Window)!.Value);
            ToolTip.SetIsOpen(button, true);
            Dispatcher.UIThread.RunJobs();
            var tip = b.Window.GetVisualDescendants().OfType<OverlayPopupHost>().Single();
            var place = new Rect(button.TranslatePoint(default, b.Window)!.Value, button.Bounds.Size);
            Assert.False(tip.Bounds.Intersects(place), $"{tip.Bounds} lies over {name}");
            ToolTip.SetIsOpen(button, false);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_strip_is_as_it_was_the_next_time() => Headless.Run(async () =>
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        using var folder = new TestFolder();
        for (int time = 0; time < 2; time++)
        {
            using var b = new WindowFixture(client.Folder, folder.Path, realDialogs: true);
            await b.Open("blend");
            b.Key(Key.T);
            if (time == 0)
            {
                b.Get<NumericUpDown>("PaintSize").Value = 7;
                b.Key(Key.D5);
                b.Get<NumericUpDown>("PaintStrength").Value = 60;
                b.Key(Key.D2);
            }
            Assert.Equal((PaintShape.Area, 7, 60, true), (Tool(b).Shape, Tool(b).Size, Tool(b).Strength, Tool(b).Fine));
            Assert.True(b.Get<ToggleButton>("PaintArea").IsChecked);
            await b.Close();
        }
    });
}
