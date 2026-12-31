using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the next click or drag on the map places: a single thing, a foliage scatter mix, a prefab, or an autotiling kit.</summary>
public sealed class PlaceStrip : StackPanel
{
    private readonly ThumbnailBox picture = new(28);
    private readonly TextBlock name = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 164,
        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
    };
    private readonly Button mixButton = new()
    {
        Classes = { "tool" },
        IsVisible = false,
        [ToolTip.TipProperty] = "Inspect or remove individual objects in the scatter mix",
    };
    private readonly NumberRow number = new("Number", new("ExitNumber", 72) { Minimum = 0, Maximum = int.MaxValue }, withSlider: false)
        { Margin = new(8, 0, 0, 0) };
    private readonly Border shapePart;
    private readonly NumberRow scatterSize = new("Size", new("ScatterSizeBox", 56) { Minimum = 1, Maximum = 30 }, withSlider: false);
    private readonly NumberRow scatterSpacing = new("Spacing", new("ScatterSpacingBox", 56) { Minimum = 1, Maximum = 20 }, withSlider: false);
    private readonly Button addFamilyButton = new()
    {
        Content = "+ Family",
        Classes = { "tool" },
        IsVisible = false,
        [ToolTip.TipProperty] = "Add matching sibling variants from the library into this scatter mix",
    };
    private readonly Button clearMixButton = new() { Content = "Clear mix", Classes = { "tool" }, IsVisible = false };
    private readonly Button editButton = new() { Content = "Edit…", Classes = { "tool" }, IsVisible = false };
    private (LibraryItem? Item, Thumbnails? From) shown;
    private Thumbnails? currentPictures;
    private PlaceTool? tool;
    private bool filling;

    public PlaceStrip()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        var shapeRow = new StackPanel { Orientation = Orientation.Horizontal };
        shapeRow.Children.AddRange(Shapes.Select(s => s.Button));
        shapePart = new() { Classes = { "segments" }, Child = shapeRow, IsVisible = false };
        Scatter = new() { Name = "ScatterToggle", Content = "Scatter", Classes = { "tool" }, IsVisible = false };
        Blocks = new() { Name = "PresetBlocks", Content = "Block", VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        scatterSize.IsVisible = scatterSpacing.IsVisible = false;
        Children.AddRange([picture, name, mixButton, number, shapePart, Scatter, scatterSize, scatterSpacing, Blocks, addFamilyButton, clearMixButton, editButton]);

        number.Box.ValueChanged += (_, _) =>
        {
            if (!filling && number.Value is { } typed)
                NumberChanged?.Invoke(typed);
        };
        number.Entered += () => Entered?.Invoke();

        scatterSize.Box.ValueChanged += (_, _) =>
        {
            if (!filling && tool is not null && scatterSize.Value is { } sz)
            {
                tool.ScatterSize = sz;
                Changed?.Invoke();
            }
        };
        scatterSize.Entered += () => Entered?.Invoke();

        scatterSpacing.Box.ValueChanged += (_, _) =>
        {
            if (!filling && tool is not null && scatterSpacing.Value is { } sp)
            {
                tool.ScatterSpacing = sp;
                Changed?.Invoke();
            }
        };
        scatterSpacing.Entered += () => Entered?.Invoke();

        Blocks.IsCheckedChanged += (_, _) =>
        {
            if (filling || tool is null)
                return;
            tool.Blocks = Blocks.IsChecked == true;
            Changed?.Invoke();
        };
        mixButton.Click += (_, _) => ShowMixFlyout();
        addFamilyButton.Click += (_, _) => ScatterFamilyWanted?.Invoke();
        clearMixButton.Click += (_, _) =>
        {
            if (tool is null)
                return;
            tool.ClearScatterPool();
            Changed?.Invoke();
        };
        editButton.Click += (_, _) => EditWanted?.Invoke();
    }

    public (ToggleButton Button, KitShape Shape)[] Shapes { get; } =
    [
        (new() { Name = "KitLine", Content = "Line", Classes = { "tool" } }, KitShape.Line),
        (new() { Name = "KitPath", Content = "Path", Classes = { "tool" } }, KitShape.Path),
        (new() { Name = "KitRoom", Content = "Room", Classes = { "tool" } }, KitShape.Room),
    ];

    public ToggleButton Scatter { get; }
    public CheckBox Blocks { get; }
    internal Button MixButton => mixButton;
    internal Button AddFamilyButton => addFamilyButton;
    public Settings Settings { get; set; } = new();

    /// <summary>Of the exit in the hand.</summary>
    public event Action<int>? NumberChanged;
    /// <summary>A shape, scatter option, or tick changed.</summary>
    public event Action? Changed;
    /// <summary>The preset in hand should open in PresetDialog.</summary>
    public event Action? EditWanted;
    /// <summary>Add sibling variants of the current scatter item into the scatter pool.</summary>
    public event Action? ScatterFamilyWanted;
    /// <summary>The number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    public void Choose(KitShape shape)
    {
        Settings.KitShape = shape;
        if (tool is not null)
            tool.Shape = shape;
        ShowShapes();
        Changed?.Invoke();
    }

    public void ToggleScatter()
    {
        if (tool is null || !tool.CanScatter)
            return;
        tool.Scatter = !tool.Scatter;
        Scatter.IsChecked = tool.Scatter;
        Changed?.Invoke();
    }

    public void ChangeScatterSize(int delta)
    {
        if (tool is null)
            return;
        tool.ScatterSize = Math.Clamp(tool.ScatterSize + delta, 1, 30);
        scatterSize.Value = tool.ScatterSize;
        Changed?.Invoke();
    }

    public void Show(PlaceTool placeTool, Thumbnails? pictures)
    {
        tool = placeTool;
        currentPictures = pictures;
        var thing = placeTool.Thing;
        var preset = placeTool.Preset;
        var item = preset is not null ? LibraryItem.OfPreset(preset) : thing is not null ? LibraryItem.Of(thing) : null;
        int mixCount = placeTool.EffectiveScatterPool.Length;

        name.Text = item?.Title;
        ToolTip.SetTip(name, item?.Title);
        mixButton.Content = $"{mixCount} in mix ▾";
        picture.IsVisible = thing is not Exit && item is not null;
        number.IsVisible = thing is Exit;
        shapePart.IsVisible = preset is { Kind: PresetKind.Kit };

        bool canScatter = placeTool.CanScatter;
        bool scattering = placeTool.IsScattering;
        mixButton.IsVisible = scattering && mixCount > 1;
        Scatter.IsVisible = canScatter;
        scatterSize.IsVisible = scattering;
        scatterSpacing.IsVisible = scattering;
        addFamilyButton.IsVisible = scattering && placeTool.Own is null && item is not null;
        clearMixButton.IsVisible = scattering && !placeTool.ScatterPool.IsEmpty;
        Blocks.IsVisible = preset is not null || scattering;
        editButton.IsVisible = preset is not null;

        filling = true;
        number.Value = (thing as Exit)?.Number;
        Scatter.IsChecked = scattering;
        scatterSize.Value = placeTool.ScatterSize;
        scatterSpacing.Value = placeTool.ScatterSpacing;
        if (preset is not null)
            placeTool.Shape = Settings.KitShape;
        if (preset is not null || scattering)
            Blocks.IsChecked = placeTool.Blocks;
        ShowShapes();
        filling = false;

        if (shown == (item, pictures))
            return;
        shown = (item, pictures);
        picture.Show(pictures, item);
    }

    private void ShowMixFlyout()
    {
        if (tool is null || tool.EffectiveScatterPool.Length <= 1)
            return;

        var list = new StackPanel { Spacing = 4, MinWidth = 220 };
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = new ScrollViewer { MaxHeight = 280, Content = list },
        };

        void RebuildRows()
        {
            list.Children.Clear();
            var pool = tool.EffectiveScatterPool;
            foreach (var obj in pool)
            {
                var rowItem = LibraryItem.Of(obj);
                var thumb = new ThumbnailBox(26);
                thumb.Show(currentPictures, rowItem);

                var label = new TextBlock
                {
                    Text = rowItem?.Title ?? StepName.NameOf(obj),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                    Margin = new(8, 0),
                };

                var remove = new Button
                {
                    Content = "✕",
                    Classes = { "tool" },
                    IsEnabled = pool.Length > 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    [ToolTip.TipProperty] = "Remove from scatter mix",
                };
                var captured = obj;
                remove.Click += (_, _) =>
                {
                    if (!tool.RemoveFromScatterPool(captured))
                        return;
                    Changed?.Invoke();
                    if (tool.EffectiveScatterPool.Length <= 1)
                        flyout.Hide();
                    else
                        RebuildRows();
                };

                DockPanel.SetDock(thumb, Dock.Left);
                DockPanel.SetDock(remove, Dock.Right);
                list.Children.Add(new DockPanel { Children = { thumb, remove, label } });
            }
        }

        RebuildRows();
        flyout.ShowAt(mixButton);
    }

    private void ShowShapes()
    {
        foreach (var (button, shape) in Shapes)
            button.IsChecked = shape == Settings.KitShape;
    }
}
