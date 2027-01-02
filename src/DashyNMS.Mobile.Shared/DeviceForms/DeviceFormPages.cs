using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>One choice from a list, such as a poller group. <paramref name="Key"/> is null for LibreNMS's own default.</summary>
public sealed record DeviceChoice(string? Key, string Name, string? Detail = null)
{
    public static DeviceChoice DefaultPollerGroup { get; } = new(null, "Default");

    public static DeviceChoice DefaultPortMode { get; } = new(null, "Server default");

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>A choice to make: <paramref name="Current"/> is the key ticked, and <paramref name="Chosen"/> hears the answer.</summary>
public sealed record DeviceChoiceRequest(
    string Title, string? Intro, string? Current, Func<Task<IReadOnlyList<DeviceChoice>>> Load, Action<DeviceChoice> Chosen);

/// <summary>A choice as its row shows it.</summary>
public sealed record DeviceChoiceRow(DeviceChoice Choice, bool IsCurrent)
{
    public string Description => string.Join(", ", new[] { Choice.Name, Choice.Detail, IsCurrent ? "chosen" : null }.Where(t => !string.IsNullOrWhiteSpace(t)));
}

/// <summary>Chooses a device's poller group or how its ports are matched (#843). Tapping one hands it to the form and goes back.</summary>
public sealed partial class DeviceChoiceViewModel(INavigationService navigation) : ViewModelBase
{
    private DeviceChoiceRequest? _request;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIntro))]
    private string? _intro;

    public BulkObservableCollection<DeviceChoiceRow> Rows { get; } = new();

    public bool HasIntro => Intro is not null;

    public Task LoadAsync(DeviceChoiceRequest request)
    {
        _request = request;
        Title = request.Title;
        Intro = request.Intro;
        return ReloadAsync();
    }

    [RelayCommand]
    private Task ReloadAsync() => _request is not { } request ? Task.CompletedTask : RunAsync(async () =>
        Rows.ReplaceAll((await request.Load()).Select(c => new DeviceChoiceRow(c, c.Key == request.Current))));

    [RelayCommand]
    private Task ChooseAsync(DeviceChoiceRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        _request?.Chosen(row.Choice);
        return navigation.GoToAsync(Routes.Back);
    }
}

/// <summary>One field to type. <paramref name="Override"/> is null where there's no such switch.</summary>
/// <param name="Problem">What's wrong with what was typed, or null.</param>
public sealed record DeviceTextRequest(
    string Title, string Value, string? Hint, Func<string, string?> Problem, Action<string, bool?> Done, bool IsLong = false, bool? Override = null);

/// <summary>Edits one of a device's text fields (#843), such as its location. Done hands it to the form; nothing is saved here.</summary>
public sealed partial class DeviceTextViewModel(INavigationService navigation) : ViewModelBase
{
    private DeviceTextRequest? _request;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _value = string.Empty;

    /// <summary>Use this rather than what the device reports about itself.</summary>
    [ObservableProperty]
    private bool _isOverride;

    public string? Hint => _request?.Hint;

    public bool HasHint => Hint is not null;

    public bool HasOverride => _request?.Override is not null;

    public bool IsLong => _request?.IsLong == true;

    public bool IsShort => !IsLong;

    public void Load(DeviceTextRequest request)
    {
        Title = request.Title;
        Value = request.Value;
        IsOverride = request.Override ?? false;
        _request = request;
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(IsLong));
        OnPropertyChanged(nameof(IsShort));
    }

    /// <summary>Typing one means to use it, or LibreNMS would put the device's own back at the next poll.</summary>
    partial void OnValueChanged(string value)
    {
        if (HasOverride && !string.IsNullOrWhiteSpace(value))
        {
            IsOverride = true;
        }
    }

    [RelayCommand]
    private Task DoneAsync()
    {
        if (_request is not { } request)
        {
            return Task.CompletedTask;
        }

        ErrorMessage = null;
        if (request.Problem(Value) is { } problem)
        {
            ErrorMessage = problem;
            return Task.CompletedTask;
        }

        request.Done(Value.Trim(), request.Override is null ? null : IsOverride);
        return navigation.GoToAsync(Routes.Back);
    }
}

/// <summary>
/// SNMP settings to change. <paramref name="Form"/> is this page's own copy, so Back leaves the caller's alone.
/// <paramref name="OnlyTransport"/> is Add's page for the port and transport, whose credentials are on the form itself.
/// </summary>
/// <param name="Keep">Leaves LibreNMS's settings as they are, once a change has been drafted.</param>
public sealed record DeviceSnmpRequest(SnmpForm Form, Action<SnmpForm> Done, bool OnlyTransport = false, Action? Keep = null);

/// <summary>A device's SNMP settings (#843). Done hands them to the form; nothing is saved here.</summary>
public sealed partial class DeviceSnmpViewModel(INavigationService navigation) : ViewModelBase
{
    private DeviceSnmpRequest? _request;

    [ObservableProperty]
    private SnmpForm _form = new();

    public string Title => OnlyTransport ? "Port and transport" : "SNMP settings";

    public bool OnlyTransport => _request?.OnlyTransport == true;

    public bool HasEverything => !OnlyTransport;

    public bool CanKeep => _request?.Keep is not null;

    public void Load(DeviceSnmpRequest request)
    {
        _request = request;
        Form = request.Form;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(OnlyTransport));
        OnPropertyChanged(nameof(HasEverything));
        OnPropertyChanged(nameof(CanKeep));
    }

    [RelayCommand]
    private Task DoneAsync()
    {
        if (_request is not { } request)
        {
            return Task.CompletedTask;
        }

        ErrorMessage = null;
        if ((request.OnlyTransport ? DeviceFieldRules.Port(Form.Port) : Form.Problem(requireCredentials: true)) is { } problem)
        {
            ErrorMessage = problem;
            return Task.CompletedTask;
        }

        request.Done(Form);
        return navigation.GoToAsync(Routes.Back);
    }

    [RelayCommand]
    private Task KeepAsync()
    {
        _request?.Keep?.Invoke();
        Form.ForgetCredentials();
        return navigation.GoToAsync(Routes.Back);
    }
}
