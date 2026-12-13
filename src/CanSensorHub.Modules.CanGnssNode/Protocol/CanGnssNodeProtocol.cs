namespace CanSensorHub.Modules.CanGnssNode.Protocol;

/// <summary>
/// Identity constants for CanGnssNode (GNSS + IMU node: STM32L432KC, Quectel L76-L, FXOS8700CQ),
/// CanBusCommon profile 2, standard revision 2.1. Values from the node's own
/// <c>protocol/device.yaml</c> and <c>firmware/CanGnssNode_BL/Core/Inc/bl_board.h</c> (see
/// <c>.local/zgloszenia/2026-12-13-CanGnssNode-modul-w-hubie.md</c>).
///
/// Etap 1 (this port): bootloader programming only — <see cref="CanGnssNodeModuleDescriptor"/> is
/// enough on its own for that (the shell's Bootloader tool talks to <see cref="BootloaderNodeId"/>
/// generically, the same way it already does for MPCC/MPSWP). The application firmware is still at
/// E1/E2, so no REQUEST opcodes, telemetry channels or parameters are ported here yet — that is Etap 2,
/// generated from <c>device.yaml</c> once the node actually broadcasts something, matching the pattern
/// already used for MPCC/MPSWP (protocol.yaml -> Protocol/*.cs).
/// </summary>
public static class CanGnssNodeNodes
{
    public const byte Broadcast = 0xFF;
    public const byte Unconfigured = 0x00;
    /// <summary>Node range reserved for CanGnssNode instances is 0x20-0x2F (param NODE_ID); this is the factory default.</summary>
    public const byte Default = 0x20;
}

public static class CanGnssNodeInfo
{
    /// <summary>DEVICE_TYPE from CanBusCommon's device type registry — reported by the running app's identity frame and by bootloader v1.1's HELLO.</summary>
    public const ushort DeviceType = 0x0003;
}
