using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>One card in the store grid. Bound with classic {Binding} so no
/// x:DataType / generated-code dependency is introduced.</summary>
public sealed class StoreCard
{
    public StoreEntry Entry { get; init; } = new();
    public string Name { get; init; } = "";
    public string AuthorLine { get; init; } = "";
    public string Description { get; init; } = "";
    public string Tags { get; init; } = "";
    public string StatusLine { get; init; } = "";
    public string KindLabel { get; init; } = "";
    public BitmapImage? Icon { get; init; }
    public BitmapImage? Preview { get; init; }
    public Brush KindBrush { get; init; } = new SolidColorBrush();
}

public sealed partial class PluginStorePage : Page
{
    private static readonly Brush FeatureBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1D, 0x8A, 0x4E));
    private static readonly Brush ModificationBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0x46, 0xC8));
    private static readonly Brush ResourceBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x78, 0x18));

    private readonly ConsoleViewModel _vm;
    private StoreIndex _index = new();
    private PluginKind? _filter;
    private StoreCard? _detail;
    private bool _loadedOnce;
    private bool _busy;
    private bool _closing;

    public PluginStorePage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
        Loaded += async (_, _) => await LoadAsync();

        // PipsPager mirrors the screenshot FlipView in both directions; the
        // guards keep the two-way wiring from echoing the same index back.
        ShotFlip.SelectionChanged += (_, _) =>
        {
            if (ShotFlip.SelectedIndex >= 0 && ShotPager.SelectedPageIndex != ShotFlip.SelectedIndex)
                ShotPager.SelectedPageIndex = ShotFlip.SelectedIndex;
        };
        ShotPager.SelectedIndexChanged += (_, _) =>
        {
            if (ShotPager.SelectedPageIndex >= 0
                && ShotPager.SelectedPageIndex < ShotFlip.Items.Count
                && ShotFlip.SelectedIndex != ShotPager.SelectedPageIndex)
            {
                ShotFlip.SelectedIndex = ShotPager.SelectedPageIndex;
            }
        };
    }

    private static string T(string key) => Localization.T(key);

    private static BitmapImage? Bitmap(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try { return new BitmapImage(new Uri(path, UriKind.Absolute)); }
        catch (Exception) { return null; }
    }

    private static Brush BrushFor(PluginKind kind) => kind switch
    {
        PluginKind.Modification => ModificationBrush,
        PluginKind.Resource => ResourceBrush,
        _ => FeatureBrush,
    };

    private async Task LoadAsync()
    {
        if (_loadedOnce) return;
        _loadedOnce = true;

        // Render the bundled repository first so the store never waits on a
        // blocked GitHub connection; the online index then replaces it in place.
        _index = PluginRepository.OfflineIndex();
        StatusText.Text = T("Plug_Offline");
        IndexStamp.Text = string.IsNullOrEmpty(_index.Updated)
            ? "" : string.Format(T("Plug_Updated"), _index.Updated);
        ApplyFilterLabels();
        BuildCards();

        StatusText.Text = T("Plug_Checking");
        var (index, online) = await PluginRepository.GetIndexAsync();
        if (!online)
        {
            StatusText.Text = T("Plug_Offline");
            return;
        }
        _index = index;
        StatusText.Text = T("Plug_Online");
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCards();
    }

    private void ApplyFilterLabels()
    {
        FilterAll.Content = T("Plug_All");
        FilterFeature.Content = T("Plug_KindFeature");
        FilterModification.Content = T("Plug_KindModification");
        FilterResource.Content = T("Plug_KindResource");
        StyleFilter(FilterAll, _filter is null);
        StyleFilter(FilterFeature, _filter == PluginKind.Feature);
        StyleFilter(FilterModification, _filter == PluginKind.Modification);
        StyleFilter(FilterResource, _filter == PluginKind.Resource);
    }

    private static void StyleFilter(Button button, bool on)
    {
        try
        {
            var res = Application.Current.Resources;
            button.Style = (Style)res[on ? "AccentButtonStyle" : "DefaultButtonStyle"];
        }
        catch (Exception) { /* resource missing: the label still tells the state */ }
    }

    private void BuildCards()
    {
        var cards = new List<StoreCard>();
        foreach (var e in _index.Plugins)
        {
            if (_filter is not null && e.Kind != _filter) continue;
            var installed = PluginStore.IsInstalled(e.Id);
            var iconPath = PluginRepository.CacheFile(e, e.Icon);
            var previewPath = PluginRepository.CacheFile(e, e.Screenshots.FirstOrDefault() ?? e.Icon);
            cards.Add(new StoreCard
            {
                Entry = e,
                Name = e.Name,
                AuthorLine = e.Author + "  ·  v" + e.Version,
                Description = e.Description,
                Tags = string.Join(" · ", e.Tags.Take(3)),
                StatusLine = installed ? T("Plug_Installed") : T("Plug_Install"),
                KindLabel = T(e.KindKey),
                KindBrush = BrushFor(e.Kind),
                Icon = Bitmap(iconPath),
                Preview = Bitmap(previewPath) ?? Bitmap(iconPath),
            });
        }
        StoreGrid.ItemsSource = cards;
        CountText.Text = string.Format(T("Plug_StoreCount"), cards.Count);
        EmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetFilter(PluginKind? kind)
    {
        _filter = kind;
        ApplyFilterLabels();
        BuildCards();
    }

    private void OnFilterAll(object sender, RoutedEventArgs e) => SetFilter(null);
    private void OnFilterFeature(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Feature);
    private void OnFilterModification(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Modification);
    private void OnFilterResource(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Resource);

    // Card hover: the default GridViewItem hover is hidden under the opaque
    // card Border, so the accent ring is drawn on the card itself instead.
    private void OnCardEnter(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border card) return;
        try
        {
            card.BorderBrush = (Brush)Application.Current.Resources["Accent"];
            card.BorderThickness = new Thickness(1.4);
        }
        catch (Exception) { }
    }

    private void OnCardExit(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border card) return;
        try
        {
            card.BorderBrush = (Brush)Application.Current.Resources["Border"];
            card.BorderThickness = new Thickness(1);
        }
        catch (Exception) { }
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        // Debounced: the current cards stay on screen while the online index
        // is re-checked, so a slow GitHub never blanks the page.
        if (_busy) return;
        RefreshButton.IsEnabled = false;
        StatusText.Text = T("Plug_Checking");
        var (index, online) = await PluginRepository.GetIndexAsync();
        RefreshButton.IsEnabled = true;
        if (!online)
        {
            StatusText.Text = T("Plug_Offline");
            return;
        }
        _index = index;
        StatusText.Text = T("Plug_Online");
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCards();
    }

    private void OnOpenManage(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("plugins");

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StoreCard card) ShowDetail(card);
    }

    private void ShowDetail(StoreCard card)
    {
        var e = card.Entry;
        _detail = card;
        DetailName.Text = e.Name;
        DetailVersion.Text = "v" + e.Version;
        DetailAuthor.Text = T("Plug_Author") + ": " + e.Author;
        DetailKind.Text = T(e.KindKey);
        DetailKindBadge.Background = BrushFor(e.Kind);
        DetailDesc.Text = e.Description;
        DetailTags.Text = string.Join("  ·  ", e.Tags);
        DetailSize.Text = T("Plug_Size") + ": " + e.DisplaySize
                          + "    " + T("Plug_Type") + ": " + T(e.KindKey);
        DetailIcon.Source = card.Icon;
        HomeLink.Content = string.IsNullOrEmpty(e.HomepageLabel)
            ? T("Plug_OpenHomepage")
            : e.HomepageLabel + "  ↗";

        var shots = new List<BitmapImage>();
        foreach (var rel in e.Screenshots)
        {
            var image = Bitmap(PluginRepository.CacheFile(e, rel));
            if (image is not null) shots.Add(image);
        }
        ShotFlip.ItemsSource = shots;
        ShotPager.NumberOfPages = shots.Count;
        ShotPager.SelectedPageIndex = shots.Count > 0 ? 0 : -1;
        ShotPager.Visibility = shots.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ShotFlip.Visibility = shots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoShotsText.Visibility = shots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DetailStatus.Text = "";
        RefreshInstallButton();
        AnimateDetailOpen();
    }

    private void RefreshInstallButton()
    {
        if (_detail is null) return;
        var installed = PluginStore.IsInstalled(_detail.Entry.Id);
        InstallButton.Content = installed ? T("Plug_Reinstall") : T("Plug_Install");
        InstallButton.IsEnabled = !_busy;
    }

    // ============ detail sheet motion ============

    private void AnimateDetailOpen()
    {
        if (DetailPane.Visibility == Visibility.Visible) return;
        DetailPane.Opacity = 0;
        DetailCard.RenderTransform = new CompositeTransform { ScaleX = 0.96, ScaleY = 0.96 };
        DetailPane.Visibility = Visibility.Visible;
        FadeTo(DetailPane, 1.0, 200);
        ScaleTo(DetailCard, 1.0, 220);
    }

    private async void CloseDetailPane()
    {
        if (DetailPane.Visibility != Visibility.Visible || _closing) return;
        _closing = true;
        await FadeOutAsync();
        _closing = false;
        DetailPane.Visibility = Visibility.Collapsed;
    }

    private static void FadeTo(UIElement target, double to, int ms)
    {
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da, target);
        Storyboard.SetTargetProperty(da, "Opacity");
        sb.Children.Add(da);
        sb.Begin();
    }

    private static void ScaleTo(UIElement target, double to, int ms)
    {
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da, target);
        Storyboard.SetTargetProperty(da, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
        sb.Children.Add(da);
        var da2 = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da2, target);
        Storyboard.SetTargetProperty(da2, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
        sb.Children.Add(da2);
        sb.Begin();
    }

    private Task FadeOutAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
        };
        Storyboard.SetTarget(da, DetailPane);
        Storyboard.SetTargetProperty(da, "Opacity");
        sb.Children.Add(da);
        sb.Completed += (_, _) => tcs.TrySetResult(true);
        sb.Begin();
        return tcs.Task;
    }

    private void OnBack(object sender, RoutedEventArgs e) => CloseDetailPane();

    private void OnDetailBackdrop(object sender, PointerRoutedEventArgs e)
        => CloseDetailPane();

    private void OnDetailCardPointer(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnEscInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (DetailPane.Visibility != Visibility.Visible) return;
        args.Handled = true;
        CloseDetailPane();
    }

    private async void OnHomepageClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null || string.IsNullOrWhiteSpace(_detail.Entry.Homepage)) return;
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(_detail.Entry.Homepage)); }
        catch (Exception) { /* no browser association: leave the sheet open */ }
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _busy) return;
        _busy = true;
        InstallButton.IsEnabled = false;
        InstallButton.Content = T("Plug_Installing");
        InstallProgress.Visibility = Visibility.Visible;
        RefreshButton.IsEnabled = false;
        DetailStatus.Text = "";

        var progress = new Progress<string>(file =>
        {
            DetailStatus.Text = file;
        });

        var (ok, message) = await PluginRepository.InstallAsync(_detail.Entry, progress);
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();

        _busy = false;
        InstallProgress.Visibility = Visibility.Collapsed;
        RefreshButton.IsEnabled = true;
        DetailStatus.Text = ok
            ? string.Format(T("Plug_InstallOk"), message)
            : string.Format(T("Plug_InstallFail"), message);
        RefreshInstallButton();
        BuildCards();
    }
}
