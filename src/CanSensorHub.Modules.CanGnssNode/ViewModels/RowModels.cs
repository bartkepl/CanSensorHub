using CommunityToolkit.Mvvm.ComponentModel;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>One dashboard tile: a live telemetry channel value. No RANGE_WARN/RANGE_ERR_DROPPED handling (yet) — the E1 image doesn't declare RANGE_LIMITS.</summary>
public partial class ChannelTileVm : ObservableObject
{
    public required string Name { get; init; }
    public required string Unit { get; init; }
    [ObservableProperty] private double _value;
    [ObservableProperty] private bool _isValid;
    [ObservableProperty] private DateTimeOffset? _lastUpdate;

    partial void OnValueChanged(double value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnIsValidChanged(bool value) => OnPropertyChanged(nameof(DisplayValue));

    public string DisplayValue => IsValid ? Value.ToString(Unit is "deg" or "-" ? "F4" : "F2") : "—";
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
