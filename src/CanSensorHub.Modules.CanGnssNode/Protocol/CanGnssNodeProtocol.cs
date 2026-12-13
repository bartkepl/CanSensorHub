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
/// Etap 2a (ten port): to, co obraz uruchomieniowy E1 faktycznie nadaje — telemetria, zdarzenia
/// uniwersalne (BOOT/HEARTBEAT/SENSOR_FAULT/SENSOR_BACK/BUS_RECOVERED), komendy warstwy uniwersalnej
/// ograniczone do tych, które E1 obsługuje (CAPABILITIES obrazu = 0x00020119: TELEMETRY, RTC,
/// BOOTLOADER, COUNTERS, GNSS — stąd brak READ_SENSOR/LIST_SENSORS/parametrów/LIST_PARAMS tutaj: węzeł
/// ich jeszcze nie zgłasza). Etap 2b (IMU, MAG_CAL, parametry, wzorzec czasu) dochodzi, gdy węzeł
/// zacznie zgłaszać odpowiednie bity CAPABILITIES — patrz
/// .local/zgloszenia/2026-12-13-CanGnssNode-obsluga-aplikacji.md.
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
    public const byte FwVersionMinor = 0;
    public const byte HwVersionMajor = 1;
    public const byte HwVersionMinor = 0;
    public const ushort BuildRevision = 1;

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
    // --- warstwa uniwersalna (CanBusCommon/protocol/common.yaml) — tylko to, co obraz E1 obsługuje ---
    Ping = 0x00,
    GetInfo = 0x01,
    ReadAvg = 0x02,
    GetTime = 0x09,
    SetTime = 0x0A,
    GetStatus = 0x0B,
    Reset = 0x0C,
    EnterBootloader = 0x0D,
    GetCapabilities = 0x12,
    GetCounters = 0x16,
    /// <summary>Common practice (0x20-0x7F), nie uniwersalna (0x00-0x1F) — patrz common.yaml's common_practice_opcodes.</summary>
    ClearCounters = 0x22,

    // --- komendy własne węzła (device.yaml's device_opcodes, zakres 0x80..0xFF) ---
    ReadFix = 0x80,
    GetGnssTime = 0x81,
    GetSky = 0x82,
    GnssRestart = 0x83,
}

/// <summary>Zdarzenia dekodowane w Etapie 2a — podzbiór warstwy uniwersalnej, który obraz E1 faktycznie nadaje.</summary>
public enum CanGnssNodeEventCode : byte
{
    Boot = 0x01,
    SensorFault = 0x04,
    SensorBack = 0x05,
    BusRecovered = 0x06,
    Heartbeat = 0x07,
}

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

public static class CanGnssNodeTables
{
    public static readonly IReadOnlyDictionary<CanGnssNodeChannel, ChannelInfo> Channels = new Dictionary<CanGnssNodeChannel, ChannelInfo>
    {
        [CanGnssNodeChannel.McuTemp] = new("Temp. MCU", "°C", 0.01, "Temperatura złącza MCU"),
        [CanGnssNodeChannel.Vdda] = new("VDDA", "V", 0.001, "Napięcie zasilania analogowego"),
        [CanGnssNodeChannel.SupplyVoltage] = new("Napięcie zasilania", "V", 0.001, "VIN_SENSE"),
        [CanGnssNodeChannel.SupplyCurrent] = new("Prąd zasilania", "A", 0.000001, "INA186 — RANGE_WARN = nasycenie wzmacniacza",
            DisplayScale: 1000.0, DisplayUnit: "mA"),
        [CanGnssNodeChannel.Latitude] = new("Szerokość geogr.", "deg", 0.0000001, "WGS84, dodatnia = północ"),
        [CanGnssNodeChannel.Longitude] = new("Długość geogr.", "deg", 0.0000001, "WGS84, dodatnia = wschód"),
        [CanGnssNodeChannel.Altitude] = new("Wysokość", "m", 0.01, "Nad elipsoidą WGS84"),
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
             | DeviceCapability.TimeSource);
}
