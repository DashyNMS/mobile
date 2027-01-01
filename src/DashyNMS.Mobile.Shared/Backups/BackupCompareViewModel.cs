using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.Unimus;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Backups;

namespace DashyNMS.Mobile.Backups;

/// <summary>What to compare: devices, the first being the reference, or one device's last change.</summary>
public sealed record BackupCompareRequest(IReadOnlyList<BackupDevice> Devices, BackupsViewModel List)
{
    /// <summary>The first device's latest version against the one before it.</summary>
    public bool SeesChange { get; init; }

    /// <summary>How many more were chosen, but have no backup.</summary>
    public int LeftOut { get; init; }

    /// <summary>Which backup server the devices' ids belong to, as the list beneath can be read from another by the time they're compared.</summary>
    public int Revision { get; init; } = List.BackupsRevision;
}

/// <summary>
/// One configuration as the reference, and how each of the others differs from
/// it (#856). Either side can be an older version, and one device's two
/// versions show what a change did. No configuration is kept or logged.
/// </summary>
public sealed partial class BackupCompareViewModel : ViewModelBase
{
    /// <summary>With the reference. Each comparison is held in memory, and a configuration can be megabytes.</summary>
    public const int MaxDevices = 20;

    internal const string OtherVersion = "Another version";
    internal const string OtherDevice = "Another device";

    private readonly IConfigBackupSource _source;
    private readonly UnimusSetup _setup;
    private readonly IShareService _share;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly HashSet<int> _expanded = [];

    /// <summary>A few at a time, so a long list doesn't hold up everything else the backup server does.</summary>
    private readonly SemaphoreSlim _turns = new(2);

    private CancellationTokenSource _open = new();
    private BackupCompareRequest? _request;
    private int _revision;
    private ConfigDiffView? _view;
    private int _changeIndex = -1;

    [ObservableProperty]
    private BackupSide? _reference;

    [ObservableProperty]
    private BackupSide? _selected;

    public BackupCompareViewModel(IConfigBackupSource source, UnimusSetup setup, IShareService share, INavigationService navigation, IDialogService dialogs)
    {
        _source = source;
        _setup = setup;
        _share = share;
        _navigation = navigation;
        _dialogs = dialogs;
    }

    /// <summary>Asks the page to show a line, by its place in <see cref="Lines"/>.</summary>
    public event EventHandler<int>? ScrollRequested;

    /// <summary>What's compared with the reference, one chip each.</summary>
    public BulkObservableCollection<BackupSide> Others { get; } = new();

    public BulkObservableCollection<UnimusDiffItem> Lines { get; } = new();

    public string Title => _request?.SeesChange == true && IsOneDevice ? "What changed" : "Compare";

    public bool HasSides => Reference is not null && Selected is not null;

    /// <summary>More than one to switch between; the line beneath already names a single one.</summary>
    public bool HasChips => Others.Count > 1;

    /// <summary>"Against core-sw-01, 29 Dec 2026 02:00": the "−" side.</summary>
    public string ReferenceText => Reference is { } side ? side.Identity : string.Empty;

    /// <summary>The "+" side.</summary>
    public string SelectedText => Selected is { } side ? side.Identity : string.Empty;

    /// <summary>"2 changes · +3 −2".</summary>
    public string SummaryText => _view is { HasDifferences: true } view
        ? $"{BackupText.Count(view.ChangeStarts.Count, "change")} · +{view.AddedCount:N0} −{view.RemovedCount:N0}"
        : string.Empty;

    public string LeftOutText => _request is not { LeftOut: > 0 } request ? string.Empty
        : $"{BackupText.Count(request.LeftOut, "selected device")} {(request.LeftOut == 1 ? "has" : "have")} no backup to compare, so {(request.LeftOut == 1 ? "it's" : "they're")} left out.";

    public bool HasLeftOut => LeftOutText.Length > 0;

    public bool IsComparing => IsBusy || Selected?.IsComparing == true;

