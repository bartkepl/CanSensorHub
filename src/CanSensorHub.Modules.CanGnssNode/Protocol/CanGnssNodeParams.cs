using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Modules.CanGnssNode.Protocol;

/// <summary>
/// Rejestr parametrów konfiguracyjnych węzła nawigacyjnego, odwzorowany z CanGnssNode/protocol/device.yaml
/// i zawężony do tego, co obraz faktycznie odsłania (zgłoszenia 2026-12-13-CanGnssNode-obraz-E2.md i
/// 2026-12-13-CanGnssNode-kalibracja-torow.md): NODE_ID/TELEMETRY_PERIOD/MEASURE_PERIOD/CAN_TERMINATION/
/// LOW_POWER/CAL_LOCK/HEARTBEAT_PERIOD/CAL_DATE (uniwersalne) i CAL_VIN_*/CAL_ISENS_* (kalibracja
/// zasilania, device-specific). CAL_DATE jest teraz parametrem UNIWERSALNYM 0x0D (nie własnym 0x38, jak
/// zakładał pierwotny szkic tego zgłoszenia przed przyjęciem rewizji 2.2 CanBusCommon — patrz ADR 0010),
/// tylko do odczytu, bo wpisuje go komenda CAL_POINT, nie WRITE_PARAM. TIME_SYNC_PERIOD/TIME_HOLDOVER
/// (wymagają TIME_SOURCE) i reszta 0x10-0x33/0x25 (GNSS/IMU) dochodzą w E3-E5 — LIST_PARAMS jest tam
/// źródłem prawdy, nie ta tabela (patrz ParamEditRowVm.IsListed). NODE_ID ma zawężony zakres z
/// device.yaml's <c>universal_param_overrides</c> (0x20-0x2F, nie ogólne 1..254).
/// </summary>
public static class CanGnssNodeParams
{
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
    ];
}
