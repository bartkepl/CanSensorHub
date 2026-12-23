using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Logging;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGnssNode;
using CanSensorHub.Modules.Mpswp;
using CanSensorHub.Modules.Mpswp.Protocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CanSensorHub.Mcp.Tests;

/// <summary>Prawdziwy klient MCP przez HTTP, klient urządzenia MPSWP i symulator węzła.</summary>
public sealed class HubMcpServerTests : IAsyncLifetime
{
    private const byte Address = 0x05;
    private const string Token = "0123456789abcdef0123456789abcdef";

    private sealed class Host : IMcpHost
    {
        public CanBusService Bus { get; } = new();
        public IReadOnlyList<IDeviceModuleDescriptor> Modules { get; } = [new MpswpModuleDescriptor(), new CanGnssNodeModuleDescriptor()];
        public List<McpDevice> Devices { get; } = [];
        public Task<IReadOnlyList<McpDevice>> GetDevicesAsync() => Task.FromResult<IReadOnlyList<McpDevice>>(Devices);
    }

    /// <summary>Karta urządzenia bez widoku: widok WPF wymaga wątku STA, a serwer z niego nie korzysta.</summary>
    private sealed class Card(CanBusService bus, byte node, string name) : IDeviceModuleInstance
    {
        private readonly MpswpSimulator _sim = new(bus.SimulatedBus!, node);
        private readonly MpswpDeviceClient _client = new(bus, node);
        public byte NodeId => node;
        public string InstanceName => name;
        public object View => throw new NotSupportedException();
        public string HeaderText => name;
        public bool IsOnline => true;
        public event EventHandler? HeaderChanged { add { } remove { } }
        public LiveValueStore Values => _client.Values;
        public Task RequestValuesAsync(CancellationToken ct = default) => _client.RequestValuesAsync(ct);
        public void Dispose()
        {
            _client.Dispose();
            _sim.Dispose();
        }
    }

    private readonly Host _host = new();
    private readonly List<McpCall> _calls = [];
    private readonly int _port = FreePort();
    private HubMcpServer _server = null!;
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _host.Bus.ConnectSimulatedAsync();
        _host.Devices.Add(new McpDevice(_host.Modules[0], new Card(_host.Bus, Address, "Stacja")));

