using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Modules.CanGnssNode.Protocol;

/// <summary>
/// Warstwa urządzenia dla węzła nawigacyjnego, odwzorowana z CanGnssNode/protocol/device.yaml (profil 2).
///
/// Warstwa uniwersalna (układ 29-bitowego identyfikatora, FUNC, kody statusu, ramkowanie STREAM,
/// GET_STATUS, GET_COUNTERS) znajduje się w CanSensorHub.Core.Protocol i jest wspólna dla wszystkich
/// węzłów. Tutaj opisane są wyłącznie elementy specyficzne: kanały telemetrii (pozycja/orientacja/
/// zasilanie), czujniki własne i komendy GNSS (READ_FIX, GET_GNSS_TIME, GET_SKY, GNSS_RESTART).
///
/// Etap 2a (CAPABILITIES E1 = 0x00020119) pokrył telemetrię, zdarzenia uniwersalne podstawowe i komendy
/// GNSS własne. Obraz E2 (zgłoszenie 2026-12-13-CanGnssNode-obraz-E2.md; CAPABILITIES = 0x000237FF) dodaje
/// SENSORS, PARAMS_NV, TIME_SYNC, LIST_PARAMS, LIST_CHANNELS, SELF_TEST, CAL_LOCK, ADDR_CONFLICT_DETECT,
/// STATUS_EXT — stąd tutaj: parametry, LIST_PARAMS/LIST_CHANNELS, LIST_SENSORS/READ_SENSOR,
/// GET_STATUS_EXT, SELF_TEST, i nowe zdarzenia (CONFIG_CHANGED/CRITICAL_ALARM/ADDR_CONFLICT). Ten port
/// (zgłoszenie 2026-12-13-CanGnssNode-kalibracja-torow.md) dodaje CAL_POINT — komenda powszechnej
/// praktyki 0x23 wspólna dla całej rodziny od rewizji 2.2 CanBusCommon (ADR 0010), zastępująca
/// wcześniejszy pomysł na numer urządzeniowy 0x85. CAL_DATE jest parametrem uniwersalnym 0x0D (nie
/// własnym 0x38, jak zakładał pierwotny szkic obu zgłoszeń przed przyjęciem rewizji 2.2). TIME_SOURCE
/// (bit 20) jest już zgłaszane przez obraz tego portu, ale obsługa hosta-jako-źródła-czasu (SET_TIME_SYNC
/// ARG=0xFE) zostaje poza zakresem — patrz osobne, wciąż otwarte zgłoszenie o Hubie jako źródle czasu.
/// IMU/zdarzenia własne 0x80-0x85 dochodzą dopiero w E4 — poza zakresem. Build 5 (zgłoszenie
/// 2026-12-14-CanGnssNode-diagnostyka-gnss.md, commit 0f620f3) dodaje diagnostykę i konfigurację
/// odbiornika Quectel L76-L: GET_GNSS_DIAG/GET_SATS/GET_GNSS_INFO (0x86-0x88, device-specific, bez
/// nowego bitu CAPABILITIES — CAPABILITIES pozostaje 0x004237FF) i parametry GNSS_* 0x12/0x13/0x15/0x16/
/// 0x1A-0x1F. Zakładka "Diagnostyka GNSS" (wykres nieba, wykres C/N0, panele wskaźników) czeka na wybór
/// makiety GUI — tu wdrożona jest wyłącznie warstwa protokołu i surowy podgląd tekstowy w zakładce GNSS.
/// Build 6/app-v0.4 build 7 (aktualizacja zgłoszenia o diagnostyce GNSS, 2026-12-15): tryb „sam na
/// magistrali” (ADR 0013 CanBusCommon) i przejście na rewizję 2.3 CanBusCommon — oba firmware-only/
/// dokumentacyjne, bez wpływu na format diagnostyki, parametry ani CAPABILITIES (nadal 0x004237FF).
/// </summary>
public static class CanGnssNodeNodes
{
    public const byte Broadcast = 0xFF;
    public const byte Unconfigured = 0x00;
    /// <summary>Node range reserved for CanGnssNode instances is 0x20-0x2F (param NODE_ID); this is the factory default.</summary>
    public const byte Default = 0x20;
}

