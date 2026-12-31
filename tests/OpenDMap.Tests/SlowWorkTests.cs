using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>The window while it works on something slow, which can be stopped.</summary>
public sealed class SlowWorkTests
{
    /// <summary>Work that goes on until it is stopped or let go.</summary>
    private static Task<bool> Hold(WindowFixture b, ManualResetEventSlim go) =>
        b.Get<SlowWork>("Slow").Change(b.Map, "Slow", (s, progress, stop) =>
        {
            progress.Report(0.4);
            go.Wait(stop);
            return CellEdits.Set(s, [(2, 2)], new(CellField.Blocked, 1));
        });

    [Fact]
    public Task Everything_waits_for_slow_work_and_it_can_be_stopped() => With("mud", async (b, _) =>
    {
        using var go = new ManualResetEventSlim();
        var slow = b.Get<SlowWork>("Slow");
        b.Key(Key.B);
        b.Click(b.At(3, 12));
        b.Key(Key.T);
        var state = b.State;
        foreach (bool byKey in (bool[])[true, false])
        {
            var work = Hold(b, go);
            await Until(() => slow.IsVisible, "the line");
            Assert.StartsWith("Export", (string)ToolTip.GetTip(b.Get<Control>("ExportButton"))!);
            Assert.True(b.Get<Control>("UndoButton").IsEnabled); // greyed for a moment it would only flicker
            b.Window.UpdateLayout();
            b.Picture("slow-work");
            // neither the mouse nor the keys change anything, but one can look around
            Says("Still busy", () => b.Drag(b.At(8, 12), b.At(10, 12)));
            Says("Still busy", () => b.Key(Key.Z, Ctrl));
            Says("Still busy", () => b.Key(Key.V));
            Says("Still busy", () => b.Press("SelectButton"));
            Says("Still busy", () => b.Press("PaintFill"));
            Says("Still busy", () => b.Key(Key.S, Ctrl));
            Assert.Equal((ToolKind.Paint, PaintShape.Brush), (b.Map.Tools.Kind, Tool(b).Shape));
            Assert.Equal((true, false), (b.Get<ToggleButton>("PaintButton").IsChecked, b.Get<ToggleButton>("SelectButton").IsChecked));
            Assert.Equal((true, false), (b.Get<ToggleButton>("PaintBrush").IsChecked, b.Get<ToggleButton>("PaintFill").IsChecked));
            double zoom = b.View.Zoom;
            b.Key(Key.OemPlus);
            Assert.NotEqual(zoom, b.View.Zoom);
            b.Key(Key.OemMinus);
            Says("Still busy", () => b.Get<ListBox>("MapList").SelectedIndex = 0);
            Assert.Equal("mud", b.Map.Project.Info.Name);
            if (byKey)
                b.Key(Key.Escape);
            else
                b.Press("CancelWork");
            Assert.False(await work);
            Assert.Same(state, b.State);
            Assert.False(slow.IsVisible);
            Assert.True(b.Get<Control>("UndoButton").IsEnabled);
        }
        go.Set();
        Assert.True(await Hold(b, go));
        Assert.Equal("Slow", b.Editor.UndoName);

        void Says(string what, Action act)
        {
            b.Window.Hint(null);
            act();
            Assert.Equal(what, b.Said);
        }
    });

    [Fact]
    public Task What_goes_wrong_in_slow_work_is_told() => With("mud", async (b, _) =>
    {
        var slow = b.Get<SlowWork>("Slow");
        foreach (var wrong in (Exception[])[new InvalidOperationException("Too many textures here"), new IOException("In use"),
            new AggregateException(new GameFileException("Broken"))])
        {
            Assert.False(await slow.Change(b.Map, "Slow", (_, _, _) => throw wrong));
            Assert.Equal((wrong as AggregateException)?.InnerException!.Message ?? wrong.Message, b.Said);
            Assert.Null(b.Editor.UndoName);
        }
    });

    [Fact]
    public Task Closing_the_window_ends_slow_work() => Headless.Run(async () =>
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        using var b = new WindowFixture(client.Folder, realDialogs: true);
        await b.Open("mud");
        using var go = new ManualResetEventSlim();
        var work = Hold(b, go);
        await b.Close();
        Assert.False(await work);
    });

    [Fact]
    public Task Another_map_can_be_opened_after_slow_work_was_stopped() => With("mud", async (b, _) =>
    {
        using var go = new ManualResetEventSlim();
        var work = Hold(b, go);
        b.Key(Key.Escape);
        await Idle(b);
        await b.Open("blend");
        Assert.False(await work);
        Assert.Null(b.Editor.UndoName);
    });
}
