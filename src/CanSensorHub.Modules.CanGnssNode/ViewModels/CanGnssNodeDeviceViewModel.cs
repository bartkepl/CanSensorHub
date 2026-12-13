using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGnssNode.Protocol;
using CanSensorHub.Modules.CanGnssNode.Views;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>
/// Root view model for one CanGnssNode device instance — Etap 2a (telemetria, zdarzenia uniwersalne,
/// komendy warstwy uniwersalnej obsługiwane przez obraz E1, komendy własne GNSS). Struktura mirror'uje
/// MpswpDeviceViewModel (Device info/Dashboard/Status/Time/Events regiony); brak zakładek
/// Parametry/Czujniki/Wykresy — E1 nie zgłasza capabilities SENSORS/PARAMS_NV, więc READ_SENSOR/
/// LIST_SENSORS/READ_PARAM nie mają dziś sensu (patrz CanGnssNodeProtocol.cs). Etap 2b je doda, gdy
/// węzeł zacznie zgłaszać odpowiednie bity CAPABILITIES.
/// </summary>
public partial class CanGnssNodeDeviceViewModel : ObservableObject, IDeviceModuleInstance
{
    public CanGnssNodeDeviceClient Client { get; }
    public byte NodeId => Client.NodeId;
    public string InstanceName { get; }
    public CanGnssNodeDeviceView RootView { get; }
    public object View => RootView;

    [ObservableProperty] private string _headerText;
    [ObservableProperty] private bool _isOnline;

    public event EventHandler? HeaderChanged;

