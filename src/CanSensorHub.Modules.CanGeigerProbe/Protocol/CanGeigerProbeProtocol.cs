using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Modules.CanGeigerProbe.Protocol;

/// <summary>
/// Warstwa urządzenia dla sondy radiometrycznej G-M, odwzorowana z CanGeigerProbe/protocol/device.yaml
/// (profil 2). Warstwa uniwersalna (identyfikator, FUNC, STREAM, GET_STATUS, GET_COUNTERS) jest w
/// CanSensorHub.Core.Protocol. Tutaj: kanały telemetrii (CPM/moc dawki/HV/zasilanie), czujniki, i komendy
/// własne generatora HV i toru zliczania.
///
/// Część A (zgłoszenie 2026-12-13-CanGeigerProbe-modul-etap2.md, zamknięte) pokryła to, co obraz E1
/// nadawał (CAPABILITIES = 0x00000119). Część B (zgłoszenie 2026-12-13-CanGeigerProbe-modul-czesc-B.md):
/// obraz app-v0.0-build5 (CAPABILITIES = 0x00002_7DD) doszedł o PARAMS_NV/LIST_PARAMS/LIST_CHANNELS/
/// CAL_LOCK (build 3) i STATUS_EXT/SELF_TEST (build 5). Ten port (zgłoszenie
/// 2026-12-13-CanGeigerProbe-czujniki-i-kalibracja.md): obraz app-v0.0-build7 (CAPABILITIES = 0x0000_27DF)
/// dodał SENSORS (LIST_SENSORS/READ_SENSOR) i CAL_POINT — komenda powszechnej praktyki 0x23 wspólna dla
/// całej rodziny od rewizji 2.2 CanBusCommon (ADR 0010), zastępująca wcześniejszy pomysł na numer
/// urządzeniowy. CAL_DATE jest teraz parametrem uniwersalnym 0x0D (nie własnym 0x38, jak zakładał
/// pierwotny szkic tego zgłoszenia przed przyjęciem rewizji 2.2). RESET_DOSE (0x80) jest wciąż celowo
/// pominięte (patrz Część A: dawka skumulowana nie ma sensu, dopóki generator HV nie działa — dochodzi
/// z RADIOMETRY, E4-E6). Kreator kalibracji pokrywa SUPPLY_VOLTAGE/SUPPLY_CURRENT (żywe już teraz) i
/// TUBE_HV (zadeklarowany w calibration_channels, ale praktycznie bezużyteczny do E4 — generator HV
/// jeszcze nie działa, więc CAL_POINT na tym torze zwróci najpewniej ERR_NOT_READY). Część C (widok
/// dozymetryczny, DOSE_ALARM/HV_FAULT, narzędzie charakterystyki plateau, symulator) zostaje otwarta do
/// RADIOMETRY. Build 8 (zgłoszenie 2026-12-14-CanGeigerProbe-obraz-build8.md) zaczyna faktycznie zgłaszać
/// TIME_SYNC i ADDR_CONFLICT_DETECT (obie były od początku w device.yaml, więc <see
/// cref="CanGeigerProbeCapabilities"/>.Mask i tutejsza obsługa już to pokrywały — zmienia się tylko
/// CAPABILITIES *zgłaszane przez obraz*, nie kod Huba) oraz stroi taktowanie magistrali CAN (ADR 0009,
/// bez wpływu na ramki). Build 9/app-v0.1 build 10-11 (zgłoszenie
/// 2026-12-15-CanGeigerProbe-obraz-build9.md): tryb „sam na magistrali” (ADR 0013 CanBusCommon, firmware-only,
/// bez wpływu na ramki ani CAPABILITIES) i przejście na rewizję 2.3 CanBusCommon (opisy pól, <c>base_hash</c> —
/// nie dotyczy kopii C#, patrz CHANGELOG CanBusCommon). Ramki, CAPABILITIES i parametry bez zmian.
/// </summary>
public static class CanGeigerProbeNodes
{
    public const byte Broadcast = 0xFF;
    public const byte Unconfigured = 0x00;
    /// <summary>Node range reserved for CanGeigerProbe instances is 0x30-0x3F (param NODE_ID); this is the factory default.</summary>
    public const byte Default = 0x30;
}

