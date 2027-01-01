using System.Windows.Input;
using Microsoft.Maui.Controls.Shapes;

namespace DashyNMS.Mobile.Controls;

/// <summary>Line icons on the 24px grid the tab bar's use, drawn as paths so they follow the theme.</summary>
public static class Icons
{
    public const string Back = "M15 5 8 12 15 19";

    public const string Pin = "M9 3H15L14 9L18 12V14H6V12L10 9Z M12 14V21";

    public const string Export = "M12 3V15 M7 8 12 3 17 8 M5 13V19A2 2 0 0 0 7 21H17A2 2 0 0 0 19 19V13";

    public const string Rediscover = "M20 11A8 8 0 1 0 17.7 16.7 M20 4V11H13";

    public const string Maintenance = "M14.7 6.3A4 4 0 0 0 9.3 11.7L3 18V21H6L12.3 14.7A4 4 0 0 0 17.7 9.3L15.2 11.8 12.8 11.2 12.2 8.8Z";

    public const string Ssh = "M4 17 10 12 4 7 M12 19H20";

    public const string Telnet = "M3 5H21V19H3Z M7 10 10 12 7 14 M12 15H17";

    public const string Search = "M10.5 4A6.5 6.5 0 1 0 10.5 17A6.5 6.5 0 1 0 10.5 4Z M15.5 15.5 20 20";

    /// <summary>A viewfinder's corners: fit the whole thing in view.</summary>
    public const string Fit = "M4 9V4H9 M15 4H20V9 M20 15V20H15 M9 20H4V15";
    /// <summary>An eye: show every graph series.</summary>
    public const string Eye = "M2 12C7 4 17 4 22 12C17 20 7 20 2 12Z M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z";

    /// <summary>Two overlapping pages: copy a value (#129).</summary>
    public const string Copy = "M9 9H19V19H9Z M5 15V5H15";

    /// <summary>A four-pointed star: ask Intelligence (#821).</summary>
    public const string Ask = "M12 3 14 10 21 12 14 14 12 21 10 14 3 12 10 10Z";

    /// <summary>A page of lines: a log entry or message.</summary>
    public const string Lines = "M5 4H19V20H5Z M8 9H16 M8 12H16 M8 15H13";

    /// <summary>Two joined ends: a link or a neighbour.</summary>
    public const string Link = "M3 9H9V15H3Z M15 9H21V15H15Z M9 12H15";

    /// <summary>A line rising over an axis: a port's or device's graphs (#129).</summary>
    public const string Graph = "M4 4V20H20 M7 15 11 10 14 13 19 7";

    /// <summary>A question mark in a circle: the page of the user guide for here (#668).</summary>
    public const string Help = "M12 3A9 9 0 1 0 12.01 3Z M9.5 9.5A2.5 2.5 0 1 1 13 11.8C12.4 12.1 12 12.6 12 13.3V14 M12 17V17.2";

    /// <summary>Three lines narrowing down: sort and filter.</summary>
    public const string Filter = "M4 7H20 M7 12H17 M10 17H14";

    /// <summary>Left chevron: step to previous graph interval (#766).</summary>
    public const string ChevronLeft = "M15 6 9 12 15 18";

    /// <summary>Right chevron: step to next graph interval (#766).</summary>
    public const string ChevronRight = "M9 6 15 12 9 18";

    /// <summary>Up chevron: to the change before.</summary>
    public const string ChevronUp = "M6 15 12 9 18 15";

    /// <summary>Down chevron: to the next change.</summary>
    public const string ChevronDown = "M6 9 12 15 18 9";

    /// <summary>Magnifier with plus: zoom in on a graph (#766).</summary>
    public const string ZoomIn = "M10.5 4A6.5 6.5 0 1 0 10.5 17A6.5 6.5 0 1 0 10.5 4Z M15.5 15.5 20 20 M10.5 7.5V13.5 M7.5 10.5H13.5";

    /// <summary>Magnifier with minus: zoom out on a graph (#766).</summary>
    public const string ZoomOut = "M10.5 4A6.5 6.5 0 1 0 10.5 17A6.5 6.5 0 1 0 10.5 4Z M15.5 15.5 20 20 M7.5 10.5H13.5";

