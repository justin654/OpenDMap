using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Creates or edits a multi-piece Prefab or an Autotile Wall / Fence / Floor Kit with an inline slot picker and live preview.</summary>
public sealed class PresetDialog : Dialog
{
    private enum SlotKind { AlongY, AlongX, CornerTop, CornerRight, CornerBottom, CornerLeft, Post, Floor1, Floor2 }

    private sealed class SlotView(Border card, ThumbnailBox thumb, TextBlock summary, Button clear)
    {
        public Border Card { get; } = card;
        public ThumbnailBox Thumb { get; } = thumb;
        public TextBlock Summary { get; } = summary;
        public Button Clear { get; } = clear;
        public PresetUnit? Unit { get; set; }
    }

    private static readonly SlotKind[] WallAndCornerSlots =
        [SlotKind.AlongY, SlotKind.AlongX, SlotKind.CornerTop, SlotKind.CornerRight, SlotKind.CornerBottom, SlotKind.CornerLeft];

    private readonly MapState? mapState;
    private readonly Placed[] selection;
    private readonly Thumbnails? pictures;
    private readonly Func<LibraryItem, Preset>? autoMatcher;
    private readonly GameFiles? files;
    private readonly Guid presetId;
    private readonly TextBox nameBox = new() { Name = "PresetNameBox", MaxLength = 80 };
    private readonly RadioButton kitChoice = new() { Name = "KitChoice", Content = "Autotile kit (walls / fences / floors)" },
        prefabChoice = new() { Name = "PrefabChoice", Content = "Prefab (whole group)" };
    private readonly CheckBox blocksBox = new() { Name = "PresetBlocksBox", Content = "Auto-block cells", IsChecked = true };
    private readonly NumberBox stepYBox = new("StepYBox", 54) { Minimum = 1, Maximum = 32, Value = 1 },
        stepXBox = new("StepXBox", 54) { Minimum = 1, Maximum = 32, Value = 1 },
        floorStepXBox = new("FloorStepXBox", 50) { Minimum = 1, Maximum = 32, Value = 1 },
        floorStepYBox = new("FloorStepYBox", 50) { Minimum = 1, Maximum = 32, Value = 1 };
    private readonly ThumbnailBox previewBox = new(216) { BorderBrush = Colours.Edge, BorderThickness = new(1) };
    private readonly TextBlock previewInfo = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private readonly Dictionary<SlotKind, SlotView> slots = [];
    private readonly TextBox pickerSearch = new() { Name = "PickerSearchBox", PlaceholderText = "Find piece" };
    private readonly ComboBox pickerGroup = new() { Name = "PickerGroupBox", ItemsSource = (string[])["All", "In this map", "Own"], SelectedIndex = 0, Width = 98 };
    private readonly ListBox pickerList = new() { Name = "PickerList", Margin = new(0, 6, 0, 0) };
    private readonly ScrollViewer kitArea;
    private readonly StackPanel prefabArea;
    private readonly TextBlock prefabSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button saveButton;
    private readonly LibraryItem[] allItems;

    private PresetUnit prefabUnit = PresetUnit.Empty;
    private SlotKind activeSlot = SlotKind.AlongY;
    private bool filling;

