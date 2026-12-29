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

    public Workspace Now { get; } = Workspace.Objects;

    /// <summary>Its layout as the user left it, else the usual one for a window of this height.</summary>
    [MemberNotNull(nameof(kept))]
    public void Show(double height) => area.Layout = kept = file.Kept.GetValueOrDefault(Now) ?? UsualPanels.For(Now, height);

    /// <summary>By the program. Opening a panel takes room from the map, so that needs <paramref name="open"/>.</summary>
    public void Reveal(PanelKind kind, bool open)
    {
        if (open)
        {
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
        area.Change(layout => seen ? layout.Close(kind) : layout.Open(kind));
    }

    /// <summary>It can be seen now.</summary>
    public bool InFront(PanelKind kind) => !area.Layout.Closed.Contains(kind)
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
