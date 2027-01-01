using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DashyNMS.Mobile.Fleet;

/// <summary>
/// One chip on a whole-network list. As on Health and Devices, a lit chip's
/// lines are in the list and tapping it takes them out.
/// </summary>
public sealed partial class FleetFilter : ObservableObject
{
    private readonly Action<FleetFilter> _changed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private bool _isIncluded;

    /// <summary>Null until the first load, so a count is never shown before there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(Description))]
    private int? _count;

    /// <param name="tone">The colour it's lit in: Critical, Warning, Ok, Primary or Inactive.</param>
    public FleetFilter(string key, string label, string tone, bool isIncluded, Action<FleetFilter> changed)
    {
        Key = key;
        Label = label;
        Tone = tone;
        _isIncluded = isIncluded;
        _changed = changed;
    }

    public string Key { get; }

    public string Label { get; }

    public string Tone { get; }

    /// <summary>"Down 13".</summary>
    public string Text => Count is { } count ? $"{Label} {count.ToString("N0", CultureInfo.CurrentCulture)}" : Label;

    public string Description => $"{Text}, {(IsOnly ? IsIncluded ? "only these are shown" : "off" : IsIncluded ? "included" : "excluded")}";

    /// <summary>Lit, it shows its own lines and no others, rather than adding them to the rest (#856).</summary>
    public bool IsOnly { get; init; }

    [RelayCommand]
    private void Toggle() => IsIncluded = !IsIncluded;

    partial void OnIsIncludedChanged(bool value) => _changed(this);
}
