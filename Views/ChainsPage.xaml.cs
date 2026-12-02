using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class ChainsPage : Page
{
    private readonly ConsoleViewModel _vm;

    public ChainsPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        _vm.Chains.CollectionChanged += OnCollectionChanged;
        Unloaded += (_, _) => _vm.Chains.CollectionChanged -= OnCollectionChanged;
        Loaded += (s, e) => UpdateEmpty();
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty()
    {
        var empty = _vm.Chains.Count == 0;
        ChainEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        // With no rows the tall centred empty state would overlap the header,
        // so the header only shows once there is something to list.
        ChainHeader.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    // The row template is a plain Grid, so the hover fill is toggled here instead of
    // coming from a Button template. Names declared inside a DataTemplate are not
    // reached by FindName from the template root in WinUI 3, so the fill is simply
    // the row's first child.
    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e)
        => SetRowHover(sender, true);

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e)
        => SetRowHover(sender, false);

    private static void SetRowHover(object sender, bool on)
    {
        if (sender is Panel { Children.Count: > 0 } row && row.Children[0] is Border hover)
        {
            hover.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void OnRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChainRow row })
        {
            MainWindow.Shell!.ShowChainReport(row);
        }
    }

    private void OnChainClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChainRow row })
        {
            return;
        }

        MainWindow.Shell!.ShowChainReport(row);
    }
}
