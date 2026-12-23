using System.Text.Encodings.Web;
using System.Text.Json;

namespace CanSensorHub.Mcp;

/// <summary>Jedno wywołanie narzędzia albo odrzucone żądanie.</summary>
/// <param name="Consent">Zgoda operatora; narzędzia odczytu jej nie wymagają.</param>
public sealed record McpCall(DateTimeOffset Time, string Tool, string Arguments, bool Ok, string Result, long DurationMs, string Consent);

/// <summary>Dziennik wywołań: jeden wiersz JSON na wywołanie, w pliku o ograniczonym rozmiarze.</summary>
public sealed class McpCallLog(string? path)
{
    private const long MaxFileBytes = 5_000_000;
    public const string NoConsentNeeded = "nie wymaga";

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Lock _lock = new();

    /// <summary>Wywoływane na wątku serwera, nie interfejsu.</summary>
    public event Action<McpCall>? Added;

    /// <summary>Pusty, dopóki zapis do pliku się udaje.</summary>
    public string? FileError { get; private set; }

    public void Add(McpCall call)
    {
        if (path is not null)
        {
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (File.Exists(path) && new FileInfo(path).Length > MaxFileBytes)
                        File.Move(path, path + ".poprzedni", overwrite: true);
                    File.AppendAllText(path, JsonSerializer.Serialize(call, Json) + "\n");
                    FileError = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    FileError = ex.Message;
                }
            }
        }
        Added?.Invoke(call);
    }
}
