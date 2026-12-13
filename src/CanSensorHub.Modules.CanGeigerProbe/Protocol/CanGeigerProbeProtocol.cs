namespace CanSensorHub.Modules.CanGeigerProbe.Protocol;

/// <summary>
/// Identity constants for CanGeigerProbe (G-M sonda: STM32L432KC, tuba STS-5, generator HV flyback),
/// CanBusCommon profile 2, standard revision 2.1. Values from the node's own
/// <c>protocol/device.yaml</c> and <c>firmware/CanGeigerProbe_BL/Core/Inc/bl_board.h</c> (see
/// <c>.local/zgloszenia/zamkniete/2026-12-13-CanGeigerProbe-modul-w-hubie.md</c>).
///
/// Etap 1 (this port): bootloader programming only — same scope and reasoning as CanGnssNode's own
/// Etap 1 (<c>CanGnssNodeModuleDescriptor</c>). Etap 2 (telemetry/commands/parameters, ported from
/// device.yaml) follows once the node's application firmware is further along.
/// </summary>
public static class CanGeigerProbeNodes
{
    public const byte Broadcast = 0xFF;
    public const byte Unconfigured = 0x00;
    /// <summary>Node range reserved for CanGeigerProbe instances is 0x30-0x3F (param NODE_ID); this is the factory default.</summary>
    public const byte Default = 0x30;
}

public static class CanGeigerProbeInfo
{
    /// <summary>DEVICE_TYPE from CanBusCommon's device type registry — reported by the running app's identity frame and by bootloader v1.1's HELLO.</summary>
    public const ushort DeviceType = 0x0004;
}
