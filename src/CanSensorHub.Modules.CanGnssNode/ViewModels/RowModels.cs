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
    public bool IsPlainNumeric => IsNumeric && !IsHex && !IsConstellationMask;
    private bool IsFloatType => Descriptor.Type == ParamValueType.F32;
    /// <summary>u32-seconds-since-epoch params (CAL_DATE) also show a formatted local date/time next to the raw numeric edit box — editing stays on the raw seconds (that's what WRITE_PARAM actually carries).</summary>
    public bool IsUnixDate => Descriptor.DisplayAsUnixDate;
    /// <summary>GNSS_CONSTELLATIONS (device.yaml): editing as a raw bitmask hex/decimal number invites invalid combinations — five checkboxes with host-side BDS exclusivity are clearer (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md §6).</summary>
    public bool IsConstellationMask => Descriptor.Name == "GNSS_CONSTELLATIONS";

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
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(ConstGps));
        OnPropertyChanged(nameof(ConstGlonass));
        OnPropertyChanged(nameof(ConstGalileo));
        OnPropertyChanged(nameof(ConstBds));
        OnPropertyChanged(nameof(ConstQzss));
    }

    // GNSS_CONSTELLATIONS bits (device.yaml): bit0 GPS, bit1 GLONASS, bit2 Galileo, bit3 BDS, bit4 QZSS.
    private const int ConstBitGps = 0x01, ConstBitGlonass = 0x02, ConstBitGalileo = 0x04, ConstBitBds = 0x08, ConstBitQzss = 0x10;

    public bool ConstGps { get => HasConstBit(ConstBitGps); set => SetConstBit(ConstBitGps, value); }
    public bool ConstGlonass { get => HasConstBit(ConstBitGlonass); set => SetConstBit(ConstBitGlonass, value, value ? ConstBitBds : 0); }
    public bool ConstGalileo { get => HasConstBit(ConstBitGalileo); set => SetConstBit(ConstBitGalileo, value, value ? ConstBitBds : 0); }
    /// <summary>BDS wyklucza GLONASS i Galileo (device.yaml) — zaznaczenie BDS czyści oba pozostałe od razu, zamiast czekać na ERR_OUT_OF_RANGE z węzła.</summary>
    public bool ConstBds { get => HasConstBit(ConstBitBds); set => SetConstBit(ConstBitBds, value, value ? ConstBitGlonass | ConstBitGalileo : 0); }
    public bool ConstQzss { get => HasConstBit(ConstBitQzss); set => SetConstBit(ConstBitQzss, value); }

    private bool HasConstBit(int bit) => (((int)Math.Round(Value)) & bit) != 0;

    private void SetConstBit(int bit, bool set, int clearMask = 0)
    {
        var mask = (int)Math.Round(Value);
        Value = set ? (mask | bit) & ~clearMask : mask & ~bit;
    }

    /// <summary>Only meaningful when <see cref="IsUnixDate"/> — Value is treated as whole UNIX seconds.</summary>
    public string DateText => Value <= 0
        ? "brak (nie kalibrowano)"
        : DateTimeOffset.FromUnixTimeSeconds((long)Math.Round(Value)).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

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

    // reading_status_codes (common.yaml): OK=0, WARN_LOW=1, WARN_HIGH=2, ERR_LOW=3, ERR_HIGH=4. CanGnssNode
    // nie deklaruje RANGE_LIMITS, więc w praktyce zawsze OK — ale wartość jest czytana bez zgadywania.
    private static string DescribeReadingStatus(byte status) => status switch
    {
        1 => " (WARN_LOW)",
        2 => " (WARN_HIGH)",
        3 => " (ERR_LOW)",
        4 => " (ERR_HIGH)",
        _ => "",
    };

    public void ApplyReadings(IReadOnlyList<(CanGnssNodeQuantity Quantity, double Value, string Unit, byte Status)> readings)
    {
        LastReading = readings.Count == 0 ? "—" : string.Join(", ", readings.Select(r => $"{r.Value:F3} {r.Unit}{DescribeReadingStatus(r.Status)}"));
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

/// <summary>
/// One calibrated channel on the Kalibracja tab (CAL_POINT, device.yaml's <c>calibration_channels</c>).
/// <paramref name="scale"/> converts a CAL_POINT raw i32 (REF/X/SPREAD) to the quantity's physical unit —
/// same scale as telemetry/READ_SENSOR for that quantity, since CAL_POINT's REF/X ride in "jednostkach
/// wielkości" per CanBusCommon's <c>cal_point_request_layout</c>. <paramref name="c0Row"/>/<paramref
/// name="c1Row"/> are the existing Parametry-tab rows for this channel's coefficients — reused rather than
/// duplicated, so a WRITE_PARAM from either tab (manual edit or CAL_POINT's own write) shows up in both.
/// </summary>
public partial class CalPointChannelVm(string label, string unit, double scale, ParamEditRowVm c0Row, ParamEditRowVm c1Row,
    Func<CalPointKind, int, Task> onMeasure) : ObservableObject
{
    public string Label { get; } = label;
    public string Unit { get; } = unit;
    public double Scale { get; } = scale;
    public ParamEditRowVm C0Row { get; } = c0Row;
    public ParamEditRowVm C1Row { get; } = c1Row;
    /// <summary>Rozrzut okna powyżej tego progu (w jednostce wyświetlanej) pokazuje ostrzeżenie "punkt niestabilny" obok wyniku. Null = brak znanego progu dla tego toru — SPREAD jest wtedy pokazywany bez oceny.</summary>
    public double? SpreadWarningThreshold { get; init; }
    /// <summary>Kryterium weryfikacji: błąd mieści się, jeśli |błąd względny| ≤ VerifyRelPercent ALBO |błąd bezwzględny| ≤ VerifyAbsUnit. Null = brak znanego kryterium.</summary>
    public double? VerifyRelPercent { get; init; }
    public double? VerifyAbsUnit { get; init; }

    public CalPointKind LastRequestedPoint { get; private set; }

    [ObservableProperty] private double _liveValue;
    [ObservableProperty] private bool _liveValueValid;
    [ObservableProperty] private string _referenceAText = "";
    [ObservableProperty] private string _referenceBText = "";
    [ObservableProperty] private string _resultAText = "—";
    [ObservableProperty] private string _resultBText = "—";
    [ObservableProperty] private string _verifyReferenceText = "";
    [ObservableProperty] private bool _isBusy;

    partial void OnLiveValueChanged(double value) { OnPropertyChanged(nameof(LiveValueText)); OnPropertyChanged(nameof(VerifyText)); }
    partial void OnLiveValueValidChanged(bool value) { OnPropertyChanged(nameof(LiveValueText)); OnPropertyChanged(nameof(VerifyText)); }
    partial void OnVerifyReferenceTextChanged(string value) => OnPropertyChanged(nameof(VerifyText));

    public string LiveValueText => LiveValueValid ? $"{LiveValue:F4} {Unit}" : "— (nie nadawany)";

    public string VerifyText
    {
        get
        {
            if (!LiveValueValid || !double.TryParse(VerifyReferenceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var reference))
                return "";
            var error = LiveValue - reference;
            var relPct = reference != 0 ? Math.Abs(error / reference) * 100 : 0;
            var withinCriteria = VerifyRelPercent is not { } rel || VerifyAbsUnit is not { } abs || Math.Abs(error) <= abs || relPct <= rel;
            return $"błąd {error:+0.0000;-0.0000} {Unit} ({relPct:F2} %) — {(withinCriteria ? "OK" : "POZA KRYTERIUM")}";
        }
    }

    [RelayCommand] private Task MeasureA() => Measure(CalPointKind.A, ReferenceAText);
    [RelayCommand] private Task MeasureB() => Measure(CalPointKind.B, ReferenceBText);

    private async Task Measure(CalPointKind point, string referenceText)
    {
        if (!double.TryParse(referenceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var reference))
        {
            if (point == CalPointKind.A) ResultAText = "wpisz wskazanie wzorca"; else ResultBText = "wpisz wskazanie wzorca";
            return;
        }
        LastRequestedPoint = point;
        IsBusy = true;
        if (point == CalPointKind.A) ResultAText = "pomiar w toku…"; else ResultBText = "pomiar w toku…";
        try { await onMeasure(point, (int)Math.Round(reference / Scale)); }
        finally { IsBusy = false; }
    }

    public void ApplyResult(CalPointKind point, StatusCode status, CalPointResult result)
    {
        var text = status switch
        {
            StatusCode.Ok => $"X = {result.X * Scale:F4} {Unit}" +
                (result.Spread is { } s ? $", rozrzut {s * Scale:F4} {Unit}" +
                    (SpreadWarningThreshold is { } thr && s * Scale > thr ? " — punkt niestabilny, powtórz" : "") : ""),
            StatusCode.ErrReadonly => "ERR_READONLY — odblokuj CAL_LOCK",
            StatusCode.ErrNotReady => "ERR_NOT_READY — okno pomiarowe niepełne albo punkt B bez A",
            StatusCode.ErrOutOfRange => "ERR_OUT_OF_RANGE — punkty zbyt blisko siebie albo współczynnik poza zakresem; nic nie zapisano",
            StatusCode.ErrBadParam => "ERR_BAD_PARAM",
            _ => status.ToString(),
        };
        if (point == CalPointKind.A) ResultAText = text; else ResultBText = text;
    }
}

/// <summary>One row of the Events log.</summary>
public sealed record EventLogRowVm(DateTimeOffset Timestamp, string Source, string Code, string DataHex, string Description);
