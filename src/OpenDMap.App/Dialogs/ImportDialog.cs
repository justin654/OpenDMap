using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using PixelRect = OpenDMap.Editing.PixelRect;

namespace OpenDMap.App;

/// <summary>Makes things for the game out of the user's pictures; the result is an <see cref="ImportResult"/>, or null.</summary>
public sealed class ImportDialog : Dialog
{
    private readonly OpenMap map;
    private readonly ImmutableArray<string> files;
    private readonly (int X, int Y) cell;
    private readonly RadioButton[] kinds =
        [Choice("Object"), Choice("Texture"), Choice("Stamp"), Choice("Background"), Choice("Ground picture")];
    private readonly RadioButton together = Choice("One animation"), single = Choice("Single objects");
    private readonly RadioButton standing = Choice("Standing"), lying = Choice("Lying");
    private readonly RadioButton stretch = Choice("Stretch"), keep = Choice("Keep shape");
    private readonly TextBox name = new() { Name = "NameBox" };
    private readonly NumberBox size = Number("SizeBox", 100, 5, 1000), tolerance = new("ToleranceBox", 68) { Value = 20, Minimum = 0, Maximum = 100 };
    private readonly NumberBox time = Number("TimeBox", 100, PictureImport.MinTime, 10000);
    private readonly NumberBox across = Number("DriftAcross", 0, -500, 500), down = Number("DriftDown", 0, -500, 500);
    private readonly ComboBox side = new() { Name = "SideBox", Width = 110, ItemsSource = (int[])[128, 256, 512, 1024], SelectedIndex = 1 };
    private readonly ComboBox through = new() { Name = "ThroughBox", Width = 80, ItemsSource = (string[])["None", "Pick"] };
    private readonly Border pickedColour = new() { Name = "PickedColour", Width = 22, Height = 22, CornerRadius = new(3),
        BorderBrush = Colours.Track, BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox repeat = new() { Name = "RepeatBox", Content = "Repeat", IsChecked = true };
    private readonly TextBlock about = new() { Classes = { "dim" }, Margin = new(0, 6, 0, 0) };
    private readonly ImportPreview preview = new();
    private readonly List<(Control Row, Func<bool> When)> rows = [];
    private readonly Button import;

    private ImportSource? source;
    private bool mapThere;
    /// <summary>The small frames without the picked colour.</summary>
    private ImmutableArray<Picture> cleared = [];
    private Picture? shown;
    private (byte B, byte G, byte R)? colour;
    /// <summary>In pixels of the small frames. Null until it is moved.</summary>
    private Point? foot;
    /// <summary>The name the dialog suggested. If another one is in the box, the user typed it.</summary>
    private string given = "";

    /// <param name="files">At least one, with their full paths.</param>
    /// <param name="cell">The map around it is shown behind the picture.</param>
    public ImportDialog(OpenMap map, ImportKind kind, IReadOnlyList<string> files, (int X, int Y) cell) : base("Import", "Cancel")
    {
        this.map = map;
        this.cell = cell;
        (this.files, bool alikeNames) = ImportSource.InOrder(files);
        (alikeNames ? together : single).IsChecked = true;
        standing.IsChecked = true;
        stretch.IsChecked = true;
        kinds[(int)kind].IsChecked = true;
        through.SelectedIndex = 0;
        Fit(730);
        Page = Layout();
        import = Action("Import", Import, enter: true);
        import.IsEnabled = false;
        Listen();
        Opened += (_, _) => Open(kind);
    }

    /// <summary>What a picture of the whole ground would cover, or null if the map has no ground.</summary>
    private PaintBase? Ground => map.Ground;
    /// <summary>Why such paint can't be written, in words for the user.</summary>
    internal Func<PaintBase, GroundPaint, string?> WhyNotPaint { get; init; } = (ground, paint) => GroundBaker.WhyNot(ground, paint);

    private ImportKind Kind => (ImportKind)Array.FindIndex(kinds, k => k.IsChecked == true);
    private bool Together => files.Length > 1 && Kind == ImportKind.Object && together.IsChecked == true;
    /// <summary>Only one thing is made, so its name and foot can be chosen.</summary>
    private bool One => files.Length == 1 || Together;
    private (int Width, int Height) GroundSize => OpenMap.Whole(map.Scene) is var all ? (all.Width, all.Height) : default;

    private static RadioButton Choice(string text) => new() { Content = text };

    private static NumberBox Number(string name, int value, int least, int most) =>
        new(name) { Value = value, Minimum = least, Maximum = most };

    private static StackPanel Beside(params Control[] parts)
    {
        var all = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        all.Children.AddRange(parts);
        return all;
    }

    private Grid Layout()
    {
        var kindRow = Beside(kinds);
        kindRow.Margin = new(0, 0, 0, 14);
        Grid.SetColumnSpan(kindRow, 2);

        var fields = new StackPanel { Margin = new(20, 0, 0, 0), [Grid.ColumnProperty] = 1, [Grid.RowProperty] = 1 };
        void Add(string text, Control control, Func<bool> when)
        {
            if (control is not TextBox)
                control.HorizontalAlignment = HorizontalAlignment.Left;
            var row = Row(text, control);
            row.ColumnDefinitions[0].Width = new(100);
            if (control is Panel parts && text.Length > 0)
                AutomationProperties.SetName(parts.Children[0], text);
            rows.Add((row, when));
            fields.Children.Add(row);
        }
        var toleranceText = new TextBlock { Text = "Tolerance", VerticalAlignment = VerticalAlignment.Center };
        Add("", Beside(together, single), () => files.Length > 1 && Kind == ImportKind.Object);
        Add("Name", name, () => One && Kind != ImportKind.GroundPicture);
        Add("Size", WithUnit(size, "%"), () => Kind == ImportKind.Object);
        Add("Size", side, () => Kind == ImportKind.Texture);
        var seeRow = Beside(through, pickedColour, toleranceText, tolerance);
        seeRow.Spacing = 10;
        Add("See-through", seeRow, () => Kind == ImportKind.Object);
        Add("Time", WithUnit(time, "ms"), () => One && Kind == ImportKind.Object && source?.Picture.Frames.Length > 1);
        Add("", Beside(standing, lying), () => Kind == ImportKind.Object);
        Add("", repeat, () => Kind == ImportKind.Background);
        Add("Drift across", across, () => Kind == ImportKind.Background);
        Add("Drift down", down, () => Kind == ImportKind.Background);
        Add("Ground", new TextBlock { Text = SizeText(GroundSize), Margin = new(0, 5, 0, 0) }, () => Kind == ImportKind.GroundPicture);
        Add("", Beside(stretch, keep), () => Kind == ImportKind.GroundPicture);
        AutomationProperties.SetName(tolerance, "Tolerance");
        rows.AddRange([(pickedColour, () => through.SelectedIndex == 1), (toleranceText, () => through.SelectedIndex == 1),
            (tolerance, () => through.SelectedIndex == 1)]);

        var left = new StackPanel { Children = { preview, about }, [Grid.RowProperty] = 1 };
        return new() { ColumnDefinitions = new("Auto,*"), RowDefinitions = new("Auto,*"), Children = { kindRow, left, fields } };
    }

    private static StackPanel WithUnit(NumberBox box, string unit)
    {
        var row = Beside(box, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
        row.Spacing = 6;
        return row;
    }

    private static string SizeText((int Width, int Height) size) => $"{size.Width} × {size.Height}";

    private void Listen()
    {
        foreach (var choice in kinds.Append(together).Append(single))
            choice.IsCheckedChanged += (_, _) =>
            {
                // each change raises two events, and at the first one two choices are still on, or none
                if (kinds.Count(k => k.IsChecked == true) == 1 && together.IsChecked != single.IsChecked)
                    _ = Load();
            };
        foreach (var box in (NumberBox[])[size, across, down])
            box.ValueChanged += (_, _) => Update();
        foreach (var choice in (ToggleButton[])[repeat, stretch])
            choice.IsCheckedChanged += (_, _) => Update();
        side.SelectionChanged += (_, _) => ShowPicture();
        time.ValueChanged += (_, _) => ShowPicture();
        tolerance.ValueChanged += (_, _) => ClearColour();
        through.SelectionChanged += (_, _) =>
        {
            if (through.SelectedIndex == 0)
                colour = null;
            ClearColour();
        };
        preview.Picked += (x, y) =>
        {
            byte[] pixels = source!.Small[0].Pixels;
            int at = (y * source.Small[0].Width + x) * 4;
            colour = (pixels[at], pixels[at + 1], pixels[at + 2]);
            ClearColour();
        };
        preview.FootMoved += to => foot = to;
        preview.FootReset += () =>
        {
            foot = null;
            Update();
        };
        name.TextChanged += (_, _) => Mark(name, NameProblem);
    }

    private void Open(ImportKind wanted)
    {
        foreach (var kind in Enum.GetValues<ImportKind>())
        {
            string? whyNot = WhyNot(kind);
            kinds[(int)kind].IsEnabled = whyNot is null;
            ToolTip.SetTip(kinds[(int)kind], whyNot);
        }
        if (map.State.Version < 1006)
        {
            lying.IsEnabled = false;
            ToolTip.SetTip(lying, "This map can't hold lying objects");
        }
        if (kinds[(int)wanted].IsEnabled)
            _ = Load();
        else
            kinds[(int)ImportKind.Object].IsChecked = true;
        kinds[(int)Kind].Focus();
    }

    /// <summary>Why the pictures can't become this, in words for the user.</summary>
    private string? WhyNot(ImportKind kind)
    {
        if (kind is ImportKind.Background or ImportKind.GroundPicture && files.Length > 1)
            return "Only one picture";
        if (kind is ImportKind.Object or ImportKind.Background)
            return null;
        if (Ground is not { } ground)
            return "This map's ground is missing";
        return kind == ImportKind.GroundPicture ? WhyNotPaint(ground, Covered(ground.Stamp)) : null;
    }

    /// <summary>Paint as it would be with one picture over the whole ground, to ask whether that can be written.</summary>
    private static GroundPaint Covered(GroundStamp under)
    {
        var none = GroundPaint.None(under);
        ImmutableArray<PaintTile?> row = [.. Enumerable.Repeat(new PaintTile([new(0, PaintPlane.Full)]), none.Columns)];
        return none with
        {
            Sources = [new(PaintKind.Picture, [OwnFiles.Picture([])], 0, 0, under.Columns * under.PieceSize, under.Rows * under.PieceSize)],
            Tiles = [.. Enumerable.Repeat(row, none.Rows)],
        };
    }

    /// <summary>Reads what the choices need, if that isn't there yet.</summary>
    private async Task Load()
    {
        Suggest();
        if (Busy)
            return; // the call that is reading looks again when it is done
        while (source?.Together != Together)
        {
            bool all = Together, first = !mapThere;
            var frame = OpenMap.Still(map.Scene, map.State.Paint);
            var read = await Run("Reading the pictures…", (progress, stop) =>
            {
                var found = ImportSource.Read(files, all, progress, stop);
                int longer = Math.Max(found.Picture.Frames[0].Width, found.Picture.Frames[0].Height);
                return Tuple.Create(found, first ? ImportSource.DrawMap(map.Files, frame, cell, longer, stop) : []);
            });
            source = read?.Item1;
            if (read is null && all != Together)
                continue; // the choice has changed meanwhile
            if (read is null)
                break;
            if (first)
                preview.SetMap(read.Item2);
            mapThere = true;
            foot = null;
            colour = null;
            through.SelectedIndex = 0;
            time.Value = read.Item1.Picture.Time;
        }
        import.IsEnabled = source is not null;
        ClearColour();
    }

    private static int Side(double length) => Math.Max(1, (int)Math.Round(length));

    private void ClearColour()
    {
        cleared = source is null ? [] : ImportChoices.Cleared(source.Small, colour, Whole(tolerance));
        ShowPicture();
    }

    /// <summary>Another picture is shown now, not only another place or size.</summary>
    private void ShowPicture()
    {
        shown = source?.Small[0];
        if (shown is not null && Kind == ImportKind.Texture)
            shown = OwnPictures.Repeating(shown, (int)side.SelectedItem!);
        preview.SetFrames(Kind == ImportKind.Object ? cleared : shown is null ? [] : [shown], Whole(time));
        Update();
    }

    private void Update()
    {
        foreach (var (row, when) in rows)
            row.IsVisible = when();
        pickedColour.Background = colour is var (b, g, r) ? new SolidColorBrush(Color.FromRgb(r, g, b)) : Colours.Well;
        ToolTip.SetTip(pickedColour, colour is var (b2, g2, r2) ? $"#{r2:X2}{g2:X2}{b2:X2}" : "Click a colour in the picture");
        about.Text = null;
        if (source is null)
            return;
        var (width, height) = (source.Picture.Frames[0].Width, source.Picture.Frames[0].Height);
        preview.Movable = Kind == ImportKind.Object && One;
        preview.Picks = Kind == ImportKind.Object && through.SelectedIndex == 1;
        about.Text = SizeText((width, height));
        if (Kind == ImportKind.Object)
        {
            ShowObject();
            if (through.SelectedIndex == 1 && colour is null && about.Text is { } text && !text.Contains("empty"))
                about.Text = text + "  ·  Click a colour in the picture";
        }
        else if (Kind == ImportKind.Stamp)
            preview.Stand(new(0, 0, shown!.Width, shown.Height), source.Ratio, new(shown.Width / 2.0, shown.Height / 2.0));
        else if (Kind == ImportKind.Texture)
        {
            about.Text = SizeText((shown!.Width, shown.Height));
            preview.Arrange(new(0, 0, shown.Width, shown.Height), new(shown.Width * 2, shown.Height * 2), repeats: true);
        }
        else if (Kind == ImportKind.Background)
            ShowBackground(width, height);
        else
        {
            var place = GroundPlace(width, height);
            preview.Arrange(new(place.Left, place.Top, place.Width, place.Height), new(GroundSize.Width, GroundSize.Height),
                repeats: false);
        }
    }

    private void ShowObject()
    {
        if (PictureEdits.Seen(cleared) is not { } seen)
        {
            preview.SetFrames([], 100);
            about.Text = "This picture is empty";
            return;
        }
        double part = OwnPictures.PossibleSize(seen, Whole(size) / 100.0 * source!.Ratio);
        var box = new Rect(seen.Left, seen.Top, seen.Right - seen.Left, seen.Bottom - seen.Top);
        about.Text = SizeText((Side(box.Width * part), Side(box.Height * part)));
        var usual = OwnPictures.FootOf(seen);
        preview.Stand(box, part, foot ?? new(usual.X, usual.Y));
    }

    private void ShowBackground(int width, int height)
    {
        var area = new Size(GroundSize.Width, GroundSize.Height);
        var picture = new Size(width, height);
        bool repeats = repeat.IsChecked == true;
        if (repeats)
        {
            int piece = map.Project.Info.PieceSize;
            picture = new(OwnPictures.RepeatedSide(width, piece), OwnPictures.RepeatedSide(height, piece));
            area = new(Math.Min(area.Width, picture.Width * 3), Math.Min(area.Height, picture.Height * 3)); // more would only be smaller
        }
        preview.Arrange(new Rect(area).CenterRect(new(picture)), area, repeats);
    }

    /// <summary>Where a picture of this size lies on the ground.</summary>
    private (int Left, int Top, int Width, int Height) GroundPlace(int width, int height)
    {
        var (wide, high) = GroundSize;
        if (stretch.IsChecked == true)
            return (0, 0, wide, high);
        double part = Math.Min((double)wide / width, (double)high / height);
        int newWidth = Side(width * part), newHeight = Side(height * part);
        return ((wide - newWidth) / 2, (high - newHeight) / 2, newWidth, newHeight);
    }

    private static int Whole(NumberBox box) => (int)(box.Value ?? box.Minimum);

    private IEnumerable<string> Taken(OwnKind kind) => map.State.Own.Where(t => t.Kind == kind).Select(t => t.Name);

    private static OwnKind Becomes(ImportKind kind) => kind switch
    {
        ImportKind.Object => OwnKind.Object,
        ImportKind.Texture => OwnKind.Texture,
        ImportKind.Background => OwnKind.Background,
        _ => OwnKind.Picture,
    };

    /// <summary>A name for what is made of this file.</summary>
    private string NameOf(string file, IEnumerable<string> taken)
    {
        string stem = Path.GetFileNameWithoutExtension(file).Trim();
        if (Together)
            stem = stem.TrimEnd("0123456789 _-.()".ToCharArray());
        if (Kind == ImportKind.Object)
            stem = OwnPictures.TableName(stem) ?? "";
        return OwnPictures.Free(stem.Length == 0 ? "picture" : stem, Becomes(Kind), taken);
    }

    private void Suggest()
    {
        string typed = name.Text ?? "";
        if (typed == given)
            name.Text = given = NameOf(files[0], Taken(Becomes(Kind)));
        name.MaxLength = Kind == ImportKind.Object ? OwnPictures.NameLength : 60;
        Mark(name, NameProblem);
    }

    private string? NameProblem => string.IsNullOrWhiteSpace(name.Text) ? "Type a name"
        : Kind == ImportKind.Object && OwnPictures.TableName(name.Text) is null ? "Only a to z, 0 to 9, - and _" : null;

    private async Task Import()
    {
        if (source is not { } now || now.Together != Together)
            return;
        if (One && Kind != ImportKind.GroundPicture && NameProblem is not null)
        {
            name.Focus();
            return;
        }
        if (await Run("Making the pictures…", Choices(now).Make) is { } result)
            Finish(result);
        else
            _ = Load(); // the choices may have changed meanwhile
    }

    private ImportChoices Choices(ImportSource now)
    {
        var picture = now.Picture.Frames[0];
        return new(Kind, now, files, Names())
        {
            Lying = Kind == ImportKind.Object && lying.IsChecked == true,
            Clear = colour,
            Tolerance = Whole(tolerance),
            Size = Whole(size) / 100.0,
            Foot = One && foot is { } at ? (at.X * now.Ratio, at.Y * now.Ratio) : null,
            Time = One && now.Picture.Frames.Length > 1 ? Whole(time) : null,
            Side = (int)side.SelectedItem!,
            PieceSize = map.Project.Info.PieceSize,
            Ground = GroundSize,
            Repeats = repeat.IsChecked == true,
            Moves = (Whole(across), Whole(down)),
            Place = GroundPlace(picture.Width, picture.Height),
        };
    }

    private string[] Names()
    {
        var taken = Taken(Becomes(Kind)).ToList();
        if (Kind == ImportKind.GroundPicture)
            return [NameOf(files[0], taken)];
        if (One)
        {
            string typed = name.Text!.Trim();
            return [OwnPictures.Free(Kind == ImportKind.Object ? OwnPictures.TableName(typed)! : typed, Becomes(Kind), taken)];
        }
        int before = taken.Count;
        foreach (string file in files)
            taken.Add(NameOf(file, taken));
        return [.. taken.Skip(before)];
    }
}
