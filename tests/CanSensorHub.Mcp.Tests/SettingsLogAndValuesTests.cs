using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGeigerProbe;
using CanSensorHub.Modules.CanGeigerProbe.Protocol;
using CanSensorHub.Modules.CanGnssNode;
using CanSensorHub.Modules.CanGnssNode.Protocol;

namespace CanSensorHub.Mcp.Tests;

public sealed class SettingsLogAndValuesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "csh-mcp-" + Guid.NewGuid().ToString("N"));
    private string File(string name) => Path.Combine(_dir, name);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Bez_pliku_serwer_jest_wylaczony_a_token_losowy()
    {
        var a = McpSettings.Load(File("mcp.json"));
        Assert.False(a.Enabled);
        Assert.Equal(64, a.Token.Length);
        Assert.NotEqual(a.Token, McpSettings.Load(File("mcp.json")).Token);
    }

    [Fact]
    public void Ustawienia_przechodza_przez_plik_a_uszkodzony_plik_wylacza_serwer()
    {
        var s = new McpSettings { Enabled = true, Port = 50001 };
        s.Save(File("mcp.json"));
        var loaded = McpSettings.Load(File("mcp.json"));
        Assert.Equal((true, 50001, s.Token), (loaded.Enabled, loaded.Port, loaded.Token));

        System.IO.File.WriteAllText(File("mcp.json"), "{ uszkodzony");
        Assert.False(McpSettings.Load(File("mcp.json")).Enabled);
        System.IO.File.WriteAllText(File("mcp.json"), """{"Enabled":true,"Port":80,"Token":""}""");
        var repaired = McpSettings.Load(File("mcp.json"));
        Assert.Equal((McpSettings.DefaultPort, 64), (repaired.Port, repaired.Token.Length));
    }

    [Fact]
    public void Dziennik_zapisuje_wiersz_na_wywolanie()
    {
        var log = new McpCallLog(File("dziennik.log"));
        log.Add(new McpCall(DateTimeOffset.Now, "get_status", "{}", true, "ok", 3, McpCallLog.NoConsentNeeded));
        log.Add(new McpCall(DateTimeOffset.Now, "get_status", "{}", false, "błąd", 3, McpCallLog.NoConsentNeeded));
        var lines = System.IO.File.ReadAllLines(File("dziennik.log"));
        Assert.Equal(2, lines.Length);
        Assert.Contains("błąd", lines[1]);
        Assert.Null(log.FileError);
    }

    /// <summary>Druga końcówka symulowanej magistrali udaje węzeł.</summary>
    private static async Task<(CanBusService Bus, ICanTransport Node)> BusWithNodeAsync()
    {
        var bus = new CanBusService();
        await bus.ConnectSimulatedAsync();
        return (bus, bus.SimulatedBus!.CreateEndpoint("węzeł"));
    }

    private static CanFrame Telemetry(byte node, byte channel, int raw, bool valid) =>
        new(new CanId((byte)CanFunc.Telemetry, node, channel, 0).Pack(), TelemetryRaw.Build(1, raw, 1, valid, false, 0));

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    [Fact]
    public async Task Geiger_zapisuje_wazna_telemetrie_w_magazynie()
    {
        var (bus, node) = await BusWithNodeAsync();
        using var owned = bus;
        using var client = new CanGeigerProbeDeviceClient(bus, 0x21);
        var info = CanGeigerProbeTables.Channels[CanGeigerProbeChannel.Cpm];
        await node.SendAsync(Telemetry(0x21, (byte)CanGeigerProbeChannel.TubeHv, 1, valid: false));
        await node.SendAsync(Telemetry(0x21, (byte)CanGeigerProbeChannel.Cpm, 250, valid: true));
        await Until(() => client.Values.Entries.Count > 0);
        var v = Assert.Single(client.Values.Entries);
        Assert.Equal(("AVG_CPM", 250 * info.Scale, info.Unit), (v.Key, v.Value, v.Unit));
    }

    [Fact]
    public async Task GNSS_zapisuje_polozenie_tylko_z_waznego_rozwiazania()
    {
        var (bus, node) = await BusWithNodeAsync();
        using var owned = bus;
        using var client = new CanGnssNodeDeviceClient(bus, 0x20);

        async Task SendFix(byte flags)
        {
            var d = new byte[32];
            BitConverter.GetBytes(100_000_000).CopyTo(d, 6);
            BitConverter.GetBytes(200_000_000).CopyTo(d, 10);
            d[26] = 9;
            d[31] = flags;
            for (var i = 0; i * 7 < d.Length; i++)
            {
                var part = d.AsSpan(i * 7, Math.Min(7, d.Length - i * 7));
                byte[] payload = [StreamHeaderBits.Build(i, (i + 1) * 7 >= d.Length), .. part];
                await node.SendAsync(new CanFrame(new CanId((byte)CanFunc.Stream, 0x20, (byte)CanGnssNodeReqOp.ReadFix, 0).Pack(), payload));
            }
        }

        await SendFix(0);
        await Until(() => client.Values.TryGet("FIX_VALID", out var v) && v == 0);
        Assert.Null(client.Values.TryGetWithTimestamp("FIX_LATITUDE"));

        await SendFix(1);
        await Until(() => client.Values.TryGet("FIX_AGE", out _));
        Assert.Equal((10.0, 20.0), (client.Values.TryGetWithTimestamp("FIX_LATITUDE")!.Value.Value, client.Values.TryGetWithTimestamp("FIX_LONGITUDE")!.Value.Value));
    }
}
