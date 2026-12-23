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
    ListParams = 0x13,
}

/// <summary>Parametry uniwersalne, które mają szczególne znaczenie przy przenoszeniu konfiguracji.</summary>
public static class UniversalParam
{
    public const byte NodeId = 0x01;
    public const byte CalLock = 0x09;
}
