using System.Windows.Controls;
using CanSensorHub.Modules.CanGnssNode.ViewModels;

namespace CanSensorHub.Modules.CanGnssNode.Views;

public partial class CanGnssNodeDeviceView : UserControl
{
    public CanGnssNodeDeviceView()
    {
        InitializeComponent();
        RootTabs.SelectionChanged += OnTabSelectionChanged;
    }

    /// <summary>GET_GNSS_DIAG/GET_SATS odświeżają się cyklicznie tylko, gdy zakładka "Diagnostyka GNSS" jest aktualnie widoczna (zgłoszenie 2026-12-14-CanGnssNode-diagnostyka-gnss.md §5) — stąd śledzenie zakładek zamiast stałego pollingu w ViewModelu.</summary>
    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender != RootTabs || DataContext is not CanGnssNodeDeviceViewModel vm) return;
        if (e.RemovedItems.Contains(DiagGnssTab)) vm.SetGnssDiagTabVisible(false);
        if (e.AddedItems.Contains(DiagGnssTab)) vm.SetGnssDiagTabVisible(true);
    }
}
