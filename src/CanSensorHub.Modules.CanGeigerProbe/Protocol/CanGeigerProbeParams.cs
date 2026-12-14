using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Modules.CanGeigerProbe.Protocol;

/// <summary>
/// Rejestr parametrów konfiguracyjnych sondy radiometrycznej, odwzorowany z
/// CanGeigerProbe/protocol/device.yaml. Parametry 0x01-0x0F (uniwersalne) ograniczone do podzbioru z
/// device.yaml's <c>universal_params_implemented</c> (plus NODE_ID/TELEMETRY_PERIOD, obowiązkowe na
/// każdym węźle) — węzeł odrzuca resztę uniwersalnej przestrzeni kodem ERR_BAD_PARAM, bo jej nie
/// zaimplementował. NODE_ID ma zawężony zakres z device.yaml's <c>universal_param_overrides</c>
/// (0x30-0x3F, nie ogólne 1..254). Parametry 0x10-0x37 są własne węzła.
/// </summary>
public static class CanGeigerProbeParams
{
    private static readonly ParamOption[] TubeTypeOptions = [new(0, "STS-5 (R12 4,7 MΩ)"), new(1, "DOI-80 (R12 5,1 MΩ)")];
    private static readonly ParamOption[] AvgModeOptions = [new(0, "Stałe okno AVG_WINDOW_S"), new(1, "Adaptacyjne (skracane przy szybkiej zmianie)")];

