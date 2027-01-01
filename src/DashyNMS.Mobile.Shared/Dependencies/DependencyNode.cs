using System.Globalization;
using DesktopNMS.Core.Models;

namespace DashyNMS.Mobile.Dependencies;

/// <summary>One device in the Dependencies card's tree.</summary>
/// <param name="State">Null for a parent LibreNMS no longer has, or this account can't see.</param>
/// <param name="Relation">Its place in the tree, in words: the drawing shows it only by position.</param>
/// <param name="Behind">How many devices depend on it, directly or through others.</param>
public sealed record DependencyNode(int DeviceId, string Name, DeviceState? State, string Relation, int Behind)
{
    /// <summary>What the page's own device is called in the tree.</summary>
    internal const string ThisDevice = "This device";

    private bool IsCurrent => Relation == ThisDevice;

    /// <summary>
    /// "Down · 4 devices behind it": what an outage reaches, on any device that's down,
    /// and always on the page's own device.
    /// </summary>
    public string StateText => State is not { } state ? "No longer in LibreNMS, or hidden from this account"
        : Behind > 0 && (IsCurrent || state == DeviceState.Down) ? $"{state.ToDisplayString()} · {BehindText(Behind)}"
        : state.ToDisplayString();

    /// <summary>There is a page to open: not the one already showing, nor a device LibreNMS doesn't list.</summary>
    public bool CanOpen => State is not null && !IsCurrent;

    /// <summary>The whole box as one phrase, for a screen reader.</summary>
    public string Description => $"{Relation}: {Name}, {StateText.Replace(" · ", ", ", StringComparison.Ordinal)}";

    public string? Hint => CanOpen ? "Opens this device" : null;

    internal static string BehindText(int count) => count == 1
        ? "1 device behind it"
        : $"{count.ToString("N0", CultureInfo.CurrentCulture)} devices behind it";
}
