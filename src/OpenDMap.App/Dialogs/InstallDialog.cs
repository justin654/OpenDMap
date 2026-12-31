using Avalonia.Controls;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

public enum InstallResult { Cancelled, Installed, WantsCopy, WantsExport }

/// <summary>Shows what an install changes in the client, and does it: ShowDialog&lt;InstallResult&gt;.</summary>
public sealed class InstallDialog : Dialog
{
    private sealed record Preview(FilePlan? Plan, IReadOnlyList<string> Blockers);

    private readonly MapProject project;
    private readonly GameClient client;
    private readonly ClientFacts facts;
    private readonly Func<byte[]>? makeMinimap;
    /// <summary>The map as it was when the dialog opened, so that what is shown is what is installed.</summary>
    private readonly MapState state;
    private readonly Button install, again, copy, export;
    private readonly CheckBox minimapBox;
    private readonly StackPanel shown = new();
    private readonly FindingsView check;
    private CheckBox[] ticks = [];
    private FilePlan? plan;
    private byte[]? cachedMinimap;

    /// <summary>Tests put one here that fails.</summary>
    internal Installer Installer { get; set; }

    public InstallDialog(MapProject project, GameClient client, ClientFacts facts, Task<IReadOnlyList<Finding>> findings,
        Action<Finding>? goTo = null, Func<byte[]>? makeMinimap = null)
        : base($"Install {project.Info.Name}", "Cancel", client.Root)
    {
        this.project = project;
        this.client = client;
        this.facts = facts;
        this.makeMinimap = makeMinimap;
        state = project.Editor.State;
        Installer = new(client);
        Width = 640;
        Height = 600;
        MinWidth = 520;
        MinHeight = 340;
        uint[] mapIds = MinimapPlan.MapIdsFor(project, client);
        minimapBox = new CheckBox
        {
            Name = "MinimapCheck",
            Content = $"Include in-game minimap radar (ani/MiniMap + {mapIds.FirstOrDefault()}.dds)",
            IsVisible = makeMinimap is not null && mapIds.Length > 0,
            IsChecked = makeMinimap is not null && mapIds.Length > 0 && project.Info.Kind != ProjectKind.Change,
            Margin = new(0, 0, 0, 10),
        };
        minimapBox.IsCheckedChanged += async (_, _) => await MakePlan();
        check = new(findings);
        if (goTo is not null)
            check.Picked += goTo;
        var content = new StackPanel();
        if (minimapBox.IsVisible)
            content.Children.Add(minimapBox);
        content.Children.Add(shown);
        content.Children.Add(Heading("Check"));
        content.Children.Add(check);
        Page = new ScrollViewer { Content = content };
        install = Action("Install", Install, enter: true);
        again = Action("Look again", () => MakePlan());
        copy = Action("Make a copy", () => Finish(InstallResult.WantsCopy));
        export = Action("Export instead", () => Finish(InstallResult.WantsExport));
        install.IsEnabled = again.IsVisible = copy.IsVisible = export.IsVisible = false;
        Opened += async (_, _) => await MakePlan();
    }