/// <summary>
/// Generacja protokołu, względem której zweryfikowano ten port — odwzorowanie sekcji <c>info:</c>
/// z CanGnssNode/protocol/device.yaml. Patrz MpswpInfo dla pełnego uzasadnienia tego wzorca: to zapis
/// stanu w chwili pisania kodu, nie "minimalna obsługiwana wersja" — MpswpDeviceViewModel-owy odpowiednik
/// tutaj porównuje to z każdym GET_INFO i zgłasza niezgodność.
/// </summary>
public static class CanGnssNodeInfo
{
    public const byte FwVersionMajor = 0;
    public const byte FwVersionMinor = 4;
    public const byte HwVersionMajor = 1;
    public const byte HwVersionMinor = 0;
    public const ushort BuildRevision = 7;

    /// <summary>Najniższy build, który zgłasza GET_GNSS_DIAG/GET_SATS/GET_GNSS_INFO (0x86-0x88) — brak osobnego bitu CAPABILITIES dla tej funkcji (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md), więc bramkowanie idzie po BuildRevision z GET_INFO zamiast po Supports(...).</summary>
    public const ushort GnssDiagMinBuild = 5;

    /// <summary>Wersja układu 29-bitowego identyfikatora.</summary>
    public const byte ProtocolVersion = 1;

    /// <summary>DEVICE_TYPE z rejestru typów urządzeń warstwy wspólnej.</summary>
    public const ushort DeviceType = 0x0003;

    /// <summary>Profil protokołu, w którym pracuje ten port.</summary>
    public const byte ProfileVersion = 2;

    /// <summary>Adres, na którym odpowiada bootloader. Wkompilowany w jego obraz, niezależny od NODE_ID aplikacji.</summary>
    public const byte BootloaderNode = 0x20;
}

/// <summary>Bajt BUILD_FLAGS ramki identyfikacyjnej.</summary>
[Flags]
public enum CanGnssNodeInfoBuildFlags : byte
{
    None = 0,
    Debug = 1 << 0,
}

/// <summary>
/// Kanały telemetrii (OBJ przy FUNC=TELEMETRY, ARG przy READ_AVG) — identyfikatory wielkości z
/// registry/quantities.yaml warstwy wspólnej. Kolejność jak w device.yaml's telemetry_channels.
/// </summary>
public enum CanGnssNodeChannel : byte
{
    McuTemp = 0x0A,
    Vdda = 0x0B,
    SupplyVoltage = 0x12,
    SupplyCurrent = 0x13,
    Latitude = 0x50,
    Longitude = 0x51,
    Altitude = 0x52,
    Speed = 0x53,
    Course = 0x54,
    Satellites = 0x55,
    Hdop = 0x56,
    FixType = 0x57,
    Pitch = 0x66,
    Roll = 0x67,
    HeadingMag = 0x68,
    MotionState = 0x69,
}

/// <summary>
/// <paramref name="DisplayScale"/>/<paramref name="DisplayUnit"/> let the dashboard tile show a value in a
/// more natural unit than the wire unit (e.g. SUPPLY_CURRENT arrives in A but is shown in mA — at 1 µA
/// resolution, "0,02 A" throws away all the resolution a glance at the tile needs) without changing what
/// <see cref="Scale"/> means for raw-to-physical decoding. <paramref name="ValueNames"/> renders an
/// integer-valued quantity (FIX_TYPE, MOTION_STATE) as a name instead of a bare number.
/// </summary>
public sealed record ChannelInfo(string Label, string Unit, double Scale, string Description,
    double DisplayScale = 1.0, string? DisplayUnit = null, IReadOnlyDictionary<int, string>? ValueNames = null)
{
    /// <summary>Decimal places derived from the quantity's own resolution (its Scale) rather than a fixed guess — a 1e-7 deg channel needs 7 places, a whole-count one needs 0.</summary>
    public int DecimalPlaces => Scale >= 1.0 ? 0 : (int)Math.Ceiling(-Math.Log10(Scale));

    public string EffectiveUnit => DisplayUnit ?? Unit;
}

