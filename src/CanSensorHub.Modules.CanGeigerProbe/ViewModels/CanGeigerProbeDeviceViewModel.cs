using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGeigerProbe.Protocol;
using CanSensorHub.Modules.CanGeigerProbe.Views;

namespace CanSensorHub.Modules.CanGeigerProbe.ViewModels;

/// <summary>
/// Root view model for one CanGeigerProbe device instance — "część A" ze zgłoszenia
/// 2026-12-13-CanGeigerProbe-modul-etap2.md (telemetria, zdarzenia uniwersalne, komendy warstwy
/// uniwersalnej obsługiwane przez obraz E1, komendy własne toru zliczania i generatora HV). Struktura
/// mirror'uje CanGnssNodeDeviceViewModel 1:1 (ten sam wzorzec, inny moduł — zgodnie z decyzją "rób tym
/// samym trybem co CanGnssNode"). Brak zakładek Parametry/Czujniki — E1 nie zgłasza capabilities
/// SENSORS/PARAMS_NV, więc READ_SENSOR/LIST_SENSORS/READ_PARAM nie mają dziś sensu — patrz
/// CanGeigerProbeProtocol.cs. Część B je doda, gdy węzeł zacznie zgłaszać odpowiednie bity CAPABILITIES.
/// </summary>
public partial class CanGeigerProbeDeviceViewModel : ObservableObject, IDeviceModuleInstance
{
    private readonly Func<string?, Task<bool>>? _followAddress;

    public CanGeigerProbeDeviceClient Client { get; }
    public CanSensorHub.Core.Logging.LiveValueStore Values => Client.Values;

    public Task RequestValuesAsync(CancellationToken ct = default) => Client.RequestValuesAsync(ct);
    public byte NodeId => Client.NodeId;
    public string InstanceName { get; }
    public CanGeigerProbeDeviceView RootView { get; }
    public object View => RootView;

    [ObservableProperty] private string _headerText;
    [ObservableProperty] private bool _isOnline;

    public event EventHandler? HeaderChanged;

    public CanGeigerProbeDeviceViewModel(DeviceModuleContext context)
    {
        _followAddress = context.FollowAddressAsync;
        InstanceName = context.InstanceName;
        _headerText = $"{InstanceName} (NODE=0x{context.NodeId:X2})";

        Client = new CanGeigerProbeDeviceClient(context.Bus, context.NodeId);
        Client.TelemetryReceived += OnTelemetry;
        Client.ResponseReceived += OnResponse;
        Client.EventReceived += OnEvent;
        Client.InfoReceived += OnInfo;
        Client.DeviceStatusReceived += OnDeviceStatus;
        Client.CountersReceived += OnCounters;
        Client.TimeReceived += OnTime;
        Client.RawCountsReceived += OnRawCounts;
        Client.HvStatusReceived += OnHvStatus;
        Client.StatusExtReceived += OnStatusExt;
        Client.ParamsListReceived += OnParamsList;
        Client.ChannelsListReceived += OnChannelsList;
        Client.SelfTestReceived += OnSelfTest;
        Client.SensorsListReceived += OnSensorsList;
        Client.SensorReadingsReceived += OnSensorReadings;
        Client.CalPointReceived += OnCalPointResult;
        Client.Error += (_, msg) => AppendEventRow("ERROR", "-", msg);

        InitDashboard();
        InitStatusFlags();
        InitParams();
        InitSensors();
        InitCalibration();

        RootView = new CanGeigerProbeDeviceView { DataContext = this };

        _ = Client.GetInfoAsync();
        _ = Client.GetStatusAsync();
    }

    partial void OnHeaderTextChanged(string value) => HeaderChanged?.Invoke(this, EventArgs.Empty);
    partial void OnIsOnlineChanged(bool value) => HeaderChanged?.Invoke(this, EventArgs.Empty);

    #region Device info (GET_INFO)

    [ObservableProperty] private string _protocolVersionText = "—";
    [ObservableProperty] private string _fwVersionText = "—";
    [ObservableProperty] private string _hwVersionText = "—";
    [ObservableProperty] private string _buildRevisionText = "—";
    [ObservableProperty] private string _buildFlagsText = "—";
    [ObservableProperty] private string _uidText = "—";
    [ObservableProperty] private bool _hasExtendedInfo;
    [ObservableProperty] private string _profileText = "—";
    [ObservableProperty] private string _deviceTypeText = "—";
    [ObservableProperty] private string _capabilitiesText = "—";
    [ObservableProperty] private bool _hasCommonProfileInfo;
    [ObservableProperty] private string _firmwareCompatWarning = "";

    // Bramkowanie widoku/odpytywania żywą wartością CAPABILITIES z ostatniego GET_INFO — nie stałą
    // CanGeigerProbeCapabilities.Mask (to "cel" z device.yaml). Obraz build 5 zgłasza TELEMETRY/RTC/
    // BOOTLOADER/COUNTERS/PARAMS_NV/LIST_PARAMS/LIST_CHANNELS/CAL_LOCK/STATUS_EXT/SELF_TEST (0x00002_7DD).
    [ObservableProperty] private bool _canUseRtc;
    [ObservableProperty] private bool _canUseCounters;
    [ObservableProperty] private bool _canUseParams;
    [ObservableProperty] private bool _canUseListParams;
    [ObservableProperty] private bool _canUseListChannels;
    [ObservableProperty] private bool _canUseStatusExt;
    [ObservableProperty] private bool _canUseSelfTest;
    [ObservableProperty] private bool _canUseSensors;
    [ObservableProperty] private bool _canUseCalPoint;

