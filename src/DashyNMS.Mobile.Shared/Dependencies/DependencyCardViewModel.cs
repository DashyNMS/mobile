using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;

namespace DashyNMS.Mobile.Dependencies;

/// <summary>
/// Device Details' Dependencies card (#841): what the device depends on above it
/// and what depends on it below, as desktop's. A device opens its own page
/// rather than moving the card, as a phone's Back is the way to return.
/// </summary>
public sealed partial class DependencyCardViewModel(DeviceParents parents, ISettingsStore settings, INavigationService navigation) : ObservableObject
{
    /// <summary>Of the devices behind one, how many show here: a core switch can have hundreds.</summary>
    internal const int MaxChildrenShown = 6;

    private int _load;
    private int _changes;
    private IReadOnlyList<int> _allChildren = [];

    private DeviceState? _state;

    /// <summary>LibreNMS said what this device depends on, so there's something safe to edit.</summary>
    private bool _isKnown;

    public int DeviceId { get; private set; }

    /// <summary>Nothing to say before a device is asked for, or once LibreNMS has no such device.</summary>
    [ObservableProperty]
    private bool _isVisible;

    /// <summary>The first load for this device. Later ones keep what's shown.</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>What stands in for the tree, or goes beneath one that's incomplete.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? _message;

    /// <summary>The list didn't arrive, and asking again may work.</summary>
    [ObservableProperty]
    private bool _canRetry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasParents), nameof(HasTree))]
    private IReadOnlyList<DependencyNode> _parents = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChildren), nameof(HasTree), nameof(HasMoreChildren), nameof(MoreChildrenText))]
    private IReadOnlyList<DependencyNode> _children = [];

    [ObservableProperty]
    private DependencyNode? _current;

    /// <summary>Why Edit is off for this account; null while it's allowed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditRefusedText))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand))]
    private string? _editRefusedText;

    public bool HasMessage => Message is not null;

    public bool HasParents => Parents.Count > 0;

    public bool HasChildren => Children.Count > 0;

    public bool HasTree => HasParents || HasChildren;

    public bool HasEditRefusedText => EditRefusedText is not null;

    public bool HasMoreChildren => _allChildren.Count > Children.Count;

    public string MoreChildrenText => $"Show all {_allChildren.Count.ToString("N0", CultureInfo.CurrentCulture)}";

    /// <summary>Parents may have been saved since this card last loaded.</summary>
    public bool IsOld => IsVisible && _changes != parents.Changes;

    /// <summary>Puts the card away, for a device LibreNMS no longer has.</summary>
    public void Clear()
    {
        _load++;
        IsVisible = false;
    }

    /// <param name="state">The state in the page's header, which knows of maintenance and the device list doesn't.</param>
    public async Task LoadAsync(int deviceId, DeviceState? state)
    {
        var load = ++_load;
        if (deviceId != DeviceId || !IsVisible)
        {
            DeviceId = deviceId;
            Show(null);
            IsLoading = true;
        }

        _state = state;
        IsVisible = true;
        EditRefusedText = parents.RefusedText(deviceId);
        var changes = parents.Changes;
        try
        {
            var devices = await parents.DevicesAsync();
            if (load != _load)
            {
                return;
            }

            _changes = changes;
            Show(devices);
        }
        catch (OperationCanceledException)
        {
            // Another server, whose sign-in reloads the page.
        }
        catch (Exception ex)
        {
            if (load != _load)
            {
                return;
            }

            _changes = changes;
            Show(null);
            Message = VisibleTotals.Describe(VisibleTotals.Classify(null, ex), 0, "dependencies");
            CanRetry = ex is not LibreNmsApiException { IsPermissionDenied: true };
        }
        finally
        {
            if (load == _load)
            {
                IsLoading = false;

                // Loading waits for a save under way, which may have just been refused.
                EditRefusedText = parents.RefusedText(deviceId);
                EditCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Keeps this device's box the same as the header when a maintenance answer comes later.</summary>
    public void ShowState(DeviceState? state)
    {
        _state = state;
        if (Current is { } current && state is not null)
        {
            Current = current with { State = state };
        }
    }

    private void Show(IReadOnlyList<Device>? devices)
    {
        CanRetry = false;
        Message = null;
        var byId = (devices ?? []).GroupBy(d => d.DeviceId).ToDictionary(g => g.Key, g => g.First());
        _isKnown = byId.GetValueOrDefault(DeviceId)?.ParentIds is not null;
        if (devices is null)
        {
            _allChildren = [];
            Current = null;
            Parents = [];
            Children = [];
            return;
        }

        var tree = DeviceDependencies.Build(devices);
        DependencyNode Node(int id, string relation) => new(id, NameOf(byId.GetValueOrDefault(id), id, settings),
            byId.GetValueOrDefault(id)?.ReportedState, relation, tree.DependentsOf(id).Count);

        // A device in its own set would be drawn above and below itself.
        _allChildren = tree.ChildrenOf(DeviceId).Where(id => id != DeviceId).ToList();
        var children = _allChildren.Select(id => Node(id, "Depends on this device")).OrderBy(n => n.Name, NaturalOrder.Instance).ToList();
        if (children.Count > MaxChildrenShown)
        {
            // What's down comes first, or it could be among the ones not shown.
            children = children.OrderBy(c => c.State == DeviceState.Down ? 0 : 1).Take(MaxChildrenShown).ToList();
        }

        var current = Node(DeviceId, DependencyNode.ThisDevice);
        Current = current with { State = _state ?? current.State };
        Parents = tree.ParentsOf(DeviceId).Where(id => id != DeviceId).Distinct().Select(id => Node(id, "Depends on")).OrderBy(n => n.Name, NaturalOrder.Instance).ToList();
        Children = children;
        Message = !_isKnown ? "LibreNMS didn't say what this device depends on."
            : HasTree ? null
            : "No dependencies set. Choose what this device depends on, and LibreNMS holds back its alerts while all of those are down.";
    }

    /// <summary>The device's name in the style chosen in Settings. A deleted parent has only its ID left.</summary>
    internal static string NameOf(Device? device, int deviceId, ISettingsStore settings) => device is null
        ? FormattableString.Invariant($"Device {deviceId}")
        : settings.Current.DeviceNameStyle.Resolve(device, device.Hostname);

    [RelayCommand]
    private Task RetryAsync()
    {
        IsLoading = true;
        Message = null;
        CanRetry = false;
        return LoadAsync(DeviceId, _state);
    }

    [RelayCommand]
    private Task OpenAsync(DependencyNode? node) => node is not { CanOpen: true }
        ? Task.CompletedTask
        : navigation.GoToAsync(Routes.DeviceDetail, new Dictionary<string, object> { [Routes.DeviceIdParameter] = node.DeviceId });

    /// <summary>All of them in the Devices list, which can search and sort however many there are.</summary>
    [RelayCommand]
    private Task ShowAllChildrenAsync() => navigation.GoToAsync(Routes.Devices, new Dictionary<string, object>
    {
        [Routes.DeviceIdsParameter] = string.Join(",", _allChildren.Select(id => id.ToString(CultureInfo.InvariantCulture))),
        [Routes.DeviceIdsLabelParameter] = $"Depend on {Current?.Name}",
    });

    private bool CanEdit() => _isKnown && !IsLoading && EditRefusedText is null;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task EditAsync() => navigation.GoToAsync(Routes.EditParents, new Dictionary<string, object>
    {
        [Routes.DeviceIdParameter] = DeviceId,
        [Routes.DeviceNameParameter] = Current?.Name ?? string.Empty,
    });

    /// <summary>LibreNMS may have refused a change on the edit page since this was shown.</summary>
    public void ShowPermission() => EditRefusedText = parents.RefusedText(DeviceId);
}
