using CanSensorHub.Core.Can;
using CanSensorHub.Core.Logging;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.CanGnssNode.Protocol;

namespace CanSensorHub.Modules.CanGnssNode;

/// <summary>
/// GET_INFO reply. The four legacy fields (ProtocolVersion..Node) are always present; HwMajor.. appear
/// once the frame is long enough for the 21 B layout, DeviceType/ProfileVersion/Capabilities once it's
/// the full 28 B profile-2 frame (CanGnssNode has always been profile 2, but the decode is tolerant of a
/// short reply the same way MpswpDeviceInfo is, since the shared envelope doesn't know that in advance).
/// </summary>
public sealed record CanGnssNodeDeviceInfo(
    byte ProtocolVersion, byte FwMajor, byte FwMinor, byte Node,
    byte? HwMajor = null, byte? HwMinor = null, ushort? BuildRevision = null,
    CanGnssNodeInfoBuildFlags? BuildFlags = null, byte[]? Uid = null,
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

    /// <summary>Węzeł pod tym adresem zgłasza inny typ urządzenia niż ten moduł obsługuje.</summary>
    public bool DeviceTypeMismatch => DeviceType is { } dt && dt != CanGnssNodeInfo.DeviceType;

    public static CanGnssNodeDeviceInfo From(DeviceIdentity id) => new(
        id.ProtocolVersion, id.FwMajor, id.FwMinor, id.Node,
        id.HwMajor, id.HwMinor, id.BuildRevision,
        id.BuildFlags is { } bf ? (CanGnssNodeInfoBuildFlags)bf : null,
        id.Uid, id.DeviceType, id.ProfileVersion, id.Capabilities);
}

public sealed record CanGnssNodeRtcTime(int Second, int Minute, int Hour, int Day, int Month, int Year, int WeekDay);

/// <summary>READ_FIX (0x80) — spójna migawka ostatniego rozwiązania GNSS, 32 B (device.yaml's device_opcodes.READ_FIX).</summary>
public sealed record CanGnssNodeFixSnapshot(
    uint UnixTime, ushort Ms, double LatitudeDeg, double LongitudeDeg,
    double AltitudeEllipsoidM, double AltitudeMslM, double SpeedMs, double CourseDeg,
    byte Satellites, CanGnssNodeFixType FixType, double Hdop, byte AgeS,
    bool Valid, bool Averaged, bool Pps)
{
    public static CanGnssNodeFixSnapshot Parse(byte[] d)
    {
        var flags = d[31];
        return new CanGnssNodeFixSnapshot(
            UnixTime: BitConverter.ToUInt32(d, 0),
            Ms: BitConverter.ToUInt16(d, 4),
            LatitudeDeg: BitConverter.ToInt32(d, 6) * 0.0000001,
            LongitudeDeg: BitConverter.ToInt32(d, 10) * 0.0000001,
            AltitudeEllipsoidM: BitConverter.ToInt32(d, 14) * 0.01,
            AltitudeMslM: BitConverter.ToInt32(d, 18) * 0.01,
            SpeedMs: BitConverter.ToUInt16(d, 22) * 0.01,
            CourseDeg: BitConverter.ToUInt16(d, 24) * 0.01,
            Satellites: d[26],
            FixType: Enum.IsDefined(typeof(CanGnssNodeFixType), d[27]) ? (CanGnssNodeFixType)d[27] : CanGnssNodeFixType.None,
            Hdop: BitConverter.ToUInt16(d, 28) * 0.01,
            AgeS: d[30],
            Valid: (flags & 0x01) != 0, Averaged: (flags & 0x02) != 0, Pps: (flags & 0x04) != 0);
    }
}

/// <summary>GET_GNSS_TIME (0x81) — czas wzorcowy węzła, 7 B.</summary>
public sealed record CanGnssNodeGnssTime(uint UnixTime, ushort Ms, bool Fix, bool Pps, bool Holdover)
{
    public static CanGnssNodeGnssTime Parse(byte[] d) => new(
        BitConverter.ToUInt32(d, 0), BitConverter.ToUInt16(d, 4),
        (d[6] & 0x01) != 0, (d[6] & 0x02) != 0, (d[6] & 0x04) != 0);
}

/// <summary>GET_SKY (0x82) — stan odbioru, 8 B.</summary>
public sealed record CanGnssNodeSkyStatus(byte SatsInView, byte SatsUsed, byte Cn0Max, byte Cn0Avg, double Pdop, double Vdop)
{
    public static CanGnssNodeSkyStatus Parse(byte[] d) => new(
        d[0], d[1], d[2], d[3], BitConverter.ToUInt16(d, 4) * 0.01, BitConverter.ToUInt16(d, 6) * 0.01);
}

