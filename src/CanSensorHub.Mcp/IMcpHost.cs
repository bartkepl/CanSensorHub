using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;

namespace CanSensorHub.Mcp;

/// <summary>Urządzenie dodane w Hubie: rodzaj modułu i jego działająca karta.</summary>
public sealed record McpDevice(IDeviceModuleDescriptor Module, IDeviceModuleInstance Instance);

/// <summary>To, czego serwer potrzebuje od powłoki. Dzięki temu nie zna WPF ani okien.</summary>
public interface IMcpHost
{
    CanBusService Bus { get; }
    IReadOnlyList<IDeviceModuleDescriptor> Modules { get; }

    /// <summary>Migawka listy urządzeń. Asynchroniczna, bo lista należy do wątku interfejsu.</summary>
    Task<IReadOnlyList<McpDevice>> GetDevicesAsync();
}

/// <summary>Błąd do przekazania asystentowi dosłownie: mówi, czego brakuje albo co poprawić.</summary>
public sealed class McpToolException(string message) : Exception(message);
