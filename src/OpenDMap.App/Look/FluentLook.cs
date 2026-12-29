using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>
/// The colours and sizes under the names that the templates of the Fluent theme ask for. Many names there only stand for another
/// one, and changing that other one changes nothing.
/// </summary>
internal sealed class FluentLook : ResourceDictionary
{
    private const string Over = "PointerOver", Pressed = "Pressed", Disabled = "Disabled";

    public FluentLook()
    {
        AddTexts();
        AddButtons();
        AddFields();
        AddTicks();
        AddLists();
        AddTabs();
        AddSliders();
        AddMenus();
        AddSizes();
    }

    private void Add(string name, IBrush normal, IBrush over, IBrush pressed, IBrush disabled)
    {
        this[name] = normal;
        this[name + Over] = over;
        this[name + Pressed] = pressed;
        this[name + Disabled] = disabled;
    }

    private void Add(string name, IBrush always) => Add(name, always, always, always, always);

    private void AddTexts()
    {
        this["SystemControlForegroundBaseHighBrush"] = Colours.Text;
        this["SystemControlFocusVisualPrimaryBrush"] = Colours.Focus;
        this["SystemControlFocusVisualSecondaryBrush"] = Colours.Line;
        this["ToolTipBackground"] = Colours.Raised;
        this["ToolTipBorderBrush"] = Colours.Edge;
        this["ToolTipForeground"] = Colours.Text;
    }

    private void AddButtons()
    {
        Add("ButtonBackground", Colours.Button, Colours.ButtonHover, Colours.Raised, Colours.Panel);
        Add("ButtonBorderBrush", Colours.Edge, Colours.Edge, Colours.Edge, Colours.Line);
        Add("ButtonForeground", Colours.Text, Colours.White, Colours.Text, Colours.TextOff);
        Add("AccentButtonBackground", Colours.Accent, Colours.AccentHover, Colours.AccentPressed, Colours.Panel);
        Add("AccentButtonBorderBrush", Colours.Accent, Colours.AccentHover, Colours.AccentPressed, Colours.Line);
        Add("AccentButtonForeground", Colours.OnAccent, Colours.OnAccent, Colours.OnAccent, Colours.TextOff);

        Add("ToggleButtonBackground", Brushes.Transparent, Colours.Hover, Colours.Chosen, Brushes.Transparent);
        Add("ToggleButtonForeground", Colours.TextSoft, Colours.Text, Colours.White, Colours.TextOff);
        Add("ToggleButtonBorderBrush", Brushes.Transparent);
        Add("ToggleButtonBackgroundChecked", Colours.Chosen, Colours.Chosen, Colours.Chosen, Colours.Button);
        Add("ToggleButtonForegroundChecked", Colours.White, Colours.White, Colours.White, Colours.TextOff);
        Add("ToggleButtonBorderBrushChecked", Brushes.Transparent);
    }

