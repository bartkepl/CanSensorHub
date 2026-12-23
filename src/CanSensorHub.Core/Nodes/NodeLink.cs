using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Core.Nodes;

/// <summary>Węzeł odrzucił żądanie (<see cref="Status"/> podany) albo nie odpowiedział (<see cref="Status"/> pusty).</summary>
public sealed class NodeRequestException(string message, StatusCode? status = null) : Exception(message)
{
    public StatusCode? Status { get; } = status;
}

/// <summary>
/// Żądanie–odpowiedź z jednym węzłem, z oczekiwaniem na wynik. Moduł urządzenia komunikuje się
/// zdarzeniami (odpowiedź trafia do widoku, gdy nadejdzie), a procedury wielokrokowe — kalibracja,
/// kopia i odtworzenie parametrów — potrzebują wyniku każdego kroku, zanim wykonają następny.
/// Używa wyłącznie komend uniwersalnych, więc działa z każdym węzłem.
/// </summary>
/// <remarks>
/// Odpowiedzi są odbierane przez <see cref="CanBusService.RawFrameReceived"/>, na wątku transportu,
/// a nie przez kolejkę wątku interfejsu: przy obciążonym dzienniku ramek kolejka potrafi opóźnić
/// odpowiedź poza limit czasu, mimo że dotarła na czas. W danej chwili oczekuje najwyżej jedno żądanie.
/// </remarks>
public class NodeLink : IDisposable
{
    private readonly CanBusService _bus;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _pendingLock = new();
    private readonly StreamAssembler _asm = new();
    private Pending? _pending;

