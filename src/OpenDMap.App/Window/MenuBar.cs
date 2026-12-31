using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace OpenDMap.App;

/// <summary>The menus at the top of the window. Each is brought up to date when it opens, not with every edit.</summary>
internal sealed class MenuBar : Menu
{
    public MenuBar()
    {
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !IsOpen)
                return;
            Close(); // all of it, not only the last menu
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            if (e.Source is not Entry entry || entry.Act.Inside is not null)
                return;
            Home?.Focus(); // first, for some acts give the keys to a field
            Used?.Invoke(entry.Act);
        });
    }

    protected override Type StyleKeyOverride => typeof(Menu);

    /// <summary>Has the keys when no menu is open.</summary>
    public Control? Home { get; set; }
    /// <summary>The tool in the hand needs Alt, which otherwise opens the bar when it is let go.</summary>
    public Func<bool>? AltIsTaken { get; set; }
    public event Action<Act>? Used;

    public void Fill(IEnumerable<Act> all)
    {
        var acts = all.ToLookup(a => (a.Menu, a.Name));
        foreach (var (name, entries) in Menus.All)
        {
            var menu = new MenuItem { Header = "_" + name };
            PopulateItems(menu, name, entries, acts);
            menu.SubmenuOpened += (_, e) =>
            {
                if (e.Source == menu)
                    Update(menu);
            };
            Items.Add(menu);
        }
    }

    private static void PopulateItems(MenuItem parent, string menuName, IEnumerable<string> entries, ILookup<(string Menu, string Name), Act> acts)
    {
        foreach (string text in entries)
        {
            if (text == "-")
            {
                parent.Items.Add(new Separator());
            }
            else if (Menus.Submenus.TryGetValue((menuName, text), out var subEntries))
            {
                var sub = new SubMenu(text);
                PopulateItems(sub, menuName, subEntries, acts);
                sub.SubmenuOpened += (_, e) =>
                {
                    if (e.Source == sub)
                        Update(sub);
                };
                parent.Items.Add(sub);
            }
            else
            {
                foreach (var act in acts[(menuName, text.TrimEnd('…'))])
                    parent.Items.Add(new Entry(act, text));
            }
        }
    }

    public override void Open()
    {
        if (IsOpen || AltIsTaken?.Invoke() != true)
            base.Open();
        else
            RaiseEvent(new RoutedEventArgs(ClosedEvent, this)); // or the letters of the menus stay underlined
    }

    public override void Close()
    {
        base.Close();
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not ILogical at || this.IsLogicalAncestorOf(at))
            Home?.Focus();
    }

    /// <summary>A line is shown only between two entries.</summary>
    private static void Update(MenuItem menu)
    {
        Separator? line = null;
        bool any = false;
        foreach (var item in menu.Items)
            if (item is Separator next)
            {
                next.IsVisible = false;
                line = any ? next : null;
            }
            else if (item is SubMenu sub)
            {
                Update(sub);
                sub.IsVisible = sub.Items.OfType<Control>().Any(c => c.IsVisible && c is not Separator);
                if (!sub.IsVisible)
                    continue;
                line?.IsVisible = true;
                line = null;
                any = true;
            }
            else if (item is Entry entry)
            {
                entry.Update();
                if (!entry.IsVisible)
                    continue;
                line?.IsVisible = true;
                line = null;
                any = true;
            }
    }

    private sealed class SubMenu : MenuItem
    {
        public SubMenu(string title)
        {
            Title = title;
            Header = title.Replace("_", "__");
        }

        public string Title { get; }
        protected override Type StyleKeyOverride => typeof(MenuItem);
    }

    private sealed class Entry : MenuItem
    {
        private readonly string text;

        public Entry(Act act, string text)
        {
            (Act, this.text) = (act, text);
            InputGesture = act.Keys.FirstOrDefault();
            if (act.IsOn is not null)
                ToggleType = MenuItemToggleType.CheckBox;
        }

        public Act Act { get; }

        protected override Type StyleKeyOverride => typeof(MenuItem);

        public void Update()
        {
            string? why = Act.WhyNot();
            IsVisible = why != "";
            IsEnabled = why is null;
            ToolTip.SetTip(this, why);
            Header = (Act.Now?.Invoke() ?? text).Replace("_", "__"); // one alone would mark the letter after it
            IsChecked = Act.IsOn?.Invoke() == true;
            if (Act.Inside is null)
                return;
            Items.Clear();
            foreach (var act in Act.Inside())
            {
                var entry = new Entry(act, act.Name);
                entry.Update();
                Items.Add(entry);
            }
        }
    }
}
