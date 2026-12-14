using CommunityToolkit.Mvvm.ComponentModel;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Core.Time;

/// <summary>
/// SET_TIME_SYNC's 7 B payload (common.yaml's time_sync_layout: UNIX u32, MS u16, QUALITY u8) — split out
/// from <see cref="BusTimeSyncService"/> so the encoding itself is a pure, directly testable function.
/// </summary>
public static class TimeSyncCodec
{
    /// <summary>Host's own broadcast always carries QUALITY = 0 — the host has no time reference of its own (common.yaml: "Host nadaje 0, jakość nieokreślona").</summary>
    public static byte[] BuildHostPayload(DateTimeOffset now)
    {
        var payload = new byte[7];
        BitConverter.GetBytes((uint)now.ToUnixTimeSeconds()).CopyTo(payload, 0);
        BitConverter.GetBytes((ushort)now.Millisecond).CopyTo(payload, 4);
        payload[6] = 0;
        return payload;
    }
}

/// <summary>
/// Hub jako źródło czasu magistrali (CanBusCommon ADR 0007, <c>docs/czas.md</c> §Poziom 1 — zgłoszenie
/// 2026-12-13-CanGeigerProbe-host-zrodlem-czasu.md): nadaje <c>SET_TIME_SYNC</c> (opcode uniwersalny
/// 0x15, FUNC=REQUEST, NODE=0xFF rozgłoszenie, ARG=<see cref="SourceHost"/>) okresowo, ustępując
/// węzłowi wzorcowemu z bitem FIX zgodnie z regułą wyboru źródła (czas.md §Wybór źródła). Żyje w
/// rdzeniu Huba, nie w module — dotyczy całej magistrali, nie jednego urządzenia. Usługa jest
/// domyślnie wyłączona (<see cref="PeriodSeconds"/> = 0): węzły rewizji 2.0 (MPCC/MPSWP) przyjmują
/// każdą ramkę SET_TIME_SYNC bez stosowania reguły wyboru, więc włączenie nadawania przestawia ich
/// zegar bezwarunkowo — operator włącza to świadomie.
/// </summary>
public sealed partial class BusTimeSyncService : ObservableObject, IDisposable
{
    public const byte Opcode = 0x15;
    public const byte BroadcastNode = 0xFF;

    // time_sync.source_arg (common.yaml).
    public const byte SourceUnspecified = 0x00;
    public const byte SourceHost = 0xFE;
    public const byte SourceNone = 0xFF;

    /// <summary>time_sync.silence_periods (common.yaml) — host milknie, gdy przez tyle SWOICH okresów słyszy źródło lepsze.</summary>
    public const int SilencePeriods = 2;

    private readonly CanBusService _bus;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private readonly System.Threading.Timer _ticker;
    private DateTimeOffset _lastSentAt = DateTimeOffset.MinValue;

    /// <summary>Okres nadawania w sekundach; 0 = wyłączone (domyślne — patrz komentarz klasy).</summary>
    [ObservableProperty] private int _periodSeconds;

    [ObservableProperty] private DateTimeOffset? _lastSentAtDisplay;

    // Ostatnie usłyszane źródło węzłowe (ARG spoza {SourceUnspecified, SourceHost, SourceNone}) z bitem FIX —
    // reguła ustępowania (czas.md) patrzy wyłącznie na takie źródła.
    [ObservableProperty] private byte? _lastHeardFixSource;
    [ObservableProperty] private bool _lastHeardPps;
    [ObservableProperty] private bool _lastHeardHoldover;
    [ObservableProperty] private DateTimeOffset? _lastHeardFixAt;

    public bool IsYielding => PeriodSeconds > 0 && LastHeardFixAt is { } t &&
        (_time.GetUtcNow() - t).TotalSeconds < PeriodSeconds * SilencePeriods;

