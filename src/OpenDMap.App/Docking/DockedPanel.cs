using Avalonia.Controls;
using Avalonia.Metadata;

namespace OpenDMap.App;

/// <summary>
/// A panel of the window. It owns its content for good, so that it keeps names, texts and places in lists; a <see cref="Slot"/> only
/// shows it.
/// </summary>
public sealed class DockedPanel : Control
{
    public PanelKind Kind { get; set; }
    public string Title { get; set; } = "";

    [Content]
    public Control? Content
    {
        get;
        set
        {
            field = value;
            LogicalChildren.Add(value!);
        }
    }

    /// <summary>At the right of the header while the panel is in front and open.</summary>
    public Control? Tools
    {
        get;
        set
        {
            field = value;
            LogicalChildren.Add(value!);
        }
    }

    /// <summary>The tools are there while it is folded too.</summary>
    public bool ToolsStay { get; set; }
    /// <summary>It wants to be as high as its content. Else it takes what is left.</summary>
    public bool Fits { get; set; }
    /// <summary>Its height follows from its width, so no edge changes it. It gives way only when the others lack room.</summary>
    public bool OwnHeight { get; set; }
    /// <summary>How high the content is at least.</summary>
    public double Least { get; set; }
}

/// <summary>Shows a control that belongs to another one. What no slot shows isn't in the window.</summary>
internal sealed class Slot : Control
{
    public Control? Shown
    {
        get;
        set
        {
            if (field == value)
                return;
            VisualChildren.Clear();
            field = value;
            if (value is not null)
                VisualChildren.Add(value);
            InvalidateMeasure();
        }
    }
}
