namespace OpenDMap.App;

/// <summary>Shows other sizes while the mouse holds an edge. They are kept when it lets go, unless they are cancelled.</summary>
internal sealed class EdgeDrag(PanelArea area)
{
    private (PanelEdge Edge, PanelLayout Before)? held;

    public bool Active => held is not null;

    public void Watch(PanelEdge edge)
    {
        edge.Began += () => held = (edge, area.Layout);
        edge.Ended += Keep;
    }

    public void Cancel()
    {
        if (held is not var (edge, before))
            return;
        held = null;
        area.Layout = area.Layout.WithSizes(before);
        edge.LetGo();
    }

    private void Keep()
    {
        if (held is not var (_, before))
            return;
        held = null;
        var now = area.Layout;
        if (now != before)
            area.Change(layout => layout.WithSizes(now));
    }
}