/// <summary>
/// Generacja protokołu, względem której zweryfikowano ten port — odwzorowanie sekcji <c>info:</c>
/// z CanGeigerProbe/protocol/device.yaml. Patrz MpswpInfo/CanGnssNodeInfo dla pełnego uzasadnienia tego
/// wzorca: zapis stanu w chwili pisania kodu, porównywany z każdym GET_INFO przez
/// CanGeigerProbeDeviceViewModel.
/// </summary>
public static class CanGeigerProbeInfo
{
    public const byte FwVersionMajor = 0;
    public const byte FwVersionMinor = 1;
    public const byte HwVersionMajor = 1;
    public const byte HwVersionMinor = 0;
    public const ushort BuildRevision = 11;

    public const byte ProtocolVersion = 1;
    public const ushort DeviceType = 0x0004;
    public const byte ProfileVersion = 2;
    public const byte BootloaderNode = 0x30;
}

[Flags]
public enum CanGeigerProbeInfoBuildFlags : byte
{
    None = 0,
    Debug = 1 << 0,
}

/// <summary>Kanały telemetrii — identyfikatory wielkości z registry/quantities.yaml. Kolejność jak w device.yaml's telemetry_channels.</summary>
public enum CanGeigerProbeChannel : byte
{
    McuTemp = 0x0A,
    Vdda = 0x0B,
    SupplyVoltage = 0x12,
    SupplyCurrent = 0x13,
    DoseRate = 0x40,
    Cpm = 0x41,
    DoseAcc = 0x42,
    TubeHv = 0x43,
}

public sealed record ChannelInfo(string Label, string Unit, double Scale, string Description,
    double DisplayScale = 1.0, string? DisplayUnit = null)
{
    /// <summary>Decimal places derived from the quantity's own resolution (its Scale) rather than a fixed guess.</summary>
    public int DecimalPlaces => Scale >= 1.0 ? 0 : (int)Math.Ceiling(-Math.Log10(Scale));

    public string EffectiveUnit => DisplayUnit ?? Unit;
}

/// <summary>Czujniki własne węzła (OBJ przy EVENT SENSOR_FAULT/SENSOR_BACK; pozycyjne bitmapy GET_STATUS PRESENT/FAULT).</summary>
public enum CanGeigerProbeSensor : byte
{
    SupplyMon = 0x11,
    Mcu = 0x0C,
    GmTube = 0x30,
    HvMonitor = 0x31,
}

public enum CanGeigerProbeReqOp : byte
{
    // --- warstwa uniwersalna (CanBusCommon/protocol/common.yaml) — tylko to, co obraz E1 obsługuje ---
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
    /// <summary>Common practice (0x20-0x7F), nie uniwersalna — patrz common.yaml's common_practice_opcodes.</summary>
    GetStatusExt = 0x20,
    SelfTest = 0x21,
    ClearCounters = 0x22,
    /// <summary>Od rewizji 2.2 CanBusCommon (ADR 0010) — kalibracja dwupunktowa toru, liczona w węźle.</summary>
    CalPoint = 0x23,

    // --- komendy własne węzła (device.yaml's device_opcodes, zakres 0x80..0xFF) ---
    // RESET_DOSE (0x80) celowo pominięte — patrz komentarz klasy.
    ReadRawCounts = 0x81,
    GetHvStatus = 0x82,
}

/// <summary>
/// Zdarzenia dekodowane do tej części — podzbiór warstwy uniwersalnej, który obraz build 5 faktycznie
/// nadaje. DOSE_ALARM/HV_FAULT (własne, 0x80-0x81) dochodzą z RADIOMETRY (E4-E6).
/// </summary>
public enum CanGeigerProbeEventCode : byte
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

public static class CanGeigerProbeEventSource
{
    public const byte System = 0x00;
}

