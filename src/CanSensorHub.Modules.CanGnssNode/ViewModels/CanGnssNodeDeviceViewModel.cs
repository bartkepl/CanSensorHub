using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGnssNode.Protocol;
using CanSensorHub.Modules.CanGnssNode.Views;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>
/// Root view model for one CanGnssNode device instance — obraz E2 (zgłoszenie
/// 2026-12-13-CanGnssNode-obraz-E2.md): telemetria, zdarzenia uniwersalne, komendy warstwy uniwersalnej,
/// parametry w NVM, czujniki/kanały, status rozszerzony i autotest, komendy własne GNSS. Struktura
/// mirror'uje CanGeigerProbeDeviceViewModel (ten sam wzorzec), z dodatkową zakładką Czujniki, bo E2
/// zgłasza capability SENSORS. Bramkowanie widoku/odpytywania żywymi bitami CAPABILITIES z GET_INFO, nie
/// stałą CanGnssNodeCapabilities.Mask.
/// </summary>
public partial class CanGnssNodeDeviceViewModel : ObservableObject, IDeviceModuleInstance
{
    private readonly Func<string?, Task<bool>>? _followAddress;

    public CanGnssNodeDeviceClient Client { get; }
    public CanSensorHub.Core.Logging.LiveValueStore Values => Client.Values;

    public Task RequestValuesAsync(CancellationToken ct = default) => Client.RequestValuesAsync(ct);
    public byte NodeId => Client.NodeId;
    public string InstanceName { get; }
    public CanGnssNodeDeviceView RootView { get; }
    public object View => RootView;

    [ObservableProperty] private string _headerText;
    [ObservableProperty] private bool _isOnline;

    public event EventHandler? HeaderChanged;

    public CanGnssNodeDeviceViewModel(DeviceModuleContext context)
    {
        _followAddress = context.FollowAddressAsync;
        InstanceName = context.InstanceName;
        _headerText = $"{InstanceName} (NODE=0x{context.NodeId:X2})";

        Client = new CanGnssNodeDeviceClient(context.Bus, context.NodeId);
        Client.TelemetryReceived += OnTelemetry;
        Client.ResponseReceived += OnResponse;
        Client.EventReceived += OnEvent;
        Client.InfoReceived += OnInfo;
        Client.DeviceStatusReceived += OnDeviceStatus;
        Client.CountersReceived += OnCounters;
        Client.TimeReceived += OnTime;
        Client.FixReceived += OnFix;
        Client.GnssTimeReceived += OnGnssTime;
        Client.SkyReceived += OnSky;
        Client.StatusExtReceived += OnStatusExt;
        Client.ParamsListReceived += OnParamsList;
        Client.ChannelsListReceived += OnChannelsList;
        Client.SensorsListReceived += OnSensorsList;
        Client.SensorReadingsReceived += OnSensorReadings;
        Client.SelfTestReceived += OnSelfTest;
        Client.CalPointReceived += OnCalPointResult;
        Client.GnssDiagReceived += OnGnssDiag;
        Client.SatsReceived += OnSats;
        Client.GnssInfoReceived += OnGnssInfo;
        Client.Error += (_, msg) => AppendEventRow("ERROR", "-", msg);

        InitDashboard();
        InitStatusFlags();
        InitParams();
        InitSensors();
        InitCalibration();
        InitDiagGnss();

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
    // zgłasza). Obraz E2 (app-v0.1-build3) zgłasza 0x000237FF: TELEMETRY/SENSORS/PARAMS_NV/RTC/
    // BOOTLOADER/TIME_SYNC/LIST_PARAMS/LIST_CHANNELS/COUNTERS/SELF_TEST/CAL_LOCK/ADDR_CONFLICT_DETECT/
    // STATUS_EXT/GNSS — patrz zgłoszenie 2026-12-13-CanGnssNode-obraz-E2.md.
    [ObservableProperty] private bool _canUseRtc;
    [ObservableProperty] private bool _canUseCounters;
    [ObservableProperty] private bool _canUseGnss;
    [ObservableProperty] private bool _canUseSensors;
    [ObservableProperty] private bool _canUseParams;
    [ObservableProperty] private bool _canUseListParams;
    [ObservableProperty] private bool _canUseListChannels;
    [ObservableProperty] private bool _canUseStatusExt;
    [ObservableProperty] private bool _canUseSelfTest;
    [ObservableProperty] private bool _canUseCalPoint;
    /// <summary>GET_GNSS_DIAG/GET_SATS/GET_GNSS_INFO (0x86-0x88) — brak osobnego bitu CAPABILITIES, bramkowanie po BuildRevision (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md).</summary>
    [ObservableProperty] private bool _canUseGnssDiag;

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

            var sensorsWereUnavailable = !CanUseSensors;
            CanUseSensors = info.Supports(DeviceCapability.Sensors);
            var paramsWereUnavailable = !CanUseParams;
            CanUseParams = info.Supports(DeviceCapability.ParamsNv);
            var listParamsWereUnavailable = !CanUseListParams;
            CanUseListParams = info.Supports(DeviceCapability.ListParams);
            var listChannelsWereUnavailable = !CanUseListChannels;
            CanUseListChannels = info.Supports(DeviceCapability.ListChannels);
            var statusExtWasUnavailable = !CanUseStatusExt;
            CanUseStatusExt = info.Supports(DeviceCapability.StatusExt);
            CanUseSelfTest = info.Supports(DeviceCapability.SelfTest);
            CanUseCalPoint = info.Supports(DeviceCapability.CalPoint);
            CanUseGnssDiag = info.HasExtendedInfo && info.BuildRevision >= CanGnssNodeInfo.GnssDiagMinBuild;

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
        tile.IsClamped = t.Clamped;
        if (t.Valid)
        {
            tile.Value = t.Value * info.Scale;
            tile.LastUpdate = DateTimeOffset.Now;
        }

        if (Enum.IsDefined(typeof(CanGnssNodeQuantity), t.Channel) && _calByQuantity.TryGetValue((CanGnssNodeQuantity)t.Channel, out var calRow))
        {
            calRow.LiveValueValid = t.Valid;
            if (t.Valid) calRow.LiveValue = t.Value * info.Scale;
        }
        if (channel == CanGnssNodeChannel.Vdda)
        {
            VddaLiveValid = t.Valid;
            if (t.Valid) VddaLiveValue = t.Value * info.Scale;
        }
    }

