using Avalonia.Controls;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>The version, the license and what OpenDMap is made with.</summary>
public sealed class AboutDialog : Dialog
{
    public AboutDialog() : base("About OpenDMap", "Close")
    {
        Width = 680;
        Height = 560;
        MinWidth = 420;
        MinHeight = 320;
        var top = new StackPanel
        {
            Margin = new(0, 0, 0, 8),
            Children =
            {
                Heading($"OpenDMap {typeof(AboutDialog).Assembly.GetName().Version!.ToString(3)}", first: true),
                Text("© 2026 OpenDMap contributors. GPL v3 or later, no warranty.", dim: true),
            },
        };
        DockPanel.SetDock(top, Dock.Top);
        var texts = new TabControl { ItemsSource = new[] { Tab("License", "LICENSE"), Tab("Libraries", "THIRD-PARTY-NOTICES.md") } };
        Page = new DockPanel { Children = { top, texts } };
    }

    private static TabItem Tab(string name, string file) => new()
    {
        Header = name,
        Content = new ScrollViewer { Content = new SelectableTextBlock { Text = EmbeddedText.Read(file), FontSize = 12,
            TextWrapping = TextWrapping.Wrap } },
    };
}
