using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class DashboardPage : Page
{
    private readonly ConsoleViewModel _vm;

    public DashboardPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        _vm.RecentNotifications.CollectionChanged += (s, e) => UpdateEmpty();
        _vm.RecentInterceptions.CollectionChanged += (s, e) => UpdateEmpty();
        Loaded += (s, e) => { UpdateEmpty(); UpdateRegionBar(); };
    }

    private void UpdateEmpty()
    {
        RecentNotiEmpty.Visibility = _vm.RecentNotifications.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentInterEmpty.Visibility = _vm.RecentInterceptions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Shows the restriction banner when the selected region loses anything.
    /// Not closable: the state is still true after it is dismissed, so a banner
    /// that can be waved away would eventually leave the console looking normal
    /// while half of it does not work.
    /// </summary>
    private void UpdateRegionBar()
    {
        var region = AppSettings.Region;
        var off = RegionPolicy.IsRestricted(region);
        RegionBar.IsOpen = off;
        if (!off) return;

        // Same sentence the settings row shows, so the two places agree.
        RegionBar.Message = RegionPolicy.DescribeDisabled(region);
    }

    private void OnNotiClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotificationRow row })
        {
            MainWindow.Shell!.ShowNotificationDetail(row);
        }
    }

    /// <summary>Shortcut cards open the same page the sidebar item does.</summary>
    private void OnQuickClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            MainWindow.Shell?.OpenTag(tag);
        }
    }
}