    /// <summary>LIST_CHANNELS — oznaczenie kanałów aktywnych zamiast stałej listy (zgłoszenie obraz E2, punkt 3: kanały IMU 0x66–0x69 są nieaktywne).</summary>
    private void OnChannelsList(object? sender, IReadOnlyDictionary<byte, bool> map)
    {
        var channels = Enum.GetValues<CanGnssNodeChannel>();
        for (var i = 0; i < channels.Length && i < DashboardTiles.Count; i++)
            if (map.TryGetValue((byte)channels[i], out var active))
                DashboardTiles[i].IsActive = active;
    }

    #endregion

    #region GNSS

    [ObservableProperty] private string _fixText = "brak danych (wyślij READ_FIX)";
    [ObservableProperty] private string _skyText = "brak danych (wyślij GET_SKY)";
    [ObservableProperty] private string _gnssTimeText = "brak danych (wyślij GET_GNSS_TIME)";
    [ObservableProperty] private CanGnssNodeGnssRestartKind _restartKind = CanGnssNodeGnssRestartKind.Hot;
    public IReadOnlyList<CanGnssNodeGnssRestartKind> RestartKinds { get; } = Enum.GetValues<CanGnssNodeGnssRestartKind>();

    // Podgląd tekstowy — docelowa zakładka "Diagnostyka GNSS" (wykres nieba, wykres C/N0, panele
    // wskaźników kolorowane wg progów) czeka na wybór makiety GUI (zgłoszenie
    // 2026-12-14-CanGnssNode-diagnostyka-gnss.md). Te trzy komendy/teksty dają dostęp do danych już teraz.
    [ObservableProperty] private string _gnssDiagText = "brak danych (wyślij GET_GNSS_DIAG)";
    [ObservableProperty] private string _satsText = "brak danych (wyślij GET_SATS)";
    [ObservableProperty] private string _gnssInfoText = "brak danych (wyślij GET_GNSS_INFO)";

    [RelayCommand] private Task ReadFix() => Client.ReadFixAsync();
    [RelayCommand] private Task GetSky() => Client.GetSkyAsync();
    [RelayCommand] private Task GetGnssTime() => Client.GetGnssTimeAsync();
    [RelayCommand] private Task GetGnssDiag() => Client.GetGnssDiagAsync();
    [RelayCommand] private Task GetSats() => Client.GetSatsAsync();
    [RelayCommand] private Task GetGnssInfo() => Client.GetGnssInfoAsync();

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