/// <summary>Czujniki własne węzła (OBJ przy EVENT SENSOR_FAULT/SENSOR_BACK; pozycyjne bitmapy GET_STATUS PRESENT/FAULT).</summary>
public enum CanGnssNodeSensor : byte
{
    SupplyMon = 0x11,
    Mcu = 0x0C,
    Gnss = 0x20,
    Fxos8700Cq = 0x21,
    Orientation = 0x23,
}

public enum CanGnssNodeReqOp : byte
{
    // --- warstwa uniwersalna (CanBusCommon/protocol/common.yaml) ---
    Ping = 0x00,
    GetInfo = 0x01,
    ReadAvg = 0x02,
    ReadSensor = 0x03,
    ReadParam = 0x04,
    WriteParam = 0x05,
    ListSensors = 0x06,
    SaveConfig = 0x07,
    LoadDefaults = 0x08,
    GetTime = 0x09,
    SetTime = 0x0A,
    GetStatus = 0x0B,
    Reset = 0x0C,
    EnterBootloader = 0x0D,
    GetCapabilities = 0x12,
    ListParams = 0x13,
    ListChannels = 0x14,
    GetCounters = 0x16,
    /// <summary>Common practice (0x20-0x7F), nie uniwersalna (0x00-0x1F) — patrz common.yaml's common_practice_opcodes.</summary>
    GetStatusExt = 0x20,
    SelfTest = 0x21,
    ClearCounters = 0x22,
    /// <summary>Od rewizji 2.2 CanBusCommon (ADR 0010) — kalibracja dwupunktowa toru, liczona w węźle.</summary>
    CalPoint = 0x23,

    // --- komendy własne węzła (device.yaml's device_opcodes, zakres 0x80..0xFF) ---
    ReadFix = 0x80,
    GetGnssTime = 0x81,
    GetSky = 0x82,
    GnssRestart = 0x83,
    /// <summary>Od build 5 (ADR 0008 węzła) — diagnostyka odbiornika, 48 B. Opcode 0x85 pozostaje wolny (dawny CAL_POINT build 3).</summary>
    GetGnssDiag = 0x86,
    /// <summary>Od build 5 — satelity z GSV, rekordy 6 B. Bez stanu nieba: ERR_NOT_READY.</summary>
    GetSats = 0x87,
    /// <summary>Od build 5 — łącze i konfiguracja odbiornika, 40 B.</summary>
    GetGnssInfo = 0x88,
}

/// <summary>Zdarzenia dekodowane do obrazu E2 — podzbiór warstwy uniwersalnej, który ten obraz faktycznie nadaje. Zdarzenia własne 0x80-0x85 (fix/sytuacja/wstrząs/spadek/przechył) dochodzą z E4-E5.</summary>
public enum CanGnssNodeEventCode : byte
{
    Boot = 0x01,
    CriticalAlarm = 0x09,
    SensorFault = 0x04,
    SensorBack = 0x05,
    BusRecovered = 0x06,
    Heartbeat = 0x07,
    AddrConflict = 0x0D,
    ConfigChanged = 0x0E,
}

/// <summary>event_payloads.CONFIG_CHANGED.SOURCE — skąd przyszła zmiana parametru (warstwa uniwersalna, wspólne dla każdego węzła).</summary>
public enum CanGnssNodeConfigSource : byte
{
    Can = 0,
    Local = 1,
    Auto = 2,
}

