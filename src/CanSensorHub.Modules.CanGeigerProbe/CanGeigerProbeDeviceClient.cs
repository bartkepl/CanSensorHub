using CanSensorHub.Core.Can;
using CanSensorHub.Core.Logging;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGeigerProbe.Protocol;

namespace CanSensorHub.Modules.CanGeigerProbe;

/// <summary>
/// GET_INFO reply — identical shape to MpswpDeviceInfo/CanGnssNodeDeviceInfo (see either for the full
/// rationale): legacy fields always present, extended/profile-2 fields once the frame is long enough.
/// </summary>
public sealed record CanGeigerProbeDeviceInfo(
    byte ProtocolVersion, byte FwMajor, byte FwMinor, byte Node,
    byte? HwMajor = null, byte? HwMinor = null, ushort? BuildRevision = null,
    CanGeigerProbeInfoBuildFlags? BuildFlags = null, byte[]? Uid = null,
    ushort? DeviceType = null, byte? ProfileVersion = null, uint? Capabilities = null)
{
    public bool HasExtendedInfo => HwMajor.HasValue;
    public string? UidHex => Uid is null ? null : Convert.ToHexString(Uid);

    public DeviceProfile Profile => ProfileVersion switch
    {
        >= (byte)DeviceProfile.Common => DeviceProfile.Common,
        _ when HwMajor.HasValue => DeviceProfile.Legacy21B,
        _ => DeviceProfile.Legacy4B,
    };

    public bool Supports(DeviceCapability capability) =>
        Capabilities is { } caps && (caps & (uint)capability) != 0;

    public bool DeviceTypeMismatch => DeviceType is { } dt && dt != CanGeigerProbeInfo.DeviceType;

    public static CanGeigerProbeDeviceInfo From(DeviceIdentity id) => new(
        id.ProtocolVersion, id.FwMajor, id.FwMinor, id.Node,
        id.HwMajor, id.HwMinor, id.BuildRevision,
        id.BuildFlags is { } bf ? (CanGeigerProbeInfoBuildFlags)bf : null,
        id.Uid, id.DeviceType, id.ProfileVersion, id.Capabilities);
}

public sealed record CanGeigerProbeRtcTime(int Second, int Minute, int Hour, int Day, int Month, int Year, int WeekDay);

/// <summary>READ_RAW_COUNTS (0x81) — surowy stan licznika LPTIM1 (zawijany u32) i czas od startu, 8 B.</summary>
public sealed record CanGeigerProbeRawCounts(uint Counts, uint ElapsedMs)
{
    public static CanGeigerProbeRawCounts Parse(byte[] d) => new(BitConverter.ToUInt32(d, 0), BitConverter.ToUInt32(d, 4));
}

/// <summary>GET_HV_STATUS (0x82) — stan generatora HV, 8 B.</summary>
public sealed record CanGeigerProbeHvStatus(CanGeigerProbeHvState State, byte LastFault, double HvMeasV, ushort PulsesPerS, double DutyPercent)
{
    public static CanGeigerProbeHvStatus Parse(byte[] d) => new(
        Enum.IsDefined(typeof(CanGeigerProbeHvState), d[0]) ? (CanGeigerProbeHvState)d[0] : CanGeigerProbeHvState.Off,
        d[1], BitConverter.ToUInt16(d, 2) * 0.1, BitConverter.ToUInt16(d, 4), BitConverter.ToUInt16(d, 6) * 0.01);
}

/// <summary>One quantity reading from READ_SENSOR — record_layouts.sensor_reading (6 B: QTY, VALUE, READING_STATUS).</summary>
public sealed record CanGeigerProbeSensorReading(CanGeigerProbeQuantity Quantity, double Value, string Unit, byte Status);

/// <summary>
/// Typed request/response layer for one CanGeigerProbe instance, built on the shared envelope codec —
/// identical structure to MpswpDeviceClient/CanGnssNodeDeviceClient. Scope: what the E1 image actually
/// reports via CAPABILITIES (TELEMETRY, RTC, BOOTLOADER, COUNTERS) plus its own READ_RAW_COUNTS/
/// GET_HV_STATUS — no READ_SENSOR/LIST_SENSORS/parameters/RESET_DOSE yet (see CanGeigerProbeProtocol.cs).
/// </summary>
public sealed class CanGeigerProbeDeviceClient : IDisposable
{
    private readonly CanBusService _bus;
    private readonly StreamAssembler _asm = new();

