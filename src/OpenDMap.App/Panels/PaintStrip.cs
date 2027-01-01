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

    private readonly ThumbnailBox picture = new(28, true) { BorderBrush = Colours.Track, BorderThickness = new(1) };
    private readonly ThumbnailBox edgeBadge = new(13, true)
    {
        BorderBrush = new SolidColorBrush(Color.FromRgb(255, 198, 88)),
        BorderThickness = new(1.2),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        IsVisible = false,
    };
    private readonly ThumbnailBox edgeSwatchPic = new(18, true) { BorderBrush = Colours.Track, BorderThickness = new(1) };
    private readonly TextBlock edgeSwatchWord = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 132,
    };
    private readonly Icon sign = new() { Side = 16 };
    private readonly TextBlock word = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly NumberRow size, soft, strength, tolerance;
    private readonly Border finePart;
    private readonly StackPanel tickPart, splinePart;
    private PaintTool? tool;
    /// <summary>What the swatch shows.</summary>
    private (string? Path, Thumbnails? From, uint Tint) shown;
    private (string? Path, Thumbnails? From) shownEdge;

    public PaintStrip()
    {
        size = Number("PaintSize", "Size", 1, PaintTool.MaxSize);
        soft = Number("PaintSoft", "Soft edge", 0, 100);
        strength = Number("PaintStrength", "Strength", 1, 100);
        tolerance = Number("PaintTolerance", "Tolerance", 0, 100);
        (size.Usual, strength.Usual, tolerance.Usual) = (Usual.PaintSize, Usual.PaintStrength, Usual.PaintTolerance);
        Ground = Tick("StampGround", "Ground");
        Cells = Tick("StampCells", "Cells");
        Things = Tick("StampThings", "Things");
        Blocks = Tick("WaterBlocks", "Block");
        Squares = Tick("PaintSquares", "Squares");
        SplineProps = new CheckBox { Content = "Banks", VerticalAlignment = VerticalAlignment.Center };
        SplineProps.IsCheckedChanged += (_, _) =>
        {
            if (tool is not null)
            {
                Settings.PaintSplineProps = SplineProps.IsChecked == true;
                ApplySettings();
                RaiseChanged();
            }
        };
        AutomationProperties.SetName(SplineProps, "Scatter bank props");
        ToolTip.SetTip(SplineProps, "Scatter active Library / Scatter Brush props along both road shoulders or riverbanks when applied");
        ApplySpline = new()
        {
            Classes = { "tool", "accent" },
            Content = "Apply",
            Height = 26,
            MinWidth = 54,
            Padding = new(10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(ApplySpline, "Apply spline");
        ToolTip.SetTip(ApplySpline, "Paint curved spline  Enter (Shift+Enter to close loop)");
        ApplySpline.Click += (_, _) => tool?.CommitSpline();
        ClearSpline = new()
        {
            Classes = { "tool", "icon" },
            Content = "✕",
            Height = 26,
            Width = 26,
            MinWidth = 26,
            Padding = new(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(ClearSpline, "Clear spline");
        ToolTip.SetTip(ClearSpline, "Clear spline points  Esc");
        ClearSpline.Click += (_, _) => tool?.ClearSpline();
        splinePart = new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ApplySpline, ClearSpline, SplineProps } };
        finePart = Segments(Fine);
        tickPart = new() { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ground, Cells, Things } };
        var box = new Panel { Children = { picture, sign, edgeBadge } };
        DockPanel.SetDock(box, Dock.Left);
        Swatch.Content = new DockPanel { HorizontalSpacing = 8, Children = { box, word } };
        Swatch.Click += (_, _) => TexturesWanted?.Invoke();
        Swatch.ContextRequested += (_, e) =>
        {
            if (!Stamps)
            {
                ShowEdgeFlyout(Swatch);
                e.Handled = true;
            }
        };
        EdgeSwatch.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { edgeSwatchPic, edgeSwatchWord } };
        EdgeSwatch.Click += (_, _) => ShowEdgeFlyout(EdgeSwatch);
        EdgeSwatch.ContextRequested += (_, e) =>
        {
            if (tool?.EdgeSource is not null)
            {
                EdgeChosen?.Invoke(null);
                e.Handled = true;
            }
        };
        AutomationProperties.SetName(EdgeSwatch, "Brush edge / shore");
        var shapeRow = new StackPanel { Orientation = Orientation.Horizontal };
        shapeRow.Children.AddRange(Shapes.Select(s => s.Button));
        shapeRow.Children.Add(new Border
        {
            Width = 1, Height = 16, Margin = new(3, 0),
            Background = Colours.Edge, VerticalAlignment = VerticalAlignment.Center,
        });
        shapeRow.Children.Add(Erase);
        var shapePart = new Border { Classes = { "segments" }, Child = shapeRow };
        // the first number stands at the same place with every shape
        Children.AddRange([shapePart, finePart, Swatch, size, tolerance, soft, strength, tickPart, Blocks,
            Squares, EdgeSwatch, splinePart]);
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
    /// <summary>Cells below new water are blocked.</summary>
    public CheckBox Blocks { get; }
    /// <summary>Steps in place of a soft edge.</summary>
    public CheckBox Squares { get; }
    public CheckBox SplineProps { get; }
    public Button ApplySpline { get; }
    public Button ClearSpline { get; }
    /// <summary>What is painted with.</summary>
    public Button Swatch { get; } = new() { Name = "Swatch", Classes = { "tool", "swatch" } };
    /// <summary>Optional outer border / shoreline bank material for Brush and Area strokes.</summary>
    public Button EdgeSwatch { get; } = new()
    {
        Classes = { "tool" },
        Height = 26,
        Padding = new(8, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>The list of them should come to the front.</summary>
    public event Action? TexturesWanted;
    /// <summary>User picked or cleared the outer border / shoreline bank texture.</summary>
    public event Action<PaintSource?>? EdgeChosen;
    /// <summary>Supplies candidate textures for the Edge / Shore popover grid.</summary>
    internal Func<string, IReadOnlyList<TextureEntry>>? EdgeCandidates { get; set; }

    public PaintTool? Tool
    {
        set
        {
            if (tool is not null)
                tool.SplineChanged -= RefreshSplineButtons;
            tool = value;
            if (tool is not null)
                tool.SplineChanged += RefreshSplineButtons;
            Fill();
        }
    }

    private void RefreshSplineButtons()
    {
        int count = tool?.SplineNodeCount ?? 0;
        ApplySpline.IsEnabled = count >= 2;
        ClearSpline.IsEnabled = count > 0;
    }

    public Thumbnails? Pictures
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    }

    /// <summary>The tool has another texture or stamp now.</summary>
    public void Refresh() => Fill();

    private bool eraseMode;
    private bool Stamps => Settings.PaintShape == PaintShape.Stamp;
    public bool IsStamp => Stamps;
    public bool EraseMode => !Stamps && eraseMode;
    private bool IsWater => tool?.Source is { Kind: PaintKind.Water };
    public bool HasBlocks => IsWater && !Stamps;
    public string? WhyNotBlock => Settings.PaintStrength < PaintTool.LeastBlocking ? $"Strength is below {PaintTool.LeastBlocking}" : null;
    public bool HasSquares => !Stamps;
    public string? WhyNotSquares => OnCorners ? OnlyFine : null;
    public bool HasFine => tool?.Blended == true && !Stamps && !IsWater;
    /// <summary>Only a stamp from a map has more than a picture.</summary>
    public bool HasTicks => Stamps && tool?.Pick?.FromMap == true;
    /// <summary>On a blended ground a texture goes to the corners of its cells, whole or not at all.</summary>
    private bool OnCorners => HasFine && !Settings.PaintFine && tool!.Source is null or { Kind: PaintKind.Texture or PaintKind.Empty };

    public void Choose(PaintShape shape)
    {
        tool?.Finish();
        Settings.PaintShape = shape;
        if (shape == PaintShape.Stamp)
            eraseMode = false;
        RaiseChanged();
    }

    public void SwitchErase()
    {
        if (Stamps)
            return;
        if (tool?.HasSplineInProgress != true)
            tool?.Finish();
        eraseMode = !eraseMode;
        RaiseChanged();
    }

    public void ClearErase()
    {
        if (!eraseMode)
            return;
        eraseMode = false;
        Fill();
    }

    public void SwitchFine()
    {
        if (tool?.HasSplineInProgress != true)
            tool?.Finish();
        Settings.PaintFine = !Settings.PaintFine;
        RaiseChanged();
    }

    /// <summary>One step more or less, if it has any effect now.</summary>
    public void ChangeSize(int by) => Step(size, by);
    public void ChangeSoft(int by) => Step(soft, by * SoftStep);

    private static void Step(NumberRow row, int by)
    {
        if (row is { IsVisible: true, IsEnabled: true, Box: var box })
            box.Value = Math.Clamp((box.Value ?? 0) + by, box.Minimum, box.Maximum);
    }

    /// <summary>What the mouse does.</summary>
    public string Hint => Settings.PaintShape switch
    {
        PaintShape.Brush when EraseMode => "Left: erase   Right: paint   Shift: line   Alt: take",
        PaintShape.Area when EraseMode => "Drag: erase   Right: paint   Alt: take",
        PaintShape.Fill when EraseMode => "Click: erase   Right: paint   Shift: everywhere   Alt: take",
        PaintShape.Spline => "Click: add point   Drag: adjust   Enter: apply   Right: undo point   Alt: take",
        PaintShape.Brush => $"Left: paint   Right: {OnRight}   Shift: line   Alt: take",
        PaintShape.Area => $"Drag: paint   Right: {OnRight}   Alt: take",
        PaintShape.Fill => $"Click: fill   Right: {OnRight}   Shift: everywhere   Alt: take",
        _ when tool?.Pick is null => "Drag: pick up",
        _ => "Click: stamp   Right: put away   Alt+drag: pick up",
    };

    private string OnRight => IsWater ? "erase" : "original";

    protected override void ShowValues()
    {
        var shape = Settings.PaintShape;
        foreach (var (button, drawn) in Shapes)
            button.IsChecked = drawn == shape;
        Erase.IsChecked = EraseMode;
        Erase.IsEnabled = !Stamps;
        size.IsVisible = shape is PaintShape.Brush or PaintShape.Spline;
        tolerance.IsVisible = shape == PaintShape.Fill;
        ShowSoft();
        strength.IsVisible = !Stamps;
        tickPart.IsVisible = HasTicks;
        splinePart.IsVisible = shape == PaintShape.Spline;
        SplineProps.IsVisible = !EraseMode;
        SplineProps.IsChecked = Settings.PaintSplineProps;
        RefreshSplineButtons();
        Blocks.IsVisible = HasBlocks;
        Squares.IsVisible = HasSquares;
        finePart.IsVisible = HasFine;
        Fine.IsChecked = Settings.PaintFine;
        size.Value = Settings.PaintSize = Math.Clamp(Settings.PaintSize, 1, PaintTool.MaxSize);
        soft.Value = Math.Clamp(Stamps ? Settings.StampSoft : Settings.PaintSoft, 0, 100);
        soft.Usual = Stamps ? Usual.StampSoft : Usual.PaintSoft;
        strength.Value = Settings.PaintStrength = Math.Clamp(Settings.PaintStrength, 1, 100);
        tolerance.Value = Settings.PaintTolerance = Math.Clamp(Settings.PaintTolerance, 0, 100);
        Ground.IsChecked = Settings.StampGround;
        Cells.IsChecked = Settings.StampCells;
        Things.IsChecked = Settings.StampThings;
        Blocks.IsChecked = Settings.WaterBlocks;
        Squares.IsChecked = Settings.PaintSquares;
        ToolTip.SetTip(size, "Size  [ ]");
        Allow(soft, "Soft edge  Shift+[ ]");
        Allow(strength, null);
        Allow(tolerance, null);
        ShowSwatch();
        ShowEdgeSwatch();
        ApplySettings();
    }

    protected override void FitMore(double room)
    {
        bool canEdge = !Stamps && Settings.PaintShape is PaintShape.Brush or PaintShape.Area or PaintShape.Spline && !OnCorners && !EraseMode;
        bool hasEdge = tool?.EdgeSource is not null;
        double edgeNeed = Settings.PaintShape == PaintShape.Spline ? 1260 : 1150;
        EdgeSwatch.IsVisible = canEdge && (hasEdge || room >= edgeNeed);
        edgeSwatchWord.IsVisible = room >= edgeNeed || !hasEdge;
        SplineProps.IsVisible = !EraseMode && room >= 1040;
    }

    private void ShowSoft() =>
        soft.IsVisible = Stamps || Settings.PaintShape != PaintShape.Fill && (OnCorners || !Settings.PaintSquares);

    private void Allow(NumberRow row, string? tip)
    {
        row.IsEnabled = !OnCorners;
        ToolTip.SetTip(row, OnCorners ? OnlyFine : tip);
    }

    /// <summary>What is painted or stamped with: its name, and the file of its picture or a sign in place of it.</summary>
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
        word.Text = name.Length > 0 ? name : "…";
        string tip = name.Length > 0 ? name : "Choose a texture";
        ToolTip.SetTip(Swatch, tip);
        AutomationProperties.SetName(Swatch, tip);
        // water of another colour is shown without its picture
        uint tint = !Stamps && IsWater ? tool!.Source!.Tint : 0;
        var now = (Path: tint == 0 ? path : null, From: Pictures, Tint: tint);
        if (now == shown)
            return;
        shown = now;
        picture.Behind = tint == 0 ? null : 0xFF000000 | tint;
        picture.Show(now is ({ } file, { } from, _) ? stop => from.GetPicture(file, stop) : null);
    }

    protected override void ReadValues()
    {
        Settings.PaintSize = size.Value ?? Settings.PaintSize;
        if (Stamps)
            Settings.StampSoft = soft.Value ?? Settings.StampSoft;
        else
            Settings.PaintSoft = soft.Value ?? Settings.PaintSoft;
        Settings.PaintStrength = strength.Value ?? Settings.PaintStrength;
        Settings.PaintTolerance = tolerance.Value ?? Settings.PaintTolerance;
        (Settings.StampGround, Settings.StampCells, Settings.StampThings) =
            (Ground.IsChecked == true, Cells.IsChecked == true, Things.IsChecked == true);
        Settings.WaterBlocks = Blocks.IsChecked == true;
        Settings.PaintSquares = Squares.IsChecked == true;
        Settings.PaintSplineProps = SplineProps.IsChecked == true;
        ShowSoft();
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (tool is null)
            return;
        tool.Shape = Settings.PaintShape;
        tool.Size = Settings.PaintSize;
        tool.Fine = Settings.PaintFine;
        (tool.Soft, tool.StampSoft, tool.Strength, tool.Tolerance) =
            (Settings.PaintSoft, Settings.StampSoft, Settings.PaintStrength, Settings.PaintTolerance);
        tool.WithGround = Settings.StampGround;
        tool.WithCells = Settings.StampCells;
        tool.WithThings = Settings.StampThings;
        tool.Blocks = Settings.WaterBlocks;
        tool.Squares = Settings.PaintSquares;
        tool.EdgeSize = Settings.PaintEdgeSize = Math.Clamp(Settings.PaintEdgeSize, 1, PaintTool.MaxEdgeSize);
        tool.EdgeHard = Settings.PaintEdgeHard;
        tool.EdgeOrganic = Settings.PaintEdgeOrganic;
        tool.CliffStyle = Settings.PaintCliffStyle;
        tool.SplineProps = Settings.PaintSplineProps;
        tool.SplinePropSpacing = Settings.PaintSplineSpacing = Math.Clamp(Settings.PaintSplineSpacing, 2, 24);
        tool.Erase = EraseMode;
        if (tool.HasSplineInProgress)
            tool.RefreshPreview();
    }

    private void ShowEdgeSwatch()
    {
        var edge = tool?.EdgeSource;
        string edgeName = tool?.EdgeName ?? "";
        bool hasEdge = edge is { Paths: [_, ..] } && !Stamps && !EraseMode;
        string? edgePath = edge is { Paths: [var first, ..] } ? first : null;

        edgeBadge.IsVisible = hasEdge;
        edgeSwatchPic.IsVisible = hasEdge;
        edgeSwatchPic.BorderBrush = hasEdge ? new SolidColorBrush(Color.FromRgb(255, 198, 88)) : Colours.Track;

        string label = hasEdge
            ? $"{(IsWater ? "Shore" : "Edge")}: {edgeName} ({Settings.PaintEdgeSize}c)"
            : (IsWater ? "Shore: Off ▾" : "Edge: Off ▾");
        edgeSwatchWord.Text = label;

        string tip = hasEdge
            ? $"{(IsWater ? "Water shore bank" : "Brush edge border")}: {edgeName} ({Settings.PaintEdgeSize} cells, {Settings.PaintCliffStyle})\nClick to change · Right-click to clear · Alt+Shift+Click map to sample"
            : $"Add {(IsWater ? "shoreline bank" : "outer border")} material (Shift+Click a texture, or Alt+Shift+Click any map)";
        ToolTip.SetTip(EdgeSwatch, tip);
        AutomationProperties.SetName(EdgeSwatch, hasEdge ? $"{(IsWater ? "Shore" : "Edge")} {edgeName}" : "Brush edge / shore");

        var now = (Path: hasEdge ? edgePath : null, From: Pictures);
        if (now == shownEdge)
            return;
        shownEdge = now;
        Func<CancellationToken, Task<Thumbnail?>>? load = now is ({ } file, { } from) ? stop => from.GetPicture(file, stop) : null;
        edgeBadge.Show(load);
        edgeSwatchPic.Show(load);
    }

    private void ShowEdgeFlyout(Control anchor)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        var clearBtn = new Button
        {
            Classes = { "tool" },
            Content = "Clear",
            IsEnabled = tool?.EdgeSource is not null,
            Height = 24,
            Padding = new(8, 0),
        };
        var titleText = new TextBlock
        {
            Text = IsWater ? "Water Shore / Bank Material" : "Brush Edge / Rim Material",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(clearBtn, Dock.Right);
        var header = new DockPanel { Children = { clearBtn, titleText } };

        var widthBox = new NumberBox("EdgeWidthFlyout", 52)
        {
            Minimum = 1,
            Maximum = PaintTool.MaxEdgeSize,
            Value = Math.Clamp(Settings.PaintEdgeSize, 1, PaintTool.MaxEdgeSize),
        };
        var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (int cells in (int[])[1, 2, 3, 4])
        {
            int c = cells;
            var pill = new Button { Classes = { "tool" }, Content = $"{c}c", Height = 24, Padding = new(6, 0) };
            pill.Click += (_, _) => widthBox.Value = c;
            presetRow.Children.Add(pill);
        }
        widthBox.ValueChanged += (_, _) =>
        {
            if (widthBox.Value is { } v)
            {
                Settings.PaintEdgeSize = Math.Clamp((int)v, 1, PaintTool.MaxEdgeSize);
                ApplySettings();
                ShowEdgeSwatch();
                RaiseChanged();
            }
        };
        var widthRow = new DockPanel
        {
            HorizontalSpacing = 8,
            Children =
            {
                new TextBlock { Text = "Rim width (cells)", VerticalAlignment = VerticalAlignment.Center },
                presetRow,
                widthBox,
            },
        };
        DockPanel.SetDock(widthBox, Dock.Right);
        DockPanel.SetDock(presetRow, Dock.Right);

        var hardBox = new CheckBox
        {
            Content = "Crisp cliff against sky (soft blend into land)",
            IsChecked = Settings.PaintEdgeHard,
        };
        hardBox.IsCheckedChanged += (_, _) =>
        {
            Settings.PaintEdgeHard = hardBox.IsChecked == true;
            ApplySettings();
            RaiseChanged();
        };

        var organicBox = new CheckBox
        {
            Content = "Organic coastline / rocky edge contour",
            IsChecked = Settings.PaintEdgeOrganic,
        };
        organicBox.IsCheckedChanged += (_, _) =>
        {
            Settings.PaintEdgeOrganic = organicBox.IsChecked == true;
            ApplySettings();
            RaiseChanged();
        };

        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        (CliffStyle Style, string Label, string Tip)[] styles =
        [
            (CliffStyle.Rocky, "Rocky", "Columnar crags & natural stone cliff drop"),
            (CliffStyle.Spire, "Spire", "Floating sky-island stalactites & hanging rock roots"),
            (CliffStyle.Mesa, "Mesa", "Stepped canyon shelves & horizontal sedimentary strata"),
            (CliffStyle.Podium, "Podium", "Chiseled ashlar masonry blocks & imperial terrace wall"),
            (CliffStyle.Flat, "Flat", "2D top-surface border only (no vertical cliff drop)"),
        ];
        var styleButtons = new List<(CliffStyle Style, ToggleButton Btn)>();
        foreach (var (st, lbl, stTip) in styles)
        {
            var cur = st;
            var tb = new ToggleButton
            {
                Classes = { "tool" },
                Content = lbl,
                Height = 24,
                Padding = new(6, 0),
                FontSize = 11.5,
                IsChecked = Settings.PaintCliffStyle == cur,
            };
            ToolTip.SetTip(tb, stTip);
            tb.Click += (_, _) =>
            {
                Settings.PaintCliffStyle = cur;
                foreach (var (otherSt, otherBtn) in styleButtons)
                    otherBtn.IsChecked = otherSt == cur;
                ApplySettings();
                ShowEdgeSwatch();
                RaiseChanged();
            };
            styleButtons.Add((cur, tb));
            styleRow.Children.Add(tb);
        }
        var cliffSection = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "World cliff style (against sky)", FontSize = 11.5, Classes = { "dim" } },
                styleRow,
            },
        };

        var filterBox = new TextBox { PlaceholderText = "Filter textures (e.g. stone, mud, brick)…", Height = 28 };
        var wrap = new WrapPanel { ItemWidth = 64, ItemHeight = 74 };

        void RebuildSwatches()
        {
            wrap.Children.Clear();
            var offBtn = new Button
            {
                Classes = { "tool" },
                Width = 60,
                Height = 68,
                Margin = new(2),
                Padding = new(2),
                BorderThickness = new(tool?.EdgeSource is null ? 1.5 : 1),
                BorderBrush = tool?.EdgeSource is null ? new SolidColorBrush(Color.FromRgb(255, 198, 88)) : Colours.Edge,
                Content = new TextBlock
                {
                    Text = "Off",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            offBtn.Click += (_, _) =>
            {
                EdgeChosen?.Invoke(null);
                flyout.Hide();
            };
            wrap.Children.Add(offBtn);

            var entries = EdgeCandidates?.Invoke(filterBox.Text ?? "") ?? [];
            foreach (var entry in entries)
            {
                if (entry.Source is not { Paths: [var firstPath, ..] } src)
                    continue;
                bool active = Equals(tool?.EdgeSource, src);
                var thumb = new ThumbnailBox(44, true);
                if (Pictures is { } pics)
                    thumb.Show(stop => pics.GetPicture(firstPath, stop));
                var cap = new TextBlock
                {
                    Text = entry.Name,
                    FontSize = 10.5,
                    MaxWidth = 56,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var btn = new Button
                {
                    Classes = { "tool" },
                    Width = 60,
                    Height = 68,
                    Margin = new(2),
                    Padding = new(2),
                    BorderThickness = new(active ? 1.5 : 1),
                    BorderBrush = active ? new SolidColorBrush(Color.FromRgb(255, 198, 88)) : Colours.Edge,
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children = { thumb, cap },
                    },
                };
                ToolTip.SetTip(btn, $"{entry.Name}\nClick to use as {(IsWater ? "water shore" : "brush edge")}");
                btn.Click += (_, _) =>
                {
                    EdgeChosen?.Invoke(src);
                    flyout.Hide();
                };
                wrap.Children.Add(btn);
            }
        }

        clearBtn.Click += (_, _) =>
        {
            EdgeChosen?.Invoke(null);
            flyout.Hide();
        };
        filterBox.TextChanged += (_, _) => RebuildSwatches();
        RebuildSwatches();

        var scroller = new ScrollViewer { Height = 165, Content = wrap };
        var hint = new TextBlock
        {
            Classes = { "dim" },
            FontSize = 11,
            Text = "Tip: Shift+Click any tile in Textures, or Alt+Shift+Click directly on any map to sample its ground/cliff texture as Edge.",
            TextWrapping = TextWrapping.Wrap,
        };

        flyout.Content = new Border
        {
            Width = 308,
            Padding = new(10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { header, widthRow, cliffSection, hardBox, organicBox, filterBox, scroller, hint },
            },
        };
        flyout.ShowAt(anchor);
    }
}
