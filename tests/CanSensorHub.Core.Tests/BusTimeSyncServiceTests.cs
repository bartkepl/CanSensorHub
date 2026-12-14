using CanSensorHub.Core.Can;
using CanSensorHub.Core.Time;
using Xunit;

namespace CanSensorHub.Core.Tests;

public class TimeSyncCodecTests
{
    [Fact]
    public void BuildHostPayload_koduje_UNIX_MS_i_QUALITY_zero()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_765_000_000_123);
        var payload = TimeSyncCodec.BuildHostPayload(now);

        Assert.Equal(7, payload.Length);
        Assert.Equal((uint)now.ToUnixTimeSeconds(), BitConverter.ToUInt32(payload, 0));
        Assert.Equal((ushort)now.Millisecond, BitConverter.ToUInt16(payload, 4));
        Assert.Equal(0, payload[6]);
    }
}

public class BusTimeSyncServiceTests
{
    // Dysponuje serwis w każdym teście — konstruktor startuje Timer co 1 s (odświeżenie StatusText/wysyłka),
    // a nieusunięty tykałby dalej na wątku puli po zakończeniu testu i mógłby wywołać SendNowAsync() na
    // rozłączonej CanBusService (wyjątek na wątku Timer-a).
    private static BusTimeSyncService CreateService(out ManualTimeProvider time)
    {
        time = new ManualTimeProvider();
        return new BusTimeSyncService(new CanBusService(), time);
    }

    [Theory]
    [InlineData(BusTimeSyncService.SourceUnspecified)]
    [InlineData(BusTimeSyncService.SourceHost)]
    [InlineData(BusTimeSyncService.SourceNone)]
    public void HandleHeardFrame_ignoruje_zrodla_niewezlowe(byte arg)
    {
        using var service = CreateService(out _);
        service.HandleHeardFrame(arg, new byte[] { 0, 0, 0, 0, 0, 0, 0x01 }); // FIX=1, ale zrodlo nie jest wezlem

        Assert.Null(service.LastHeardFixSource);
        Assert.False(service.IsYielding);
    }

    [Fact]
    public void HandleHeardFrame_ignoruje_zrodlo_wezlowe_bez_FIX()
    {
        using var service = CreateService(out _);
        service.PeriodSeconds = 10;
        service.HandleHeardFrame(0x20, new byte[] { 0, 0, 0, 0, 0, 0, 0x00 }); // QUALITY=0, brak FIX

        Assert.Null(service.LastHeardFixSource);
        Assert.False(service.IsYielding);
    }

    [Fact]
    public void HandleHeardFrame_zrodlo_wezlowe_z_FIX_wlacza_ustepowanie()
    {
        using var service = CreateService(out _);
        service.PeriodSeconds = 10;
        service.HandleHeardFrame(0x20, new byte[] { 0, 0, 0, 0, 0, 0, 0x03 }); // FIX+PPS

        Assert.Equal((byte)0x20, service.LastHeardFixSource);
        Assert.True(service.LastHeardPps);
        Assert.False(service.LastHeardHoldover);
        Assert.True(service.IsYielding);
    }

    [Fact]
    public void IsYielding_wygasa_po_dwoch_wlasnych_okresach()
    {
        using var service = CreateService(out var time);
        service.PeriodSeconds = 10; // SilencePeriods = 2 => okno 20 s
        service.HandleHeardFrame(0x20, new byte[] { 0, 0, 0, 0, 0, 0, 0x01 });
        Assert.True(service.IsYielding);

        time.Advance(TimeSpan.FromSeconds(19));
        Assert.True(service.IsYielding);

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(service.IsYielding);
    }

    [Fact]
    public void ShouldSendNow_false_gdy_wylaczone()
    {
        using var service = CreateService(out _);
        service.PeriodSeconds = 0;
        Assert.False(service.ShouldSendNow());
    }

    [Fact]
    public void ShouldSendNow_false_podczas_ustepowania_mimo_uplyniecia_okresu()
    {
        using var service = CreateService(out var time);
        service.PeriodSeconds = 10;
        service.HandleHeardFrame(0x20, new byte[] { 0, 0, 0, 0, 0, 0, 0x01 });
        time.Advance(TimeSpan.FromSeconds(15)); // okres uplynal, ale wezel wciaz "trzyma" czas (okno 20 s)

        Assert.False(service.ShouldSendNow());
    }

    [Fact]
    public void ShouldSendNow_true_po_uplywie_okresu_bez_lepszego_zrodla()
    {
        using var service = CreateService(out var time);
        service.PeriodSeconds = 10;
        Assert.True(service.ShouldSendNow()); // nigdy nie wyslano — okres "uplynal" od DateTimeOffset.MinValue

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(service.ShouldSendNow());
    }

    [Fact]
    public void StatusText_opisuje_wylaczone_hosta_i_ustepowanie()
    {
        using var service = CreateService(out _);
        Assert.Contains("wyłączone", service.StatusText);

        service.PeriodSeconds = 10;
        Assert.Contains("host", service.StatusText);

        service.HandleHeardFrame(0x20, new byte[] { 0, 0, 0, 0, 0, 0, 0x01 });
        Assert.Contains("0x20", service.StatusText);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(TimeSpan by) => Now += by;
    }
}