    public CanGnssNodeDeviceViewModel(DeviceModuleContext context)
    {
        InstanceName = context.InstanceName;
        _headerText = $"{InstanceName} (NODE=0x{context.NodeId:X2})";

        Client = new CanGnssNodeDeviceClient(context.Bus, context.NodeId);
        Client.TelemetryReceived += OnTelemetry;
        Client.EventReceived += OnEvent;
        Client.InfoReceived += OnInfo;
        Client.DeviceStatusReceived += OnDeviceStatus;
        Client.CountersReceived += OnCounters;
        Client.TimeReceived += OnTime;
        Client.FixReceived += OnFix;
        Client.GnssTimeReceived += OnGnssTime;
        Client.SkyReceived += OnSky;
        Client.Error += (_, msg) => AppendEventRow("ERROR", "-", msg);

        InitDashboard();
        InitStatusFlags();

        RootView = new CanGnssNodeDeviceView { DataContext = this };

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
    // CanGnssNodeCapabilities.Mask (to "cel" z device.yaml, nie to, co ten konkretny obraz faktycznie
    // zgłasza). Domyślnie false, dopóki GET_INFO nie wróci — patrz zgłoszenie: "Hub powinien uzależniać
    // widoki i akcje od tych bitów", węzeł dziś zgłasza tylko TELEMETRY/RTC/BOOTLOADER/COUNTERS/GNSS.
    [ObservableProperty] private bool _canUseRtc;
    [ObservableProperty] private bool _canUseCounters;
    [ObservableProperty] private bool _canUseGnss;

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

    private static string BuildCompatWarning(CanGnssNodeDeviceInfo info,
        bool protoMismatch, bool fwMajorMismatch, bool deviceTypeMismatch)
    {
        if (deviceTypeMismatch)
            return $"Węzeł zgłasza typ urządzenia 0x{info.DeviceType:X4}, a ten moduł obsługuje " +
                   $"0x{CanGnssNodeInfo.DeviceType:X4}. Pod tym adresem pracuje urządzenie innego rodzaju — " +
                   "prezentowane wartości nie odnoszą się do węzła nawigacyjnego.";

        if (protoMismatch)
            return $"Węzeł zgłasza wersję układu identyfikatora {info.ProtocolVersion}, a moduł " +
                   $"zbudowano dla {CanGnssNodeInfo.ProtocolVersion}. Znaczenie pól ramki mogło ulec zmianie.";

        if (fwMajorMismatch)
        {
            var direction = info.FwMajor < CanGnssNodeInfo.FwVersionMajor
                ? "Węzeł pracuje na starszej generacji firmware niż ta, dla której zbudowano moduł. " +
                  "Zgodność przywraca wgranie bieżącego obrazu przez narzędzie bootloadera."
                : "Węzeł pracuje na nowszej generacji firmware niż ta, dla której zbudowano moduł. " +
                  "Kształt niektórych komend mógł ulec zmianie.";
            return $"Węzeł zgłasza firmware {info.FwMajor}.{info.FwMinor}, a moduł zbudowano dla " +
                   $"{CanGnssNodeInfo.FwVersionMajor}.{CanGnssNodeInfo.FwVersionMinor}. {direction}";
        }

        return "";
    }

    private void OnInfo(object? sender, CanGnssNodeDeviceInfo info)
    {
        IsOnline = true;

        var protoMismatch = info.ProtocolVersion != CanGnssNodeInfo.ProtocolVersion;
        var fwMajorMismatch = info.FwMajor != CanGnssNodeInfo.FwVersionMajor;
        var deviceTypeMismatch = info.DeviceTypeMismatch;
        var critical = protoMismatch || fwMajorMismatch || deviceTypeMismatch;
        var buildMismatch = info.HasExtendedInfo && info.BuildRevision != CanGnssNodeInfo.BuildRevision;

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
            BuildFlagsText = DescribeBuildFlags(info.BuildFlags ?? CanGnssNodeInfoBuildFlags.None);
            UidText = info.UidHex ?? "—";
        }

        HasCommonProfileInfo = info.Profile >= DeviceProfile.Common;
        if (HasCommonProfileInfo)
        {
            ProfileText = info.ProfileVersion?.ToString() ?? "—";
            DeviceTypeText = info.DeviceType is { } deviceType
                ? $"0x{deviceType:X4}" + (deviceType == CanGnssNodeInfo.DeviceType ? " (CanGnssNode)" : " — nieobsługiwany przez ten moduł")
                : "—";
            CapabilitiesText = info.Capabilities is { } caps
                ? $"0x{caps:X8}   {DeviceCapabilityNames.Describe(caps)}"
                : "—";

            CanUseRtc = info.Supports(DeviceCapability.Rtc);
            CanUseCounters = info.Supports(DeviceCapability.Counters);
            CanUseGnss = info.Supports(DeviceCapability.Gnss);
        }

        FirmwareCompatWarning = BuildCompatWarning(info, protoMismatch, fwMajorMismatch, deviceTypeMismatch);

        if (critical)
            AppendEventRow("SYSTEM", "-",
                $"⚠ NIEZGODNOŚĆ WERSJI: urządzenie zgłasza proto v{info.ProtocolVersion} fw {info.FwMajor}.{info.FwMinor}" +
                (info.HasExtendedInfo ? $" build #{info.BuildRevision}" : "") +
                $", ta aplikacja zbudowana dla proto v{CanGnssNodeInfo.ProtocolVersion} fw {CanGnssNodeInfo.FwVersionMajor}.{CanGnssNodeInfo.FwVersionMinor} build #{CanGnssNodeInfo.BuildRevision} — komendy/protokół mogą się różnić.");
        else if (buildMismatch)
            AppendEventRow("SYSTEM", "-",
                $"ℹ inny build firmware (#{info.BuildRevision} vs #{CanGnssNodeInfo.BuildRevision} tej aplikacji) — ta sama wersja fw, drobna różnica buildu.");
    }

    private static string DescribeBuildFlags(CanGnssNodeInfoBuildFlags flags) =>
        flags == CanGnssNodeInfoBuildFlags.None ? "Release" : flags.ToString();

    #endregion

    #region Dashboard

    public ObservableCollection<ChannelTileVm> DashboardTiles { get; } = [];

    private void InitDashboard()
    {
        foreach (var channel in Enum.GetValues<CanGnssNodeChannel>())
        {
            var info = CanGnssNodeTables.Channels[channel];
            DashboardTiles.Add(new ChannelTileVm
            {
                Name = info.Label, Unit = info.EffectiveUnit,
                DecimalPlaces = info.DecimalPlaces, DisplayScale = info.DisplayScale, ValueNames = info.ValueNames,
            });
        }
    }

