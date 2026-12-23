using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace CanSensorHub.App.Services;

/// <summary>Motyw aplikacji: wybrany na stałe albo zgodny z ustawieniem Windows.</summary>
public enum AppTheme { System, Light, Dark }

/// <summary>
/// Podmienia słownik kolorów (Themes/Light.xaml albo Dark.xaml) i kolor pasków tytułu okien.
/// W trybie <see cref="AppTheme.System"/> śledzi ustawienie Windows „Tryb aplikacji” na bieżąco.
/// </summary>
public static class ThemeService
{
    private static AppTheme _theme;
    private static bool _light;

    public static void Initialize(AppTheme theme)
    {
        // SizeChanged pojawia się przed pierwszym pokazaniem okna, więc pasek nie mignie na jasno.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, _) => ApplyTitleBar((Window)s)));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => ApplyTitleBar((Window)s)));
        SetTheme(theme);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            Application.Current?.Dispatcher.Invoke(() => { if (_theme == AppTheme.System) SetTheme(_theme); });
        };
    }

    public static void SetTheme(AppTheme theme)
    {
        _theme = theme;
        Apply(theme == AppTheme.Light || (theme == AppTheme.System && IsWindowsLightTheme()));
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v ? v != 0 : true;
        }
        catch
        {
            return true;
        }
    }

    private static void Apply(bool light)
    {
        if (Application.Current is not { } app) return;
        _light = light;

        var dictionaries = app.Resources.MergedDictionaries;
        var index = dictionaries.ToList().FindIndex(d => d.Contains("ThemeMarker"));
        var marker = light ? "Light" : "Dark";
        if (index < 0 || dictionaries[index]["ThemeMarker"] as string != marker)
        {
            var theme = new ResourceDictionary { Source = new Uri($"Themes/{marker}.xaml", UriKind.Relative) };
            if (index < 0) dictionaries.Insert(0, theme);
            else dictionaries[index] = theme;
        }
        foreach (Window window in app.Windows) ApplyTitleBar(window);
    }

    private static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = _light ? 0 : 1;
        // Starsze wydania Windows 10 nie znają tego atrybutu: pasek zostaje wtedy jasny, bez błędu.
        DwmGetWindowAttribute(handle, UseImmersiveDarkMode, out var current, sizeof(int));
        if (current == dark) return;
        if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0) return;
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, FrameChangedOnly);
    }

    private const int UseImmersiveDarkMode = 20;
    private const uint FrameChangedOnly = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020; // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
