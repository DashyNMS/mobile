using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Places;

/// <summary>
/// Creates or edits a location (#842). There are no devices to choose: LibreNMS puts a
/// device at the location whose name the device itself reports.
/// </summary>
public sealed partial class LocationEditorViewModel(
    ILibreNmsClient client, PlaceStore store, INavigationService navigation, IDialogService dialogs) : ViewModelBase
{
    private SessionScope? _scope;
    private Location? _original;

    /// <summary>Saved while the page was covered or on another tab; saving again would make a second one.</summary>
    private bool _isSaved;

    [ObservableProperty]
    private string _title = "New location";

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _latitude = string.Empty;

    [ObservableProperty]
    private string _longitude = string.Empty;

    /// <summary>The form is ready to edit: a new location's at once, an existing one's once it has been read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText), nameof(CanEdit))]
    private bool _isSaving;

    public int? LocationId { get; private set; }

    /// <summary>Set by the page: a save that ends after it was left mustn't go back from whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    public string BusyText => IsSaving ? "Saving…" : "Loading the location…";

    /// <summary>Off while saving, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsSaving && !HasRefusedText;

    public bool CanRetry => !IsReady && HasError;

    /// <summary>LibreNMS sets this only when a location is made, so it can be explained here but not changed.</summary>
    public bool IsMovedByDevices => _original is { FixedCoordinates: false };

    /// <summary>Why nothing can be saved with this account; null while it's allowed.</summary>
    public string? RefusedText => LocationId is { } id
        ? store.EditRefusedText(new(PlaceKind.Location, string.Empty, id))
        : store.CreateRefusedText(PlaceKind.Location);

    public bool HasRefusedText => RefusedText is not null;

    /// <summary>The page is showing again: one that finished saving meanwhile has nothing left to do.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _isSaved ? navigation.GoToAsync(Routes.Back) : Task.CompletedTask;
    }

    public Task LoadAsync(int? locationId)
    {
        LocationId = locationId;
        Title = locationId is null ? "New location" : "Edit location";
        ShowPermission();
        return ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        _scope = store.Scope();
        IsReady = false;
        var loaded = await RunAsync(async () =>
        {
            if (LocationId is not { } id)
            {
                return;
            }

            if ((await client.Locations.ListAsync()).FirstOrDefault(l => l.Id == id) is not { } location)
            {
                ErrorMessage = "This location is no longer in LibreNMS.";
                return;
            }

            _original = location;
            Name = location.Name;
            Latitude = Text(location.Latitude);
            Longitude = Text(location.Longitude);
            OnPropertyChanged(nameof(IsMovedByDevices));
        });

        IsReady = loaded && !HasError;
        OnPropertyChanged(nameof(CanRetry));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave() => !_isSaved && IsReady && !IsBusy && !HasRefusedText;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(Name))
        {
            ErrorMessage = "Give the location a name.";
            return;
        }

        if (Degrees(Latitude, 90) is not { } latitude)
        {
            ErrorMessage = "Enter a latitude from -90 to 90, such as 53.4794.";
            return;
        }

        if (Degrees(Longitude, 180) is not { } longitude)
        {
            ErrorMessage = "Enter a longitude from -180 to 180, such as -2.2453.";
            return;
        }

        if (LocationId is null && (latitude == 0 || longitude == 0))
        {
            // It takes a 0 for a missing field, though only when adding.
            ErrorMessage = $"LibreNMS can't add a location at exactly 0 degrees. Enter a {(latitude == 0 ? "latitude" : "longitude")} just off it, such as 0.0001.";
            return;
        }

        var draft = new LocationDraft(Name.Trim(), latitude, longitude);
        var result = await TrySaveAsync(draft, overwrite: false);
        if (result == PlaceSave.ChangedElsewhere && await dialogs.ConfirmAsync(
                "Location changed somewhere else",
                "This location was changed in LibreNMS after you opened it. Saving replaces those changes with what's here.",
                "Save mine", "Cancel"))
        {
            result = await TrySaveAsync(draft, overwrite: true);
        }

        switch (result)
        {
            case PlaceSave.Saved when !IsShowing:
                _isSaved = true;
                SaveCommand.NotifyCanExecuteChanged();
                break;
            case PlaceSave.Saved:
                await navigation.GoToAsync(Routes.Back);
                break;
            case PlaceSave.NameTaken:
                ErrorMessage = $"There's already a location called \"{draft.Name}\".";
                break;
            case PlaceSave.ChangedElsewhere:
                ErrorMessage = "Not saved: this location was changed somewhere else since you opened it.";
                break;
            case PlaceSave.Gone:
                ErrorMessage = "Not saved: this location is no longer in LibreNMS.";
                break;
            case PlaceSave.OtherServer:
                ErrorMessage = "Not saved: DashyNMS is connected to another server now.";
                break;
        }
    }

    /// <summary>Never as 1E-05, which the form wouldn't take back.</summary>
    private static string Text(double? degrees) => degrees?.ToString("0.###############", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>A whole number of degrees or part of one, with a comma allowed for the point; null when it isn't on the globe.</summary>
    private static double? Degrees(string? text, double most) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
        && value >= -most && value <= most
            ? value
            : null;

    private async Task<PlaceSave?> TrySaveAsync(LocationDraft draft, bool overwrite)
    {
        PlaceSave? result = null;
        string? refused = null;
        IsSaving = true;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    result = await store.SaveLocationAsync(draft, _original, _scope, overwrite);
                }
                catch (LibreNmsApiException ex)
                {
                    refused = ex.ToUserMessage();
                    throw;
                }
            }, isRead: false);
        }
        finally
        {
            IsSaving = false;
        }

        ShowPermission();
        if (refused is not null)
        {
            // RefusedText already says why, when it was the token.
            ErrorMessage = HasRefusedText ? null : refused;
        }

        return result;
    }

    private void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        SaveCommand.NotifyCanExecuteChanged();
    }
}
