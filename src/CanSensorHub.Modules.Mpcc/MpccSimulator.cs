using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.Mpcc.Protocol;

namespace CanSensorHub.Modules.Mpcc;

/// <summary>
/// Fake MPCC node attached to a <see cref="SimulatedCanBus"/> so the module's UI can be exercised (and
/// demoed) without a WeAct adapter or real hardware: answers every REQUEST opcode the reference firmware
/// supports and broadcasts synthetic, slowly-drifting telemetry. Does not implement the bootloader —
/// flashing always needs a real (or eventually simulated-at-that-level) device.
/// </summary>
public sealed class MpccSimulator : IDisposable
{
    private readonly SimulatedCanBus _bus;
    private readonly SimulatedTransport _ep;
    private readonly byte _node;
    private readonly Timer _timer;
    private readonly Dictionary<byte, double> _params;
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Random _noise = new(0x4D5043);
    private bool _outputOn;
    private byte _seq;

    // Rzeczywiste (nieznane węzłowi) odchyłki toru AFE względem wartości nominalnych c1: błąd
    // wzmocnienia dzielnika i przesunięcie sprowadzone do wejścia. Rzędu tolerancji rezystorów 0.5 %,
    // żeby kalibracja w trybie symulatora miała co korygować.
    private static readonly double[] AfeGainError = [+0.0042, -0.0031, +0.0018, -0.0025, +0.0060, -0.0044, +0.0030];
    private static readonly double[] AfeOffsetVolts = [+0.004, -0.006, +0.002, 0.000, +0.015, -0.010, +0.008];
    private static readonly double[] AfeNominalC1 = [1.6667, 1.6667, 1.6667, 1.6667, 10.0, 10.0, 10.0];
    private const double AdcFullScaleVolts = 3.0;

    public MpccSimulator(SimulatedCanBus bus, byte node)
    {
        _bus = bus;
        _node = node;
        _params = MpccParams.All.ToDictionary(p => p.Id, p => p.Default);
        _ep = bus.CreateEndpoint($"MPCC (symulator) NODE=0x{node:X2}");
        _ep.FrameReceived += OnFrame;
        _timer = new Timer(OnTick, null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(1000));
        SendEvent(MpccEventSource.System, MpccEventCode.Boot, [0x00, MpccInfo.ProtocolVersion, MpccInfo.FwVersionMajor, MpccInfo.FwVersionMinor, 0x01, 0x00]);
    }

    private double T => (DateTime.UtcNow - _start).TotalSeconds;

    private void OnTick(object? state)
    {
        void Emit(MpccChannel ch, double value)
        {
            var scale = MpccTables.Channels[ch].Scale;
            var raw = (int)Math.Round(value / scale);
            var payload = TelemetryRaw.Build(_seq, raw, nSensors: 1, valid: true, clamped: false, qual: 0);
            Send(EnvelopeCodec.BuildTelemetry(_node, (byte)ch, payload));
        }

        Emit(MpccChannel.Temp, 23.0 + 3.0 * Math.Sin(T / 30.0));
        if (_bus.AnalogInput.Voltage.HasValue)
        {
            MpccChannel[] afe = [MpccChannel.VoltageCh0, MpccChannel.VoltageCh1, MpccChannel.VoltageCh2, MpccChannel.VoltageCh3,
                MpccChannel.VoltageCh4, MpccChannel.VoltageCh5, MpccChannel.VoltageCh6];
            for (var i = 0; i < afe.Length; i++) Emit(afe[i], AfeReportedMillivolts(i) * 0.001);
        }
        else
        {
            Emit(MpccChannel.VoltageCh0, 3.30 + 0.20 * Math.Sin(T / 12.0));
            Emit(MpccChannel.VoltageCh1, 2.50 + 0.15 * Math.Sin(T / 14.0 + 1));
            Emit(MpccChannel.VoltageCh2, 4.10 + 0.10 * Math.Sin(T / 16.0 + 2));
            Emit(MpccChannel.VoltageCh3, 1.80 + 0.05 * Math.Sin(T / 18.0 + 3));
            Emit(MpccChannel.VoltageCh4, 12.0 + 1.0 * Math.Sin(T / 20.0));
            Emit(MpccChannel.VoltageCh5, 24.0 + 0.5 * Math.Sin(T / 22.0 + 1));
            Emit(MpccChannel.VoltageCh6, 5.0 + 0.3 * Math.Sin(T / 24.0 + 2));
        }
        Emit(MpccChannel.Vdda, 3.00 + 0.005 * Math.Sin(T / 40.0));
        Emit(MpccChannel.McuTemp, 32.0 + 2.0 * Math.Sin(T / 35.0 + 0.5));
        unchecked { _seq++; }

        if (((int)T) % 10 == 0)
            SendEvent(MpccEventSource.System, MpccEventCode.Heartbeat,
                [.. BitConverter.GetBytes((ushort)T), 0x00, 0x00, 0x00, 0x03, 0x01]);
    }

