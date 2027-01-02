using Avalonia.Controls;
using OpenDMap.Client;

namespace OpenDMap.App;

/// <summary>Asks for the name and number of a copy: ShowDialog&lt;(string Name, uint Number)?&gt;.</summary>
public sealed class CopyMapDialog : Dialog
{
    /// <param name="from">The name of the map that is copied.</param>
    public CopyMapDialog(GameClient client, string from) : base("Copy under a new number", "Cancel", client.Root)
    {
        Fit(440);
        var fields = new NameAndNumber(client, FreeName(client, from));
        Page = new StackPanel { Children = { Row("Name", fields.Name), Row("Number", fields.Number) } };
        Action("Make the copy", async () =>
        {
            if (await Run("Looking at the client…", (_, _) => "") is not null && fields.Get() is { } chosen)
                Finish(chosen);
        }, enter: true);
        fields.Name.ClearSelectionOnLostFocus = false; // the window takes the focus away for a moment when it comes up
        Opened += (_, _) =>
        {
            fields.Name.Focus();
            fields.Name.SelectAll();
        };
    }

    /// <summary>The name with the first number behind it that is free, keeping a "_new" suffix at the end.</summary>
    private static string FreeName(GameClient client, string from)
    {
        bool isNew = Formats.DMapFile.StemEndsWithNew(from);
        string core = isNew ? from[..^4] : from;
        string start = core[..Math.Min(core.Length, isNew ? 33 : 37)];
        string suffix = isNew ? "_new" : "";
        for (int n = 2; n < 100; n++)
            if (NameAndNumber.ProblemOf(client, $"{start}{n}{suffix}") is null)
                return $"{start}{n}{suffix}";
        return from; // the field says what is wrong with it
    }
}