    public bool HasFirmwareCompatWarning => !string.IsNullOrEmpty(FirmwareCompatWarning);
    public bool ShowExtendedInfoNote => !HasExtendedInfo;
    public bool ShowCommonProfileNote => HasExtendedInfo && !HasCommonProfileInfo;

    partial void OnFirmwareCompatWarningChanged(string value) => OnPropertyChanged(nameof(HasFirmwareCompatWarning));
    partial void OnHasExtendedInfoChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowExtendedInfoNote));
        OnPropertyChanged(nameof(ShowCommonProfileNote));
    }
    partial void OnHasCommonProfileInfoChanged(bool value) => OnPropertyChanged(nameof(ShowCommonProfileNote));

    [RelayCommand] private Task RefreshInfo() => Client.GetInfoAsync();

    private static string BuildCompatWarning(CanGeigerProbeDeviceInfo info,
        bool protoMismatch, bool fwMajorMismatch, bool deviceTypeMismatch)
    {
        if (deviceTypeMismatch)
            return $"Węzeł zgłasza typ urządzenia 0x{info.DeviceType:X4}, a ten moduł obsługuje " +
                   $"0x{CanGeigerProbeInfo.DeviceType:X4}. Pod tym adresem pracuje urządzenie innego rodzaju — " +
                   "prezentowane wartości nie odnoszą się do sondy radiometrycznej.";

        if (protoMismatch)
            return $"Węzeł zgłasza wersję układu identyfikatora {info.ProtocolVersion}, a moduł " +
                   $"zbudowano dla {CanGeigerProbeInfo.ProtocolVersion}. Znaczenie pól ramki mogło ulec zmianie.";

        if (fwMajorMismatch)
        {
            var direction = info.FwMajor < CanGeigerProbeInfo.FwVersionMajor
                ? "Węzeł pracuje na starszej generacji firmware niż ta, dla której zbudowano moduł. " +
                  "Zgodność przywraca wgranie bieżącego obrazu przez narzędzie bootloadera."
                : "Węzeł pracuje na nowszej generacji firmware niż ta, dla której zbudowano moduł. " +
                  "Kształt niektórych komend mógł ulec zmianie.";
            return $"Węzeł zgłasza firmware {info.FwMajor}.{info.FwMinor}, a moduł zbudowano dla " +
                   $"{CanGeigerProbeInfo.FwVersionMajor}.{CanGeigerProbeInfo.FwVersionMinor}. {direction}";
        }

        return "";
    }

    private void OnInfo(object? sender, CanGeigerProbeDeviceInfo info)
    {
        IsOnline = true;

        var protoMismatch = info.ProtocolVersion != CanGeigerProbeInfo.ProtocolVersion;
        var fwMajorMismatch = info.FwMajor != CanGeigerProbeInfo.FwVersionMajor;
        var deviceTypeMismatch = info.DeviceTypeMismatch;
        var critical = protoMismatch || fwMajorMismatch || deviceTypeMismatch;
        var buildMismatch = info.HasExtendedInfo && info.BuildRevision != CanGeigerProbeInfo.BuildRevision;

        HeaderText = critical
            ? $"{InstanceName} — fw {info.FwMajor}.{info.FwMinor} (NODE=0x{info.Node:X2}) ⚠ NIEZGODNOŚĆ WERSJI"
            : $"{InstanceName} — fw {info.FwMajor}.{info.FwMinor} (NODE=0x{info.Node:X2})";

        ProtocolVersionText = info.ProtocolVersion.ToString();
        FwVersionText = $"{info.FwMajor}.{info.FwMinor}";
        HasExtendedInfo = info.HasExtendedInfo;
        if (info.HasExtendedInfo)
        {
            HwVersionText = $"{info.HwMajor}.{info.HwMinor}";
            BuildRevisionText = info.BuildRevision?.ToString() ?? "—";
            BuildFlagsText = DescribeBuildFlags(info.BuildFlags ?? CanGeigerProbeInfoBuildFlags.None);
            UidText = info.UidHex ?? "—";
        }

        HasCommonProfileInfo = info.Profile >= DeviceProfile.Common;
        if (HasCommonProfileInfo)
        {
            ProfileText = info.ProfileVersion?.ToString() ?? "—";
            DeviceTypeText = info.DeviceType is { } deviceType
                ? $"0x{deviceType:X4}" + (deviceType == CanGeigerProbeInfo.DeviceType ? " (CanGeigerProbe)" : " — nieobsługiwany przez ten moduł")
                : "—";
            CapabilitiesText = info.Capabilities is { } caps
                ? $"0x{caps:X8}   {DeviceCapabilityNames.Describe(caps)}"
                : "—";

            CanUseRtc = info.Supports(DeviceCapability.Rtc);
            CanUseCounters = info.Supports(DeviceCapability.Counters);

            var paramsWereUnavailable = !CanUseParams;
            CanUseParams = info.Supports(DeviceCapability.ParamsNv);
            var listParamsWereUnavailable = !CanUseListParams;
            CanUseListParams = info.Supports(DeviceCapability.ListParams);
            var listChannelsWereUnavailable = !CanUseListChannels;
            CanUseListChannels = info.Supports(DeviceCapability.ListChannels);
            var statusExtWasUnavailable = !CanUseStatusExt;
            CanUseStatusExt = info.Supports(DeviceCapability.StatusExt);
            CanUseSelfTest = info.Supports(DeviceCapability.SelfTest);
            var sensorsWereUnavailable = !CanUseSensors;
            CanUseSensors = info.Supports(DeviceCapability.Sensors);
            CanUseCalPoint = info.Supports(DeviceCapability.CalPoint);

            // Odpytanie od razu, gdy zdolność dopiero co się pojawiła (pierwszy GET_INFO po wgraniu nowego
            // obrazu) — operator nie musi wiedzieć, że ma kliknąć "Odśwież", żeby zobaczyć nowy widok.
            if (listParamsWereUnavailable && CanUseListParams) _ = Client.ListParamsAsync();
            if (listChannelsWereUnavailable && CanUseListChannels) _ = Client.ListChannelsAsync();
            if (statusExtWasUnavailable && CanUseStatusExt) _ = Client.GetStatusExtAsync();
            if (sensorsWereUnavailable && CanUseSensors) _ = Client.ListSensorsAsync();
            if (paramsWereUnavailable && CanUseParams) _ = ReadAllParamsAsync();
        }

        FirmwareCompatWarning = BuildCompatWarning(info, protoMismatch, fwMajorMismatch, deviceTypeMismatch);

        if (critical)
            AppendEventRow("SYSTEM", "-",
                $"⚠ NIEZGODNOŚĆ WERSJI: urządzenie zgłasza proto v{info.ProtocolVersion} fw {info.FwMajor}.{info.FwMinor}" +
                (info.HasExtendedInfo ? $" build #{info.BuildRevision}" : "") +
                $", ta aplikacja zbudowana dla proto v{CanGeigerProbeInfo.ProtocolVersion} fw {CanGeigerProbeInfo.FwVersionMajor}.{CanGeigerProbeInfo.FwVersionMinor} build #{CanGeigerProbeInfo.BuildRevision} — komendy/protokół mogą się różnić.");
        else if (buildMismatch)
            AppendEventRow("SYSTEM", "-",
                $"ℹ inny build firmware (#{info.BuildRevision} vs #{CanGeigerProbeInfo.BuildRevision} tej aplikacji) — ta sama wersja fw, drobna różnica buildu.");
    }

    private static string DescribeBuildFlags(CanGeigerProbeInfoBuildFlags flags) =>
        flags == CanGeigerProbeInfoBuildFlags.None ? "Release" : flags.ToString();

    #endregion

    #region Dashboard

    public ObservableCollection<ChannelTileVm> DashboardTiles { get; } = [];

    private void InitDashboard()
    {
        foreach (var channel in Enum.GetValues<CanGeigerProbeChannel>())
        {
            var info = CanGeigerProbeTables.Channels[channel];
            DashboardTiles.Add(new ChannelTileVm
            {
                Name = info.Label, Unit = info.EffectiveUnit,
                DecimalPlaces = info.DecimalPlaces, DisplayScale = info.DisplayScale,
            });
        }
    }

    private void OnTelemetry(object? sender, TelemetryRaw t)
    {
        if (!Enum.IsDefined(typeof(CanGeigerProbeChannel), t.Channel)) return;
        var channel = (CanGeigerProbeChannel)t.Channel;
        var info = CanGeigerProbeTables.Channels[channel];
        var idx = Array.IndexOf(Enum.GetValues<CanGeigerProbeChannel>(), channel);
        if (idx < 0 || idx >= DashboardTiles.Count) return;
        var tile = DashboardTiles[idx];
        tile.IsValid = t.Valid;
        if (t.Valid)
        {
            tile.Value = t.Value * info.Scale;
            tile.LastUpdate = DateTimeOffset.Now;
        }

        if (Enum.IsDefined(typeof(CanGeigerProbeQuantity), t.Channel) && _calByQuantity.TryGetValue((CanGeigerProbeQuantity)t.Channel, out var calRow))
        {
            calRow.LiveValueValid = t.Valid;
            if (t.Valid) calRow.LiveValue = t.Value * info.Scale;
        }
        if (channel == CanGeigerProbeChannel.Vdda)
        {
            VddaLiveValid = t.Valid;
            if (t.Valid) VddaLiveValue = t.Value * info.Scale;
        }
    }

    /// <summary>LIST_CHANNELS — oznaczenie kanałów aktywnych zamiast stałej listy (zgłoszenie część B, punkt 2).</summary>
    private void OnChannelsList(object? sender, IReadOnlyDictionary<byte, bool> map)
    {
        var channels = Enum.GetValues<CanGeigerProbeChannel>();
        for (var i = 0; i < channels.Length && i < DashboardTiles.Count; i++)
            if (map.TryGetValue((byte)channels[i], out var active))
                DashboardTiles[i].IsActive = active;
    }

    #endregion

    #region Parametry (PARAMS_NV, LIST_PARAMS, CAL_LOCK)

    public ObservableCollection<ParamEditRowVm> Params { get; } = [];
    private readonly Dictionary<byte, ParamEditRowVm> _paramById = [];

    private void InitParams()
    {
        foreach (var p in CanGeigerProbeParams.All)
        {
            var row = new ParamEditRowVm(p, WriteParamAsync);
            _paramById[p.Id] = row;
            Params.Add(row);
        }
    }

    private async Task WriteParamAsync(ParamDescriptor descriptor, double value) => await Client.WriteParamAsync(descriptor, value);

    [RelayCommand]
    private async Task ReadAllParams() => await ReadAllParamsAsync();

    private async Task ReadAllParamsAsync()
    {
        foreach (var p in CanGeigerProbeParams.All)
        {
            await Client.ReadParamAsync(p.Id);
            await Task.Delay(10); // przerwa między ramkami — nie zalewamy magistrali
        }
    }

    [RelayCommand] private Task SaveConfig() => Client.SaveConfigAsync();

    [RelayCommand]
    private async Task LoadDefaults()
    {
        if (MessageBox.Show("Przywrócić domyślne wartości wszystkich parametrów na urządzeniu?", "Wartości domyślne",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Client.LoadDefaultsAsync();
        // NODE_ID też wraca do wartości domyślnej — część węzłów stosuje go od razu.
        if (_followAddress is not null && await _followAddress(UidText == "—" ? null : UidText)) return;
        await ReadAllParamsAsync();
    }

    private void OnResponse(object? sender, ResponseMessage r)
    {
        if (r.Opcode == (byte)CanGeigerProbeReqOp.ReadParam && r.Status == StatusCode.Ok && r.Data.Length > 0 && _paramById.TryGetValue(r.Arg, out var row))
            row.ApplyDeviceValue(ParamCodec.Decode(row.Descriptor.Type, r.Data));
    }

    /// <summary>LIST_PARAMS — "sprawdzenie z LIST_PARAMS" (zgłoszenie część B, punkt 1): wiersze, których węzeł nie zgłasza, są przyciemnione zamiast ukryte, żeby było widać, że istnieją w device.yaml, ale ten obraz ich jeszcze nie udostępnia.</summary>
    private void OnParamsList(object? sender, IReadOnlyDictionary<byte, (byte Type, byte Flags)> map)
    {
        foreach (var (id, row) in _paramById)
            row.IsListed = map.ContainsKey(id);
    }

    #endregion

    #region Radiometria (READ_RAW_COUNTS, GET_HV_STATUS)

    [ObservableProperty] private string _rawCountsText = "brak danych (wyślij READ_RAW_COUNTS)";
    [ObservableProperty] private string _hvStatusText = "brak danych (wyślij GET_HV_STATUS)";

    private CanGeigerProbeRawCounts? _lastRawCounts;

    [RelayCommand] private Task ReadRawCounts() => Client.ReadRawCountsAsync();
    [RelayCommand] private Task GetHvStatus() => Client.GetHvStatusAsync();

    /// <summary>
    /// Częstość zliczeń liczona po stronie hosta z różnicy dwóch odczytów (device.yaml: "Host liczy
    /// czestosc z roznicy dwoch odczytow, niezaleznie od usredniania w wezle") — przydatne przy
    /// uruchomieniu płytki do sprawdzenia generatora testowego (E1 krok 9: 10 Hz -> 10,0 1/s) zanim CPM
    /// ma w ogóle sens (VALID=0 do etapu E4). Odejmowanie bez sprawdzenia unchecked — COUNTS to 32-bitowy
    /// licznik zawijany, a arytmetyka uint w C# już liczy modulo 2^32, więc jedno zawinięcie między
    /// odczytami rozwiązuje się samo.
    /// </summary>
    private void OnRawCounts(object? sender, CanGeigerProbeRawCounts r)
    {
        var prev = _lastRawCounts;
        _lastRawCounts = r;
        if (prev is null || r.ElapsedMs <= prev.ElapsedMs)
        {
            RawCountsText = $"{r.Counts} zliczeń, {r.ElapsedMs / 1000.0:F1} s od startu";
            return;
        }
        var deltaCounts = unchecked(r.Counts - prev.Counts);
        var deltaS = (r.ElapsedMs - prev.ElapsedMs) / 1000.0;
        var hz = deltaCounts / deltaS;
        RawCountsText = $"{r.Counts} zliczeń, {r.ElapsedMs / 1000.0:F1} s od startu\nod poprzedniego odczytu: Δ{deltaCounts} w {deltaS:F2} s = {hz:F1} 1/s ({hz * 60:F0} CPM)";
    }

    private void OnHvStatus(object? sender, CanGeigerProbeHvStatus h)
    {
        var fault = h.LastFault switch
        {
            0 => "",
            1 => " · ostatnia usterka: OVERVOLTAGE",
            2 => " · ostatnia usterka: UNDERVOLTAGE",
            3 => " · ostatnia usterka: NO_RISE",
            4 => " · ostatnia usterka: PULSE_BUDGET",
            _ => $" · ostatnia usterka: 0x{h.LastFault:X2}",
        };
        HvStatusText = $"stan: {DescribeHvState(h.State)} · HV {h.HvMeasV:F1} V · {h.PulsesPerS} impulsów/s · wypełnienie {h.DutyPercent:F2} %{fault}";
    }

    private static string DescribeHvState(CanGeigerProbeHvState s) => s switch
    {
        CanGeigerProbeHvState.Off => "OFF",
        CanGeigerProbeHvState.SoftStart => "SOFT_START (łagodny rozruch)",
        CanGeigerProbeHvState.Regulating => "REGULATING",
        CanGeigerProbeHvState.Fault => "FAULT",
        _ => s.ToString(),
    };

    #endregion

    #region Czujniki (SENSORS, LIST_SENSORS, READ_SENSOR)

    public ObservableCollection<SensorRowVm> SensorRows { get; } = [];
    private readonly Dictionary<CanGeigerProbeSensor, SensorRowVm> _sensorByKind = [];

    private void InitSensors()
    {
        foreach (var sensor in Enum.GetValues<CanGeigerProbeSensor>())
        {
            var row = new SensorRowVm(CanGeigerProbeTables.SensorNames[sensor], sensor, () => Client.ReadSensorAsync(sensor));
            _sensorByKind[sensor] = row;
            SensorRows.Add(row);
        }
    }

    [RelayCommand] private Task RefreshSensors() => Client.ListSensorsAsync();

    // sensor_status_codes (common.yaml): PRESENT=0, ABSENT=1, FAULT=2, DISABLED=3.
    private static string DescribeSensorStatus(byte status) => status switch
    {
        0 => "obecny",
        1 => "nieobecny",
        2 => "awaria",
        3 => "wyłączony",
        _ => $"0x{status:X2}",
    };

    private void OnSensorsList(object? sender, IReadOnlyDictionary<byte, byte> map)
    {
        foreach (var (sensor, row) in _sensorByKind)
            if (map.TryGetValue((byte)sensor, out var status))
                row.Status = DescribeSensorStatus(status);
    }

    private void OnSensorReadings(object? sender, (CanGeigerProbeSensor Sensor, IReadOnlyList<CanGeigerProbeSensorReading> Readings) e)
    {
        if (_sensorByKind.TryGetValue(e.Sensor, out var row))
            row.ApplyReadings(e.Readings.Select(r => (r.Quantity, r.Value, r.Unit, r.Status)).ToList());
    }

    #endregion

    #region Kalibracja (CAL_POINT, CAL_DATE)

    public ObservableCollection<CalPointChannelVm> CalibrationChannels { get; } = [];
    private readonly Dictionary<CanGeigerProbeQuantity, CalPointChannelVm> _calByQuantity = [];
    private ParamEditRowVm? _calDateRow;

    [ObservableProperty] private double _vddaLiveValue;
    [ObservableProperty] private bool _vddaLiveValid;
    [ObservableProperty] private string _vddaVerifyReferenceText = "";

    partial void OnVddaLiveValueChanged(double value) => OnPropertyChanged(nameof(VddaVerifyText));
    partial void OnVddaLiveValidChanged(bool value) => OnPropertyChanged(nameof(VddaVerifyText));
    partial void OnVddaVerifyReferenceTextChanged(string value) => OnPropertyChanged(nameof(VddaVerifyText));

    /// <summary>Sprawdzenie krzyżowe VDDA wobec multimetru — bez CAL_POINT, bo VDDA nie jest torem z calibration_channels; kryterium ±1 % z ticketu (ADR 0004/0006 sąsiednich węzłów).</summary>
    public string VddaVerifyText
    {
        get
        {
            if (!VddaLiveValid || !double.TryParse(VddaVerifyReferenceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var reference) || reference == 0)
                return "";
            var relPct = Math.Abs((VddaLiveValue - reference) / reference) * 100;
            return $"błąd {relPct:F2} % — {(relPct <= 1.0 ? "OK" : "POZA KRYTERIUM ±1 %")}";
        }
    }

    private void InitCalibration()
    {
        _calDateRow = _paramById.GetValueOrDefault((byte)0x0D);
        foreach (var (quantity, (c0Id, c1Id)) in CanGeigerProbeTables.CalibrationChannels)
        {
            if (!_paramById.TryGetValue(c0Id, out var c0Row) || !_paramById.TryGetValue(c1Id, out var c1Row)) continue;
            var info = CanGeigerProbeTables.Quantities[quantity];
            var (relPct, absUnit) = quantity switch
            {
                CanGeigerProbeQuantity.SupplyVoltage => (0.5, 0.02),
                CanGeigerProbeQuantity.SupplyCurrent => (2.0, 0.00002),
                CanGeigerProbeQuantity.TubeHv => (1.0, 0.0),
                _ => (0.0, 0.0),
            };
            var spreadThreshold = quantity switch
            {
                CanGeigerProbeQuantity.SupplyVoltage => 0.02,
                CanGeigerProbeQuantity.SupplyCurrent => 0.0002,
                _ => (double?)null,
            };
            var row = new CalPointChannelVm(info.Label, info.Unit, info.Scale, c0Row, c1Row,
                (point, refRaw) => Client.CalPointAsync(quantity, point, refRaw))
            {
                SpreadWarningThreshold = spreadThreshold,
                VerifyRelPercent = relPct > 0 ? relPct : null,
                VerifyAbsUnit = absUnit > 0 ? absUnit : null,
            };
            _calByQuantity[quantity] = row;
            CalibrationChannels.Add(row);
        }
    }

    private void OnCalPointResult(object? sender, (CanGeigerProbeQuantity Quantity, StatusCode Status, CalPointResult Result) e)
    {
        if (!_calByQuantity.TryGetValue(e.Quantity, out var row)) return;
        row.ApplyResult(row.LastRequestedPoint, e.Status, e.Result);
        if (e.Status == StatusCode.Ok && row.LastRequestedPoint == CalPointKind.B)
        {
            _ = Client.ReadParamAsync(row.C0Row.Descriptor.Id);
            _ = Client.ReadParamAsync(row.C1Row.Descriptor.Id);
            if (_calDateRow is not null) _ = Client.ReadParamAsync(_calDateRow.Descriptor.Id);
        }
    }

    [RelayCommand]
    private async Task UnlockCalLock()
    {
        if (!_paramById.TryGetValue(0x09, out var calLock)) return;
        if (MessageBox.Show("Odblokować zapis parametrów kalibracyjnych (CAL_LOCK = 0)?", "CAL_LOCK",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        calLock.Value = 0;
        await WriteParamAsync(calLock.Descriptor, 0);
    }

    [RelayCommand]
    private async Task LockAndSaveCalibration()
    {
        if (!_paramById.TryGetValue(0x09, out var calLock)) return;
        // Kolejność z ticketu: najpierw SAVE_CONFIG utrwala współczynniki, które CAL_POINT wpisał do
        // żywej konfiguracji; dopiero potem blokada i drugi SAVE_CONFIG utrwala samą blokadę.
        await Client.SaveConfigAsync();
        calLock.Value = 1;
        await WriteParamAsync(calLock.Descriptor, 1);
        await Client.SaveConfigAsync();
    }

    [RelayCommand]
    private void CopyCalibrationProtocol(CalPointChannelVm? row)
    {
        if (row is null) return;
        var text =
            $"# Protokół kalibracji — {InstanceName} ({row.Label})\n" +
            $"Data: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}\n" +
            $"Węzeł: fw {FwVersionText}, build {BuildRevisionText}, UID {UidText}\n\n" +
            $"Punkt A — wzorzec: {row.ReferenceAText} {row.Unit} — wynik: {row.ResultAText}\n" +
            $"Punkt B — wzorzec: {row.ReferenceBText} {row.Unit} — wynik: {row.ResultBText}\n\n" +
            $"Współczynniki: {row.C0Row.Name} = {row.C0Row.NumericText} {row.C0Row.Unit}, " +
            $"{row.C1Row.Name} = {row.C1Row.NumericText} {row.C1Row.Unit}\n" +
            $"CAL_DATE: {(_calDateRow is not null ? _calDateRow.NumericText : "—")}\n\n" +
            $"Weryfikacja — wzorzec: {row.VerifyReferenceText} {row.Unit} — {row.VerifyText}\n";
        Clipboard.SetText(text);
    }

    #endregion

    #region Status

    public ObservableCollection<FlagIndicatorVm> SysFlagIndicators { get; } = [];
    public ObservableCollection<FlagIndicatorVm> ErrFlagIndicators { get; } = [];
    public ObservableCollection<FlagIndicatorVm> Err2FlagIndicators { get; } = [];
    [ObservableProperty] private bool _isCritical;
    [ObservableProperty] private int _healthySensorCount;
    [ObservableProperty] private string _countersText = "brak danych (wyślij GET_COUNTERS)";
    [ObservableProperty] private string _statusExtText = "brak danych (wyślij GET_STATUS_EXT)";
    [ObservableProperty] private string _selfTestText = "brak danych (wyślij SELF_TEST)";
    [ObservableProperty] private bool _isSelfTesting;

    private void InitStatusFlags()
    {
        foreach (var f in Enum.GetValues<DeviceSysFlags>())
        {
            if (f == DeviceSysFlags.None) continue;
            SysFlagIndicators.Add(new FlagIndicatorVm { Name = f.ToString(), Description = DescribeSysFlag(f) });
        }
        foreach (var f in Enum.GetValues<DeviceErrFlags>())
        {
            if (f == DeviceErrFlags.None) continue;
            ErrFlagIndicators.Add(new FlagIndicatorVm { Name = f.ToString(), Description = DescribeErrFlag(f), IsDanger = true });
        }
        foreach (var f in Enum.GetValues<DeviceErr2Flags>())
        {
            if (f == DeviceErr2Flags.None) continue;
            Err2FlagIndicators.Add(new FlagIndicatorVm { Name = f.ToString(), Description = DescribeErr2Flag(f), IsDanger = true });
        }
    }

    [RelayCommand] private Task RefreshStatus() => Client.GetStatusAsync();
    [RelayCommand] private Task RefreshCounters() => Client.GetCountersAsync();
    [RelayCommand] private Task RefreshStatusExt() => Client.GetStatusExtAsync();

    [RelayCommand]
    private async Task SelfTest()
    {
        IsSelfTesting = true;
        SelfTestText = "autotest w toku (~150 ms)...";
        try { await Client.SelfTestAsync(); }
        finally { IsSelfTesting = false; }
    }

    [RelayCommand]
    private async Task ClearCounters()
    {
        if (MessageBox.Show("Wyzerować liczniki diagnostyczne?", "CLEAR_COUNTERS", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Client.ClearCountersAsync();
        await Client.GetCountersAsync();
    }

    [RelayCommand]
    private async Task ResetDevice()
    {
        if (MessageBox.Show("Zresetować urządzenie?", "Reset", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await Client.ResetAsync();
    }

    private void OnDeviceStatus(object? sender, DeviceStatusReport st)
    {
        foreach (var ind in SysFlagIndicators)
            ind.IsSet = st.SysFlags.HasFlag(Enum.Parse<DeviceSysFlags>(ind.Name));
        foreach (var ind in ErrFlagIndicators)
            ind.IsSet = st.ErrFlags.HasFlag(Enum.Parse<DeviceErrFlags>(ind.Name));
        IsCritical = st.Critical;
        HealthySensorCount = st.NHealthy;
    }

    private void OnCounters(object? sender, DeviceCounters c) =>
        CountersText = $"RX {c.RxFrames} / TX {c.TxFrames} ramek · TX odrzucone {c.TxDropped}, RX odrzucone {c.RxDropped} · bus-off {c.Busoff} · błędy I2C {c.I2cErr}";

    private void OnStatusExt(object? sender, DeviceStatusExt ext)
    {
        foreach (var ind in Err2FlagIndicators)
            ind.IsSet = ext.Err2Flags.HasFlag(Enum.Parse<DeviceErr2Flags>(ind.Name));

        var timeSource = ext.HasNoTimeSource ? "brak" : ext.TimeSourceIsHost ? "host (0xFE)" : $"węzeł 0x{ext.TimeSource:X2}";
        var timeAge = ext.TimeAgeS == 0xFFFF ? "—" : $"{ext.TimeAgeS} s";
        StatusExtText = $"uptime {ext.UptimeS} s · start #{ext.BootCount} · ostatnia usterka: {DescribeCpuFault(ext.LastFaultCode)} · " +
                         $"POST: {DescribeBitmap(ext.PostMask, PostMaskBits, "OK")} · źródło czasu: {timeSource} (wiek {timeAge})";
    }

    private void OnSelfTest(object? sender, byte postMask) =>
        SelfTestText = postMask == 0 ? "OK — wszystko sprawne" : $"NIESPRAWNE: {DescribeBitmap(postMask, PostMaskBits, "OK")} (0x{postMask:X2})";

    private static string DescribeCpuFault(CpuFaultCode f) => f switch
    {
        CpuFaultCode.None => "brak",
        CpuFaultCode.Nmi => "NMI",
        CpuFaultCode.Hard => "HARD",
        CpuFaultCode.Mem => "MEM",
        CpuFaultCode.Bus => "BUS",
        CpuFaultCode.Usage => "USAGE",
        CpuFaultCode.FlashEcc => "FLASH_ECC",
        _ => f.ToString(),
    };

    private static string DescribeErr2Flag(DeviceErr2Flags f) => f switch
    {
        DeviceErr2Flags.AddrConflict => "Wykryto inny węzeł o tym samym adresie — telemetria wstrzymana",
        DeviceErr2Flags.CalLocked => "Parametry kalibracyjne zablokowane (CAL_LOCK=1)",
        DeviceErr2Flags.TimeUnsynced => "RTC nie był synchronizowany od startu",
        DeviceErr2Flags.ResetLoop => "Wykryto pętlę resetów",
        _ => "",
    };

    private static string DescribeSysFlag(DeviceSysFlags f) => f switch
    {
        DeviceSysFlags.LseActive => "Zegar LSE + autotrim MSI aktywny",
        DeviceSysFlags.RtcOk => "RTC (MCP79410) obecny i pracuje",
        DeviceSysFlags.CanOk => "Sterownik CAN zainicjowany i pracuje",
        DeviceSysFlags.I2cOk => "Magistrala I2C zainicjowana i pracuje",
        DeviceSysFlags.AdcOk => "Wewnętrzny ADC sprawny",
        DeviceSysFlags.FpuOk => "FPU włączone",
        DeviceSysFlags.ConfigOk => "Konfiguracja załadowana i ważna",
        DeviceSysFlags.SensorsOk => "Przynajmniej jedno źródło dostarcza dane",
        _ => "",
    };

    private static string DescribeErrFlag(DeviceErrFlags f) => f switch
    {
        DeviceErrFlags.Critical => "Błąd krytyczny aktywny",
        DeviceErrFlags.SensorFault => "Co najmniej jeden czujnik w awarii",
        DeviceErrFlags.NoSensors => "Żadne źródło nie dostarcza danych",
        DeviceErrFlags.WdtReset => "Ostatni reset pochodził od watchdoga",
        DeviceErrFlags.NvmError => "Błąd zapisu/odczytu pamięci nieulotnej",
        DeviceErrFlags.CanBusoff => "Wystąpił i został odzyskany bus-off CAN",
        DeviceErrFlags.I2cRecovered => "Wykonano odzysk zawieszonej magistrali I2C",
        DeviceErrFlags.VbatLow => "Napięcie VBAT poniżej progu",
        _ => "",
    };

    #endregion

    #region Time

    [ObservableProperty] private string _deviceTimeText = "—";
    /// <summary>Węzeł prowadzi RTC w UTC (z niego liczy m.in. CAL_DATE), więc ręcznie podawany czas też jest czasem UTC.</summary>
    [ObservableProperty] private DateTime _manualTime = DateTime.UtcNow;

    [RelayCommand] private Task ReadTime() => Client.GetTimeAsync();

    [RelayCommand]
    private Task SetTimeFromPc()
    {
        var now = DateTime.UtcNow;
        return Client.SetTimeAsync(now.Second, now.Minute, now.Hour, now.Day, now.Month, now.Year, (int)now.DayOfWeek + 1);
    }

    [RelayCommand]
    private Task SetTimeManual() => Client.SetTimeAsync(ManualTime.Second, ManualTime.Minute, ManualTime.Hour,
        ManualTime.Day, ManualTime.Month, ManualTime.Year, (int)ManualTime.DayOfWeek + 1);

    private void OnTime(object? sender, CanGeigerProbeRtcTime t) =>
        DeviceTimeText = $"{t.Year:D4}-{t.Month:D2}-{t.Day:D2} {t.Hour:D2}:{t.Minute:D2}:{t.Second:D2} UTC";

    #endregion

    #region Events

    public ObservableCollection<EventLogRowVm> EventLog { get; } = [];
    private const int MaxEventRows = 2000;

    private void OnEvent(object? sender, EventMessage e)
    {
        var code = Enum.IsDefined(typeof(CanGeigerProbeEventCode), e.Code) ? ((CanGeigerProbeEventCode)e.Code).ToString() : $"0x{e.Code:X2}";
        var source = e.Source == CanGeigerProbeEventSource.System ? "SYSTEM"
            : Enum.IsDefined(typeof(CanGeigerProbeSensor), e.Source) ? CanGeigerProbeTables.SensorNames[(CanGeigerProbeSensor)e.Source] : $"0x{e.Source:X2}";

        AppendEventRow(source, code, e.Data, string.Join(' ', e.Data.Select(b => b.ToString("X2"))));
    }

    private void AppendEventRow(string source, string code, byte[] data, string dataHex)
    {
        EventLog.Insert(0, new EventLogRowVm(DateTimeOffset.Now, source, code, dataHex, DescribeEvent(code, data)));
        while (EventLog.Count > MaxEventRows) EventLog.RemoveAt(EventLog.Count - 1);
    }

    private void AppendEventRow(string source, string code, string dataHex) => AppendEventRow(source, code, [], dataHex);

    // RESET_CAUSE (common.yaml's event_payloads.BOOT, bitmapa RCC_CSR) — wspólne dla każdego węzła.
    private static readonly (int Bit, string Name)[] ResetCauseBits =
    [
        (0, "LPWR"), (1, "WWDG"), (2, "IWDG"), (3, "SOFT"), (4, "BOR_POR"), (5, "PIN"), (6, "OBL"),
    ];

    // POST_MASK device_specific — device.yaml's universal_event_field_bits.BOOT.POST_MASK dla CanGeigerProbe (identyczne z CanGnssNode).
    private static readonly (int Bit, string Name)[] PostMaskBits =
    [
        (0, "RAM"), (1, "FLASH"), (2, "CPU"), (3, "CLOCK"),
    ];

    // common.yaml's event_payloads.HEARTBEAT.FLAGS — wspólne dla każdego węzła.
    private static readonly (int Bit, string Name)[] HeartbeatFlagBits =
    [
        (0, "LSE"), (1, "VDD_LOW"), (2, "STACK_LOW"), (3, "RESET_LOOP"), (4, "SELFTEST"), (5, "TIME_SYNCED"),
    ];

    private static string DescribeBitmap(byte value, (int Bit, string Name)[] bits, string noneLabel)
    {
        var names = bits.Where(b => (value & (1 << b.Bit)) != 0).Select(b => b.Name).ToList();
        return names.Count == 0 ? noneLabel : string.Join(" + ", names);
    }

    private static string DescribeEvent(string code, byte[] data) => code switch
    {
        // event_payloads.BOOT: [0]RESET_CAUSE [1]PROTO_VERSION [2]LAST_FAULT [3]FAULT_COUNT [4]BOOT_COUNT [5]POST_MASK
        nameof(CanGeigerProbeEventCode.Boot) when data.Length >= 6 =>
            $"Start węzła #{data[4]} — proto v{data[1]}, przyczyna resetu: {DescribeBitmap(data[0], ResetCauseBits, "brak (?)")} (0x{data[0]:X2})" +
            $", POST: {DescribeBitmap(data[5], PostMaskBits, "OK")}" +
            (data[2] != 0 ? $", ostatnia usterka: {DescribeCpuFault((CpuFaultCode)data[2])} (×{data[3]})" : ""),
        nameof(CanGeigerProbeEventCode.Boot) => "Start węzła",
        nameof(CanGeigerProbeEventCode.SensorFault) => "Awaria czujnika",
        nameof(CanGeigerProbeEventCode.SensorBack) => "Czujnik wrócił do sprawności",
        nameof(CanGeigerProbeEventCode.BusRecovered) => "Odzysk magistrali / I2C",
        // event_payloads.HEARTBEAT: [0:1]UPTIME_S [2]BUSOFF [3]I2C_ERR [4]CAN_DROP [5]SENSORS [6]FLAGS
        nameof(CanGeigerProbeEventCode.Heartbeat) when data.Length >= 7 =>
            $"Diagnostyka cykliczna — uptime {BitConverter.ToUInt16(data, 0)} s, BUSOFF {data[2]}, I2C_ERR {data[3]}, " +
            $"CAN_DROP {data[4]}, czujniki {data[5]}, flagi: {DescribeBitmap(data[6], HeartbeatFlagBits, "brak")}",
        nameof(CanGeigerProbeEventCode.Heartbeat) => "Diagnostyka cykliczna",
        // event_payloads: [0]SYS [1]ERR — te same bitmapy co GET_STATUS, w chwili narastającego zbocza ERR.CRITICAL.
        nameof(CanGeigerProbeEventCode.CriticalAlarm) when data.Length >= 2 =>
            $"BŁĄD KRYTYCZNY — SYS: {DescribeFlagsBitmap(Enum.GetValues<DeviceSysFlags>(), f => f != DeviceSysFlags.None && (data[0] & (byte)f) != 0, DescribeSysFlag)}, " +
            $"ERR: {DescribeFlagsBitmap(Enum.GetValues<DeviceErrFlags>(), f => f != DeviceErrFlags.None && (data[1] & (byte)f) != 0, DescribeErrFlag)}",
        nameof(CanGeigerProbeEventCode.CriticalAlarm) => "BŁĄD KRYTYCZNY",
        // event_payloads.ADDR_CONFLICT: [0]NODE — adres, pod którym wykryto drugi węzeł.
        nameof(CanGeigerProbeEventCode.AddrConflict) when data.Length >= 1 =>
            $"KONFLIKT ADRESÓW — inny węzeł pod adresem 0x{data[0]:X2}. Telemetria wstrzymana, komendy nadal obsługiwane.",
        nameof(CanGeigerProbeEventCode.AddrConflict) => "KONFLIKT ADRESÓW",
        // event_payloads.CONFIG_CHANGED: [0]PARAM_ID [1]SOURCE
        nameof(CanGeigerProbeEventCode.ConfigChanged) when data.Length >= 2 =>
            $"Zmieniono parametr {DescribeParamName(data[0])} — źródło: {DescribeConfigSource(data[1])}",
        nameof(CanGeigerProbeEventCode.ConfigChanged) => "Zmieniono parametr",
        _ => "",
    };

    private static string DescribeFlagsBitmap<TFlag>(TFlag[] values, Func<TFlag, bool> isSet, Func<TFlag, string> describe) where TFlag : struct, Enum
    {
        var set = values.Where(isSet).Select(f => f.ToString()).ToList();
        return set.Count == 0 ? "brak" : string.Join(" + ", set);
    }

    private static string DescribeParamName(byte id) =>
        CanGeigerProbeParams.All.FirstOrDefault(p => p.Id == id) is { } p ? p.Name : $"0x{id:X2}";

    private static string DescribeConfigSource(byte source) => Enum.IsDefined(typeof(CanGeigerProbeConfigSource), source)
        ? ((CanGeigerProbeConfigSource)source).ToString().ToUpperInvariant()
        : $"0x{source:X2}";

    #endregion

    public void Dispose()
    {
        Client.Dispose();
    }
}
