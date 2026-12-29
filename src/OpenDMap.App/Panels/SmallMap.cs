using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The whole map in small, with a frame around what the view shows. A click goes there.</summary>
public sealed class SmallMap : Border
{
    private readonly Image image = new() { Name = "OverviewImage", Stretch = Stretch.Uniform };
    private readonly Border frame = new()
    {
        BorderBrush = Colours.White, BorderThickness = new(1), BoxShadow = BoxShadows.Parse("0 0 0 1 #A0000000"), IsVisible = false,
    };
    private readonly DispatcherTimer later = new();
    private TimeSpan delay = TimeSpan.FromSeconds(2);
    private int asked;
    private GroundPaint? painted;
    /// <summary>It should have been drawn while it could not be seen.</summary>
    private bool missed;

    public SmallMap()
    {
        Background = Colours.Well;
        ClipToBounds = true;
        Cursor = new(StandardCursorType.Hand);
        Child = new Panel { Children = { image, new Canvas { Children = { frame } } } };
        later.Tick += async (_, _) =>
        {
            later.Stop();
            await Draw();
        };
        PointerPressed += (_, e) => Go(e);
        PointerMoved += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                Go(e);
        };
        SizeChanged += (_, e) =>
        {
            if (Map is null)
                return;
            ShowFrame();
            DrawIn(e.PreviousSize.Width < 1 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(200)); // it may be changing under the mouse
        };
    }

    /// <summary>The time between a change and the new picture.</summary>
    internal TimeSpan Delay { set => delay = value; }

    public MapView? View
    {
        get;
        set
        {
            field = value;
            value!.ViewChanged += ShowFrame;
        }
    }

    public OpenMap? Map
    {
        get;
        set
        {
            later.Stop();
            if (field is { } old)
            {
                old.SceneChanged -= DrawSoon;
                old.Edited -= AfterEdit;
            }
            field = value;
            (image.Source as IDisposable)?.Dispose();
            image.Source = null;
            frame.IsVisible = false;
            if (value is null)
                return;
            value.SceneChanged += DrawSoon;
            value.Edited += AfterEdit;
            painted = value.State.Paint;
            // it may want to be higher, and has to be so before it is drawn
            foreach (var above in this.GetSelfAndVisualAncestors().OfType<Layoutable>())
                above.InvalidateMeasure();
            UpdateLayout();
            later.Stop();
            _ = Draw();
        }
    }

    /// <summary>Paint alone makes no new scene.</summary>
    private void AfterEdit()
    {
        if (Map!.Editor.Busy || ReferenceEquals(painted, Map.State.Paint))
            return;
        painted = Map.State.Paint;
        DrawSoon();
    }

    /// <summary>A while after the last change.</summary>
    private void DrawSoon() => DrawIn(delay);

    private void DrawIn(TimeSpan time)
    {
        later.Stop();
        later.Interval = time;
        later.Start();
    }

    private async Task Draw()
    {
        if (Map is not { } shown)
            return;
        missed = !this.IsAttachedToVisualTree();
        if (missed)
            return;
        var (scene, paint) = (shown.Scene, shown.State.Paint);
        var (width, height) = (Bounds.Width, Bounds.Height);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int mine = ++asked; // two may be drawn at once, and the older may finish last
        if (width < 1 || await Task.Run(() => shown.Overview(scene, paint, (int)(width * scale), (int)(height * scale))) is not { } png
            || Map != shown || mine != asked)
            return;
        (image.Source as IDisposable)?.Dispose();
        image.Source = new Bitmap(new MemoryStream(png));
        ShowFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (missed)
            DrawIn(TimeSpan.Zero);
    }

    /// <summary>As high as its width asks for, if there is so much room.</summary>
    protected override Size MeasureOverride(Size available)
    {
        double height = 150;
        if (Map is { } map && OpenMap.Whole(map.Scene) is var all)
            height = Math.Clamp(available.Width * all.Height / all.Width, 60, 260);
        var size = available.WithHeight(Math.Min(height, available.Height));
        base.MeasureOverride(size);
        return size;
    }

    private void ShowFrame()
    {
        if (Map is not { } map || View?.Map != map)
            return;
        var small = OpenMap.OverviewWindow(map.Scene, Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        var seen = View.Window;
        frame.Width = Math.Max(4, seen.Width / seen.Zoom * small.Zoom);
        frame.Height = Math.Max(4, seen.Height / seen.Zoom * small.Zoom);
        Canvas.SetLeft(frame, (seen.X - small.X) * small.Zoom);
        Canvas.SetTop(frame, (seen.Y - small.Y) * small.Zoom);
        frame.IsVisible = true;
    }

    private void Go(PointerEventArgs e)
    {
        if (Map is not { } map)
            return;
        var at = e.GetPosition(this);
        var (x, y) = OpenMap.OverviewWindow(map.Scene, (int)Bounds.Width, (int)Bounds.Height).MapAt(at.X, at.Y);
        View!.CenterOn(x, y);
    }
}
