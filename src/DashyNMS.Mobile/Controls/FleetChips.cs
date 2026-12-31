using DashyNMS.Mobile.Fleet;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// The chips over a whole-network list (#134): one per <see cref="FleetFilter"/>,
/// lit in its own status colour while its lines are listed.
/// </summary>
public sealed class FleetChips : HorizontalStackLayout
{
    public FleetChips() => Spacing = 8;

    public void Show(IReadOnlyList<FleetFilter> filters)
    {
        Children.Clear();
        foreach (var filter in filters)
        {
            var chip = new Button { Style = (Style)Application.Current!.Resources["Chip"], Command = filter.ToggleCommand, HeightRequest = -1, MinimumHeightRequest = 44, CornerRadius = 22 };
            Refresh(chip, filter);
            filter.PropertyChanged += (_, _) => Refresh(chip, filter);
            Add(chip);
        }
    }

    private static void Refresh(Button chip, FleetFilter filter)
    {
        chip.Text = filter.Text;
        SemanticProperties.SetDescription(chip, filter.Description);
        if (filter.IsIncluded)
        {
            chip.BackgroundColor = StatusTheme.Color(filter.Tone + "Tint");
            chip.BorderColor = StatusTheme.Color(filter.Tone + "Stroke");
            chip.SetAppThemeColor(Button.TextColorProperty, StatusTheme.Color(filter.Tone + "TextLight"), StatusTheme.Color(filter.Tone + "TextDark"));
        }
        else
        {
            chip.BackgroundColor = Colors.Transparent;
            chip.SetAppThemeColor(Button.BorderColorProperty, StatusTheme.Color("Gray200"), StatusTheme.Color("ChipStrokeDark"));
            chip.SetAppThemeColor(Button.TextColorProperty, StatusTheme.Color("TextSecondaryLight"), StatusTheme.Color("TextSecondaryDark"));
        }
    }
}