/// <summary>
/// Wielkości dostępne przez READ_SENSOR — podzbiór kanałów telemetrii, który czujniki faktycznie
/// udostępniają na żądanie (device.yaml's <c>sensors:</c>): CPM/DOSE_RATE/DOSE_ACC (GM_TUBE) nie są tu
/// ujęte, bo nie ma dla nich READ_SENSOR, dopóki generator HV nie działa (etap E4) — tylko telemetria/
/// READ_AVG. Osobny enum od <see cref="CanGeigerProbeChannel"/>, mimo pokrywających się wartości
/// liczbowych — ten sam wzorzec co CanGnssNodeQuantity/CanGnssNodeChannel.
/// </summary>
public enum CanGeigerProbeQuantity : byte
{
    McuTemp = 0x0A,
    Vdda = 0x0B,
    SupplyVoltage = 0x12,
    SupplyCurrent = 0x13,
    TubeHv = 0x43,
}

public sealed record QuantityInfo(string Label, string Unit, double Scale);

/// <summary>Stan generatora HV (GET_HV_STATUS, bajt STATE).</summary>
public enum CanGeigerProbeHvState : byte
{
    Off = 0,
    SoftStart = 1,
    Regulating = 2,
    Fault = 3,
}

/// <summary>event_payloads.CONFIG_CHANGED.SOURCE — skąd przyszła zmiana parametru (warstwa uniwersalna, wspólne dla każdego węzła).</summary>
public enum CanGeigerProbeConfigSource : byte
{
    Can = 0,
    Local = 1,
    Auto = 2,
}

public static class CanGeigerProbeTables
{
    public static readonly IReadOnlyDictionary<CanGeigerProbeChannel, ChannelInfo> Channels = new Dictionary<CanGeigerProbeChannel, ChannelInfo>
    {
        [CanGeigerProbeChannel.McuTemp] = new("Temp. MCU", "°C", 0.01, "Temperatura złącza MCU"),
        [CanGeigerProbeChannel.Vdda] = new("VDDA", "V", 0.001, "Napięcie zasilania analogowego"),
        [CanGeigerProbeChannel.SupplyVoltage] = new("Napięcie zasilania", "V", 0.001, "VIN_SENSE"),
        [CanGeigerProbeChannel.SupplyCurrent] = new("Prąd zasilania", "A", 0.000001, "INA186 — RANGE_WARN = nasycenie wzmacniacza",
            DisplayScale: 1000.0, DisplayUnit: "mA"),
        [CanGeigerProbeChannel.DoseRate] = new("Moc dawki", "µSv/h", 0.01, "VALID=0 do uruchomienia generatora HV (etap E4)"),
        [CanGeigerProbeChannel.Cpm] = new("CPM", "1/min", 1.0, "Zliczenia na minutę, surowe (przed przelicznikiem tuby) — VALID=0 do etapu E4"),
        [CanGeigerProbeChannel.DoseAcc] = new("Dawka skumulowana", "µSv", 0.01, "Od ostatniego RESET_DOSE — VALID=0 do etapu E4"),
        [CanGeigerProbeChannel.TubeHv] = new("Napięcie anodowe", "V", 0.1, "VALID=0 do uruchomienia generatora HV (etap E4)"),
    };

    public static readonly IReadOnlyDictionary<CanGeigerProbeSensor, string> SensorNames = new Dictionary<CanGeigerProbeSensor, string>
    {
        [CanGeigerProbeSensor.SupplyMon] = "SUPPLY_MON (dzielnik Vin + INA186)",
        [CanGeigerProbeSensor.Mcu] = "MCU (ADC wewnętrzny)",
        [CanGeigerProbeSensor.GmTube] = "GM_TUBE (tuba Geigera-Müllera)",
        [CanGeigerProbeSensor.HvMonitor] = "HV_MONITOR (dzielnik napięcia anodowego)",
    };

    /// <summary>Bit order of the GET_STATUS PRESENT/FAULT bitmaps — positional, matches device.yaml's <c>sensors:</c> list.</summary>
    public static readonly IReadOnlyList<CanGeigerProbeSensor> SensorBitOrder =
    [
        CanGeigerProbeSensor.GmTube, CanGeigerProbeSensor.HvMonitor, CanGeigerProbeSensor.SupplyMon, CanGeigerProbeSensor.Mcu,
    ];

