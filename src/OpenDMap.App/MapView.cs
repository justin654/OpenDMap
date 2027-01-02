using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

/// <summary>
/// Shows a map and gives the mouse to its tools. The middle button, or Space with the left one, moves the view with every
/// tool, and the wheel zooms at the mouse.
/// </summary>
public sealed class MapView : Control
{
    public const double MinZoom = 0.01, MaxZoom = 4;
    /// <summary>A press becomes a drag only after so many pixels, since a hand shakes a little.</summary>
    private const double Shake = 4;
    private static readonly Cursor Hand = new(StandardCursorType.Hand), Arrow = new(StandardCursorType.Arrow),
        Cross = new(StandardCursorType.Cross), Busy = new(StandardCursorType.AppStarting);

    /// <summary>A button held for the tool. With <paramref name="Carried"/> the drag began in a list.</summary>
    private sealed record Press(MouseButton Button, Point At, ToolKind Tool, bool Dragged, bool Carried = false);

    private readonly DispatcherTimer frames = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private OpenMap? map;
    private MapLayers layers = MapLayers.Pictures;
    private ImmutableHashSet<int> hidden = [];
    /// <summary>The view is being moved: from where, with which button.</summary>
    private (Point From, MouseButton Button, Point Start, bool Far)? drag;
    private Press? press;
    /// <summary>Where the mouse is, or null if it isn't over the map.</summary>
    private Point? pointer;
    /// <summary>The Shift, Ctrl and Alt the tool knows of.</summary>
    private KeyModifiers held;
    private int asked;
    private bool moving, spaceHeld, isWater;
    private CursorSpec currentCursorSpec;

    /// <summary>The middle in screen pixels, as it would be without a border of the map and between two pixels too.</summary>
    private (double X, double Y) wanted;

    /// <summary>The map pixel in the middle of the view, and the screen pixels a map pixel takes.</summary>
    public (double X, double Y) Middle { get; private set; }
    public double Zoom { get; private set; } = 1;
    public event Action? ViewChanged;
    /// <summary>The map pixel under the mouse, or null if it isn't over the map.</summary>
    public (double X, double Y)? Mouse => pointer is { } at ? MapAt(at) : null;
    /// <summary>The mouse is over another map pixel, or left the map.</summary>
    public event Action? Pointed;
    /// <summary>The right button was clicked at this map pixel, with a tool that has no other use for it.</summary>
    public event Action<(double X, double Y)>? MenuWanted;
    /// <summary>Something was dragged here from a list and put on the map.</summary>
    public event Action? Dropped;
    /// <summary>An Exit or Portal Passway marker was double-clicked on the map canvas.</summary>
    public event Action<int>? ThingActivated;

