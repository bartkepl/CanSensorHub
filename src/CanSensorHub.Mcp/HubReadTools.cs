using System.ComponentModel;
using System.Globalization;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Protocol;
using ModelContextProtocol.Server;

namespace CanSensorHub.Mcp;

/// <summary>
/// Narzędzia odczytu. Na magistralę wysyłają wyłącznie komendy, które nie zmieniają stanu węzła.
/// Nazwy i argumenty są interfejsem: zmiana psuje zapisane procedury asystenta.
/// </summary>
[McpServerToolType]
public sealed class HubReadTools(IMcpHost host, BusGate gate)
{
    private const string NodeHelp = "Adres węzła, szesnastkowo z przedrostkiem 0x (np. \"0x05\") albo dziesiętnie.";
    private const string FuncHelp = "Klasa ramki: EVENT, REQUEST, RESPONSE, STREAM albo TELEMETRY.";
    private const int MaxFrames = 1000;
    private const int MaxWaitSeconds = 30;

    /// <summary>Czas na odpowiedzi czujników po RequestValuesAsync; węzeł odpowiada w dziesiątkach ms.</summary>
    private static readonly TimeSpan ValuesSettleTime = TimeSpan.FromMilliseconds(500);

    // --- stan Huba -----------------------------------------------------------------------------------

    public sealed record ConnectionInfo(bool Connected, string Kind, string? Description, bool Simulated, string? BusyWith, string HubVersion, int FramesInHistory);

    [McpServerTool(Name = "get_connection", ReadOnly = true, OpenWorld = false)]
    [Description("Stan połączenia Huba z magistralą CAN. simulated=true oznacza dane z symulatora, a nie z prawdziwych węzłów.")]
    public ConnectionInfo GetConnection() => new(host.Bus.IsConnected, host.Bus.Kind.ToString(), host.Bus.ConnectionDescription,
        host.Bus.Kind == ConnectionKind.Simulated, host.Bus.ReservedFor, HubMcpServer.HubVersion, host.Bus.HistorySnapshot.Count);

    public sealed record DeviceInfo(string Node, string Module, string Name, bool Online, string Description);

    [McpServerTool(Name = "list_devices", ReadOnly = true, OpenWorld = false)]
    [Description("Urządzenia dodane w Hubie: adres, rodzaj modułu, nazwa i to, czy węzeł nadaje. Węzeł na magistrali, którego operator nie dodał, tu się nie pojawi; widać go w get_frames.")]
    public async Task<IReadOnlyList<DeviceInfo>> ListDevices() =>
        (await host.GetDevicesAsync().ConfigureAwait(false))
        .Select(d => new DeviceInfo(Hex(d.Instance.NodeId), d.Module.ModuleId, d.Instance.InstanceName, d.Instance.IsOnline, d.Module.Summary))
        .ToList();

    // --- węzeł ---------------------------------------------------------------------------------------

    public sealed record NodeInfo(string Node, string? Module, string? DeviceType, string Firmware, int? BuildRevision, bool? DebugBuild,
        string? Hardware, string? Uid, int ProtocolVersion, int? ProfileVersion, string? Capabilities);

    [McpServerTool(Name = "get_node_info", ReadOnly = true, OpenWorld = false)]
    [Description("Tożsamość węzła (GET_INFO): rodzaj, wersja firmware, numer budowy, sprzęt, UID i zdolności. Działa także dla węzła niedodanego w Hubie.")]
    public Task<NodeInfo> GetNodeInfo([Description(NodeHelp)] string node, CancellationToken ct) =>
        WithNode(node, async (link, _) =>
        {
            var i = await link.GetInfoAsync(ct).ConfigureAwait(false);
            return new NodeInfo(Hex(link.NodeId), ModuleOf(i)?.ModuleId, i.DeviceType is { } t ? $"0x{t:X4}" : null,
                $"{i.FwMajor}.{i.FwMinor}", i.BuildRevision, i.HasExtendedInfo ? i.IsDebugBuild : null,
                i.HwMajor is null ? null : $"{i.HwMajor}.{i.HwMinor}", i.UidHex, i.ProtocolVersion, i.ProfileVersion,
                i.Capabilities is { } c ? DeviceCapabilityNames.Describe(c) : null);
        }, ct);