    private static string DescribeJam(byte jam) => jam switch { 0 => "brak", 1 => "ostrzeżenie", 2 => "krytyczne", 255 => "nieznany", _ => $"0x{jam:X2}" };
    private static string FmtOrDash(double? v, string format) => v is { } x ? x.ToString(format, CultureInfo.InvariantCulture) : "—";
    private static string FmtOrDash(ushort? v) => v is { } x ? x.ToString(CultureInfo.InvariantCulture) : "—";

    private void OnGnssDiag(object? sender, CanGnssNodeGnssDiag d)
    {
        var flags = string.Join(" ", new[]
        {
            d.Nmea ? "NMEA" : null, d.Pps ? "PPS" : null, d.FixValid ? "FIX_VALID" : null, d.CfgDone ? "CFG_DONE" : null,
            d.CfgErr ? "CFG_ERR" : null, d.Gbs ? "GBS" : null,
        }.Where(s => s is not null));
        GnssDiagText =
            $"FLAGS: {(flags.Length == 0 ? "brak" : flags)}\n" +
            $"Typ {d.FixType} · satelity: użyte {d.SatsUsed}, widoczne {d.SatsInView}, śledzone {d.SatsTracked} " +
            $"(GPS {d.UsedGps}, GLONASS {d.UsedGlonass}, Galileo {d.UsedGalileo}, BDS {d.UsedBds}, QZSS {d.UsedQzss})\n" +
            $"C/N0: maks {d.Cn0Max}, śr. {d.Cn0Avg}, top4 {d.Cn0Top4} dB-Hz · JAM: {(d.JamKnown ? DescribeJam(d.Jam) : "nieznany")}\n" +
            $"PDOP {d.Pdop:F2} · HDOP {d.Hdop:F2} · VDOP {d.Vdop:F2} · błąd poz. {FmtOrDash(d.ErrHM, "F2")} m / wys. {FmtOrDash(d.ErrVM, "F2")} m (GBS: {(d.Gbs ? "aktualny" : "brak")})\n" +
            $"TTFF {FmtOrDash(d.TtffS)} s · utraty fixu {d.FixLosses} · dostępność {d.FixAvailPct:F2} %\n" +
            $"Zegar {(d.ClockPpm is { } ppm ? $"{ppm:F1} ppm" : "—")} · PPS jitter {FmtOrDash(d.PpsJitterTicks)} (×250 ns) · PPS missed {d.PpsMissed} · RMC delay {FmtOrDash(d.RmcDelayMs)} ms\n" +
            $"Łącze: {(d.Baud is { } b ? CanGnssNodeTables.GnssBaudNames.GetValueOrDefault(b, $"0x{b:X2}") + " bit/s" : "nieustalone")}, obciążenie {d.LinkLoadPct} % · " +
            $"NMEA_ERR {d.NmeaErr}, UART_ERR {d.UartErr}, CMD_FAIL {d.CmdFail} · restarty modułu {d.ModuleRestarts}\n" +
            $"EASY: {(d.EasyEnabled is { } ee ? (ee ? $"włączone ({d.EasyDays} dni)" : "wyłączone") : "nieznane")}" +
            (d.VersionKnown ? "" : " · wersja modułu jeszcze nieznana (wyślij GET_GNSS_INFO)");

        ApplyDiagKokpit(d);
    }

    private void OnSats(object? sender, IReadOnlyList<CanGnssNodeSatellite> sats)
    {
        if (sats.Count == 0) { SatsText = "brak satelitów w ostatnim GSV"; }
        else
        {
            var lines = sats.OrderByDescending(s => s.Used).ThenBy(s => s.System).ThenBy(s => s.Prn)
                .Select(s => $"{CanGnssNodeTables.GnssSystemLetters[s.System]}{s.Prn:D2}  el {(s.ElevDeg is { } e ? $"{e,3}°" : "  —")}  az {(s.AzDeg is { } a ? $"{a,3}°" : "  —")}  C/N0 {s.Cn0,2} dB-Hz  {(s.Used ? "UŻYTY" : "")}");
            SatsText = $"{sats.Count} satelitów:\n" + string.Join("\n", lines);
        }

        ApplySatsKokpit(sats);
    }

