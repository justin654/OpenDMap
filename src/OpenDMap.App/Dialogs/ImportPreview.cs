using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Shows what a picture becomes: a thing standing on a piece of the map, or a part of a larger area.</summary>
internal sealed class ImportPreview : Control
{
    private const double Rim = 24, Reach = 10;
    private static readonly Pen Dark = new(Brushes.Black, 3), Light = new(Brushes.White);
    private static readonly IBrush CheckDark = Colours.Canvas, CheckLight = Colours.Panel;

    private readonly DispatcherTimer timer = new();
    private readonly List<(Bitmap Picture, double Zoom)> map = [];
    private Bitmap[] frames = [];
    private int frame;
    /// <summary>Which part of the frames shows something, in their pixels, and how many map pixels one of them takes.</summary>
    private (Rect Seen, double Size) thing;
    private Point foot;
    /// <summary>Where the picture lies in an area, and whether it repeats from there. Null if it stands on the map.</summary>
    private (Rect Place, Size Area, bool Repeats)? part;
    private bool dragging;

    public ImportPreview()
    {
        Width = 300;
        Height = 300;
        ClipToBounds = true;
        Focusable = true;
        AutomationProperties.SetName(this, "Preview");
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        timer.Tick += (_, _) =>
        {
            frame++;
            InvalidateVisual();
        };
    }

    /// <summary>The foot can be dragged, and is seen.</summary>
    public bool Movable
    {
        get;
        set
        {
            field = value;
            UpdateTip();
        }
    }

