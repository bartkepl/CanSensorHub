using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.Mpswp.Protocol;

namespace CanSensorHub.Modules.Mpswp;

/// <summary>
/// Fake MPSWP node attached to a <see cref="SimulatedCanBus"/> so the module's UI can be exercised
/// without a WeAct adapter or real hardware: answers every REQUEST opcode the reference firmware
/// supports (including antenna auto-calibration) and broadcasts synthetic weather telemetry.
/// </summary>
public sealed class MpswpSimulator : IDisposable
{
    private readonly SimulatedTransport _ep;
    private readonly byte _serial; // stała część UID: egzemplarz pozostaje ten sam po zmianie adresu
    private volatile byte _node;
    private readonly Timer _timer;
    private readonly Dictionary<byte, double> _params;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _start;
    private readonly Dictionary<MpswpQuantity, (double Ref, double X, DateTimeOffset At)> _calPointA = [];
    private byte _seq;
    private bool _rtcSet;
    private byte _timeSource = 0xFF;
    private DateTimeOffset _lastSync;

    // Odpowiedniki stałych silnika wsc_cal i sekcji time_sync warstwy wspólnej.
    private const int CalWindowCycles = 10;
    private const double CalMinSpanRel = 0.05;
    private static readonly TimeSpan CalPairExpiry = TimeSpan.FromSeconds(600);
    private const double TimeSyncValidS = 3600;

    public MpswpSimulator(SimulatedCanBus bus, byte node, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _start = _time.GetUtcNow();
        _node = _serial = node;
        _params = MpswpParams.All.ToDictionary(p => p.Id, p => p.Default);
        _params[UniversalParam.NodeId] = node;
        _ep = bus.CreateEndpoint($"MPSWP (symulator) NODE=0x{node:X2}");
        _ep.FrameReceived += OnFrame;
        _timer = new Timer(OnTick, null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(1000));
        SendEvent(MpswpEventSource.System, MpswpEventCode.Boot, [0x00, MpswpInfo.ProtocolVersion, MpswpInfo.FwVersionMajor, MpswpInfo.FwVersionMinor, 0x01, 0x00]);
    }

    private double T => (_time.GetUtcNow() - _start).TotalSeconds;

    private double SyncAgeS => _timeSource == 0xFF ? double.PositiveInfinity : (_time.GetUtcNow() - _lastSync).TotalSeconds;

    /// <summary>Wartość toru bez korekcji CAL_POINT, w jednostce fizycznej.</summary>
    private static double Nominal(MpswpQuantity q, double t) => q switch
    {
        MpswpQuantity.Temp => 22.0 + 3.0 * Math.Sin(t / 30.0),
        MpswpQuantity.Hum => 50.0 + 15.0 * Math.Sin(t / 45.0 + 1.0),
        MpswpQuantity.Press => 101325 + 200 * Math.Sin(t / 90.0),
        MpswpQuantity.McuTemp => 30.0 + 2.0 * Math.Sin(t / 35.0),
        _ => throw new ArgumentOutOfRangeException(nameof(q)),
    };

    private double Calibrated(MpswpQuantity q)
    {
        var (c0, c1) = MpswpTables.CalibrationChannels[q];
        return _params[c1] * Nominal(q, T) + _params[c0];
    }

    private void OnTick(object? state)
    {
        void Emit(MpswpChannel ch, double value)
        {
            var scale = MpswpTables.Channels[ch].Scale;
            var raw = (int)Math.Round(value / scale);
            var payload = TelemetryRaw.Build(_seq, raw, nSensors: 3, valid: true, clamped: false, qual: 0);
            Send(EnvelopeCodec.BuildTelemetry(_node, (byte)ch, payload));
        }

        Emit(MpswpChannel.Temp, Calibrated(MpswpQuantity.Temp));
        Emit(MpswpChannel.Hum, Calibrated(MpswpQuantity.Hum));
        Emit(MpswpChannel.Press, Calibrated(MpswpQuantity.Press));
        Emit(MpswpChannel.VocIndex, 100 + 30 * Math.Sin(T / 20.0));
        Emit(MpswpChannel.NoxIndex, 3 + 2 * Math.Sin(T / 25.0));
        Emit(MpswpChannel.Iaq, 50 + 20 * Math.Sin(T / 33.0));
        unchecked { _seq++; }

        if (((int)T) % 10 == 0)
            SendEvent(MpswpEventSource.System, MpswpEventCode.Heartbeat,
                [.. BitConverter.GetBytes((ushort)T), 0x00, 0x00, 0x00, 0x0B, (byte)(SyncAgeS < TimeSyncValidS ? 0x21 : 0x01)]);
    }

