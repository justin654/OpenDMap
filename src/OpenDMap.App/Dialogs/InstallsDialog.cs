using Avalonia.Controls;
using Avalonia.Controls.Templates;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Lists the installs made in this client and puts the old files back. ShowDialog&lt;bool&gt;: something changed.</summary>
public sealed class InstallsDialog : Dialog
{
    private sealed record Found(IReadOnlyList<InstallRecord> All, InstallRecord? Unfinished);

    private readonly GameClient client;
    private readonly Button putBack, keep;
    private readonly TextBlock head = Text("");
    private readonly ListBox list = new() { Name = "InstallList", Height = 170, Margin = new(0, 8, 0, 0), IsVisible = false };
    private readonly StackPanel shown = new();
    private InstallRecord? unfinished;
    private RevertPlan? plan;
    private (string Path, CheckBox Tick)[] changedSince = [];
    private bool changed, filling;

    /// <summary>Tests put one here that fails.</summary>
    internal Installer Installer { get; set; }

    /// <param name="open">The project that is open; it takes over what it needs before files go.</param>
    public InstallsDialog(GameClient client, MapProject? open = null) : base("Installs", "Close", client.Root)
    {
        this.client = client;
        Installer = new(client, open);
        Width = 640;
        Height = 560;
        MinWidth = 520;
        MinHeight = 400;
        list.ItemTemplate = new FuncDataTemplate<InstallRecord>((record, _) =>
            record is null ? null : TwoLines(record.MapName, $"{When(record.When.ToLocalTime())}, {StateOf(record)}"));
        list.SelectionChanged += async (_, _) =>
        {
            if (!filling)
                await ShowChosen();
        };
        var top = new StackPanel { Children = { head, list } };
        DockPanel.SetDock(top, Dock.Top);
        Page = new DockPanel { Children = { top, new ScrollViewer { Content = shown } } };
        putBack = Action("Put the old files back", PutBack, enter: true);
        keep = Action("Keep the files as they are", KeepAsIs);
        putBack.IsEnabled = keep.IsVisible = false;
        Opened += async (_, _) => await Load();
    }

    private protected override object Unchosen => changed;

    private string StateOf(InstallRecord record) => record.State switch
    {
        InstallState.Done => "installed",
        InstallState.Reverted => "put back",
        _ => record.Id == unfinished?.Id ? "not finished" : "not finished yet", // another OpenDMap may still be writing it
    };

    private async Task Load(string? say = null, bool wrong = true)
    {
        string? before = (list.SelectedItem as InstallRecord)?.Id;
        var found = await Run("Looking…", (_, _) => new Found(Installer.History(), Installer.Unfinished()));
        if (found is not null)
        {
            unfinished = found.Unfinished;
            head.Text = unfinished is not null ? "The last install did not finish."
                : found.All.Count == 0 ? "No installs" : "";
            head.IsVisible = head.Text.Length > 0;
            filling = true;
            list.IsVisible = found.All.Count > 0;
            list.ItemsSource = found.All;
            list.SelectedItem = found.All.FirstOrDefault(r => r.Id == (unfinished?.Id ?? before)) ?? found.All.FirstOrDefault();
            filling = false;
            await ShowChosen();
        }
        if (say is not null)
            ShowMessage(say, wrong);
    }

    /// <summary>What putting the chosen one back would do. If another one is chosen meanwhile, that one follows.</summary>
    private async Task ShowChosen()
    {
        if (Busy)
            return;
        InstallRecord? record;
        do
        {
            record = list.SelectedItem as InstallRecord;
            plan = record is null ? null : await Run("Looking…", (_, _) => Installer.PlanRevert(record));
        } while (record != list.SelectedItem as InstallRecord);
        shown.Children.Clear();
        changedSince = [];
        bool isUnfinished = record is not null && record.Id == unfinished?.Id;
        keep.IsVisible = isUnfinished;
        Closer = isUnfinished ? "Later" : "Close";
        if (plan is not null)
            ShowPlan(plan);
        CanPutBack();
        if (list.IsKeyboardFocusWithin)
            return;
        list.UpdateLayout();
        if (list.ContainerFromIndex(list.SelectedIndex) is { } line)
            line.Focus();
        else
            FocusAButton();
    }

    private void ShowPlan(RevertPlan plan)
    {
        shown.Children.Add(Heading("Putting it back"));
        if (plan.Blocker is not null)
        {
            shown.Children.Add(Text(plan.Blocker));
            return;
        }
        var ticks = new List<(string, CheckBox)>();
        foreach (var files in plan.Files.GroupBy(f => (f.File.Role, f.Case, f.File.OldHash is null))
            .SelectMany(g => g.Count() > FileRows.Most ? [g.ToArray()] : g.Chunk(1)))
        {
            var (file, kind) = files[0];
            var (about, all) = kind switch
            {
                RevertCase.AlreadyBack => ("Already as it was before. Nothing to do.", "as before"),
                RevertCase.StillUsed => ("Stays, used by another install.", "used by another install"),
                RevertCase.ChangedSince => (
                    "Changed since. If you put the old one back, the present one is kept beside the backup.", "changed since"),
                _ when file.OldHash is null => ("Deleted, it was new.", "deleted"),
                _ when file.Role == FileRole.List && plan.Record.NewRow is { } row =>
                    ($"The row for the number {row.Id} is taken out.", ""),
                _ => ("The old one comes back.", "the old ones come back"),
            };
            shown.Children.Add(FileRows.Of(files, file.Role, f => f.File.Path, _ => about, all));
            if (kind != RevertCase.ChangedSince)
                continue;
            var tick = Tick("Put the old one back anyway");
            tick.IsCheckedChanged += (_, _) => CanPutBack();
            shown.Children.Add(tick);
            ticks.AddRange(files.Select(f => (f.File.Path, tick)));
        }
        changedSince = [.. ticks];
        var kept = Text($"The old files are in the client's folder OpenDMap/installs/{plan.Record.Id}.", dim: true);
        kept.Margin = new(0, 10, 0, 0);
        shown.Children.Add(kept);
    }

    private HashSet<string> AlsoChanged => [.. changedSince.Where(c => c.Tick.IsChecked == true).Select(c => c.Path)];

    /// <summary>Nothing to do for one that is back already, or where everything was changed since and nothing is ticked.</summary>
    private void CanPutBack() => putBack.IsEnabled = plan is { Blocker: null } && (AlsoChanged.Count > 0
        || plan.Files.Any(f => f.Case == RevertCase.PutBack
            || f.Case == RevertCase.AlreadyBack && plan.Record.State != InstallState.Reverted));

    private async Task PutBack()
    {
        if (plan is not { } wanted)
            return;
        var also = AlsoChanged;
        changed = true; // also if it stops halfway
        bool done = await Run("Putting the old files back…", (part, _) =>
        {
            Installer.Revert(wanted, also, part);
            return "";
        }, writes: true) is not null;
        bool allBack = wanted.Files.All(f => f.Case != RevertCase.ChangedSince || also.Contains(f.File.Path));
        string back = $"{wanted.Record.MapName} is {(allBack ? "as it was before" : "put back, except what was changed since")}.";
        await Load(done ? $"{back} Restart the game to see it." : Problem, wrong: !done);
    }

    private async Task KeepAsIs()
    {
        if (unfinished is not { } record)
            return;
        bool done = await Run("Closing the install…", (_, _) =>
        {
            Installer.KeepAsIs(record);
            return "";
        }, writes: true) is not null;
        await Load(done ? "The files stay as they are. They can still be put back here." : Problem, wrong: !done);
    }
}