    public byte NodeId { get; set; }
    /// <summary>Wartości w jednostkach protokołu (<c>Unit</c>), nie w jednostkach wyświetlania karty.</summary>
    public LiveValueStore Values { get; } = new();

    public event EventHandler<TelemetryRaw>? TelemetryReceived;
    public event EventHandler<ResponseMessage>? ResponseReceived;
    public event EventHandler<EventMessage>? EventReceived;
    public event EventHandler<CanGeigerProbeDeviceInfo>? InfoReceived;
    public event EventHandler<DeviceStatusReport>? DeviceStatusReceived;
    public event EventHandler<DeviceCounters>? CountersReceived;
    public event EventHandler<CanGeigerProbeRtcTime>? TimeReceived;
    public event EventHandler<CanGeigerProbeRawCounts>? RawCountsReceived;
    public event EventHandler<CanGeigerProbeHvStatus>? HvStatusReceived;
    public event EventHandler<DeviceStatusExt>? StatusExtReceived;
    /// <summary>LIST_PARAMS — record_layouts.param_entry (ID, TYPE, FLAGS), keyed by ID. The ViewModel only needs "which IDs exist"; TYPE/FLAGS ride along for anyone who wants them later.</summary>
    public event EventHandler<IReadOnlyDictionary<byte, (byte Type, byte Flags)>>? ParamsListReceived;
    /// <summary>LIST_CHANNELS — record_layouts.channel_entry (QUANTITY, FLAGS bit0=active), keyed by quantity id.</summary>
    public event EventHandler<IReadOnlyDictionary<byte, bool>>? ChannelsListReceived;
    /// <summary>SELF_TEST response — POST_MASK-shaped result byte, 0 = everything passed.</summary>
    public event EventHandler<byte>? SelfTestReceived;
    /// <summary>LIST_SENSORS — record_layouts.sensor_entry (SENSOR, STATUS), keyed by sensor id.</summary>
    public event EventHandler<IReadOnlyDictionary<byte, byte>>? SensorsListReceived;
    public event EventHandler<(CanGeigerProbeSensor Sensor, IReadOnlyList<CanGeigerProbeSensorReading> Readings)>? SensorReadingsReceived;
    /// <summary>CAL_POINT response (RESPONSE, nie STREAM) — ARG niesie wielkość, więc dociera tu razem ze statusem (ERR_READONLY/ERR_NOT_READY/ERR_OUT_OF_RANGE/ERR_BAD_PARAM czytelne bez parsowania Data).</summary>
    public event EventHandler<(CanGeigerProbeQuantity Quantity, StatusCode Status, CalPointResult Result)>? CalPointReceived;
    public event EventHandler<string>? Error;

    public CanGeigerProbeDeviceClient(CanBusService bus, byte nodeId)
    {
        _bus = bus;
        NodeId = nodeId;
        _asm.TransferAbandoned += OnTransferAbandoned;
        _bus.FrameReceived += OnFrameReceived;
    }

    private void OnTransferAbandoned(object? sender, StreamTransferAbandoned a)
    {
        var op = Enum.IsDefined(typeof(CanGeigerProbeReqOp), a.Obj) ? ((CanGeigerProbeReqOp)a.Obj).ToString() : $"0x{a.Obj:X2}";
        var why = a.Reason == StreamAbandonReason.Timeout ? "przekroczony czas oczekiwania" : "nadszedł kolejny transfer";
        var missing = a.MissingIndices.Length > 0 ? string.Join(", ", a.MissingIndices) : "—";
        Error?.Invoke(this, $"Porzucono niekompletną odpowiedź {op} (ARG=0x{a.Arg:X2}): brak segmentów {missing}; {why}.");
    }

    private void OnFrameReceived(object? sender, CanFrame frame)
    {
        var id = CanId.Unpack(frame.Id);
        if (id.Node != NodeId) return;

        try
        {
            switch ((CanFunc)id.Func)
            {
                case CanFunc.Telemetry:
                    HandleTelemetry(EnvelopeCodec.ParseTelemetry(id, frame.Data));
                    break;
                case CanFunc.Response:
                    HandleResponse(EnvelopeCodec.ParseResponse(id, frame.Data));
                    break;
                case CanFunc.Stream:
                    HandleStream(EnvelopeCodec.ParseStream(id, frame.Data));
                    break;
                case CanFunc.Event:
                    EventReceived?.Invoke(this, EnvelopeCodec.ParseEvent(id, frame.Data));
                    break;
            }
        }
        catch (Exception ex)
        {
            Error?.Invoke(this, ex.Message);
        }
    }

