using System.Collections.Immutable;

namespace OpenDMap.Editing;

public enum CellShape { Brush, Area, Fill }
public enum HeightMode { Set, Raise, Lower }

/// <summary>Changes one field of the cells. The right button does the opposite of the left one, or sets 0.</summary>
public sealed class CellTool(MapEditor editor) : Tool(editor)
{
    private EditGroup? stroke;
    /// <summary>The cells that this stroke has changed already, so that raising by 5 raises by 5.</summary>
    private bool[] touched = [];
    private (int X, int Y) start, last;
    private CellChange change;

    public const int MaxSize = 50;

    public CellField Field { get; set; }
    public CellShape Shape { get; set; }
    public int Size { get; set => field = Math.Clamp(value, 1, MaxSize); } = 1;
    /// <summary>The height or ground type to set, or how much to raise or lower.</summary>
    public int Value { get; set; }
    public HeightMode Mode { get; set; }
    /// <summary>In Blocked and GroundTypes, flips Left-click to free/zero cells and Right-click to block/set.</summary>
    public bool Erase { get; set; }
    public SymmetryMode Symmetry { get; set; }
    /// <summary>Alt and a click took this value from the map; <see cref="Value"/> has it already.</summary>
    public event Action<int>? Picked;

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        var (x, y) = start = last = CellAt(at);
        if (at.Alt)
        {
            if (Field is CellField.Blocked or CellField.SurfaceFlag || !Editor.State.Places.Contains(x, y))
                return;
            var cell = Editor.State.Cells[x, y];
            Value = Field == CellField.Height ? cell.Height : cell.GroundType;
            Picked?.Invoke(Value);
            return;
        }
        change = Change(at.Right);
        if (Shape == CellShape.Brush)
            stroke = Editor.Begin(Step);
        Active = true;
        if (stroke is not null)
        {
            touched = new bool[Editor.State.Cells.Width * Editor.State.Cells.Height];
            Paint(at.Shift && LastEnd<(int X, int Y)>() is { } from ? [from, .. Line(from, start)] : [start]);
        }
        ShowPlace(at);
    }

    private CellChange Change(bool right)
    {
        bool inv = Field != CellField.Height && Erase ? !right : right;
        return Field switch
        {
            CellField.Blocked or CellField.SurfaceFlag => new(Field, inv ? 0 : 1),
            CellField.Height when Mode != HeightMode.Set => new(Field, right == (Mode == HeightMode.Raise) ? -Value : Value, Add: true),
            _ => new(Field, inv ? 0 : Value),
        };
    }

    /// <summary>What the undo list says.</summary>
    private string Step => change switch
    {
        { Field: CellField.Blocked, Value: 0 } => "Free cells",
        { Field: CellField.Blocked } => "Block cells",
        { Field: CellField.SurfaceFlag, Value: 0 } => "Unflag cells",
        { Field: CellField.SurfaceFlag } => "Flag cells",
        { Field: CellField.GroundType } => $"Ground type {change.Value}",
        { Add: false } => $"Height {change.Value}",
        _ => $"{(change.Value < 0 ? "Lower" : "Raise")} by {Math.Abs((long)change.Value)}",
    };

    public override void Move(ToolPoint at)
    {
        var cell = CellAt(at);
        if (stroke is not null && cell != last)
            Paint(Line(last, cell));
        last = cell;
        ShowPlace(at);
    }

    public override void Up(ToolPoint at)
    {
        if (!Active)
            return;
        Move(at);
        Active = false;
        if (stroke is not null)
            EndStroke(keep: true);
        else if (Shape == CellShape.Fill)
            Editor.Apply(Step, s => CellEdits.Fill(s, start.X, start.Y, change));
        else
            Editor.Apply(Step, s =>
            {
                foreach (var rect in Editing.Symmetry.Areas(Symmetry, s.Places, Between(start, last)))
                    s = CellEdits.Area(s, rect, change);
                return s;
            });
        ShowPlace(at);
    }

    public override void Cancel() => End(keep: false);
    public override void Finish() => End(keep: true);

    private void End(bool keep)
    {
        Active = false;
        EndStroke(keep);
        Show(ToolPreview.None);
    }

    private void EndStroke(bool keep)
    {
        var done = stroke;
        stroke = null;
        touched = [];
        if (done is null)
            return;
        if (keep)
        {
            done.Commit();
            KeepEnd(last);
        }
        done.Dispose();
    }

    private (int X, int Y) CellAt(ToolPoint at) => Editor.State.Places.CellAt(at.X, at.Y);

    private static CellRect Between((int X, int Y) a, (int X, int Y) b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    /// <summary>With an even size the cell under the mouse is the one right after the middle.</summary>
    private CellRect Brush((int X, int Y) cell)
    {
        int left = cell.X - Size / 2, top = cell.Y - Size / 2;
        return CellEdits.OnMap(Editor.State, new(left, top, left + Size - 1, top + Size - 1));
    }

    private void Paint(IEnumerable<(int X, int Y)> path)
    {
        int width = Editor.State.Cells.Width;
        var cells = new List<(int, int)>();
        foreach (var step in path)
        {
            var brush = Brush(step);
            for (int y = brush.Top; y <= brush.Bottom; y++)
                for (int x = brush.Left; x <= brush.Right; x++)
                    foreach (var (mx, my) in Editing.Symmetry.Cells(Symmetry, Editor.State.Places, x, y, clampInside: true))
                        if (!touched[my * width + mx])
                        {
                            touched[my * width + mx] = true;
                            cells.Add((mx, my));
                        }
        }
        if (cells.Count > 0)
            stroke!.Apply(s => CellEdits.Set(s, cells, change));
    }

    /// <summary>Without the first cell. Each touches the next with a side, so nobody can walk through a blocked line.</summary>
    private static IEnumerable<(int X, int Y)> Line((int X, int Y) from, (int X, int Y) to)
    {
        var (x, y) = from;
        long wide = Math.Abs((long)to.X - x), high = Math.Abs((long)to.Y - y);
        for (long i = 0, j = 0; i < wide || j < high;)
        {
            if ((1 + 2 * i) * high < (1 + 2 * j) * wide)
                (x, i) = (x + Math.Sign(to.X - x), i + 1);
            else
                (y, j) = (y + Math.Sign(to.Y - y), j + 1);
            yield return (x, y);
        }
    }

    private void ShowPlace(ToolPoint at)
    {
        var cell = CellAt(at);
        var area = Shape switch
        {
            CellShape.Brush => Brush(cell),
            CellShape.Area when Active => CellEdits.OnMap(Editor.State, Between(start, cell)),
            _ => CellEdits.OnMap(Editor.State, Between(cell, cell)),
        };
        bool beside = area.Right < area.Left || area.Bottom < area.Top;
        Show(ToolPreview.None with { Cells = at.Shift ? LineTo(cell) : [], Area = beside ? null : area });
    }

    private ImmutableArray<(int X, int Y)> LineTo((int X, int Y) cell)
    {
        if (Active || Shape != CellShape.Brush || LastEnd<(int X, int Y)>() is not { } from)
            return [];
        ImmutableArray<(int X, int Y)> line = [.. Line(from, cell).Prepend(from).Where(c => Editor.State.Places.Contains(c.X, c.Y))];
        // an equal list would count as another preview
        return line.IsEmpty ? [] : line.SequenceEqual(Preview.Cells) ? Preview.Cells : line;
    }
}
