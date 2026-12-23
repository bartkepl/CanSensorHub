using CanSensorHub.Core.Can;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.Mpcc.Protocol;

namespace CanSensorHub.Tools.MpccAfeCal.Node;

/// <summary>Sekwencyjna łączność z węzłem MPCC: komendy uniwersalne z <see cref="NodeLink"/> oraz odczyty potrzebne kalibracji AFE.</summary>
public sealed class MpccNodeLink(CanBusService bus, byte nodeId) : NodeLink(bus, nodeId)
{
    public Task<ResponseMessage> RequestAsync(MpccReqOp op, byte arg = 0, byte[]? data = null, CancellationToken ct = default) =>
        RequestAsync((byte)op, op.ToString(), arg, data, ct);

    public Task<byte[]> RequestStreamAsync(MpccReqOp op, byte arg = 0, CancellationToken ct = default) =>
        RequestStreamAsync((byte)op, op.ToString(), arg, ct);

    /// <summary>Napięcie wejścia AFE w mV po przeliczeniu przez współczynniki węzła; <c>null</c>, gdy kanał nie ma jeszcze ważnej próbki.</summary>
    public async Task<int?> ReadAdcMillivoltsAsync(int channel, CancellationToken ct = default)
    {
        var r = await RequestAsync(MpccReqOp.ReadAdc, (byte)channel, ct: ct).ConfigureAwait(false);
        if (r.Status == StatusCode.ErrNotReady) return null;
        EnsureOk(r, $"READ_ADC kanał {channel}");
        if (r.Data.Length < 4) throw new NodeRequestException($"READ_ADC kanał {channel}: odpowiedź bez wartości.");
        return BitConverter.ToInt32(r.Data, 0);
    }

    /// <summary>Temperatura płytki z STS31 — ta sama, której firmware używa w kompensacji temperaturowej AFE.</summary>
    public async Task<double?> ReadBoardTemperatureAsync(CancellationToken ct = default)
    {
        byte[] data;
        try
        {
            data = await RequestStreamAsync(MpccReqOp.ReadSensor, (byte)MpccSensor.Sts31Cpu, ct).ConfigureAwait(false);
        }
        catch (NodeRequestException ex) when (ex.Status is StatusCode.ErrSensorAbsent or StatusCode.ErrSensorFault or StatusCode.ErrNotReady)
        {
            return null;
        }
        // Rekord sensor_reading: [QTY u8, VALUE i32 LE, READING_STATUS u8].
        for (var i = 0; i + 6 <= data.Length; i += 6)
        {
            if (data[i] == (byte)MpccQuantity.Temp)
                return BitConverter.ToInt32(data, i + 1) * MpccTables.Quantities[MpccQuantity.Temp].Scale;
        }
        return null;
    }
}