/// <summary>One quantity reading from READ_SENSOR — record_layouts.sensor_reading (6 B: QTY, VALUE, READING_STATUS), status ignored for display (CanGnssNode doesn't declare RANGE_LIMITS, so it's always OK in practice).</summary>
public sealed record CanGnssNodeSensorReading(CanGnssNodeQuantity Quantity, double Value, string Unit, byte Status);

/// <summary>GET_GNSS_DIAG (0x86) — diagnostyka odbiornika, 48 B LE (device.yaml's device_opcodes.GET_GNSS_DIAG). Pola z sentynelem "brak" są nullable.</summary>
public sealed record CanGnssNodeGnssDiag(
    bool Nmea, bool Pps, bool FixValid, bool CfgDone, bool CfgErr, bool Gbs, bool JamKnown, bool VersionKnown,
    CanGnssNodeFixType FixType, byte SatsUsed, byte SatsInView, byte SatsTracked,
    byte UsedGps, byte UsedGlonass, byte UsedGalileo, byte UsedBds, byte UsedQzss,
    byte Cn0Max, byte Cn0Avg, byte Cn0Top4, byte Jam,
    double Pdop, double Hdop, double Vdop, double? ErrHM, double? ErrVM,
    ushort? TtffS, ushort FixLosses, double FixAvailPct,
    double? ClockPpm, ushort? PpsJitterTicks, ushort PpsMissed, ushort? RmcDelayMs,
    byte? Baud, byte LinkLoadPct, ushort NmeaErr, ushort UartErr, ushort CmdFail, byte ModuleRestarts,
    bool? EasyEnabled, byte? EasyDays)
{
    public static CanGnssNodeGnssDiag Parse(byte[] d)
    {
        var flags = d[0];
        var jam = d[13];
        var errH = BitConverter.ToUInt16(d, 20);
        var errV = BitConverter.ToUInt16(d, 22);
        var ttff = BitConverter.ToUInt16(d, 24);
        var clockPpm = BitConverter.ToInt16(d, 30);
        var ppsJitter = BitConverter.ToUInt16(d, 32);
        var rmcDelay = BitConverter.ToUInt16(d, 36);
        var baud = d[38];
        var easy = d[47];
        return new(
            Nmea: (flags & 0x01) != 0, Pps: (flags & 0x02) != 0, FixValid: (flags & 0x04) != 0, CfgDone: (flags & 0x08) != 0,
            CfgErr: (flags & 0x10) != 0, Gbs: (flags & 0x20) != 0, JamKnown: (flags & 0x40) != 0, VersionKnown: (flags & 0x80) != 0,
            FixType: Enum.IsDefined(typeof(CanGnssNodeFixType), d[1]) ? (CanGnssNodeFixType)d[1] : CanGnssNodeFixType.None,
            SatsUsed: d[2], SatsInView: d[3], SatsTracked: d[4],
            UsedGps: d[5], UsedGlonass: d[6], UsedGalileo: d[7], UsedBds: d[8], UsedQzss: d[9],
            Cn0Max: d[10], Cn0Avg: d[11], Cn0Top4: d[12], Jam: jam,
            Pdop: BitConverter.ToUInt16(d, 14) * 0.01, Hdop: BitConverter.ToUInt16(d, 16) * 0.01, Vdop: BitConverter.ToUInt16(d, 18) * 0.01,
            ErrHM: errH == 65535 ? null : errH * 0.01, ErrVM: errV == 65535 ? null : errV * 0.01,
            TtffS: ttff == 65535 ? null : ttff, FixLosses: BitConverter.ToUInt16(d, 26), FixAvailPct: BitConverter.ToUInt16(d, 28) * 0.01,
            ClockPpm: clockPpm == -32768 ? null : clockPpm * 0.1, PpsJitterTicks: ppsJitter == 65535 ? null : ppsJitter,
            PpsMissed: BitConverter.ToUInt16(d, 34), RmcDelayMs: rmcDelay == 65535 ? null : rmcDelay,
            Baud: baud == 255 ? null : baud, LinkLoadPct: d[39],
            NmeaErr: BitConverter.ToUInt16(d, 40), UartErr: BitConverter.ToUInt16(d, 42), CmdFail: BitConverter.ToUInt16(d, 44),
            ModuleRestarts: d[46],
            EasyEnabled: easy == 255 ? null : (easy & 0x80) != 0, EasyDays: easy == 255 ? null : (byte)(easy & 0x03));
    }
}

