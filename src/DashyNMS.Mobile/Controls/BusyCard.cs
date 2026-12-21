namespace DashyNMS.Mobile.Controls;

/// <summary>
/// The logo's heartbeat (#100) over a line saying what's happening, on a
/// small card centred over whatever it covers - the network map's
/// "Laying out the map…" (#109), which was the platform's plain spinner,
/// off-centre above its caption. One unit, so the two always line up.
/// Every page now loads with it, and lists show it after a pull too (#111;
/// see <see cref="PullToRefresh"/>).
/// </summary>
public sealed class BusyCard : Border
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text), typeof(string), typeof(BusyCard), "Loading…",
        propertyChanged: (view, _, value) => ((BusyCard)view).OnTextChanged((string)value));

    public static readonly BindableProperty DetailProperty = BindableProperty.Create(
        nameof(Detail), typeof(string), typeof(BusyCard), null,
        propertyChanged: (view, _, value) => ((BusyCard)view).OnDetailChanged((string?)value));

    private readonly HeartbeatLogo _logo = new() { WidthRequest = 40, HeightRequest = 40, HorizontalOptions = LayoutOptions.Center };
    private readonly Label _label = new() { HorizontalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _detail = new() { HorizontalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };

    public BusyCard()
    {
        if (Application.Current?.Resources.TryGetValue("Card", out var card) == true && card is Style cardStyle)
        {
            Style = cardStyle;
        }

        if (Application.Current?.Resources.TryGetValue("Caption", out var caption) == true && caption is Style captionStyle)
        {
            _label.Style = captionStyle;
        }

        if (Application.Current?.Resources.TryGetValue("Faint", out var faint) == true && faint is Style faintStyle)
        {
            _detail.Style = faintStyle;
        }

        Padding = new Thickness(20, 16);
        HorizontalOptions = LayoutOptions.Center;
        VerticalOptions = LayoutOptions.Center;
        InputTransparent = true;
        _label.Text = Text;

        // It beats while it shows.
        _logo.SetBinding(HeartbeatLogo.IsBeatingProperty, new Binding(nameof(IsVisible), source: this));
        Content = new VerticalStackLayout { Spacing = 8, Children = { _logo, _label, _detail } };
        UpdateAccessibleDescription();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    private void OnTextChanged(string text)
    {
        _label.Text = text;
        UpdateAccessibleDescription();
    }

    private void OnDetailChanged(string? detail)
    {
        _detail.Text = detail;
        _detail.IsVisible = !string.IsNullOrWhiteSpace(detail);
        UpdateAccessibleDescription();
    }

    private void UpdateAccessibleDescription()
    {
        var description = string.IsNullOrWhiteSpace(Detail) ? Text : $"{Text} {Detail}";
        SemanticProperties.SetDescription(this, description);
    }
}