    private void OnFrame(object? sender, CanFrameReceivedEventArgs e)
    {
        var id = CanId.Unpack(e.Frame.Id);
        if (id.Func != (byte)CanFunc.Request || (id.Node != _node && id.Node != MpswpNodes.Broadcast)) return;
        var arg = id.Arg;
        var data = e.Frame.Data;
        var op = (MpswpReqOp)id.Obj;

        switch (op)
        {
            case MpswpReqOp.Ping:
                RespondOk(op, arg);
                break;
            case MpswpReqOp.GetInfo:
                SendStream(op, arg, BuildInfoPayload());
                break;
            case MpswpReqOp.ReadParam:
                if (_params.TryGetValue(arg, out var pv) && FindParam(arg) is { } pd)
                    RespondOk(op, arg, ParamCodec.Encode(pd.Type, pv));
                else
                    Respond(op, arg, StatusCode.ErrBadParam);
                break;
            case MpswpReqOp.WriteParam:
                var wpd = FindParam(arg);
                if (wpd is null) { Respond(op, arg, StatusCode.ErrBadParam); break; }
                if (wpd.Calibration && _params[MpswpParams.CalLockId] != 0) { Respond(op, arg, StatusCode.ErrReadonly); break; }
                var value = ParamCodec.Decode(wpd.Type, data);
                if (value < wpd.Min || value > wpd.Max) { Respond(op, arg, StatusCode.ErrOutOfRange); break; }
                _params[arg] = value;
                RespondOk(op, arg);
                ApplyNodeId();
                break;
            case MpswpReqOp.ListParams:
                SendStream(op, arg, MpswpParams.All.SelectMany(p => new[]
                {
                    p.Id, (byte)p.Type,
                    (byte)((p.IsReadOnly ? 0 : 1) | (p.Storage == ParamStorage.NonVolatile ? 2 : 0) | (p.Calibration ? 4 : 0)),
                }).ToArray());
                break;
            case MpswpReqOp.ListSensors:
                SendStream(op, arg, Enum.GetValues<MpswpSensor>().SelectMany(s => new byte[] { (byte)s, 0 }).ToArray());
                break;
            case MpswpReqOp.ReadSensor:
                HandleReadSensor(arg);
                break;
            case MpswpReqOp.SaveConfig:
                RespondOk(op, arg);
                break;
            case MpswpReqOp.LoadDefaults:
                foreach (var p in MpswpParams.All) _params[p.Id] = p.Default;
                _calPointA.Clear();
                RespondOk(op, arg);
                ApplyNodeId();
                break;
            case MpswpReqOp.GetTime:
                var now = _time.GetUtcNow();
                RespondOk(op, arg, [(byte)now.Second, (byte)now.Minute, (byte)now.Hour, (byte)now.Day, (byte)now.Month, (byte)(now.Year % 100), (byte)((int)now.DayOfWeek + 1)]);
                break;
            case MpswpReqOp.SetTime:
                _rtcSet = true;
                RespondOk(op, arg);
                break;
            case MpswpReqOp.SetTimeSync:
                _timeSource = arg;
                _lastSync = _time.GetUtcNow();
                break;
            case MpswpReqOp.GetStatusExt:
                SendStream(op, arg, BuildStatusExtPayload());
                break;
            case MpswpReqOp.CalPoint:
                HandleCalPoint(arg, data);
                break;
            case MpswpReqOp.GetStatus:
                RespondOk(op, arg, [0xFF, 0x00, 0x0F, 0xFF, 0x00, 0x00, 0x0B]);
                break;
            case MpswpReqOp.Reset:
                if (data.Length > 0 && data[0] == 0xA5)
                {
                    RespondOk(op, arg);
                    SendEvent(MpswpEventSource.System, MpswpEventCode.Boot, [0x08, MpswpInfo.ProtocolVersion, MpswpInfo.FwVersionMajor, MpswpInfo.FwVersionMinor, 0x01, 0x00]);
                }
                else Respond(op, arg, StatusCode.ErrBadParam);
                break;
            case MpswpReqOp.GetCounters:
                SendStream(op, arg, new byte[16]); // układ counters_layout; symulowane łącze nie gubi ramek
                break;
            case MpswpReqOp.EnterBootloader:
                RespondOk(op, arg); // symulator nie ma bootloadera — akceptuje żądanie, nie resetuje się
                break;
            case MpswpReqOp.CalibAntenna:
                RespondOk(op, arg); // ACK: kalibracja "ruszyła"
                _ = Task.Delay(1200).ContinueWith(_ =>
                {
                    var tunCap = (byte)7;
                    var payload = new byte[6];
                    payload[0] = (byte)StatusCode.Ok;
                    payload[1] = tunCap;
                    BitConverter.GetBytes(500_000u).CopyTo(payload, 2);
                    SendEvent(MpswpEventSource.System, MpswpEventCode.CalibDone, payload);
                });
                break;
            default:
                // Jak firmware: nieznana komenda dostaje odmowę, a rozgłoszenie pozostaje bez odpowiedzi.
                if (id.Node == _node) Respond(op, arg, StatusCode.ErrUnknownCmd);
                break;
        }
    }