    /// <summary>Why this pair couldn't be compared, or there's nothing to compare at all.</summary>
    public string? Problem => ErrorMessage ?? Selected?.Problem;

    public bool HasProblem => !IsComparing && Problem is not null;

    /// <summary>In place of the lines when there are none to show.</summary>
    public string MessageText
    {
        get
        {
            if (IsComparing || Problem is not null || Reference is not { } reference || Selected is not { Comparison: { } comparison } selected)
            {
                return string.Empty;
            }

            if (comparison.IsComparable)
            {
                return selected.IsIdentical ? "These two configurations have the same lines." : string.Empty;
            }

            var binary = new[] { reference, selected }.Where(s => !s.Backup.IsText).Select(s => s.Device.Name).Distinct().ToList();
            return binary.Count == 1 ? $"{binary[0]}'s backup isn't text, so there are no lines to compare."
                : $"The backups of {string.Join(" and ", binary)} aren't text, so there are no lines to compare.";
        }
    }

    public bool HasMessage => MessageText.Length > 0;

    public bool HasLines => Lines.Count > 0;

    public bool CanGoToNext => _view is { } view && _changeIndex < view.ChangeStarts.Count - 1;

    public bool CanGoToPrevious => _changeIndex > 0;

    private bool IsOneDevice => Reference is { } reference && Others.Count == 1 && Others[0].Device.DeviceId == reference.Device.DeviceId;

    public async Task LoadAsync(BackupCompareRequest request)
    {
        Close();
        _open = new CancellationTokenSource();
        _request = request;
        _revision = request.Revision;
        Reference = null;
        Selected = null;
        Others.Clear();
        ErrorMessage = null;
        Render();
        if (request.SeesChange)
        {
            await LoadChangeAsync(request.Devices[0]);
            return;
        }

        Reference = Side(request.Devices[0], request.Devices[0].Status.Latest!);
        Others.ReplaceAll(request.Devices.Skip(1).Take(MaxDevices - 1).Select(d => Side(d, d.Status.Latest!)).ToList());
        Select(Others.FirstOrDefault());
        await CompareAllAsync();
    }