    public PresetDialog(Preset? existing, MapState? mapState, IEnumerable<Placed> selected, Library? library, Thumbnails? pictures,
        Func<LibraryItem, Preset>? autoMatcher = null, bool isNew = false, GameFiles? files = null)
        : base(existing is null || isNew ? "Make preset" : $"Edit {existing.Name}", "Cancel")
    {
        this.mapState = mapState;
        selection = [.. selected.Where(p => p.Thing is MapObject and not BackgroundObject)];
        (this.pictures, this.autoMatcher, this.files) = (pictures, autoMatcher, files);
        presetId = existing?.Id ?? Guid.NewGuid();
        if (existing is not null && files is not null)
            existing = AutoKitFinder.EnrichPreset(existing, files);

        (Width, Height, MinWidth, MinHeight) = (880, 620, 740, 480);
        var own = (mapState?.Own ?? []).Where(t => t.Kind == OwnKind.Object).Select(t => LibraryItem.Of(t.OnMap())!);
        var clientItems = library?.Find("").Where(i => i.Kind is LibraryKind.Picture or LibraryKind.Scene) ?? [];
        allItems = [.. own.Concat(clientItems).DistinctBy(ItemKey)];
        MapPicker.WithClear(pickerSearch);

        kitArea = BuildKitSlots();
        prefabArea = BuildPrefabPanel();
        var pickerArea = BuildPickerPanel();

        var topBar = new Grid
        {
            ColumnDefinitions = new("Auto,200,20,Auto,16,Auto,*"), Margin = new(0, 0, 0, 12),
            Children =
            {
                new TextBlock { Text = "Name", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) },
                Col(nameBox, 1), Col(kitChoice, 3), Col(prefabChoice, 5),
                Col(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { blocksBox } }, 6),
            },
        };
        AutomationProperties.SetName(nameBox, "Name");

        var leftPreview = new StackPanel { Width = 220, Margin = new(0, 0, 16, 0), Children = { Heading("Preview", first: true), previewBox, previewInfo } };
        if (selection.Length > 0)
        {
            var regrab = ButtonFor($"Grab {selection.Length} selected from map", GrabSelection);
            regrab.Margin = new(0, 10, 0, 0);
            leftPreview.Children.Add(regrab);
        }

        var body = new Grid { ColumnDefinitions = new("Auto,*,240"), Children = { leftPreview, Col(new Panel { Children = { kitArea, prefabArea } }, 1), Col(pickerArea, 2) } };
        DockPanel.SetDock(topBar, Dock.Top);
        Page = new DockPanel { Children = { topBar, body } };
        saveButton = Action("Save preset", SavePreset, enter: true);

        LoadInitial(existing);
        WireEvents();
        RefreshAll();
        Opened += (_, _) => nameBox.Focus();
    }

    private static T Col<T>(T control, int col) where T : Control { Grid.SetColumn(control, col); return control; }
    private static string ItemKey(LibraryItem i) => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}";

    private ScrollViewer BuildKitSlots()
    {
        var stack = new StackPanel { Spacing = 6, Margin = new(0, 0, 16, 0) };
        stack.Children.Add(Heading("Autotile slots (click a slot, then pick a piece at the right)", first: true));
        stack.Children.Add(WallRow(SlotKind.AlongY, "/ Wall (along Y)", stepYBox));
        stack.Children.Add(WallRow(SlotKind.AlongX, @"\ Wall (along X)", stepXBox));
        stack.Children.Add(Heading("Corners & posts (optional)"));

        var corners = new Grid { ColumnDefinitions = new("*,8,*"), RowDefinitions = new("Auto,6,Auto,6,Auto") };
        Place(corners, MakeSlotCard(SlotKind.CornerTop, "∧ Top"), 0, 0);
        Place(corners, MakeSlotCard(SlotKind.CornerRight, "> Right"), 2, 0);
        Place(corners, MakeSlotCard(SlotKind.CornerLeft, "< Left"), 0, 2);
        Place(corners, MakeSlotCard(SlotKind.CornerBottom, "∨ Bottom"), 2, 2);
        Place(corners, MakeSlotCard(SlotKind.Post, "Post / End"), 0, 4, span: 3);
        stack.Children.Add(corners);

        stack.Children.Add(Heading("Floor fill (optional — 2 tiles make a checkerboard)"));
        var floors = new Grid { ColumnDefinitions = new("*,8,*") };
        Place(floors, MakeSlotCard(SlotKind.Floor1, "Floor 1"), 0, 0);
        Place(floors, MakeSlotCard(SlotKind.Floor2, "Floor 2"), 2, 0);
        stack.Children.Add(floors);

        AutomationProperties.SetName(floorStepXBox, "Floor step X");
        AutomationProperties.SetName(floorStepYBox, "Floor step Y");
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(0, 2, 0, 0),
            Children =
            {
                new TextBlock { Classes = { "dim" }, Text = "Floor step (cells):", VerticalAlignment = VerticalAlignment.Center },
                floorStepXBox,
                new TextBlock { Classes = { "dim" }, Text = "×", VerticalAlignment = VerticalAlignment.Center },
                floorStepYBox,
            },
        });
        return new ScrollViewer { Content = stack };

        static void Place(Grid grid, Control child, int col, int row, int span = 1)
        {
            Grid.SetColumn(child, col); Grid.SetRow(child, row);
            if (span > 1) Grid.SetColumnSpan(child, span);
            grid.Children.Add(child);
        }
    }

    private DockPanel WallRow(SlotKind kind, string label, NumberBox stepBox)
    {
        AutomationProperties.SetName(stepBox, label + " step");
        var stepPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Classes = { "dim" }, Text = "Step", VerticalAlignment = VerticalAlignment.Center }, stepBox },
        };
        DockPanel.SetDock(stepPanel, Dock.Right);
        return new DockPanel { Children = { stepPanel, MakeSlotCard(kind, label) } };
    }

    private Border MakeSlotCard(SlotKind kind, string label)
    {
        var thumb = new ThumbnailBox(32);
        var summary = new TextBlock { Classes = { "dim" }, Text = "Empty", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        var clear = new Button
        {
            Name = $"Clear{kind}", Content = "✕", Classes = { "tool", "icon", "low" }, Width = 20, MinWidth = 20, Height = 20,
            Padding = default, Focusable = false, VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = "Clear slot",
        };
        DockPanel.SetDock(thumb, Dock.Left);
        DockPanel.SetDock(clear, Dock.Right);
        var card = new Border
        {
            Name = $"Slot{kind}", Background = Colours.Well, BorderBrush = Colours.Edge, BorderThickness = new(1),
            CornerRadius = new(4), Padding = new(6, 4), Cursor = new(StandardCursorType.Hand),
            Child = new DockPanel
            {
                HorizontalSpacing = 8,
                Children = { thumb, clear, new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 11 }, summary } } },
            },
        };
        var view = new SlotView(card, thumb, summary, clear);
        slots[kind] = view;
        card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) { activeSlot = kind; HighlightActiveSlot(); } };
        clear.Click += (_, _) => { view.Unit = null; activeSlot = kind; RefreshAll(); };
        return card;
    }

    private StackPanel BuildPrefabPanel()
    {
        var stack = new StackPanel { Spacing = 10, Margin = new(0, 0, 16, 0) };
        stack.Children.Add(Heading("Multi-piece prefab", first: true));
        stack.Children.Add(prefabSummary);
        stack.Children.Add(Text(
            "A prefab keeps every slice (such as a wall base + roof, or all slices of an altar or gate) at its exact cell and pixel "
            + "offsets so you can place the whole structure in one click.", dim: true));
        if (selection.Length > 0)
            stack.Children.Add(ButtonFor($"Use {selection.Length} selected objects on map", () =>
            {
                if (mapState is not null) prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
                RefreshAll();
            }));
        return stack;
    }

    private DockPanel BuildPickerPanel()
    {
        pickerList.ItemTemplate = new FuncDataTemplate<LibraryItem>((item, _) =>
        {
            if (item is null) return null;
            var thumb = new ThumbnailBox(28);
            thumb.Show(pictures, item);
            DockPanel.SetDock(thumb, Dock.Left);
            return new DockPanel
            {
                HorizontalSpacing = 8,
                Children = { thumb, new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } },
            };
        });

        var top = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Heading("Assign piece to slot", first: true),
                new Grid { ColumnDefinitions = new("*,6,Auto"), Children = { pickerSearch, Col(pickerGroup, 2) } },
            },
        };
        if (autoMatcher is not null)
        {
            var autoBtn = ButtonFor("Auto-fill matching pieces", AutoFillFromSeed);
            autoBtn.Name = "AutoFillButton";
            ToolTip.SetTip(autoBtn, "Automatically find the matching /, \\, corners, and cell steps for the selected piece");
            top.Children.Add(autoBtn);
        }
        if (selection.Length > 0 && mapState is not null)
            top.Children.Add(ButtonFor($"Put map selection ({selection.Length}) in slot", () =>
            {
                slots[activeSlot].Unit = PresetGrabber.GrabPrefab(mapState, selection, includeBlocked: false);
                RefreshAll();
            }));
        DockPanel.SetDock(top, Dock.Top);
        return new DockPanel { Children = { top, pickerList } };
    }

    private void LoadInitial(Preset? existing)
    {
        filling = true;
        if (existing is not null)
        {
            nameBox.Text = existing.Name;
            (existing.Kind == PresetKind.Kit ? kitChoice : prefabChoice).IsChecked = true;
            blocksBox.IsChecked = existing.Blocks;
            prefabUnit = existing.Prefab;
            LoadKitIntoSlots(existing);
        }
        else if (selection.Length > 0 && mapState is not null)
        {
            string suggested = PresetGrabber.SuggestName(selection);
            nameBox.Text = suggested;
            prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
            var guessed = AutoKitFinder.EnrichPreset(PresetGrabber.GuessKit(mapState, selection, suggested), files);
            LoadKitIntoSlots(guessed);
            blocksBox.IsChecked = guessed.Blocks;
            bool isKit = selection.Length == 1 || (guessed.AlongX is not null && guessed.AlongY is not null)
                || (guessed.AlongX is not null && guessed.StepX > 1) || (guessed.AlongY is not null && guessed.StepY > 1);
            (isKit ? kitChoice : prefabChoice).IsChecked = true;
        }
        else
            (nameBox.Text, kitChoice.IsChecked, blocksBox.IsChecked) = ("New kit", true, true);
        filling = false;
        FillPicker();
    }

    private static PresetUnit? ReadSlot(Preset p, SlotKind kind) => kind switch
    {
        SlotKind.AlongY => p.AlongY,
        SlotKind.AlongX => p.AlongX,
        SlotKind.CornerTop => p.CornerTop,
        SlotKind.CornerRight => p.CornerRight,
        SlotKind.CornerBottom => p.CornerBottom,
        SlotKind.CornerLeft => p.CornerLeft,
        SlotKind.Post => p.Post,
        SlotKind.Floor1 => p.Floors.Length > 0 ? p.Floors[0] : null,
        SlotKind.Floor2 => p.Floors.Length > 1 ? p.Floors[1] : null,
        _ => null,
    };

    private void LoadKitIntoSlots(Preset kit, bool fillOnlyEmpty = false)
    {
        foreach (var (kind, view) in slots)
            if (!fillOnlyEmpty || view.Unit is null)
                view.Unit = ReadSlot(kit, kind);
        if (!fillOnlyEmpty || kit.AlongY is not null) stepYBox.Value = Math.Clamp(kit.StepY, 1, 32);
        if (!fillOnlyEmpty || kit.AlongX is not null) stepXBox.Value = Math.Clamp(kit.StepX, 1, 32);
        if (!fillOnlyEmpty)
        {
            floorStepXBox.Value = Math.Clamp(kit.FloorStepX, 1, 32);
            floorStepYBox.Value = Math.Clamp(kit.FloorStepY, 1, 32);
        }
    }

    private void GrabSelection()
    {
        if (mapState is null || selection.Length == 0)
            return;
        filling = true;
        prefabUnit = PresetGrabber.GrabPrefab(mapState, selection);
        LoadKitIntoSlots(AutoKitFinder.EnrichPreset(PresetGrabber.GuessKit(mapState, selection, nameBox.Text?.Trim() ?? "New kit"), files));
        filling = false;
        RefreshAll();
    }

    private void AutoFillFromSeed()
    {
        if (autoMatcher is null)
            return;
        var seed = pickerList.SelectedItem as LibraryItem
            ?? ((slots[activeSlot].Unit ?? slots[SlotKind.AlongY].Unit ?? slots[SlotKind.AlongX].Unit) is { IsEmpty: false } u
                ? LibraryItem.Of(u.Pieces[0].Thing) : null);
        if (seed is null)
        {
            ShowMessage("Click a wall or fence piece in the list first, then press Auto-fill matching pieces.");
            return;
        }
        ShowMessage(null);
        var auto = autoMatcher(seed);
        filling = true;
        kitChoice.IsChecked = true;
        if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text == "New kit") nameBox.Text = auto.Name;
        LoadKitIntoSlots(auto, fillOnlyEmpty: true);
        filling = false;
        RefreshAll();
    }

    private void WireEvents()
    {
        nameBox.TextChanged += (_, _) => { Mark(nameBox, NameProblem); UpdateSaveEnabled(); };
        kitChoice.IsCheckedChanged += (_, _) => { if (!filling) RefreshAll(); };
        blocksBox.IsCheckedChanged += (_, _) => { if (!filling) RefreshAll(); };
        foreach (var box in (NumberBox[])[stepYBox, stepXBox, floorStepXBox, floorStepYBox])
            box.ValueChanged += (_, _) => { if (!filling) RefreshAll(); };
        pickerSearch.TextChanged += (_, _) => FillPicker();
        pickerGroup.SelectionChanged += (_, _) => FillPicker();
        pickerList.Tapped += (_, _) => AssignPicked();
        pickerList.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; AssignPicked(); } }, RoutingStrategies.Tunnel);
        pickerSearch.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || pickerList.ItemCount == 0) return;
            e.Handled = true;
            if (pickerList.SelectedIndex < 0) pickerList.SelectedIndex = 0;
            AssignPicked();
        }, RoutingStrategies.Tunnel);
    }

    private void AssignPicked()
    {
        if (pickerList.SelectedItem is not LibraryItem { Example: MapObject obj })
            return;
        if (kitChoice.IsChecked != true)
        {
            prefabUnit = PresetUnit.OfSingle(obj);
            RefreshAll();
            return;
        }
        if (activeSlot is SlotKind.Floor1 or SlotKind.Floor2 && obj is CoverObject fc)
            obj = fc with { OnGround = true };
        var unit = PresetUnit.OfSingle(obj);
        if (WallAndCornerSlots.Contains(activeSlot))
            unit = AutoKitFinder.WithMeasuredJoints(unit, files) ?? unit;
        slots[activeSlot].Unit = unit;
        ApplyPickedStep(obj, unit);
        RefreshAll();
    }

    private void ApplyPickedStep(MapObject obj, PresetUnit unit)
    {
        if (obj is not CoverObject cover)
            return;
        int jointStep = unit.Joints is { } j ? Math.Max(1, (int)Math.Round(j.EffectiveStridePx / 32.0)) : 0;
        if (activeSlot == SlotKind.AlongY)
            stepYBox.Value = Math.Clamp(jointStep > 0 ? jointStep : Math.Max(1, cover.BaseHeight), 1, 32);
        else if (activeSlot == SlotKind.AlongX)
            stepXBox.Value = Math.Clamp(jointStep > 0 ? jointStep : Math.Max(1, cover.BaseWidth), 1, 32);
        else if (activeSlot == SlotKind.Floor1 && (cover.BaseWidth > 1 || cover.BaseHeight > 1))
            (floorStepXBox.Value, floorStepYBox.Value) = (Math.Clamp(cover.BaseWidth, 1, 32), Math.Clamp(cover.BaseHeight, 1, 32));
    }

    private void FillPicker()
    {
        string[] words = Library.Words(pickerSearch.Text?.Trim() ?? "");
        HashSet<string>? allowed = (pickerGroup.SelectedIndex, mapState) switch
        {
            (1, { } ms) => [.. ms.Lying.Concat(ms.Objects).Select(p => LibraryItem.Of(p.Thing)).OfType<LibraryItem>().Select(ItemKey)],
            (2, { } ms) => [.. ms.Own.Where(t => t.Kind == OwnKind.Object).Select(t => ItemKey(LibraryItem.Of(t.OnMap())!))],
            _ => null,
        };
        pickerList.ItemsSource = allItems.Where(i => (allowed is null || allowed.Contains(ItemKey(i)))
            && words.All(w => i.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || i.Table.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    private void HighlightActiveSlot()
    {
        foreach (var (kind, view) in slots)
        {
            bool active = kind == activeSlot;
            view.Card.BorderBrush = active ? Colours.Accent : Colours.Edge;
            view.Card.BorderThickness = new(active ? 2 : 1);
        }
    }

    private void RefreshAll()
    {
        bool isKit = kitChoice.IsChecked == true;
        kitArea.IsVisible = isKit;
        prefabArea.IsVisible = !isKit;
        HighlightActiveSlot();

        foreach (var view in slots.Values)
        {
            view.Clear.IsVisible = view.Unit is { IsEmpty: false };
            view.Summary.Text = DescribeUnit(view.Unit);
            var u = view.Unit;
            view.Thumb.Show(pictures is not null && u is { IsEmpty: false } ? stop => pictures.GetUnit(u, stop) : null);
        }
        prefabSummary.Text = prefabUnit.IsEmpty
            ? "Empty — select objects on the map first, or click an item on the right."
            : $"{prefabUnit.Pieces.Length} piece{(prefabUnit.Pieces.Length == 1 ? "" : "s")}"
                + (prefabUnit.BlockedCells.IsEmpty ? "" : $", {prefabUnit.BlockedCells.Length} blocked cells");

        var draft = BuildDraft();
        previewInfo.Text = draft.IsEmpty ? "Add at least one piece"
            : isKit ? DescribeKit(draft) : $"{draft.Prefab.Pieces.Length} piece{(draft.Prefab.Pieces.Length == 1 ? "" : "s")}";
        previewBox.Show(pictures is not null && !draft.IsEmpty ? stop => pictures.GetPreset(draft, stop, 216) : null, keep: true);
        UpdateSaveEnabled();
    }

    private static string DescribeUnit(PresetUnit? unit) => unit is null || unit.IsEmpty ? "Empty"
        : (LibraryItem.Of(unit.Pieces[0].Thing)?.Title ?? "Piece") is var t && unit.Pieces.Length == 1 ? t : $"{t} +{unit.Pieces.Length - 1}";

    private static string DescribeKit(Preset kit)
    {
        var parts = new List<string>(4);
        if (kit.AlongY is { IsEmpty: false }) parts.Add($"/ step {kit.StepY}");
        if (kit.AlongX is { IsEmpty: false }) parts.Add($@"\ step {kit.StepX}");
        int corners = new[] { kit.CornerTop, kit.CornerRight, kit.CornerBottom, kit.CornerLeft }.Count(c => c is { IsEmpty: false });
        if (corners > 0) parts.Add($"{corners} corner{(corners == 1 ? "" : "s")}");
        if (kit.HasFloors) parts.Add($"floor {kit.FloorStepX}×{kit.FloorStepY}");
        return string.Join("  ·  ", parts);
    }

    private string? NameProblem => string.IsNullOrWhiteSpace(nameBox.Text) ? "Type a name." : null;
    private void UpdateSaveEnabled() => saveButton.IsEnabled = NameProblem is null && !BuildDraft().IsEmpty;

    private Preset BuildDraft() => new()
    {
        Id = presetId,
        Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Preset" : nameBox.Text.Trim(),
        Kind = kitChoice.IsChecked == true ? PresetKind.Kit : PresetKind.Prefab,
        Prefab = prefabUnit,
        AlongY = slots[SlotKind.AlongY].Unit, StepY = (int)(stepYBox.Value ?? 1),
        AlongX = slots[SlotKind.AlongX].Unit, StepX = (int)(stepXBox.Value ?? 1),
        CornerTop = slots[SlotKind.CornerTop].Unit, CornerRight = slots[SlotKind.CornerRight].Unit,
        CornerBottom = slots[SlotKind.CornerBottom].Unit, CornerLeft = slots[SlotKind.CornerLeft].Unit,
        Post = slots[SlotKind.Post].Unit,
        Floors = [.. new[] { slots[SlotKind.Floor1].Unit, slots[SlotKind.Floor2].Unit }.Where(u => u is { IsEmpty: false }).Select(u => u!)],
        FloorStepX = (int)(floorStepXBox.Value ?? 1), FloorStepY = (int)(floorStepYBox.Value ?? 1),
        Blocks = blocksBox.IsChecked == true,
    };

    private void SavePreset()
    {
        if (NameProblem is not null) { Mark(nameBox, NameProblem); nameBox.Focus(); return; }
        if (BuildDraft() is { IsEmpty: false } built) Finish(built);
    }
}
