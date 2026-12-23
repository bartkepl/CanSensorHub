using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media;
using CanSensorHub.Ui;

namespace CanSensorHub.Modules.Mpswp.Tests;

/// <summary>Zasady motywu z ADR 0008.</summary>
public class ThemeTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", ".."));
    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static Dictionary<string, Color> Brushes(string theme) =>
        Regex.Matches(File.ReadAllText(Path.Combine(Root, "src", "CanSensorHub.App", "Themes", theme + ".xaml")),
                "x:Key=\"Brush\\.(\\w+)\" Color=\"(#\\w{6})\"")
            .ToDictionary(m => m.Groups[1].Value, m => (Color)ColorConverter.ConvertFromString(m.Groups[2].Value));

    [Fact]
    public void ThemesDefineTheSameKeys() =>
        Assert.Equal(Brushes("Light").Keys.Order(), Brushes("Dark").Keys.Order());

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TextIsReadableOnEverySurface(string theme)
    {
        var b = Brushes(theme);
        (string Text, string Surface)[] pairs =
        [
            ("Fg", "Bg"), ("Fg", "Panel"), ("Fg", "Control"), ("Fg", "Field"), ("Fg", "Selection"), ("Fg", "Hover"),
            ("Muted", "Bg"), ("Muted", "Panel"), ("OnAccent", "Accent"), ("OnWarning", "Warning"), ("OnDanger", "Danger"),
            ("Accent", "Bg"), ("Warning", "Bg"), ("Danger", "Panel"),
        ];
        Assert.All(pairs, p => Assert.True(ChartTheme.Contrast(b[p.Text], b[p.Surface]) >= 4.5, $"{theme}: {p.Text} na {p.Surface}"));
    }

    [Theory]
    [InlineData("#1F77B4")]
    [InlineData("#D62728")]
    [InlineData("#8C564B")]
    [InlineData("#0000FF")]
    public void SeriesAreBrightenedOnlyInDarkTheme(string hex)
    {
        Color light = Brushes("Light")["Panel"], dark = Brushes("Dark")["Panel"];
        Assert.Equal(hex, ChartTheme.ForTheme(hex, light, Colors.Black));
        var shown = (Color)ColorConverter.ConvertFromString(ChartTheme.ForTheme(hex, dark, Colors.White));
        Assert.True(ChartTheme.Contrast(shown, dark) >= 4.5);
    }

    [Fact]
    public void BlackSeriesTakesTextColor() =>
        Assert.Equal("#FFFFFF", ChartTheme.ForTheme("#000000", Brushes("Dark")["Panel"], Colors.White));

    /// <summary>Styl domyślny bez BasedOn zastępuje style motywu i przywraca jasny wygląd Windows.</summary>
    [Fact]
    public void LocalImplicitControlStylesExtendTheTheme()
    {
        var bad = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\") && !f.Contains("\\Themes\\"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f),
                    "<Style TargetType=\"(Button|TextBox|CheckBox|ComboBox|GroupBox|TabItem|DataGrid|DataGridCell|DataGridColumnHeader|ListBoxItem)\">")
                .Select(m => $"{Path.GetFileName(f)}: {m.Value}"));
        Assert.Empty(bad);
    }
}