/// <summary>GET_SATS (0x87) — jeden satelita, 6 B/rekord (device.yaml's device_opcodes.GET_SATS). Bez stanu nieba węzeł odpowiada ERR_NOT_READY (brak segmentów STREAM, patrz ResponseReceived).</summary>
public sealed record CanGnssNodeSatellite(CanGnssNodeGnssSystem System, bool Used, byte Prn, sbyte? ElevDeg, ushort? AzDeg, byte Cn0)
{
    public static CanGnssNodeSatellite Parse(ReadOnlySpan<byte> d)
    {
        var sysByte = d[0];
        var sys = Enum.IsDefined(typeof(CanGnssNodeGnssSystem), (byte)(sysByte & 0x0F)) ? (CanGnssNodeGnssSystem)(sysByte & 0x0F) : CanGnssNodeGnssSystem.Unknown;
        var elevRaw = unchecked((sbyte)d[2]);
        var az = BitConverter.ToUInt16(d.Slice(3, 2));
        return new(sys, (sysByte & 0x80) != 0, d[1], elevRaw == -128 ? null : elevRaw, az == 65535 ? null : az, d[5]);
    }
}

/// <summary>GET_GNSS_INFO (0x88) — łącze i konfiguracja odbiornika, 40 B LE (device.yaml's device_opcodes.GET_GNSS_INFO). CfgOk/CfgUnsupported/CfgFailed są maskami pozycji konfiguracji (bity jak w device.yaml, patrz CanGnssNodeTables).</summary>
public sealed record CanGnssNodeGnssInfo(byte? Baud, byte CfgState, ushort CfgOk, ushort CfgUnsupported, ushort CfgFailed, string Version)
{
    public static CanGnssNodeGnssInfo Parse(byte[] d)
    {
        var baud = d[0];
        var versionSpan = d.AsSpan(8, 32);
        var nullIdx = versionSpan.IndexOf((byte)0);
        var version = System.Text.Encoding.ASCII.GetString(nullIdx >= 0 ? versionSpan[..nullIdx] : versionSpan);
        return new(baud == 255 ? null : baud, d[1], BitConverter.ToUInt16(d, 2), BitConverter.ToUInt16(d, 4), BitConverter.ToUInt16(d, 6), version);
    }
}

/// <summary>
/// Typed request/response layer for one CanGnssNode instance, built on the shared envelope codec —
/// identical structure to MpswpDeviceClient/MpccDeviceClient. Etap 2a only (see CanGnssNodeProtocol.cs):
/// no READ_SENSOR/LIST_SENSORS/parameters, because the running E1 image doesn't report those
/// capabilities yet.
/// </summary>
public sealed class CanGnssNodeDeviceClient : IDisposable
{
    private readonly CanBusService _bus;
    private readonly StreamAssembler _asm = new();

    public byte NodeId { get; set; }
    /// <summary>Wartości w jednostkach protokołu (<c>Unit</c>), nie w jednostkach wyświetlania karty.</summary>
    public LiveValueStore Values { get; } = new();

    public event EventHandler<TelemetryRaw>? TelemetryReceived;
    public event EventHandler<ResponseMessage>? ResponseReceived;
    public event EventHandler<EventMessage>? EventReceived;
    public event EventHandler<CanGnssNodeDeviceInfo>? InfoReceived;
    public event EventHandler<DeviceStatusReport>? DeviceStatusReceived;
    public event EventHandler<DeviceCounters>? CountersReceived;
    public event EventHandler<CanGnssNodeRtcTime>? TimeReceived;
    public event EventHandler<CanGnssNodeFixSnapshot>? FixReceived;
    public event EventHandler<CanGnssNodeGnssTime>? GnssTimeReceived;
    public event EventHandler<CanGnssNodeSkyStatus>? SkyReceived;
    public event EventHandler<DeviceStatusExt>? StatusExtReceived;
    public event EventHandler<CanGnssNodeGnssDiag>? GnssDiagReceived;
    /// <summary>GET_SATS — lista pusta jest ważnym wynikiem tylko razem z Ok; ERR_NOT_READY (brak stanu nieba) dociera jako ResponseReceived, nie tutaj.</summary>
    public event EventHandler<IReadOnlyList<CanGnssNodeSatellite>>? SatsReceived;
    public event EventHandler<CanGnssNodeGnssInfo>? GnssInfoReceived;
    public event EventHandler<IReadOnlyDictionary<byte, (byte Type, byte Flags)>>? ParamsListReceived;
    public event EventHandler<IReadOnlyDictionary<byte, bool>>? ChannelsListReceived;
    public event EventHandler<IReadOnlyDictionary<byte, byte>>? SensorsListReceived;
    public event EventHandler<(CanGnssNodeSensor Sensor, IReadOnlyList<CanGnssNodeSensorReading> Readings)>? SensorReadingsReceived;
    public event EventHandler<byte>? SelfTestReceived;
    /// <summary>CAL_POINT response (RESPONSE, nie STREAM) — ARG niesie wielkość, więc dociera tu razem ze statusem (ERR_READONLY/ERR_NOT_READY/ERR_OUT_OF_RANGE/ERR_BAD_PARAM czytelne bez parsowania Data).</summary>
    public event EventHandler<(CanGnssNodeQuantity Quantity, StatusCode Status, CalPointResult Result)>? CalPointReceived;
    public event EventHandler<string>? Error;

