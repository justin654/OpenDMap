using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <param name="Colour">With its alpha.</param>
internal sealed record WaterLook(PaintSource Look, string Name, uint Colour);

/// <summary>What the water in the hand looks like, and the background that moves behind all water of the map.</summary>
/// <param name="Usual">The colour of its picture, as <see cref="GroundPixels.ColourOf"/>.</param>
/// <param name="Name">Of its picture.</param>
/// <param name="Still">Why the drift can't be changed.</param>
/// <param name="All">The water of the map, and the one in the hand.</param>
/// <param name="Hand">Its place in <paramref name="All"/>.</param>
internal sealed record WaterView(PaintSource Look, uint Usual, string Name, MapLayer? Layer, PieceGround? Behind, string? Still,
    ImmutableArray<WaterLook> All, int Hand)
{
    public uint Colour => Look.Tint != 0 ? Look.Tint : Usual;
}

/// <summary>The foot of <see cref="LayerPanel"/> while the water is in the hand.</summary>
internal sealed class WaterNumbers : Border
{
    /// <summary>In percent. Below this nobody would find it again.</summary>
    private const int LeastOpacity = 5;

    private readonly ColourPicker picker = new();
    private readonly Border chip = new() { Width = 28, Height = 16, CornerRadius = new(3) };
    private readonly ThumbnailBox picture = new(28, full: true) { Height = 16 };
    private readonly WrapPanel looks = new();
    private readonly NumberRow opacity;
    private readonly NumberPairs pairs = new();
    private readonly NumberRow across, down;
    private readonly TextBlock still = new() { Name = "WaterStill", VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Ends the change of <see cref="opacity"/>.</summary>
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private WaterView? shown;
    private (string? Path, Thumbnails? From) pictured;
    private bool filling;

    public WaterNumbers()
    {
        opacity = new("Opacity", new("WaterOpacity", 50) { Minimum = LeastOpacity, Maximum = 100 }, withSlider: true) { NameWidth = 46 };
        opacity.Box.Unit = "%";
        (across, down, var drift) = pairs.Add("WaterDrift", "Drift", ChangeDrift);
        Grid.SetColumn(still, 1);
        Grid.SetColumnSpan(still, 2);
        drift.Children.Add(still);
        Colour = Button("WaterColour", "Colour", chip);
        Picture = Button("WaterPicture", "Picture", picture);
        Colour.Classes.Add("small");
        Picture.Classes.Add("small");
        Colour.Flyout = new Flyout { Content = picker, Placement = PlacementMode.LeftEdgeAlignedTop };
        Colour.Flyout.Opened += (_, _) => picker.Show(shown!.Colour & 0xFFFFFF, shown.Usual & 0xFFFFFF);
        Colour.Flyout.Closed += (_, _) => Done?.Invoke();
        New.Click += (_, _) =>
        {
            Finish();
            NewWanted?.Invoke();
        };
        looks.Children.Add(New);
        Classes.Add("foot");
        Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                looks,
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 2,
                    Children = { Named("Colour", Colour), Named("Picture", Picture), Stochastic } },
                opacity, drift, Take,
            },
        };
        Join();
    }

    public Button New { get; } = LayerPanel.IconButton("NewWater", "New water", Icons.Plus);
    public Button Colour { get; }
    /// <summary>Opens the list of pictures.</summary>
    public Button Picture { get; }
    public CheckBox Stochastic { get; } = new()
    {
        Name = "WaterStochastic", Content = "Stochastic", Focusable = false, VerticalAlignment = VerticalAlignment.Center,
    };
    /// <summary>Hidden if the map has none.</summary>
    public Button Take { get; } = new() { Name = "TakeWater", Content = "Take map's water", Height = 24, Padding = new(10, 1),
        Focusable = false, IsVisible = false };

    /// <summary>The name of the step, and the look. It comes many times in a drag, and then <see cref="Done"/>.</summary>
    public event Action<string, PaintSource>? LookChanged;
    public event Action? Done;
    public event Action<bool>? StochasticChanged;
    /// <summary>Another water of the map is wanted in the hand.</summary>
    public event Action<PaintSource>? Chosen;
    public event Action? NewWanted;
    /// <summary>Across and down. A moment after the last number.</summary>
    public event Action<int, int>? DriftChanged;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    public void Show(WaterView now, Thumbnails? pictures)
    {
        shown = now;
        filling = true;
        opacity.Usual = PercentOf(now.Usual);
        opacity.Value = PercentOf(now.Colour);
        Stochastic.IsVisible = now.Look.CanStochastic;
        Stochastic.IsChecked = now.Look.Stochastic;
        filling = false;
        ShowLooks(now);
        chip.Background = new SolidColorBrush(0xFF000000 | now.Colour);
        BackgroundNumbers.ShowDrift(pairs, across, down, now.Layer, now.Behind, now.Still);
        still.Text = now.Still;
        across.IsVisible = down.IsVisible = now.Still is null;
        ToolTip.SetTip(Picture, now.Name);
        var wanted = (Path: now.Look.Paths.FirstOrDefault(), pictures);
        if (wanted == pictured)
            return;
        pictured = wanted;
        picture.Show(wanted is ({ } path, { } from) ? stop => from.GetPicture(path, stop) : null);
    }

    private void ShowLooks(WaterView now)
    {
        var buttons = looks.Children;
        while (buttons.Count <= now.All.Length)
            buttons.Insert(buttons.Count - 1, LookButton(buttons.Count - 1));
        while (buttons.Count - 1 > now.All.Length)
            buttons.RemoveAt(buttons.Count - 2);
        foreach (var (i, look) in now.All.Index())
        {
            var button = (Button)buttons[i];
            var sample = (Border)button.Content!;
            sample.Background = new SolidColorBrush(0xFF000000 | look.Colour);
            sample.BorderBrush = i == now.Hand ? Colours.Accent : Colours.Edge;
            ToolTip.SetTip(button, look.Name);
        }
    }

    private Button LookButton(int number)
    {
        var button = Button($"WaterLook{number}", $"Water {number + 1}", new Border { Width = 24, Height = 18, CornerRadius = new(3),
            BorderThickness = new(2) });
        button.Classes.Add("small");
        button.Click += (_, _) =>
        {
            Finish();
            if (shown is { } now && number < now.All.Length)
                Chosen?.Invoke(now.All[number].Look);
        };
        return button;
    }

    public void OpenColours() => Colour.Flyout!.ShowAt(Colour);

    /// <summary>Makes a waiting change at once, such as before the map is saved.</summary>
    public void Finish()
    {
        pause.Stop();
        pairs.Finish();
        Done?.Invoke();
    }

    /// <summary>The map is gone.</summary>
    public void Forget()
    {
        pause.Stop();
        pairs.Forget();
        Colour.Flyout!.Hide();
    }

    private void Join()
    {
        ToolTip.SetTip(Stochastic, "Break up repeating 256px water grid with a seamless 1024×1024 variation tile");
        Stochastic.IsCheckedChanged += (_, _) =>
        {
            if (!filling)
                StochasticChanged?.Invoke(Stochastic.IsChecked == true);
        };
        picker.Changed += colour => Change("Water colour", shown!.Colour & 0xFF000000 | colour);
        opacity.Box.ValueChanged += (_, _) =>
        {
            if (filling || opacity.Value is not { } percent)
                return;
            uint alpha = percent == PercentOf(shown!.Usual) ? shown.Usual >> 24 : (uint)Math.Round(255 * percent / 100.0);
            Change("Water opacity", alpha << 24 | shown.Colour & 0xFFFFFF);
            pause.Stop();
            pause.Start();
        };
        pause.Tick += (_, _) =>
        {
            if (!opacity.IsHeld)
                Finish();
        };
        opacity.Box.LostFocus += (_, _) => ComeBack();
        pairs.Left += ComeBack;
        foreach (var done in (Action<Action>[])[a => opacity.Entered += a, a => pairs.Entered += a])
            done(() =>
            {
                Finish();
                Entered?.Invoke();
            });

        void ComeBack()
        {
            Finish();
            if (shown is not null)
                Show(shown, pictured.From);
        }
    }

    private void Change(string step, uint colour)
    {
        var look = shown!.Look with { Tint = colour == shown.Usual && !shown.Look.Paths.IsEmpty ? 0 : colour };
        var all = shown.All.SetItem(shown.Hand, shown.All[shown.Hand] with { Look = look, Colour = colour });
        Show(shown with { Look = look, All = all }, pictured.From);
        LookChanged?.Invoke(step, look);
    }

    /// <summary>Water that stands still isn't seen to be water, so one of the two is at least 1.</summary>
    private void ChangeDrift(int x, int y)
    {
        if (shown?.Behind is not { } now || (now.RollX, now.RollY) == (x, y))
            return;
        if ((x, y) == (0, 0))
            (x, y) = now.RollX != 0 ? (1, 0) : (0, 1);
        DriftChanged?.Invoke(x, y);
    }

    private static int PercentOf(uint colour) => (int)Math.Round((colour >> 24) / 2.55);

    private static Button Button(string name, string says, Control content)
    {
        var button = new Button { Name = name, Content = content, Classes = { "tool", "icon" }, Focusable = false };
        AutomationProperties.SetName(button, says);
        ToolTip.SetTip(button, says);
        return button;
    }

    private static StackPanel Named(string text, Button button) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new TextBlock { Classes = { "dim" }, Text = text, VerticalAlignment = VerticalAlignment.Center }, button,
        },
    };
}