    /// <summary>Curved arrow left: back in graph history (#766).</summary>
    public const string HistoryBack = "M9 14 4 9 9 4 M4 9H15A5 5 0 0 1 15 19H12";

    /// <summary>Curved arrow right: forward in graph history (#766).</summary>
    public const string HistoryForward = "M15 14 20 9 15 4 M20 9H9A5 5 0 0 0 9 19H12";

    /// <summary>Counter-clockwise arrow: reset graph window (#766).</summary>
    public const string Reset = "M4 12A8 8 0 1 0 6.3 6.3 M4 4V10H10";

    /// <summary>A cross: put a card away.</summary>
    public const string Close = "M7 7 17 17 M17 7 7 17";

    /// <summary>A tick: something asked for has finished.</summary>
    public const string Tick = "M5 12.5 10 17.5 19 7";

    /// <summary>A plus: a new rule or template.</summary>
    public const string Add = "M12 5V19 M5 12H19";

    /// <summary>A pencil: change what's shown.</summary>
    public const string Edit = "M4 20H8L19 9 15 5 4 16Z M13 7 17 11";
}

/// <summary>How an <see cref="IconButton"/> draws.</summary>
public enum IconButtonKind
{
    /// <summary>On the alt surface, icon and text: Rediscover, Maintenance.</summary>
    Filled,

    /// <summary>No background, in the accent colour: the back button, pin, export.</summary>
    Plain,
}