    public byte NodeId { get; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMilliseconds(500);
    public int Retries { get; init; } = 2;

    private sealed class Pending(byte op, byte arg, bool expectsStream)
    {
        public byte Op { get; } = op;
        public byte Arg { get; } = arg;
        public bool ExpectsStream { get; } = expectsStream;
        public TaskCompletionSource<(ResponseMessage? Response, byte[]? Stream)> Done { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public NodeLink(CanBusService bus, byte nodeId)
    {
        _bus = bus;
        NodeId = nodeId;
        _bus.RawFrameReceived += OnRawFrame;
    }

    private void OnRawFrame(object? sender, CanFrame frame)
    {
        var id = CanId.Unpack(frame.Id);
        if (id.Node != NodeId) return;

        Pending? p;
        lock (_pendingLock) p = _pending;

        switch ((CanFunc)id.Func)
        {
            case CanFunc.Response:
                if (p is not null && id.Obj == p.Op && id.Arg == p.Arg)
                {
                    var r = EnvelopeCodec.ParseResponse(id, frame.Data);
                    // Żądanie strumieniowe kończy się odpowiedzią jednoramkową tylko przy błędzie.
                    if (!p.ExpectsStream || r.Status != StatusCode.Ok) p.Done.TrySetResult((r, null));
                }
                break;
            case CanFunc.Stream:
                byte[]? data;
                lock (_asm) data = _asm.Push(EnvelopeCodec.ParseStream(id, frame.Data));
                if (data is not null && p is { ExpectsStream: true } && id.Obj == p.Op && id.Arg == p.Arg)
                    p.Done.TrySetResult((null, data));
                break;
        }
    }

    private async Task<(ResponseMessage? Response, byte[]? Stream)> ExchangeAsync(
        byte op, string opName, byte arg, byte[] data, bool expectsStream, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var p = new Pending(op, arg, expectsStream);
                lock (_pendingLock) _pending = p;
                try
                {
                    await _bus.SendAsync(EnvelopeCodec.BuildRequest(NodeId, op, arg, data), ct).ConfigureAwait(false);
                    return await p.Done.Task.WaitAsync(Timeout, ct).ConfigureAwait(false);
                }
                catch (TimeoutException) when (attempt < Retries)
                {
                    // Wszystkie żądania tej warstwy są idempotentne, więc powtórzenie jest bezpieczne.
                }
                catch (TimeoutException)
                {
                    throw new NodeRequestException($"Węzeł 0x{NodeId:X2} nie odpowiedział na {opName} (ARG=0x{arg:X2}), liczba prób: {Retries + 1}.");
                }
                finally
                {
                    lock (_pendingLock) if (ReferenceEquals(_pending, p)) _pending = null;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    protected async Task<ResponseMessage> RequestAsync(byte op, string opName, byte arg = 0, byte[]? data = null, CancellationToken ct = default) =>
        (await ExchangeAsync(op, opName, arg, data ?? [], expectsStream: false, ct).ConfigureAwait(false)).Response!.Value;

    protected async Task<byte[]> RequestStreamAsync(byte op, string opName, byte arg = 0, CancellationToken ct = default)
    {
        var (response, stream) = await ExchangeAsync(op, opName, arg, [], expectsStream: true, ct).ConfigureAwait(false);
        if (stream is not null) return stream;
        throw new NodeRequestException($"Węzeł 0x{NodeId:X2} odrzucił {opName}: {response!.Value.Status}.", response.Value.Status);
    }

    protected static void EnsureOk(ResponseMessage r, string what)
    {
        if (r.Status != StatusCode.Ok)
            throw new NodeRequestException($"{what}: węzeł zwrócił {r.Status}.", r.Status);
    }

    // --- komendy uniwersalne -----------------------------------------------------------------------

    public async Task<DeviceIdentity> GetInfoAsync(CancellationToken ct = default) =>
        DeviceIdentity.Parse(await RequestStreamAsync((byte)UniversalOpcode.GetInfo, "GET_INFO", ct: ct).ConfigureAwait(false));

    public async Task<DeviceStatusReport> GetStatusAsync(CancellationToken ct = default)
    {
        var r = await RequestAsync((byte)UniversalOpcode.GetStatus, "GET_STATUS", ct: ct).ConfigureAwait(false);
        EnsureOk(r, "GET_STATUS");
        return DeviceStatusReport.Parse(r.Data);
    }

    /// <summary>Wymaga zdolności <see cref="DeviceCapability.StatusExt"/>.</summary>
    public async Task<DeviceStatusExt> GetStatusExtAsync(CancellationToken ct = default) =>
        DeviceStatusExt.Parse(await RequestStreamAsync((byte)UniversalOpcode.GetStatusExt, "GET_STATUS_EXT", ct: ct).ConfigureAwait(false));

    /// <summary>Wymaga zdolności <see cref="DeviceCapability.Counters"/>.</summary>
    public async Task<DeviceCounters> GetCountersAsync(CancellationToken ct = default) =>
        DeviceCounters.Parse(await RequestStreamAsync((byte)UniversalOpcode.GetCounters, "GET_COUNTERS", ct: ct).ConfigureAwait(false));

    public async Task<double> ReadParamAsync(ParamDescriptor p, CancellationToken ct = default) =>
        ParamCodec.Decode(p.Type, await ReadParamRawAsync(p.Id, p.Type, p.Name, ct).ConfigureAwait(false));

    /// <summary>Bajty wartości tak, jak wysłał je węzeł — bez zaokrągleń przeliczania na liczbę i z powrotem.</summary>
    public async Task<byte[]> ReadParamRawAsync(byte id, ParamValueType type, string name, CancellationToken ct = default)
    {
        var r = await RequestAsync((byte)UniversalOpcode.ReadParam, "READ_PARAM", id, ct: ct).ConfigureAwait(false);
        EnsureOk(r, $"Odczyt {name}");
        var size = ParamCodec.ByteSize(type);
        if (r.Data.Length < size)
            throw new NodeRequestException($"Odczyt {name}: odpowiedź krótsza niż typ parametru.");
        return r.Data[..size];
    }

    /// <summary>Zapis parametru; zwraca status węzła bez zgłaszania wyjątku, bo odmowa (np. <c>ERR_READONLY</c>) bywa oczekiwana.</summary>
    public Task<StatusCode> WriteParamAsync(ParamDescriptor p, double value, CancellationToken ct = default) =>
        WriteParamRawAsync(p.Id, ParamCodec.Encode(p.Type, value), ct);

    public async Task<StatusCode> WriteParamRawAsync(byte id, byte[] value, CancellationToken ct = default) =>
        (await RequestAsync((byte)UniversalOpcode.WriteParam, "WRITE_PARAM", id, value, ct).ConfigureAwait(false)).Status;

    public async Task SaveConfigAsync(CancellationToken ct = default) =>
        EnsureOk(await RequestAsync((byte)UniversalOpcode.SaveConfig, "SAVE_CONFIG", ct: ct).ConfigureAwait(false), "SAVE_CONFIG");

    /// <summary>Lista parametrów, które węzeł faktycznie odsłania. Rekord <c>param_entry</c>: [ID u8, TYPE u8, FLAGS u8].</summary>
    public async Task<IReadOnlyList<NodeParamEntry>> ListParamsAsync(CancellationToken ct = default)
    {
        var data = await RequestStreamAsync((byte)UniversalOpcode.ListParams, "LIST_PARAMS", ct: ct).ConfigureAwait(false);
        var list = new List<NodeParamEntry>();
        for (var i = 0; i + NodeParamEntry.Length <= data.Length; i += NodeParamEntry.Length)
        {
            // Kody param_type_codes warstwy wspólnej mają tę samą kolejność co ParamValueType.
            if (data[i + 1] <= (byte)ParamValueType.F32)
                list.Add(new NodeParamEntry(data[i], (ParamValueType)data[i + 1], data[i + 2]));
        }
        return list;
    }

    public void Dispose()
    {
        _bus.RawFrameReceived -= OnRawFrame;
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Pozycja odpowiedzi LIST_PARAMS.</summary>
public readonly record struct NodeParamEntry(byte Id, ParamValueType Type, byte Flags)
{
    public const int Length = 3;
    public bool IsWritable => (Flags & 0x01) != 0;
    public bool IsNonVolatile => (Flags & 0x02) != 0;
    public bool IsCalibration => (Flags & 0x04) != 0;
}
