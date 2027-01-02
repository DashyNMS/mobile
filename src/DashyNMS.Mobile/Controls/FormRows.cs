using System.Windows.Input;
using Microsoft.Maui.Controls.Shapes;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace DashyNMS.Mobile.Controls;

/// <summary>
/// A form row that names a setting, shows its value and opens a page to change it (#843).
/// The value stays on one line, as the page it opens has all of it, and moves beneath the
/// name once large text leaves no room beside it.
/// </summary>
public sealed class ValueRow : Grid
{
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string), typeof(ValueRow), string.Empty, propertyChanged: Changed);
    public static readonly BindableProperty ValueProperty = BindableProperty.Create(nameof(Value), typeof(string), typeof(ValueRow), string.Empty, propertyChanged: Changed);
    public static readonly BindableProperty CommandProperty = BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(ValueRow), null,
        propertyChanged: (view, _, command) => ((ValueRow)view)._action.Command = (ICommand?)command);

    /// <summary>Text this much larger than usual puts the value beneath.</summary>
    private const double StackFrom = 1.35;

    private readonly Label _title = new() { VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _value = new()
    {
        Style = (Style)Application.Current!.Resources["Caption"], FontSize = 14, VerticalOptions = LayoutOptions.Center,
        LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1,
    };

    private readonly Grid _text = new() { ColumnSpacing = 12, InputTransparent = true, VerticalOptions = LayoutOptions.Center };
    private readonly Button _action = new() { Style = (Style)Application.Current!.Resources["RowButton"] };

    public ValueRow()
    {
        MinimumHeightRequest = 52;
        var chevron = new Path
        {
            Data = (Geometry)new PathGeometryConverter().ConvertFromInvariantString("M9 6L15 12L9 18")!,
            StrokeLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, StrokeThickness = 1.8,
            WidthRequest = 20, HeightRequest = 20, Aspect = Stretch.None, VerticalOptions = LayoutOptions.Center, InputTransparent = true,
        };
        chevron.SetAppThemeColor(Shape.StrokeProperty, (Color)Application.Current!.Resources["TextFaintLight"], (Color)Application.Current!.Resources["TextFaintDark"]);
        AutomationProperties.SetIsInAccessibleTree(chevron, false);
        AutomationProperties.SetExcludedWithChildren(_text, true);

        _text.Add(_title);
        _text.Add(_value);
        var content = new Grid { Padding = new Thickness(14, 8, 10, 8), ColumnSpacing = 6, ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], InputTransparent = true };
        content.Add(_text);
        content.Add(chevron, 1);
        Add(content);
        Add(_action);
        Arrange();
        SizeChanged += (_, _) => Arrange();
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    private static void Changed(BindableObject view, object oldValue, object newValue)
    {
        var row = (ValueRow)view;
        row._title.Text = row.Title;
        row._value.Text = row.Value;
        SemanticProperties.SetDescription(row._action, $"{row.Title}, {row.Value}");
    }

    private void Arrange()
    {
        var isStacked = Views.DeviceDetailView.CurrentFontScale() >= StackFrom;
        if (_text.ColumnDefinitions.Count == (isStacked ? 1 : 2))
        {
            return;
        }

        _text.ColumnDefinitions = isStacked ? [new(GridLength.Star)] : [new(GridLength.Auto), new(GridLength.Star)];
        _text.RowDefinitions = isStacked ? [new(GridLength.Auto), new(GridLength.Auto)] : [new(GridLength.Auto)];
        SetColumn((IView)_value, isStacked ? 0 : 1);
        SetRow((IView)_value, isStacked ? 1 : 0);
        _value.HorizontalTextAlignment = isStacked ? TextAlignment.Start : TextAlignment.End;
    }
}

/// <summary>A form row that names a setting, says what it does and turns it on or off (#843).</summary>
public sealed class SwitchRow : Grid
{
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string), typeof(SwitchRow), string.Empty, propertyChanged: Changed);
    public static readonly BindableProperty NoteProperty = BindableProperty.Create(nameof(Note), typeof(string), typeof(SwitchRow), null, propertyChanged: Changed);
    public static readonly BindableProperty IsOnProperty = BindableProperty.Create(nameof(IsOn), typeof(bool), typeof(SwitchRow), false, BindingMode.TwoWay);

    private readonly Label _title = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _note = new() { Style = (Style)Application.Current!.Resources["Caption"], LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };
    private readonly Switch _switch = new() { VerticalOptions = LayoutOptions.Center };

    public SwitchRow()
    {
        Padding = new Thickness(14, 8);
        ColumnSpacing = 12;
        MinimumHeightRequest = 52;
        ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)];
        Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _title, _note } });
        this.Add(_switch, 1);
        _switch.SetBinding(Switch.IsToggledProperty, static (SwitchRow row) => row.IsOn, BindingMode.TwoWay, source: this);

        // The switch says both, so the words beside it aren't read a second time.
        AutomationProperties.SetIsInAccessibleTree(_title, false);
        AutomationProperties.SetIsInAccessibleTree(_note, false);
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public string? Note { get => (string?)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }

    public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    private static void Changed(BindableObject view, object oldValue, object newValue)
    {
        var row = (SwitchRow)view;
        row._title.Text = row.Title;
        row._note.Text = row.Note;
        row._note.IsVisible = !string.IsNullOrEmpty(row.Note);
        SemanticProperties.SetDescription(row._switch, row.Title);
        SemanticProperties.SetHint(row._switch, row.Note);
    }
}

/// <summary>One button of a segmented control, raised while <see cref="IsChosen"/>. Its style is beside the form that uses it.</summary>
public sealed class ChoiceSegment : Button
{
    public static readonly BindableProperty IsChosenProperty = BindableProperty.Create(nameof(IsChosen), typeof(bool), typeof(ChoiceSegment), false);

    public bool IsChosen { get => (bool)GetValue(IsChosenProperty); set => SetValue(IsChosenProperty, value); }
}