    private void OnFrame(object? sender, CanFrameReceivedEventArgs e)
    {
        var id = CanId.Unpack(e.Frame.Id);
        if (id.Func != (byte)CanFunc.Request || (id.Node != _node && id.Node != MpccNodes.Broadcast)) return;
        var arg = id.Arg;
        var data = e.Frame.Data;
        var op = (MpccReqOp)id.Obj;

        switch (op)
        {
            case MpccReqOp.Ping:
                RespondOk(op, arg);
                break;
            case MpccReqOp.GetInfo:
                SendStream(op, arg, BuildInfoPayload());
                break;
            case MpccReqOp.ReadParam:
                if (_params.TryGetValue(arg, out var pv) && FindParam(arg) is { } pd)
                    RespondOk(op, arg, ParamCodec.Encode(pd.Type, pv));
                else
                    Respond(op, arg, StatusCode.ErrBadParam);
                break;
            case MpccReqOp.WriteParam:
                var wpd = FindParam(arg);
                if (wpd is null) { Respond(op, arg, StatusCode.ErrBadParam); break; }
                // Blokada kalibracji jak w firmware (wsc_app.c, MPC_REQ_WRITE_PARAM).
                if (wpd.Calibration && _params.TryGetValue(CalLockId, out var locked) && locked != 0)
                { Respond(op, arg, StatusCode.ErrReadonly); break; }
                var value = ParamCodec.Decode(wpd.Type, data);
                if (value < wpd.Min || value > wpd.Max) { Respond(op, arg, StatusCode.ErrOutOfRange); break; }
                // Węzeł przechowuje f32, więc odczyt zwrotny ma zwracać wartość po zaokrągleniu do float.
                _params[arg] = wpd.Type == ParamValueType.F32 ? (float)value : value;
                RespondOk(op, arg);
                break;
            case MpccReqOp.ListSensors:
                SendStream(op, arg, Enum.GetValues<MpccSensor>().SelectMany(s => new byte[] { (byte)s, 0 }).ToArray());
                break;
            case MpccReqOp.ReadSensor:
                HandleReadSensor(arg);
                break;
            case MpccReqOp.SaveConfig:
                RespondOk(op, arg);
                break;
            case MpccReqOp.LoadDefaults:
                // Jak firmware: komenda kasuje konfigurację wraz z kalibracją, więc wymaga bajtu zabezpieczającego.
                if (data.Length < 1 || data[0] != CommandGuard.LoadDefaults) { Respond(op, arg, StatusCode.ErrBadParam); break; }
                foreach (var p in MpccParams.All) _params[p.Id] = p.Default;
                RespondOk(op, arg);
                break;
            case MpccReqOp.GetTime:
                var now = DateTime.UtcNow;
                RespondOk(op, arg, [(byte)now.Second, (byte)now.Minute, (byte)now.Hour, (byte)now.Day, (byte)now.Month, (byte)(now.Year % 100), (byte)((int)now.DayOfWeek + 1)]);
                break;
            case MpccReqOp.SetTime:
                RespondOk(op, arg);
                break;
            case MpccReqOp.GetStatus:
                RespondOk(op, arg, [0xFF, 0x00, 0x07, 0x00, 0x00, 0x00, 0x03]);
                break;
            case MpccReqOp.Reset:
                if (data.Length > 0 && data[0] == 0xA5)
                {
                    RespondOk(op, arg);
                    SendEvent(MpccEventSource.System, MpccEventCode.Boot, [0x08, MpccInfo.ProtocolVersion, MpccInfo.FwVersionMajor, MpccInfo.FwVersionMinor, 0x01, 0x00]);
                }
                else Respond(op, arg, StatusCode.ErrBadParam);
                break;
            case MpccReqOp.GetOutput:
                RespondOk(op, arg, [(byte)(_outputOn ? 1 : 0)]);
                break;
            case MpccReqOp.SetOutput:
                if (data.Length > 0)
                {
                    _outputOn = data[0] != 0;
                    RespondOk(op, arg);
                    SendEvent(MpccEventSource.System, MpccEventCode.OutputChanged, [arg, (byte)(_outputOn ? 1 : 0), 0x00]);
                }
                else Respond(op, arg, StatusCode.ErrBadParam);
                break;
            case MpccReqOp.SetLed:
                RespondOk(op, arg);
                break;
            case MpccReqOp.ReadAdc:
                if (arg >= AfeNominalC1.Length) { Respond(op, arg, StatusCode.ErrBadParam); break; }
                var mv = _bus.AnalogInput.Voltage.HasValue
                    ? AfeReportedMillivolts(arg)
                    : 3300 + (int)(200 * Math.Sin(T / 10.0 + arg));
                RespondOk(op, arg, BitConverter.GetBytes(mv));
                break;
            case MpccReqOp.EnterBootloader:
                RespondOk(op, arg); // symulator nie ma bootloadera — akceptuje żądanie, nie resetuje się
                break;
            default:
                // Jak firmware: nieznana komenda dostaje odmowę, a rozgłoszenie pozostaje bez odpowiedzi.
                if (id.Node == _node) Respond(op, arg, StatusCode.ErrUnknownCmd);
                break;
        }
    }

