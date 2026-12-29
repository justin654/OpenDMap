using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The options of Paint. Those without effect are hidden, except the ones that Fine would bring: they are off.</summary>
public sealed class PaintStrip : ToolStrip
{
    private const int SoftStep = 10;

    private readonly ThumbnailBox picture = new(24, true);
    private readonly TextBlock word = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly NumberBox size, soft, strength, alike;
    private readonly StackPanel sizePart, softPart, strengthPart, alikePart, tickPart;
    private PaintTool? tool;
    /// <summary>What the swatch shows.</summary>
    private (string? Path, Thumbnails? From) shown;

    public PaintStrip()
    {
        Spacing = 10; // all of it has to fit into the smallest window
        size = Number("PaintSize", 1, PaintTool.MaxSize);
        soft = Number("PaintSoft", 0, 100);
        strength = Number("PaintStrength", 1, 100);
        alike = Number("PaintAlike", 0, 100);
        sizePart = Named("Size", size);
        softPart = Named("Soft edge", soft);
        strengthPart = Named("Strength", strength);
        alikePart = Named("Alike", alike);
        Ground = Tick("StampGround", "Ground");
        Cells = Tick("StampCells", "Cells");
        Things = Tick("StampThings", "Things");
        tickPart = Group(Ground, Cells, Things);
        tickPart.Spacing = 12;
        Swatch.Content = new Panel { Children = { picture, word } };
        Swatch.Click += (_, _) => TexturesWanted?.Invoke();
        Children.AddRange([Group([.. Shapes.Select(s => s.Button)]), Swatch, sizePart, alikePart, softPart, strengthPart, Fine, tickPart]);
    }

    public (ToggleButton Button, PaintShape Shape)[] Shapes { get; } =
    [
        (Toggle("PaintBrush", "Brush"), PaintShape.Brush), (Toggle("PaintArea", "Area"), PaintShape.Area),
        (Toggle("PaintFill", "Fill"), PaintShape.Fill), (Toggle("PaintStamp", "Stamp"), PaintShape.Stamp),
    ];
    public ToggleButton Fine { get; } = Toggle("PaintFine", "Fine");
    public CheckBox Ground { get; }
    public CheckBox Cells { get; }
    public CheckBox Things { get; }
    /// <summary>What is painted with.</summary>
    public Button Swatch { get; } = new()
    {
        Name = "Swatch", Classes = { "tool" }, Padding = new(3), VerticalAlignment = VerticalAlignment.Center,
    };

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

    private bool Stamps => Settings.PaintShape == PaintShape.Stamp;
    public bool HasFine => tool?.Blended == true && !Stamps;
    /// <summary>Only a stamp from a map has more than a picture.</summary>
    public bool HasTicks => Stamps && tool?.Pick?.FromMap == true;
    /// <summary>On a blended ground a texture goes to the corners of its cells, whole or not at all.</summary>
    private bool OnCorners => HasFine && !Settings.PaintFine && tool!.Source is null or { Kind: PaintKind.Texture or PaintKind.Empty };

    public void Choose(PaintShape shape)
    {
        tool?.Finish();
        Settings.PaintShape = shape;
        RaiseChanged();
    }

    public void SwitchFine()
    {
        tool?.Finish();
        Settings.PaintFine = !Settings.PaintFine;
        RaiseChanged();
    }

    /// <summary>One step more or less, if it has any effect now.</summary>
    public void ChangeSize(int by) => Step(sizePart, size, by);
    public void ChangeSoft(int by) => Step(softPart, soft, by * SoftStep);

    private static void Step(StackPanel part, NumberBox box, int by)
    {
        if (part.IsVisible && box.IsEnabled)
            box.Value = Math.Clamp((box.Value ?? 0) + by, box.Minimum, box.Maximum);
    }

    /// <summary>What the mouse does.</summary>
    public string Hint => Settings.PaintShape switch
    {
        PaintShape.Brush => "Left: paint   Right: original   Shift: line   Alt: take",
        PaintShape.Area => "Drag: paint   Right: original   Alt: take",
        PaintShape.Fill => "Click: fill   Right: original   Shift: everywhere   Alt: take",
        _ when tool?.Pick is null => "Drag: pick up",
        _ => "Click: stamp   Right: put away   Alt+drag: pick up",
    };