    private void HandleTelemetry(TelemetryRaw t)
    {
        if (t.Valid && CanGeigerProbeTables.Channels.TryGetValue((CanGeigerProbeChannel)t.Channel, out var info))
            Values.Set($"AVG_{CanGeigerProbeNames.Of((CanGeigerProbeChannel)t.Channel)}", t.Value * info.Scale, info.Unit);
        TelemetryReceived?.Invoke(this, t);
    }

    private void HandleResponse(ResponseMessage r)
    {
        if (r.Opcode == (byte)CanGeigerProbeReqOp.GetStatus && r.Status == StatusCode.Ok)
        {
            var st = DeviceStatusReport.Parse(r.Data);
            Values.Set("STATUS_SYS", st.Sys);
            Values.Set("STATUS_ERR", st.Err);
            Values.Set("STATUS_NHEALTHY", st.NHealthy);
            Values.Set("STATUS_CRITICAL", st.Critical ? 1 : 0);
            DeviceStatusReceived?.Invoke(this, st);
        }
        else if (r.Opcode == (byte)CanGeigerProbeReqOp.GetTime && r.Status == StatusCode.Ok && r.Data.Length >= 7)
        {
            TimeReceived?.Invoke(this, ParseTime(r.Data));
        }
        else if (r.Opcode == (byte)CanGeigerProbeReqOp.SelfTest && r.Status == StatusCode.Ok && r.Data.Length >= 1)
        {
            SelfTestReceived?.Invoke(this, r.Data[0]);
        }
        else if (r.Opcode == (byte)CanGeigerProbeReqOp.CalPoint && Enum.IsDefined(typeof(CanGeigerProbeQuantity), r.Arg))
        {
            var result = r.Status == StatusCode.Ok ? CalPointResult.Parse(r.Data) : default;
            CalPointReceived?.Invoke(this, ((CanGeigerProbeQuantity)r.Arg, r.Status, result));
        }
        ResponseReceived?.Invoke(this, r);
    }

    private void HandleStream(StreamSegment seg)
    {
        var data = _asm.Push(seg);
        if (data is null) return;

        if (seg.Obj == (byte)CanGeigerProbeReqOp.GetInfo && data.Length >= DeviceIdentity.Length4B)
        {
            InfoReceived?.Invoke(this, CanGeigerProbeDeviceInfo.From(DeviceIdentity.Parse(data)));
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.GetCounters && data.Length >= 16)
        {
            CountersReceived?.Invoke(this, DeviceCounters.Parse(data));
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.ReadRawCounts && data.Length >= 8)
        {
            RawCountsReceived?.Invoke(this, CanGeigerProbeRawCounts.Parse(data));
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.GetHvStatus && data.Length >= 8)
        {
            HvStatusReceived?.Invoke(this, CanGeigerProbeHvStatus.Parse(data));
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.GetStatusExt && data.Length >= 13)
        {
            StatusExtReceived?.Invoke(this, DeviceStatusExt.Parse(data));
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.ListParams)
        {
            // record_layouts.param_entry: ID u8, TYPE u8, FLAGS u8 — 3 B/rekord, bez dopełnienia segmentu.
            var map = new Dictionary<byte, (byte Type, byte Flags)>();
            for (var i = 0; i + 3 <= data.Length; i += 3)
                map[data[i]] = (data[i + 1], data[i + 2]);
            ParamsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.ListChannels)
        {
            // record_layouts.channel_entry: QUANTITY u8, FLAGS u8 (bit0 = aktywny) — 2 B/rekord.
            var map = new Dictionary<byte, bool>();
            for (var i = 0; i + 2 <= data.Length; i += 2)
                map[data[i]] = (data[i + 1] & 0x01) != 0;
            ChannelsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.ListSensors)
        {
            // record_layouts.sensor_entry: SENSOR u8, STATUS u8 (sensor_status_codes) — 2 B/rekord.
            var map = new Dictionary<byte, byte>();
            for (var i = 0; i + 2 <= data.Length; i += 2)
                map[data[i]] = data[i + 1];
            SensorsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGeigerProbeReqOp.ReadSensor)
        {
            // record_layouts.sensor_reading: QTY u8, VALUE i32 LE, READING_STATUS u8 — 6 B/rekord.
            var readings = new List<CanGeigerProbeSensorReading>();
            for (var i = 0; i + 6 <= data.Length; i += 6)
            {
                var qtyByte = data[i];
                var raw = BitConverter.ToInt32(data, i + 1);
                var status = data[i + 5];
                if (Enum.IsDefined(typeof(CanGeigerProbeQuantity), qtyByte) && CanGeigerProbeTables.Quantities.TryGetValue((CanGeigerProbeQuantity)qtyByte, out var qi))
                    readings.Add(new CanGeigerProbeSensorReading((CanGeigerProbeQuantity)qtyByte, raw * qi.Scale, qi.Unit, status));
            }
            if (Enum.IsDefined(typeof(CanGeigerProbeSensor), seg.Arg))
                foreach (var r in readings)
                    Values.Set($"{CanGeigerProbeNames.Of((CanGeigerProbeSensor)seg.Arg)}_{CanGeigerProbeNames.Of((CanGeigerProbeChannel)r.Quantity)}", r.Value, r.Unit);
            if (Enum.IsDefined(typeof(CanGeigerProbeSensor), seg.Arg))
                SensorReadingsReceived?.Invoke(this, ((CanGeigerProbeSensor)seg.Arg, readings));
        }
    }

