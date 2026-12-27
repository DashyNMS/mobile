using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopNMS.Core.Services.Advisories;

namespace DashyNMS.Mobile.Vulnerabilities;

/// <summary>
/// When each device and CVE pair was first matched on this phone (#768). Core
/// keeps which matches it has seen but not when, and a CVE's publication date
/// says nothing about when it reached this network, so "newly detected" needs
/// its own record.
/// </summary>
/// <remarks>
/// One file per account and connection, as Core's advisory cache, so nobody's
/// matches mix. Not thread-safe: <see cref="MobileAdvisoryService"/> uses it
/// under its own lock.
/// </remarks>
internal sealed class AdvisoryFirstDetections
{
    /// <summary>How many matches no longer reported are remembered, so one that comes back isn't new again.</summary>
    internal const int MaxAbsent = 5000;

    private readonly string? _path;
    private readonly Dictionary<AdvisoryKey, DateTimeOffset> _detected = [];
    private AdvisorySnapshot? _synced;

    /// <summary>Something recorded isn't on disk yet, so the next results try the save again.</summary>
    private bool _unsaved;

    /// <summary>Whether a baseline exists, after which an unknown match was detected now rather than some time before.</summary>
    private bool _hasBaseline;

    private AdvisoryFirstDetections(string? path) => _path = path;

    /// <summary>Reads what was recorded for <paramref name="scopeKey"/>. The demo keeps nothing on disk.</summary>
    public static AdvisoryFirstDetections Open(string dataDirectory, string scopeKey, bool isDemo)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scopeKey)).AsSpan(0, 8));
        var detections = new AdvisoryFirstDetections(isDemo ? null : Path.Combine(dataDirectory, $"advisory-first-seen-{hash}.json"));
        detections.Load();
        return detections;
    }

    public DateTimeOffset? Get(int deviceId, string cveId) =>
        _detected.TryGetValue(new AdvisoryKey(deviceId, cveId), out var at) ? at : null;

    /// <summary>
    /// Records matches not seen before. The first results a scope gives are
    /// dated from when their data was last retrieved, the earliest this phone
    /// can vouch for. Anything after that is dated <paramref name="now"/>,
    /// including a new device whose firmware was looked up days ago.
    /// </summary>
    public void Record(AdvisorySnapshot snapshot, DateTimeOffset now)
    {
        if (!snapshot.Enabled || (ReferenceEquals(snapshot, _synced) && !_unsaved))
        {
            return;
        }

        _synced = snapshot;
        var changed = _unsaved;
        foreach (var device in snapshot.Devices)
        {
            foreach (var advisory in device.Advisories)
            {
                var key = new AdvisoryKey(device.DeviceId, advisory.CveId);
                if (_detected.ContainsKey(key))
                {
                    continue;
                }

                _detected[key] = _path is null ? now - DemoAge(advisory.CveId)
                    : _hasBaseline ? now
                    : device.SourceRetrievedAt ?? now;
                changed = true;
            }
        }

        if (!_hasBaseline && snapshot.Devices.Any(d => d.SourceRetrievedAt is not null))
        {
            _hasBaseline = true;
            changed = true;
        }

        if (changed)
        {
            Prune(snapshot);
            Save();
        }
    }

    /// <summary>Checks turned off or signed out: nothing of this account's stays on the phone.</summary>
    public void Clear()
    {
        _detected.Clear();
        _hasBaseline = false;
        _synced = null;
        _unsaved = false;
        if (_path is null)
        {
            return;
        }

        // The temporary copy too: an interrupted save can leave one behind.
        foreach (var path in new[] { _path, TempPath(_path) })
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Core's own cache is cleared separately; the next save replaces this one.
            }
        }
    }

    /// <summary>The example network's matches, spread out so the demo shows both new and older ones.</summary>
    private static TimeSpan DemoAge(string cveId) => cveId switch
    {
        "CVE-2025-20188" => TimeSpan.FromHours(2),
        "CVE-2024-55591" => TimeSpan.FromDays(3),
        _ => TimeSpan.FromDays(24),
    };

    // A match still reported is never dropped, or it would come back as new.
    private void Prune(AdvisorySnapshot snapshot)
    {
        if (_detected.Count <= MaxAbsent)
        {
            return;
        }

        var reported = snapshot.Devices.SelectMany(d => d.Advisories.Select(a => new AdvisoryKey(d.DeviceId, a.CveId))).ToHashSet();
        foreach (var (key, _) in _detected.Where(entry => !reported.Contains(entry.Key)).OrderByDescending(entry => entry.Value).Skip(MaxAbsent).ToList())
        {
            _detected.Remove(key);
        }
    }

    private void Load()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            foreach (var entry in JsonSerializer.Deserialize(File.ReadAllBytes(_path), FirstDetectionJson.Default.ListFirstDetection) ?? [])
            {
                if (entry.DeviceId > 0 && !string.IsNullOrWhiteSpace(entry.CveId))
                {
                    _detected[new AdvisoryKey(entry.DeviceId, entry.CveId)] = entry.At;
                }
            }

            _hasBaseline = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable is as good as none: dated afresh from the cached results.
            _detected.Clear();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        _unsaved = true;
        var temp = TempPath(_path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var entries = _detected.Select(entry => new FirstDetection(entry.Key.DeviceId, entry.Key.CveId, entry.Value)).ToList();
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entries, FirstDetectionJson.Default.ListFirstDetection));
            File.Move(temp, _path, overwrite: true);
            _unsaved = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept in memory for this run, and tried again with the next results.
        }
    }

    private static string TempPath(string path) => path + ".tmp";
}

internal sealed record FirstDetection(int DeviceId, string CveId, DateTimeOffset At);

/// <summary>Generated at build time: reflection-based JSON fails on iOS devices (#798).</summary>
[JsonSerializable(typeof(List<FirstDetection>))]
internal sealed partial class FirstDetectionJson : JsonSerializerContext
{
}
