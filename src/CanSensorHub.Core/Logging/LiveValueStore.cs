using System.Collections.Concurrent;

namespace CanSensorHub.Core.Logging;

/// <summary>Ostatnia znana wartość jednej wielkości wraz z jednostką i chwilą odbioru.</summary>
public sealed record LiveValue(string Key, double Value, string Unit, DateTimeOffset Timestamp);

/// <summary>
/// Keeps the most recent value of every named measurement a device client has decoded (telemetry
/// channels, per-sensor quantities, status fields, ...), each stamped with the time it arrived. Backs
/// both live dashboard tiles and <see cref="WideCsvLogger"/> exports.
/// </summary>
public sealed class LiveValueStore
{
    private readonly ConcurrentDictionary<string, LiveValue> _latest = new();

    public void Set(string key, double value, string unit = "") => _latest[key] = new LiveValue(key, value, unit, DateTimeOffset.Now);

    public bool TryGet(string key, out double value)
    {
        if (_latest.TryGetValue(key, out var entry))
        {
            value = entry.Value;
            return true;
        }
        value = 0;
        return false;
    }

    public (double Value, DateTimeOffset Timestamp)? TryGetWithTimestamp(string key) =>
        _latest.TryGetValue(key, out var entry) ? (entry.Value, entry.Timestamp) : null;

    /// <summary>Snapshot of every key whose last update is no older than <paramref name="maxAge"/>.</summary>
    public IReadOnlyDictionary<string, double> Snapshot(TimeSpan maxAge)
    {
        var now = DateTimeOffset.Now;
        var result = new Dictionary<string, double>();
        foreach (var entry in _latest.Values)
            if (now - entry.Timestamp <= maxAge)
                result[entry.Key] = entry.Value;
        return result;
    }

    /// <summary>Wszystkie wartości, także dawno nieodświeżane — wiek ocenia odbiorca po <see cref="LiveValue.Timestamp"/>.</summary>
    public IReadOnlyList<LiveValue> Entries => _latest.Values.OrderBy(v => v.Key, StringComparer.Ordinal).ToList();

    public IReadOnlyCollection<string> Keys => _latest.Keys.ToArray();
}
