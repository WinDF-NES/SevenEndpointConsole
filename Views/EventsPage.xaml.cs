using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The SevenAgent ETA event stream: the native agent watches every running
/// program and command line through ETW, and the engine turns what it sees
/// into one row per event. Newest first — the engine hands over its 300-entry
/// ring buffer with every refresh.
/// </summary>
public sealed partial class EventsPage : Page
{
    private readonly ConsoleViewModel _vm;

    public EventsPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        _vm.Events.CollectionChanged += OnCollectionChanged;
        Unloaded += (_, _) => _vm.Events.CollectionChanged -= OnCollectionChanged;
        Loaded += (s, e) => UpdateEmpty();
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty()
    {
        EventEmpty.Visibility = _vm.Events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
