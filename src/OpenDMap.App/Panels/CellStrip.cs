using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The options of the tools for cells.</summary>
public sealed class CellStrip : ToolStrip
{
    private readonly NumberRow size, value;
    /// <summary>The colour that the ground type has on the map.</summary>
    private readonly Border colour = new() { Name = "TypeColour", Width = 20, Height = 20, CornerRadius = new(3),
        BorderBrush = Colours.Track, BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border modePart;
    private CellTool? tool;
    private ToolKind kind;

    public CellStrip()
    {
        size = Number("SizeBox", "Size", 1, CellTool.MaxSize);
        size.Usual = Usual.BrushSize;
        value = Number("ValueBox", "", 0, ushort.MaxValue, width: 60, slider: false);
        modePart = Segments(Modes.Select(m => m.Button));
        ToolTip.SetTip(size, "Size  [ ]");
        Children.AddRange([Segments(Shapes.Select(s => s.Button)), size, modePart, value, colour]);
    }

    public (ToggleButton Button, CellShape Shape)[] Shapes { get; } =
        [(Toggle("BrushButton", Icons.Paint), CellShape.Brush), (Toggle("AreaButton", Icons.Area), CellShape.Area),
            (Toggle("FillButton", Icons.Fill), CellShape.Fill)];
    public (ToggleButton Button, HeightMode Mode)[] Modes { get; } =
        [(Toggle("SetButton", "Set"), HeightMode.Set), (Toggle("RaiseButton", "Raise"), HeightMode.Raise),
            (Toggle("LowerButton", "Lower"), HeightMode.Lower)];

    public void Show(CellTool? tool, ToolKind kind)
    {
        this.tool = tool;
        this.kind = kind;
        Fill();
    }

    public void Choose(CellShape shape)
    {
        tool?.Finish();
        Settings.Shape = shape;
        RaiseChanged();
    }

    public void Choose(HeightMode mode)
    {
        Settings.Mode = mode;
        RaiseChanged();
    }

    /// <summary>Takes a value picked up from the map, to set it elsewhere.</summary>
    public void Choose(int picked)
    {
        Settings.Mode = HeightMode.Set;
        Value = picked;
        RaiseChanged();
    }

    public void ChangeSize(int by) => size.Value = Math.Clamp(Settings.BrushSize + by, 1, CellTool.MaxSize);

    /// <summary>What the mouse does.</summary>
    public string Hint
    {
        get
        {
            const string pick = "   Alt: pick up";
            string line = Settings.Shape == CellShape.Brush ? "   Shift: line" : "";
            return kind switch
            {
                ToolKind.Blocked => "Left: block   Right: free" + line,
                ToolKind.Heights when Settings.Mode == HeightMode.Raise => "Left: raise   Right: lower" + line + pick,
                ToolKind.Heights when Settings.Mode == HeightMode.Lower => "Left: lower   Right: raise" + line + pick,
                _ => "Left: set   Right: 0" + line + pick,
            };
        }
    }

    private int Value
    {
        get => kind != ToolKind.Heights ? Settings.GroundType
            : Settings.Mode == HeightMode.Set ? Settings.HeightValue : Settings.HeightStep;
        set
        {
            if (kind == ToolKind.GroundTypes)
                Settings.GroundType = value;
            else if (kind == ToolKind.Heights && Settings.Mode == HeightMode.Set)
                Settings.HeightValue = value;
            else if (kind == ToolKind.Heights)
                Settings.HeightStep = value;
        }
    }

    protected override void ShowValues()
    {
        foreach (var (button, shape) in Shapes)
            button.IsChecked = shape == Settings.Shape;
        foreach (var (button, mode) in Modes)
            button.IsChecked = mode == Settings.Mode;
        bool heights = kind == ToolKind.Heights, set = Settings.Mode == HeightMode.Set;
        size.IsVisible = Settings.Shape == CellShape.Brush;
        modePart.IsVisible = heights;
        value.IsVisible = kind > ToolKind.Blocked;
        value.Text = !heights ? "Ground type" : set ? "Height" : "By";
        // changing the limits can change the value too
        int wanted = Value;
        (value.Box.Minimum, value.Box.Maximum) = !heights ? (0, ushort.MaxValue)
            : set ? ((int)short.MinValue, (int)short.MaxValue) : (1, ushort.MaxValue);
        value.Value = wanted;
        size.Value = Settings.BrushSize = Math.Clamp(Settings.BrushSize, 1, CellTool.MaxSize);
        ApplySettings();
    }

    protected override void ReadValues()
    {
        Settings.BrushSize = size.Value ?? Settings.BrushSize;
        Value = value.Value ?? Value;
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (tool is not null)
        {
            tool.Shape = Settings.Shape;
            tool.Size = Settings.BrushSize;
            tool.Mode = Settings.Mode;
            tool.Value = value.Value ?? 0;
        }
        colour.IsVisible = kind == ToolKind.GroundTypes;
        colour.Background = new SolidColorBrush(CellColours.OfType(Settings.GroundType));
    }
}