    partial void OnPeriodSecondsChanged(int value)
    {
        OnPropertyChanged(nameof(IsYielding));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnLastHeardFixAtChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(IsYielding));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Opis dla paska stanu: kto aktualnie "trzyma" czas magistrali.</summary>
    public string StatusText
    {
        get
        {
            if (IsYielding)
            {
                var age = (int)(_time.GetUtcNow() - LastHeardFixAt!.Value).TotalSeconds;
                var quality = string.Join("/", new[] { "FIX", LastHeardPps ? "PPS" : null, LastHeardHoldover ? "HOLDOVER" : null }.Where(s => s is not null));
                return $"węzeł 0x{LastHeardFixSource:X2} ({quality}, wiek {age} s)";
            }
            if (PeriodSeconds > 0)
                return LastSentAtDisplay is { } sent ? $"host (co {PeriodSeconds} s, ostatnio {sent:HH:mm:ss})" : $"host (co {PeriodSeconds} s)";
            return "brak (nadawanie z Huba wyłączone)";
        }
    }

    public BusTimeSyncService(CanBusService bus, TimeProvider? time = null)
    {
        _bus = bus;
        _time = time ?? TimeProvider.System;
        _bus.FrameReceived += OnFrameReceived;
        _ticker = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>Czy ten moment (okres upłynął, nie ustępujemy) wymaga wysłania SET_TIME_SYNC — czysta decyzja, oddzielona od Timer-a dla testowalności.</summary>
    public bool ShouldSendNow() =>
        PeriodSeconds > 0 && !IsYielding && (_time.GetUtcNow() - _lastSentAt).TotalSeconds >= PeriodSeconds;

    private void Tick()
    {
        RaiseOnUiThread(() =>
        {
            OnPropertyChanged(nameof(StatusText)); // wiek ostatniej ramki i IsYielding płyną z zegara, nie zdarzeń — pasek stanu odświeża się co sekundę
            if (ShouldSendNow()) _ = SendNowAsync();
        });
    }

    /// <summary>Nadaje SET_TIME_SYNC natychmiast, niezależnie od okresu/reguły ustępowania — "Synchronizuj teraz" operatora.</summary>
    public async Task SendNowAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var frame = EnvelopeCodec.BuildRequest(BroadcastNode, Opcode, SourceHost, TimeSyncCodec.BuildHostPayload(now));
        await _bus.SendAsync(frame, ct).ConfigureAwait(false);
        _lastSentAt = now;
        LastSentAtDisplay = now;
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnFrameReceived(object? sender, CanFrame frame)
    {
        var id = CanId.Unpack(frame.Id);
        if (id.Func != (byte)CanFunc.Request || id.Obj != Opcode) return;
        HandleHeardFrame(id.Arg, frame.Data);
    }

    /// <summary>
    /// Logika rozpoznania usłyszanego źródła, oddzielona od dekodowania ramki CAN — testowalna wprost, bez
    /// prawdziwej <see cref="CanBusService"/>/transportu. Patrzy wyłącznie na źródła węzłowe z bitem FIX
    /// (czas.md §Wybór źródła) — bez FIX-a albo od hosta/nieokreślone nie wpływają na regułę ustępowania.
    /// </summary>
    public void HandleHeardFrame(byte sourceArg, ReadOnlySpan<byte> data)
    {
        if (sourceArg is SourceUnspecified or SourceHost or SourceNone) return;
        if (data.Length < 4) return;

        var quality = data.Length >= 7 ? data[6] : (byte)0;
        if ((quality & 0x01) == 0) return; // brak FIX

        LastHeardFixSource = sourceArg;
        LastHeardPps = (quality & 0x02) != 0;
        LastHeardHoldover = (quality & 0x04) != 0;
        LastHeardFixAt = _time.GetUtcNow();
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Jak CanBusService.RaiseOnUiThread — Tick() biegnie na wątku Timer, a właściwości ObservableProperty wiąże WPF.</summary>
    private void RaiseOnUiThread(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext) action();
        else _uiContext.Post(_ => action(), null);
    }

    public void Dispose()
    {
        _ticker.Dispose();
        _bus.FrameReceived -= OnFrameReceived;
    }
}
