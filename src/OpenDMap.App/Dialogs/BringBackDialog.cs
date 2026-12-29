using Avalonia.Controls;
using Avalonia.Controls.Templates;
using OpenDMap.Editing;

namespace OpenDMap.App;

public enum LostChoice { BringBack, ThrowAway, Later }

/// <summary>
/// Offers projects left behind by a crash: ShowDialog&lt;(LostProject? Which, LostChoice Choice)&gt;; closed means Later.
/// </summary>
public sealed class BringBackDialog : Dialog
{
    public BringBackDialog(IReadOnlyList<LostProject> lost) : base("Unsaved work", "Later")
    {
        Fit(480);
        var list = new ListBox { Name = "LostList", MaxHeight = 260, Margin = new(0, 10, 0, 0), ItemsSource = lost, SelectedIndex = 0,
            IsVisible = lost.Count > 1 };
        list.ItemTemplate = new FuncDataTemplate<LostProject>((one, _) => one is null ? null
            : TwoLines($"{one.Name} from {When(one.When)}", Home(one)));
        string question = lost is [var only] ? $"Bring back {only.Name} from {When(only.When)}?" : "Which map should come back?";
        var page = new StackPanel { Children = { Text("OpenDMap closed unexpectedly. " + question), list } };
        if (lost.Count == 1)
        {
            var home = Text(Home(lost[0]), dim: true);
            home.Margin = new(0, 6, 0, 0);
            page.Children.Add(home);
        }
        Page = page;
        Action("Bring back", () =>
        {
            if (list.SelectedItem is LostProject chosen)
                Finish(((LostProject?)chosen, LostChoice.BringBack));
        }, enter: true);
        Action("Throw away", async () =>
        {
            if (list.SelectedItem is not LostProject chosen)
                return;
            string sure = $"Throw away the unsaved work on {chosen.Name} from {When(chosen.When)}? It can't be brought back after that.";
            if (await Ask.Choose(this, sure, "Keep it", "Throw away") == 1)
                Finish(((LostProject?)chosen, LostChoice.ThrowAway));
        });
        Opened += (_, _) => FocusAButton();
    }

    private protected override object Unchosen => ((LostProject?)null, LostChoice.Later);

    private static string Home(LostProject lost) => lost.RealPath ?? "Never saved as a project";
}
