using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGnssNode.Protocol;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>One dashboard tile: a live telemetry channel value.</summary>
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
    /// <summary>LIST_CHANNELS FLAGS bit0 — true until the first reply arrives (assume active rather than flicker "inactive" at startup).</summary>
    [ObservableProperty] private bool _isActive = true;

    [ObservableProperty] private double _value;
    [ObservableProperty] private bool _isValid;
    [ObservableProperty] private bool _isClamped;
    [ObservableProperty] private DateTimeOffset? _lastUpdate;

    partial void OnValueChanged(double value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnIsValidChanged(bool value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnIsClampedChanged(bool value) => OnPropertyChanged(nameof(DisplayValue));
    partial void OnLastUpdateChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(DisplayValue));

    /// <summary>
    /// "nie nadawany" (never transmitted) is distinct from "—" (was valid, momentarily isn't): the first
    /// means this firmware build doesn't send the channel at all yet (e.g. IMU channels on the E1 image),
    /// the second means a transient gap (e.g. GNSS fix momentarily lost) — conflating them as a blank dash
    /// reads as "broken" when it's actually "not implemented yet". CLAMPED means the real value is at or
    /// beyond this reading (INA186 saturated) — "≥" says that plainly instead of implying an exact value.
    /// </summary>
    public string DisplayValue
    {
        get
        {
            if (!IsValid) return LastUpdate is null ? "nie nadawany" : "—";
            if (ValueNames is not null)
                return ValueNames.TryGetValue((int)Math.Round(Value), out var name) ? name : Value.ToString(CultureInfo.InvariantCulture);
            var text = (Value * DisplayScale).ToString("F" + DecimalPlaces, CultureInfo.InvariantCulture);
            return IsClamped ? $"≥ {text}" : text;
        }
    }
}

/// <summary>One editable row in the Params tab, wrapping a <see cref="ParamDescriptor"/> with live/pending values.</summary>
public partial class ParamEditRowVm(ParamDescriptor descriptor, Func<ParamDescriptor, double, Task> onWrite) : ObservableObject
{
    public ParamDescriptor Descriptor { get; } = descriptor;
    public string Name => Descriptor.Name;
    public string Description => Descriptor.Description;
    public string Unit => Descriptor.Unit;
    public double Min => Descriptor.Min;
    public double Max => Descriptor.Max;
    public bool IsReadOnly => Descriptor.IsReadOnly;
    public ParamControlKind Control => Descriptor.Control;
    public IReadOnlyList<ParamOption>? Options => Descriptor.Options;
    public int DecimalPlaces => Descriptor.DecimalPlaces;
    public bool IsCheckbox => Control == ParamControlKind.Checkbox;
    public bool IsCombo => Control == ParamControlKind.ComboBox;
    public bool IsNumeric => Control == ParamControlKind.Numeric;
    /// <summary>Byte-address-like params (NODE_ID) shown/edited as hex ("0x01") instead of decimal.</summary>
    public bool IsHex => IsNumeric && Descriptor.DisplayHex;
    /// <summary>Everything else: f32 calibration coefficients get decimals, integer types (periods, counts, weights...) show as plain whole numbers.</summary>
    public bool IsPlainNumeric => IsNumeric && !IsHex;
    private bool IsFloatType => Descriptor.Type == ParamValueType.F32;

    [ObservableProperty] private double _value = descriptor.Default;
    [ObservableProperty] private bool _hasPendingRead;
    [ObservableProperty] private DateTimeOffset? _lastSynced;
    /// <summary>LIST_PARAMS confirmation: true until the first reply arrives, then reflects whether this ID was actually in the device's reply — "sprawdzenie z LIST_PARAMS" per the originating ticket.</summary>
    [ObservableProperty] private bool _isListed = true;

    partial void OnValueChanged(double value)
    {
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(ComboValue));
        OnPropertyChanged(nameof(NumericText));
        OnPropertyChanged(nameof(HexText));
    }

    public bool BoolValue
    {
        get => Value != 0;
        set => Value = value ? 1 : 0;
    }

    public int ComboValue
    {
        get => (int)Value;
        set => Value = value;
    }

    public string NumericText
    {
        get => IsFloatType
            ? Value.ToString("F" + Math.Max(DecimalPlaces, 1), CultureInfo.InvariantCulture)
            : ((long)Math.Round(Value)).ToString(CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                Value = Math.Clamp(parsed, Min, Max);
        }
    }

    public string HexText
    {
        get => $"0x{(long)Math.Round(Value):X2}";
        set
        {
            var text = value.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            if (long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
                Value = Math.Clamp(parsed, Min, Max);
        }
    }

    public void ApplyDeviceValue(double v)
    {
        Value = v;
        LastSynced = DateTimeOffset.Now;
    }

    [RelayCommand]
    private async Task Write() => await onWrite(Descriptor, Value);
}

/// <summary>One read-only checkbox-style indicator on the Status tab (one SYS or ERR flag).</summary>
public partial class FlagIndicatorVm : ObservableObject
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool IsDanger { get; init; }
    [ObservableProperty] private bool _isSet;
}

/// <summary>
/// One row of the Sensors tab. Minimal compared to MPSWP's SensorRowVm — CanGnssNode doesn't declare
/// RANGE_LIMITS, so there is no WARN/ERR styling to show, just presence/fault status and the last
/// READ_SENSOR readings as plain text.
/// </summary>
public partial class SensorRowVm(string name, CanGnssNodeSensor sensor, Func<Task> onRead) : ObservableObject
{
    public string Name { get; } = name;
    public CanGnssNodeSensor Sensor { get; } = sensor;
    [ObservableProperty] private string _status = "?";
    [ObservableProperty] private string _lastReading = "—";
    [ObservableProperty] private bool _isReading;
    [ObservableProperty] private DateTimeOffset? _lastUpdate;

    public bool IsPresent => Status == "obecny";

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(IsPresent));

    public void ApplyReadings(IReadOnlyList<(CanGnssNodeQuantity Quantity, double Value, string Unit)> readings)
    {
        LastReading = readings.Count == 0 ? "—" : string.Join(", ", readings.Select(r => $"{r.Value:F3} {r.Unit}"));
        LastUpdate = DateTimeOffset.Now;
    }

    [RelayCommand]
    private async Task Read()
    {
        IsReading = true;
        try { await onRead(); }
        finally { IsReading = false; }
    }
}

/// <summary>One row of the Events log.</summary>
public sealed record EventLogRowVm(DateTimeOffset Timestamp, string Source, string Code, string DataHex, string Description);
