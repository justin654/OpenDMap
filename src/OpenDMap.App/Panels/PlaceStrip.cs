using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the next click or drag on the map places: a single thing, a foliage scatter mix, a prefab, or an autotiling kit.</summary>
public sealed class PlaceStrip : StackPanel
{
    private readonly ThumbnailBox picture = new(28);
    private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 164, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button mixButton = ToolBtn(null, "Inspect or remove individual objects in the scatter mix");
    private readonly NumberRow number = new("Number", new("ExitNumber", 72) { Minimum = 0, Maximum = int.MaxValue }, withSlider: false) { Margin = new(8, 0, 0, 0) };
    private readonly Border shapePart;
    private readonly NumberRow scatterSize = new("Size", new("ScatterSizeBox", 56) { Minimum = 1, Maximum = 30 }, withSlider: false) { IsVisible = false };
    private readonly NumberRow scatterSpacing = new("Spacing", new("ScatterSpacingBox", 56) { Minimum = 1, Maximum = 20 }, withSlider: false) { IsVisible = false };
    private readonly Button addFamilyButton = ToolBtn("+ Family", "Add matching sibling variants from the library into this scatter mix");
    private readonly Button clearMixButton = ToolBtn("Clear mix", null);
    private readonly Button editButton = ToolBtn("Edit…", null);
    private (LibraryItem? Item, Thumbnails? From) shown;
    private Thumbnails? currentPictures;
    private PlaceTool? tool;
    private bool filling;

    public PlaceStrip()
    {
        (Orientation, Spacing) = (Orientation.Horizontal, 8);
        var shapeRow = new StackPanel { Orientation = Orientation.Horizontal };
        shapeRow.Children.AddRange(Shapes.Select(s => s.Button));
        shapePart = new() { Classes = { "segments" }, Child = shapeRow, IsVisible = false };
        Scatter = new() { Name = "ScatterToggle", Content = "Scatter", Classes = { "tool" }, IsVisible = false };
        Blocks = new() { Name = "PresetBlocks", Content = "Block", VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        Children.AddRange([picture, name, mixButton, number, shapePart, Scatter, scatterSize, scatterSpacing, Blocks, addFamilyButton, clearMixButton, editButton]);
        WireNumber(number, v => NumberChanged?.Invoke(v));
        WireNumber(scatterSize, v => ApplyToTool(t => t.ScatterSize = v));
        WireNumber(scatterSpacing, v => ApplyToTool(t => t.ScatterSpacing = v));
        Blocks.IsCheckedChanged += (_, _) => ApplyToTool(t => t.Blocks = Blocks.IsChecked == true);
        mixButton.Click += (_, _) => ShowMixFlyout();
        addFamilyButton.Click += (_, _) => ScatterFamilyWanted?.Invoke();
        clearMixButton.Click += (_, _) => ApplyToTool(t => t.ClearScatterPool());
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
    public event Action<int>? NumberChanged;
    public event Action? Changed, EditWanted, ScatterFamilyWanted, Entered;

    public void Choose(KitShape shape) { Settings.KitShape = shape; tool?.Shape = shape; ShowShapes(); Changed?.Invoke(); }
    public void ToggleScatter() { if (tool is not { CanScatter: true }) return; Scatter.IsChecked = tool.Scatter = !tool.Scatter; Changed?.Invoke(); }
    public void ChangeScatterSize(int delta) { if (tool is null) return; scatterSize.Value = tool.ScatterSize = Math.Clamp(tool.ScatterSize + delta, 1, 30); Changed?.Invoke(); }

    public void Show(PlaceTool placeTool, Thumbnails? pictures)
    {
        (tool, currentPictures) = (placeTool, pictures);
        var (thing, preset) = (placeTool.Thing, placeTool.Preset);
        var item = preset is not null ? LibraryItem.OfPreset(preset) : thing is not null ? LibraryItem.Of(thing) : null;
        int mixCount = placeTool.EffectiveScatterPool.Length;
        (name.Text, mixButton.Content) = (item?.Title, $"{mixCount} in mix ▾");
        ToolTip.SetTip(name, item?.Title);
        UpdateVisibility(placeTool, thing, preset, item, mixCount);
        filling = true;
        (number.Value, Scatter.IsChecked, scatterSize.Value, scatterSpacing.Value) = ((thing as Exit)?.Number, placeTool.IsScattering, placeTool.ScatterSize, placeTool.ScatterSpacing);
        if (preset is not null) placeTool.Shape = Settings.KitShape;
        if (preset is not null || placeTool.IsScattering) Blocks.IsChecked = placeTool.Blocks;
        ShowShapes();
        filling = false;
        if (shown == (item, pictures)) return;
        shown = (item, pictures);
        picture.Show(pictures, item);
    }

    private void UpdateVisibility(PlaceTool placeTool, MapThing? thing, Preset? preset, LibraryItem? item, int mixCount)
    {
        bool scattering = placeTool.IsScattering;
        (picture.IsVisible, number.IsVisible, shapePart.IsVisible) = (thing is not Exit && item is not null, thing is Exit, preset is { Kind: PresetKind.Kit });
        (Scatter.IsVisible, mixButton.IsVisible, scatterSize.IsVisible, scatterSpacing.IsVisible) = (placeTool.CanScatter, scattering && mixCount > 1, scattering, scattering);
        (addFamilyButton.IsVisible, clearMixButton.IsVisible) = (scattering && placeTool.Own is null && item is not null, scattering && !placeTool.ScatterPool.IsEmpty);
        (Blocks.IsVisible, editButton.IsVisible) = (preset is not null || scattering, preset is not null);
    }

    private void ShowMixFlyout()
    {
        if (tool is not { EffectiveScatterPool.Length: > 1 } active) return;
        var list = new StackPanel { Spacing = 4, MinWidth = 220 };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = new ScrollViewer { MaxHeight = 280, Content = list } };
        void Rebuild()
        {
            list.Children.Clear();
            var pool = active.EffectiveScatterPool;
            foreach (var obj in pool)
            {
                var rowItem = LibraryItem.Of(obj);
                var thumb = new ThumbnailBox(26);
                thumb.Show(currentPictures, rowItem);
                var remove = new Button { Content = "✕", Classes = { "tool" }, IsEnabled = pool.Length > 1, VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = "Remove from scatter mix" };
                remove.Click += (_, _) => { if (!active.RemoveFromScatterPool(obj)) return; Changed?.Invoke(); if (active.EffectiveScatterPool.Length <= 1) flyout.Hide(); else Rebuild(); };
                DockPanel.SetDock(thumb, Dock.Left);
                DockPanel.SetDock(remove, Dock.Right);
                list.Children.Add(new DockPanel { Children = { thumb, remove, new TextBlock { Text = rowItem?.Title ?? StepName.NameOf(obj), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(8, 0) } } });
            }
        }
        Rebuild();
        flyout.ShowAt(mixButton);
    }

    private void WireNumber(NumberRow row, Action<int> apply) { row.Box.ValueChanged += (_, _) => { if (!filling && row.Value is { } v) apply(v); }; row.Entered += () => Entered?.Invoke(); }
    private void ApplyToTool(Action<PlaceTool> apply) { if (filling || tool is null) return; apply(tool); Changed?.Invoke(); }
    private void ShowShapes() { foreach (var (button, shape) in Shapes) button.IsChecked = shape == Settings.KitShape; }
    private static Button ToolBtn(string? content, string? tip) => new() { Content = content, Classes = { "tool" }, IsVisible = false, [ToolTip.TipProperty] = tip };
}