    private static CanGeigerProbeRtcTime ParseTime(byte[] d) => new(d[0], d[1], d[2], d[3], d[4], 2000 + d[5], d[6]);

    // --- requests (PC -> node) ---------------------------------------------------------------------

    private Task Send(CanGeigerProbeReqOp op, byte arg = 0, ReadOnlyMemory<byte> data = default, CancellationToken ct = default)
        => _bus.SendAsync(EnvelopeCodec.BuildRequest(NodeId, (byte)op, arg, data.Span), ct);

    public Task PingAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.Ping, ct: ct);
    public Task GetInfoAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetInfo, ct: ct);
    public Task ReadAvgAsync(CanGeigerProbeChannel channel, CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ReadAvg, (byte)channel, ct: ct);
    /// <summary>Odpytuje stan i wszystkie czujniki; wyniki trafiają do <see cref="Values"/>, gdy nadejdą.</summary>
    public async Task RequestValuesAsync(CancellationToken ct = default)
    {
        await GetStatusAsync(ct);
        foreach (var s in Enum.GetValues<CanGeigerProbeSensor>()) await ReadSensorAsync(s, ct);
    }

    public Task GetTimeAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetTime, ct: ct);
    public Task SetTimeAsync(int sec, int min, int hour, int day, int month, int year, int weekDay = 1, CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.SetTime, data: new byte[] { (byte)sec, (byte)min, (byte)hour, (byte)day, (byte)month, (byte)(year % 100), (byte)weekDay }, ct: ct);
    public Task GetStatusAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetStatus, ct: ct);
    public Task ResetAsync(CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.Reset, data: new byte[] { CommandGuard.Reset }, ct: ct);
    public Task EnterBootloaderAsync(CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.EnterBootloader, data: new byte[] { CommandGuard.EnterBootloader }, ct: ct);
    public Task GetCapabilitiesAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetCapabilities, ct: ct);
    public Task GetCountersAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetCounters, ct: ct);
    public Task ClearCountersAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ClearCounters, ct: ct);

    public Task ReadRawCountsAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ReadRawCounts, ct: ct);
    public Task GetHvStatusAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetHvStatus, ct: ct);

    public Task ReadParamAsync(byte paramId, CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ReadParam, paramId, ct: ct);
    public Task WriteParamAsync(ParamDescriptor param, double value, CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.WriteParam, param.Id, ParamCodec.Encode(param.Type, value), ct);
    public Task SaveConfigAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.SaveConfig, ct: ct);
    public Task LoadDefaultsAsync(CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.LoadDefaults, data: new byte[] { CommandGuard.LoadDefaults }, ct: ct);
    public Task ListParamsAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ListParams, ct: ct);
    public Task ListChannelsAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ListChannels, ct: ct);
    public Task GetStatusExtAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.GetStatusExt, ct: ct);
    public Task SelfTestAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.SelfTest, ct: ct);
    public Task ListSensorsAsync(CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ListSensors, ct: ct);
    public Task ReadSensorAsync(CanGeigerProbeSensor sensor, CancellationToken ct = default) => Send(CanGeigerProbeReqOp.ReadSensor, (byte)sensor, ct: ct);
    public Task CalPointAsync(CanGeigerProbeQuantity quantity, CalPointKind point, int reference, CancellationToken ct = default) =>
        Send(CanGeigerProbeReqOp.CalPoint, (byte)quantity, CalPointCodec.BuildRequest(point, reference), ct);

    public void Dispose()
    {
        _bus.FrameReceived -= OnFrameReceived;
    }
}