/// <summary>
/// Wielkości dostępne przez READ_SENSOR — unia kanałów telemetrii (GNSS zgłasza te same wielkości co
/// nadaje w telemetrii, ORIENTATION też) z device.yaml's <c>quantities:</c> (ACCEL_X/Y/Z, MAG_X/Y/Z —
/// FXOS8700CQ, poza kanałami telemetrii). Osobny enum od <see cref="CanGnssNodeChannel"/>, mimo
/// pokrywających się wartości liczbowych — ten sam wzorzec co MpswpQuantity/MpswpChannel w MPSWP.
/// </summary>
public enum CanGnssNodeQuantity : byte
{
    McuTemp = 0x0A,
    Vdda = 0x0B,
    SupplyVoltage = 0x12,
    SupplyCurrent = 0x13,
    Latitude = 0x50,
    Longitude = 0x51,
    Altitude = 0x52,
    Speed = 0x53,
    Course = 0x54,
    Satellites = 0x55,
    Hdop = 0x56,
    FixType = 0x57,
    AccelX = 0x60,
    AccelY = 0x61,
    AccelZ = 0x62,
    MagX = 0x63,
    MagY = 0x64,
    MagZ = 0x65,
    Pitch = 0x66,
    Roll = 0x67,
    HeadingMag = 0x68,
    MotionState = 0x69,
}

public sealed record QuantityInfo(string Label, string Unit, double Scale);

public static class CanGnssNodeEventSource
{
    public const byte System = 0x00;
}

/// <summary>Typ rozwiązania GNSS (wielkość FIX_TYPE i bajt FIX_TYPE w READ_FIX).</summary>
public enum CanGnssNodeFixType : byte
{
    None = 0,
    Fix2D = 1,
    Fix3D = 2,
    Dgps = 3,
    RtkFix = 4,
    RtkFloat = 5,
}

/// <summary>Stan ruchu węzła (wielkość MOTION_STATE i pole OLD/NEW zdarzenia SITUATION_CHANGED w Etapie 2b).</summary>
public enum CanGnssNodeMotionState : byte
{
    Unknown = 0,
    Static = 1,
    Handling = 2,
    Moving = 3,
}

/// <summary>Typ restartu odbiornika GNSS (GNSS_RESTART, drugi bajt danych, po guard 0xC5).</summary>
public enum CanGnssNodeGnssRestartKind : byte
{
    Hot = 1,
    Warm = 2,
    Cold = 3,
    FullCold = 4,
}

/// <summary>GET_SATS's SYS field bits 0-3 (device.yaml's device_opcodes.GET_SATS).</summary>
public enum CanGnssNodeGnssSystem : byte
{
    Unknown = 0,
    Gps = 1,
    Glonass = 2,
    Galileo = 3,
    Bds = 4,
    Qzss = 5,
    Sbas = 6,
}

public static class CanGnssNodeTables
{
    public static readonly IReadOnlyDictionary<int, string> GnssBaudNames = new Dictionary<int, string>
    {
        [0] = "9600", [1] = "19200", [2] = "38400", [3] = "57600", [4] = "115200",
    };

    public static readonly IReadOnlyDictionary<CanGnssNodeGnssSystem, string> GnssSystemLetters = new Dictionary<CanGnssNodeGnssSystem, string>
    {
        [CanGnssNodeGnssSystem.Gps] = "G", [CanGnssNodeGnssSystem.Glonass] = "R", [CanGnssNodeGnssSystem.Galileo] = "E",
        [CanGnssNodeGnssSystem.Bds] = "C", [CanGnssNodeGnssSystem.Qzss] = "J", [CanGnssNodeGnssSystem.Sbas] = "S",
        [CanGnssNodeGnssSystem.Unknown] = "?",
    };

    public static readonly IReadOnlyDictionary<CanGnssNodeGnssSystem, string> GnssSystemNames = new Dictionary<CanGnssNodeGnssSystem, string>
    {
        [CanGnssNodeGnssSystem.Gps] = "GPS", [CanGnssNodeGnssSystem.Glonass] = "GLONASS", [CanGnssNodeGnssSystem.Galileo] = "Galileo",
        [CanGnssNodeGnssSystem.Bds] = "BDS", [CanGnssNodeGnssSystem.Qzss] = "QZSS", [CanGnssNodeGnssSystem.Sbas] = "SBAS",
        [CanGnssNodeGnssSystem.Unknown] = "nieznany",
    };

