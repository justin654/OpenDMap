using Avalonia.Controls;

namespace OpenDMap.App;

public static class Ask
{
    /// <summary>
    /// A question with buttons; Enter takes the first. Gives the number of the one chosen, from 0, or -1 if it was closed.
    /// </summary>
    public static async Task<int> Choose(Window owner, string text, params string[] buttons) =>
        await new Question(text, buttons).ShowDialog<int?>(owner) ?? -1; // null: Windows shut down under it

    private sealed class Question : Dialog
    {
        public Question(string text, string[] buttons) : base("OpenDMap")
        {
            Fit(440);
            Page = Text(text);
            for (int i = 0; i < buttons.Length; i++)
            {
                int chosen = i;
                Action(buttons[i], () => Finish(chosen), enter: i == 0);
            }
            Opened += (_, _) => FocusAButton();
        }

        private protected override object Unchosen => -1;
    }
}