    /// <summary>Kolejność odmów i obliczenia jak w silniku wsc_cal: BAD_PARAM → READONLY → NOT_READY → OUT_OF_RANGE.</summary>
    private void HandleCalPoint(byte arg, byte[] data)
    {
        const MpswpReqOp op = MpswpReqOp.CalPoint;
        var qty = (MpswpQuantity)arg;
        if (!MpswpTables.CalibrationChannels.TryGetValue(qty, out var ids) || data.Length != 5 || data[0] > 1)
        {
            Respond(op, arg, StatusCode.ErrBadParam);
            return;
        }
        if (_params[MpswpParams.CalLockId] != 0) { Respond(op, arg, StatusCode.ErrReadonly); return; }

        var cycleS = _params[0x03] / 1000.0;
        if (T < CalWindowCycles * cycleS) { Respond(op, arg, StatusCode.ErrNotReady); return; }

        var scale = MpswpTables.Quantities[qty].Scale;
        var window = Enumerable.Range(0, CalWindowCycles).Select(i => Nominal(qty, T - i * cycleS) / scale).ToList();
        var x = window.Average();
        double reference = BitConverter.ToInt32(data, 1);
        var now = _time.GetUtcNow();

        if (data[0] == (byte)CalPointKind.A)
        {
            _calPointA[qty] = (reference, x, now);
            RespondCalPoint(arg, x, window);
            return;
        }

        if (!_calPointA.TryGetValue(qty, out var a) || now - a.At > CalPairExpiry) { Respond(op, arg, StatusCode.ErrNotReady); return; }

        var dx = x - a.X;
        var c1 = dx == 0 ? double.NaN : (reference - a.Ref) / dx;
        var c0 = (a.Ref - c1 * a.X) * scale;
        if (Math.Abs(dx) < CalMinSpanRel * Math.Max(Math.Abs(x), Math.Abs(a.X)) || Math.Abs(dx) < 1.0 ||
            !InRange(ids.C1, c1) || !InRange(ids.C0, c0))
        {
            Respond(op, arg, StatusCode.ErrOutOfRange);
            return;
        }

        _params[ids.C1] = c1;
        _params[ids.C0] = c0;
        _params[MpswpParams.CalDateId] = _rtcSet || _timeSource != 0xFF ? now.ToUnixTimeSeconds() : 0;
        _calPointA.Remove(qty);
        RespondCalPoint(arg, x, window);
        foreach (var id in new[] { ids.C1, ids.C0, MpswpParams.CalDateId })
            SendEvent(MpswpEventSource.System, MpswpEventCode.ConfigChanged, [id, 0x00]);
    }

    private bool InRange(byte paramId, double value) => FindParam(paramId) is { } p && value >= p.Min && value <= p.Max;

    private void RespondCalPoint(byte arg, double x, IReadOnlyCollection<double> window) =>
        RespondOk(MpswpReqOp.CalPoint, arg,
            [.. BitConverter.GetBytes((int)Math.Round(x)), .. BitConverter.GetBytes((ushort)Math.Min(window.Max() - window.Min(), ushort.MaxValue))]);