    public static readonly IReadOnlyDictionary<CanGeigerProbeQuantity, QuantityInfo> Quantities = new Dictionary<CanGeigerProbeQuantity, QuantityInfo>
    {
        [CanGeigerProbeQuantity.McuTemp] = new("Temp. MCU", "°C", 0.01),
        [CanGeigerProbeQuantity.Vdda] = new("VDDA", "V", 0.001),
        [CanGeigerProbeQuantity.SupplyVoltage] = new("Napięcie zasilania", "V", 0.001),
        [CanGeigerProbeQuantity.SupplyCurrent] = new("Prąd zasilania", "A", 0.000001),
        [CanGeigerProbeQuantity.TubeHv] = new("Napięcie anodowe", "V", 0.1),
    };

    /// <summary>Które wielkości dany czujnik zgłasza przez READ_SENSOR. GM_TUBE nie ma wpisu — brak READ_SENSOR do etapu E4.</summary>
    public static readonly IReadOnlyDictionary<CanGeigerProbeSensor, IReadOnlyList<CanGeigerProbeQuantity>> SensorProvides = new Dictionary<CanGeigerProbeSensor, IReadOnlyList<CanGeigerProbeQuantity>>
    {
        [CanGeigerProbeSensor.HvMonitor] = [CanGeigerProbeQuantity.TubeHv],
        [CanGeigerProbeSensor.SupplyMon] = [CanGeigerProbeQuantity.SupplyVoltage, CanGeigerProbeQuantity.SupplyCurrent],
        [CanGeigerProbeSensor.Mcu] = [CanGeigerProbeQuantity.McuTemp, CanGeigerProbeQuantity.Vdda],
    };

    /// <summary>Tory kalibrowane CAL_POINT (device.yaml's <c>calibration_channels</c>): wielkość -> (id C0, id C1) w <see cref="CanGeigerProbeParams"/>.</summary>
    public static readonly IReadOnlyDictionary<CanGeigerProbeQuantity, (byte C0, byte C1)> CalibrationChannels = new Dictionary<CanGeigerProbeQuantity, (byte, byte)>
    {
        [CanGeigerProbeQuantity.SupplyVoltage] = (0x34, 0x35),
        [CanGeigerProbeQuantity.SupplyCurrent] = (0x36, 0x37),
        [CanGeigerProbeQuantity.TubeHv] = (0x32, 0x33),
    };
}

/// <summary>Canonical UPPER_SNAKE names (matching device.yaml/quantities registry) used as live-value-store keys.</summary>
public static class CanGeigerProbeNames
{
    public static string Of(CanGeigerProbeChannel c) => c switch
    {
        CanGeigerProbeChannel.McuTemp => "MCU_TEMP",
        CanGeigerProbeChannel.Vdda => "VDDA",
        CanGeigerProbeChannel.SupplyVoltage => "SUPPLY_VOLTAGE",
        CanGeigerProbeChannel.SupplyCurrent => "SUPPLY_CURRENT",
        CanGeigerProbeChannel.DoseRate => "DOSE_RATE",
        CanGeigerProbeChannel.Cpm => "CPM",
        CanGeigerProbeChannel.DoseAcc => "DOSE_ACC",
        CanGeigerProbeChannel.TubeHv => "TUBE_HV",
        _ => c.ToString(),
    };

    public static string Of(CanGeigerProbeSensor s) => s switch
    {
        CanGeigerProbeSensor.SupplyMon => "SUPPLY_MON",
        CanGeigerProbeSensor.Mcu => "MCU",
        CanGeigerProbeSensor.GmTube => "GM_TUBE",
        CanGeigerProbeSensor.HvMonitor => "HV_MONITOR",
        _ => s.ToString(),
    };
}

/// <summary>
/// Zdolności docelowo deklarowane przez CanGeigerProbe w device.yaml — "pełny cel" portu, nie to, co
/// aktualny obraz faktycznie zgłasza (patrz CanGeigerProbeDeviceViewModel.CanUse* dla bramkowania żywą
/// wartością CAPABILITIES z GET_INFO).
/// </summary>
public static class CanGeigerProbeCapabilities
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
             | DeviceCapability.Radiometry
             | DeviceCapability.CalPoint);
}
