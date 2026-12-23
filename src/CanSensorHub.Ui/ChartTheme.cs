using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using ScottPlot.WPF;

namespace CanSensorHub.Ui;

/// <summary>
/// Kolory wykresów zgodne z motywem aplikacji (ADR 0008). ScottPlot rysuje bitmapę i nie zna zasobów WPF,
/// więc kolory trzeba mu podać; zmianę motywu wykrywa odwołanie do zasobu <c>ThemeMarker</c> założone na
/// kontrolce. Znaczniki krzywych w legendach korzystają z tych samych kolorów przez <c>StrokeHex</c>
/// i <c>FillHex</c>.
/// </summary>
public static class ChartTheme
{
    private const double MinSeriesContrast = 4.5;

    private static readonly DependencyProperty MarkerProperty = DependencyProperty.RegisterAttached(
        "Marker", typeof(string), typeof(ChartTheme), new PropertyMetadata(null, OnMarkerChanged));

    private static readonly DependencyProperty RedrawProperty = DependencyProperty.RegisterAttached(
        "Redraw", typeof(Action), typeof(ChartTheme));

    public static readonly DependencyProperty StrokeHexProperty = DependencyProperty.RegisterAttached(
        "StrokeHex", typeof(string), typeof(ChartTheme), new PropertyMetadata(null, OnHexChanged));

    public static readonly DependencyProperty FillHexProperty = DependencyProperty.RegisterAttached(
        "FillHex", typeof(string), typeof(ChartTheme), new PropertyMetadata(null, OnHexChanged));

    public static string? GetStrokeHex(DependencyObject o) => (string?)o.GetValue(StrokeHexProperty);
    public static void SetStrokeHex(DependencyObject o, string? value) => o.SetValue(StrokeHexProperty, value);
    public static string? GetFillHex(DependencyObject o) => (string?)o.GetValue(FillHexProperty);
    public static void SetFillHex(DependencyObject o, string? value) => o.SetValue(FillHexProperty, value);

    /// <summary>Nadaje wykresowi kolory motywu i utrzymuje je po zmianie. <paramref name="redraw"/> odtwarza krzywe.</summary>
    public static void Attach(WpfPlot plot, Action redraw)
    {
        plot.SetValue(RedrawProperty, redraw);
        plot.SetResourceReference(MarkerProperty, "ThemeMarker");
        Apply(plot);
    }

    /// <summary>Kolor krzywej w bieżącym motywie.</summary>
    public static ScottPlot.Color Series(string hex) => ScottPlot.Color.FromHex(ForTheme(hex, Find("Panel"), Find("Fg")));

    /// <summary>
    /// Czerń oznacza krzywą odniesienia i przyjmuje kolor tekstu. Pozostałe kolory na ciemnym tle są
    /// rozjaśniane tylko tyle, ile trzeba do czytelności; na jasnym zostają bez zmian.
    /// </summary>
    public static string ForTheme(string hex, Color background, Color foreground)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        if (color is { R: 0, G: 0, B: 0 }) return ToHex(foreground);
        if (Luminance(background) > 0.5) return hex;

        for (var mix = 0.0; mix < 1; mix += 0.05)
        {
            var c = Color.FromRgb(Mix(color.R, mix), Mix(color.G, mix), Mix(color.B, mix));
            if (Contrast(c, background) >= MinSeriesContrast) return ToHex(c);
        }
        return ToHex(foreground);
    }

    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static byte Mix(byte channel, double white) => (byte)Math.Round(channel + (255 - channel) * white);
    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            var x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    // Bez zasobów aplikacji (testy) obowiązuje jasny motyw.
    private static Color Find(string key) =>
        (Application.Current?.TryFindResource("Brush." + key) as SolidColorBrush)?.Color
        ?? (key == "Fg" ? Colors.Black : key == "Border" ? Colors.LightGray : Colors.White);

    private static void OnMarkerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WpfPlot plot)
        {
            Apply(plot);
            (plot.GetValue(RedrawProperty) as Action)?.Invoke();
        }
        else if (d is Shape shape) Paint(shape);
    }

    private static void OnHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Shape shape) return;
        shape.SetResourceReference(MarkerProperty, "ThemeMarker");
        Paint(shape);
    }

    private static void Paint(Shape shape)
    {
        if (GetStrokeHex(shape) is { } stroke) shape.Stroke = Brush(stroke);
        if (GetFillHex(shape) is { } fill) shape.Fill = Brush(fill);
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ForTheme(hex, Find("Panel"), Find("Fg"))));
        brush.Freeze();
        return brush;
    }

    private static void Apply(WpfPlot control)
    {
        static ScottPlot.Color C(string key) => ScottPlot.Color.FromHex(ToHex(Find(key)));
        var plot = control.Plot;
        plot.FigureBackground.Color = C("Panel");
        plot.DataBackground.Color = C("Panel");
        plot.Axes.Color(C("Fg"));
        // Domyślny pogrubiony podpis 16 px nie mieści się w niskich wykresach.
        foreach (var axis in new ScottPlot.IAxis[] { plot.Axes.Left, plot.Axes.Bottom })
        {
            axis.Label.FontSize = 12;
            axis.Label.Bold = false;
        }
        plot.Grid.MajorLineColor = C("Border");
        plot.Legend.BackgroundColor = C("Panel");
        plot.Legend.FontColor = C("Fg");
        plot.Legend.OutlineColor = C("Border");
        plot.Legend.ShadowColor = ScottPlot.Colors.Transparent;
        control.Refresh();
    }
}