    private void HandleReadSensor(byte sensorArg)
    {
        if (!Enum.IsDefined(typeof(MpccSensor), sensorArg)) { Respond(MpccReqOp.ReadSensor, sensorArg, StatusCode.ErrSensorAbsent); return; }
        var sensor = (MpccSensor)sensorArg;
        var payload = new List<byte>();
        // record_layouts.sensor_reading: [QTY u8, VALUE i32 LE, READING_STATUS u8] — 6 B.
        void Add(MpccQuantity q, double value)
        {
            payload.Add((byte)q);
            payload.AddRange(BitConverter.GetBytes((int)Math.Round(value / MpccTables.Quantities[q].Scale)));
            payload.Add((byte)MpccReadingStatus.Ok);
        }
        switch (sensor)
        {
            case MpccSensor.Sts31Cpu:
                Add(MpccQuantity.Temp, BoardTemperature);
                break;
            case MpccSensor.Mcu:
                Add(MpccQuantity.McuTemp, 32.0 + 2.0 * Math.Sin(T / 35.0));
                Add(MpccQuantity.Vdda, 3.0);
                Add(MpccQuantity.Vbat, 3.05);
                break;
            case MpccSensor.Pcf8574:
                break; // brak wielkości mierzonych
        }
        SendStream(MpccReqOp.ReadSensor, sensorArg, payload.ToArray());
    }