    public CanGnssNodeDeviceClient(CanBusService bus, byte nodeId)
    {
        _bus = bus;
        NodeId = nodeId;
        _asm.TransferAbandoned += OnTransferAbandoned;
        _bus.FrameReceived += OnFrameReceived;
    }

    private void OnTransferAbandoned(object? sender, StreamTransferAbandoned a)
    {
        var op = Enum.IsDefined(typeof(CanGnssNodeReqOp), a.Obj) ? ((CanGnssNodeReqOp)a.Obj).ToString() : $"0x{a.Obj:X2}";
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
        if (t.Valid && CanGnssNodeTables.Channels.TryGetValue((CanGnssNodeChannel)t.Channel, out var info))
            Values.Set($"AVG_{CanGnssNodeNames.Of((CanGnssNodeChannel)t.Channel)}", t.Value * info.Scale, info.Unit);
        TelemetryReceived?.Invoke(this, t);
    }

    private void HandleResponse(ResponseMessage r)
    {
        if (r.Opcode == (byte)CanGnssNodeReqOp.GetStatus && r.Status == StatusCode.Ok)
        {
            var st = DeviceStatusReport.Parse(r.Data);
            Values.Set("STATUS_SYS", st.Sys);
            Values.Set("STATUS_ERR", st.Err);
            Values.Set("STATUS_NHEALTHY", st.NHealthy);
            Values.Set("STATUS_CRITICAL", st.Critical ? 1 : 0);
            DeviceStatusReceived?.Invoke(this, st);
        }
        else if (r.Opcode == (byte)CanGnssNodeReqOp.GetTime && r.Status == StatusCode.Ok && r.Data.Length >= 7)
        {
            TimeReceived?.Invoke(this, ParseTime(r.Data));
        }
        else if (r.Opcode == (byte)CanGnssNodeReqOp.GetGnssTime && r.Status == StatusCode.Ok && r.Data.Length >= 7)
        {
            GnssTimeReceived?.Invoke(this, CanGnssNodeGnssTime.Parse(r.Data));
        }
        else if (r.Opcode == (byte)CanGnssNodeReqOp.SelfTest && r.Status == StatusCode.Ok && r.Data.Length >= 1)
        {
            SelfTestReceived?.Invoke(this, r.Data[0]);
        }
        else if (r.Opcode == (byte)CanGnssNodeReqOp.CalPoint && Enum.IsDefined(typeof(CanGnssNodeQuantity), r.Arg))
        {
            var result = r.Status == StatusCode.Ok ? CalPointResult.Parse(r.Data) : default;
            CalPointReceived?.Invoke(this, ((CanGnssNodeQuantity)r.Arg, r.Status, result));
        }
        ResponseReceived?.Invoke(this, r);
    }

