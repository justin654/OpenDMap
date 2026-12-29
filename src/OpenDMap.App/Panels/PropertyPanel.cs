using System.Collections.Immutable;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>
/// Shows what is selected and lets its values be changed, for several things all at once. Enter, or leaving a field, makes one
/// undo step.
/// </summary>
public sealed class PropertyPanel : UserControl
{
    /// <summary>
    /// A value as text. <paramref name="With"/> gives the thing with another value, or throws a <see cref="FormatException"/> with
    /// words for the user. With <paramref name="IsPlace"/> several things shouldn't get the same.
    /// </summary>
    private sealed record Field(string Name, string Unit, Func<MapThing, string> Show, Func<MapThing, string, MapThing> With,
        bool IsPlace = false);

    private sealed record Line(Field Field, TextBox Box);

    private readonly StackPanel rows = new() { Spacing = 2, Margin = new(0, 0, 12, 0) };
    private readonly List<Line> lines = [];
    private MapEditor? editor;
    /// <summary>What the rows were made for.</summary>
    private (ImmutableHashSet<int>? Selection, MapState? State) seen;
    private Placed[] shown = [];

    public PropertyPanel()
    {
        Content = new ScrollViewer { Content = rows };
        Fill([]);
    }

    public MapEditor? Editor
    {
        set
        {
            if (editor is not null)
                editor.Changed -= Update;
            editor = value;
            if (editor is not null)
                editor.Changed += Update;
            seen = default;
            Update();
        }
    }

    public Thumbnails? Pictures { get; set; }

    /// <summary>The button under the fields.</summary>
    public event Action? DeleteWanted;
    /// <summary>Enter finished a field: the keys are for the map again, or Ctrl+Z would only undo letters.</summary>
    public event Action? Entered;

    private void Update()
    {
        if (editor is null)
        {
            Fill([]);
            return;
        }
        var (selection, state) = (editor.Selection, editor.State);
        // skip edits of cells and paint: looking for the things takes a while on a full map
        if (ReferenceEquals(seen.Selection, selection) && seen.State is { } old && old.Exits == state.Exits && old.Lying == state.Lying
            && old.Objects == state.Objects && old.Layers == state.Layers)
            return;
        seen = (selection, state);
        Placed[] chosen = [.. MapTools.SelectedIn(editor)];
        if (chosen.Length > 0 && chosen.Select(p => p.Id).SequenceEqual(shown.Select(p => p.Id)))
        {
            shown = chosen;
            foreach (var line in lines)
                if (!line.Box.IsFocused)
                    Reset(line);
        }
        else
            Fill(chosen);
    }

    private void Fill(Placed[] chosen)
    {
        shown = []; // a field that loses the focus now must not change anything
        lines.Clear();
        rows.Children.Clear();
        if (chosen.Length == 0)
        {
            rows.Children.Add(new TextBlock { Classes = { "dim" }, Text = "Nothing selected", Margin = new(0, 6, 0, 0) });
            return;
        }
        shown = chosen;
        if (chosen is [var one])
            ShowHead(one.Thing);
        else
        {
            rows.Children.Add(new TextBlock { Classes = { "head" }, Text = $"{chosen.Length} selected", Margin = new(0, 4, 0, 4) });
            foreach (var kind in chosen.GroupBy(p => KindOf(p.Thing)))
                rows.Children.Add(new TextBlock { Text = $"{kind.Count()} × {kind.Key}" });
        }
        // different kinds of things have no fields in common
        if (chosen.Select(p => (p.Thing.GetType(), (p.Thing as EffectObject)?.Turn is null)).Distinct().Count() == 1)
            foreach (var field in FieldsOf(chosen[0].Thing).Where(f => chosen.Length == 1 || !f.IsPlace))
                Add(field);
        var delete = new Button { Content = "Delete", Margin = new(0, 14, 0, 0), Focusable = false };
        delete.Click += (_, _) => DeleteWanted?.Invoke();
        rows.Children.Add(delete);
    }

