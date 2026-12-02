using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class InterceptionsPage : Page
{
    private readonly ConsoleViewModel _vm;

    public InterceptionsPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        _vm.Interceptions.CollectionChanged += OnCollectionChanged;
        Unloaded += (_, _) => _vm.Interceptions.CollectionChanged -= OnCollectionChanged;
        Loaded += (s, e) => UpdateEmpty();
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty()
    {
        InterEmpty.Visibility = _vm.Interceptions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InterceptionRow row })
        {
            MainWindow.Shell!.ShowInterceptionDetail(row);
        }
    }
}