    private void HandleStream(StreamSegment seg)
    {
        var data = _asm.Push(seg);
        if (data is null) return;

        if (seg.Obj == (byte)CanGnssNodeReqOp.GetInfo && data.Length >= DeviceIdentity.Length4B)
        {
            // Dekodowanie ramki identyfikacyjnej należy do warstwy wspólnej — patrz MpswpDeviceClient.
            InfoReceived?.Invoke(this, CanGnssNodeDeviceInfo.From(DeviceIdentity.Parse(data)));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetCounters && data.Length >= 16)
        {
            CountersReceived?.Invoke(this, DeviceCounters.Parse(data));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.ReadFix && data.Length >= 32)
        {
            var fix = CanGnssNodeFixSnapshot.Parse(data);
            StoreFix(fix);
            FixReceived?.Invoke(this, fix);
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetSky && data.Length >= 8)
        {
            SkyReceived?.Invoke(this, CanGnssNodeSkyStatus.Parse(data));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetStatusExt && data.Length >= 13)
        {
            StatusExtReceived?.Invoke(this, DeviceStatusExt.Parse(data));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.ListParams)
        {
            // record_layouts.param_entry: ID u8, TYPE u8, FLAGS u8 — 3 B/rekord, bez dopełnienia segmentu.
            var map = new Dictionary<byte, (byte Type, byte Flags)>();
            for (var i = 0; i + 3 <= data.Length; i += 3)
                map[data[i]] = (data[i + 1], data[i + 2]);
            ParamsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.ListChannels)
        {
            // record_layouts.channel_entry: QUANTITY u8, FLAGS u8 (bit0 = aktywny) — 2 B/rekord.
            var map = new Dictionary<byte, bool>();
            for (var i = 0; i + 2 <= data.Length; i += 2)
                map[data[i]] = (data[i + 1] & 0x01) != 0;
            ChannelsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.ListSensors)
        {
            // record_layouts.sensor_entry: SENSOR u8, STATUS u8 (sensor_status_codes) — 2 B/rekord.
            var map = new Dictionary<byte, byte>();
            for (var i = 0; i + 2 <= data.Length; i += 2)
                map[data[i]] = data[i + 1];
            SensorsListReceived?.Invoke(this, map);
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.ReadSensor)
        {
            // record_layouts.sensor_reading: QTY u8, VALUE i32 LE, READING_STATUS u8 — 6 B/rekord.
            var readings = new List<CanGnssNodeSensorReading>();
            for (var i = 0; i + 6 <= data.Length; i += 6)
            {
                var qtyByte = data[i];
                var raw = BitConverter.ToInt32(data, i + 1);
                var status = data[i + 5];
                if (Enum.IsDefined(typeof(CanGnssNodeQuantity), qtyByte) && CanGnssNodeTables.Quantities.TryGetValue((CanGnssNodeQuantity)qtyByte, out var qi))
                    readings.Add(new CanGnssNodeSensorReading((CanGnssNodeQuantity)qtyByte, raw * qi.Scale, qi.Unit, status));
            }
            if (Enum.IsDefined(typeof(CanGnssNodeSensor), seg.Arg))
                foreach (var r in readings)
                    Values.Set($"{CanGnssNodeNames.Of((CanGnssNodeSensor)seg.Arg)}_{CanGnssNodeNames.Of(r.Quantity)}", r.Value, r.Unit);
            if (Enum.IsDefined(typeof(CanGnssNodeSensor), seg.Arg))
                SensorReadingsReceived?.Invoke(this, ((CanGnssNodeSensor)seg.Arg, readings));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetGnssDiag && data.Length >= 48)
        {
            GnssDiagReceived?.Invoke(this, CanGnssNodeGnssDiag.Parse(data));
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetSats)
        {
            var sats = new List<CanGnssNodeSatellite>();
            for (var i = 0; i + 6 <= data.Length; i += 6)
                sats.Add(CanGnssNodeSatellite.Parse(data.AsSpan(i, 6)));
            SatsReceived?.Invoke(this, sats);
        }
        else if (seg.Obj == (byte)CanGnssNodeReqOp.GetGnssInfo && data.Length >= 40)
        {
            GnssInfoReceived?.Invoke(this, CanGnssNodeGnssInfo.Parse(data));
        }
    }

    /// <summary>Położenie trafia do magazynu tylko z ważnego rozwiązania; poprzednie zostaje ze swoją chwilą odbioru.</summary>
    private void StoreFix(CanGnssNodeFixSnapshot fix)
    {
        Values.Set("FIX_VALID", fix.Valid ? 1 : 0);
        Values.Set("FIX_SATELLITES", fix.Satellites);
        if (!fix.Valid) return;
        Values.Set("FIX_LATITUDE", fix.LatitudeDeg, "°");
        Values.Set("FIX_LONGITUDE", fix.LongitudeDeg, "°");
        Values.Set("FIX_ALTITUDE_MSL", fix.AltitudeMslM, "m");
        Values.Set("FIX_SPEED", fix.SpeedMs, "m/s");
        Values.Set("FIX_COURSE", fix.CourseDeg, "°");
        Values.Set("FIX_HDOP", fix.Hdop);
        Values.Set("FIX_AGE", fix.AgeS, "s");
    }

