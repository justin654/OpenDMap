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
    private readonly Icon sign = new() { Side = 16 };
    private readonly TextBlock word = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly NumberRow size, soft, strength, tolerance;
    private readonly Border finePart;
    private readonly StackPanel tickPart;
    private PaintTool? tool;
    /// <summary>What the swatch shows.</summary>
    private (string? Path, Thumbnails? From, uint Tint) shown;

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
        finePart = Segments(Fine);
        tickPart = new() { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Ground, Cells, Things } };
        var box = new Panel { Children = { picture, sign } };
        DockPanel.SetDock(box, Dock.Left);
        Swatch.Content = new DockPanel { HorizontalSpacing = 8, Children = { box, word } };
        Swatch.Click += (_, _) => TexturesWanted?.Invoke();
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
            Squares]);
    }

    public (ToggleButton Button, PaintShape Shape)[] Shapes { get; } =
    [
        (Toggle("PaintBrush", Icons.Paint), PaintShape.Brush), (Toggle("PaintArea", Icons.Area), PaintShape.Area),
        (Toggle("PaintFill", Icons.Fill), PaintShape.Fill), (Toggle("PaintStamp", Icons.Stamp), PaintShape.Stamp),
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
    /// <summary>What is painted with.</summary>
    public Button Swatch { get; } = new() { Name = "Swatch", Classes = { "tool", "swatch" } };

    /// <summary>The list of them should come to the front.</summary>
    public event Action? TexturesWanted;

    public PaintTool? Tool
    {
        set
        {
            tool = value;
            Fill();
        }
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
        size.IsVisible = shape == PaintShape.Brush;
        tolerance.IsVisible = shape == PaintShape.Fill;
        ShowSoft();
        strength.IsVisible = !Stamps;
        tickPart.IsVisible = HasTicks;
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
        ApplySettings();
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
        tool.Erase = EraseMode;
    }
}
