using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class NotificationsPage : Page
{
    private readonly ConsoleViewModel _vm;

    public NotificationsPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        _vm.Notifications.CollectionChanged += OnCollectionChanged;
        Unloaded += (_, _) => _vm.Notifications.CollectionChanged -= OnCollectionChanged;
        Loaded += (s, e) => UpdateEmpty();
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty()
    {
        NotiEmpty.Visibility = _vm.Notifications.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNotiClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotificationRow row })
        {
            MainWindow.Shell!.ShowNotificationDetail(row);
        }
    }
}
