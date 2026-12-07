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

        _vm.RecentNotifications.CollectionChanged += OnCollectionChanged;
        Unloaded += (_, _) => _vm.RecentNotifications.CollectionChanged -= OnCollectionChanged;
        _vm.RecentInterceptions.CollectionChanged += OnInterceptionChanged;
        Unloaded += (_, _) => _vm.RecentInterceptions.CollectionChanged -= OnInterceptionChanged;
        Loaded += (s, e) => { UpdateEmpty(); UpdateRegionBar(); RebuildPluginWidgets(); RunEntrance(); };

        // Plugin changes (install / enable / disable / delete) rebuild the
        // widget row live — only meaningful while the dashboard is the page on
        // screen; the Loaded rebuild covers every other arrival.
        Services.PluginWidgets.Changed += OnPluginWidgetsChanged;
        Unloaded += (_, _) => Services.PluginWidgets.Changed -= OnPluginWidgetsChanged;

        // Adaptive card height: the two recent-list cards take whatever height
        // is left below the top content, and both share it — no fixed 300px
        // strip with dead space under it on tall windows. Re-measured when the
        // viewport resizes and when anything above (InfoBar, plugin widgets)
        // changes size. Floor of 280 keeps the page usable when the window is
        // small, at which point it scrolls like before.
        PageScroll.SizeChanged += (_, _) => QueueCardHeightUpdate();
        TopHost.SizeChanged += (_, _) => QueueCardHeightUpdate();
    }

    /// <summary>Deferred to the next dispatcher frame: setting RecentGrid.Height
    /// inside a SizeChanged callback would mutate layout mid-pass.</summary>
    private void QueueCardHeightUpdate()
    {
        if (_cardHeightQueued) return;
        _cardHeightQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _cardHeightQueued = false;
            UpdateRecentCardHeight();
        });
    }

    private bool _cardHeightQueued;

    private void UpdateRecentCardHeight()
    {
        try
        {
            var top = TopHost.ActualHeight;
            var rootV = Root.Margin.Top + Root.Margin.Bottom;
            var avail = PageScroll.ViewportHeight - top - rootV;
            var h = Math.Max(280, Math.Floor(avail));
            if (Math.Abs(RecentGrid.Height - h) > 0.5)
                RecentGrid.Height = h;
        }
        catch { }
    }

    private void OnPluginWidgetsChanged()
    {
        DispatcherQueue.TryEnqueue(RebuildPluginWidgets);
    }

    private void RebuildPluginWidgets()
    {
        try { Services.PluginWidgets.Populate(PluginWidgetsHost); }
        catch (Exception) { /* a broken widget never takes the dashboard down */ }
    }

    /// <summary>
    /// Staggered card cascade on first arrival: the stat cards rise in one
    /// after another, then the two notification stacks follow. Composition
    /// animations, so it stays smooth over a live Mica backdrop. Runs once per
    /// page lifetime — the page is cached, and re-running the cascade on every
    /// navigation back would read as noise, not arrival.
    /// </summary>
    private bool _entered;

    private void RunEntrance()
    {
        if (_entered) return;
        _entered = true;
        var cards = new System.Collections.Generic.List<UIElement>();
        foreach (var child in LogicChildren()) cards.Add(child);
        Comp.StaggerEntrance(cards);
    }

    /// <summary>Direct card children of the page root, in XAML order.</summary>
    private System.Collections.Generic.IEnumerable<UIElement> LogicChildren()
    {
        // Named cards only: walking the raw tree would sweep in the teaching
        // tip and the region banner.
        foreach (var fe in Root.Children)
            yield return fe;
    }

    private void OnCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void OnInterceptionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty()
    {
        RecentNotiEmpty.Visibility = _vm.RecentNotifications.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentInterEmpty.Visibility = _vm.RecentInterceptions.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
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

    /// <summary>Kaspersky-style module tiles open the page that owns them.</summary>
    private void OnModuleClick(object sender, RoutedEventArgs e) => OnQuickClick(sender, e);

    /// <summary>The primary action on the home screen is a real cloud scan, not
    /// a decorative button: it opens the same page the sidebar cloud item does.
    /// </summary>
    private void OnScanClick(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("cloud");

    private void OnSettingsClick(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("set");
}
