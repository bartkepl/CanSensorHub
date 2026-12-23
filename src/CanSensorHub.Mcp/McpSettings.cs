using System.Security.Cryptography;
using System.Text.Json;

namespace CanSensorHub.Mcp;

/// <summary>
/// Ustawienia serwera w osobnym pliku, bo zawierają token. Brak pliku oznacza serwer wyłączony.
/// </summary>
public sealed class McpSettings
{
    /// <summary>Stały port, żeby konfiguracja klienta działała po ponownym uruchomieniu; poniżej zakresu portów dynamicznych Windows.</summary>
    public const int DefaultPort = 47815;

    public bool Enabled { get; set; }
    public int Port { get; set; } = DefaultPort;
    public string Token { get; set; } = NewToken();

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static McpSettings Load(string path)
    {
        McpSettings? s = null;
        try
        {
            if (File.Exists(path)) s = JsonSerializer.Deserialize<McpSettings>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Nieczytelny plik traktujemy jak brak: serwer wyłączony, nowy token.
        }
        s ??= new McpSettings();
        if (s.Port is < 1024 or > 65535) s.Port = DefaultPort;
        if (s.Token is not { Length: >= 32 }) s.Token = NewToken();
        return s;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