        var log = new McpCallLog(path: null);
        log.Added += c => { lock (_calls) _calls.Add(c); };
        _server = new HubMcpServer(_host, log);
        await _server.StartAsync(_port, Token);
        _client = await ConnectAsync(Token);
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
        foreach (var d in _host.Devices) d.Instance.Dispose();
        _host.Bus.Dispose();
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private Task<McpClient> ConnectAsync(string token) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(HubMcpServer.UrlFor(_port)),
        TransportMode = HttpTransportMode.StreamableHttp,
        AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
    }));

    private static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private async Task<JsonElement> Call(string tool, object? args = null)
    {
        var r = await _client.CallToolAsync(tool, ToArgs(args));
        Assert.True(r.IsError != true, Text(r));
        return JsonDocument.Parse(Text(r)).RootElement;
    }

    private async Task<string> CallExpectingError(string tool, object? args = null)
    {
        var r = await _client.CallToolAsync(tool, ToArgs(args));
        Assert.True(r.IsError);
        return Text(r);
    }

    private static Dictionary<string, object?> ToArgs(object? args) =>
        args?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args)) ?? [];

    [Fact]
    public async Task Serwer_udostepnia_wylacznie_narzedzia_odczytu_z_ADR()
    {
        var tools = await _client.ListToolsAsync();
        Assert.Equal(["get_connection", "get_frames", "get_node_info", "get_status", "get_values", "list_devices", "read_params", "wait_for_frame"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.All(tools, t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
    }

    [Fact]
    public async Task Polaczenie_i_lista_urzadzen()
    {
        var c = await Call("get_connection");
        Assert.True(c.GetProperty("connected").GetBoolean());
        Assert.True(c.GetProperty("simulated").GetBoolean());

        var d = Assert.Single((await Call("list_devices")).EnumerateArray());
        Assert.Equal(("0x05", "MPSWP", "Stacja"), (d.GetProperty("node").GetString(), d.GetProperty("module").GetString(), d.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Tozsamosc_i_stan_wezla()
    {
        var info = await Call("get_node_info", new { node = "0x05" });
        Assert.Equal("MPSWP", info.GetProperty("module").GetString());
        Assert.Equal(24, info.GetProperty("uid").GetString()!.Length);
        Assert.Contains("TELEMETRY", info.GetProperty("capabilities").GetString());

        // Ten sam adres zapisany dziesiętnie.
        var status = await Call("get_status", new { node = "5" });
        Assert.Equal("0x05", status.GetProperty("node").GetString());
        Assert.False(status.GetProperty("critical").GetBoolean());
        Assert.True(status.GetProperty("extended").GetProperty("uptimeSeconds").GetInt64() >= 0);
    }

    [Fact]
    public async Task Wartosci_maja_jednostke_i_wiek()
    {
        var values = (await Call("get_values", new { node = "0x05" })).GetProperty("values").EnumerateArray().ToList();
        var sensor = values.First(v => v.GetProperty("key").GetString()!.EndsWith("_TEMP") && !v.GetProperty("key").GetString()!.StartsWith("AVG_"));
        Assert.Equal("°C", sensor.GetProperty("unit").GetString());
        Assert.InRange(sensor.GetProperty("value").GetDouble(), -60, 90);
        Assert.InRange(sensor.GetProperty("ageSeconds").GetDouble(), 0, 5);
        Assert.Contains(values, v => v.GetProperty("key").GetString() == "STATUS_SYS");
    }

    [Fact]
    public async Task Parametry_wybrane_po_nazwie_i_po_poczatku_nazwy()
    {
        var p = Assert.Single((await Call("read_params", new { node = "0x05", names = new[] { "TELEMETRY_PERIOD" }, details = true })).GetProperty("params").EnumerateArray());
        var registry = MpswpParams.All.Single(x => x.Name == "TELEMETRY_PERIOD");
        Assert.Equal(registry.Default, p.GetProperty("value").GetDouble());
        Assert.Equal(registry.Max, p.GetProperty("max").GetDouble());

        var cal = (await Call("read_params", new { node = "0x05", names = new[] { "CAL_*" } })).GetProperty("params").EnumerateArray().ToList();
        Assert.Equal(MpswpParams.All.Count(x => x.Name.StartsWith("CAL_")), cal.Count);
        Assert.All(cal, x => Assert.False(x.TryGetProperty("error", out _)));

        Assert.Contains("NIE_MA", await CallExpectingError("read_params", new { node = "0x05", names = new[] { "NIE_MA" } }));
    }

    [Fact]
    public async Task Ramki_sa_filtrowane_a_limit_zostawia_najnowsze()
    {
        await Call("get_node_info", new { node = "0x05" });
        await Call("get_status", new { node = "0x05" });

        var all = await Call("get_frames", new { node = "0x05", func = "request", seconds = 30 });
        var frames = all.GetProperty("frames").EnumerateArray().ToList();
        Assert.All(frames, f => Assert.Equal(("REQUEST", "TX", "0x05"), (f.GetProperty("func").GetString(), f.GetProperty("dir").GetString(), f.GetProperty("node").GetString())));

        var last = await Call("get_frames", new { node = "0x05", func = "REQUEST", seconds = 30, limit = 1 });
        Assert.True(last.GetProperty("matched").GetInt32() >= frames.Count);
        Assert.Equal(1, last.GetProperty("returned").GetInt32());
        Assert.Equal(0, (await Call("get_frames", new { node = "0x77" })).GetProperty("matched").GetInt32());
    }

    [Fact]
    public async Task Oczekiwanie_na_ramke_konczy_sie_ramka_albo_czasem()
    {
        var hit = await Call("wait_for_frame", new { node = "0x05", func = "TELEMETRY", timeoutSeconds = 15 });
        Assert.True(hit.GetProperty("received").GetBoolean());
        Assert.Equal("TELEMETRY", hit.GetProperty("frame").GetProperty("func").GetString());

        var miss = await Call("wait_for_frame", new { node = "0x77", timeoutSeconds = 0.3 });
        Assert.False(miss.GetProperty("received").GetBoolean());
    }

    [Fact]
    public async Task Bledy_docieraja_z_wyjasnieniem()
    {
        Assert.Contains("nie jest liczbą", await CallExpectingError("get_node_info", new { node = "piąty" }));
        Assert.Contains("nie jest adresem", await CallExpectingError("get_node_info", new { node = "0xFF" }));
        Assert.Contains("nie jest dodany", await CallExpectingError("get_values", new { node = "0x06" }));
        Assert.Contains("nie odpowiedział", await CallExpectingError("get_node_info", new { node = "0x77" }));

        using (_host.Bus.Reserve("wgrywanie firmware"))
            Assert.Contains("wgrywanie firmware", await CallExpectingError("get_status", new { node = "0x05" }));
        await Call("get_status", new { node = "0x05" });

        _host.Bus.Disconnect();
        Assert.Contains("nie jest połączony", await CallExpectingError("get_status", new { node = "0x05" }));
    }

    [Fact]
    public async Task Rownolegle_wywolania_nie_mieszaja_odpowiedzi()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => i % 2 == 0
            ? Call("read_params", new { node = "0x05", names = new[] { "TELEMETRY_PERIOD" } })
            : Call("get_status", new { node = "0x05" })));
        Assert.All(results.Where((_, i) => i % 2 == 0), r => Assert.Single(r.GetProperty("params").EnumerateArray()));
    }

    [Fact]
    public async Task Dziennik_zawiera_wywolania_udane_i_nieudane()
    {
        await Call("get_status", new { node = "0x05" });
        await CallExpectingError("get_status", new { node = "x" });
        lock (_calls)
        {
            var status = _calls.Where(c => c.Tool == "get_status").ToList();
            Assert.Equal([true, false], status.Select(c => c.Ok));
            Assert.Equal("{\"node\":\"0x05\"}", status[0].Arguments);
        }
    }

    // --- zabezpieczenia ------------------------------------------------------------------------------

    private async Task<HttpStatusCode> Post(string? token, Action<HttpRequestMessage>? change = null)
    {
        using var http = new HttpClient();
        using var m = new HttpRequestMessage(HttpMethod.Post, HubMcpServer.UrlFor(_port))
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json"),
        };
        m.Headers.Accept.ParseAdd("application/json");
        m.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null) m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        change?.Invoke(m);
        using var r = await http.SendAsync(m);
        return r.StatusCode;
    }

    [Fact]
    public async Task Zadania_bez_tokenu_z_przegladarki_i_pod_obca_nazwa_sa_odrzucane()
    {
        Assert.Equal(HttpStatusCode.OK, await Post(Token));
        Assert.Equal(HttpStatusCode.Unauthorized, await Post(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Post(Token[..^1] + "0"));
        Assert.Equal(HttpStatusCode.Forbidden, await Post(Token, m => m.Headers.Add("Origin", "https://example.com")));
        Assert.Equal(HttpStatusCode.Forbidden, await Post(Token, m => m.Headers.Host = $"example.com:{_port}"));
        lock (_calls) Assert.Equal(4, _calls.Count(c => c.Tool.StartsWith("(odrzucone")));
    }

    [Fact]
    public async Task Nowy_token_uniewaznia_poprzedni_od_razu()
    {
        const string other = "ffffffffffffffffffffffffffffffff";
        _server.SetToken(other);
        Assert.Equal(HttpStatusCode.Unauthorized, await Post(Token));
        Assert.Equal(HttpStatusCode.OK, await Post(other));
    }

    [Fact]
    public async Task Port_nasluchuje_tylko_na_petli_zwrotnej()
    {
        var external = Dns.GetHostAddresses(Dns.GetHostName()).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (external is null) return; // komputer bez sieci
        using var tcp = new TcpClient();
        await Assert.ThrowsAnyAsync<Exception>(() => tcp.ConnectAsync(external, _port).WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Zatrzymanie_zwalnia_port_a_ponowny_start_dziala()
    {
        await _server.StopAsync();
        Assert.False(_server.IsRunning);
        await Assert.ThrowsAsync<HttpRequestException>(() => Post(Token));
        await _server.StartAsync(_port, Token);
        Assert.Equal(HttpStatusCode.OK, await Post(Token));
    }
}
