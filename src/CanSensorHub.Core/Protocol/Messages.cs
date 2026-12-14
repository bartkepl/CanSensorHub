using System.Linq;
using CanSensorHub.Core.Can;

namespace CanSensorHub.Core.Protocol;

/// <summary>Envelope-level decode of any frame, independent of module-specific tables.</summary>
public readonly record struct ResponseMessage(byte Node, byte Opcode, byte Arg, StatusCode Status, byte[] Data);

public readonly record struct StreamSegment(byte Node, byte Obj, byte Arg, int Index, bool Last, byte[] Payload);

public readonly record struct EventMessage(byte Node, byte Source, byte Code, byte[] Data);

public readonly record struct RequestMessage(byte Node, byte Opcode, byte Arg, byte[] Data);

/// <summary>
/// Raw telemetry payload layout (max 8 bytes), identical for every module:
///   [0] seq u8, [1] flags u8 (bit0=valid, bits[4:1]=source count, bit5=clamped, bit6=range warn,
///   bit7=range err dropped), [2:5] value i32 LE, [6:7] qual u16 LE.
/// RangeWarn/RangeErrDropped are aggregated (OR'd) across every sensor contributing to this channel's
/// fusion — see MPSWP's LPL/UPL (process) / LTL/UTL (transducer) limits, modelled on HART cmd 48.
/// </summary>
public readonly record struct TelemetryRaw(byte Node, byte Channel, byte Seq, int Value, byte Flags, ushort Qual)
{
    public bool Valid => (Flags & 0x01) != 0;
    public bool Clamped => (Flags & 0x20) != 0;
    public bool RangeWarn => (Flags & 0x40) != 0;
    public bool RangeErrDropped => (Flags & 0x80) != 0;
    public int SourceCount => (Flags >> 1) & 0x0F;

    public static TelemetryRaw Parse(byte node, byte channel, ReadOnlySpan<byte> data)
    {
        byte seq = data.Length > 0 ? data[0] : (byte)0;
        byte flags = data.Length > 1 ? data[1] : (byte)0;
        int value = data.Length >= 6 ? BitConverter.ToInt32(data.Slice(2, 4)) : 0;
        ushort qual = data.Length >= 8 ? BitConverter.ToUInt16(data.Slice(6, 2)) : (ushort)0;
        return new TelemetryRaw(node, channel, seq, value, flags, qual);
    }

    public static byte[] Build(byte seq, int value, int nSensors, bool valid, bool clamped, ushort qual,
        bool rangeWarn = false, bool rangeErrDropped = false)
    {
        byte flags = 0;
        if (valid) flags |= 0x01;
        flags |= (byte)((nSensors & 0x0F) << 1);
        if (clamped) flags |= 0x20;
        if (rangeWarn) flags |= 0x40;
        if (rangeErrDropped) flags |= 0x80;
        var buf = new byte[8];
        buf[0] = seq;
        buf[1] = flags;
        BitConverter.GetBytes(value).CopyTo(buf, 2);
        BitConverter.GetBytes(qual).CopyTo(buf, 6);
        return buf;
    }
}

/// <summary>
/// Subsystem status snapshot (GET_STATUS response / CRITICAL_ALARM payload) — identical 7-byte layout
/// for every module (modelled on HART command 48):
///   [0] SYS u8, [1] ERR u8, [2:3] PRESENT u16 LE, [4:5] FAULT u16 LE, [6] NHEALTHY u8.
/// PRESENT/FAULT are bitmaps positional against each module's own sensor id ordering.
/// </summary>
public readonly record struct DeviceStatusReport(byte Sys, byte Err, ushort Present, ushort Fault, byte NHealthy)
{
    public bool Critical => (Err & 0x01) != 0;
    public DeviceSysFlags SysFlags => (DeviceSysFlags)Sys;
    public DeviceErrFlags ErrFlags => (DeviceErrFlags)Err;

    public static DeviceStatusReport Parse(ReadOnlySpan<byte> data)
    {
        byte sys = data.Length > 0 ? data[0] : (byte)0;
        byte err = data.Length > 1 ? data[1] : (byte)0;
        ushort present = data.Length >= 4 ? BitConverter.ToUInt16(data.Slice(2, 2)) : (ushort)0;
        ushort fault = data.Length >= 6 ? BitConverter.ToUInt16(data.Slice(4, 2)) : (ushort)0;
        byte nHealthy = data.Length > 6 ? data[6] : (byte)0;
        return new DeviceStatusReport(sys, err, present, fault, nHealthy);
    }
}