    protected override void ShowValues()
    {
        var shape = Settings.PaintShape;
        foreach (var (button, drawn) in Shapes)
            button.IsChecked = drawn == shape;
        Swatch.IsVisible = !Stamps;
        sizePart.IsVisible = shape == PaintShape.Brush;
        alikePart.IsVisible = shape == PaintShape.Fill;
        softPart.IsVisible = shape != PaintShape.Fill;
        strengthPart.IsVisible = !Stamps;
        tickPart.IsVisible = HasTicks;
        Fine.IsVisible = HasFine;
        Fine.IsChecked = Settings.PaintFine;
        size.Value = Settings.PaintSize = Math.Clamp(Settings.PaintSize, 1, PaintTool.MaxSize);
        soft.Value = Math.Clamp(Stamps ? Settings.StampSoft : Settings.PaintSoft, 0, 100);
        strength.Value = Settings.PaintStrength = Math.Clamp(Settings.PaintStrength, 1, 100);
        alike.Value = Settings.PaintAlike = Math.Clamp(Settings.PaintAlike, 0, 100);
        Ground.IsChecked = Settings.StampGround;
        Cells.IsChecked = Settings.StampCells;
        Things.IsChecked = Settings.StampThings;
        ToolTip.SetTip(sizePart, "Size  [ ]");
        Allow(softPart, soft, "Soft edge  Shift+[ ]");
        Allow(strengthPart, strength, null);
        Allow(alikePart, alike, null);
        ShowSwatch();
        ApplySettings();
    }

    private void Allow(StackPanel part, NumberBox box, string? tip)
    {
        box.IsEnabled = !OnCorners;
        part.Opacity = OnCorners ? 0.6 : 1;
        ToolTip.SetTip(part, OnCorners ? "Only with Fine" : tip);
        ToolTip.SetTip(box, OnCorners ? "Only with Fine" : tip);
    }

    private void ShowSwatch()
    {
        string name = tool?.SourceName ?? "";
        bool drawn = tool?.Source is { Kind: PaintKind.Texture or PaintKind.Picture };
        word.Text = name.Length > 0 ? name : "…";
        word.IsVisible = !drawn;
        picture.IsVisible = drawn;
        ToolTip.SetTip(Swatch, name.Length > 0 ? name : "Choose a texture");
        AutomationProperties.SetName(Swatch, name);
        var now = (Path: drawn ? tool!.Source!.Paths[0] : null, From: Pictures);
        if (now == shown)
            return;
        shown = now;
        picture.Show(now is ({ } path, { } from) ? stop => from.GetPicture(path, stop) : null);
    }

    protected override void ReadValues()
    {
        Settings.PaintSize = (int)(size.Value ?? Settings.PaintSize);
        if (Stamps)
            Settings.StampSoft = (int)(soft.Value ?? Settings.StampSoft);
        else
            Settings.PaintSoft = (int)(soft.Value ?? Settings.PaintSoft);
        Settings.PaintStrength = (int)(strength.Value ?? Settings.PaintStrength);
        Settings.PaintAlike = (int)(alike.Value ?? Settings.PaintAlike);
        (Settings.StampGround, Settings.StampCells, Settings.StampThings) =
            (Ground.IsChecked == true, Cells.IsChecked == true, Things.IsChecked == true);
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (tool is null)
            return;
        tool.Shape = Settings.PaintShape;
        tool.Size = Settings.PaintSize;
        tool.Fine = Settings.PaintFine;
        (tool.Soft, tool.StampSoft, tool.Strength, tool.Alike) =
            (Settings.PaintSoft, Settings.StampSoft, Settings.PaintStrength, Settings.PaintAlike);
        tool.WithGround = Settings.StampGround;
        tool.WithCells = Settings.StampCells;
        tool.WithThings = Settings.StampThings;
    }
}
