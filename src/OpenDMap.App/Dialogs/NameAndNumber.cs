using Avalonia.Controls;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>The name and number of a map the client doesn't have yet. What is wrong shows below each field while typing.</summary>
internal sealed class NameAndNumber
{
    private readonly GameClient client;

    public TextBox Name { get; } = new() { Name = "NameBox", MaxLength = 100 };
    public TextBox Number { get; } = new() { Name = "NumberBox", MaxLength = 20 };

    public NameAndNumber(GameClient client, string name)
    {
        this.client = client;
        Name.Text = name;
        Number.Text = MapProject.FreeNumber(client).ToString();
        // an empty box is only a mistake when the button is pressed
        Name.TextChanged += (_, _) => Dialog.Mark(Name, Typed(Name).Length == 0 ? null : NameProblem);
        Number.TextChanged += (_, _) => Dialog.Mark(Number, NumberProblem);
    }

    /// <summary>Null as long as something is wrong; then the field is marked and has the focus.</summary>
    public (string Name, uint Number)? Get()
    {
        Dialog.Mark(Name, NameProblem);
        Dialog.Mark(Number, NumberProblem);
        if (NameProblem is null && NumberProblem is null)
            return (Typed(Name), uint.Parse(Typed(Number)));
        (NameProblem is null ? Number : Name).Focus();
        return null;
    }

    public static string Typed(TextBox box) => box.Text?.Trim() ?? "";

    private string? NameProblem => ProblemOf(client, Typed(Name));

    private string? NumberProblem => !uint.TryParse(Typed(Number), out uint number) || number == 0 ? "Type a whole number, such as 10000."
        : client.Maps.FirstOrDefault(m => m.Id == number) is { } taken ? $"This number already belongs to {GameText.NameOf(taken.File)}."
        : null;

    public static string? ProblemOf(GameClient client, string name)
    {
        try
        {
            return MapProject.NameProblem(client, name);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return $"The client can't be read now. {e.Message}";
        }
    }
}