/// <summary>
/// GET_COUNTERS reply — link-layer diagnostic counters, identical 16-byte layout for every node
/// (CanBusCommon/protocol/common.yaml's <c>counters_layout</c>), sent as a STREAM transfer (no
/// record structure, segments filled to 7 B each):
///   [0:3] RX_FRAMES u32 LE, [4:7] TX_FRAMES u32 LE, [8:9] TX_DROPPED u16 LE,
///   [10:11] RX_DROPPED u16 LE, [12:13] BUSOFF u16 LE, [14:15] I2C_ERR u16 LE.
/// </summary>
public readonly record struct DeviceCounters(uint RxFrames, uint TxFrames, ushort TxDropped, ushort RxDropped, ushort Busoff, ushort I2cErr)
{
    public static DeviceCounters Parse(ReadOnlySpan<byte> data)
    {
        uint rxFrames = data.Length >= 4 ? BitConverter.ToUInt32(data.Slice(0, 4)) : 0;
        uint txFrames = data.Length >= 8 ? BitConverter.ToUInt32(data.Slice(4, 4)) : 0;
        ushort txDropped = data.Length >= 10 ? BitConverter.ToUInt16(data.Slice(8, 2)) : (ushort)0;
        ushort rxDropped = data.Length >= 12 ? BitConverter.ToUInt16(data.Slice(10, 2)) : (ushort)0;
        ushort busoff = data.Length >= 14 ? BitConverter.ToUInt16(data.Slice(12, 2)) : (ushort)0;
        ushort i2cErr = data.Length >= 16 ? BitConverter.ToUInt16(data.Slice(14, 2)) : (ushort)0;
        return new DeviceCounters(rxFrames, txFrames, txDropped, rxDropped, busoff, i2cErr);
    }
}

/// <summary>
/// GET_STATUS_EXT reply (common_practice_opcode 0x20, capability STATUS_EXT) — identical 13-byte layout
/// for every node (CanBusCommon/protocol/common.yaml's <c>status_ext_layout</c>), sent as a STREAM
/// transfer (no record structure, segments filled to 7 B each):
///   [0] SYS2 u8 (reserved — common layer defines no bits yet), [1] ERR2 u8 (<see cref="DeviceErr2Flags"/>),
///   [2:5] UPTIME_S u32 LE, [6:7] BOOT_COUNT u16 LE, [8] LAST_FAULT u8 (<see cref="CpuFaultCode"/>),
///   [9] POST_MASK u8 (device-specific bits, from device.yaml), [10] TIME_SOURCE u8 (time_sync.source_arg;
///   0xFF = no sync since boot), [11:12] TIME_AGE_S u16 LE (seconds since last accepted sync, saturating;
///   0xFFFF also means "never").
/// </summary>
public readonly record struct DeviceStatusExt(byte Sys2, byte Err2, uint UptimeS, ushort BootCount, byte LastFault, byte PostMask, byte TimeSource, ushort TimeAgeS)
{
    public DeviceErr2Flags Err2Flags => (DeviceErr2Flags)Err2;
    public CpuFaultCode LastFaultCode => Enum.IsDefined(typeof(CpuFaultCode), LastFault) ? (CpuFaultCode)LastFault : CpuFaultCode.None;
    /// <summary>No synchronization accepted since boot.</summary>
    public bool HasNoTimeSource => TimeSource == 0xFF;
    /// <summary>This host is the bus's time source (time_sync.source_arg.HOST = 0xFE).</summary>
    public bool TimeSourceIsHost => TimeSource == 0xFE;

    public static DeviceStatusExt Parse(ReadOnlySpan<byte> data)
    {
        byte sys2 = data.Length > 0 ? data[0] : (byte)0;
        byte err2 = data.Length > 1 ? data[1] : (byte)0;
        uint uptime = data.Length >= 6 ? BitConverter.ToUInt32(data.Slice(2, 4)) : 0;
        ushort bootCount = data.Length >= 8 ? BitConverter.ToUInt16(data.Slice(6, 2)) : (ushort)0;
        byte lastFault = data.Length > 8 ? data[8] : (byte)0;
        byte postMask = data.Length > 9 ? data[9] : (byte)0;
        byte timeSource = data.Length > 10 ? data[10] : (byte)0xFF;
        ushort timeAgeS = data.Length >= 13 ? BitConverter.ToUInt16(data.Slice(11, 2)) : (ushort)0xFFFF;
        return new DeviceStatusExt(sys2, err2, uptime, bootCount, lastFault, postMask, timeSource, timeAgeS);
    }
}

