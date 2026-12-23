using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Modules.CanGeigerProbe.Protocol;
using CanSensorHub.Modules.CanGeigerProbe.ViewModels;

namespace CanSensorHub.Modules.CanGeigerProbe;

/// <summary>
/// Catalog entry the shell's "Add device" dialog and Bootloader tool use for CanGeigerProbe. Etap 1 only
/// — identical scope and reasoning to CanGnssNodeModuleDescriptor: enough for
/// <see cref="CanSensorHub.App.ViewModels.BootloaderToolViewModel"/> to flash it over CAN plus a
/// placeholder device tab. No telemetry/readings yet (Etap 2, ported from device.yaml once there is
/// something to decode).
/// </summary>
public sealed class CanGeigerProbeModuleDescriptor : IDeviceModuleDescriptor
{
    public string ModuleId => "GEIGER";
    public string DisplayName => "CanGeigerProbe — sonda G-M (licznik Geigera-Müllera)";
    public string ShortName => "GEIGER";
    public byte DefaultNodeId => CanGeigerProbeNodes.Default;
    public IReadOnlyList<CanSensorHub.Core.Protocol.ParamDescriptor> Parameters => CanGeigerProbeParams.All;
    public string Summary => "STM32L432KC · tuba STS-5 · generator HV flyback · profil 2 CanBusCommon rev. 2.1";
    public bool SupportsSimulation => false;
    public ushort DeviceType => CanGeigerProbeInfo.DeviceType;

    public byte BootloaderNodeId => CanGeigerProbeNodes.Default;
    /// <summary>ENTER_BOOTLOADER (0x0D) — universal-layer opcode shared by every CanBusCommon profile-2 node, same guard byte (0xB0) as MPCC/MPSWP/CanGnssNode.</summary>
    public byte EnterBootloaderOpcode => 0x0D;

    public IDeviceModuleInstance CreateInstance(DeviceModuleContext context) => new CanGeigerProbeDeviceViewModel(context);

    public IDisposable StartSimulator(SimulatedCanBus bus, byte nodeId) =>
        throw new NotSupportedException("CanGeigerProbe nie ma jeszcze symulatora (SupportsSimulation = false, Etap 1) — programowanie i testy wyłącznie przez prawdziwą magistralę CAN.");
}