    /// <summary>GET_GNSS_INFO's CFG_OK/CFG_UNSUPPORTED/CFG_FAILED bit layout (device.yaml's device_opcodes.GET_GNSS_INFO).</summary>
    public static readonly IReadOnlyList<(int Bit, string Label)> GnssCfgBits =
    [
        (0, "PMTK251 — prędkość"), (1, "PMTK314 — zdania"), (2, "PMTK353 — konstelacje"), (3, "PMTK352 — QZSS"),
        (4, "PMTK313 — SBAS"), (5, "PMTK886 — tryb nawigacji"), (6, "PMTK286 — AIC"), (7, "PMTK386 — próg statyczny"),
        (8, "PMTK285 — PPS"), (9, "PMTK311 — maska elewacji"), (10, "PQJAM — wykrywanie zakłóceń"),
        (11, "PMTK869 — zapytanie EASY"), (12, "PMTK605 — zapytanie wersji"),
    ];


    public static readonly IReadOnlyDictionary<CanGnssNodeChannel, ChannelInfo> Channels = new Dictionary<CanGnssNodeChannel, ChannelInfo>
    {
        [CanGnssNodeChannel.McuTemp] = new("Temp. MCU", "°C", 0.01, "Temperatura złącza MCU"),
        [CanGnssNodeChannel.Vdda] = new("VDDA", "V", 0.001, "Napięcie zasilania analogowego"),
        [CanGnssNodeChannel.SupplyVoltage] = new("Napięcie zasilania", "V", 0.001, "VIN_SENSE"),
        [CanGnssNodeChannel.SupplyCurrent] = new("Prąd zasilania", "A", 0.000001, "INA186 — od E2 flaga CLAMPED = nasycenie wzmacniacza (było błędnie RANGE_WARN w E1)",
            DisplayScale: 1000.0, DisplayUnit: "mA"),
        [CanGnssNodeChannel.Latitude] = new("Szerokość geogr.", "deg", 0.0000001, "WGS84, dodatnia = północ"),
        [CanGnssNodeChannel.Longitude] = new("Długość geogr.", "deg", 0.0000001, "WGS84, dodatnia = wschód"),
        [CanGnssNodeChannel.Altitude] = new("Wysokość (elipsoida)", "m", 0.01, "Nad elipsoidą WGS84 — od E2 (E1 podawał wysokość nad geoidą)"),
        [CanGnssNodeChannel.Speed] = new("Prędkość", "m/s", 0.01, "Względem ziemi"),
        [CanGnssNodeChannel.Course] = new("Kurs", "deg", 0.01, "Kurs nad ziemią (0..360)"),
        [CanGnssNodeChannel.Satellites] = new("Satelity", "-", 1.0, "Użyte w rozwiązaniu"),
        [CanGnssNodeChannel.Hdop] = new("HDOP", "-", 0.01, "Horizontal dilution of precision"),
        [CanGnssNodeChannel.FixType] = new("Typ rozwiązania", "-", 1.0, "0=brak,1=2D,2=3D,3=DGPS,4=RTK fix,5=RTK float",
            ValueNames: FixTypeNames),
        [CanGnssNodeChannel.Pitch] = new("Pochylenie", "deg", 0.01, "Względem poziomu (-90..90) — etap 2b"),
        [CanGnssNodeChannel.Roll] = new("Przechylenie", "deg", 0.01, "Względem poziomu (-180..180) — etap 2b"),
        [CanGnssNodeChannel.HeadingMag] = new("Kurs magnetyczny", "deg", 0.01, "Bez deklinacji (0..360) — etap 2b"),
        [CanGnssNodeChannel.MotionState] = new("Stan ruchu", "-", 1.0, "0=nieznany,1=spoczynek,2=przenoszenie,3=jazda — etap 2b",
            ValueNames: MotionStateNames),
    };

