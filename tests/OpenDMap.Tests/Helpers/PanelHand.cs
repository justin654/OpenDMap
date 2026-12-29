using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;

namespace OpenDMap.Tests;

/// <summary>What the mouse does with the panels of a window.</summary>
internal static class PanelHand
{
    public const string Usual = "Right SmallMap / Properties / Layers / History  Bottom Textures+Library+Maps";

    public static PanelArea Area(WindowFixture b) => b.Window.Area;
    public static Rect Map(WindowFixture b) => Place(b, b.View);
    public static Rect Place(WindowFixture b, Visual part) => new(part.TranslatePoint(default, b.Window)!.Value, part.Bounds.Size);

    public static Control Tab(WindowFixture b, PanelKind kind)
    {
        b.Window.UpdateLayout();
        return b.Window.GetVisualDescendants().OfType<TabStripItem>().Single(t => t.Name == kind + "Tab");
    }

    public static PanelGroupView Group(WindowFixture b, PanelKind kind) => Tab(b, kind).FindAncestorOfType<PanelGroupView>()!;

    /// <summary>The free part of the header of a panel.</summary>
    public static Point Free(WindowFixture b, PanelKind kind)
    {
        var head = Group(b, kind).Head;
        var tools = head.FindDescendantOfType<Slot>()!.Bounds;
        double right = tools is { Width: > 0, Y: < 14 } ? tools.X : head.Bounds.Width;
        return head.TranslatePoint(new(right - 20, 14), b.Window)!.Value;
    }

    public static void Fold(WindowFixture b, PanelKind kind)
    {
        b.Click(Free(b, kind));
        b.Window.UpdateLayout();
    }

    public static async Task Close(WindowFixture b, PanelKind kind)
    {
        b.Click(Tab(b, kind).TranslatePoint(new(12, 12), b.Window)!.Value, MouseButton.Right);
        await Until(() => b.Entries.Length > 0, "the menu of the header");
        Assert.Equal(["Close"], b.Entries.Select(e => e.Header));
        Hand.Click(b.Window, b.Entry("Close"));
        b.Window.UpdateLayout();
    }

    /// <summary>Presses on something and moves it there, with the button still down.</summary>
    public static void Hold(WindowFixture b, Point from, Point to)
    {
        b.Down(from);
        for (int i = 1; i <= 8; i++)
            b.Window.MouseMove(from + (to - from) * i / 8, RawInputModifiers.LeftMouseButton);
    }

    public static void Drop(WindowFixture b, Point from, Point to)
    {
        b.Drag(from, to);
        b.Window.UpdateLayout();
    }

    public static Point Grip(WindowFixture b, PanelKind kind) => Tab(b, kind).TranslatePoint(new(12, 12), b.Window)!.Value;
}
