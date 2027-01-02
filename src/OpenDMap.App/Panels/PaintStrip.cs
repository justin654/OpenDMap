using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The options of Paint. Those without effect are hidden, except the ones that Fine would bring: they are off.</summary>
public sealed class PaintStrip : ToolStrip
{
    private const int SoftStep = 10;
    private const string OnlyFine = "Only with Fine";
    private static readonly SolidColorBrush EdgeGold = new(Color.FromRgb(255, 198, 88));
    private static readonly (CliffStyle Style, string Label, string Tip)[] CliffStyles =
    [
        (CliffStyle.Rocky, "Rocky", "Columnar crags & natural stone cliff drop"),
        (CliffStyle.Spire, "Spire", "Floating sky-island stalactites & hanging rock roots"),
        (CliffStyle.Mesa, "Mesa", "Stepped canyon shelves & horizontal sedimentary strata"),
        (CliffStyle.Podium, "Podium", "Chiseled ashlar masonry blocks & imperial terrace wall"),
        (CliffStyle.Flat, "Flat", "2D top-surface border only (no vertical cliff drop)"),
    ];

    private readonly ThumbnailBox picture = new(28, true) { BorderBrush = Colours.Track, BorderThickness = new(1) };
    private readonly ThumbnailBox edgeBadge = new(13, true) { BorderBrush = EdgeGold, BorderThickness = new(1.2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false };
    private readonly ThumbnailBox edgeSwatchPic = new(18, true) { BorderBrush = Colours.Track, BorderThickness = new(1) };
    private readonly TextBlock edgeSwatchWord = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 132 };
    private readonly Icon sign = new() { Side = 16 };
    private readonly TextBlock word = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly NumberRow size, soft, strength, tolerance;
    private readonly Border finePart;
    private readonly StackPanel tickPart, splinePart;
    private PaintTool? tool;
    private (string? Path, Thumbnails? From, uint Tint) shown;
    private (string? Path, Thumbnails? From) shownEdge;
    private bool eraseMode;