    private void OnTelemetry(object? sender, TelemetryRaw t)
    {
        if (!Enum.IsDefined(typeof(CanGnssNodeChannel), t.Channel)) return;
        var channel = (CanGnssNodeChannel)t.Channel;
        var info = CanGnssNodeTables.Channels[channel];
        var idx = Array.IndexOf(Enum.GetValues<CanGnssNodeChannel>(), channel);
        if (idx < 0 || idx >= DashboardTiles.Count) return;
        var tile = DashboardTiles[idx];
        tile.IsValid = t.Valid;
        if (t.Valid)
        {
            tile.Value = t.Value * info.Scale;
            tile.LastUpdate = DateTimeOffset.Now;
        }
    }

    #endregion

    #region GNSS

    [ObservableProperty] private string _fixText = "brak danych (wyślij READ_FIX)";
    [ObservableProperty] private string _skyText = "brak danych (wyślij GET_SKY)";
    [ObservableProperty] private string _gnssTimeText = "brak danych (wyślij GET_GNSS_TIME)";
    [ObservableProperty] private CanGnssNodeGnssRestartKind _restartKind = CanGnssNodeGnssRestartKind.Hot;
    public IReadOnlyList<CanGnssNodeGnssRestartKind> RestartKinds { get; } = Enum.GetValues<CanGnssNodeGnssRestartKind>();

    [RelayCommand] private Task ReadFix() => Client.ReadFixAsync();
    [RelayCommand] private Task GetSky() => Client.GetSkyAsync();
    [RelayCommand] private Task GetGnssTime() => Client.GetGnssTimeAsync();

