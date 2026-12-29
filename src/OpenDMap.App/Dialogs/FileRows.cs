using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>
/// The files of an install or export, each with its path and something about it. Many of one kind are one line, which opens
/// with a click.
/// </summary>
internal static class FileRows
{
    /// <summary>So many files still have a line each.</summary>
    public const int Most = 3;

    /// <param name="files">All of one role.</param>
    /// <param name="all">What is said about all of them, if they are one line.</param>
    public static Control Of<T>(IReadOnlyList<T> files, FileRole role, Func<T, string> path, Func<T, string> about, string all)
    {
        Control Row(T file) => Dialog.TwoLines(path(file), about(file));
        var rows = new StackPanel();
        if (files.Count <= Most)
        {
            rows.Children.AddRange(files.Select(Row));
            return rows;
        }
        string name = $"{NameOf(role)}  {files.Count}, {all}";
        var line = new Button { Content = "▸  " + name, Background = Brushes.Transparent, BorderThickness = default, Padding = new(0, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        var list = new ListBox { MaxHeight = 200, IsVisible = false,
            ItemTemplate = new FuncDataTemplate<T>((file, _) => file is null ? null : Row(file)) };
        line.Click += (_, _) =>
        {
            list.ItemsSource ??= files;
            list.IsVisible = !list.IsVisible;
            line.Content = (list.IsVisible ? "▾  " : "▸  ") + name;
        };
        rows.Children.AddRange([line, list]);
        return rows;
    }

    private static string NameOf(FileRole role) => role switch
    {
        FileRole.Picture => "Pictures", FileRole.Table => "Lists of pictures", FileRole.Ground => "Grounds", FileRole.Map => "Maps",
        _ => "Other files",
    };
}
