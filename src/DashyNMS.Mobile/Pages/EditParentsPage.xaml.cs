using DashyNMS.Mobile.Controls;
using DashyNMS.Mobile.Dependencies;
using DashyNMS.Mobile.Services;

namespace DashyNMS.Mobile.Pages;

/// <summary>Shown via <see cref="Routes.EditParents"/>, from Device Details' Dependencies card (#841).</summary>
public sealed partial class EditParentsPage : ContentPage, IQueryAttributable, ISearchHost, IActivePage
{
	private readonly EditParentsViewModel _viewModel;
	private readonly SetupPageLayout _placement;

	public EditParentsPage(EditParentsViewModel viewModel)
	{
		InitializeComponent();
		BindingContext = _viewModel = viewModel;
		Setup.OverlayPrimaryAction = true;
		_placement = new SetupPageLayout(this, Setup, Header, List) { FullHeight = true };

		// The reason appears above the list, away from the button that was pressed.
		viewModel.PropertyChanged += (_, e) =>
		{
			var problem = e.PropertyName switch
			{
				nameof(EditParentsViewModel.ErrorMessage) => viewModel.ErrorMessage,
				nameof(EditParentsViewModel.RefusedText) => viewModel.RefusedText,
				_ => null,
			};
			if (!string.IsNullOrEmpty(problem))
			{
				SemanticScreenReader.Default.Announce(problem);
			}
		};
	}

	public void Activate() => _placement.Activate();

	public void OpenSearch() => Search.Focus();

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.DeviceIdParameter, out var id) && id is int deviceId)
		{
			_ = _viewModel.LoadAsync(deviceId, query.TryGetValue(Routes.DeviceNameParameter, out var name) ? name as string ?? string.Empty : string.Empty);
		}

		// Applied once, or coming back to the page would load over a draft.
		query.Clear();
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		_viewModel.IsShowing = true;
	}

	protected override void OnDisappearing()
	{
		_viewModel.IsShowing = false;
		KeyboardDismiss.Close(Search);
		base.OnDisappearing();
	}

	private void OnSearchCompleted(object? sender, EventArgs e) => KeyboardDismiss.Close(Search);
}