    private void AddFields()
    {
        AddField("Background", Colours.Well, Colours.Well, Colours.Well, Colours.Panel);
        AddField("BorderBrush", Colours.Edge, Colours.Track, Colours.TextSoft, Colours.Line);
        AddField("Foreground", Colours.Text, Colours.Text, Colours.Text, Colours.TextOff);
        this["TextControlPlaceholderForeground"] = Colours.TextDim;
        this["TextControlPlaceholderOpacity"] = 1.0;
        this["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        this["TextControlSelectionHighlightColor"] = Colours.Track;
    }

    private void AddField(string part, IBrush normal, IBrush over, IBrush focused, IBrush disabled)
    {
        string name = "TextControl" + part;
        this[name] = normal;
        this[name + Over] = over;
        this[name + "Focused"] = focused;
        this[name + Disabled] = disabled;
    }

    private void AddTicks()
    {
        Add("CheckBoxCheckBackgroundFillUnchecked", Colours.Well);
        Add("CheckBoxCheckBackgroundStrokeUnchecked", Colours.Mark, Colours.TextSoft, Colours.TextSoft, Colours.Edge);
        Add("CheckBoxCheckBackgroundFillChecked", Colours.Track, Colours.Mark, Colours.Chosen, Colours.Button);
        this["CheckBoxCheckBackgroundStrokeChecked" + Over] = Colours.Mark;
        this["CheckBoxCheckBackgroundStrokeChecked" + Pressed] = Colours.Chosen;
        this["CheckBoxCheckBackgroundStrokeChecked" + Disabled] = Colours.Edge;
        Add("CheckBoxCheckGlyphForegroundChecked", Colours.White, Colours.White, Colours.White, Colours.TextOff);

        Add("RadioButtonOuterEllipseFill", Colours.Well);
        Add("RadioButtonOuterEllipseStroke", Colours.Mark, Colours.TextSoft, Colours.TextSoft, Colours.Edge);
        Add("RadioButtonOuterEllipseCheckedFill", Colours.Track, Colours.Mark, Colours.Chosen, Colours.Button);
        Add("RadioButtonOuterEllipseCheckedStroke", Colours.Track, Colours.Mark, Colours.Chosen, Colours.Edge);
        Add("RadioButtonCheckGlyphFill", Colours.White, Colours.White, Colours.White, Colours.TextOff);

        foreach (string kind in (string[])["CheckBoxForegroundUnchecked", "CheckBoxForegroundChecked", "RadioButtonForeground"])
            Add(kind, Colours.Text, Colours.Text, Colours.Text, Colours.TextOff);
    }

    private void AddLists()
    {
        this["SystemControlHighlightListLowBrush"] = Colours.Hover;
        this["SystemControlHighlightListMediumBrush"] = Colours.Chosen;
        foreach (string strength in (string[])["Low", "Medium", "High"])
            this[$"SystemControlHighlightListAccent{strength}Brush"] = Colours.Chosen;
        this["SystemControlHighlightAltBaseHighBrush"] = Colours.White;
        this["SystemControlDisabledBaseMediumLowBrush"] = Colours.TextOff;

        Add("ComboBoxBackground", Colours.Button, Colours.ButtonHover, Colours.Raised, Colours.Panel);
        Add("ComboBoxBorderBrush", Colours.Edge, Colours.Edge, Colours.Edge, Colours.Line);
        this["ComboBoxBackgroundUnfocused"] = Colours.ButtonHover; // these two are for one that has the focus
        this["ComboBoxBackgroundBorderBrushUnfocused"] = Colours.Focus;
        this["ComboBoxForeground"] = Colours.Text;
        this["ComboBoxForeground" + Disabled] = Colours.TextOff;
        this["ComboBoxDropDownBackground"] = Colours.Raised;
        this["ComboBoxDropDownBorderBrush"] = Colours.Edge;
        Add("ComboBoxItemBackground", Brushes.Transparent, Colours.Hover, Colours.Chosen, Brushes.Transparent);
        Add("ComboBoxItemBackgroundSelected", Colours.Chosen, Colours.Chosen, Colours.Chosen, Brushes.Transparent);
        Add("ComboBoxItemForeground", Colours.Text, Colours.Text, Colours.White, Colours.TextOff);

        this["ScrollBarTrackFill"] = Brushes.Transparent;
        this["ScrollBarTrackFill" + Over] = Brushes.Transparent;
        this["ScrollBarPanningThumbBackground"] = Colours.Track;
        this["ScrollBarThumbFill" + Over] = Colours.Mark;
        this["ScrollBarThumbFill" + Pressed] = Colours.TextDim;
    }

    private void AddTabs()
    {
        foreach (string state in (string[])["", Over, Pressed])
        {
            this["TabItemHeaderForegroundSelected" + state] = Colours.White;
            this["TabItemHeaderBackgroundSelected" + state] = Colours.Panel;
            this["TabItemHeaderBackgroundUnselected" + state] = Brushes.Transparent;
        }
        this["TabItemHeaderForegroundUnselected"] = Colours.TextSoft;
        this["TabItemHeaderForegroundUnselected" + Over] = Colours.Text;
        this["TabItemHeaderForegroundUnselected" + Pressed] = Colours.White;
        this["TabItemHeaderForeground" + Disabled] = Colours.TextOff;
        this["TabItemHeaderSelectedPipeFill"] = Colours.Accent;
    }

    private void AddSliders()
    {
        Add("SliderThumbBackground", Colours.Thumb, Colours.White, Colours.White, Colours.Track);
        Add("SliderTrackFill", Colours.Track, Colours.Track, Colours.Track, Colours.Button);
        Add("SliderTrackValueFill", Colours.Track, Colours.Track, Colours.Track, Colours.Button);
        Add("SliderContainerBackground", Brushes.Transparent);
    }

    private void AddMenus()
    {
        foreach (string presenter in (string[])["MenuFlyoutPresenterBackground", "FlyoutPresenterBackground"])
            this[presenter] = Colours.Raised;
        foreach (string border in (string[])["MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush"])
            this[border] = Colours.Edge;
        Add("MenuFlyoutItemBackground", Brushes.Transparent, Colours.Chosen, Colours.Chosen, Brushes.Transparent);
        Add("MenuFlyoutItemForeground", Colours.Text, Colours.White, Colours.White, Colours.TextOff);
        Add("MenuFlyoutItemKeyboardAcceleratorTextForeground", Colours.TextDim, Colours.White, Colours.White, Colours.TextOff);
        Add("MenuFlyoutSubItemChevron", Colours.TextSoft, Colours.White, Colours.White, Colours.TextOff);
        this["SystemControlForegroundBaseMediumLowBrush"] = Colours.Edge; // the line between entries
    }

    private void AddSizes()
    {
        foreach (var (name, size) in ((string, double)[])[
            ("ControlContentThemeFontSize", 12), ("TabItemHeaderFontSize", 12), ("TabItemMinHeight", 28), ("TabStripItemMinHeight", 28),
            ("TextControlThemeMinHeight", 24), ("ComboBoxMinHeight", 24), ("MenuFlyoutThemeMinHeight", 24), ("MenuBarHeight", 32),
            ("SliderHorizontalHeight", 13), ("SliderHorizontalThumbWidth", 11), ("SliderHorizontalThumbHeight", 13),
            ("SliderTrackThemeHeight", 3), ("ScrollBarSize", 12), ("FlyoutThemeMaxWidth", 700)])
            this[name] = size;
        foreach (var (name, space) in ((string, Thickness)[])[
            ("ButtonPadding", new(11, 3, 11, 4)), ("TextControlThemePadding", new(6, 3)), ("ComboBoxPadding", new(8, 3, 0, 3)),
            ("ComboBoxItemThemePadding", new(8, 4)), ("ListBoxItemPadding", new(8, 4, 8, 5)), ("TabItemHeaderMargin", new(12, 0)),
            ("MenuBarItemPadding", new(9, 4)), ("MenuFlyoutItemThemePaddingNarrow", new(12, 4, 12, 5)),
            ("ToolTipBorderThemePadding", new(8, 4)), ("SystemControlFocusVisualPrimaryThickness", new(1)),
            ("SystemControlFocusVisualSecondaryThickness", new(1))])
            this[name] = space;
        this["ControlCornerRadius"] = new CornerRadius(3);
        this["OverlayCornerRadius"] = new CornerRadius(4);
        this["SliderThumbCornerRadius"] = new CornerRadius(3);
        this["SliderPreContentMargin"] = new GridLength(0);
        this["SliderPostContentMargin"] = new GridLength(0);
        this["TabItemHeaderThemeFontWeight"] = FontWeight.Normal;
    }
}