    private static readonly IReadOnlyDictionary<int, string> FixTypeNames = new Dictionary<int, string>
    {
        [(int)CanGnssNodeFixType.None] = "brak", [(int)CanGnssNodeFixType.Fix2D] = "2D", [(int)CanGnssNodeFixType.Fix3D] = "3D",
        [(int)CanGnssNodeFixType.Dgps] = "DGPS", [(int)CanGnssNodeFixType.RtkFix] = "RTK fix", [(int)CanGnssNodeFixType.RtkFloat] = "RTK float",
    };

    private static readonly IReadOnlyDictionary<int, string> MotionStateNames = new Dictionary<int, string>
    {
        [(int)CanGnssNodeMotionState.Unknown] = "nieznany", [(int)CanGnssNodeMotionState.Static] = "spoczynek",
        [(int)CanGnssNodeMotionState.Handling] = "przenoszenie", [(int)CanGnssNodeMotionState.Moving] = "jazda",
    };

    public static readonly IReadOnlyDictionary<CanGnssNodeSensor, string> SensorNames = new Dictionary<CanGnssNodeSensor, string>
    {
        [CanGnssNodeSensor.SupplyMon] = "SUPPLY_MON (dzielnik Vin + INA186)",
        [CanGnssNodeSensor.Mcu] = "MCU (ADC wewnętrzny)",
        [CanGnssNodeSensor.Gnss] = "GNSS (Quectel L76-L)",
        [CanGnssNodeSensor.Fxos8700Cq] = "FXOS8700CQ (akcel. + magnetometr)",
        [CanGnssNodeSensor.Orientation] = "ORIENTATION (wyliczenie w firmware)",
    };

    /// <summary>Bit order of the GET_STATUS PRESENT/FAULT bitmaps — positional, matches device.yaml's <c>sensors:</c> list.</summary>
    public static readonly IReadOnlyList<CanGnssNodeSensor> SensorBitOrder =
    [
        CanGnssNodeSensor.Gnss, CanGnssNodeSensor.Fxos8700Cq, CanGnssNodeSensor.Orientation,
        CanGnssNodeSensor.SupplyMon, CanGnssNodeSensor.Mcu,
    ];

    public static readonly IReadOnlyDictionary<CanGnssNodeQuantity, QuantityInfo> Quantities = new Dictionary<CanGnssNodeQuantity, QuantityInfo>
    {
        [CanGnssNodeQuantity.McuTemp] = new("Temp. MCU", "°C", 0.01),
        [CanGnssNodeQuantity.Vdda] = new("VDDA", "V", 0.001),
        [CanGnssNodeQuantity.SupplyVoltage] = new("Napięcie zasilania", "V", 0.001),
        [CanGnssNodeQuantity.SupplyCurrent] = new("Prąd zasilania", "A", 0.000001),
        [CanGnssNodeQuantity.Latitude] = new("Szerokość geogr.", "deg", 0.0000001),
        [CanGnssNodeQuantity.Longitude] = new("Długość geogr.", "deg", 0.0000001),
        [CanGnssNodeQuantity.Altitude] = new("Wysokość (elipsoida)", "m", 0.01),
        [CanGnssNodeQuantity.Speed] = new("Prędkość", "m/s", 0.01),
        [CanGnssNodeQuantity.Course] = new("Kurs", "deg", 0.01),
        [CanGnssNodeQuantity.Satellites] = new("Satelity", "-", 1.0),
        [CanGnssNodeQuantity.Hdop] = new("HDOP", "-", 0.01),
        [CanGnssNodeQuantity.FixType] = new("Typ rozwiązania", "-", 1.0),
        [CanGnssNodeQuantity.AccelX] = new("Przyspieszenie X", "m/s²", 0.001),
        [CanGnssNodeQuantity.AccelY] = new("Przyspieszenie Y", "m/s²", 0.001),
        [CanGnssNodeQuantity.AccelZ] = new("Przyspieszenie Z", "m/s²", 0.001),
        [CanGnssNodeQuantity.MagX] = new("Pole magn. X", "µT", 0.01),
        [CanGnssNodeQuantity.MagY] = new("Pole magn. Y", "µT", 0.01),
        [CanGnssNodeQuantity.MagZ] = new("Pole magn. Z", "µT", 0.01),
        [CanGnssNodeQuantity.Pitch] = new("Pochylenie", "deg", 0.01),
        [CanGnssNodeQuantity.Roll] = new("Przechylenie", "deg", 0.01),
        [CanGnssNodeQuantity.HeadingMag] = new("Kurs magnetyczny", "deg", 0.01),
        [CanGnssNodeQuantity.MotionState] = new("Stan ruchu", "-", 1.0),
    };

