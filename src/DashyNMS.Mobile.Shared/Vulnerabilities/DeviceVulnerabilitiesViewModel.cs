using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// Device Details -> Vulnerabilities section (#765). Shares the active
/// <see cref="IMobileAdvisoryService"/> snapshot with the fleet view and surfaces
/// per-device firmware assessment status, findings, uncertainty, stale data,
/// source links and safe CSV export.
/// </summary>
public sealed partial class DeviceVulnerabilitiesViewModel : ViewModelBase, IDisposable
{
    private static readonly string[] CsvHeaders =
    [
        "Device",
        "Installed Firmware",
        "CVE ID",
        "Severity",
        "CVSS",
        "KEV",
        "Applicability",
        "Applicable Range",
        "Published",
        "Data Status",
        "Summary",
        "Source Link",
    ];

    private readonly IMobileAdvisoryService _advisories;
    private readonly CorePolling _polling;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IShareService _share;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _context;
    private int _deviceId;
    private string? _highlightCveId;
    private bool _hasDeviceResult;
    private bool _disposed;

    public DeviceVulnerabilitiesViewModel(
        IMobileAdvisoryService advisories,
        CorePolling polling,
        INavigationService navigation,
        IDialogService dialogs,
        IShareService share,
        TimeProvider? time = null)
    {
        _advisories = advisories;
        _polling = polling;
        _navigation = navigation;
        _dialogs = dialogs;
        _share = share;
        _time = time ?? TimeProvider.System;
        _context = SynchronizationContext.Current;
        Attach();
    }

    public void Attach()
    {
        if (_disposed) return;
        _advisories.Changed -= OnAdvisoriesChanged;
        _advisories.Changed += OnAdvisoriesChanged;
    }

    public void Detach() => _advisories.Changed -= OnAdvisoriesChanged;

    public BulkObservableCollection<VulnerabilityFindingItem> Findings { get; } = new();

    public string ConsentDisclosureText => AdvisoryRefreshService.ConsentDisclosure;
    public string PublicIpDisclosureText => AdvisoryPresentation.PublicIpDisclosure;
    public string ScopeDisclosureText => AdvisoryPresentation.ScopeDisclosure;
    public string LocalPrivacyNoteText => AdvisoryPresentation.LocalPrivacyNote;
    public string NvdNoticeText => AdvisoryRefreshService.NvdNotice;
    public string KevNoticeText => AdvisoryRefreshService.KevNotice;

    [ObservableProperty]
    private bool _wasDeclined;

    [ObservableProperty]
    private string _deviceName = "Device";

    [ObservableProperty]
    private string _installedFirmware = string.Empty;

    [ObservableProperty]
    private string _statusHeadline = string.Empty;

    [ObservableProperty]
    private string _statusDetail = string.Empty;

    [ObservableProperty]
    private bool _isStale;

    [ObservableProperty]
    private bool _isUnsupported;

