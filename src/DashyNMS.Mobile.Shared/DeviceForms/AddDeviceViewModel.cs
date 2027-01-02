using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.DeviceForms;

/// <summary>Adds one device by SNMP or ping only (#843), with desktop's choices and defaults.</summary>
public sealed partial class AddDeviceViewModel(DeviceStore store, INavigationService navigation, IDialogService dialogs) : ViewModelBase
{
    private readonly SessionScope? _scope = store.Scope();

    /// <summary>Added while the page was covered or on another tab; adding again would be refused as a duplicate.</summary>
    private Func<Task>? _leave;

    [ObservableProperty]
    private string _hostname = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PollerGroupText))]
    private DeviceChoice _pollerGroup = DeviceChoice.DefaultPollerGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortModeText))]
    private DeviceChoice _portMode = DeviceChoice.DefaultPortMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private string _location = string.Empty;

    [ObservableProperty]
    private bool _usePingIfSnmpFails = true;

    /// <summary>LibreNMS's "force add".</summary>
    [ObservableProperty]
    private bool _addWithoutChecking;

    public SnmpForm Snmp { get; } = new() { CredentialsAreOptional = true };

    public string PollerGroupText => PollerGroup.Name;

    public string PortModeText => PortMode.Name;

    public string LocationText => DeviceFieldRules.Typed(Location) ?? "What it reports";

    /// <summary>LibreNMS tries each SNMP version in turn, which can take a while.</summary>
    public string BusyText => "Adding the device…";

    /// <summary>Off while adding, as anything typed by then isn't part of it.</summary>
    public bool CanEdit => !IsBusy && !HasRefusedText;

    public string? RefusedText => store.AddRefusedText;

    public bool HasRefusedText => RefusedText is not null;

    /// <summary>Set by the page: an add that ends after it was left mustn't move whatever is showing by then.</summary>
    public bool IsShowing { get; set; } = true;

    /// <summary>The page is showing again: one that finished adding meanwhile moves on now.</summary>
    public Task ShowAsync()
    {
        IsShowing = true;
        return _leave?.Invoke() ?? Task.CompletedTask;
    }

    [RelayCommand]
    private Task ChoosePollerGroupAsync() => ChooseAsync(new(
        "Poller group", "Which pollers check this device.", PollerGroup.Key, store.PollerGroupsAsync, choice => PollerGroup = choice));

    [RelayCommand]
    private Task ChoosePortModeAsync() => ChooseAsync(new(
        "Match ports by", "How LibreNMS recognises a port if the device renumbers it. ifAlias needs every port to have its own description.",
        PortMode.Key,
        () => Task.FromResult(PortModes),
        choice => PortMode = choice));

    private static IReadOnlyList<DeviceChoice> PortModes { get; } =
    [
        DeviceChoice.DefaultPortMode,
        new(PortAssociationModes.IfIndex, PortAssociationModes.IfIndex, "Its number, which can change when hardware does"),
        new(PortAssociationModes.IfName, PortAssociationModes.IfName, "Its short name, such as Gi1/0/1"),
        new(PortAssociationModes.IfDescr, PortAssociationModes.IfDescr, "Its long name, such as GigabitEthernet1/0/1"),
        new(PortAssociationModes.IfAlias, PortAssociationModes.IfAlias, "The description an administrator gave it"),
    ];

    private Task ChooseAsync(DeviceChoiceRequest request) =>
        navigation.GoToAsync(Routes.DeviceChoice, new Dictionary<string, object> { [Routes.DeviceFormParameter] = request });

    [RelayCommand]
    private Task EditLocationAsync() => navigation.GoToAsync(Routes.DeviceText, new Dictionary<string, object>
    {
        [Routes.DeviceFormParameter] = new DeviceTextRequest("Location", Location, "Leave it blank to use what the device reports.",
            value => DeviceFieldRules.TooLong("location", value, DeviceFieldRules.MaxLocation), (value, _) => Location = value),
    });

    [RelayCommand]
    private Task EditTransportAsync() => navigation.GoToAsync(Routes.DeviceSnmp, new Dictionary<string, object>
    {
        [Routes.DeviceFormParameter] = new DeviceSnmpRequest(new SnmpForm { CredentialsAreOptional = true, Port = Snmp.Port, Transport = Snmp.Transport },
            form => (Snmp.Port, Snmp.Transport) = (form.Port, form.Transport), OnlyTransport: true),
    });

    private bool CanAdd() => CanEdit && _leave is null;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        ErrorMessage = null;
        if ((DeviceFieldRules.Hostname(Hostname) ?? Problem()) is { } problem)
        {
            ErrorMessage = problem;
            return;
        }

        var hostname = Hostname.Trim();
        var request = Build(hostname);
        (DeviceChange Outcome, int? Id)? result = null;
        string? failed = null;
        await RunAsync(async () =>
        {
            try
            {
                result = await store.AddAsync(request, _scope);
            }
            catch (LibreNmsApiException ex)
            {
                // A new try would be refused as a duplicate if this one went through.
                failed = ex.IsTimeout
                    ? "LibreNMS took too long to answer. It may still have added the device, so check Devices before you try again."
                    : ex.ToUserMessage();
                throw;
            }
        }, isRead: false);

        ShowPermission();
        if (failed is not null)
        {
            // RefusedText already says why, when it was the token.
            ErrorMessage = HasRefusedText ? null : failed;
            return;
        }

        switch (result?.Outcome)
        {
            case DeviceChange.Sent:
                Snmp.ForgetCredentials();
                _leave = () => LeaveAsync(hostname, result.Value.Id);
                AddCommand.NotifyCanExecuteChanged();
                if (IsShowing)
                {
                    await _leave();
                }

                break;
            case DeviceChange.OtherServer:
                ErrorMessage = "Not added: DashyNMS is connected to another server now.";
                break;
        }
    }

    /// <summary>To the new device, back through the list so it can open beside it. Without an ID, back with a word that it worked.</summary>
    private async Task LeaveAsync(string hostname, int? id)
    {
        await navigation.GoToAsync(Routes.Back);
        await (id is { } added
            ? navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = added })
            : dialogs.AlertAsync("Device added", $"LibreNMS accepted {hostname}. It shows in Devices once LibreNMS lists it."));
    }

    private string? Problem() => Snmp.Problem(requireCredentials: AddWithoutChecking) is not { } problem ? null
        : AddWithoutChecking && Snmp.IsSnmp && !HasCredentials ? $"{problem} LibreNMS can't try its own without checking the device."
        : problem;

    private bool HasCredentials => Snmp.IsV3 ? Snmp.HasV3Credentials : !string.IsNullOrWhiteSpace(Snmp.Community);

    private AddDeviceRequest Build(string hostname)
    {
        var pollerGroup = PollerGroup.Key is { } key ? int.Parse(key, CultureInfo.InvariantCulture) : (int?)null;
        var location = DeviceFieldRules.Typed(Location);
        bool? force = AddWithoutChecking ? true : null;
        if (Snmp.IsPingOnly)
        {
            return new()
            {
                Hostname = hostname,
                SnmpDisabled = true,
                Os = DeviceFieldRules.Typed(Snmp.Os) ?? "ping",
                SysName = DeviceFieldRules.Typed(Snmp.SysName),
                Hardware = DeviceFieldRules.Typed(Snmp.Hardware),
                PollerGroup = pollerGroup,
                ForceAdd = force,
                Location = location,
            };
        }

        var sendsV3 = Snmp.IsV3 && Snmp.HasV3Credentials;
        return new()
        {
            Hostname = hostname,
            SnmpVersion = Snmp.Version,
            Community = Snmp.IsCommunity ? DeviceFieldRules.Typed(Snmp.Community) : null,
            AuthLevel = sendsV3 ? Snmp.AuthLevel : null,
            AuthName = sendsV3 ? DeviceFieldRules.Typed(Snmp.AuthName) : null,
            AuthPass = sendsV3 && Snmp.NeedsAuth ? Snmp.AuthPassword : null,
            AuthAlgo = sendsV3 ? Snmp.AuthAlgorithm : null,
            CryptoPass = sendsV3 && Snmp.NeedsPrivacy ? Snmp.PrivacyPassword : null,
            CryptoAlgo = sendsV3 ? Snmp.PrivacyAlgorithm : null,
            Port = DeviceFieldRules.ParsePort(Snmp.Port),
            Transport = Snmp.SentTransport,
            PortAssociationMode = PortAssociationModes.Parse(PortMode.Key),
            PollerGroup = pollerGroup,
            ForceAdd = force,
            PingFallback = UsePingIfSnmpFails ? true : null,
            Location = location,
        };
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            ShowPermission();
        }
    }

    private void ShowPermission()
    {
        OnPropertyChanged(nameof(RefusedText));
        OnPropertyChanged(nameof(HasRefusedText));
        OnPropertyChanged(nameof(CanEdit));
        AddCommand.NotifyCanExecuteChanged();
    }
}
