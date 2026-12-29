using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace OpenDMap.App;

/// <summary>Import, for a panel with pictures, and the menu for one of the user's own things in it.</summary>
internal sealed class ImportButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public ImportButton()
    {
        Classes.AddRange(["tool", "icon", "small"]);
        Content = new Icon { Data = Icons.Plus };
        AutomationProperties.SetName(this, "Import pictures");
        Allow(false);
    }

    /// <param name="map">A map is open.</param>
    public void Allow(bool map)
    {
        IsEnabled = map;
        ToolTip.SetTip(this, map ? "Import pictures  Ctrl+P" : ActList.NoMap);
    }

    /// <summary>The menu for one of the user's own things. <paramref name="whyNot"/> says why it can't be deleted.</summary>
    public static void ShowMenu(Control at, string? whyNot, Action delete)
    {
        var entry = new MenuItem { Header = "Delete", IsEnabled = whyNot is null };
        ToolTip.SetTip(entry, whyNot);
        ToolTip.SetShowOnDisabled(entry, true);
        entry.Click += (_, _) => delete();
        var menu = new MenuFlyout { Items = { entry } };
        menu.Opened += (_, _) =>
        {
            // a grey entry doesn't take the keys, and then Esc would not close the menu
            if (whyNot is not null && entry.FindAncestorOfType<MenuFlyoutPresenter>() is { } box)
            {
                box.Focusable = true;
                box.Focus();
            }
        };
        menu.ShowAt(at, true);
    }
}
