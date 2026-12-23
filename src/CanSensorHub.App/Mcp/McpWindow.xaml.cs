using System.Windows;

namespace CanSensorHub.App.Mcp;

public partial class McpWindow : Window
{
    public McpWindow(McpViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