    /// <summary>Które wielkości dany czujnik zgłasza przez READ_SENSOR — device.yaml's <c>sensors:</c>/<c>quantities:</c>. ORIENTATION jest "nieobecny" w E2 (brak FXOS do policzenia orientacji), więc jego READ_SENSOR zwraca ERR_SENSOR_ABSENT mimo zadeklarowanych wielkości.</summary>
    public static readonly IReadOnlyDictionary<CanGnssNodeSensor, IReadOnlyList<CanGnssNodeQuantity>> SensorProvides = new Dictionary<CanGnssNodeSensor, IReadOnlyList<CanGnssNodeQuantity>>
    {
        [CanGnssNodeSensor.Gnss] = [CanGnssNodeQuantity.Latitude, CanGnssNodeQuantity.Longitude, CanGnssNodeQuantity.Altitude,
            CanGnssNodeQuantity.Speed, CanGnssNodeQuantity.Course, CanGnssNodeQuantity.Satellites, CanGnssNodeQuantity.Hdop, CanGnssNodeQuantity.FixType],
        [CanGnssNodeSensor.Fxos8700Cq] = [CanGnssNodeQuantity.AccelX, CanGnssNodeQuantity.AccelY, CanGnssNodeQuantity.AccelZ,
            CanGnssNodeQuantity.MagX, CanGnssNodeQuantity.MagY, CanGnssNodeQuantity.MagZ],
        [CanGnssNodeSensor.Orientation] = [CanGnssNodeQuantity.Pitch, CanGnssNodeQuantity.Roll, CanGnssNodeQuantity.HeadingMag, CanGnssNodeQuantity.MotionState],
        [CanGnssNodeSensor.SupplyMon] = [CanGnssNodeQuantity.SupplyVoltage, CanGnssNodeQuantity.SupplyCurrent],
        [CanGnssNodeSensor.Mcu] = [CanGnssNodeQuantity.McuTemp, CanGnssNodeQuantity.Vdda],
    };

    /// <summary>Tory kalibrowane CAL_POINT (device.yaml's <c>calibration_channels</c>): wielkość -> (id C0, id C1) w <see cref="CanGnssNodeParams"/>.</summary>
    public static readonly IReadOnlyDictionary<CanGnssNodeQuantity, (byte C0, byte C1)> CalibrationChannels = new Dictionary<CanGnssNodeQuantity, (byte, byte)>
    {
        [CanGnssNodeQuantity.SupplyVoltage] = (0x34, 0x35),
        [CanGnssNodeQuantity.SupplyCurrent] = (0x36, 0x37),
    };
}

/// <summary>Canonical UPPER_SNAKE names (matching device.yaml/quantities registry) used as live-value-store keys.</summary>
public static class CanGnssNodeNames
{
    public static string Of(CanGnssNodeChannel c) => c switch
    {
        CanGnssNodeChannel.McuTemp => "MCU_TEMP",
        CanGnssNodeChannel.Vdda => "VDDA",
        CanGnssNodeChannel.SupplyVoltage => "SUPPLY_VOLTAGE",
        CanGnssNodeChannel.SupplyCurrent => "SUPPLY_CURRENT",
        CanGnssNodeChannel.Latitude => "LATITUDE",
        CanGnssNodeChannel.Longitude => "LONGITUDE",
        CanGnssNodeChannel.Altitude => "ALTITUDE",
        CanGnssNodeChannel.Speed => "SPEED",
        CanGnssNodeChannel.Course => "COURSE",
        CanGnssNodeChannel.Satellites => "SATELLITES",
        CanGnssNodeChannel.Hdop => "HDOP",
        CanGnssNodeChannel.FixType => "FIX_TYPE",
        CanGnssNodeChannel.Pitch => "PITCH",
        CanGnssNodeChannel.Roll => "ROLL",
        CanGnssNodeChannel.HeadingMag => "HEADING_MAG",
        CanGnssNodeChannel.MotionState => "MOTION_STATE",
        _ => c.ToString(),
    };

