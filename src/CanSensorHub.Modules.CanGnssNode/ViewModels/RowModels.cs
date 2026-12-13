using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>
/// One dashboard tile: a live telemetry channel value. No RANGE_WARN/RANGE_ERR_DROPPED handling (yet) —
/// the E1 image doesn't declare RANGE_LIMITS.
/// </summary>
public partial class ChannelTileVm : ObservableObject
{
    public required string Name { get; init; }
    public required string Unit { get; init; }
    /// <summary>Decimal places derived from the channel's own resolution (ChannelInfo.DecimalPlaces) — not a fixed per-unit guess.</summary>
    public int DecimalPlaces { get; init; } = 2;
    /// <summary>Multiplies the physical value for display only (e.g. A -> mA); Value itself stays in protocol-true units.</summary>
    public double DisplayScale { get; init; } = 1.0;
    /// <summary>When set, an integer-valued channel (FIX_TYPE, MOTION_STATE) renders as a name instead of a bare number.</summary>
    public IReadOnlyDictionary<int, string>? ValueNames { get; init; }

    [ObservableProperty] private double _value;
    [ObservableProperty] private bool _isValid;
    [ObservableProperty] private DateTimeOffset? _lastUpdate;

    partial void OnValueChanged(double value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnIsValidChanged(bool value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnLastUpdateChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(DisplayValue));

    /// <summary>
    /// "nie nadawany" (never transmitted) is distinct from "—" (was valid, momentarily isn't): the first
    /// means this firmware build doesn't send the channel at all yet (e.g. IMU channels on the E1 image),
    /// the second means a transient gap (e.g. GNSS fix momentarily lost) — conflating them as a blank dash
    /// reads as "broken" when it's actually "not implemented yet".
    /// </summary>
    public string DisplayValue
    {
        get
        {
            if (!IsValid) return LastUpdate is null ? "nie nadawany" : "—";
            if (ValueNames is not null)
                return ValueNames.TryGetValue((int)Math.Round(Value), out var name) ? name : Value.ToString(CultureInfo.InvariantCulture);
            return (Value * DisplayScale).ToString("F" + DecimalPlaces, CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>One read-only checkbox-style indicator on the Status tab (one SYS or ERR flag).</summary>
public partial class FlagIndicatorVm : ObservableObject
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool IsDanger { get; init; }
    [ObservableProperty] private bool _isSet;
}

/// <summary>One row of the Events log.</summary>
public sealed record EventLogRowVm(DateTimeOffset Timestamp, string Source, string Code, string DataHex, string Description);