    public sealed record NodeStatus(string Node, string Sys, string Err, bool Critical, string PresentMask, string FaultMask, int HealthySensors,
        ExtendedStatus? Extended, DeviceCounters? Counters);

    public sealed record ExtendedStatus(string Err2, long UptimeSeconds, int BootCount, string LastCpuFault, string PostMask, string TimeSource, int? TimeAgeSeconds);

    [McpServerTool(Name = "get_status", ReadOnly = true, OpenWorld = false)]
    [Description("Stan węzła: flagi SYS i ERR, maski czujników obecnych i uszkodzonych oraz, jeśli węzeł je zgłasza, czas pracy, liczba startów, źródło czasu i liczniki łącza CAN.")]
    public Task<NodeStatus> GetStatus([Description(NodeHelp)] string node, CancellationToken ct) =>
        WithNode(node, async (link, _) =>
        {
            var info = await link.GetInfoAsync(ct).ConfigureAwait(false);
            var s = await link.GetStatusAsync(ct).ConfigureAwait(false);

            ExtendedStatus? extended = null;
            if (info.Supports(DeviceCapability.StatusExt) && await IfKnown(link.GetStatusExtAsync(ct)).ConfigureAwait(false) is { } e)
            {
                extended = new ExtendedStatus(e.Err2Flags.ToString(), e.UptimeS, e.BootCount, e.LastFaultCode.ToString(), $"0x{e.PostMask:X2}",
                    e.HasNoTimeSource ? "brak od startu" : e.TimeSourceIsHost ? "Hub" : Hex(e.TimeSource),
                    e.TimeAgeS == 0xFFFF ? null : e.TimeAgeS);
            }
            DeviceCounters? counters = info.Supports(DeviceCapability.Counters) ? await IfKnown(link.GetCountersAsync(ct)).ConfigureAwait(false) : null;

            return new NodeStatus(Hex(link.NodeId), s.SysFlags.ToString(), s.ErrFlags.ToString(), s.Critical,
                $"0x{s.Present:X4}", $"0x{s.Fault:X4}", s.NHealthy, extended, counters);
        }, ct);

    public sealed record ValueEntry(string Key, double? Value, string? Unit, double AgeSeconds);
    public sealed record NodeValues(string Node, string Module, bool Online, IReadOnlyList<ValueEntry> Values);

