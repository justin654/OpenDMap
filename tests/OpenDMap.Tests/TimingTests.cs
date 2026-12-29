using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using OpenDMap.App;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>How long the window needs with real maps, which are only looked at: nothing is saved or installed.</summary>
public sealed class TimingTests(ITestOutputHelper output)
{
    /// <summary>The usual town, the largest map there is, and the one with the most things.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public Task Real_maps_are_timed(string folder) => Headless.Run(async () =>
    {
        using var b = new WindowFixture(folder);
        b.Answers.Choice = 1; // don't save
        await Until(() => b.Get<ListBox>("MapList").ItemCount > 0, "for the client");
        var all = b.Get<ListBox>("MapList").Items.OfType<MapItem>().Select(m => m.Name).ToHashSet();
        foreach (string name in ((string[])["newplain", "task06", "halloween02"]).Where(all.Contains))
        {
            var opening = Stopwatch.StartNew();
            await b.Open(name);
            output.WriteLine($"{name}: open after {opening.ElapsedMilliseconds} ms, {b.State.Cells.Width} x {b.State.Cells.Height} "
                + $"cells, {b.State.Objects.Length} objects, {b.State.Lying.Length} lying");
            string label = $"real-{Path.GetFileName(folder)}-{name}";
            b.View.ShowWhole();
            await Drawn(b);
            var small = Stopwatch.StartNew();
            await Until(() => b.Get<Image>("OverviewImage").Source is not null, "for the small map");
            output.WriteLine($"  small map {small.ElapsedMilliseconds} ms later than the first second");
            b.Picture(label + "-whole");

            await DragNearestThing(b, label);
            await PaintCells(b, label);
            var undo = Stopwatch.StartNew();
            b.Key(Key.Z, Ctrl);
            output.WriteLine($"  undo {undo.Elapsed.TotalMilliseconds:0.0} ms");
        }
        b.Key(Key.P);
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "for the library");
        await Task.Delay(1500); // the small pictures
        b.Picture($"real-{Path.GetFileName(folder)}-library");
        var closing = Stopwatch.StartNew();
        await b.Close();
        output.WriteLine($"closed after {closing.ElapsedMilliseconds} ms");
    });

    /// <summary>The thing nearest to the middle of the map.</summary>
    private async Task DragNearestThing(WindowFixture b, string label)
    {
        var places = b.State.Places;
        var tree = b.State.Objects.Where(p => p.Thing is CoverObject c && places.Contains(c.X, c.Y))
            .MinBy(p => Math.Abs(((CoverObject)p.Thing).X - places.Width / 2) + Math.Abs(((CoverObject)p.Thing).Y - places.Height / 2));
        if (tree?.Thing is CoverObject cover)
        {
            b.Key(Key.V);
            b.Editor.Selection = [tree.Id];
            foreach (double zoom in (double[])[1, 0.1])
            {
                var (x, y) = places.CellMiddle(cover.X, cover.Y);
                b.View.CenterOn(x, y, zoom);
                await Drawn(b);
                if (zoom == 1)
                    b.Picture(label + "-selected");
                var from = b.View.TranslatePoint(new(b.View.Bounds.Width / 2, b.View.Bounds.Height / 2), b.Window)!.Value;
                await Measure(b, $"drag at {zoom:0.0#}", from, zoom == 1 ? label + "-drag" : null);
            }
        }
    }

    private async Task PaintCells(WindowFixture b, string label)
    {
        b.Key(Key.E);
        b.Get<NumericUpDown>("SizeBox").Value = 50;
        b.Get<NumericUpDown>("ValueBox").Value = 77;
        foreach (double zoom in (double[])[1, 0.1])
        {
            b.View.CenterOn(b.State.Places.PixelWidth / 2, b.State.Places.PixelHeight / 2, zoom);
            await Drawn(b);
            var from = b.View.TranslatePoint(new(b.View.Bounds.Width / 2 - 200, b.View.Bounds.Height / 2), b.Window)!.Value;
            await Measure(b, $"brush of 50 at {zoom:0.0#}", from, $"{label}-brush-{zoom}");
            Assert.Equal("Block cells", b.Editor.UndoName);
        }
    }

    /// <summary>Until all pictures in the view are there.</summary>
    private static async Task Drawn(WindowFixture b)
    {
        for (int i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            b.Window.CaptureRenderedFrame()?.Dispose();
            await Task.Delay(25);
        }
    }

    /// <summary>
    /// 120 steps of the mouse: how long the tool and the window need for each, and then the same with drawing, without a graphics
    /// card and only where something changed. Beside it what drawing takes when nothing is changed.
    /// </summary>
    private async Task Measure(WindowFixture b, string what, Point from, string? picture)
    {
        List<double> steps = [], drawn = [], still = [];
        for (int i = 0; i < 20; i++)
            Time(still, () => Draw(b));
        b.Down(from);
        for (int i = 1; i <= 120; i++)
        {
            var at = from + new Point(i * 2, i % 40);
            if (i % 2 == 0)
                Time(drawn, () =>
                {
                    b.Move(at, RawInputModifiers.LeftMouseButton);
                    b.Window.CaptureRenderedFrame()?.Dispose();
                });
            else
            {
                var inside = b.Window.TranslatePoint(at, b.View)!.Value;
                var (x, y) = b.View.Window.MapAt(inside.X, inside.Y);
                Time(steps, () => b.Map.Tools.Current!.Move(new(x, y, false, false, false, false)));
            }
            await Task.Delay(1);
        }
        if (picture is not null)
            b.Picture(picture);
        var up = Stopwatch.StartNew();
        b.Up(from + new Point(240, 0));
        double let = up.Elapsed.TotalMilliseconds;
        await Until(() => b.Map.Scene.FitsObjectsOf(b.State), "for the scene");
        output.WriteLine($"  {what}: step {Middle(steps)}; with drawing {Middle(drawn)}; drawing alone {Middle(still)}; "
            + $"letting go {let:0.0} ms, scene after {up.ElapsedMilliseconds} ms");

        static void Draw(WindowFixture b)
        {
            b.View.InvalidateVisual();
            b.Window.CaptureRenderedFrame()?.Dispose();
        }
        static void Time(List<double> into, Action action)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            into.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        static string Middle(List<double> of) => $"{of.Order().ElementAt(of.Count / 2):0.0} ms, at most {of.Max():0.0}";
    }
}