/// <summary>
/// A button with a line icon and optional text (Batch 10: Export,
/// the pin and Device View's actions as glyphs). A Border with a tap rather
/// than a Button, as a Button can't draw a path in the theme's colour.
/// </summary>
public sealed class IconButton : Border
{
    public static readonly BindableProperty IconProperty = BindableProperty.Create(
        nameof(Icon), typeof(string), typeof(IconButton), string.Empty,
        propertyChanged: (view, _, value) => ((IconButton)view).SetIcon(value as string));

    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text), typeof(string), typeof(IconButton), null,
        propertyChanged: (view, _, value) => ((IconButton)view).SetText(value as string));

    public static readonly BindableProperty CommandProperty = BindableProperty.Create(
        nameof(Command), typeof(ICommand), typeof(IconButton),
        propertyChanged: (view, old, value) => ((IconButton)view).CommandChanged(old as ICommand, value as ICommand));

    public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
        nameof(CommandParameter), typeof(object), typeof(IconButton));

    public static readonly BindableProperty KindProperty = BindableProperty.Create(
        nameof(Kind), typeof(IconButtonKind), typeof(IconButton), IconButtonKind.Filled,
        propertyChanged: (view, _, _) => ((IconButton)view).ApplyKind());

    /// <summary>Filled in the accent colour, as the pin is when the device is pinned.</summary>
    public static readonly BindableProperty IsOnProperty = BindableProperty.Create(
        nameof(IsOn), typeof(bool), typeof(IconButton), false,
        propertyChanged: (view, _, _) => ((IconButton)view).ApplyKind());

    /// <summary>
    /// Places the icon above the label in a compact vertical stack for narrow
    /// multi-action rows while keeping at least a 44 pt touch target (#790).
    /// </summary>
    public static readonly BindableProperty IsStackedProperty = BindableProperty.Create(
        nameof(IsStacked), typeof(bool), typeof(IconButton), false,
        propertyChanged: (view, _, _) => ((IconButton)view).ApplyLayout());

    private readonly Microsoft.Maui.Controls.Shapes.Path _icon = new()
    {
        StrokeThickness = 1.8,
        StrokeLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        WidthRequest = 24,
        HeightRequest = 24,
        Aspect = Stretch.None,
        VerticalOptions = LayoutOptions.Center,
        Scale = 0.8,
    };

    private readonly Label _text = new()
    {
        FontFamily = "BodySemibold",
        FontSize = 14,
        VerticalOptions = LayoutOptions.Center,
        IsVisible = false,
    };

    public IconButton()
    {
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = 12 };
        MinimumHeightRequest = 44;
        MinimumWidthRequest = 44;
        ApplyLayout();

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Command?.CanExecute(CommandParameter) == true)
            {
                Command.Execute(CommandParameter);
            }
        };
        GestureRecognizers.Add(tap);

        ApplyKind();
        if (Application.Current is { } app)
        {
            app.RequestedThemeChanged += (_, _) => ApplyKind();
        }
    }

    /// <summary>One of <see cref="Icons"/>: SVG path data on a 24px grid.</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public IconButtonKind Kind
    {
        get => (IconButtonKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    public bool IsStacked
    {
        get => (bool)GetValue(IsStackedProperty);
        set => SetValue(IsStackedProperty, value);
    }

    /// <summary>Dimmed and untappable while the command can't run - Rediscover before the device has loaded.</summary>
    private void CommandChanged(ICommand? old, ICommand? command)
    {
        if (old is not null)
        {
            old.CanExecuteChanged -= OnCanExecuteChanged;
        }

        if (command is not null)
        {
            command.CanExecuteChanged += OnCanExecuteChanged;
        }

        OnCanExecuteChanged(this, EventArgs.Empty);
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e)
    {
        var enabled = Command?.CanExecute(CommandParameter) ?? true;
        IsEnabled = enabled;
        Opacity = enabled ? 1 : 0.4;
    }

    private void SetIcon(string? data) =>
        _icon.Data = string.IsNullOrEmpty(data) ? null : (Geometry?)new PathGeometryConverter().ConvertFromInvariantString(data);

    private void SetText(string? text)
    {
        var previous = _text.Text;
        _text.Text = text;
        _text.IsVisible = !string.IsNullOrEmpty(text);
        var currentDescription = SemanticProperties.GetDescription(this);
        if (string.IsNullOrEmpty(currentDescription) || string.Equals(currentDescription, previous, StringComparison.Ordinal))
        {
            SemanticProperties.SetDescription(this, text);
        }

        if (Content is Grid grid)
        {
            grid.ColumnSpacing = _text.IsVisible ? 4 : 0;
        }
    }

    private void ApplyLayout()
    {
        if (Content is Layout previous)
        {
            previous.Children.Clear();
        }

        if (IsStacked)
        {
            MinimumHeightRequest = 48;
            _icon.HorizontalOptions = LayoutOptions.Center;
            _icon.Scale = 0.75;
            _text.HorizontalTextAlignment = TextAlignment.Center;
            _text.LineBreakMode = LineBreakMode.WordWrap;
            Content = new VerticalStackLayout
            {
                Spacing = 2,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Children = { _icon, _text },
            };
        }
        else
        {
            MinimumHeightRequest = 44;
            _icon.HorizontalOptions = LayoutOptions.Start;
            _icon.Scale = 0.8;
            _text.HorizontalTextAlignment = TextAlignment.Start;
            _text.LineBreakMode = LineBreakMode.WordWrap;
            var grid = new Grid
            {
                ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)],
                ColumnSpacing = _text.IsVisible ? 4 : 0,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            };
            grid.Add(_icon, 0, 0);
            grid.Add(_text, 1, 0);
            Content = grid;
        }

        ApplyKind();
    }

    private void ApplyKind()
    {
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var accent = Resource(dark ? "PrimaryTextDark" : "PrimaryTextLight");
        var text = Resource(dark ? "TextDark" : "TextLight");

        if (Kind == IconButtonKind.Plain)
        {
            BackgroundColor = Colors.Transparent;
            Padding = new Thickness(6, 0);
            _icon.Stroke = accent;
            _text.TextColor = accent;
            _text.FontSize = 16;
            _text.FontFamily = "BodyRegular";
        }
        else
        {
            BackgroundColor = Resource(dark ? "SurfaceAltDark" : "SurfaceAltLight");
            Padding = IsStacked ? new Thickness(4, 6) : new Thickness(12, 0, 14, 0);
            _icon.Stroke = text;
            _text.TextColor = text;
            _text.FontSize = IsStacked ? 11.5 : 14;
            _text.FontFamily = "BodySemibold";
        }

        _icon.Fill = IsOn ? accent : Colors.Transparent;
        if (IsOn)
        {
            _icon.Stroke = accent;
        }
    }

    private static Color Resource(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color ? color : Colors.Gray;
}
