using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;

namespace OpenDMap.App;

/// <summary>Something the user can do. Its button, its menu entry, its tip and its keys all come from here.</summary>
/// <param name="Menu">The menu it stands in; <see cref="Menus"/> says where.</param>
/// <param name="WhyNot">
/// Gives null if it can be done now, and an empty text if it has no meaning now; then its keys may belong to another act.
/// </param>
internal sealed record Act(string Menu, string Name, Func<string?> WhyNot, Action Do, KeyGesture[] Keys)
{
    /// <summary>What it would do right now, such as "Undo Place".</summary>
    public Func<string?>? Now { get; init; }
    /// <summary>Optional second tooltip line explaining what the option does without changing <see cref="Tip"/>.</summary>
    public string? Detail { get; init; }
    /// <summary>For an entry with a tick.</summary>
    public Func<bool>? IsOn { get; init; }
    /// <summary>For an entry that opens a menu of its own.</summary>
    public Func<IEnumerable<Act>>? Inside { get; init; }
    /// <summary>These keys also work while something is typed.</summary>
    public bool InText { get; init; }
    /// <summary>Also while the mouse is dragging.</summary>
    public bool InDrag { get; init; }
    /// <summary>A list that has the focus keeps these keys.</summary>
    public bool NotInLists { get; init; }

    public string Text => Now?.Invoke() ?? Name;
    public string Tip() => $"{Text}  {string.Join("+", Keys[0].ToString().Split('+').Select(KeyText))}";

    private static string KeyText(string key) =>
        key switch { "OemPlus" => "+", "OemMinus" => "-", ['D', >= '0' and <= '9'] => key[1..], _ => key };
}

/// <summary>All that can be done, with the controls that do it.</summary>
internal sealed class ActList
{
    public const string StillBusy = "Still busy", NoMap = "No map open";

    private readonly List<Act> acts = [];
    private readonly List<(Control Control, Act Act)> controls = [];

    public IReadOnlyList<Act> All => acts;
    /// <summary>Why the act can't be done now.</summary>
    public event Action<string>? Refused;

    /// <param name="control">Null if a panel has the button and sees to it by itself.</param>
    public Act Add(Control? control, string menu, string name, Func<string?> whyNot, Action action, string keys,
        bool inText = false, bool inDrag = false, bool notInLists = false, Func<string?>? now = null, Func<bool>? isOn = null,
        string? detail = null)
    {
        var act = new Act(menu, name, whyNot, action, KeysOf(keys))
        {
            InText = inText, InDrag = inDrag, NotInLists = notInLists, Now = now, IsOn = isOn, Detail = detail,
        };
        acts.Add(act);
        if (control is not null)
            Tie(control, act);
        return act;
    }

    private static KeyGesture[] KeysOf(string keys) => [.. keys.Split(' ').Select(KeyGesture.Parse)];

    /// <summary>One more control for the same act.</summary>
    public void Tie(Control control, Act act)
    {
        controls.Add((control, act));
        if (control is Button button and not CheckBox)
            button.Click += (_, _) => Use(act);
    }

    public void Use(Act act)
    {
        if (act.WhyNot() is { } why)
            Refused?.Invoke(why);
        else
            act.Do();
    }

    /// <summary>The first act that has these keys and a meaning now.</summary>
    public Act? Find(KeyEventArgs e, bool dragging, bool typing, bool listed) => acts.FirstOrDefault(a =>
        a.Keys.Any(k => k.Key == e.Key && k.KeyModifiers == e.KeyModifiers)
        && (dragging ? a.InDrag : typing ? a.InText : !(listed && a.NotInLists)) && a.WhyNot() != "");

    /// <summary>Leaves controls as they are that only have to wait, or the window would flicker with every bit of slow work.</summary>
    public bool Calm { get; set; }

    /// <summary>Turns the controls on or off. The tip of one that is off says why.</summary>
    public void Update()
    {
        foreach (var (control, act) in controls)
        {
            if (control is ContentControl { Content: Control })
                AutomationProperties.SetName(control, act.Text); // an icon says nothing to a screen reader
            if (act.IsOn is not null && control is Avalonia.Controls.Primitives.ToggleButton toggle and not CheckBox)
                toggle.IsChecked = act.IsOn();
            string? why = act.WhyNot();
            if (Calm && why == StillBusy)
                continue;
            control.IsEnabled = why is null;
            ToolTip.SetTip(control, why is { Length: > 0 } ? why : act.Detail is { } d ? $"{act.Tip()}\n{d}" : act.Tip());
        }
    }
}
