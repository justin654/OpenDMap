using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>A row of <see cref="LayerPanel"/>: an eye, an icon or a small picture, the name, and a number at the right.</summary>
internal sealed class LayerRow : Border
{
    private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock number = new() { Classes = { "dim", "figures" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ThumbnailBox? picture;

    private LayerRow(MapLayers kind, Control sign)
    {
        Kind = kind;
        Classes.Add("layer");
        var parts = new Grid { ColumnDefinitions = new("Auto,28,*,Auto"), ColumnSpacing = 6, Children = { Eye, sign, name, number } };
        for (int i = 0; i < parts.Children.Count; i++)
            Grid.SetColumn(parts.Children[i], i);
        Child = parts;
        Eye.IsCheckedChanged += (_, _) =>
        {
            Classes.Set("hidden", Eye.IsChecked != true);
            Switched?.Invoke(this);
        };
    }

    /// <summary>One that is always there.</summary>
    /// <param name="full">The name in the menu, if it says more.</param>
    public LayerRow(MapLayers kind, Geometry icon, string text, string? full = null) : this(kind, new Icon { Data = icon })
    {
        name.Text = text;
        Eye.Name = kind + "Box";
        Eye.Content = full ?? text;
    }

    /// <summary>One for a background.</summary>
    public LayerRow(int item) : this(item, new(28, full: true) { Height = 18 })
    {
    }

    private LayerRow(int item, ThumbnailBox picture) : this(MapLayers.Backgrounds, picture)
    {
        (Item, this.picture) = (item, picture);
        Classes.Add("takes");
        Focusable = true;
    }

    public MapLayers Kind { get; }
    /// <summary>The Id of the background, or 0.</summary>
    public int Item { get; }
    /// <summary>Its layer as in <see cref="Editing.LayerEdits.Rows"/>. Null for what is on top of every map.</summary>
    public int? Layer { get; set; }
    /// <summary>The .pul of the background.</summary>
    public string File { get; private set; } = "";
    /// <summary>What it says isn't shown, but a screen reader reads it.</summary>
    public CheckBox Eye { get; } = new() { Classes = { "eye" }, IsChecked = true };

    public string? Text => name.Text;
    public string? Number { get => number.Text; set => number.Text = value; }
    public bool IsLit { get => Classes.Contains("lit"); set => Classes.Set("lit", value); }

    /// <summary>The eye was opened or closed.</summary>
    public event Action<LayerRow>? Switched;

    /// <summary>With the frame around several in one layer, of which this may be the first or the last.</summary>
    public void Show(string text, string file, bool first, bool last)
    {
        (name.Text, Eye.Content) = (text, text);
        BorderBrush = first && last ? Brushes.Transparent : Colours.Edge;
        BorderThickness = new(1, first ? 1 : 0, 1, last ? 1 : 0);
        File = file;
        ToolTip.SetTip(this, file);
    }

    public void ShowPicture(Func<CancellationToken, Task<Thumbnail?>>? ask) => picture?.Show(ask);
}