    public MapView()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Hand;
        frames.Tick += (_, _) => InvalidateVisual();
    }

    public OpenMap? Map
    {
        get => map;
        set
        {
            if (map is not null)
            {
                map.PictureLoaded -= Redraw;
                map.FrameChanged -= OnFrame;
            }
            map = value;
            drag = null;
            press = null;
            if (map is not null)
            {
                map.PictureLoaded += Redraw;
                map.FrameChanged += OnFrame;
                ShowWhole();
                map.Hits.Layers = layers;
            }
            else
                ViewChanged?.Invoke();
            OnFrame();
            UpdateCursor();
        }
    }

    public MapLayers Layers
    {
        set
        {
            layers = value;
            if (map is not null)
                map.Hits.Layers = value;
            InvalidateVisual();
        }
    }

    /// <summary>The backgrounds that aren't shown.</summary>
    public ImmutableHashSet<int> Hidden
    {
        set
        {
            hidden = value;
            InvalidateVisual();
        }
    }

    public bool Moving
    {
        get => moving;
        set
        {
            moving = value;
            OnFrame();
        }
    }

    /// <summary>Space is down: the left button moves the view.</summary>
    public bool SpaceHeld
    {
        get => spaceHeld;
        set
        {
            spaceHeld = value;
            UpdateCursor();
        }
    }

    /// <summary>True while the Water tool (rather than land Paint) owns the PaintTool.</summary>
    internal bool IsWater
    {
        get => isWater;
        set
        {
            if (isWater == value)
                return;
            isWater = value;
            UpdateCursor();
        }
    }

    internal CursorSpec CursorSpec => currentCursorSpec;

    public void UpdateCursor()
    {
        currentCursorSpec = ToolCursors.Describe(map, spaceHeld, isWater, held);
        Cursor = ToolCursors.For(currentCursorSpec, Scale);
    }

    private void OnFrame()
    {
        frames.IsEnabled = moving && (map?.Moves == true || map?.Frame.GhostEffects.IsDefaultOrEmpty == false
            || map?.Frame.Preview.Ghosts.Any(g => g is Formats.Exit) == true);
        InvalidateVisual();
    }

    /// <summary>Many pictures may come in at once; they share one redraw.</summary>
    private void Redraw()
    {
        if (Interlocked.Exchange(ref asked, 1) == 0)
            Dispatcher.UIThread.Post(() =>
            {
                asked = 0;
                InvalidateVisual();
            }, DispatcherPriority.Background);
    }

    /// <summary>Screen pixels for each unit of the window's measure.</summary>
    private double Scale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    public MapWindow Window =>
        MapWindow.Around(Middle.X, Middle.Y, Zoom, (int)Math.Ceiling(Bounds.Width * Scale), (int)Math.Ceiling(Bounds.Height * Scale))
            with { Line = Scale < 1.5 ? 1 : 2 };

    public void ShowWhole()
    {
        if (map is null || Bounds.Width < 1 || Bounds.Height < 1)
            return;
        var all = OpenMap.Whole(map.Scene);
        CenterOn(all.MidX, all.MidY, Math.Min(Bounds.Width * Scale / all.Width, Bounds.Height * Scale / all.Height));
    }

    public void CenterOn(double x, double y, double? zoom = null)
    {
        Zoom = Math.Clamp(zoom ?? Zoom, MinZoom, MaxZoom);
        var (atX, atY) = OnMap(x * Zoom, y * Zoom);
        wanted = (atX + Window.Width % 2 / 2.0, atY + Window.Height % 2 / 2.0); // the middle of an odd width is between two pixels
        ShowMiddle();
    }

    /// <summary>The nearest whole screen pixel of the map, so that pictures stay sharp while moving.</summary>
    private (double X, double Y) OnMap(double x, double y)
    {
        return (Nearest(x, map?.State.Places.PixelWidth ?? 0), Nearest(y, map?.State.Places.PixelHeight ?? 0));

        // halves go down, also those that are not quite one
        double Nearest(double at, int size) => Math.Floor(Math.Clamp(at, 0, size * Zoom) + 0.49);
    }

    private void ShowMiddle()
    {
        var (x, y) = OnMap(wanted.X, wanted.Y);
        Middle = (x / Zoom, y / Zoom);
        if (map is not null)
            map.Hits.Zoom = Zoom;
        InvalidateVisual();
        ViewChanged?.Invoke();
        if (pointer is null)
            return;
        // the mouse is over another place now, though it didn't move
        MoveTool(held);
        Pointed?.Invoke();
    }

    public void LookAtCell(int x, int y)
    {
        var (atX, atY) = map!.State.Places.CellMiddle(x, y);
        CenterOn(atX, atY, Math.Max(Zoom, 1));
    }

    /// <summary>The view has another place in the window. The map stays where it is on the screen.</summary>
    public void Stay(Rect from, Rect to)
    {
        var by = to.Center - from.Center;
        if (pointer is { } at)
            pointer = at - (to.TopLeft - from.TopLeft);
        // not from the middle that is shown, or what is lost by the rounding would add up while an edge is dragged
        wanted = (wanted.X + by.X * Scale, wanted.Y + by.Y * Scale);
        ShowMiddle();
    }

    /// <summary>Moves the view by a part of the window, as the arrow keys do.</summary>
    public void ScrollBy(int x, int y) => CenterOn(Middle.X + x * 120 * Scale / Zoom, Middle.Y + y * 120 * Scale / Zoom);

    public void ZoomAtMiddle(double factor) => ZoomAt(new(Bounds.Width / 2, Bounds.Height / 2), factor);

    /// <summary>Zooms so that the map pixel under the given place stays there.</summary>
    public void ZoomAt(Point at, double factor)
    {
        double zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        if (Zoom < 1 != zoom < 1 && Math.Abs(zoom - 1) > 1e-9 && Zoom != 1)
            zoom = 1; // on the way in or out it stops at the true size
        var (x, y) = MapAt(at);
        double awayX = at.X * Scale - Bounds.Width * Scale / 2, awayY = at.Y * Scale - Bounds.Height * Scale / 2;
        CenterOn(x - awayX / zoom, y - awayY / zoom, zoom);
    }

    /// <summary>The map pixel under a place of the view.</summary>
    public (double X, double Y) MapAt(Point at) => Window.MapAt(at.X * Scale, at.Y * Scale);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.PreviousSize.Width < 1)
            ShowWhole();
        ViewChanged?.Invoke();
    }

    private ToolPoint PointAt(Point at, KeyModifiers keys)
    {
        var (x, y) = MapAt(at);
        return new(x, y, press?.Button == MouseButton.Right, keys.HasFlag(KeyModifiers.Shift), keys.HasFlag(KeyModifiers.Control),
            keys.HasFlag(KeyModifiers.Alt));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus(); // first, since leaving a field changes the map
        e.Handled = true;
        if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && map is { Tools.Kind: ToolKind.Select or ToolKind.View })
        {
            var (wx, wy) = MapAt(e.GetPosition(this));
            if (map.Hits.At(wx, wy) is [int hitId, ..]
                && map.State.Find(hitId)?.Thing is Formats.Exit or ServerSpawn { Kind: ServerSpawnKind.Passway })
            {
                press = null;
                e.Pointer.Capture(null);
                ThingActivated?.Invoke(hitId);
                return;
            }
        }
        e.Pointer.Capture(this);
        ButtonDown(e);
    }

    /// <summary>
    /// Goes on with a drag that began in a list: from now on the map gets the mouse, and the thing is placed where it is dropped.
    /// </summary>
    public void Carry(PointerEventArgs e)
    {
        if (map?.Tools.Current is not { } tool)
            return;
        Focus();
        e.Pointer.Capture(this);
        var at = e.GetPosition(this);
        pointer = at;
        press = new(MouseButton.Left, at, map.Tools.Kind, true, true);
        tool.Down(PointAt(at, e.KeyModifiers));
    }

    /// <summary>While a button is held, Avalonia reports pressing or releasing another one as a move.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        pointer = at;
        if (drag is { } moved)
        {
            CenterOn(Middle.X - (at.X - moved.From.X) * Scale / Zoom, Middle.Y - (at.Y - moved.From.Y) * Scale / Zoom);
            drag = moved with { From = at, Far = moved.Far || Point.Distance(at, moved.Start) >= Shake };
        }
        else
            MoveTool(e.KeyModifiers);
        ButtonDown(e);
        ButtonUp(e);
        Pointed?.Invoke();
    }

    private void ButtonDown(PointerEventArgs e)
    {
        MouseButton? pressed = e.GetCurrentPoint(this).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed => MouseButton.Right,
            PointerUpdateKind.MiddleButtonPressed => MouseButton.Middle,
            _ => null,
        };
        if (map is null || drag is not null || pressed is not { } button)
            return;
        var at = e.GetPosition(this);
        bool movesView = map.Tools.Current is null || button == MouseButton.Left && spaceHeld;
        if (button == MouseButton.Middle || press is null && movesView)
        {
            map.Tools.EndArrows();
            drag = (at, button, at, false);
        }
        else if (press is null)
        {
            press = new(button, at, map.Tools.Kind, false);
            map.Tools.Down(PointAt(at, e.KeyModifiers));
        }
    }

    private void ButtonUp(PointerEventArgs e)
    {
        MouseButton? released = e.GetCurrentPoint(this).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonReleased => MouseButton.Left,
            PointerUpdateKind.RightButtonReleased => MouseButton.Right,
            PointerUpdateKind.MiddleButtonReleased => MouseButton.Middle,
            _ => null,
        };
        if (released is not { } button)
            return;
        if (drag is { } moved && moved.Button == button)
        {
            drag = null;
            if (button == MouseButton.Right && !moved.Far)
                MenuWanted?.Invoke(MapAt(moved.Start));
        }
        else if (press is { } ended && ended.Button == button)
        {
            var before = map?.State;
            if (ended.Carried && !new Rect(Bounds.Size).Contains(e.GetPosition(this)))
                map?.Tools.Current?.Cancel();
            else // a click is where it was pressed, even if the hand shook
                map?.Tools.Current?.Up(PointAt(ended.Dragged ? e.GetPosition(this) : ended.At, e.KeyModifiers));
            press = null;
            if (ended.Carried && map?.State != before)
                Dropped?.Invoke();
            if (button == MouseButton.Right && ended.Tool == ToolKind.Select)
                MenuWanted?.Invoke(MapAt(e.GetPosition(this)));
        }
    }

    /// <summary>Tells the tool again where the mouse is: after a change of the tool, or of Ctrl during a drag.</summary>
    public void MoveTool(KeyModifiers keys)
    {
        if (held != keys)
        {
            held = keys;
            UpdateCursor();
        }
        if (map?.Tools.Current is not { } tool || pointer is not { } at || drag is not null)
            return;
        if (press is { Dragged: false } pressed)
        {
            if (Point.Distance(at, pressed.At) < Shake)
                return;
            press = pressed with { Dragged = true };
        }
        tool.Move(PointAt(at, keys));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        ButtonUp(e);
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        drag = null;
        if (press is not null)
        {
            press = null;
            map?.Tools.Finish();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (held != e.KeyModifiers)
        {
            held = e.KeyModifiers;
            UpdateCursor();
        }
        // the keys are for the map now, unless the user is typing
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
            Focus();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        pointer = null;
        map?.Tools.Leave();
        Pointed?.Invoke();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var at = e.GetPosition(this);
        pointer = at;
        ZoomAt(at, Math.Pow(1.25, e.Delta.Y));
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        // without a background the mouse would miss the empty parts
        context.FillRectangle(map is null ? Colours.Canvas : Brushes.Black, new Rect(Bounds.Size));
        if (map is not null)
            context.Custom(new DrawMap(new Rect(Bounds.Size), map, Window, layers, hidden,
                moving ? Math.Max(1L, clock.ElapsedMilliseconds) : 0L, Redraw));
    }

    private sealed class DrawMap(Rect bounds, OpenMap map, MapWindow window, MapLayers layers, ImmutableHashSet<int> hidden, long time,
        Action again) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            canvas.Save();
            canvas.ClipRect(new((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom));
            // from here on in screen pixels
            var place = canvas.TotalMatrix.MapPoint(0, 0);
            canvas.SetMatrix(SKMatrix.CreateTranslation(MathF.Round(place.X), MathF.Round(place.Y)));
            bool more = map.Draw(canvas, window, layers, hidden, time);
            canvas.Restore();
            if (more)
                again();
        }
    }
}