    /// <summary>Works out what an install would change. <paramref name="wrong"/> is what went wrong before; it stays to be read.</summary>
    private async Task MakePlan(string? wrong = null)
    {
        bool withMinimap = minimapBox.IsVisible && minimapBox.IsChecked == true;
        var preview = await Run(state.Paint is null ? "Looking…" : "Making the pictures…", (part, stop) =>
        {
            if (Installer.NoAccess() is { } reason)
                return new Preview(null, [reason]);
            if (Installer.Unfinished() is not null) // the planner would take its files for someone else's
                return new(null, ["The last install did not finish. Settle that first, under Installs."]);
            var found = Planner.ForInstall(project, state, client, facts, Installer.History(), part, stop);
            if (withMinimap && makeMinimap is not null)
            {
                try
                {
                    cachedMinimap ??= makeMinimap();
                }
                catch (Exception e) when (OpenDMap.Formats.FileProblems.Is(e))
                {
                    cachedMinimap = [];
                }
                found = MinimapPlan.AddToPlan(found, project, client, cachedMinimap, intoClient: true);
            }
            return new(found, found.Blockers.IsEmpty ? Installer.Blockers(found) : found.Blockers);
        });
        if (wrong is not null)
            ShowMessage(wrong);
        shown.Children.Clear();
        ticks = [];
        plan = preview is { Blockers.Count: 0 } ? preview.Plan : null;
        copy.IsVisible = preview?.Blockers.Any(b => b.Contains("Make a copy")) == true; // as the reason says
        again.IsVisible = export.IsVisible = plan is null;
        if (plan is not null)
            ShowPlan(plan);
        else if (preview is not null)
        {
            shown.Children.Add(Heading("It can't be installed now", first: true));
            foreach (string reason in preview.Blockers)
                shown.Children.Add(Note(reason));
        }
        CanInstall();
        if (ticks is [var first, ..])
            first.Focus();
        else
            FocusAButton();
    }

    private void ShowPlan(FilePlan plan)
    {
        if (!plan.AlsoChanges.IsEmpty)
        {
            var also = Text(AlsoChanges([.. plan.AlsoChanges]));
            var own = ButtonFor("Make a copy with its own number", () => Finish(InstallResult.WantsCopy));
            own.Margin = new(0, 6, 0, 14);
            shown.Children.Add(also);
            shown.Children.Add(own);
        }
        shown.Children.Add(Heading("This changes in the client", first: true));
        var root = Text(client.Root, dim: true);
        root.Margin = new(0, 0, 0, 4);
        shown.Children.Add(root);
        foreach (var files in plan.Files.GroupBy(f => f.Role))
            shown.Children.Add(FileRows.Of([.. files], files.Key, f => f.Path,
                f => $"{f.Why} ({(f.There ? "already there" : Sizes(f.Old, f.New))})", Sum([.. files])));
        if (!plan.Ticks.IsEmpty)
        {
            shown.Children.Add(Heading("Tick this to go on"));
            ticks = [.. plan.Ticks.Select(Tick)];
            foreach (var tick in ticks)
            {
                tick.IsCheckedChanged += (_, _) => CanInstall();
                shown.Children.Add(tick);
            }
            check.Unfold(); // this client has another map there, so its old problems are new here
        }
        shown.Children.Add(Heading("Notes"));
        foreach (string note in plan.Notes)
            shown.Children.Add(Note(note));
    }

    private void CanInstall() => install.IsEnabled = plan is not null && ticks.All(t => t.IsChecked == true);

    private static string Sizes(byte[]? old, byte[] now) =>
        old is null ? $"new, {Size(now.Length)}"
        : Size(old.Length) == Size(now.Length) ? Size(now.Length) : $"{Size(old.Length)} → {Size(now.Length)}";

    private static string Sum(PlannedFile[] files)
    {
        int there = files.Count(f => f.There);
        string size = Size(files.Where(f => !f.There).Sum(f => (long)f.New.Length));
        return there == 0 ? size : there == files.Length ? "already there" : $"{size}, {there} of them already there";
    }

    internal static string AlsoChanges(uint[] numbers)
    {
        if (numbers is [var one])
            return $"Also changes map {one}, which uses the same file.";
        var (named, last) = numbers.Length > 9 ? (numbers[..8], $"{numbers.Length - 8} more") : (numbers[..^1], $"{numbers[^1]}");
        return $"Also changes maps {string.Join(", ", named)} and {last}, which use the same file.";
    }

    private async Task Install()
    {
        if (plan is not { } wanted || !ticks.All(t => t.IsChecked == true)) // the installer itself doesn't know the ticks
            return;
        if (await Run("Writing…", (part, stop) => Installer.Install(wanted, part, stop, KeepOn), writes: true, canStop: true) is not null)
            Finish(InstallResult.Installed);
        else if (Problem is not null) // stopped, everything is as it was
            await MakePlan(Problem);
    }
}
