using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanSensorHub.App.Services;

public sealed class DeviceSettingsEntry
{
    public string ModuleId { get; set; } = "";
    public byte NodeId { get; set; }
    public string InstanceName { get; set; } = "";
}

public sealed class AppSettings
{
    public string TransportKind { get; set; } = "Simulated";
    public string? Port { get; set; }
    public int Bitrate { get; set; } = 500000;
    public List<DeviceSettingsEntry> Devices { get; set; } = [];
    /// <summary>Okres nadawania SET_TIME_SYNC z Huba (BusTimeSyncService.PeriodSeconds); 0 = wyłączone (domyślne).</summary>
    public int TimeSyncPeriodSeconds { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
    public AppTheme Theme { get; set; }
}

[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJsonContext : JsonSerializerContext;

/// <summary>Persists the last connection choice and device list to %AppData%\CanSensorHub\settings.json.</summary>
public static class AppSettingsService
{
    /// <summary>
    /// Katalog danych aplikacji. Zmienna środowiskowa <c>CANSENSORHUB_DATA</c> wskazuje inny — do prób,
    /// które nie mogą zmienić ustawień użytkownika.
    /// </summary>
    public static readonly string DataDirectory =
        Environment.GetEnvironmentVariable("CANSENSORHUB_DATA") is { Length: > 0 } custom ? custom : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CanSensorHub");

    /// <summary>Katalog kopii parametrów węzłów — obok ustawień, żeby aktualizacja aplikacji ich nie usuwała.</summary>
    public static readonly string BackupDirectory = Path.Combine(DataDirectory, "kopie-parametrow");

    private static readonly string FilePath = Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // best-effort — losing settings between runs is not fatal
        }
    }
}
