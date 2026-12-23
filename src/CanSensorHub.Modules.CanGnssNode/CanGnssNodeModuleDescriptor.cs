using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Modules.CanGnssNode.Protocol;
using CanSensorHub.Modules.CanGnssNode.ViewModels;

namespace CanSensorHub.Modules.CanGnssNode;

/// <summary>
/// Catalog entry the shell's "Add device" dialog and Bootloader tool use for CanGnssNode. Etap 1 only:
/// enough for <see cref="CanSensorHub.App.ViewModels.BootloaderToolViewModel"/> to flash it over CAN
/// (that tool is driven purely by this descriptor's Bootloader*/DeviceType/EnterBootloaderOpcode — see
/// its class doc) plus a placeholder device tab. No telemetry/readings yet: the application firmware is
/// still at E1/E2 and hasn't settled its command set (see the originating request,
/// .local/zgloszenia/2026-12-13-CanGnssNode-modul-w-hubie.md) — that's Etap 2, ported from device.yaml
/// once there is something to decode, the same way MPCC/MPSWP were.
/// </summary>
public sealed class CanGnssNodeModuleDescriptor : IDeviceModuleDescriptor
{
    public string ModuleId => "GNSS";
    public string DisplayName => "CanGnssNode — GNSS/IMU (odbiornik GNSS + jednostka inercyjna)";
    public string ShortName => "GNSS";
    public byte DefaultNodeId => CanGnssNodeNodes.Default;
    public IReadOnlyList<CanSensorHub.Core.Protocol.ParamDescriptor> Parameters => CanGnssNodeParams.All;
    public string Summary => "STM32L432KC · Quectel L76-L (GNSS) + FXOS8700CQ (IMU) · profil 2 CanBusCommon rev. 2.1";
    public bool SupportsSimulation => false;
    public ushort DeviceType => CanGnssNodeInfo.DeviceType;

    public byte BootloaderNodeId => CanGnssNodeNodes.Default;
    /// <summary>ENTER_BOOTLOADER (0x0D) — universal-layer opcode shared by every CanBusCommon profile-2 node, same guard byte (0xB0) as MPCC/MPSWP.</summary>
    public byte EnterBootloaderOpcode => 0x0D;

    public IDeviceModuleInstance CreateInstance(DeviceModuleContext context) => new CanGnssNodeDeviceViewModel(context);

    public IDisposable StartSimulator(SimulatedCanBus bus, byte nodeId) =>
        throw new NotSupportedException("CanGnssNode nie ma jeszcze symulatora (SupportsSimulation = false, Etap 1) — programowanie i testy wyłącznie przez prawdziwą magistralę CAN.");
}