    public PaintStrip()
    {
        (size, soft) = (Number("PaintSize", "Size", 1, PaintTool.MaxSize), Number("PaintSoft", "Soft edge", 0, 100));
        (strength, tolerance) = (Number("PaintStrength", "Strength", 1, 100), Number("PaintTolerance", "Tolerance", 0, 100));
        (size.Usual, strength.Usual, tolerance.Usual) = (Usual.PaintSize, Usual.PaintStrength, Usual.PaintTolerance);
        (Ground, Cells, Things) = (Tick("StampGround", "Ground"), Tick("StampCells", "Cells"), Tick("StampThings", "Things"));
        (Blocks, Squares, Stochastic) = (Tick("WaterBlocks", "Block"), Tick("PaintSquares", "Squares"), Tick("PaintStochastic", "Stochastic"));
        foreach (var cb in (CheckBox[])[Blocks, Squares, Stochastic])
            ToolTip.SetShowOnDisabled(cb, true);
        SplineProps = new() { Content = "Banks", VerticalAlignment = VerticalAlignment.Center };
        SplineProps.IsCheckedChanged += (_, _) => { if (tool is null) return; Settings.PaintSplineProps = SplineProps.IsChecked == true; ApplySettings(); RaiseChanged(); };
        Describe(SplineProps, "Scatter bank props", "Scatter active Library / Scatter Brush props along both road shoulders or riverbanks when applied");
        ApplySpline = ToolBtn("Apply", () => tool?.CommitSpline(), 26, 54, new(10, 0), "accent", "Apply spline", "Paint curved spline  Enter (Shift+Enter to close loop)");
        ClearSpline = ToolBtn("✕", () => tool?.ClearSpline(), 26, 26, new(0), "icon", "Clear spline", "Clear spline points  Esc");
        ClearSpline.Width = 26;
        (splinePart, finePart, tickPart) = (new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ApplySpline, ClearSpline, SplineProps } },
            Segments(Fine), new() { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ground, Cells, Things } });
        var box = new Panel { Children = { picture, sign, edgeBadge } };
        DockPanel.SetDock(box, Dock.Left);
        Swatch.Content = new DockPanel { HorizontalSpacing = 8, Children = { box, word } };
        Swatch.Click += (_, _) => TexturesWanted?.Invoke();
        Swatch.ContextRequested += (_, e) => { if (!Stamps) { ShowEdgeFlyout(Swatch); e.Handled = true; } };
        EdgeSwatch.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { edgeSwatchPic, edgeSwatchWord } };
        EdgeSwatch.Click += (_, _) => ShowEdgeFlyout(EdgeSwatch);
        EdgeSwatch.ContextRequested += (_, e) => { if (tool?.EdgeSource is not null) { EdgeChosen?.Invoke(null); e.Handled = true; } };
        AutomationProperties.SetName(EdgeSwatch, "Brush edge / shore");
        var shapeRow = new StackPanel { Orientation = Orientation.Horizontal };
        shapeRow.Children.AddRange(Shapes.Select(s => s.Button));
        shapeRow.Children.Add(new Border { Width = 1, Height = 16, Margin = new(3, 0), Background = Colours.Edge, VerticalAlignment = VerticalAlignment.Center });
        shapeRow.Children.Add(Erase);
        Children.AddRange([new Border { Classes = { "segments" }, Child = shapeRow }, finePart, Swatch, size, tolerance, soft, strength, tickPart, Blocks, Squares, Stochastic, EdgeSwatch, splinePart]);
    }

    public (ToggleButton Button, PaintShape Shape)[] Shapes { get; } =
    [
        (Toggle("PaintBrush", Icons.Paint), PaintShape.Brush), (Toggle("PaintArea", Icons.Area), PaintShape.Area),
        (Toggle("PaintFill", Icons.Fill), PaintShape.Fill), (Toggle("PaintStamp", Icons.Stamp), PaintShape.Stamp),
        (Toggle("PaintSpline", Icons.Spline), PaintShape.Spline),
    ];
    public ToggleButton Erase { get; } = Toggle("PaintErase", Icons.Erase);
    public ToggleButton Fine { get; } = Toggle("PaintFine", "Fine");
    public CheckBox Ground { get; }
    public CheckBox Cells { get; }
    public CheckBox Things { get; }
    public CheckBox Blocks { get; }
    public CheckBox Squares { get; }
    public CheckBox Stochastic { get; }
    public CheckBox SplineProps { get; }
    public Button ApplySpline { get; }
    public Button ClearSpline { get; }
    public Button Swatch { get; } = new() { Name = "Swatch", Classes = { "tool", "swatch" } };
    public Button EdgeSwatch { get; } = new() { Classes = { "tool" }, Height = 26, Padding = new(8, 0), VerticalContentAlignment = VerticalAlignment.Center };

    public event Action? TexturesWanted;
    public event Action<PaintSource?>? EdgeChosen;
    internal Func<string, IReadOnlyList<TextureEntry>>? EdgeCandidates { get; set; }
    internal Func<(string Label, Action Apply)?>? ConvertOnMap { get; set; }

    public PaintTool? Tool { set { tool?.SplineChanged -= RefreshSplineButtons; tool = value; tool?.SplineChanged += RefreshSplineButtons; Fill(); } }
    public Thumbnails? Pictures { get; set { field = value; Fill(); } }
    public void Refresh() => Fill();

    private bool Stamps => Settings.PaintShape == PaintShape.Stamp;
    public bool IsStamp => Stamps;
    public bool EraseMode => !Stamps && eraseMode;
    private bool IsWater => tool?.Source is { Kind: PaintKind.Water };
    public bool HasBlocks => IsWater && !Stamps;
    public string? WhyNotBlock => Settings.PaintStrength < PaintTool.LeastBlocking ? $"Strength is below {PaintTool.LeastBlocking}" : null;
    public bool HasSquares => !Stamps;
    public string? WhyNotSquares => OnCorners ? OnlyFine : null;
    public bool HasStochastic => !Stamps && !EraseMode;
    public string? WhyNotStochastic => tool?.Source?.CanStochastic == true || tool?.EdgeSource?.CanStochastic == true
        ? null : IsWater ? "Water has no texture" : "Choose a texture";
    public bool HasFine => tool?.Blended == true && !Stamps && !IsWater;
    public bool HasTicks => Stamps && tool?.Pick?.FromMap == true;
    private bool OnCorners => HasFine && !Settings.PaintFine && tool!.Source is null or { Kind: PaintKind.Texture or PaintKind.Empty };
    private string Role => IsWater ? "Shore" : "Edge";
    private string? EdgePath => !Stamps && !EraseMode && tool?.EdgeSource is { Paths: [var first, ..] } ? first : null;

    public void Choose(PaintShape shape) { tool?.Finish(); Settings.PaintShape = shape; if (shape == PaintShape.Stamp) eraseMode = false; RaiseChanged(); }
    public void SwitchErase() { if (!Stamps) ToggleOption(() => eraseMode = !eraseMode); }
    public void SwitchFine() => ToggleOption(() => Settings.PaintFine = !Settings.PaintFine);
    public void ClearErase() { if (eraseMode) { eraseMode = false; Fill(); } }
    public void ChangeSize(int by) => Step(size, by);
    public void ChangeSoft(int by) => Step(soft, by * SoftStep);

    private void ToggleOption(Action flip) { if (tool?.HasSplineInProgress != true) tool?.Finish(); flip(); RaiseChanged(); }
    private static void Step(NumberRow row, int by) { if (row is { IsVisible: true, IsEnabled: true, Box: var b }) b.Value = Math.Clamp((b.Value ?? 0) + by, b.Minimum, b.Maximum); }

    public string Hint => (Settings.PaintShape, EraseMode) switch
    {
        (PaintShape.Brush, true) => "Left: erase   Right: paint   Shift: line   Alt: take",
        (PaintShape.Area, true) => "Drag: erase   Right: paint   Alt: take",
        (PaintShape.Fill, true) => "Click: erase   Right: paint   Shift: everywhere   Alt: take",
        (PaintShape.Spline, _) => "Click: add point   Drag: adjust   Enter: apply   Right: undo point   Alt: take",
        (PaintShape.Brush, false) => $"Left: paint   Right: {OnRight}   Shift: line   Alt: take",
        (PaintShape.Area, false) => $"Drag: paint   Right: {OnRight}   Alt: take",
        (PaintShape.Fill, false) => $"Click: fill   Right: {OnRight}   Shift: everywhere   Alt: take",
        (PaintShape.Stamp, _) => tool?.Pick is null ? "Drag: pick up" : "Click: stamp   Right: put away   Alt+drag: pick up",
        _ => "",
    };

    private string OnRight => IsWater ? "erase" : "original";
    private void RefreshSplineButtons() { int n = tool?.SplineNodeCount ?? 0; (ApplySpline.IsEnabled, ClearSpline.IsEnabled) = (n >= 2, n > 0); }

    protected override void ShowValues()
    {
        var s = Settings;
        var shape = s.PaintShape;
        foreach (var (button, drawn) in Shapes) button.IsChecked = drawn == shape;
        (Erase.IsChecked, Erase.IsEnabled, size.IsVisible, tolerance.IsVisible) = (EraseMode, !Stamps, shape is PaintShape.Brush or PaintShape.Spline, shape == PaintShape.Fill);
        ShowSoft();
        (strength.IsVisible, tickPart.IsVisible, splinePart.IsVisible) = (!Stamps, HasTicks, shape == PaintShape.Spline);
        (SplineProps.IsVisible, SplineProps.IsChecked) = (!EraseMode, s.PaintSplineProps);
        RefreshSplineButtons();
        (Blocks.IsVisible, Squares.IsVisible, Stochastic.IsVisible, finePart.IsVisible, Fine.IsChecked) = (HasBlocks, HasSquares, HasStochastic, HasFine, s.PaintFine);
        (size.Value, s.PaintSize) = (s.PaintSize = Math.Clamp(s.PaintSize, 1, PaintTool.MaxSize), s.PaintSize);
        (soft.Value, soft.Usual) = (Math.Clamp(Stamps ? s.StampSoft : s.PaintSoft, 0, 100), Stamps ? Usual.StampSoft : Usual.PaintSoft);
        strength.Value = s.PaintStrength = Math.Clamp(s.PaintStrength, 1, 100);
        tolerance.Value = s.PaintTolerance = Math.Clamp(s.PaintTolerance, 0, 100);
        (Ground.IsChecked, Cells.IsChecked, Things.IsChecked, Blocks.IsChecked, Squares.IsChecked, Stochastic.IsChecked) =
            (s.StampGround, s.StampCells, s.StampThings, s.WaterBlocks, s.PaintSquares, s.PaintStochastic);
        ToolTip.SetTip(size, "Size  [ ]");
        Allow(soft, "Soft edge  Shift+[ ]");
        Allow(strength, null);
        Allow(tolerance, null);
        ShowSwatch();
        ShowEdgeSwatch();
        ApplySettings();
    }

    private bool CanEdge => Settings.PaintShape is PaintShape.Brush or PaintShape.Area or PaintShape.Spline && !OnCorners && !EraseMode;
    private double StochasticNeed => Settings.PaintStochastic ? 900 : Settings.PaintShape == PaintShape.Spline ? 1200 : 1080;

    protected override void FitMore(double room)
    {
        bool hasEdge = tool?.EdgeSource is not null;
        double edgeNeed = Settings.PaintShape == PaintShape.Spline ? 1260 : 1150;
        Stochastic.IsVisible = HasStochastic && room >= StochasticNeed;
        EdgeSwatch.IsVisible = CanEdge && (hasEdge || room >= edgeNeed);
        edgeSwatchWord.IsVisible = !hasEdge || room >= edgeNeed;
        SplineProps.IsVisible = !EraseMode && room >= 1040;
    }

    private void ShowSoft() => soft.IsVisible = Stamps || Settings.PaintShape != PaintShape.Fill && (OnCorners || !Settings.PaintSquares);
    private void Allow(NumberRow row, string? tip) { row.IsEnabled = !OnCorners; ToolTip.SetTip(row, OnCorners ? OnlyFine : tip); }

    private (string Name, string? Path, Geometry? Sign) InHand() => Stamps
        ? tool?.Pick switch
        {
            null => ("No piece", null, Icons.Stamp),
            { FromMap: false, Own: [var own, ..] } => (own.Name, own.Files[0], null),
            var pick => ($"{pick.CellsX} × {pick.CellsY} cells", null, Icons.Stamp),
        }
        : (tool?.SourceName ?? "", tool?.Source is { Kind: not PaintKind.Ground, Paths: [var first, ..] } ? first : null,
            tool is { Source: null, SourceName.Length: > 0 } ? Icons.Ground : null);

    private void ShowSwatch()
    {
        (string name, string? path, sign.Data) = InHand();
        string label = name.Length > 0 ? name : "Choose a texture";
        word.Text = name.Length > 0 ? name : "…";
        Describe(Swatch, label, SwatchTip(label));
        uint tint = !Stamps && IsWater ? tool!.Source!.Tint : 0;
        var now = (Path: tint == 0 ? path : null, From: Pictures, Tint: tint);
        if (now == shown) return;
        shown = now;
        picture.Behind = tint == 0 ? null : 0xFF000000 | tint;
        picture.Show(Loader(now.Path, now.From));
    }

    private string? SwatchTip(string label) =>
        !Stamps && Settings.PaintStochastic && tool?.Source?.CanStochastic == true
            ? $"{label}\nStochastic 1024×1024 tiling active" : null;

    protected override void ReadValues()
    {
        var s = Settings;
        s.PaintSize = size.Value ?? s.PaintSize;
        if (Stamps) s.StampSoft = soft.Value ?? s.StampSoft;
        else s.PaintSoft = soft.Value ?? s.PaintSoft;
        (s.PaintStrength, s.PaintTolerance) = (strength.Value ?? s.PaintStrength, tolerance.Value ?? s.PaintTolerance);
        (s.StampGround, s.StampCells, s.StampThings) = (Ground.IsChecked == true, Cells.IsChecked == true, Things.IsChecked == true);
        (s.WaterBlocks, s.PaintSquares, s.PaintStochastic, s.PaintSplineProps) =
            (Blocks.IsChecked == true, Squares.IsChecked == true, Stochastic.IsChecked == true, SplineProps.IsChecked == true);
        ShowSoft();
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (tool is not { } t) return;
        var s = Settings;
        (t.Shape, t.Size, t.Fine, t.Erase, t.Soft, t.StampSoft, t.Strength, t.Tolerance) = (s.PaintShape, s.PaintSize, s.PaintFine, EraseMode, s.PaintSoft, s.StampSoft, s.PaintStrength, s.PaintTolerance);
        (t.WithGround, t.WithCells, t.WithThings, t.Blocks, t.Squares, t.Stochastic) =
            (s.StampGround, s.StampCells, s.StampThings, s.WaterBlocks, s.PaintSquares, s.PaintStochastic);
        (t.EdgeSize, t.EdgeHard, t.EdgeOrganic, t.CliffStyle) = (s.PaintEdgeSize = Math.Clamp(s.PaintEdgeSize, 1, PaintTool.MaxEdgeSize), s.PaintEdgeHard, s.PaintEdgeOrganic, s.PaintCliffStyle);
        (t.SplineProps, t.SplinePropSpacing) = (s.PaintSplineProps, s.PaintSplineSpacing = Math.Clamp(s.PaintSplineSpacing, 2, 24));
        if (t.HasSplineInProgress) t.RefreshPreview();
    }

    private void ShowEdgeSwatch()
    {
        string? edgePath = EdgePath;
        bool hasEdge = edgePath is not null;
        string edgeName = tool?.EdgeName ?? "";
        edgeBadge.IsVisible = edgeSwatchPic.IsVisible = hasEdge;
        edgeSwatchPic.BorderBrush = hasEdge ? EdgeGold : Colours.Track;
        edgeSwatchWord.Text = hasEdge ? $"{Role}: {edgeName} ({Settings.PaintEdgeSize}c)" : $"{Role}: Off ▾";
        Describe(EdgeSwatch, hasEdge ? $"{Role} {edgeName}" : "Brush edge / shore", EdgeTip(hasEdge, edgeName));
        var now = (Path: edgePath, From: Pictures);
        if (now == shownEdge) return;
        shownEdge = now;
        var load = Loader(now.Path, now.From);
        edgeBadge.Show(load);
        edgeSwatchPic.Show(load);
    }

    private string EdgeTip(bool hasEdge, string edgeName) => hasEdge
        ? $"{(IsWater ? "Water shore bank" : "Brush edge border")}: {edgeName} ({Settings.PaintEdgeSize} cells, {Settings.PaintCliffStyle})\nClick to change · Right-click to clear · Alt+Shift+Click map to sample"
        : $"Add {(IsWater ? "shoreline bank" : "outer border")} material (Shift+Click a texture, or Alt+Shift+Click any map)";

    private void ShowEdgeFlyout(Control anchor)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Pick(PaintSource? src) { EdgeChosen?.Invoke(src); flyout.Hide(); }
        var clearBtn = ToolBtn("Clear", () => Pick(null), enabled: tool?.EdgeSource is not null);
        DockPanel.SetDock(clearBtn, Dock.Right);
        var filterBox = new TextBox { PlaceholderText = "Filter textures (e.g. stone, mud, brick)…", Height = 28 };
        var wrap = new WrapPanel { ItemWidth = 64, ItemHeight = 74 };
        void Rebuild() => RebuildEdgeSwatches(wrap, filterBox.Text ?? "", Pick);
        filterBox.TextChanged += (_, _) => Rebuild();
        Rebuild();
        var panel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new DockPanel { Children = { clearBtn, new TextBlock { Text = IsWater ? "Water Shore / Bank Material" : "Brush Edge / Rim Material", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } },
                BuildEdgeWidthRow(), BuildCliffSection(),
                FlyoutCheck("Stochastic tiling (break up repeating 256px grid)", Settings.PaintStochastic, v => Settings.PaintStochastic = v),
                FlyoutCheck("Crisp cliff against sky (soft blend into land)", Settings.PaintEdgeHard, v => Settings.PaintEdgeHard = v),
                FlyoutCheck("Organic coastline / rocky edge contour", Settings.PaintEdgeOrganic, v => Settings.PaintEdgeOrganic = v),
            },
        };
        if (ConvertOnMap?.Invoke() is var (convertLabel, convertAct))
            panel.Children.Insert(4, ToolBtn(convertLabel, () => { convertAct(); flyout.Hide(); }, height: 26));
        panel.Children.AddRange([filterBox, new ScrollViewer { Height = 165, Content = wrap },
            new TextBlock { Classes = { "dim" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, Text = "Tip: Shift+Click any tile in Textures, or Alt+Shift+Click directly on any map to sample its ground/cliff texture as Edge." }]);
        flyout.Content = new Border { Width = 308, Padding = new(10), Child = panel };
        flyout.ShowAt(anchor);
    }

    private DockPanel BuildEdgeWidthRow()
    {
        var widthBox = new NumberBox("EdgeWidthFlyout", 52) { Minimum = 1, Maximum = PaintTool.MaxEdgeSize, Value = Math.Clamp(Settings.PaintEdgeSize, 1, PaintTool.MaxEdgeSize) };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (int c in (int[])[1, 2, 3, 4]) presets.Children.Add(ToolBtn($"{c}c", () => widthBox.Value = c, pad: new(6, 0)));
        widthBox.ValueChanged += (_, _) => { if (widthBox.Value is { } v) { Settings.PaintEdgeSize = Math.Clamp((int)v, 1, PaintTool.MaxEdgeSize); SyncEdge(); } };
        DockPanel.SetDock(widthBox, Dock.Right);
        DockPanel.SetDock(presets, Dock.Right);
        return new() { HorizontalSpacing = 8, Children = { new TextBlock { Text = "Rim width (cells)", VerticalAlignment = VerticalAlignment.Center }, presets, widthBox } };
    }

    private StackPanel BuildCliffSection()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var buttons = new List<(CliffStyle Style, ToggleButton Btn)>();
        foreach (var (st, lbl, stTip) in CliffStyles)
        {
            var tb = new ToggleButton { Classes = { "tool" }, Content = lbl, Height = 24, Padding = new(6, 0), FontSize = 11.5, IsChecked = Settings.PaintCliffStyle == st };
            ToolTip.SetTip(tb, stTip);
            tb.Click += (_, _) => { Settings.PaintCliffStyle = st; foreach (var (o, b) in buttons) b.IsChecked = o == st; SyncEdge(); };
            buttons.Add((st, tb));
            row.Children.Add(tb);
        }
        return new() { Spacing = 4, Children = { new TextBlock { Text = "World cliff style (against sky)", FontSize = 11.5, Classes = { "dim" } }, row } };
    }

    private void SyncEdge() { ApplySettings(); ShowEdgeSwatch(); RaiseChanged(); }

    private void RebuildEdgeSwatches(WrapPanel wrap, string filter, Action<PaintSource?> pick)
    {
        wrap.Children.Clear();
        wrap.Children.Add(EdgeTile(tool?.EdgeSource is null, new TextBlock { Text = "Off", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, () => pick(null)));
        foreach (var entry in EdgeCandidates?.Invoke(filter) ?? [])
        {
            if (entry.Source is not { Paths: [var firstPath, ..] } src) continue;
            var thumb = new ThumbnailBox(44, true);
            thumb.Show(Loader(firstPath, Pictures));
            var btn = EdgeTile(Equals(tool?.EdgeSource, src), new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { thumb, new TextBlock { Text = entry.Name, FontSize = 10.5, MaxWidth = 56, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } }, () => pick(src));
            ToolTip.SetTip(btn, $"{entry.Name}\nClick to use as {(IsWater ? "water shore" : "brush edge")}");
            wrap.Children.Add(btn);
        }
    }

    private CheckBox FlyoutCheck(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.IsCheckedChanged += (_, _) => { set(box.IsChecked == true); ApplySettings(); RaiseChanged(); };
        return box;
    }

    private static Button EdgeTile(bool active, Control content, Action click)
    {
        var btn = new Button { Classes = { "tool" }, Width = 60, Height = 68, Margin = new(2), Padding = new(2), BorderThickness = new(active ? 1.5 : 1), BorderBrush = active ? EdgeGold : Colours.Edge, Content = content };
        btn.Click += (_, _) => click();
        return btn;
    }

    private static Button ToolBtn(string content, Action click, double height = 24, double minWidth = 0, Avalonia.Thickness? pad = null, string? cls = null, string? a11y = null, string? tip = null, bool enabled = true)
    {
        var btn = new Button { Classes = { "tool" }, Content = content, IsEnabled = enabled, Height = height, MinWidth = minWidth, Padding = pad ?? new(8, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        if (cls is not null) btn.Classes.Add(cls);
        if (a11y is not null) Describe(btn, a11y, tip);
        btn.Click += (_, _) => click();
        return btn;
    }

    private static void Describe(Control control, string a11y, string? tip = null) { AutomationProperties.SetName(control, a11y); ToolTip.SetTip(control, tip ?? a11y); }
    private static Func<CancellationToken, Task<Thumbnail?>>? Loader(string? path, Thumbnails? from) => path is not null && from is not null ? stop => from.GetPicture(path, stop) : null;
}