    private byte[] BuildStatusExtPayload()
    {
        var err2 = DeviceErr2Flags.None;
        if (_params[MpswpParams.CalLockId] != 0) err2 |= DeviceErr2Flags.CalLocked;
        if (_timeSource == 0xFF) err2 |= DeviceErr2Flags.TimeUnsynced;
        return
        [
            0x00, (byte)err2, .. BitConverter.GetBytes((uint)T), .. BitConverter.GetBytes((ushort)1), 0x00, 0x00,
            _timeSource, .. BitConverter.GetBytes((ushort)Math.Min(SyncAgeS, ushort.MaxValue)),
        ];
    }

    private void HandleReadSensor(byte sensorArg)
    {
        if (!Enum.IsDefined(typeof(MpswpSensor), sensorArg)) { Respond(MpswpReqOp.ReadSensor, sensorArg, StatusCode.ErrSensorAbsent); return; }
        var sensor = (MpswpSensor)sensorArg;
        var payload = new List<byte>();
        void Add(MpswpQuantity q, double value)
        {
            payload.Add((byte)q);
            payload.AddRange(BitConverter.GetBytes((int)Math.Round(value / MpswpTables.Quantities[q].Scale)));
            payload.Add((byte)MpswpLimits.Check(sensor, q, value));
        }
        switch (sensor)
        {
            case MpswpSensor.Htu21D:
                Add(MpswpQuantity.Temp, 22.0 + 3.0 * Math.Sin(T / 30.0));
                Add(MpswpQuantity.Hum, 50.0 + 15.0 * Math.Sin(T / 45.0 + 1.0));
                break;
            case MpswpSensor.Sht45:
                Add(MpswpQuantity.Temp, 22.2 + 3.0 * Math.Sin(T / 30.0 + 0.2));
                Add(MpswpQuantity.Hum, 49.5 + 15.0 * Math.Sin(T / 45.0 + 1.2));
                break;
            case MpswpSensor.Mpl3115A2:
                Add(MpswpQuantity.Temp, 21.8 + 3.0 * Math.Sin(T / 30.0 - 0.3));
                Add(MpswpQuantity.Press, 101325 + 200 * Math.Sin(T / 90.0));
                break;
            case MpswpSensor.Lps25Hb:
                Add(MpswpQuantity.Temp, 22.1 + 3.0 * Math.Sin(T / 30.0 + 0.1));
                Add(MpswpQuantity.Press, 101300 + 200 * Math.Sin(T / 90.0 + 0.2));
                break;
            case MpswpSensor.Bme680:
                Add(MpswpQuantity.Temp, 22.3 + 3.0 * Math.Sin(T / 30.0 + 0.4));
                Add(MpswpQuantity.Hum, 50.5 + 15.0 * Math.Sin(T / 45.0 + 0.8));
                Add(MpswpQuantity.Press, 101310 + 200 * Math.Sin(T / 90.0 - 0.1));
                Add(MpswpQuantity.GasRes, 50000 + 5000 * Math.Sin(T / 15.0));
                break;
            case MpswpSensor.Sgp41:
                Add(MpswpQuantity.VocRaw, 25000 + 500 * Math.Sin(T / 20.0));
                Add(MpswpQuantity.NoxRaw, 15000 + 200 * Math.Sin(T / 25.0));
                break;
            case MpswpSensor.Sts31Cpu:
                Add(MpswpQuantity.Temp, 24.0 + 2.0 * Math.Sin(T / 28.0));
                break;
            case MpswpSensor.Sts31Sens:
                Add(MpswpQuantity.Temp, 21.9 + 3.0 * Math.Sin(T / 30.0 - 0.15));
                break;
            case MpswpSensor.Tmp117:
                Add(MpswpQuantity.Temp, 22.0 + 3.0 * Math.Sin(T / 30.0));
                break;
            case MpswpSensor.Mcu:
                Add(MpswpQuantity.McuTemp, Calibrated(MpswpQuantity.McuTemp));
                Add(MpswpQuantity.Vdda, 3.30);
                Add(MpswpQuantity.Vbat, 3.05);
                break;
            case MpswpSensor.As3935:
            case MpswpSensor.Pcf8574:
                break; // zdarzeniowe / brak wielkości ciągłych
        }
        SendStream(MpswpReqOp.ReadSensor, sensorArg, payload.ToArray());
    }