[Flags]
public enum DeviceErr2Flags : byte
{
    None = 0,
    AddrConflict = 1 << 0,
    CalLocked = 1 << 1,
    TimeUnsynced = 1 << 2,
    ResetLoop = 1 << 3,
}

/// <summary>CPU fault kind behind GET_STATUS_EXT's LAST_FAULT and event_payloads.BOOT's LAST_FAULT — shared across the ecosystem (MPCC's wsc_safety).</summary>
public enum CpuFaultCode : byte
{
    None = 0,
    Nmi = 1,
    Hard = 2,
    Mem = 3,
    Bus = 4,
    Usage = 5,
    FlashEcc = 6,
}

/// <summary>CAL_POINT (common_practice_opcode 0x23, capability CAL_POINT, CanBusCommon ADR 0010) point identifier — request byte [0].</summary>
public enum CalPointKind : byte { A = 0, B = 1 }

/// <summary>
/// CAL_POINT reply — a RESPONSE, not a STREAM, since the payload never exceeds 6 B. X is mandatory;
/// SPREAD is optional (CanBusCommon's <c>cal_point_response_layout</c> marks it <c>optional: true</c>,
/// and optional fields sit at the end of a layout) — a node may answer with either 4 or 6 bytes, so
/// Spread is null rather than 0 when the node didn't send it, to not be confused with an actually-stable
/// (zero-spread) reading.
/// </summary>
public readonly record struct CalPointResult(int X, ushort? Spread)
{
    public static CalPointResult Parse(ReadOnlySpan<byte> data)
    {
        var x = data.Length >= 4 ? BitConverter.ToInt32(data.Slice(0, 4)) : 0;
        ushort? spread = data.Length >= 6 ? BitConverter.ToUInt16(data.Slice(4, 2)) : null;
        return new CalPointResult(x, spread);
    }
}

public static class CalPointCodec
{
    /// <summary>Request payload: POINT u8, REF i32 LE — 5 B, per <c>cal_point_request_layout</c>. ARG (opcode argument) carries the quantity id, not part of this payload.</summary>
    public static byte[] BuildRequest(CalPointKind point, int reference)
    {
        var buf = new byte[5];
        buf[0] = (byte)point;
        BitConverter.GetBytes(reference).CopyTo(buf, 1);
        return buf;
    }
}

[Flags]
public enum DeviceSysFlags : byte
{
    None = 0,
    LseActive = 1 << 0,
    RtcOk = 1 << 1,
    CanOk = 1 << 2,
    I2cOk = 1 << 3,
    AdcOk = 1 << 4,
    FpuOk = 1 << 5,
    ConfigOk = 1 << 6,
    SensorsOk = 1 << 7,
}

[Flags]
public enum DeviceErrFlags : byte
{
    None = 0,
    Critical = 1 << 0,
    SensorFault = 1 << 1,
    NoSensors = 1 << 2,
    WdtReset = 1 << 3,
    NvmError = 1 << 4,
    CanBusoff = 1 << 5,
    I2cRecovered = 1 << 6,
    VbatLow = 1 << 7,
}

/// <summary>Stream segment header (byte 0 of a FUNC=STREAM frame): bit7 = last, bits[6:0] = index.</summary>
public static class StreamHeaderBits
{
    public const byte LastBit = 0x80;
    public const byte IndexMask = 0x7F;

    public static byte Build(int index, bool last) => (byte)(((index & IndexMask) & 0xFF) | (last ? LastBit : 0));
}

/// <summary>Przyczyna porzucenia niekompletnego transferu przez <see cref="StreamAssembler"/>.</summary>
public enum StreamAbandonReason
{
    /// <summary>Od ostatniego segmentu minęło więcej niż <see cref="StreamAssembler.SegmentGapTimeout"/>.</summary>
    Timeout,
    /// <summary>Nadszedł segment o indeksie już zebranym, lecz o innej treści — należy on do następnego transferu.</summary>
    Superseded,
}

/// <summary>Opis transferu porzuconego przez <see cref="StreamAssembler"/> przed skompletowaniem.</summary>
public readonly record struct StreamTransferAbandoned(
    byte Node, byte Obj, byte Arg, int[] MissingIndices, StreamAbandonReason Reason);