    public bool IsEnabled => _advisories.IsEnabled;
    public bool ShowConsentCard => !IsEnabled;
    public bool ShowEnabledContent => IsEnabled;
    public bool IsRefreshing => _advisories.IsRefreshing;
    public override bool IsReloading => IsBusy || IsRefreshing;
    public string? ProgressText => _advisories.ProgressText;
    public bool HasProgress => !string.IsNullOrWhiteSpace(ProgressText);
    public bool ShowRefreshProgress => HasProgress && _hasDeviceResult;
    public bool HasFindings => Findings.Count > 0;
    public bool CanExportCsv => IsEnabled && Findings.Count > 0;

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(DeviceName)) parts.Add(DeviceName);
            if (!string.IsNullOrWhiteSpace(InstalledFirmware)) parts.Add(InstalledFirmware);
            var freshness = AdvisoryPresentation.FormatFreshness(_advisories.Snapshot.LastSuccess, _time.GetUtcNow(), IsStale);
            if (!string.IsNullOrWhiteSpace(freshness)) parts.Add(freshness);
            return string.Join(" · ", parts);
        }
    }

    public void Load(int deviceId, string? cveId = null)
    {
        _deviceId = deviceId;
        _highlightCveId = string.IsNullOrWhiteSpace(cveId) ? null : cveId.Trim();
        Rebuild();
    }

    [RelayCommand]
    private async Task EnableAsync()
    {
        WasDeclined = false;
        var cached = _polling.CachedDeviceNames.Values.ToList();
        if (cached.Count > 0)
        {
            _advisories.UpdateVisibleDevices(cached, isComplete: true);
        }

        await _advisories.EnableAsync();
    }

    [RelayCommand]
    private void Decline() => WasDeclined = true;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        await _advisories.RefreshAsync(manual: true);
    }

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Disable vulnerability checks?",
            "This stops NVD and CISA KEV checks for this connection and clears cached vulnerability results.",
            "Disable",
            "Cancel");
        if (confirmed)
        {
            _advisories.Disable();
        }
    }

    [RelayCommand]
    private Task OpenFindingAsync(VulnerabilityFindingItem? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        return _navigation.GoToAsync(
            Routes.VulnerabilityDetail,
            new Dictionary<string, object> { [Routes.AdvisoryFindingParameter] = item });
    }

    [RelayCommand]
    private Task OpenDefinitionsSettingsAsync() =>
        _navigation.GoToAsync(Routes.VulnerabilityDefinitionsSettings);

    [RelayCommand]
    private Task ExportCsvAsync()
    {
        if (!CanExportCsv)
        {
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            var rows = Findings.Select(f => (IReadOnlyList<string?>)
            [
                f.DeviceName,
                f.InstalledFirmware,
                f.CveId,
                f.SeverityLabel,
                f.CvssDisplay,
                f.IsKev ? (f.KevDateAdded is { } d ? $"Yes ({d:yyyy-MM-dd})" : "Yes") : "No",
                f.ApplicabilityLabel,
                f.ApplicableRange,
                f.PublishedDisplay,
                f.DataFreshnessLabel,
                f.Summary,
                f.PrimarySourceLink ?? string.Empty,
            ]);

            var safeFilePrefix = string.Concat(DeviceName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
            if (string.IsNullOrWhiteSpace(safeFilePrefix))
            {
                safeFilePrefix = $"device-{_deviceId}";
            }

            var csv = AdvisoryPresentation.BuildSafeCsv(CsvHeaders, rows);
            _share.ClearExports();
            await _share.ShareTextFileAsync($"{safeFilePrefix}-vulnerabilities.csv", csv, "text/csv", "Export device vulnerabilities CSV");
        }, isRead: false);
    }

    private void OnAdvisoriesChanged(object? sender, EventArgs e)
    {
        if (_context is { } context)
        {
            context.Post(_ => Rebuild(), null);
        }
        else
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        if (_disposed)
        {
            return;
        }

        ErrorMessage = _advisories.ErrorMessage;
        var device = _advisories.LatestDevices.FirstOrDefault(d => d.DeviceId == _deviceId)
                     ?? (_polling.CachedDeviceNames.TryGetValue(_deviceId, out var cachedDevice) ? cachedDevice : null);

        DeviceName = !string.IsNullOrWhiteSpace(device?.Display)
            ? device!.Display!
            : !string.IsNullOrWhiteSpace(device?.Hostname)
                ? device!.Hostname!
                : (_deviceId > 0 ? $"Device {_deviceId}" : "Device");
        var osKey = device?.Os ?? string.Empty;
        var version = (device?.Version ?? string.Empty).Trim();
        InstalledFirmware = string.IsNullOrWhiteSpace(version)
            ? AdvisoryPresentation.FormatOsDisplayName(osKey)
            : string.IsNullOrWhiteSpace(osKey) ? version : $"{osKey} {version}";

        var result = _deviceId > 0 ? _advisories.GetDeviceResult(_deviceId) : null;
        _hasDeviceResult = result is not null;
        IsStale = result is { IsCurrent: false };
        IsUnsupported = result?.Status == DeviceAdvisoryStatus.UnsupportedProduct;

        if (!IsEnabled)
        {
            Findings.Clear();
            StatusHeadline = string.Empty;
            StatusDetail = string.Empty;
        }
        else if (result is null)
        {
            Findings.Clear();
            StatusHeadline = IsRefreshing ? "Checking firmware…" : "Not assessed yet";
            StatusDetail = IsRefreshing
                ? (!string.IsNullOrWhiteSpace(ProgressText)
                    ? ProgressText!
                    : "Comparing this device's firmware against NVD and CISA KEV.")
                : "Pull to refresh to check this device's firmware.";
        }
        else
        {
            var items = result.Advisories
                .Select(a => VulnerabilityFindingItem.From(device, result, a))
                .OrderByDescending(f => !string.IsNullOrWhiteSpace(_highlightCveId) && string.Equals(f.CveId, _highlightCveId, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Severity.Level)
                .ThenByDescending(f => f.Severity.BaseScore ?? -1)
                .ThenByDescending(f => f.IsKev)
                .ToList();

            if (!string.IsNullOrWhiteSpace(_highlightCveId))
            {
                foreach (var item in items)
                {
                    item.IsSelected = string.Equals(item.CveId, _highlightCveId, StringComparison.OrdinalIgnoreCase);
                }
            }

            Findings.ReplaceAll(items);

            var statusCopy = result.Status switch
            {
                DeviceAdvisoryStatus.PotentialMatches => (
                    Headline: items.Count == 1 ? "1 potential CVE match" : $"{items.Count} potential CVE matches",
                    Detail: IsStale ? "Showing cached offline results. Refresh when online to confirm." : "Review each advisory against the installed firmware."),
                DeviceAdvisoryStatus.Unresolved => (
                    Headline: "Uncertain firmware match",
                    Detail: result.StatusReason ?? "Installed firmware build could not be conclusively compared against advisory ranges."),
                DeviceAdvisoryStatus.NoKnownMatches => (
                    Headline: "No known vulnerability matches",
                    Detail: IsStale ? "Based on cached offline data. Refresh when online for the latest advisories." : "No matching NVD advisories were found for the reported firmware."),
                DeviceAdvisoryStatus.MissingVersion => (
                    Headline: "Missing firmware version",
                    Detail: result.StatusReason ?? "LibreNMS did not report a firmware version for this device."),
                DeviceAdvisoryStatus.UnsupportedProduct => (
                    Headline: "Unsupported device type",
                    Detail: result.StatusReason ?? $"LibreNMS OS “{AdvisoryPresentation.FormatOsDisplayName(result.OperatingSystem ?? osKey)}” is not mapped in the active vulnerability definitions."),
                DeviceAdvisoryStatus.DataUnavailable => (
                    Headline: "Advisory data unavailable",
                    Detail: result.StatusReason ?? "Could not fetch advisory data for this device. Try refreshing again."),
                _ => (Headline: "Not assessed", Detail: string.Empty),
            };
            StatusHeadline = statusCopy.Headline;
            StatusDetail = statusCopy.Detail;
        }

        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(ShowConsentCard));
        OnPropertyChanged(nameof(ShowEnabledContent));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(IsReloading));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ShowRefreshProgress));
        OnPropertyChanged(nameof(HasFindings));
        OnPropertyChanged(nameof(CanExportCsv));
        OnPropertyChanged(nameof(Subtitle));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _advisories.Changed -= OnAdvisoriesChanged;
    }
}
