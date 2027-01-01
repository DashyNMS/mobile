using DashyNMS.Mobile.Controls;

namespace DashyNMS.Mobile.Views;

/// <summary>Device Details' Dependencies card (#841), drawn from <see cref="Dependencies.DependencyCardViewModel"/>.</summary>
public partial class DependencyCard : ContentView
{
	/// <summary>Fits a name such as "bristol-rtr-01" on one line, so two boxes go side by side on a phone but not in half an unfolded one.</summary>
	private const double NodeWidth = 150;

	public DependencyCard()
	{
		InitializeComponent();
		FitHeading();
		Heading.SizeChanged += (_, _) => FitHeading();
		foreach (var nodes in new[] { ParentNodes, ChildNodes })
		{
			nodes.ChildAdded += (_, _) => Fit(nodes);
			nodes.ChildRemoved += (_, _) => Fit(nodes);
			nodes.SizeChanged += (_, _) => Fit(nodes);
		}
	}

	/// <summary>Takes back what Edit's 44pt target adds around the heading's 20pt line, which is less the larger the text.</summary>
	private void FitHeading()
	{
		var margin = new Thickness(0, -Math.Max(0, Math.Round((44 - (20 * DeviceDetailView.CurrentFontScale())) / 2)));
		if (Heading.Margin != margin)
		{
			Heading.Margin = margin;
		}
	}

	/// <summary>
	/// Two boxes across, or one when large text needs the width. A box on its
	/// own sits in the middle, on the line joining it to this device.
	/// </summary>
	private static void Fit(CardGrid nodes)
	{
		var alone = nodes.Children.Count == 1;
		nodes.MaxColumns = alone ? 1 : 2;
		nodes.MinColumnWidth = Math.Round(NodeWidth * DeviceDetailView.CurrentFontScale());
		foreach (var node in nodes.Children.OfType<Border>())
		{
			node.HorizontalOptions = alone ? LayoutOptions.Center : LayoutOptions.Fill;
		}
	}
}