    private static CanGnssNodeRtcTime ParseTime(byte[] d) => new(d[0], d[1], d[2], d[3], d[4], 2000 + d[5], d[6]);

    // --- requests (PC -> node) ---------------------------------------------------------------------

    private Task Send(CanGnssNodeReqOp op, byte arg = 0, ReadOnlyMemory<byte> data = default, CancellationToken ct = default)
        => _bus.SendAsync(EnvelopeCodec.BuildRequest(NodeId, (byte)op, arg, data.Span), ct);

    public Task PingAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.Ping, ct: ct);
    public Task GetInfoAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetInfo, ct: ct);
    public Task ReadAvgAsync(CanGnssNodeChannel channel, CancellationToken ct = default) => Send(CanGnssNodeReqOp.ReadAvg, (byte)channel, ct: ct);
    /// <summary>Odpytuje stan i wszystkie czujniki; wyniki trafiają do <see cref="Values"/>, gdy nadejdą.</summary>
    public async Task RequestValuesAsync(CancellationToken ct = default)
    {
        await GetStatusAsync(ct);
        await ReadFixAsync(ct);
        foreach (var s in Enum.GetValues<CanGnssNodeSensor>()) await ReadSensorAsync(s, ct);
    }

    public Task GetTimeAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetTime, ct: ct);
    public Task SetTimeAsync(int sec, int min, int hour, int day, int month, int year, int weekDay = 1, CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.SetTime, data: new byte[] { (byte)sec, (byte)min, (byte)hour, (byte)day, (byte)month, (byte)(year % 100), (byte)weekDay }, ct: ct);
    public Task GetStatusAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetStatus, ct: ct);
    public Task ResetAsync(CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.Reset, data: new byte[] { CommandGuard.Reset }, ct: ct);
    public Task EnterBootloaderAsync(CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.EnterBootloader, data: new byte[] { CommandGuard.EnterBootloader }, ct: ct);
    public Task GetCapabilitiesAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetCapabilities, ct: ct);
    public Task GetCountersAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetCounters, ct: ct);
    public Task ClearCountersAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.ClearCounters, ct: ct);

    public Task ReadParamAsync(byte paramId, CancellationToken ct = default) => Send(CanGnssNodeReqOp.ReadParam, paramId, ct: ct);
    public Task WriteParamAsync(ParamDescriptor param, double value, CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.WriteParam, param.Id, ParamCodec.Encode(param.Type, value), ct);
    public Task SaveConfigAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.SaveConfig, ct: ct);
    public Task LoadDefaultsAsync(CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.LoadDefaults, data: new byte[] { CommandGuard.LoadDefaults }, ct: ct);
    public Task ListParamsAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.ListParams, ct: ct);
    public Task ListChannelsAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.ListChannels, ct: ct);
    public Task ListSensorsAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.ListSensors, ct: ct);
    public Task ReadSensorAsync(CanGnssNodeSensor sensor, CancellationToken ct = default) => Send(CanGnssNodeReqOp.ReadSensor, (byte)sensor, ct: ct);
    public Task GetStatusExtAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetStatusExt, ct: ct);
    public Task SelfTestAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.SelfTest, ct: ct);
    public Task CalPointAsync(CanGnssNodeQuantity quantity, CalPointKind point, int reference, CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.CalPoint, (byte)quantity, CalPointCodec.BuildRequest(point, reference), ct);

    public Task ReadFixAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.ReadFix, ct: ct);
    public Task GetGnssTimeAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetGnssTime, ct: ct);
    public Task GetSkyAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetSky, ct: ct);
    /// <summary>GNSS_RESTART — guard 0xC5 obowiązkowy; cold/full cold gubią efemerydy, TTFF rośnie do minut.</summary>
    public Task GnssRestartAsync(CanGnssNodeGnssRestartKind kind, CancellationToken ct = default) =>
        Send(CanGnssNodeReqOp.GnssRestart, data: new byte[] { 0xC5, (byte)kind }, ct: ct);
    public Task GetGnssDiagAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetGnssDiag, ct: ct);
    public Task GetSatsAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetSats, ct: ct);
    public Task GetGnssInfoAsync(CancellationToken ct = default) => Send(CanGnssNodeReqOp.GetGnssInfo, ct: ct);

    public void Dispose()
    {
        _bus.FrameReceived -= OnFrameReceived;
    }
}
