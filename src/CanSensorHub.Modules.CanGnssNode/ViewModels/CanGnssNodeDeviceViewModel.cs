using CommunityToolkit.Mvvm.ComponentModel;
using CanSensorHub.Core.Modules;
using CanSensorHub.Modules.CanGnssNode.Views;

namespace CanSensorHub.Modules.CanGnssNode.ViewModels;

/// <summary>
/// Placeholder device tab for CanGnssNode — Etap 1 (bootloader programming only, see
/// <see cref="CanGnssNodeModuleDescriptor"/>). Deliberately does not open any CAN traffic of its own:
/// the running application firmware is still at E1/E2 and its command set (opcodes, telemetry channels,
/// parameters) isn't settled yet, so there is nothing safe to decode here. Flashing it goes through the
/// shell's shared Bootloader tool, which only needs the descriptor, not this instance. Etap 2 replaces
/// this class with a real view model once device.yaml exists to port from.
/// </summary>
public sealed partial class CanGnssNodeDeviceViewModel : ObservableObject, IDeviceModuleInstance
{
    public byte NodeId { get; }
    public string InstanceName { get; }
    public object View { get; }
    public string HeaderText { get; }
    /// <summary>Always false: this stub never listens to the bus, so "online" can't be claimed honestly yet.</summary>
    public bool IsOnline => false;

    public event EventHandler? HeaderChanged { add { } remove { } }

    public CanGnssNodeDeviceViewModel(DeviceModuleContext context)
    {
        NodeId = context.NodeId;
        InstanceName = context.InstanceName;
        HeaderText = $"{InstanceName} (NODE=0x{context.NodeId:X2}) — tylko bootloader";
        View = new CanGnssNodeDeviceView { DataContext = this };
    }

    public void Dispose() { }
}