    [RelayCommand]
    private async Task GnssRestart()
    {
        var warning = RestartKind is CanGnssNodeGnssRestartKind.Cold or CanGnssNodeGnssRestartKind.FullCold
            ? "\n\nUWAGA: ten tryb gubi efemerydy — czas do pierwszego fixu (TTFF) wzrośnie do kilku minut."
            : "";
        if (MessageBox.Show($"Zrestartować odbiornik GNSS ({RestartKind})?{warning}", "GNSS_RESTART",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Client.GnssRestartAsync(RestartKind);
    }

    private void OnFix(object? sender, CanGnssNodeFixSnapshot f) => FixText =
        f.Valid
            ? $"{f.LatitudeDeg:F6}, {f.LongitudeDeg:F6} · wys. {f.AltitudeMslM:F1} m (MSL) / {f.AltitudeEllipsoidM:F1} m (elipsoida)\n" +
              $"prędkość {f.SpeedMs:F1} m/s, kurs {f.CourseDeg:F0}°, {f.Satellites} satelitów, HDOP {f.Hdop:F1}, typ {f.FixType}\n" +
              $"wiek migawki {f.AgeS} s{(f.Averaged ? ", uśredniona (spoczynek)" : "")}{(f.Pps ? ", PPS" : "")}"
            : $"brak ważnego rozwiązania ({f.Satellites} satelitów, typ {f.FixType})";

    private void OnSky(object? sender, CanGnssNodeSkyStatus s) =>
        SkyText = $"widoczne {s.SatsInView}, użyte {s.SatsUsed} · C/N0 maks. {s.Cn0Max} dB-Hz, śr. {s.Cn0Avg} dB-Hz · PDOP {s.Pdop:F1}, VDOP {s.Vdop:F1}";

    private void OnGnssTime(object? sender, CanGnssNodeGnssTime t)
    {
        // QUALITY = 0 wprost oznacza "węzeł nie ma jeszcze wzorca" (device.yaml: "QUALITY = 0 oznacza
        // brak wzorca") — UNIX/MS wtedy nie niosą sensownego czasu (zazwyczaj zera), więc pokazanie daty
        // epoki 1970-01-01 obok "brak wzorca" tylko myli; nie formatujemy jej w ogóle w tym przypadku.
        if (!t.Fix && !t.Pps && !t.Holdover) { GnssTimeText = "brak wzorca (węzeł nie ma jeszcze czasu z RTC/GNSS)"; return; }
        var quality = string.Join(", ", new[] { t.Fix ? "FIX" : null, t.Pps ? "PPS" : null, t.Holdover ? "HOLDOVER" : null }.Where(s => s is not null));
        var dto = DateTimeOffset.FromUnixTimeMilliseconds((long)t.UnixTime * 1000 + t.Ms);
        GnssTimeText = $"{dto:yyyy-MM-dd HH:mm:ss.fff} UTC · jakość: {quality}";
    }

    #endregion

    #region Status

    public ObservableCollection<FlagIndicatorVm> SysFlagIndicators { get; } = [];
    public ObservableCollection<FlagIndicatorVm> ErrFlagIndicators { get; } = [];
    [ObservableProperty] private bool _isCritical;
    [ObservableProperty] private int _healthySensorCount;
    [ObservableProperty] private string _countersText = "brak danych (wyślij GET_COUNTERS)";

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
    }

    [RelayCommand] private Task RefreshStatus() => Client.GetStatusAsync();
    [RelayCommand] private Task RefreshCounters() => Client.GetCountersAsync();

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
    [ObservableProperty] private DateTime _manualTime = DateTime.Now;

    [RelayCommand] private Task ReadTime() => Client.GetTimeAsync();

    [RelayCommand]
    private Task SetTimeFromPc()
    {
        var now = DateTime.Now;
        return Client.SetTimeAsync(now.Second, now.Minute, now.Hour, now.Day, now.Month, now.Year, (int)now.DayOfWeek + 1);
    }

    [RelayCommand]
    private Task SetTimeManual() => Client.SetTimeAsync(ManualTime.Second, ManualTime.Minute, ManualTime.Hour,
        ManualTime.Day, ManualTime.Month, ManualTime.Year, (int)ManualTime.DayOfWeek + 1);

    private void OnTime(object? sender, CanGnssNodeRtcTime t) =>
        DeviceTimeText = $"{t.Year:D4}-{t.Month:D2}-{t.Day:D2} {t.Hour:D2}:{t.Minute:D2}:{t.Second:D2}";

    #endregion

    #region Events

    public ObservableCollection<EventLogRowVm> EventLog { get; } = [];
    private const int MaxEventRows = 2000;

    private void OnEvent(object? sender, EventMessage e)
    {
        var code = Enum.IsDefined(typeof(CanGnssNodeEventCode), e.Code) ? ((CanGnssNodeEventCode)e.Code).ToString() : $"0x{e.Code:X2}";
        var source = e.Source == CanGnssNodeEventSource.System ? "SYSTEM"
            : Enum.IsDefined(typeof(CanGnssNodeSensor), e.Source) ? CanGnssNodeTables.SensorNames[(CanGnssNodeSensor)e.Source] : $"0x{e.Source:X2}";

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

    // POST_MASK device_specific — device.yaml's universal_event_field_bits.BOOT.POST_MASK dla CanGnssNode.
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
        nameof(CanGnssNodeEventCode.Boot) when data.Length >= 6 =>
            $"Start węzła #{data[4]} — proto v{data[1]}, przyczyna resetu: {DescribeBitmap(data[0], ResetCauseBits, "brak (?)")} (0x{data[0]:X2})" +
            $", POST: {DescribeBitmap(data[5], PostMaskBits, "OK")}" +
            (data[2] != 0 ? $", ostatnia usterka 0x{data[2]:X2} (×{data[3]})" : ""),
        nameof(CanGnssNodeEventCode.Boot) => "Start węzła",
        nameof(CanGnssNodeEventCode.SensorFault) => "Awaria czujnika",
        nameof(CanGnssNodeEventCode.SensorBack) => "Czujnik wrócił do sprawności",
        nameof(CanGnssNodeEventCode.BusRecovered) => "Odzysk magistrali / I2C",
        // event_payloads.HEARTBEAT: [0:1]UPTIME_S [2]BUSOFF [3]I2C_ERR [4]CAN_DROP [5]SENSORS [6]FLAGS
        nameof(CanGnssNodeEventCode.Heartbeat) when data.Length >= 7 =>
            $"Diagnostyka cykliczna — uptime {BitConverter.ToUInt16(data, 0)} s, BUSOFF {data[2]}, I2C_ERR {data[3]}, " +
            $"CAN_DROP {data[4]}, czujniki {data[5]}, flagi: {DescribeBitmap(data[6], HeartbeatFlagBits, "brak")}",
        nameof(CanGnssNodeEventCode.Heartbeat) => "Diagnostyka cykliczna",
        _ => "",
    };

    #endregion

    public void Dispose()
    {
        Client.Dispose();
    }
}
