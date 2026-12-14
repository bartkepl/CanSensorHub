using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Modules.CanGnssNode.Protocol;

/// <summary>
/// Rejestr parametrów konfiguracyjnych węzła nawigacyjnego, odwzorowany z CanGnssNode/protocol/device.yaml
/// i zawężony do tego, co obraz faktycznie odsłania: NODE_ID/TELEMETRY_PERIOD/MEASURE_PERIOD/
/// CAN_TERMINATION/LOW_POWER/CAL_LOCK/HEARTBEAT_PERIOD/CAL_DATE (uniwersalne), CAL_VIN_*/CAL_ISENS_*
/// (kalibracja zasilania, device-specific) i od build 5 GNSS_CONSTELLATIONS/GNSS_SBAS/GNSS_MIN_SATS/
/// GNSS_MAX_HDOP/GNSS_NAV_MODE/GNSS_AIC/GNSS_STATIC_NAV/GNSS_PPS_MODE/GNSS_ELEV_MASK/GNSS_BAUD
/// (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md). CAL_DATE jest parametrem UNIWERSALNYM 0x0D
/// (nie własnym 0x38, jak zakładał pierwotny szkic obu wcześniejszych zgłoszeń przed przyjęciem rewizji
/// 2.2 CanBusCommon — patrz ADR 0010); edytowalny mimo że normalnie wpisuje go komenda CAL_POINT, bo
/// protokół dopuszcza ręczne odtworzenie zapisanej kalibracji przy CAL_LOCK=0. TIME_SYNC_PERIOD/
/// TIME_HOLDOVER (wymagają TIME_SOURCE), GNSS_POWER_POLICY/STATIC_AVERAGING/STATIC_AVG_WINDOW_S/
/// PRECISE_SYNC_PERIOD i IMU 0x20-0x25 nie są jeszcze odsłonięte przez żaden wydany obraz — LIST_PARAMS
/// jest tam źródłem prawdy, nie ta tabela (patrz ParamEditRowVm.IsListed). NODE_ID ma zawężony zakres z
/// device.yaml's <c>universal_param_overrides</c> (0x20-0x2F, nie ogólne 1..254).
/// </summary>
public static class CanGnssNodeParams
{
    private static readonly ParamOption[] NavModeOptions =
    [
        new(0, "Normalny"), new(1, "Fitness"), new(2, "Lotniczy"), new(3, "Balon (do 80 km)"), new(4, "Stacjonarny"),
    ];
    private static readonly ParamOption[] PpsModeOptions =
    [
        new(0, "Wyłączone"), new(1, "Po pierwszym rozwiązaniu"), new(2, "Tylko przy 3D"), new(3, "Przy 2D/3D"), new(4, "Zawsze"),
    ];
    private static readonly ParamOption[] BaudOptions =
    [
        new(0, "9600 bit/s"), new(1, "19200 bit/s"), new(2, "38400 bit/s"), new(3, "57600 bit/s"), new(4, "115200 bit/s"),
    ];

