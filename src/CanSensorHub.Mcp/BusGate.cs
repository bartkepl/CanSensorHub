using CanSensorHub.Core.Can;

namespace CanSensorHub.Mcp;

/// <summary>
/// Przepuszcza na magistralę jedno narzędzie naraz i tylko wtedy, gdy nie trwa wgrywanie firmware.
/// Równoległe wywołania asystenta czekają w kolejce, zamiast zalewać węzły żądaniami.
/// </summary>
public sealed class BusGate(IMcpHost host)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> RunAsync<T>(Func<CanBusService, Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureAvailable();
            return await action(host.Bus).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void EnsureConnected()
    {
        if (!host.Bus.IsConnected)
            throw new McpToolException("Hub nie jest połączony z magistralą. Operator musi kliknąć „Połącz” w oknie głównym.");
    }

    public void EnsureAvailable()
    {
        EnsureConnected();
        if (host.Bus.ReservedFor is { } operation)
            throw new McpToolException($"Magistrala jest zajęta: {operation}. Spróbuj ponownie po zakończeniu.");
    }
}
