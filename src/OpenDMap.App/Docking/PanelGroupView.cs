using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace OpenDMap.App;

/// <summary>The header of a group with its tabs, and below it the panel in front.</summary>
internal sealed class PanelGroupView : DockPanel
{
    private readonly PanelArea area;
    private readonly ImmutableArray<DockedPanel> panels;
    private readonly Icon sign = new() { Side = 14 };
    private readonly Button fold;
    private readonly TabStrip strip = new() { Focusable = false };
    private readonly Slot tools = new(), content = new();
    private readonly Border head;
    private bool showing;
    /// <summary>The left button went down on the header, on this tab or beside the tabs.</summary>
    private (bool Down, PanelKind? Tab) pressed;

    /// <param name="shown">Its panels without the closed ones.</param>
    public PanelGroupView(PanelArea area, ImmutableArray<PanelKind> shown)
    {
        this.area = area;
        panels = [.. shown.Select(kind => area.Panels.Single(p => p.Kind == kind))];
        Front = panels[0];
        // the header takes the mouse for it, for a click must not take the keys
        fold = new() { Classes = { "fold" }, Content = sign, IsHitTestVisible = false };
        fold.Click += (_, _) => Fold();
        foreach (var panel in panels)
            strip.Items.Add(new TabStripItem { Name = panel.Kind + "Tab", Content = panel.Title, Tag = panel.Kind, Focusable = false });
        strip.SelectionChanged += (_, _) =>
        {
            if (!showing && strip.SelectedItem is TabStripItem { Tag: PanelKind kind })
                area.Change(layout => layout.ToFront(kind));
        };
        head = new()
        {
            Classes = { "header" },
            Child = new HeadLine { Children = { new DockPanel { Children = { fold, strip } }, tools } },
        };
        head.Classes.Set("single", IsAlone);
        head.AddHandler(PointerPressedEvent, OnPressed, handledEventsToo: true);
        head.AddHandler(PointerReleasedEvent, OnReleased, handledEventsToo: true);
        head.ContextRequested += OnMenu;
        // what scrolls stays as high as it is when its content grows, so nothing above it would be measured again
        content.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (Front.Fits && e.ExtentDelta.Y != 0)
                WishChanged?.Invoke();
        });
        SetDock(head, Dock.Top);
        Children.AddRange([head, content]);
    }

    public event Action? WishChanged;

    public DockedPanel Front { get; private set; }
    public bool IsOpen { get; private set; }
    public double? Size { get; private set; }
    /// <summary>One panel, without tabs.</summary>
    public bool IsAlone => panels.Length == 1;
    /// <summary>Asked anew each time, for a group before it may have gone.</summary>
    public PanelPlace Place => area.Layout.Find(Front.Kind);

    public void Show(PanelLayout layout)
    {
        var group = layout.At(layout.Find(panels[0].Kind));
        (Front, IsOpen, Size) = (panels.Single(p => p.Kind == group.Front), group.Open, group.Size);
        showing = true;
        strip.SelectedIndex = panels.IndexOf(Front);
        showing = false;
        sign.Data = IsOpen ? Icons.Unfolded : Icons.Folded;
        AutomationProperties.SetName(fold, IsOpen ? "Fold" : "Open");
        content.Shown = IsOpen ? Front.Content : null;
        tools.Shown = IsOpen || Front.ToolsStay ? Front.Tools : null;
    }

    /// <summary>Lets go of the panels, for another view will show them.</summary>
    public void Empty() => content.Shown = tools.Shown = null;

    public double HeadHeight(double width)
    {
        head.Measure(new(width, double.PositiveInfinity));
        return head.DesiredSize.Height;
    }

    /// <summary>How high the panel in front wants to be.</summary>
    public double Wish(double width)
    {
        content.Measure(new(width, double.PositiveInfinity));
        return content.DesiredSize.Height;
    }

    private void Fold()
    {
        var (place, open) = (Place, !IsOpen);
        area.Change(layout => layout.SetOpen(place, open));
    }

    private static PanelKind? TabAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<TabStripItem>(true) is { Tag: PanelKind kind } ? kind : null;

    private bool IsTool(object? source) => source is Visual at && tools.IsVisualAncestorOf(at);

    private void OnPressed(object? sender, PointerPressedEventArgs e) =>
        pressed = (e.GetCurrentPoint(head).Properties.IsLeftButtonPressed && !IsTool(e.Source), TabAt(e.Source));

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (down, tab) = pressed;
        pressed = default;
        if (!down || !new Rect(head.Bounds.Size).Contains(e.GetPosition(head)))
            return;
        if (tab is not { } kind || IsAlone)
            Fold();
        else if (!IsOpen)
            area.Change(layout => layout.Open(kind));
    }

    private void OnMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (IsTool(e.Source))
            return;
        var kind = TabAt(e.Source) ?? Front.Kind;
        var close = new MenuItem { Header = "Close" };
        close.Click += (_, _) => area.Change(layout => layout.Close(kind));
        new MenuFlyout { Items = { close } }.ShowAt(head, true);
        e.Handled = true;
    }
}

/// <summary>Tabs at the left, tools at the right; the tools go below if there is no room beside them.</summary>
internal sealed class HeadLine : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        var (tabs, tools) = (Children[0], Children[1]);
        tools.Measure(available);
        tabs.Measure(available);
        bool below = tabs.DesiredSize.Width + tools.DesiredSize.Width > available.Width;
        return new(available.Width, below ? tabs.DesiredSize.Height + tools.DesiredSize.Height
            : Math.Max(tabs.DesiredSize.Height, tools.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (tabs, tools) = (Children[0], Children[1]);
        var size = tools.DesiredSize;
        bool below = tabs.DesiredSize.Width + size.Width > final.Width;
        double top = below ? tabs.DesiredSize.Height : 0;
        tabs.Arrange(new(0, 0, final.Width, below ? top : final.Height));
        tools.Arrange(new(final.Width - size.Width, top, size.Width, final.Height - top));
        return final;
    }
}
