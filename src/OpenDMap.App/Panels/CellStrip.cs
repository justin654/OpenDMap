using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The options of the tools for cells.</summary>
public sealed class CellStrip : ToolStrip
{
    private readonly NumberBox size, value;
    private readonly TextBlock valueName = new();
    private readonly StackPanel sizePart, modePart, valuePart;
    private CellTool? tool;
    private ToolKind kind;

    public CellStrip()
    {
        size = Number("SizeBox", 1, CellTool.MaxSize);
        value = Number("ValueBox", 0, ushort.MaxValue);
        sizePart = Named("Size", size);
        modePart = Group([.. Modes.Select(m => m.Button)]);
        valuePart = Named(valueName, value);
        ToolTip.SetTip(sizePart, "Size  [ ]");
        Children.AddRange([Group([.. Shapes.Select(s => s.Button)]), sizePart, modePart, valuePart]);
    }

    public (ToggleButton Button, CellShape Shape)[] Shapes { get; } =
        [(Toggle("BrushButton", "Brush"), CellShape.Brush), (Toggle("AreaButton", "Area"), CellShape.Area),
            (Toggle("FillButton", "Fill"), CellShape.Fill)];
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
        sizePart.IsVisible = Settings.Shape == CellShape.Brush;
        modePart.IsVisible = heights;
        valuePart.IsVisible = kind > ToolKind.Blocked;
        valueName.Text = !heights ? "Ground type" : set ? "Height" : "By";
        // changing the limits can change the value too
        int wanted = Value;
        (value.Minimum, value.Maximum) = !heights ? (0, ushort.MaxValue)
            : set ? ((int)short.MinValue, (int)short.MaxValue) : (1, ushort.MaxValue);
        value.Value = wanted;
        size.Value = Settings.BrushSize = Math.Clamp(Settings.BrushSize, 1, CellTool.MaxSize);
        ApplySettings();
    }

    protected override void ReadValues()
    {
        Settings.BrushSize = (int)(size.Value ?? Settings.BrushSize);
        Value = (int)(value.Value ?? Value);
        ApplySettings();
    }

    private void ApplySettings()
    {
        if (tool is not null)
        {
            tool.Shape = Settings.Shape;
            tool.Size = Settings.BrushSize;
            tool.Mode = Settings.Mode;
            tool.Value = (int)(value.Value ?? 0);
        }
    }
}