    /// <summary>
    /// Ramka identyfikacyjna profilu 2 (28 B), budowana wg układu info_layout warstwy wspólnej.
    /// Symulator zgłasza tę samą długość co rzeczywiste urządzenie po migracji, dzięki czemu
    /// rozpoznawanie profilu po długości odpowiedzi jest sprawdzane także bez sprzętu.
    /// Przesunięcia [0:20] pozostają zgodne ze starszymi profilami.
    /// </summary>
    private byte[] BuildInfoPayload()
    {
        var d = new byte[DeviceIdentity.Length28B];
        d[DeviceIdentity.OffProtocolVersion] = MpswpInfo.ProtocolVersion;
        d[DeviceIdentity.OffFwMajor] = MpswpInfo.FwVersionMajor;
        d[DeviceIdentity.OffFwMinor] = MpswpInfo.FwVersionMinor;
        d[DeviceIdentity.OffNode] = _node;
        d[DeviceIdentity.OffHwMajor] = MpswpInfo.HwVersionMajor;
        d[DeviceIdentity.OffHwMinor] = MpswpInfo.HwVersionMinor;
        BitConverter.GetBytes(MpswpInfo.BuildRevision).CopyTo(d, DeviceIdentity.OffBuildRevision);
        d[DeviceIdentity.OffBuildFlags] = (byte)MpswpInfoBuildFlags.None;

        // Sygnatura symulatora w miejscu UID. Nie jest to numer rzeczywistego układu — pozwala
        // odróżnić węzeł symulowany od sprzętowego w dzienniku i w panelu informacyjnym.
        BitConverter.GetBytes(0x53494Du).CopyTo(d, DeviceIdentity.OffUid);
        BitConverter.GetBytes((uint)_serial).CopyTo(d, DeviceIdentity.OffUid + 4);
        BitConverter.GetBytes(0u).CopyTo(d, DeviceIdentity.OffUid + 8);

        BitConverter.GetBytes(MpswpInfo.DeviceType).CopyTo(d, DeviceIdentity.OffDeviceType);
        d[DeviceIdentity.OffProfileVersion] = MpswpInfo.ProfileVersion;
        BitConverter.GetBytes(MpswpCapabilities.Mask).CopyTo(d, DeviceIdentity.OffCapabilities);
        return d;
    }

    /// <summary>Jak firmware od 4.0.2: adres zmienia się od razu, a potwierdzenie wychodzi jeszcze spod starego.</summary>
    private void ApplyNodeId() => _node = (byte)_params[UniversalParam.NodeId];

    private ParamDescriptor? FindParam(byte id) => MpswpParams.All.FirstOrDefault(p => p.Id == id);

    private void RespondOk(MpswpReqOp op, byte arg, ReadOnlySpan<byte> data = default) => Respond(op, arg, StatusCode.Ok, data);
    private void Respond(MpswpReqOp op, byte arg, StatusCode status, ReadOnlySpan<byte> data = default) =>
        Send(EnvelopeCodec.BuildResponse(_node, (byte)op, arg, status, data));

    private void SendStream(MpswpReqOp op, byte arg, byte[] payload)
    {
        const int chunk = 7;
        if (payload.Length == 0) { Send(EnvelopeCodec.BuildStream(_node, (byte)op, arg, 0, true, [])); return; }
        for (var i = 0; i < payload.Length; i += chunk)
        {
            var n = Math.Min(chunk, payload.Length - i);
            var last = i + n >= payload.Length;
            Send(EnvelopeCodec.BuildStream(_node, (byte)op, arg, i / chunk, last, payload.AsSpan(i, n)));
        }
    }

    private void SendEvent(byte source, MpswpEventCode code, ReadOnlySpan<byte> data) =>
        Send(EnvelopeCodec.BuildEvent(_node, source, (byte)code, data));

    private void Send(CanFrame frame) => _ = _ep.SendAsync(frame);

    public void Dispose()
    {
        _timer.Dispose();
        _ep.Dispose();
    }
}
