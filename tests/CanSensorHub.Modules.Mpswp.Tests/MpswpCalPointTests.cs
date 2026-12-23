using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.Mpswp.Protocol;

namespace CanSensorHub.Modules.Mpswp.Tests;

public class MpswpRegistryTests
{
    /// <summary>Liczby z MPSWP/protocol/device.yaml dla obrazu 4.0.</summary>
    [Fact]
    public void Maska_i_liczba_parametrow_odpowiadaja_obrazowi_4_0()
    {
        Assert.Equal(0x00487FFFu, MpswpCapabilities.Mask);
        Assert.Equal(86, MpswpParams.All.Count);
        Assert.Equal(86, MpswpParams.All.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void Kazdy_tor_kalibracji_ma_oba_wspolczynniki_oznaczone_jako_kalibracyjne()
    {
        foreach (var (quantity, (c0, c1)) in MpswpTables.CalibrationChannels)
        {
            var name = MpswpNames.Of(quantity);
            Assert.Contains(MpswpParams.All, p => p.Id == c0 && p.Name == $"CAL_{name}_C0" && p.Calibration);
            Assert.Contains(MpswpParams.All, p => p.Id == c1 && p.Name == $"CAL_{name}_C1" && p.Calibration);
        }
    }
}

public sealed class MpswpCalPointTests : IDisposable
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const byte Node = 0x01;
    private readonly ManualTime _time = new();
    private readonly SimulatedTransport _host;
    private readonly MpswpSimulator _sim;
    private readonly StreamAssembler _asm = new();
    private readonly List<ResponseMessage> _responses = [];
    private readonly List<EventMessage> _events = [];
    private byte[]? _stream;

    public MpswpCalPointTests()
    {
        var bus = new SimulatedCanBus();
        _host = bus.CreateEndpoint("host");
        _host.FrameReceived += (_, e) =>
        {
            var id = CanId.Unpack(e.Frame.Id);
            switch ((CanFunc)id.Func)
            {
                case CanFunc.Response: _responses.Add(EnvelopeCodec.ParseResponse(id, e.Frame.Data)); break;
                case CanFunc.Event: _events.Add(EnvelopeCodec.ParseEvent(id, e.Frame.Data)); break;
                case CanFunc.Stream: _stream = _asm.Push(EnvelopeCodec.ParseStream(id, e.Frame.Data)) ?? _stream; break;
            }
        };
        _sim = new MpswpSimulator(bus, Node, _time);
    }

    public void Dispose() => _sim.Dispose();

    private ResponseMessage Request(MpswpReqOp op, byte arg = 0, params byte[] data)
    {
        _responses.Clear();
        _host.SendAsync(EnvelopeCodec.BuildRequest(Node, (byte)op, arg, data));
        return Assert.Single(_responses);
    }

    private ResponseMessage CalPoint(MpswpQuantity q, CalPointKind point, int reference) =>
        Request(MpswpReqOp.CalPoint, (byte)q, CalPointCodec.BuildRequest(point, reference));

    private double Param(byte id) =>
        ParamCodec.Decode(MpswpParams.All.First(p => p.Id == id).Type, Request(MpswpReqOp.ReadParam, id).Data);

    private void Unlock() => Assert.Equal(StatusCode.Ok, Request(MpswpReqOp.WriteParam, MpswpParams.CalLockId, 0).Status);

    [Fact]
    public void Odmowy_w_kolejnosci_silnika_wsc_cal()
    {
        Assert.Equal(StatusCode.ErrBadParam, CalPoint(MpswpQuantity.Vdda, CalPointKind.A, 0).Status);
        Assert.Equal(StatusCode.ErrReadonly, CalPoint(MpswpQuantity.Temp, CalPointKind.A, 2200).Status);
        Unlock();
        Assert.Equal(StatusCode.ErrNotReady, CalPoint(MpswpQuantity.Temp, CalPointKind.A, 2200).Status);
        _time.Now += TimeSpan.FromSeconds(15);
        Assert.Equal(StatusCode.ErrNotReady, CalPoint(MpswpQuantity.Temp, CalPointKind.B, 2200).Status);
        Assert.Equal(StatusCode.Ok, CalPoint(MpswpQuantity.Temp, CalPointKind.A, 2200).Status);
        Assert.Equal(StatusCode.ErrOutOfRange, CalPoint(MpswpQuantity.Temp, CalPointKind.B, 2300).Status);
        Assert.Equal(1.0, Param(0x72));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Para_punktow_wyznacza_wspolczynniki_i_date(bool timeSet)
    {
        if (timeSet) Request(MpswpReqOp.SetTime, 0, 0, 0, 12, 23, 12, 26, 4);
        Unlock();
        _events.Clear();

        _time.Now += TimeSpan.FromSeconds(12);
        var probeA = CalPointResult.Parse(CalPoint(MpswpQuantity.Temp, CalPointKind.A, 0).Data).X;
        var a = CalPointResult.Parse(CalPoint(MpswpQuantity.Temp, CalPointKind.A, (int)(1.02 * probeA) + 50).Data);
        Assert.NotNull(a.Spread);

        _time.Now += TimeSpan.FromSeconds(130);
        // Średnia z 10 cykli przebiegu TEMP symulatora w chwili 12 s + 130 s.
        const double t = 142.0;
        var xB = Enumerable.Range(0, 10).Average(i => (22.0 + 3.0 * Math.Sin((t - i) / 30.0)) * 100);
        var b = CalPoint(MpswpQuantity.Temp, CalPointKind.B, (int)Math.Round(1.02 * xB + 50));

        Assert.Equal(StatusCode.Ok, b.Status);
        Assert.Equal(6, b.Data.Length);
        Assert.Equal([0x72, 0x71, MpswpParams.CalDateId],
            _events.Where(e => e.Code == (byte)MpswpEventCode.ConfigChanged).Select(e => e.Data[0]));
        Assert.Equal(1.02, Param(0x72), 2);
        Assert.InRange(Param(0x71), 0.3, 0.7);
        Assert.Equal(timeSet ? _time.Now.ToUnixTimeSeconds() : 0, Param(MpswpParams.CalDateId));
    }

    [Fact]
    public void Status_rozszerzony_zglasza_zrodlo_i_wiek_synchronizacji()
    {
        _host.SendAsync(EnvelopeCodec.BuildRequest(Node, (byte)MpswpReqOp.GetStatusExt));
        Assert.Equal(13, _stream!.Length);
        Assert.True(DeviceStatusExt.Parse(_stream).HasNoTimeSource);

        _host.SendAsync(EnvelopeCodec.BuildRequest(MpswpNodes.Broadcast, (byte)MpswpReqOp.SetTimeSync, 0xFE, new byte[4]));
        _time.Now += TimeSpan.FromSeconds(7);
        _host.SendAsync(EnvelopeCodec.BuildRequest(Node, (byte)MpswpReqOp.GetStatusExt));
        var ext = DeviceStatusExt.Parse(_stream);
        Assert.True(ext.TimeSourceIsHost);
        Assert.Equal(7, ext.TimeAgeS);
        Assert.False(ext.Err2Flags.HasFlag(DeviceErr2Flags.TimeUnsynced));
    }
}
