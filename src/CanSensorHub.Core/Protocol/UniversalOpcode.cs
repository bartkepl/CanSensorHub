namespace CanSensorHub.Core.Protocol;

/// <summary>
/// Komendy uniwersalne warstwy wspólnej (<c>universal_opcodes</c> w CanBusCommon/protocol/common.yaml),
/// których Hub używa bez znajomości typu węzła. Numery są takie same na każdym węźle.
/// </summary>
public enum UniversalOpcode : byte
{
    GetInfo = 0x01,
    ReadParam = 0x04,
    WriteParam = 0x05,
    SaveConfig = 0x07,
    LoadDefaults = 0x08,
    GetStatus = 0x0B,
    ListParams = 0x13,
    GetCounters = 0x16,
    /// <summary>Komenda powszechna (<c>common_practice_opcodes</c>), dostępna przy zdolności STATUS_EXT.</summary>
    GetStatusExt = 0x20,
}

/// <summary>Parametry uniwersalne, które mają szczególne znaczenie przy przenoszeniu konfiguracji.</summary>
public static class UniversalParam
{
    public const byte NodeId = 0x01;
    public const byte CalLock = 0x09;
}