    [McpServerTool(Name = "get_values", ReadOnly = true, OpenWorld = false)]
    [Description("Ostatnie zmierzone wartości węzła dodanego w Hubie. Klucze AVG_* to telemetria kanałów, <CZUJNIK>_<WIELKOŚĆ> to odczyty czujników, STATUS_* to stan, FIX_* to położenie z GNSS. " +
                 "Wartość nieważna albo odrzucona przez węzeł nie jest zapisywana, więc zostaje poprzednia: zawsze sprawdzaj ageSeconds.")]
    public async Task<NodeValues> GetValues([Description(NodeHelp)] string node,
        [Description("true (domyślnie): najpierw odpytaj czujniki węzła. false: podaj tylko to, co już nadeszło, bez ruchu na magistrali.")] bool refresh = true,
        CancellationToken ct = default)
    {
        var address = ParseNode(node);
        var device = (await host.GetDevicesAsync().ConfigureAwait(false)).FirstOrDefault(d => d.Instance.NodeId == address)
            ?? throw new McpToolException($"Węzeł {Hex(address)} nie jest dodany w Hubie, więc jego ramki nie są dekodowane. Lista: list_devices; surowe ramki: get_frames.");
        if (refresh)
        {
            await gate.RunAsync(async _ =>
            {
                await device.Instance.RequestValuesAsync(ct).ConfigureAwait(false);
                await Task.Delay(ValuesSettleTime, ct).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
        }
        var now = DateTimeOffset.Now;
        return new NodeValues(Hex(address), device.Module.ModuleId, device.Instance.IsOnline, device.Instance.Values.Entries
            .Select(v => new ValueEntry(v.Key, Number(v.Value), v.Unit is "" or "-" ? null : v.Unit, Math.Round((now - v.Timestamp).TotalSeconds, 1)))
            .ToList());
    }

    public sealed record ParamValue(string Name, string Id, double? Value, string? Unit, double? Default, string? Error = null,
        double? Min = null, double? Max = null, string? Group = null, bool? ReadOnly = null, bool? Calibration = null, string? Description = null, IReadOnlyList<string>? Options = null);
    public sealed record NodeParams(string Node, string Module, IReadOnlyList<ParamValue> Params);

    [McpServerTool(Name = "read_params", ReadOnly = true, OpenWorld = false)]
    [Description("Parametry konfiguracji odczytane z węzła wraz z wartością domyślną z rejestru. Bez names zwraca wszystkie; pełny odczyt trwa do kilkunastu sekund.")]
    public Task<NodeParams> ReadParams([Description(NodeHelp)] string node,
        [Description("Nazwy parametrów, np. [\"TELEMETRY_PERIOD\"]. Można podać fragment zakończony gwiazdką, np. \"CAL_*\".")] string[]? names = null,
        [Description("true dodaje zakres, grupę, opis i dozwolone wartości.")] bool details = false,
        CancellationToken ct = default) =>
        WithNode(node, async (link, devices) =>
        {
            var info = await link.GetInfoAsync(ct).ConfigureAwait(false);
            var module = ModuleOf(info) ?? devices.FirstOrDefault(d => d.Instance.NodeId == link.NodeId)?.Module
                ?? throw new McpToolException($"Hub nie zna rejestru parametrów węzła {Hex(link.NodeId)} (typ {(info.DeviceType is { } t ? $"0x{t:X4}" : "niezgłoszony")}).");

            var selected = Select(module.Parameters, names);
            HashSet<byte>? exposed = null;
            if (info.Supports(DeviceCapability.ListParams))
            {
                try { exposed = (await link.ListParamsAsync(ct).ConfigureAwait(false)).Select(p => p.Id).ToHashSet(); }
                catch (NodeRequestException ex) when (ex.Status == StatusCode.ErrUnknownCmd) { } // odczyt każdego parametru i tak pokaże braki
            }

            var result = new List<ParamValue>();
            foreach (var p in selected)
            {
                gate.EnsureAvailable();
                double? value = null;
                string? error = null;
                if (exposed is not null && !exposed.Contains(p.Id))
                {
                    error = "ten firmware nie ma tego parametru";
                }
                else
                {
                    try { value = await link.ReadParamAsync(p, ct).ConfigureAwait(false); }
                    catch (NodeRequestException ex) when (ex.Status is not null) { error = ex.Status.ToString(); }
                }
                var row = new ParamValue(p.Name, $"0x{p.Id:X2}", Number(value, p.Type), p.Unit == "-" ? null : p.Unit, Number(p.Default), error);
                result.Add(details
                    ? row with
                    {
                        Min = Number(p.Min), Max = Number(p.Max), Group = p.Group, ReadOnly = p.IsReadOnly, Calibration = p.Calibration, Description = p.Description,
                        Options = p.Options?.Select(o => $"{o.Value}: {o.Label}").ToList(),
                    }
                    : row);
            }
            return new NodeParams(Hex(link.NodeId), module.ModuleId, result);
        }, ct);

    // --- ramki ---------------------------------------------------------------------------------------

    public sealed record FrameEntry(string Time, string Dir, string Func, string Node, string Obj, string Arg, string Data);
    public sealed record FrameList(int Matched, int Returned, IReadOnlyList<FrameEntry> Frames);

    [McpServerTool(Name = "get_frames", ReadOnly = true, OpenWorld = false)]
    [Description("Ramki CAN z historii Huba, od najstarszej. Gdy pasuje więcej niż limit, zwracane są najnowsze (matched podaje, ile pasowało). " +
                 "Obj i Arg to pola identyfikatora: kanał telemetrii, kod komendy albo źródło zdarzenia oraz argument.")]
    public FrameList GetFrames(
        [Description(NodeHelp + " Bez podania: wszystkie węzły.")] string? node = null,
        [Description(FuncHelp)] string? func = null,
        [Description("Pole OBJ, np. \"0x0B\".")] string? obj = null,
        [Description("Z ilu ostatnich sekund.")] double seconds = 10,
        [Description("Najwyżej tyle ramek (1–1000).")] int limit = 100)
    {
        if (limit is < 1 or > MaxFrames) throw new McpToolException($"limit musi mieścić się w zakresie 1–{MaxFrames}.");
        if (!(seconds is > 0 and <= 86_400)) throw new McpToolException("seconds musi być większe od 0 i nie większe niż 86400.");
        var filter = FrameFilter.Create(node, func, obj, null);
        var since = DateTimeOffset.Now - TimeSpan.FromSeconds(seconds);
        var matched = host.Bus.HistorySnapshot.Where(e => e.Timestamp >= since && filter.Matches(e.Id)).ToList();
        var frames = matched.Skip(matched.Count - Math.Min(limit, matched.Count)).Select(Describe).ToList();
        return new FrameList(matched.Count, frames.Count, frames);
    }

    public sealed record WaitResult(bool Received, double WaitedSeconds, FrameEntry? Frame);

    [McpServerTool(Name = "wait_for_frame", ReadOnly = true, OpenWorld = false)]
    [Description("Czeka na następną ramkę odebraną z magistrali, pasującą do filtra. received=false oznacza, że w podanym czasie nie nadeszła. Ramki wysłane przez Hub nie są brane pod uwagę.")]
    public async Task<WaitResult> WaitForFrame(
        [Description(NodeHelp + " Bez podania: dowolny węzeł.")] string? node = null,
        [Description(FuncHelp)] string? func = null,
        [Description("Pole OBJ, np. \"0x0B\".")] string? obj = null,
        [Description("Pole ARG, np. \"0x01\".")] string? arg = null,
        [Description("Jak długo czekać, w sekundach (najwyżej 30).")] double timeoutSeconds = 10,
        CancellationToken ct = default)
    {
        if (!(timeoutSeconds is > 0 and <= MaxWaitSeconds)) throw new McpToolException($"timeoutSeconds musi być większe od 0 i nie większe niż {MaxWaitSeconds}.");
        gate.EnsureConnected();
        var filter = FrameFilter.Create(node, func, obj, arg);
        var found = new TaskCompletionSource<CanFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(object? _, CanFrame f)
        {
            if (filter.Matches(CanId.Unpack(f.Id))) found.TrySetResult(f);
        }

        var started = DateTimeOffset.Now;
        host.Bus.RawFrameReceived += OnFrame;
        try
        {
            var frame = await found.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct).ConfigureAwait(false);
            return new WaitResult(true, Elapsed(), Describe(CanLogEntry.Create(frame, FrameDirection.Rx)));
        }
        catch (TimeoutException)
        {
            return new WaitResult(false, Elapsed(), null);
        }
        finally
        {
            host.Bus.RawFrameReceived -= OnFrame;
        }

        double Elapsed() => Math.Round((DateTimeOffset.Now - started).TotalSeconds, 2);
    }

    // --- pomocnicze ----------------------------------------------------------------------------------

    private async Task<T> WithNode<T>(string node, Func<NodeLink, IReadOnlyList<McpDevice>, Task<T>> action, CancellationToken ct)
    {
        var address = ParseNode(node);
        var devices = await host.GetDevicesAsync().ConfigureAwait(false);
        return await gate.RunAsync(async bus =>
        {
            using var link = new NodeLink(bus, address);
            return await action(link, devices).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Węzeł może deklarować zdolność, której jego obraz jeszcze nie obsługuje; brak odpowiedzi pozostaje błędem.</summary>
    private static async Task<T?> IfKnown<T>(Task<T> request) where T : struct
    {
        try { return await request.ConfigureAwait(false); }
        catch (NodeRequestException ex) when (ex.Status == StatusCode.ErrUnknownCmd) { return null; }
    }

    private IDeviceModuleDescriptor? ModuleOf(DeviceIdentity info) =>
        info.DeviceType is { } type ? host.Modules.FirstOrDefault(m => m.DeviceType == type) : null;

    private static IReadOnlyList<ParamDescriptor> Select(IReadOnlyList<ParamDescriptor> all, string[]? names)
    {
        if (names is not { Length: > 0 }) return all;
        var result = new List<ParamDescriptor>();
        foreach (var name in names)
        {
            var hits = name.EndsWith('*')
                ? all.Where(p => p.Name.StartsWith(name[..^1], StringComparison.OrdinalIgnoreCase)).ToList()
                : all.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) throw new McpToolException($"Rejestr nie zawiera parametru „{name}”.");
            result.AddRange(hits.Except(result));
        }
        return result;
    }

    private static byte ParseNode(string text)
    {
        var value = ParseByte(text, "node");
        if (value is CanId.NodeBroadcast or CanId.NodeUnconfigured)
            throw new McpToolException($"{Hex(value)} nie jest adresem pojedynczego węzła.");
        return value;
    }

    internal static byte ParseByte(string text, string name)
    {
        var t = text.Trim();
        var ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(t.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            : byte.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        return ok ? value : throw new McpToolException($"{name}: „{text}” nie jest liczbą 0–255 ani zapisem 0x00–0xFF.");
    }

    private static string Hex(byte b) => $"0x{b:X2}";

    /// <summary>JSON nie zna NaN ani nieskończoności, a mnożenie przez skalę zostawia szum na dalekich miejscach.</summary>
    private static double? Number(double value) => double.IsFinite(value) ? Math.Round(value, 9) : null;

    /// <summary>Wartość f32 w zapisie, który ma sens dla człowieka: 0.3, a nie 0.30000001192.</summary>
    private static double? Number(double? value, ParamValueType type) =>
        value is not { } v || !double.IsFinite(v) ? null
        : type == ParamValueType.F32 ? double.Parse(((float)v).ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
        : v;

    private static FrameEntry Describe(CanLogEntry e) => new(e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        e.Direction.ToString().ToUpperInvariant(), e.FuncName.ToUpperInvariant(), Hex(e.Id.Node), Hex(e.Id.Obj), Hex(e.Id.Arg), e.DataHex);

    private readonly record struct FrameFilter(byte? Node, byte? Func, byte? Obj, byte? Arg)
    {
        public static FrameFilter Create(string? node, string? func, string? obj, string? arg)
        {
            byte? funcValue = null;
            if (!string.IsNullOrWhiteSpace(func))
            {
                if (!Enum.GetNames<CanFunc>().Contains(func.Trim(), StringComparer.OrdinalIgnoreCase))
                    throw new McpToolException($"func: „{func}” — dozwolone: EVENT, REQUEST, RESPONSE, STREAM, TELEMETRY.");
                funcValue = (byte)Enum.Parse<CanFunc>(func.Trim(), ignoreCase: true);
            }
            return new FrameFilter(Optional(node, "node"), funcValue, Optional(obj, "obj"), Optional(arg, "arg"));
        }

        private static byte? Optional(string? text, string name) => string.IsNullOrWhiteSpace(text) ? null : ParseByte(text, name);

        public bool Matches(CanId id) =>
            (Node is null || id.Node == Node) && (Func is null || id.Func == Func) && (Obj is null || id.Obj == Obj) && (Arg is null || id.Arg == Arg);
    }
}
