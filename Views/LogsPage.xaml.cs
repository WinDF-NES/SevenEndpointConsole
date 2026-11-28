using Microsoft.UI.Xaml.Controls;

namespace SevenEndpoint.Console.Views;

public sealed partial class LogsPage : Page
{
    public LogsPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;
    }
}