    private void OnGnssInfo(object? sender, CanGnssNodeGnssInfo i)
    {
        var state = i.CfgState switch { 0 => "szukanie prędkości", 1 => "zmiana prędkości", 2 => "konfiguracja", 3 => "gotowe", _ => $"0x{i.CfgState:X2}" };
        var baud = i.Baud is { } b ? CanGnssNodeTables.GnssBaudNames.GetValueOrDefault(b, $"0x{b:X2}") + " bit/s" : "nieustalona";
        GnssInfoText =
            $"Łącze: {baud} · stan konfiguracji: {state}\n" +
            $"Wersja modułu: {(string.IsNullOrWhiteSpace(i.Version) ? "—" : i.Version)}\n" +
            $"Konfiguracja — OK: 0x{i.CfgOk:X4}, nieobsługiwane: 0x{i.CfgUnsupported:X4}, błąd: 0x{i.CfgFailed:X4}";

        _lastGnssInfo = i;
        GnssCfgBaudText = baud;
        GnssCfgStateText = state;
        GnssCfgVersionText = string.IsNullOrWhiteSpace(i.Version) ? "—" : i.Version;
        GnssCfgItems.Clear();
        foreach (var (bit, label) in CanGnssNodeTables.GnssCfgBits)
        {
            var mask = 1 << bit;
            var (text, level) = (i.CfgFailed & mask) != 0 ? ("błąd", "Bad")
                : (i.CfgUnsupported & mask) != 0 ? ("nieobsługiwane", "Neutral")
                : (i.CfgOk & mask) != 0 ? ("OK", "Good")
                : ("nieznane", "Neutral");
            GnssCfgItems.Add(new CfgItemVm(label, text, level));
        }
    }

    #endregion

    #region Diagnostyka GNSS (Kokpit — wariant 2 z makiety, wybrany przez operatora 2026-12-14)

    public ObservableCollection<GnssSatelliteRowVm> GnssSatelliteRows { get; } = [];
    public ObservableCollection<KpiTileVm> GnssKpiTiles { get; } = [];
    public ObservableCollection<CfgItemVm> GnssCfgItems { get; } = [];

    [ObservableProperty] private string _diagBannerTitle = "brak danych";
    [ObservableProperty] private string _diagBannerSub = "otwórz zakładkę albo odśwież ręcznie";
    [ObservableProperty] private string _diagBannerLevel = "Neutral";
    [ObservableProperty] private string _gnssCfgBaudText = "—";
    [ObservableProperty] private string _gnssCfgStateText = "—";
    [ObservableProperty] private string _gnssCfgVersionText = "—";
    /// <summary>Okrąg maski elewacji (GNSS_ELEV_MASK) na wykresie nieba — Width/Height i Canvas.Left/Top wymagają gotowych liczb, bo XAML nie liczy "2×promień"/"środek−promień" w locie.</summary>
    [ObservableProperty] private double _elevMaskDiameter;
    [ObservableProperty] private double _elevMaskOffset;

    private readonly DispatcherTimer _diagTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private CanGnssNodeGnssDiag? _lastDiag;
    private CanGnssNodeGnssInfo? _lastGnssInfo;
    private int _lastSatsCount;

