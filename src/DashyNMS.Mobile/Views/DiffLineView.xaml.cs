using System.Windows.Input;

namespace DashyNMS.Mobile.Views;

/// <summary>
/// One line of a comparison, or the unchanged lines folded away between two
/// changes. A device's own history and the Backups page share it, so a
/// difference reads the same in both and long lines wrap.
/// </summary>
public partial class DiffLineView : ContentView
{
    public static readonly BindableProperty ExpandCommandProperty = BindableProperty.Create(nameof(ExpandCommand), typeof(ICommand), typeof(DiffLineView));

    public DiffLineView() => InitializeComponent();

    /// <summary>Shows the lines folded away; given the line itself.</summary>
    public ICommand? ExpandCommand
    {
        get => (ICommand?)GetValue(ExpandCommandProperty);
        set => SetValue(ExpandCommandProperty, value);
    }
}
