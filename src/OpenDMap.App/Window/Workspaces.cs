using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>
/// Which panels can be seen. What the user arranges is kept, what the program brings to the front is only shown until the next start.
/// </summary>
internal sealed class Workspaces
{
    private readonly PanelArea area;
    private readonly PanelFile file;
    /// <summary>What the user made of the workspace, or its usual layout.</summary>
    private PanelLayout kept;

    /// <param name="height">Of the inside of the window, as far as it is known yet.</param>
    public Workspaces(PanelArea area, string file, double height)
    {
        this.area = area;
        this.file = PanelFile.Load(file);
        Show(height);
        area.Changed += by => this.file.Kept[Now] = kept = by(kept);
    }

    public Workspace Now => file.Workspace;
    /// <summary>The user chose one, perhaps the same again.</summary>
    public event Action? Changed;

    /// <summary>All panels are hidden, until something opens one.</summary>
    public bool OnlyMap { get => area.OnlyMiddle; set => area.OnlyMiddle = value; }

    /// <summary>Its layout as the user left it, else the usual one for a window of this height.</summary>
    [MemberNotNull(nameof(kept))]
    public void Show(double height)
    {
        OnlyMap = false;
        area.Layout = kept = file.Kept.GetValueOrDefault(Now) ?? UsualPanels.For(Now, height);
    }

    public void Choose(Workspace workspace, double height)
    {
        if (workspace != Now)
        {
            file.Workspace = workspace;
            Show(height);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// A tool of that workspace was taken. What is below the map stays as high as it is, or folded. If the user arranged the workspace
    /// before but not this one, the panels stay where they are too.
    /// </summary>
    /// <param name="front">What the tool needs, if anything.</param>
    /// <param name="still">The mouse is on a panel at the side, so nothing there may move away.</param>
    public void Follow(Workspace workspace, double height, PanelKind? front, bool still)
    {
        if (workspace == Now)
            return;
        var (before, usual) = (area.Layout, UsualPanels.For(workspace, height));
        if (!file.Kept.ContainsKey(workspace) && file.Kept.TryGetValue(Now, out var arranged))
            file.Kept[workspace] = arranged.For(usual);
        bool open = HasBottom && before.Bottom[0].Groups[0].Open;
        file.Workspace = workspace;
        kept = file.Kept.GetValueOrDefault(workspace) ?? usual;
        var shown = still ? kept.FoldLike(before, PanelKind.Properties) : kept;
        if (!shown.Bottom.IsEmpty)
            shown = shown.SetOpen(new(PanelSide.Bottom, 0, 0), open);
        if (!shown.Bottom.IsEmpty && !before.Bottom.IsEmpty)
            shown = shown.SetSize(PanelSide.Bottom, 0, before.Bottom[0].Size);
        area.Layout = front is { } kind ? shown.ToFront(kind) : shown;
        Changed?.Invoke();
    }

    /// <summary>Back to the usual layout. It is kept while another workspace is arranged, or a tool would bring that one's here.</summary>
    public void Reset(double height)
    {
        file.Kept.Remove(Now);
        if (file.Kept.Count > 0)
            file.Kept[Now] = UsualPanels.For(Now, height);
        Show(height);
    }

    /// <summary>By the program. Opening a panel takes room from the map, so that needs <paramref name="open"/>.</summary>
    public void Reveal(PanelKind kind, bool open)
    {
        if (open)
        {
            OnlyMap = false;
            area.Layout = area.Layout.Open(kind);
            area.UpdateLayout(); // or a panel that was never seen can't take the keys yet
        }
        else if (!InFront(kind) && !HasKeys(area.Layout.At(area.Layout.Find(kind)).Front))
            area.Layout = area.Layout.ToFront(kind);
    }

    /// <summary>By the user, from the menu: opens it, or closes it if it can be seen.</summary>
    public void Switch(PanelKind kind)
    {
        bool seen = InFront(kind);
        OnlyMap = false;
        area.Change(layout => seen ? layout.Close(kind) : layout.Open(kind));
    }

    /// <summary>There are panels below the map, open or folded.</summary>
    public bool HasBottom => area.Layout.Bottom.Any(area.Layout.Shows);
    public bool BottomIsOpen => !OnlyMap && HasBottom && area.Layout.Bottom[0].Groups[0].Open;

    /// <summary>By the user: folds what is below the map, or opens it.</summary>
    public void SwitchBottom()
    {
        bool open = !BottomIsOpen;
        OnlyMap = false;
        area.Change(layout => layout.SetOpen(new(PanelSide.Bottom, 0, 0), open));
    }

    /// <summary>It can be seen now.</summary>
    public bool InFront(PanelKind kind) => !OnlyMap && !area.Layout.Closed.Contains(kind)
        && area.Layout.At(area.Layout.Find(kind)) is { Open: true } group && group.Front == kind;

    /// <summary>
    /// The panel Ctrl+F is for: the one that has the keys, else of those that can be seen the one of the tool, else the first.
    /// </summary>
    public PanelKind ToFindIn(ToolKind? tool)
    {
        PanelKind[] all = [PanelKind.Maps, PanelKind.Library, PanelKind.Textures];
        var wanted = tool switch { ToolKind.Paint => PanelKind.Textures, ToolKind.Place => PanelKind.Library, _ => PanelKind.Maps };
        return all.OrderByDescending(HasKeys).ThenByDescending(InFront).ThenByDescending(k => k == wanted).First();
    }

    public void Save() => file.Save();

    /// <summary>In the panel or in its header.</summary>
    private bool HasKeys(PanelKind kind) => TopLevel.GetTopLevel(area)?.FocusManager?.GetFocusedElement() is ILogical at
        && area.Panels.Single(p => p.Kind == kind).IsLogicalAncestorOf(at);
}
