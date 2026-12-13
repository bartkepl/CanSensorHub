using CommunityToolkit.Mvvm.ComponentModel;
using CanSensorHub.Core.Modules;
using CanSensorHub.Modules.CanGeigerProbe.Views;

namespace CanSensorHub.Modules.CanGeigerProbe.ViewModels;

/// <summary>
/// Placeholder device tab for CanGeigerProbe — Etap 1 (bootloader programming only, see
/// <see cref="CanGeigerProbeModuleDescriptor"/>). Deliberately does not open any CAN traffic of its own
/// (same reasoning as CanGnssNodeDeviceViewModel): flashing goes through the shell's shared Bootloader
/// tool, which only needs the descriptor, not this instance. Etap 2 replaces this class with a real view
/// model once device.yaml is ported.
/// </summary>
public sealed partial class CanGeigerProbeDeviceViewModel : ObservableObject, IDeviceModuleInstance
{
    public byte NodeId { get; }
    public string InstanceName { get; }
    public object View { get; }
    public string HeaderText { get; }
    /// <summary>Always false: this stub never listens to the bus, so "online" can't be claimed honestly yet.</summary>
    public bool IsOnline => false;

    public event EventHandler? HeaderChanged { add { } remove { } }

    public CanGeigerProbeDeviceViewModel(DeviceModuleContext context)
    {
        NodeId = context.NodeId;
        InstanceName = context.InstanceName;
        HeaderText = $"{InstanceName} (NODE=0x{context.NodeId:X2}) — tylko bootloader";
        View = new CanGeigerProbeDeviceView { DataContext = this };
    }

    public void Dispose() { }
}
