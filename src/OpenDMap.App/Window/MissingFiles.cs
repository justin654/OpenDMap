using Avalonia.Controls;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>The button in the status line that says how many files of the map are missing, and the list behind it.</summary>
internal sealed class MissingFiles(Button button)
{
    public OpenMap? Map
    {
        private get;
        set
        {
            field = value;
            Show();
        }
    }

    public void Show()
    {
        int count = Map?.Scene.Missing.Values.Sum() ?? 0;
        button.IsVisible = count > 0;
        button.Content = $"{count} missing";
    }

    public void ShowList()
    {
        if (Map is null)
            return;
        string files = string.Join("\n", Map.Scene.Missing.Take(500).Select(m => m.Value > 1 ? $"{m.Key}  ({m.Value} times)" : m.Key));
        new Flyout
        {
            Content = new ScrollViewer
            {
                MaxHeight = 360, MaxWidth = 560,
                Content = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Text = "Missing or not readable:\n\n" + files },
            },
        }.ShowAt(button);
    }
}