    /// <summary>Gone for good, so the configurations still waited for needn't be sent.</summary>
    public void Close() => _open.Cancel();

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ErrorMessage))
        {
            NotifyShown();
        }
    }

    [RelayCommand]
    private Task SelectAsync(BackupSide? side)
    {
        if (side is not null && side != Selected)
        {
            Select(side);
        }

        return Task.CompletedTask;
    }

    /// <summary>The same again, after it couldn't be read.</summary>
    [RelayCommand]
    private Task RetryAsync() => _request is not { } request ? Task.CompletedTask
        : Selected is { } side && ErrorMessage is null ? CompareAsync(side)
        : LoadAsync(request);

    /// <summary>Another version of the reference, or another device in its place.</summary>
    [RelayCommand]
    private async Task ChangeReferenceAsync()
    {
        if (Reference is not { } reference || _request is not { } request)
        {
            return;
        }

        var choice = await _dialogs.ChooseAsync($"Compare against {reference.Device.Name}", [OtherVersion, OtherDevice]);
        if (choice == OtherVersion)
        {
            await ChooseVersionAsync(reference);
        }
        else if (choice == OtherDevice)
        {
            await PickAsync(BackupChoices.OfDevices("Compare against", request.List.Comparable(), SetReferenceAsync, reference.Device.DeviceId));
        }
    }

    [RelayCommand]
    private Task ChangeVersionAsync() => Selected is { } side ? ChooseVersionAsync(side) : Task.CompletedTask;

    [RelayCommand]
    private void Expand(UnimusDiffItem? line)
    {
        if (line is { IsHidden: true } && _expanded.Add(line.Row.HiddenStart))
        {
            var index = _changeIndex;
            Render();
            _changeIndex = index;
            NotifyShown();
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoToNext))]
    private void NextChange() => GoToChange(_changeIndex + 1);

    [RelayCommand(CanExecute = nameof(CanGoToPrevious))]
    private void PreviousChange() => GoToChange(_changeIndex - 1);

    /// <summary>The whole comparison as a standard unified diff, whatever the page has folded away.</summary>
    [RelayCommand(CanExecute = nameof(HasLines))]
    private Task ShareAsync()
    {
        if (Reference is not { } original || Selected is not { Comparison.Diff: { } diff } revised)
        {
            return Task.CompletedTask;
        }

        var text = diff.ToUnifiedDiff(
            UnimusExport.FileHeader(original.Device.Name, original.Backup.ChangedUtc),
            UnimusExport.FileHeader(revised.Device.Name, revised.Backup.ChangedUtc));
        var name = original.Device.DeviceId == revised.Device.DeviceId ? revised.Device.Name : $"{original.Device.Name}-{revised.Device.Name}";
        return _share.ShareTextFileAsync(UnimusExport.FileNameFor(name, revised.Backup.ChangedUtc.ToLocalTime(), ".diff"), text, "text/x-diff", "Share changes");
    }

    private BackupSide Side(BackupDevice device, ConfigBackup backup) => new(device, backup, SelectCommand);

    /// <summary>What the device's last change did: its latest version, against the one before.</summary>
    private Task LoadChangeAsync(BackupDevice device) => RunAsync(async () =>
    {
        var request = _request;
        var change = device.RecentChange ?? new ConfigChange(device.DeviceId, device.Status.SourceDeviceId!, device.Status.Latest!, null);
        ThrowIfServerChanged();
        var versions = await _source.ReadChangeAsync(change);
        if (request != _request)
        {
            return;
        }

        if (versions is not { Previous: { } previous })
        {
            throw new ConfigBackupException(versions is null ? "The backup server no longer has this version."
                : $"This is {device.Name}'s first backup, so there's nothing earlier to compare it with.");
        }

        Reference = Side(device, previous);
        Others.ReplaceAll([Side(device, versions.Current)]);
        Select(Others[0]);
        _ = CompareAllAsync();
    });

    /// <summary>One of those being compared changes places with the reference; any other device takes over from it.</summary>
    private Task SetReferenceAsync(BackupDevice device)
    {
        if (Reference is not { } old || old.Device.DeviceId == device.DeviceId)
        {
            return Task.CompletedTask;
        }

        if (Others.FirstOrDefault(s => s.Device.DeviceId == device.DeviceId) is { } other)
        {
            other.Forget();
            Others.ReplaceAll(Others.Select(s => s == other ? old : s).ToList());
            Reference = other;
            Select(Selected == other ? old : Selected);
        }
        else
        {
            Reference = Side(device, device.Status.Latest!);
            NotifySides();
        }

        return CompareAllAsync();
    }

    /// <summary>Ten or so at a time: the server sends every one's configuration with it.</summary>
    private Task ChooseVersionAsync(BackupSide side) => PickAsync(new BackupChoices($"{side.Device.Name} versions", CanSearch: false, async page =>
    {
        ThrowIfServerChanged();
        var read = await _source.ReadHistoryAsync(side.Device.Status.SourceDeviceId!, page);
        return new BackupChoicePage(read.Backups.Select(b => new BackupChoice(
            BackupText.Date(b.ChangedUtc),
            b.Id == side.Device.Status.Latest?.Id ? "Latest" : "Last backed up " + BackupText.Date(b.LastSeenUtc),
            b.Id == side.Backup.Id,
            () =>
            {
                side.Choose(b);
                NotifySides();
                return side == Reference ? CompareAllAsync() : CompareAsync(side);
            })).ToList(), read.HasMore);
    }));

    private Task PickAsync(BackupChoices choices) =>
        _navigation.GoToAsync(Routes.BackupPicker, new Dictionary<string, object> { [Routes.BackupParameter] = choices });

    /// <summary>The ids compared belong to the server that was set up when the page opened.</summary>
    private void ThrowIfServerChanged()
    {
        if (_revision != _setup.Revision)
        {
            throw new ConfigBackupException("The backup server's settings changed. Go back to Backups and compare again.");
        }
    }

    /// <summary>The one on show first.</summary>
    private Task CompareAllAsync() => Task.WhenAll(Others.OrderByDescending(s => s == Selected).Select(CompareAsync).ToList());

    private async Task CompareAsync(BackupSide side)
    {
        if (Reference is not { } reference)
        {
            return;
        }

        var attempt = side.Begin();
        RenderIfSelected(side);
        ConfigComparison? comparison = null;
        ConfigDiffView? counts = null;
        string? problem = null;
        var open = _open.Token;
        try
        {
            await _turns.WaitAsync(open);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            // Another version may have been chosen while this one waited.
            if (open.IsCancellationRequested || !side.IsCurrent(attempt))
            {
                return;
            }

            ThrowIfServerChanged();
            comparison = await _source.CompareAsync(reference.ToSide(), side.ToSide(), open);

            // Counting a long configuration's lines would hold up the page.
            counts = comparison.Diff is { } diff ? await Task.Run(() => diff.Build(new ConfigDiffOptions { OnlyChanged = true })) : null;
        }
        catch (OperationCanceledException) when (open.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Only Core's own messages are shown: another's could quote what it couldn't read.
            (comparison, counts) = (null, null);
            problem = ex is ConfigBackupException ? ex.Message : "These backups couldn't be compared. Try again.";
        }
        finally
        {
            _turns.Release();
        }

        if (side.Complete(attempt, comparison, counts, problem))
        {
            RenderIfSelected(side);
        }
    }

    private void Select(BackupSide? side)
    {
        foreach (var other in Others)
        {
            other.IsSelected = other == side;
        }

        Selected = side;
        RenderIfSelected(side);
        NotifySides();
    }

    private void RenderIfSelected(BackupSide? side)
    {
        if (side == Selected)
        {
            _expanded.Clear();
            Render();
        }
    }

    private void Render()
    {
        _view = Selected?.Comparison?.Diff?.Build(new ConfigDiffOptions { OnlyChanged = true, ExpandedHiddenStarts = _expanded });
        _changeIndex = -1;
        Lines.ReplaceAll(_view is { HasDifferences: true } ? _view.Rows.Select(r => new UnimusDiffItem(ToRow(r))).ToList() : []);
        NotifyShown();
    }

    /// <summary>As the lines a device's own history compares, so both read the same.</summary>
    private static UnimusDiffRow ToRow(ConfigDiffRow row) => new(
        row.Kind switch
        {
            ConfigDiffRowKind.Removed => UnimusDiffRowKind.Removed,
            ConfigDiffRowKind.Added => UnimusDiffRowKind.Added,
            ConfigDiffRowKind.Hidden => UnimusDiffRowKind.Hidden,
            _ => UnimusDiffRowKind.Common,
        },
        row.OldNumber, row.NewNumber, row.Text, row.HiddenCount, row.HiddenStart);

    private void GoToChange(int index)
    {
        _changeIndex = index;
        ScrollRequested?.Invoke(this, _view!.ChangeStarts[index]);
        NotifyShown();
    }

    private void NotifySides()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HasSides));
        OnPropertyChanged(nameof(HasChips));
        OnPropertyChanged(nameof(ReferenceText));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(LeftOutText));
        OnPropertyChanged(nameof(HasLeftOut));
    }

    private void NotifyShown()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(IsComparing));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(MessageText));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(CanGoToNext));
        OnPropertyChanged(nameof(CanGoToPrevious));
        NextChangeCommand.NotifyCanExecuteChanged();
        PreviousChangeCommand.NotifyCanExecuteChanged();
        ShareCommand.NotifyCanExecuteChanged();
    }
}
