using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The whole map in small, with a frame around what the view shows. A click goes there.</summary>
public sealed class SmallMap : Border
{
    private readonly Image image = new() { Name = "OverviewImage", Stretch = Stretch.Fill };
    private readonly Border frame = new() { BorderBrush = Colours.Accent, BorderThickness = new(1.5), IsVisible = false };
    private readonly DispatcherTimer later = new() { Interval = TimeSpan.FromSeconds(2) };
    private int asked;
    private GroundPaint? painted;

    public SmallMap()
    {
        Background = Colours.Well;
        Height = 150;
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
            if (!e.WidthChanged || Map is not { } map)
                return;
            Fit(map);
            if (e.PreviousSize.Width < 1) // until now it could not be seen
                _ = Draw();
            else
                DrawSoon();
        };
    }

    /// <summary>The time between a change and the new picture.</summary>
    internal TimeSpan Delay { set => later.Interval = value; }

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
    private void DrawSoon()
    {
        later.Stop();
        later.Start();
    }

    private async Task Draw()
    {
        if (Map is not { } shown)
            return;
        var (scene, paint) = (shown.Scene, shown.State.Paint);
        Fit(shown);
        double width = Bounds.Width, height = Height;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int mine = ++asked; // two may be drawn at once, and the older may finish last
        if (width < 1 || await Task.Run(() => shown.Overview(scene, paint, (int)(width * scale), (int)(height * scale))) is not { } png
            || Map != shown || mine != asked)
            return;
        (image.Source as IDisposable)?.Dispose();
        image.Source = new Bitmap(new MemoryStream(png));
        ShowFrame();
    }

    /// <summary>As high as its width asks for.</summary>
    private void Fit(OpenMap map)
    {
        var all = OpenMap.Whole(map.Scene);
        Height = Math.Clamp(Bounds.Width * all.Height / all.Width, 60, 260);
        ShowFrame();
    }

    private void ShowFrame()
    {
        if (Map is not { } map || View?.Map != map)
            return;
        var (small, seen) = (OpenMap.OverviewWindow(map.Scene, Math.Max(1, (int)Bounds.Width), (int)Height), View.Window);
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
        var (x, y) = OpenMap.OverviewWindow(map.Scene, (int)Bounds.Width, (int)Height).MapAt(at.X, at.Y);
        View!.CenterOn(x, y);
    }
}
