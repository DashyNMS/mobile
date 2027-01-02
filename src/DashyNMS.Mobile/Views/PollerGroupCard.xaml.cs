namespace DashyNMS.Mobile.Views;

/// <summary>A poller group's card on Pollers (#864), with what it takes to quiet the group when nothing polls it (#863).</summary>
public sealed partial class PollerGroupCard : ContentView
{
    /// <param name="row">The page's own row, so a poller looks the same in a card as in the list, at any text size.</param>
    public PollerGroupCard(DataTemplate row)
    {
        InitializeComponent();
        BindableLayout.SetItemTemplate(RowsHost, row);
    }
}