    public static readonly IReadOnlyList<ParamDescriptor> All =
    [
        new() { Id = 0x01, Name = "NODE_ID", Type = ParamValueType.U8, Min = 0x20, Max = 0x2F, Default = 0x20, Unit = "-", Group = "System",
            Description = "Adres tego węzła na magistrali CAN (0x20..0x2F — zakres CanGnssNode). Odpowiedź WRITE_PARAM przychodzi jeszcze ze starego adresu.",
            Control = ParamControlKind.Numeric, DisplayHex = true },
        new() { Id = 0x02, Name = "TELEMETRY_PERIOD", Type = ParamValueType.U16, Min = 100, Max = 60000, Default = 2000, Unit = "ms", Group = "System",
            Description = "Okres cyklicznego rozgłaszania telemetrii.", Control = ParamControlKind.Numeric },
        new() { Id = 0x03, Name = "MEASURE_PERIOD", Type = ParamValueType.U16, Min = 100, Max = 60000, Default = 1000, Unit = "ms", Group = "System",
            Description = "Okres pełnego cyklu pomiarowego.", Control = ParamControlKind.Numeric },
        new() { Id = 0x04, Name = "CAN_TERMINATION", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 1, Unit = "0/1", Group = "System",
            Description = "Rezystor terminujący 120 Ω. 1 = włączony (węzeł na końcu magistrali).", Control = ParamControlKind.Checkbox },
        new() { Id = 0x07, Name = "LOW_POWER", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 1, Unit = "0/1", Group = "System",
            Description = "Uśpienie rdzenia (WFI) między zdarzeniami.", Control = ParamControlKind.Checkbox },
        new() { Id = 0x09, Name = "CAL_LOCK", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 1, Unit = "0/1", Group = "System",
            Description = "Blokada zapisu parametrów kalibracyjnych (CAL_*). 1 = zablokowane; próba zapisu zwraca ERR_READONLY.",
            Control = ParamControlKind.Checkbox },
        new() { Id = 0x0A, Name = "HEARTBEAT_PERIOD", Type = ParamValueType.U16, Min = 1000, Max = 60000, Default = 10000, Unit = "ms", Group = "System",
            Description = "Okres zdarzenia HEARTBEAT. Host uznaje węzeł za utracony po braku zdarzenia przez trzy okresy.", Control = ParamControlKind.Numeric },

        // --- kalibracja zasilania (CAL_LOCK) ---
        new() { Id = 0x34, Name = "CAL_VIN_C0", Type = ParamValueType.F32, Min = -1.0, Max = 1.0, Default = 0.0, Unit = "V", Group = "Kalibracja",
            Description = "Napięcie zasilania: offset c0 (V = c1·V_nom + c0).", Control = ParamControlKind.Numeric, DecimalPlaces = 3, Calibration = true },
        new() { Id = 0x35, Name = "CAL_VIN_C1", Type = ParamValueType.F32, Min = 0.5, Max = 1.5, Default = 1.0, Unit = "-", Group = "Kalibracja",
            Description = "Napięcie zasilania: wzmocnienie c1 względem nominalnego dzielnika 11:1.", Control = ParamControlKind.Numeric, DecimalPlaces = 4, Calibration = true },
        new() { Id = 0x36, Name = "CAL_ISENS_C0", Type = ParamValueType.F32, Min = -0.001, Max = 0.001, Default = 0.0, Unit = "A", Group = "Kalibracja",
            Description = "Prąd zasilania: offset c0 (I = c1·I_nom + c0).", Control = ParamControlKind.Numeric, DecimalPlaces = 6, Calibration = true },
        new() { Id = 0x37, Name = "CAL_ISENS_C1", Type = ParamValueType.F32, Min = 0.5, Max = 1.5, Default = 1.0, Unit = "-", Group = "Kalibracja",
            Description = "Prąd zasilania: wzmocnienie c1 względem nominalnego INA186A4 (G=200, shunt 0,5 Ω).", Control = ParamControlKind.Numeric, DecimalPlaces = 4, Calibration = true },
        new() { Id = 0x0D, Name = "CAL_DATE", Type = ParamValueType.U32, Min = 0, Max = uint.MaxValue, Default = 0, Unit = "s (UNIX)", Group = "Kalibracja",
            Description = "Znacznik czasu ostatniej kalibracji torów — normalnie wpisuje go komenda CAL_POINT (od punktu B); edytowalny przy CAL_LOCK=0 tylko przy ręcznym odtwarzaniu współczynników z zapisanego protokołu. Parametr uniwersalny 0x0D od rewizji 2.2 CanBusCommon.",
            Control = ParamControlKind.Numeric, DisplayAsUnixDate = true, Calibration = true },

        // --- GNSS (odsłonięte od build 5 — zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md) ---
        new() { Id = 0x12, Name = "GNSS_CONSTELLATIONS", Type = ParamValueType.U8, Min = 1, Max = 31, Default = 23, Unit = "mask", Group = "GNSS",
            Description = "Konstelacje (PMTK353/PMTK352): bit0 GPS, bit1 GLONASS, bit2 Galileo, bit3 BDS, bit4 QZSS. BDS wyklucza GLONASS i Galileo — host blokuje zakazaną kombinację z góry (edytor niżej), węzeł i tak odpowiada ERR_OUT_OF_RANGE.",
            Control = ParamControlKind.Numeric },
        new() { Id = 0x13, Name = "GNSS_SBAS", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 1, Unit = "0/1", Group = "GNSS",
            Description = "Korekcje SBAS (EGNOS/WAAS/MSAS/GAGAN).", Control = ParamControlKind.Checkbox },
        new() { Id = 0x15, Name = "GNSS_MIN_SATS", Type = ParamValueType.U8, Min = 3, Max = 12, Default = 4, Unit = "-", Group = "GNSS",
            Description = "Minimalna liczba satelitów dla rozwiązania ważnego (VALID).", Control = ParamControlKind.Numeric },
        new() { Id = 0x16, Name = "GNSS_MAX_HDOP", Type = ParamValueType.U16, Min = 100, Max = 5000, Default = 500, Unit = "×0,01 (surowe)", Group = "GNSS",
            Description = "Maksymalne HDOP dla rozwiązania ważnego (VALID). Wartość surowa w setnych — np. 500 = HDOP 5,0.", Control = ParamControlKind.Numeric },
        new() { Id = 0x1A, Name = "GNSS_NAV_MODE", Type = ParamValueType.U8, Min = 0, Max = 4, Default = 0, Unit = "-", Group = "GNSS",
            Description = "Tryb nawigacji odbiornika L76-L (PMTK886).", Control = ParamControlKind.ComboBox, Options = NavModeOptions },
        new() { Id = 0x1B, Name = "GNSS_AIC", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 0, Unit = "0/1", Group = "GNSS",
            Description = "Aktywne tłumienie zakłóceń wąskopasmowych (PMTK286).", Control = ParamControlKind.Checkbox },
        new() { Id = 0x1C, Name = "GNSS_STATIC_NAV", Type = ParamValueType.U16, Min = 0, Max = 200, Default = 0, Unit = "cm/s", Group = "GNSS",
            Description = "Próg nawigacji statycznej odbiornika (PMTK386): poniżej progu moduł zamraża pozycję. 0 = wyłączone.", Control = ParamControlKind.Numeric },
        new() { Id = 0x1D, Name = "GNSS_PPS_MODE", Type = ParamValueType.U8, Min = 0, Max = 4, Default = 2, Unit = "-", Group = "GNSS",
            Description = "Wyjście PPS (PMTK285, impuls 100 ms). Wymaga GNSS_BAUD ≥ 19200 bit/s — przy 9600 nie jest wysyłane.", Control = ParamControlKind.ComboBox, Options = PpsModeOptions },
        new() { Id = 0x1E, Name = "GNSS_ELEV_MASK", Type = ParamValueType.U8, Min = 0, Max = 90, Default = 5, Unit = "deg", Group = "GNSS",
            Description = "Maska elewacji satelitów (PMTK311); producent zaleca do 10°.", Control = ParamControlKind.Numeric },
        new() { Id = 0x1F, Name = "GNSS_BAUD", Type = ParamValueType.U8, Min = 0, Max = 4, Default = 2, Unit = "-", Group = "GNSS",
            Description = "Prędkość łącza NMEA (PMTK251). Węzeł sam odnajduje bieżącą prędkość modułu i przestawia ją na zadaną — zmiana na chwilę przerywa NMEA.", Control = ParamControlKind.ComboBox, Options = BaudOptions },
    ];
}
