namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>
/// C/N0 → kolor progowy dla wykresu nieba, wykresu C/N0 i tabeli satelitów (zgłoszenie
/// 2026-12-14-CanGnssNode-diagnostyka-gnss.md §5: progi 25/35/45 dB-Hz). Paleta aplikacji (Themes/*.xaml)
/// ma tylko jeden odcień "dobrze" (Brush.Success), więc koszyki 35-45/≥45 ze zgłoszenia dzielą tu ten sam
/// kolor — "Muted" (0 = nie śledzony) jest przyciemniony zamiast kolorowany, tak jak nieaktywne kanały na
/// Pulpicie. Zwraca nazwę koszyka, nie Brush: XAML DataTrigger dobiera DynamicResource po nazwie, więc
/// kolor podąża za zmianą motywu (jasny/ciemny) tak samo jak reszta aplikacji.
/// </summary>
public static class Cn0Levels
{
    public static string BucketOf(byte cn0) => cn0 switch
    {
        0 => "Muted",
        < 25 => "Danger",
        < 35 => "Warning",
        _ => "Success",
    };
}

/// <summary>
/// Jeden wiersz GET_SATS — zasila jednocześnie tabelę, wykres nieba (<see cref="PlotX"/>/<see
/// cref="PlotY"/>, null gdy ELEV/AZ nieznane — device.yaml's -128/65535 — zgodnie ze zgłoszeniem: taki
/// satelita trafia tylko na listę) i wykres słupkowy C/N0 (<see cref="BarHeight"/>).
/// </summary>
public sealed class GnssSatelliteRowVm
{
    public required string SystemBadge { get; init; } // "G", "R", "E", "C", "J", "S"
    public required string SystemName { get; init; } // "GPS", "GLONASS", ...
    public required byte Prn { get; init; }
    public required string ElevText { get; init; }
    public required string AzText { get; init; }
    public required byte Cn0 { get; init; }
    public required bool Used { get; init; }
    public required string ColorBucket { get; init; }
    /// <summary>false gdy ELEV/AZ nieznane (device.yaml: -128/65535) — wtedy PlotX/PlotY są 0 i nieużywane; element wykresu nieba dostaje Visibility="Collapsed".</summary>
    public bool IsOnPlot { get; init; }
    public double PlotX { get; init; }
    public double PlotY { get; init; }
    public double BarHeight { get; init; }
    public string Label => $"{SystemBadge}{Prn:D2}";
    public string SystemDisplay => $"{SystemBadge} · {SystemName}";
    /// <summary>Sortowanie DataGrid po wartości liczbowej (ElevText/AzText są tekstem, "—" dla braku) — null trafia na koniec.</summary>
    public int? ElevRaw { get; init; }
    public int? AzRaw { get; init; }
}

/// <summary>
/// Geometria wykresu nieba: północ u góry, azymut zgodnie z ruchem wskazówek zegara, promień = 90° −
/// elewacja (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md §5). Canvas o stałym rozmiarze — ten
/// sam wzorzec co stałe wymiary kafelków Pulpitu, bez skalowania do okna.
/// </summary>
public static class SkyPlotGeometry
{
    public const double Size = 280;
    public const double Center = Size / 2;
    public const double RMax = 116;

    public static double RadiusForElev(double elevDeg) => RMax * (90 - elevDeg) / 90;

    public static (double X, double Y) Position(double elevDeg, double azDeg)
    {
        var r = RadiusForElev(elevDeg);
        var rad = azDeg * Math.PI / 180.0;
        return (Center + r * Math.Sin(rad), Center - r * Math.Cos(rad));
    }
}

/// <summary>Geometria wykresu słupkowego C/N0 — skala do 50 dB-Hz (ponad typowe maksimum ok. 45-48 dB-Hz).</summary>
public static class Cn0ChartGeometry
{
    public const double MaxDb = 50;
    public const double Height = 120;

    public static double BarHeight(byte cn0) => Math.Max(2.0, cn0 / MaxDb * Height);
}

/// <summary>Jeden kafelek KPI w kolumnie bocznej zakładki "Diagnostyka GNSS". Level: "Good"/"Warn"/"Bad"/"Neutral" — string zamiast enuma, żeby XAML DataTrigger dobierał DynamicResource po nazwie tak samo jak <see cref="Cn0Levels"/>.</summary>
public sealed record KpiTileVm(string Label, string Value, string Level);

/// <summary>Jedna pozycja konfiguracji z GET_GNSS_INFO (CFG_OK/CFG_UNSUPPORTED/CFG_FAILED). "Nieobsługiwane"/"nieznane" to normalne wyniki (zgłoszenie §Uwagi), nie błędy — stąd Level "Neutral", nie "Bad".</summary>
public sealed record CfgItemVm(string Label, string StateText, string Level);