/// <summary>
/// Składa transfery segmentowane (FUNC=STREAM), grupując je po (węzeł, obiekt, argument).
/// Znosi odbiór segmentów w kolejności innej niż nadana — patrz komentarz w <see cref="Push"/>.
/// </summary>
public sealed class StreamAssembler
{
    /// <summary>
    /// Najdłuższa dopuszczalna przerwa między segmentami jednego transferu. Segmenty transferu
    /// nadawane są seriami, w odstępach rzędu milisekund, a kolejne odpytania tego samego obiektu
    /// dzielą sekundy — próg leży z zapasem pomiędzy tymi skalami.
    /// </summary>
    public static readonly TimeSpan DefaultSegmentGapTimeout = TimeSpan.FromMilliseconds(500);

    private readonly Dictionary<(byte Node, byte Obj, byte Arg), Dictionary<int, byte[]>> _buffers = new();
    private readonly Dictionary<(byte Node, byte Obj, byte Arg), int> _expected = new();
    private readonly Dictionary<(byte Node, byte Obj, byte Arg), long> _lastSegmentAt = new();
    private readonly TimeProvider _time;

    public TimeSpan SegmentGapTimeout { get; }

    /// <summary>
    /// Zgłaszane przy porzuceniu niekompletnego transferu w <see cref="Push"/>. Transfer porzucony
    /// jawnie przez <see cref="Expire"/> nie jest zgłaszany — wywołujący dostaje braki w wyniku.
    /// </summary>
    public event EventHandler<StreamTransferAbandoned>? TransferAbandoned;

    public StreamAssembler(TimeProvider? time = null, TimeSpan? segmentGapTimeout = null)
    {
        _time = time ?? TimeProvider.System;
        SegmentGapTimeout = segmentGapTimeout ?? DefaultSegmentGapTimeout;
    }

    /// <summary>Feeds one segment; returns the concatenated payload once the "last" segment arrives, else null.</summary>
    public byte[]? Push(StreamSegment segment)
    {
        var key = (segment.Node, segment.Obj, segment.Arg);
        var now = _time.GetTimestamp();

        // Niekompletny transfer nie może czekać bez końca na brakujący segment. Pozostawiony
        // w buforze zostałby dopełniony segmentami NASTĘPNEGO transferu tego samego obiektu:
        // wynik łączyłby wtedy dane z dwóch odpytań, a po jednej zgubionej ramce składanie
        // przesuwałoby się o transfer na stałe — część wartości każdej odpowiedzi pochodziłaby
        // z poprzedniego odpytania, bez żadnego sygnału błędu.
        if (_buffers.TryGetValue(key, out var segs))
        {
            if (_time.GetElapsedTime(_lastSegmentAt[key], now) > SegmentGapTimeout)
            {
                Abandon(key, StreamAbandonReason.Timeout);
                segs = null;
            }
            else if (segs.TryGetValue(segment.Index, out var previous) && !previous.AsSpan().SequenceEqual(segment.Payload))
            {
                // Ten sam indeks o innej treści to początek kolejnego transferu, który nadszedł
                // przed upływem limitu. Identyczna treść to powtórzenie ramki przez kontroler CAN
                // i niczego nie zmienia.
                Abandon(key, StreamAbandonReason.Superseded);
                segs = null;
            }
        }
        if (segs is null)
        {
            segs = new Dictionary<int, byte[]>();
            _buffers[key] = segs;
        }
        segs[segment.Index] = segment.Payload;
        _lastSegmentAt[key] = now;

        // Segment końcowy wyznacza liczbę segmentów, ale NIE kończy transferu.
        // Kolejność odbioru nie musi odpowiadać kolejności nadania: kontroler CAN
        // nadaje z kilku skrzynek, a przy jednakowych identyfikatorach — takich jak
        // w jednym transferze — o kolejności decyduje numer skrzynki, nie moment
        // zgłoszenia. Zaobserwowano odbiór segmentów w kolejności 0, 1, 3, 2.
        if (segment.Last)
            _expected[key] = segment.Index + 1;

        if (!_expected.TryGetValue(key, out var expected) || segs.Count < expected)
            return null;

        _buffers.Remove(key);
        _expected.Remove(key);
        _lastSegmentAt.Remove(key);

        var total = 0;
        for (int i = 0; i < expected; i++)
            total += segs[i].Length;
        var result = new byte[total];
        var offset = 0;
        for (int i = 0; i < expected; i++)
        {
            segs[i].CopyTo(result, offset);
            offset += segs[i].Length;
        }
        return result;
    }