    public static string Of(CanGnssNodeSensor s) => s switch
    {
        CanGnssNodeSensor.SupplyMon => "SUPPLY_MON",
        CanGnssNodeSensor.Mcu => "MCU",
        CanGnssNodeSensor.Gnss => "GNSS",
        CanGnssNodeSensor.Fxos8700Cq => "FXOS8700CQ",
        CanGnssNodeSensor.Orientation => "ORIENTATION",
        _ => s.ToString(),
    };

    public static string Of(CanGnssNodeQuantity q) => q switch
    {
        CanGnssNodeQuantity.McuTemp => "MCU_TEMP",
        CanGnssNodeQuantity.Vdda => "VDDA",
        CanGnssNodeQuantity.SupplyVoltage => "SUPPLY_VOLTAGE",
        CanGnssNodeQuantity.SupplyCurrent => "SUPPLY_CURRENT",
        CanGnssNodeQuantity.Latitude => "LATITUDE",
        CanGnssNodeQuantity.Longitude => "LONGITUDE",
        CanGnssNodeQuantity.Altitude => "ALTITUDE",
        CanGnssNodeQuantity.Speed => "SPEED",
        CanGnssNodeQuantity.Course => "COURSE",
        CanGnssNodeQuantity.Satellites => "SATELLITES",
        CanGnssNodeQuantity.Hdop => "HDOP",
        CanGnssNodeQuantity.FixType => "FIX_TYPE",
        CanGnssNodeQuantity.AccelX => "ACCEL_X",
        CanGnssNodeQuantity.AccelY => "ACCEL_Y",
        CanGnssNodeQuantity.AccelZ => "ACCEL_Z",
        CanGnssNodeQuantity.MagX => "MAG_X",
        CanGnssNodeQuantity.MagY => "MAG_Y",
        CanGnssNodeQuantity.MagZ => "MAG_Z",
        CanGnssNodeQuantity.Pitch => "PITCH",
        CanGnssNodeQuantity.Roll => "ROLL",
        CanGnssNodeQuantity.HeadingMag => "HEADING_MAG",
        CanGnssNodeQuantity.MotionState => "MOTION_STATE",
        _ => q.ToString(),
    };
}

/// <summary>
/// Zdolności docelowo deklarowane przez CanGnssNode w device.yaml. To "pełny cel" portu, nie to, co
/// aktualny obraz faktycznie zgłasza — widoki i odpytywanie gatują się na ŻYWEJ wartości
/// <see cref="CanGnssNodeDeviceInfo.Capabilities"/> (patrz CanGnssNodeDeviceViewModel), nie na tej stałej.
/// </summary>
public static class CanGnssNodeCapabilities
{
    public const uint Mask =
        (uint)(DeviceCapability.Telemetry
             | DeviceCapability.Sensors
             | DeviceCapability.ParamsNv
             | DeviceCapability.Rtc
             | DeviceCapability.Bootloader
             | DeviceCapability.TimeSync
             | DeviceCapability.ListParams
             | DeviceCapability.ListChannels
             | DeviceCapability.Counters
             | DeviceCapability.SelfTest
             | DeviceCapability.CalLock
             | DeviceCapability.AddrConflictDetect
             | DeviceCapability.StatusExt
             | DeviceCapability.Gnss
             | DeviceCapability.TimeSource
             | DeviceCapability.CalPoint);
}
