using System.ComponentModel;
using System.Windows;
using CanSensorHub.App.ViewModels;

namespace CanSensorHub.App.Views;

public partial class RestoreParamsWindow : Window
{
    private readonly RestoreParamsViewModel _vm;

    public RestoreParamsWindow(RestoreParamsViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>Zamknięcie w trakcie zapisu ukryłoby wynik, a węzeł zostałby zmieniony częściowo.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _vm.IsBusy;
        base.OnClosing(e);
    }
}
