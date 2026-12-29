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
    /// <summary>A press becomes a drag only after so many units, since a hand shakes a little.</summary>
    private const double Shake = 5;

    private readonly PanelArea area;
    private readonly ImmutableArray<DockedPanel> panels;
    private readonly Icon sign = new() { Side = 14 };
    private readonly Button fold;
    private readonly TabStrip strip = new() { Focusable = false };
    private readonly Slot tools = new(), content = new();
    private bool showing;
    /// <summary>Where the left button went down on the header, on this tab or beside the tabs.</summary>
    private (Point? At, TabStripItem? Tab) pressed;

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
            if (!showing && strip.SelectedItem is TabStripItem tab)
                area.Change(layout => layout.ToFront(KindOf(tab)));
        };
        Head = new()
        {
            Classes = { "header" },
            Child = new HeadLine(new DockPanel { Children = { fold, strip } }, tools),
        };
        Head.Classes.Set("single", IsAlone);
        Head.AddHandler(PointerPressedEvent, OnPressed, handledEventsToo: true);
        Head.AddHandler(PointerMovedEvent, OnMoved, handledEventsToo: true);
        Head.AddHandler(PointerReleasedEvent, OnReleased, handledEventsToo: true);
        Head.ContextRequested += OnMenu;
        // what scrolls stays as high as it is when its content grows, so nothing above it would be measured again
        content.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (Front.Fits && e.ExtentDelta.Y != 0)
                WishChanged?.Invoke();
        });
        SetDock(Head, Dock.Top);
        Children.AddRange([Head, content]);
    }

    public event Action? WishChanged;

    public Border Head { get; }
    public IEnumerable<(PanelKind Kind, Control Tab)> Tabs => strip.Items.Cast<TabStripItem>().Select(tab => (KindOf(tab), (Control)tab));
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
        Head.Measure(new(width, double.PositiveInfinity));
        return Head.DesiredSize.Height;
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

    private static PanelKind KindOf(TabStripItem tab) => (PanelKind)tab.Tag!;

    private static TabStripItem? TabAt(object? source) => (source as Visual)?.FindAncestorOfType<TabStripItem>(true);

    /// <summary>Also between them, where the mouse is on the header.</summary>
    private bool IsTool(Point at) => new Rect(tools.Bounds.Size).Contains(at);

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        pressed = default;
        if (IsTool(e.GetPosition(tools)))
            return;
        area.EndTyping();
        if (e.GetCurrentPoint(Head).Properties.IsLeftButtonPressed)
            pressed = (e.GetPosition(Head), TabAt(e.Source));
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (pressed is not ({ } from, var tab) || Point.Distance(from, e.GetPosition(Head)) < Shake)
            return;
        pressed = default;
        if (!e.GetCurrentPoint(Head).Properties.IsLeftButtonPressed)
            return;
        if (tab is null || IsAlone)
            area.BeginDrag([.. panels.Select(p => p.Kind)], Head, e);
        else
            area.BeginDrag([KindOf(tab)], tab, e);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (at, tab) = pressed;
        pressed = default;
        if (at is null || !new Rect(Head.Bounds.Size).Contains(e.GetPosition(Head)))
            return;
        if (tab is null || IsAlone)
            Fold();
        else if (!IsOpen)
            area.Change(layout => layout.Open(KindOf(tab)));
    }

    private void OnMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (e.TryGetPosition(tools, out var at) && IsTool(at))
            return;
        var kind = TabAt(e.Source) is { } tab ? KindOf(tab) : Front.Kind;
        var close = new MenuItem { Header = "Close" };
        close.Click += (_, _) => area.Change(layout => layout.Close(kind));
        new MenuFlyout { Items = { close } }.ShowAt(Head, true);
        e.Handled = true;
    }
}

/// <summary>Tabs at the left, tools at the right; the tools go below if there is no room beside them.</summary>
internal sealed class HeadLine : Panel
{
    private readonly Control tabs;
    private readonly Slot tools;
    private bool below;

    public HeadLine(Control tabs, Slot tools)
    {
        (this.tabs, this.tools) = (tabs, tools);
        Children.AddRange([tabs, tools]);
    }

    protected override Size MeasureOverride(Size available)
    {
        tabs.Measure(available);
        tools.Measure(available);
        double beside = available.Width - tabs.DesiredSize.Width;
        below = tools.DesiredSize.Width > beside;
        if (below && tools.Shown is { MinWidth: > 0 and var least, Margin: var margin } && least + margin.Left + margin.Right <= beside)
        {
            below = false; // they can be narrower
            tools.Measure(available.WithWidth(beside));
        }
        InvalidateArrange(); // other tools can leave this as large as it was, and then nobody asks for it
        return new(available.Width, below ? tabs.DesiredSize.Height + tools.DesiredSize.Height
            : Math.Max(tabs.DesiredSize.Height, tools.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var size = tools.DesiredSize;
        double top = below ? tabs.DesiredSize.Height : 0;
        tabs.Arrange(new(0, 0, final.Width, below ? top : final.Height));
        tools.Arrange(new(final.Width - size.Width, top, size.Width, final.Height - top));
        return final;
    }
}