    /// <summary>
    /// Ramka identyfikacyjna profilu 2 (28 B). Bufor jest jawnie zerowany, bo profil rozpoznaje się
    /// po długości odpowiedzi — niewypełniony bajt trafiłby do hosta jako dana.
    /// </summary>
    private byte[] BuildInfoPayload()
    {
        var d = new byte[DeviceIdentity.Length28B];
        d[DeviceIdentity.OffProtocolVersion] = MpccInfo.ProtocolVersion;
        d[DeviceIdentity.OffFwMajor] = MpccInfo.FwVersionMajor;
        d[DeviceIdentity.OffFwMinor] = MpccInfo.FwVersionMinor;
        d[DeviceIdentity.OffNode] = _node;
        d[DeviceIdentity.OffHwMajor] = MpccInfo.HwVersionMajor;
        d[DeviceIdentity.OffHwMinor] = MpccInfo.HwVersionMinor;
        BitConverter.GetBytes(MpccInfo.BuildRevision).CopyTo(d, DeviceIdentity.OffBuildRevision);
        d[DeviceIdentity.OffBuildFlags] = (byte)MpccInfoBuildFlags.None;

        // Sygnatura symulatora w miejscu UID. Nie jest to numer rzeczywistego układu — pozwala
        // odróżnić węzeł symulowany od sprzętowego w dzienniku i w panelu informacyjnym.
        BitConverter.GetBytes(0x53494Du).CopyTo(d, DeviceIdentity.OffUid);
        BitConverter.GetBytes((uint)_node).CopyTo(d, DeviceIdentity.OffUid + 4);
        BitConverter.GetBytes(0u).CopyTo(d, DeviceIdentity.OffUid + 8);

        BitConverter.GetBytes(MpccInfo.DeviceType).CopyTo(d, DeviceIdentity.OffDeviceType);
        d[DeviceIdentity.OffProfileVersion] = MpccInfo.ProfileVersion;
        BitConverter.GetBytes(MpccCapabilities.Mask).CopyTo(d, DeviceIdentity.OffCapabilities);
        return d;
    }

    private const byte CalLockId = 0x09;

    private double BoardTemperature => 23.0 + 3.0 * Math.Sin(T / 30.0);

    /// <summary>
    /// Tor AFE jak w firmware (wsc_afe.c): napięcie na pinie wynika z rzeczywistego dzielnika,
    /// ADC dodaje szum i kwantyzację, a wynik przelicza się przez c0/c1/tc z parametrów węzła.
    /// </summary>
    private int AfeReportedMillivolts(int ch)
    {
        var vin = _bus.AnalogInput.Voltage ?? 0.0;
        double gaussian;
        lock (_noise)
            gaussian = Math.Sqrt(-2.0 * Math.Log(1.0 - _noise.NextDouble())) * Math.Cos(2.0 * Math.PI * _noise.NextDouble());
        var pin = (vin - AfeOffsetVolts[ch]) / (AfeNominalC1[ch] * (1.0 + AfeGainError[ch]));
        pin = Math.Clamp(pin + 0.0003 * gaussian, 0.0, AdcFullScaleVolts);
        pin = Math.Round(pin * 1e6) * 1e-6;

        var c0 = _params[(byte)(0x30 + ch)];
        var c1 = _params[(byte)(0x40 + ch)];
        var tc = _params[(byte)(0x50 + ch)];
        var tref = _params[0x57];
        var v = c1 * pin + c0;
        if (tc != 0.0) v *= 1.0 + tc * (BoardTemperature - tref);
        return (int)Math.Round(v * 1000.0);
    }

    private ParamDescriptor? FindParam(byte id) => MpccParams.All.FirstOrDefault(p => p.Id == id);

    private void RespondOk(MpccReqOp op, byte arg, ReadOnlySpan<byte> data = default) => Respond(op, arg, StatusCode.Ok, data);
    private void Respond(MpccReqOp op, byte arg, StatusCode status, ReadOnlySpan<byte> data = default) =>
        Send(EnvelopeCodec.BuildResponse(_node, (byte)op, arg, status, data));

    private void SendStream(MpccReqOp op, byte arg, byte[] payload)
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

    private void SendEvent(byte source, MpccEventCode code, ReadOnlySpan<byte> data) =>
        Send(EnvelopeCodec.BuildEvent(_node, source, (byte)code, data));

    private void Send(CanFrame frame) => _ = _ep.SendAsync(frame);

    public void Dispose()
    {
        _timer.Dispose();
        _ep.Dispose();
    }
}