    private void InitDiagGnss()
    {
        _diagTimer.Tick += (_, _) =>
        {
            if (!CanUseGnssDiag) { _diagTimer.Stop(); return; }
            _ = Client.GetGnssDiagAsync();
            _ = Client.GetSatsAsync();
        };

        if (_paramById.TryGetValue(0x1E, out var elevMaskRow)) // GNSS_ELEV_MASK
        {
            SetElevMask(elevMaskRow.Value);
            elevMaskRow.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ParamEditRowVm.Value)) SetElevMask(elevMaskRow.Value);
            };
        }
        else
        {
            SetElevMask(5); // domyślna GNSS_ELEV_MASK (device.yaml), dopóki LIST_PARAMS/odczyt nie przyjdą
        }
    }

    private void SetElevMask(double deg)
    {
        var r = SkyPlotGeometry.RadiusForElev(deg);
        ElevMaskDiameter = r * 2;
        ElevMaskOffset = SkyPlotGeometry.Center - r;
    }

    /// <summary>Wołane z code-behind przy wejściu/wyjściu z zakładki "Diagnostyka GNSS" (TabControl.SelectionChanged) — GET_GNSS_DIAG/GET_SATS odświeżają się co 3 s tylko, gdy zakładka jest widoczna (zgłoszenie §5).</summary>
    public void SetGnssDiagTabVisible(bool visible)
    {
        if (visible)
        {
            _ = Client.GetGnssInfoAsync();
            _ = Client.GetGnssDiagAsync();
            _ = Client.GetSatsAsync();
            if (CanUseGnssDiag) _diagTimer.Start();
        }
        else
        {
            _diagTimer.Stop();
        }
    }

    private static string Cn0TopLevel(byte v) => v >= 40 ? "Good" : "Warn";
    private static string HdopLevel(double hdop) => hdop < 1.5 ? "Good" : hdop > 5 ? "Bad" : "Warn";
    private static string JamLevel(bool known, byte jam) => !known ? "Neutral" : jam switch { 0 => "Good", 1 => "Warn", 2 => "Bad", _ => "Neutral" };
    private static string LinkLoadLevel(byte pct) => pct > 80 ? "Warn" : "Good";
    private static string OverallLevel(CanGnssNodeGnssDiag d) =>
        d.CfgErr ? "Bad" : d.LinkLoadPct > 80 || (d.JamKnown && d.Jam >= 1) || d.Hdop > 5 ? "Warn" : "Good";

    private void ApplyDiagKokpit(CanGnssNodeGnssDiag d)
    {
        _lastDiag = d;
        DiagBannerTitle = $"FIX {d.FixType} · {(d.FixValid ? "OK" : "BRAK")}";
        DiagBannerSub = $"{d.SatsUsed} satelitów w rozwiązaniu · dostępność {d.FixAvailPct:F2} %";
        DiagBannerLevel = OverallLevel(d);

        GnssKpiTiles.Clear();
        GnssKpiTiles.Add(new("CN0 TOP4", $"{d.Cn0Top4} dB-Hz", Cn0TopLevel(d.Cn0Top4)));
        GnssKpiTiles.Add(new("HDOP", d.Hdop.ToString("F2", CultureInfo.InvariantCulture), HdopLevel(d.Hdop)));
        GnssKpiTiles.Add(new("JAM", d.JamKnown ? DescribeJam(d.Jam) : "nieznany", JamLevel(d.JamKnown, d.Jam)));
        GnssKpiTiles.Add(new("Obciążenie NMEA", $"{d.LinkLoadPct} %", LinkLoadLevel(d.LinkLoadPct)));
        GnssKpiTiles.Add(new("TTFF", FmtOrDash(d.TtffS) + " s", "Neutral"));
        GnssKpiTiles.Add(new("Zegar MCU", d.ClockPpm is { } ppm ? $"{ppm:F1} ppm" : "—", "Neutral"));
        GnssKpiTiles.Add(new("Dostępność", $"{d.FixAvailPct:F2} %", "Neutral"));
    }

    private void ApplySatsKokpit(IReadOnlyList<CanGnssNodeSatellite> sats)
    {
        _lastSatsCount = sats.Count;
        GnssSatelliteRows.Clear();
        foreach (var s in sats.OrderByDescending(x => x.Used).ThenBy(x => x.System).ThenBy(x => x.Prn))
        {
            var onPlot = s.ElevDeg is not null && s.AzDeg is not null;
            var (x, y) = onPlot ? SkyPlotGeometry.Position(s.ElevDeg!.Value, s.AzDeg!.Value) : (0, 0);

            GnssSatelliteRows.Add(new GnssSatelliteRowVm
            {
                SystemBadge = CanGnssNodeTables.GnssSystemLetters[s.System],
                SystemName = CanGnssNodeTables.GnssSystemNames[s.System],
                Prn = s.Prn,
                ElevText = s.ElevDeg is { } e ? $"{e}°" : "—",
                AzText = s.AzDeg is { } a ? $"{a}°" : "—",
                ElevRaw = s.ElevDeg, AzRaw = s.AzDeg,
                Cn0 = s.Cn0,
                Used = s.Used,
                ColorBucket = Cn0Levels.BucketOf(s.Cn0),
                IsOnPlot = onPlot, PlotX = x, PlotY = y,
                BarHeight = Cn0ChartGeometry.BarHeight(s.Cn0),
            });
        }
    }

    [RelayCommand]
    private void CopyGnssDiagProtocol()
    {
        if (_lastDiag is null) return;
        var text =
            $"# Protokół odbioru GNSS — {InstanceName}\n" +
            $"Data: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}\n" +
            $"Węzeł: fw {FwVersionText}, build {BuildRevisionText}, UID {UidText}\n\n" +
            $"{GnssDiagText}\n\n" +
            $"Satelity (GET_SATS): {_lastSatsCount}\n\n" +
            (_lastGnssInfo is not null
                ? $"Łącze: {GnssCfgBaudText}, stan konfiguracji: {GnssCfgStateText}, wersja modułu: {GnssCfgVersionText}\n"
                : "");
        Clipboard.SetText(text);
    }

    #endregion

    #region Parametry (PARAMS_NV, LIST_PARAMS, CAL_LOCK)

    public ObservableCollection<ParamEditRowVm> Params { get; } = [];
    private readonly Dictionary<byte, ParamEditRowVm> _paramById = [];

    private void InitParams()
    {
        foreach (var p in CanGnssNodeParams.All)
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
        foreach (var p in CanGnssNodeParams.All)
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
        if (r.Opcode == (byte)CanGnssNodeReqOp.ReadParam && r.Status == StatusCode.Ok && r.Data.Length > 0 && _paramById.TryGetValue(r.Arg, out var row))
            row.ApplyDeviceValue(ParamCodec.Decode(row.Descriptor.Type, r.Data));
        else if (r.Opcode == (byte)CanGnssNodeReqOp.GetSats && r.Status == StatusCode.ErrNotReady)
            SatsText = "ERR_NOT_READY — węzeł nie ma jeszcze stanu nieba (GSV)";
    }

    /// <summary>LIST_PARAMS — wiersze, których węzeł jeszcze nie zgłasza (zestaw rośnie w E3/E4/E5), są przyciemnione zamiast ukryte.</summary>
    private void OnParamsList(object? sender, IReadOnlyDictionary<byte, (byte Type, byte Flags)> map)
    {
        foreach (var (id, row) in _paramById)
            row.IsListed = map.ContainsKey(id);
    }

    #endregion

    #region Czujniki (SENSORS, LIST_SENSORS, READ_SENSOR)

    public ObservableCollection<SensorRowVm> SensorRows { get; } = [];
    private readonly Dictionary<CanGnssNodeSensor, SensorRowVm> _sensorByKind = [];

    private void InitSensors()
    {
        foreach (var sensor in Enum.GetValues<CanGnssNodeSensor>())
        {
            var row = new SensorRowVm(CanGnssNodeTables.SensorNames[sensor], sensor, () => Client.ReadSensorAsync(sensor));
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

    private void OnSensorReadings(object? sender, (CanGnssNodeSensor Sensor, IReadOnlyList<CanGnssNodeSensorReading> Readings) e)
    {
        if (_sensorByKind.TryGetValue(e.Sensor, out var row))
            row.ApplyReadings(e.Readings.Select(r => (r.Quantity, r.Value, r.Unit, r.Status)).ToList());
    }

    #endregion

    #region Kalibracja (CAL_POINT, CAL_DATE)

    public ObservableCollection<CalPointChannelVm> CalibrationChannels { get; } = [];
    private readonly Dictionary<CanGnssNodeQuantity, CalPointChannelVm> _calByQuantity = [];
    private ParamEditRowVm? _calDateRow;

    [ObservableProperty] private double _vddaLiveValue;
    [ObservableProperty] private bool _vddaLiveValid;
    [ObservableProperty] private string _vddaVerifyReferenceText = "";

    partial void OnVddaLiveValueChanged(double value) => OnPropertyChanged(nameof(VddaVerifyText));
    partial void OnVddaLiveValidChanged(bool value) => OnPropertyChanged(nameof(VddaVerifyText));
    partial void OnVddaVerifyReferenceTextChanged(string value) => OnPropertyChanged(nameof(VddaVerifyText));

    /// <summary>Sprawdzenie krzyżowe VDDA wobec multimetru — bez CAL_POINT, bo VDDA nie jest torem z calibration_channels; kryterium ±1 % z tego zgłoszenia.</summary>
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
        foreach (var (quantity, (c0Id, c1Id)) in CanGnssNodeTables.CalibrationChannels)
        {
            if (!_paramById.TryGetValue(c0Id, out var c0Row) || !_paramById.TryGetValue(c1Id, out var c1Row)) continue;
            var info = CanGnssNodeTables.Quantities[quantity];
            // Progi z tego zgłoszenia: SPREAD > 20 mV (napięcie) / 200 µA (prąd) = "punkt niestabilny".
            // Kryteria weryfikacji: napięcie ±0,5 % ±20 mV, prąd ±2 % ±20 µA.
            var (relPct, absUnit, spreadThreshold) = quantity switch
            {
                CanGnssNodeQuantity.SupplyVoltage => (0.5, 0.02, 0.02),
                CanGnssNodeQuantity.SupplyCurrent => (2.0, 0.00002, 0.0002),
                _ => (0.0, 0.0, (double?)0),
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

    private void OnCalPointResult(object? sender, (CanGnssNodeQuantity Quantity, StatusCode Status, CalPointResult Result) e)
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
        SelfTestText = "autotest w toku...";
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

    private void OnTime(object? sender, CanGnssNodeRtcTime t) =>
        DeviceTimeText = $"{t.Year:D4}-{t.Month:D2}-{t.Day:D2} {t.Hour:D2}:{t.Minute:D2}:{t.Second:D2} UTC";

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

        // CONFIG_CHANGED na parametrze GNSS (0x12-0x1F): GET_GNSS_INFO odświeża maski CFG_OK/CFG_UNSUPPORTED/
        // CFG_FAILED, które zmiana mogła przesunąć (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md §5).
        if (code == nameof(CanGnssNodeEventCode.ConfigChanged) && e.Data.Length >= 1 && e.Data[0] is >= 0x12 and <= 0x1F && CanUseGnssDiag)
            _ = Client.GetGnssInfoAsync();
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
        // event_payloads: [0]SYS [1]ERR — te same bitmapy co GET_STATUS, w chwili narastającego zbocza ERR.CRITICAL.
        nameof(CanGnssNodeEventCode.CriticalAlarm) when data.Length >= 2 =>
            $"BŁĄD KRYTYCZNY — SYS: {DescribeFlagsBitmap(Enum.GetValues<DeviceSysFlags>(), f => f != DeviceSysFlags.None && (data[0] & (byte)f) != 0, DescribeSysFlag)}, " +
            $"ERR: {DescribeFlagsBitmap(Enum.GetValues<DeviceErrFlags>(), f => f != DeviceErrFlags.None && (data[1] & (byte)f) != 0, DescribeErrFlag)}",
        nameof(CanGnssNodeEventCode.CriticalAlarm) => "BŁĄD KRYTYCZNY",
        // event_payloads.ADDR_CONFLICT: [0]NODE — adres, pod którym wykryto drugi węzeł.
        nameof(CanGnssNodeEventCode.AddrConflict) when data.Length >= 1 =>
            $"KONFLIKT ADRESÓW — inny węzeł pod adresem 0x{data[0]:X2}. Telemetria wstrzymana, komendy nadal obsługiwane.",
        nameof(CanGnssNodeEventCode.AddrConflict) => "KONFLIKT ADRESÓW",
        // event_payloads.CONFIG_CHANGED: [0]PARAM_ID [1]SOURCE
        nameof(CanGnssNodeEventCode.ConfigChanged) when data.Length >= 2 =>
            $"Zmieniono parametr {DescribeParamName(data[0])} — źródło: {DescribeConfigSource(data[1])}",
        nameof(CanGnssNodeEventCode.ConfigChanged) => "Zmieniono parametr",
        _ => "",
    };

    private static string DescribeFlagsBitmap<TFlag>(TFlag[] values, Func<TFlag, bool> isSet, Func<TFlag, string> describe) where TFlag : struct, Enum
    {
        var set = values.Where(isSet).Select(f => f.ToString()).ToList();
        return set.Count == 0 ? "brak" : string.Join(" + ", set);
    }

    private static string DescribeParamName(byte id) =>
        CanGnssNodeParams.All.FirstOrDefault(p => p.Id == id) is { } p ? p.Name : $"0x{id:X2}";

    private static string DescribeConfigSource(byte source) => Enum.IsDefined(typeof(CanGnssNodeConfigSource), source)
        ? ((CanGnssNodeConfigSource)source).ToString().ToUpperInvariant()
        : $"0x{source:X2}";

    #endregion

    public void Dispose()
    {
        _diagTimer.Stop();
        Client.Dispose();
    }
}