    public static readonly IReadOnlyList<ParamDescriptor> All =
    [
        // --- warstwa uniwersalna (tylko to, co universal_params_implemented deklaruje + obowiązkowe) ---
        new() { Id = 0x01, Name = "NODE_ID", Type = ParamValueType.U8, Min = 0x30, Max = 0x3F, Default = 0x30, Unit = "-", Group = "System",
            Description = "Adres tego węzła na magistrali CAN (0x30..0x3F — zakres CanGeigerProbe). Odpowiedź WRITE_PARAM przychodzi jeszcze ze starego adresu.",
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
        new() { Id = 0x0D, Name = "CAL_DATE", Type = ParamValueType.U32, Min = 0, Max = uint.MaxValue, Default = 0, Unit = "s (UNIX)", Group = "Kalibracja",
            Description = "Znacznik czasu ostatniej kalibracji torów — normalnie wpisuje go komenda CAL_POINT (od punktu B); edytowalny przy CAL_LOCK=0 tylko przy ręcznym odtwarzaniu współczynników z zapisanego protokołu.",
            Control = ParamControlKind.Numeric, DisplayAsUnixDate = true, Calibration = true },

        // --- tuba i generator HV ---
        new() { Id = 0x10, Name = "TUBE_TYPE", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 0, Group = "Tuba i HV",
            Description = "Typ tuby — wybiera domyślne wartości HV i czasu martwego przy LOAD_DEFAULTS.", Control = ParamControlKind.ComboBox, Options = TubeTypeOptions },
        new() { Id = 0x11, Name = "HV_ENABLE", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 0, Unit = "0/1", Group = "Tuba i HV",
            Description = "Włączenie generatora HV. Domyślnie wyłączony; po HV_FAULT wymaga ponownego zapisu 1.", Control = ParamControlKind.Checkbox },
        new() { Id = 0x12, Name = "HV_SETPOINT", Type = ParamValueType.U16, Min = 300, Max = 500, Default = 400, Unit = "V", Group = "Tuba i HV",
            Description = "Nastawa napięcia anodowego.", Control = ParamControlKind.Numeric },
        new() { Id = 0x13, Name = "HV_MIN", Type = ParamValueType.U16, Min = 250, Max = 500, Default = 360, Unit = "V", Group = "Tuba i HV",
            Description = "Dolna granica pracy; poniżej po łagodnym starcie — HV_FAULT UNDERVOLTAGE.", Control = ParamControlKind.Numeric },
        new() { Id = 0x14, Name = "HV_MAX", Type = ParamValueType.U16, Min = 300, Max = 550, Default = 450, Unit = "V", Group = "Tuba i HV",
            Description = "Górna granica pracy; powyżej — HV_FAULT OVERVOLTAGE. Niezależnie obowiązuje limit wkompilowany.", Control = ParamControlKind.Numeric },

        // --- detekcja ---
        new() { Id = 0x18, Name = "COMP_THRESHOLD", Type = ParamValueType.U16, Min = 20, Max = 3000, Default = 2400, Unit = "mV", Group = "Detekcja",
            Description = "Próg komparatora impulsów (DAC1 kanał 1, względem VDDA).", Control = ParamControlKind.Numeric },

        // --- pomiar ---
        new() { Id = 0x1C, Name = "AVG_MODE", Type = ParamValueType.U8, Min = 0, Max = 1, Default = 1, Group = "Pomiar",
            Description = "Uśrednianie CPM i mocy dawki.", Control = ParamControlKind.ComboBox, Options = AvgModeOptions },
        new() { Id = 0x1D, Name = "AVG_WINDOW_S", Type = ParamValueType.U16, Min = 10, Max = 3600, Default = 60, Unit = "s", Group = "Pomiar",
            Description = "Długość okna uśredniania (w trybie adaptacyjnym — okno maksymalne).", Control = ParamControlKind.Numeric },

        // --- alarmy ---
        new() { Id = 0x20, Name = "ALARM_RATE_WARN", Type = ParamValueType.U32, Min = 0, Max = 100000000, Default = 50, Unit = "0,01 µSv/h", Group = "Alarmy",
            Description = "Próg ostrzegawczy mocy dawki; 50 = 0,5 µSv/h. 0 = wyłączony.", Control = ParamControlKind.Numeric },
        new() { Id = 0x21, Name = "ALARM_RATE_HIGH", Type = ParamValueType.U32, Min = 0, Max = 100000000, Default = 1000, Unit = "0,01 µSv/h", Group = "Alarmy",
            Description = "Próg alarmowy mocy dawki; 1000 = 10 µSv/h. 0 = wyłączony.", Control = ParamControlKind.Numeric },
        new() { Id = 0x22, Name = "ALARM_DOSE", Type = ParamValueType.U32, Min = 0, Max = 4000000000, Default = 100000, Unit = "0,01 µSv", Group = "Alarmy",
            Description = "Próg dawki skumulowanej; 100000 = 1 mSv. 0 = wyłączony.", Control = ParamControlKind.Numeric },
        new() { Id = 0x23, Name = "ALARM_HYST", Type = ParamValueType.U8, Min = 0, Max = 50, Default = 10, Unit = "%", Group = "Alarmy",
            Description = "Histereza powrotu poniżej progów mocy dawki.", Control = ParamControlKind.Numeric },

        // --- kalibracja (CAL_LOCK) ---
        new() { Id = 0x30, Name = "CAL_CPM_TO_USVH", Type = ParamValueType.F32, Min = 0.0001, Max = 1.0, Default = 0.0057, Unit = "µSv/h na CPM", Group = "Kalibracja",
            Description = "Współczynnik przeliczenia CPM -> µSv/h. Wartość domyślna jest tymczasowa (typowa dla STS-5/SBM-20).",
            Control = ParamControlKind.Numeric, DecimalPlaces = 5, Calibration = true },
        new() { Id = 0x31, Name = "CAL_DEAD_TIME_US", Type = ParamValueType.F32, Min = 0.0, Max = 1000.0, Default = 190.0, Unit = "µs", Group = "Kalibracja",
            Description = "Czas martwy tuby do korekcji n = m / (1 - m·τ). 0 = bez korekcji.", Control = ParamControlKind.Numeric, DecimalPlaces = 1, Calibration = true },
        new() { Id = 0x32, Name = "CAL_HV_C0", Type = ParamValueType.F32, Min = -50.0, Max = 50.0, Default = 0.0, Unit = "V", Group = "Kalibracja",
            Description = "Napięcie anodowe: offset c0 (HV = c1·HV_nom + c0).", Control = ParamControlKind.Numeric, DecimalPlaces = 2, Calibration = true },
        new() { Id = 0x33, Name = "CAL_HV_C1", Type = ParamValueType.F32, Min = 0.5, Max = 1.5, Default = 1.0, Unit = "-", Group = "Kalibracja",
            Description = "Napięcie anodowe: wzmocnienie c1 względem nominalnego dzielnika 1:1001.", Control = ParamControlKind.Numeric, DecimalPlaces = 4, Calibration = true },
        new() { Id = 0x34, Name = "CAL_VIN_C0", Type = ParamValueType.F32, Min = -1.0, Max = 1.0, Default = 0.0, Unit = "V", Group = "Kalibracja",
            Description = "Napięcie zasilania: offset c0 (V = c1·V_nom + c0).", Control = ParamControlKind.Numeric, DecimalPlaces = 3, Calibration = true },
        new() { Id = 0x35, Name = "CAL_VIN_C1", Type = ParamValueType.F32, Min = 0.5, Max = 1.5, Default = 1.0, Unit = "-", Group = "Kalibracja",
            Description = "Napięcie zasilania: wzmocnienie c1 względem nominalnego dzielnika 11:1.", Control = ParamControlKind.Numeric, DecimalPlaces = 4, Calibration = true },
        new() { Id = 0x36, Name = "CAL_ISENS_C0", Type = ParamValueType.F32, Min = -0.001, Max = 0.001, Default = 0.0, Unit = "A", Group = "Kalibracja",
            Description = "Prąd zasilania: offset c0 (I = c1·I_nom + c0).", Control = ParamControlKind.Numeric, DecimalPlaces = 6, Calibration = true },
        new() { Id = 0x37, Name = "CAL_ISENS_C1", Type = ParamValueType.F32, Min = 0.5, Max = 1.5, Default = 1.0, Unit = "-", Group = "Kalibracja",
            Description = "Prąd zasilania: wzmocnienie c1 względem nominalnego INA186A4 (G=200, shunt 0,5 Ω).", Control = ParamControlKind.Numeric, DecimalPlaces = 4, Calibration = true },
    ];
}
