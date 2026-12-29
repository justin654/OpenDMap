using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The map only changes when the button is up; until then ghosts show where things go.</summary>
public sealed class SelectTool(MapEditor editor, IHitTest hits) : Tool(editor)
{
    /// <summary>How close to the last click, in map pixels, a click counts as the same spot.</summary>
    private const double SameSpot = 4;

    private ToolPoint start;
    /// <summary>What was under the mouse at Down, the topmost first. Nothing: the drag draws a box.</summary>
    private IReadOnlyList<int> under = [];
    private ImmutableHashSet<int> before = [];
    private (double X, double Y)? lastClick;
    private bool dragging;
    private ImmutableArray<MapThing> things = [];
    private (int X, int Y, bool Copy) shift;

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        start = at;
        under = hits.At(at.X, at.Y);
        before = Editor.Selection;
        if (at.Right)
        {
            // the menu is about what is under the mouse, never about something selected elsewhere
            if (!under.Any(before.Contains))
                Editor.Selection = [.. under.Take(1)];
            return;
        }
        Active = true;
        dragging = false;
        shift = default;
    }

    public override void Move(ToolPoint at)
    {
        if (!Active || !dragging && (at.X, at.Y) == (start.X, start.Y))
            return;
        if (under.Count == 0)
        {
            dragging = true;
            Show(ToolPreview.None with { Box = (Math.Min(start.X, at.X), Math.Min(start.Y, at.Y), Math.Max(start.X, at.X),
                Math.Max(start.Y, at.Y)) });
            return;
        }
        // counted from the middle of a cell, so it takes half a cell to move anything
        var places = Editor.State.Places;
        var middle = places.CellMiddle(0, 0);
        var (x, y) = places.CellAt(middle.X + at.X - start.X, middle.Y + at.Y - start.Y);
        if (!dragging && (x, y) == (0, 0))
            return;
        if (!dragging)
        {
            dragging = true;
            if (!under.Any(before.Contains))
                Editor.Selection = at.Shift ? before.Add(under[0]) : [under[0]];
            things = [.. ObjectEdits.Those(Editor.State, Editor.Selection).Select(p => p.Thing)];
        }
        else if (shift == (x, y, at.Ctrl))
            return;
        shift = (x, y, at.Ctrl);
        Show(ToolPreview.None with { Ghosts = [.. things.Select(t => ObjectEdits.Shifted(t, x, y))], Hidden = at.Ctrl ? []
            : Editor.Selection });
    }

    public override void Up(ToolPoint at)
    {
        if (!Active)
            return;
        Move(at);
        Active = false;
        if (!dragging)
            Click(at);
        else if (under.Count == 0)
        {
            var box = Preview.Box!.Value;
            var inside = hits.In(box.Left, box.Top, box.Right, box.Bottom);
            Editor.Selection = at.Shift ? before.Union(inside) : [.. inside];
        }
        else
            Drop();
        // only now: the ghosts must stay until the map has changed
        End();
    }

    private void Click(ToolPoint at)
    {
        bool again = lastClick is var (x, y) && Math.Abs(at.X - x) <= SameSpot && Math.Abs(at.Y - y) <= SameSpot;
        lastClick = (at.X, at.Y);
        if (under.Count == 0)
            Editor.Selection = at.Shift ? before : [];
        else if (at.Shift)
            Editor.Selection = before.Contains(under[0]) ? before.Remove(under[0]) : before.Add(under[0]);
        else
        {
            // the same spot again takes the next thing below, and after the last one the first
            int now = again && before.Count == 1 ? under.ToList().IndexOf(before.First()) : -1;
            Editor.Selection = [under[(now + 1) % under.Count]];
        }
    }

    private void Drop()
    {
        var (x, y, copy) = shift;
        var ids = Editor.Selection;
        if ((x, y) == (0, 0))
            return; // a copy right on top of its original would only be lost there
        if (!copy)
            Editor.Apply(StepName.Of("Move", things), s => ObjectEdits.Move(s, ids, x, y));
        else if (Allowed(things.Select(t => ObjectEdits.Shifted(t, x, y))))
        {
            ImmutableArray<int> copies = [];
            Editor.Apply(StepName.Of("Copy", things), s => ObjectEdits.Copy(s, ids, x, y, out copies));
            Editor.Selection = [.. copies];
        }
    }

    public override void Cancel()
    {
        if (Active)
            Editor.Selection = before;
        End();
    }

    public override void Finish() => Cancel();

    private void End()
    {
        Active = false;
        dragging = false;
        things = [];
        under = [];
        Show(ToolPreview.None);
    }
}