    private static string KindOf(MapThing thing) => thing switch
    {
        CoverObject { OnGround: true } => "lying picture",
        CoverObject => "picture",
        SceneObject => "scene",
        EffectObject => "effect",
        SoundObject => "sound",
        Exit => "exit",
        _ => "background",
    };

    private void ShowHead(MapThing thing)
    {
        var item = LibraryItem.Of(thing);
        string kind = KindOf(thing);
        rows.Children.Add(new TextBlock { Classes = { "head" }, Text = char.ToUpperInvariant(kind[0]) + kind[1..],
            Margin = new(0, 4, 0, 4) });
        if (thing is CoverObject or SceneObject)
        {
            var picture = new ThumbnailBox(104) { HorizontalAlignment = HorizontalAlignment.Left };
            picture.Show(Pictures, item);
            rows.Children.Add(picture);
        }
        if (thing is Exit || item is null)
            return;
        rows.Children.Add(new SelectableTextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap });
        if (item.Table.Length > 0)
            rows.Children.Add(new SelectableTextBlock { Classes = { "dim" }, Text = item.Table, TextWrapping = TextWrapping.Wrap });
    }

    private void Add(Field field)
    {
        var box = new TextBox();
        var line = new Line(field, box);
        lines.Add(line);
        rows.Children.Add(new TextBlock { Text = field.Unit.Length > 0 ? $"{field.Name} ({field.Unit})" : field.Name, Classes = { "dim" },
            Margin = new(0, 8, 0, 0) });
        rows.Children.Add(box);
        Reset(line);
        box.LostFocus += (_, _) => Apply(line);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Reset(line);
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (Apply(line))
                    Entered?.Invoke();
                else
                    box.SelectAll();
            }
        };
    }

    /// <summary>Null if they aren't all alike.</summary>
    private string? Common(Field field) => shown.Select(p => field.Show(p.Thing)).Distinct().Take(2).ToArray() is [var one] ? one : null;

    private void Reset(Line line)
    {
        if (shown.Length == 0)
            return;
        string? common = Common(line.Field);
        line.Box.Text = common ?? "";
        line.Box.PlaceholderText = common is null ? "different" : null;
        Dialog.Mark(line.Box, null);
    }

    /// <summary>Changes the things. Gives false if the text can't be used; the field then says why.</summary>
    private bool Apply(Line line)
    {
        if (shown.Length == 0 || editor is null || editor.Busy || !lines.Contains(line))
            return true;
        string text = line.Box.Text?.Trim() ?? "";
        if (text == (Common(line.Field) ?? ""))
        {
            Dialog.Mark(line.Box, null);
            return true;
        }
        try
        {
            line.Field.With(shown[0].Thing, text);
        }
        catch (FormatException e)
        {
            Dialog.Mark(line.Box, e.Message);
            return false;
        }
        editor.Apply(line.Field.Name,
            s => ObjectEdits.Replace(s, shown.Select(p => p.Id).ToHashSet(), thing => line.Field.With(thing, text)));
        Reset(line);
        return true;
    }

    private Field[] FieldsOf(MapThing thing) => thing switch
    {
        CoverObject =>
        [
            Cell<CoverObject>(t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<CoverObject>("Stands on", "cells", t => $"{t.BaseWidth} x {t.BaseHeight}",
                (t, text) => Whole(text, 2, 0, 999) is var n ? t with { BaseWidth = n[0], BaseHeight = n[1] } : t),
            Of<CoverObject>("Fine position", "pixels", t => $"{-t.OffsetX}, {-t.OffsetY}",
                (t, text) => Whole(text, 2, -99999, 99999) is var n ? t with { OffsetX = -n[0], OffsetY = -n[1] } : t),
            Of<CoverObject>("Time per picture", "ms", t => $"{t.FrameInterval}",
                (t, text) => t with { FrameInterval = Whole(text, 1, 0, 999999)[0] }),
        ],
        SceneObject => [Cell<SceneObject>(t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y })],
        Exit =>
        [
            Cell<Exit>(t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<Exit>("Number", "", t => $"{t.Number}", (t, text) => t with { Number = Whole(text, 1, 0, int.MaxValue)[0] }),
        ],
        EffectObject effect =>
        [
            Position<EffectObject>(t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            .. effect.Turn is null ? (Field[])[] :
            [
                Turn("Turn", t => [t.RotateX, t.RotateY, t.RotateZ], (t, n) => t with { RotateX = n[0], RotateY = n[1], RotateZ = n[2] }),
                Turn("Size", t => [t.ScaleX, t.ScaleY, t.ScaleZ], (t, n) => t with { ScaleX = n[0], ScaleY = n[1], ScaleZ = n[2] }),
            ],
        ],
        SoundObject =>
        [
            Position<SoundObject>(t => (t.X, t.Y), (t, x, y) => t with { X = x, Y = y }),
            Of<SoundObject>("Range", "pixels", t => $"{t.Range}", (t, text) => t with { Range = Whole(text, 1, 0, 999999)[0] }),
            Of<SoundObject>("Volume", "", t => $"{t.Volume}", (t, text) => t with { Volume = Whole(text, 1, 0, 999999)[0] }),
        ],
        _ => [],
    };

    private static Field Of<T>(string name, string unit, Func<T, string> show, Func<T, string, T> with, bool isPlace = false)
        where T : MapThing => new(name, unit, t => show((T)t), (t, text) => with((T)t, text), isPlace);

    private Field Cell<T>(Func<T, (int X, int Y)> at, Func<T, int, int, T> with) where T : MapThing =>
        Place("Cell", "", at, with, places => (places.Width, places.Height));

    private Field Position<T>(Func<T, (int X, int Y)> at, Func<T, int, int, T> with) where T : MapThing =>
        Place("Position", "pixels", at, with, places => (places.PixelWidth, places.PixelHeight));

    private Field Place<T>(string name, string unit, Func<T, (int X, int Y)> at, Func<T, int, int, T> with,
        Func<MapGeometry, (int Width, int Height)> size) where T : MapThing =>
        Of<T>(name, unit, t => $"{at(t).X}, {at(t).Y}", (t, text) =>
        {
            var (n, (width, height)) = (Whole(text, 2, int.MinValue, int.MaxValue), size(editor!.State.Places));
            return n[0] >= 0 && n[1] >= 0 && n[0] < width && n[1] < height ? with(t, n[0], n[1])
                : throw new FormatException($"0, 0 to {width - 1}, {height - 1}");
        }, isPlace: true);

    private static Field Turn(string name, Func<EffectTurn, float[]> numbers, Func<EffectTurn, float[], EffectTurn> with) =>
        Of<EffectObject>(name, "x, y, z",
            t => string.Join(", ", numbers(t.Turn!).Select(n => n.ToString(CultureInfo.InvariantCulture))),
            (t, text) => t with { Turn = with(t.Turn!, Numbers(text)) });

    private static int[] Whole(string text, int count, int least, int most)
    {
        string[] parts = text.Split([',', ' ', ';', 'x', '×'], StringSplitOptions.RemoveEmptyEntries);
        int[] numbers = [.. parts.Select(p => int.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n
            : (int?)null).OfType<int>()];
        if (numbers.Length != parts.Length || numbers.Length != count)
            throw new FormatException(count == 1 ? "One whole number" : "Two whole numbers, such as 3, 5");
        return numbers.All(n => n >= least && n <= most) ? numbers
            : throw new FormatException(most == int.MaxValue ? $"{least} or more" : $"{least} to {most}");
    }

    private static float[] Numbers(string text)
    {
        string[] parts = text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        float[] numbers = [.. parts.Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out float n)
            && float.IsFinite(n) ? n : (float?)null).OfType<float>()];
        return numbers.Length == 3 && parts.Length == 3 ? numbers : throw new FormatException("Three numbers, such as 1, 1, 0.5");
    }
}