    /// <summary>A click on the picture picks a colour.</summary>
    public bool Picks
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateTip();
            InvalidateVisual();
        }
    }

    /// <summary>In pixels of the frames.</summary>
    public event Action<Point>? FootMoved;
    /// <summary>The foot was double-clicked to bring it back to its usual place.</summary>
    public event Action? FootReset;
    /// <summary>The pixel of the frames that was clicked.</summary>
    public event Action<int, int>? Picked;

    private void UpdateTip() => ToolTip.SetTip(this, Picks ? "Click a colour to make clear"
        : Movable ? "Drag the cross to where it touches the ground (double-click to reset)" : null);

    /// <summary>Pieces of the map with the cell in their middle, the largest one first.</summary>
    public void SetMap(IEnumerable<(Picture Picture, double Zoom)> pieces)
    {
        map.ForEach(m => m.Picture.Dispose());
        map.Clear();
        map.AddRange(pieces.Select(p => (ToBitmap(p.Picture), p.Zoom)));
    }

    /// <param name="time">Milliseconds for each.</param>
    public void SetFrames(IReadOnlyList<Picture> pictures, int time)
    {
        foreach (var old in frames.Distinct())
            old.Dispose();
        var made = pictures.Distinct().ToDictionary(p => p, ToBitmap);
        frames = [.. pictures.Select(p => made[p])];
        frame = 0;
        timer.Interval = TimeSpan.FromMilliseconds(time);
        timer.IsEnabled = frames.Length > 1;
        InvalidateVisual();
    }

    public void Stand(Rect seen, double size, Point foot)
    {
        part = null;
        thing = (seen, size);
        this.foot = foot;
        InvalidateVisual();
    }

    public void Arrange(Rect place, Size area, bool repeats)
    {
        part = (place, area, repeats);
        InvalidateVisual();
    }

    private double Zoom =>
        Math.Min(1, Math.Min((Width - 2 * Rim) / thing.Seen.Width, (Height - 2 * Rim) / thing.Seen.Height) / thing.Size);

    private Point ToView(Point pixel) => (pixel - thing.Seen.Center) * (thing.Size * Zoom) + new Point(Width / 2, Height / 2);
    private Point ToPixel(Point view) => (view - new Point(Width / 2, Height / 2)) / (thing.Size * Zoom) + thing.Seen.Center;

    public override void Render(DrawingContext context)
    {
        var all = new Rect(0, 0, Width, Height);
        // also where nothing shows, or the mouse would miss it there
        context.FillRectangle(part is not null ? Brushes.Transparent : frames.Length > 0 ? (Picks ? CheckDark : Brushes.Black) : Colours.Well,
            all);
        if (part is null && frames.Length > 0 && Picks)
            for (int y = 0; y < Height; y += 12)
                for (int x = (y / 12 % 2) * 12; x < Width; x += 24)
                    context.FillRectangle(CheckLight, new Rect(x, y, Math.Min(12, Width - x), Math.Min(12, Height - y)));
        if (frames.Length == 0)
            return;
        var picture = frames[frame % frames.Length];
        if (part is var (place, area, repeats))
        {
            double zoom = Math.Min(Width / area.Width, Height / area.Height);
            var box = all.CenterRect(new(area * zoom));
            context.FillRectangle(Colours.Well, box);
            var first = (place * zoom).Translate(box.Position);
            using (context.PushClip(box))
                foreach (var at in repeats ? Tiles(first, box) : [first])
                    context.DrawImage(picture, at);
            return;
        }
        var cell = ToView(foot);
        foreach (var (piece, zoom) in map)
        {
            var size = piece.Size * (Zoom / zoom);
            context.DrawImage(piece, new Rect(cell.X - size.Width / 2, cell.Y - size.Height / 2, size.Width, size.Height));
        }
        context.DrawImage(picture, thing.Seen, new Rect(ToView(thing.Seen.TopLeft), ToView(thing.Seen.BottomRight)));
        if (!Movable)
            return;
        foreach (var pen in (ReadOnlySpan<Pen>)[Dark, Light])
        {
            context.DrawLine(pen, cell - new Point(8, 0), cell + new Point(8, 0));
            context.DrawLine(pen, cell - new Point(0, 8), cell + new Point(0, 8));
        }
    }

    /// <summary>All that it takes to cover the box, on whole pixels: between them nothing shines through.</summary>
    private static IEnumerable<Rect> Tiles(Rect first, Rect box)
    {
        int above = (int)Math.Floor((box.Top - first.Top) / first.Height), before = (int)Math.Floor((box.Left - first.Left) / first.Width);
        for (int row = above; first.Top + row * first.Height < box.Bottom; row++)
            for (int column = before; first.Left + column * first.Width < box.Right; column++)
                yield return new(Corner(column, row), Corner(column + 1, row + 1));

        Point Corner(int column, int row) => new(Math.Round(first.Left + column * first.Width), Math.Round(first.Top + row * first.Height));
    }

    private bool IsOnFoot(Point at) => Movable && Point.Distance(at, ToView(foot)) <= Reach;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Properties.IsLeftButtonPressed || part is not null || frames.Length == 0)
            return;
        var at = e.GetPosition(this);
        if (e.ClickCount == 2 && IsOnFoot(at))
        {
            dragging = false;
            FootReset?.Invoke();
            return;
        }
        dragging = IsOnFoot(at);
        if (!dragging && Picks && ToPixel(at) is var pixel && thing.Seen.ContainsExclusive(pixel))
            Picked?.Invoke((int)pixel.X, (int)pixel.Y);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (dragging)
            MoveFoot(ToPixel(new(Math.Clamp(at.X, 0, Width), Math.Clamp(at.Y, 0, Height))));
        Cursor = part is not null ? Cursor.Default
            : new(dragging || IsOnFoot(at) ? StandardCursorType.SizeAll : Picks ? StandardCursorType.Cross : StandardCursorType.Arrow);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragging = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var by = e.Key switch
        {
            Key.Left => new Point(-1, 0), Key.Right => new(1, 0), Key.Up => new(0, -1), Key.Down => new(0, 1), _ => default,
        };
        if (by == default || !Movable || part is not null)
            return;
        e.Handled = true;
        MoveFoot(foot + by / thing.Size);
    }

    private void MoveFoot(Point to)
    {
        foot = to;
        InvalidateVisual();
        FootMoved?.Invoke(to);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SetFrames([], 100);
        SetMap([]);
    }

    private static Bitmap ToBitmap(Picture picture) =>
        Bitmaps.Of(picture.Pixels, picture.Width, picture.Height, AlphaFormat.Unpremul);
}
