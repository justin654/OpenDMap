using Avalonia.Controls;

namespace OpenDMap.App;

/// <summary>The bar over the map that says what has just happened, with a button for what may come next.</summary>
internal sealed class MessageBar
{
    private readonly Control bar;
    private readonly TextBlock text;
    private readonly Button button;
    private Func<Task>? next;

    public MessageBar(Control bar, TextBlock text, Button button, Button close, Commands commands)
    {
        (this.bar, this.text, this.button) = (bar, text, button);
        button.Click += (_, _) => commands.Run(() => next?.Invoke() ?? Task.CompletedTask);
        close.Click += (_, _) => Hide();
    }

    public void Show(string message, string? action = null, Func<Task>? run = null)
    {
        next = run;
        text.Text = message;
        button.Content = action;
        button.IsVisible = run is not null;
        bar.IsVisible = true;
    }

    public void Hide() => bar.IsVisible = false;
}
