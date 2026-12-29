using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Lists what the checks found. It can stay open beside the map.</summary>
public sealed class CheckDialog : Dialog
{
    /// <summary>A finding was clicked.</summary>
    public event Action<Finding>? GoTo;

    public CheckDialog(Task<IReadOnlyList<Finding>> findings) : base("Check", "Close")
    {
        Width = 520;
        Height = 480;
        MinWidth = 320;
        MinHeight = 200;
        var view = new FindingsView(findings);
        view.Picked += finding => GoTo?.Invoke(finding);
        Page = view;
        Opened += (_, _) => FocusAButton();
    }
}