    /// <summary>
    /// Porzuca nieukończony transfer i zwraca indeksy segmentów, których zabrakło;
    /// null, jeśli takiego transferu nie ma. Wywoływane przez warstwę żądania po
    /// upływie limitu oczekiwania.
    ///
    /// Do tego momentu transfer nie jest odrzucany, ponieważ brakujący segment może
    /// jeszcze nadejść. Sklejenie tego, co dotarło, byłoby groźniejsze niż brak
    /// danych: odbiorca otrzymałby krótszy bufor bez żadnego sygnału błędu, a przy
    /// ramce identyfikacyjnej — bufor nieodróżnialny od starszego profilu protokołu.
    /// </summary>
    public int[]? Expire(byte node, byte obj, byte arg) => Discard((node, obj, arg));

    private void Abandon((byte Node, byte Obj, byte Arg) key, StreamAbandonReason reason)
    {
        var missing = Discard(key) ?? [];
        TransferAbandoned?.Invoke(this, new StreamTransferAbandoned(key.Node, key.Obj, key.Arg, missing, reason));
    }

    private int[]? Discard((byte Node, byte Obj, byte Arg) key)
    {
        if (!_buffers.TryGetValue(key, out var segs)) return null;
        _buffers.Remove(key);
        _lastSegmentAt.Remove(key);

        var known = _expected.TryGetValue(key, out var e) ? e : segs.Keys.Max() + 1;
        _expected.Remove(key);
        return Enumerable.Range(0, known).Where(i => !segs.ContainsKey(i)).ToArray();
    }
}

/// <summary>
/// Envelope-only decoder: understands FUNC/NODE/OBJ/ARG framing and the common payload shapes, but has
/// no knowledge of a specific module's channel/sensor/param tables. Used by the shell's raw bus monitor
/// and as the base every module's own typed codec builds on.
/// </summary>
public static class EnvelopeCodec
{
    public static CanFrame BuildRequest(byte node, byte opcode, byte arg = 0, ReadOnlySpan<byte> data = default)
        => Build(CanFunc.Request, node, opcode, arg, data);

    public static CanFrame BuildResponse(byte node, byte opcode, byte arg, StatusCode status, ReadOnlySpan<byte> data = default)
    {
        var buf = new byte[1 + data.Length];
        buf[0] = (byte)status;
        data.CopyTo(buf.AsSpan(1));
        return Build(CanFunc.Response, node, opcode, arg, buf);
    }

    public static CanFrame BuildStream(byte node, byte obj, byte arg, int index, bool last, ReadOnlySpan<byte> payload)
    {
        var buf = new byte[1 + payload.Length];
        buf[0] = StreamHeaderBits.Build(index, last);
        payload.CopyTo(buf.AsSpan(1));
        return Build(CanFunc.Stream, node, obj, arg, buf);
    }

    public static CanFrame BuildEvent(byte node, byte source, byte code, ReadOnlySpan<byte> data = default)
        => Build(CanFunc.Event, node, source, code, data);

    public static CanFrame BuildTelemetry(byte node, byte channel, ReadOnlySpan<byte> payload)
        => Build(CanFunc.Telemetry, node, channel, 0, payload);

    private static CanFrame Build(CanFunc func, byte node, byte obj, byte arg, ReadOnlySpan<byte> data)
    {
        var id = new CanId((byte)func, node, obj, arg).Pack();
        return new CanFrame(id, data);
    }

    public static StreamSegment ParseStream(CanId id, byte[] data)
    {
        byte hdr = data.Length > 0 ? data[0] : (byte)0;
        var payload = data.Length > 1 ? data[1..] : Array.Empty<byte>();
        return new StreamSegment(id.Node, id.Obj, id.Arg, hdr & StreamHeaderBits.IndexMask, (hdr & StreamHeaderBits.LastBit) != 0, payload);
    }

    public static ResponseMessage ParseResponse(CanId id, byte[] data)
    {
        var status = data.Length > 0 ? (StatusCode)data[0] : StatusCode.Ok;
        var rest = data.Length > 1 ? data[1..] : Array.Empty<byte>();
        return new ResponseMessage(id.Node, id.Obj, id.Arg, status, rest);
    }

    public static EventMessage ParseEvent(CanId id, byte[] data) => new(id.Node, id.Obj, id.Arg, data);

    public static RequestMessage ParseRequest(CanId id, byte[] data) => new(id.Node, id.Obj, id.Arg, data);

    public static TelemetryRaw ParseTelemetry(CanId id, byte[] data) => TelemetryRaw.Parse(id.Node, id.Obj, data);
}
