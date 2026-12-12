using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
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
    public string CategoryLabel { get; init; } = "";
    /// <summary>Visible only on AI-authored cards, and only while the AI
    /// shelf switch is on (they are filtered out entirely when it is off).</summary>
    public Visibility AiBadgeVisibility { get; init; } = Visibility.Collapsed;
    /// <summary>Filled/outline star glyph for the card's bookmark toggle.</summary>
    public string StarGlyph { get; init; } = "\uE734";
    public string StarTip { get; init; } = "";
    /// <summary>Gold when starred, accent otherwise — a starred card should
    /// read at a glance, same convention as GitHub.</summary>
    public Brush StarBrush { get; init; } = new SolidColorBrush();
    public Brush StarBg { get; init; } = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    /// <summary>Per-machine install count, e.g. "已装 3 次". Collapsed at zero.</summary>
    public string InstallLine { get; init; } = "";
    public Visibility InstallVisibility { get; init; } = Visibility.Collapsed;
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
    private string? _category;
    private string _search = "";
    private StoreCard? _detail;
    private bool _loadedOnce;
    private bool _busy;
    private bool _closing;
    /// <summary>Guards the initial IsOn assignment so restoring the saved
    /// AI-shelf preference does not double-write settings or rebuild cards
    /// before the page has an index.</summary>
    private bool _suppressAiToggle = true;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchTimer;

    public PluginStorePage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
        AiToggle.IsOn = AppSettings.ShowAiPlugins;
        _suppressAiToggle = false;
        InitSortBox();
        Loaded += async (_, _) => await LoadAsync();

        // Column count follows the window instead of being pinned to three.
        // Each card's poster is 16:9 in a fixed 146 px tall preview, so a card
        // ~260 px wide (146 * 16/9) shows the whole poster; wider cards crop it.
        // Keep cards near that width and add columns as the window grows, so a
        // poster is never stretched wide and clipped. Stretch=Uniform in XAML
        // is the final guard for the few pixels of ratio drift.
        StoreGrid.SizeChanged += (_, _) => UpdateStoreColumns();
        Loaded += (_, _) => UpdateStoreColumns();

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

    /// <summary>Posters are 16:9 in a 146 px tall preview, so a card about
    /// 260 px wide (146 * 16/9) renders one without cropping. Pick the column
    /// count from the window width at that target card width, clamped so a
    /// narrow window never drops below two cards and an ultra-wide one never
    /// turns into a wall of thin slivers. The gutter is inside each slot, so
    /// slot width = available / columns is all that is needed.</summary>
    private const double TargetCardWidth = 260;
    private const int MinStoreColumns = 2;
    private const int MaxStoreColumns = 8;

    private void UpdateStoreColumns()
    {
        if (StoreGrid.ItemsPanelRoot is not ItemsWrapGrid wrap) return;
        var available = StoreGrid.ActualWidth;
        if (available <= 0) return;

        var columns = Math.Clamp(
            (int)Math.Floor(available / TargetCardWidth),
            MinStoreColumns, MaxStoreColumns);

        if (wrap.MaximumRowsOrColumns != columns)
            wrap.MaximumRowsOrColumns = columns;
        wrap.ItemWidth = Math.Floor(available / columns);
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

    /// <summary>Status line for a successful index fetch: plain "connected"
    /// when the direct GitHub route worked, "connected via mirror &lt;host&gt;"
    /// when the failover had to detour. Tells the user why the store is slow
    /// without exposing any of the retry machinery.</summary>
    private string OnlineStatusText()
    {
        var host = PluginRepository.LastMirrorHost;
        return host.Length == 0
            ? T("Plug_Online")
            : string.Format(T("Plug_Mirror"), host);
    }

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
        BuildCategoryChips();
        BuildCards();

        StatusText.Text = T("Plug_Checking");
        var (index, online) = await PluginRepository.GetIndexAsync();
        if (!online)
        {
            StatusText.Text = T("Plug_Offline");
            return;
        }
        _index = index;
        StatusText.Text = OnlineStatusText();
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCategoryChips();
        await WarmThenRebuildAsync(index);
    }

    /// <summary>Fresh artwork lives in the repository, not in the EXE's
    /// embedded copy. Pull icons/screenshots over the network first (bounded
    /// so a dead route never blocks the page), then rebuild cards so every
    /// thumbnail binds to a new, content-hashed file.</summary>
    private async Task WarmThenRebuildAsync(StoreIndex index)
    {
        try
        {
            using var warmCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await PluginRepository.WarmCacheAsync(index, warmCts.Token).ConfigureAwait(true);
        }
        catch (Exception) { }
        BuildCards();
    }

    // ============ filters: kind chips, category chips, search ============

    private void ApplyFilterLabels()
    {
        FilterAll.Content = T("Plug_All");
        FilterFeature.Content = T("Plug_KindFeature");
        FilterModification.Content = T("Plug_KindModification");
        FilterResource.Content = T("Plug_KindResource");
        AiToggle.OnContent = T("Plug_ShowAi");
        AiToggle.OffContent = T("Plug_ShowAi");
        StyleFilter(FilterAll, _filter is null);
        StyleFilter(FilterFeature, _filter == PluginKind.Feature);
        StyleFilter(FilterModification, _filter == PluginKind.Modification);
        StyleFilter(FilterResource, _filter == PluginKind.Resource);
    }

    /// <summary>Rebuilds the category chip row from the live index, so a plugin
    /// author adding a category to index.json gets a chip with zero host work.
    /// The category key list is closed (report/appearance/security/tool/other)
    /// to keep translations finite; unknown raw values land in "other".
    /// AI-only categories are skipped while the AI shelf is hidden, so no chip
    /// ever leads to an empty grid.</summary>
    private void BuildCategoryChips()
    {
        CatRow.Children.Clear();
        CatRow.Children.Add(CategoryChip(null, T("Plug_CatAll")));
        var visible = _index.Plugins.Where(p => AiToggle.IsOn || !p.AiDeveloped);
        foreach (var key in visible.Select(p => p.CategoryKey).Distinct()
                     .OrderBy(k => k == "other" ? 1 : 0).ThenBy(k => k))
        {
            var label = T("Plug_Cat_" + char.ToUpperInvariant(key[0]) + key[1..]);
            CatRow.Children.Add(CategoryChip(key, label));
        }
    }

    private Button CategoryChip(string? key, string label)
    {
        var chip = new Button { Content = label, MinWidth = 76 };
        chip.Click += (_, _) =>
        {
            _category = key;
            BuildCategoryChips();
            BuildCards();
        };
        StyleFilter(chip, Equals(_category, key));
        return chip;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Debounced: rebuilding the grid for every keystroke stutters; 250 ms
        // of quiet is imperceptible but keeps the rebuild to one per burst.
        if (_searchTimer is null)
        {
            _searchTimer = DispatcherQueue.CreateTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(250);
            _searchTimer.IsRepeating = false;
            _searchTimer.Tick += (_, _) => BuildCards();
        }
        _search = SearchBox.Text.Trim();
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    /// <summary>AI shelf switch. Persisted via AppSettings so the preference
    /// survives restarts; rebuilds both the chip row (AI-only categories must
    /// disappear too) and the card grid.</summary>
    private void OnAiToggle(object sender, RoutedEventArgs e)
    {
        if (_suppressAiToggle) return;
        AppSettings.SetShowAiPlugins(AiToggle.IsOn);
        BuildCategoryChips();
        BuildCards();
    }

    // ---- sort + star ----

    private bool _suppressSort;

    /// <summary>Sort selector (default / stars / installs). Items are filled in
    /// code so the labels follow the active language; the persisted index is
    /// restored behind the suppress flag so restoring doesn't write back.</summary>
    private void InitSortBox()
    {
        _suppressSort = true;
        SortBox.Items.Clear();
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortDefault") });
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortStars") });
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortInstalls") });
        SortBox.SelectedIndex = AppSettings.StoreSort;
        _suppressSort = false;
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSort) return;
        AppSettings.SetStoreSort(SortBox.SelectedIndex);
        BuildCards();
    }

    /// <summary>Card star toggle. Rebuilds the grid so the star glyph flips and
    /// an active "by stars" sort re-ranks immediately.</summary>
    private void OnStarClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StoreCard card) return;
        AppSettings.ToggleStar(card.Entry.Id);
        BuildCards();
        // The detail sheet may be open on this very plugin — keep its Star
        // button in step with the card underneath.
        if (_detail is not null && string.Equals(_detail.Entry.Id, card.Entry.Id, StringComparison.OrdinalIgnoreCase))
            RefreshDetailStar();
    }

    private static readonly Windows.UI.Color StarYellow =
        Windows.UI.Color.FromArgb(0xFF, 0xEA, 0xC5, 0x4F);

    private static Brush StarBrushFor(bool starred)
        => starred
            ? new SolidColorBrush(StarYellow)
            : Application.Current.Resources["Accent"] as Brush ?? new SolidColorBrush();

    /// <summary>Detail-sheet Star button: filled gold star + gold label while
    /// starred, outline accent star otherwise.</summary>
    private void RefreshDetailStar()
    {
        if (_detail is null) return;
        var starred = AppSettings.IsStarred(_detail.Entry.Id);
        DetailStarGlyph.Text = starred ? "\uE735" : "\uE734";
        DetailStarGlyph.Foreground = StarBrushFor(starred);
        ToolTipService.SetToolTip(DetailStarButton,
            starred ? T("Plug_StarRemove") : T("Plug_StarAdd"));
    }

    private void OnDetailStarClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        AppSettings.ToggleStar(_detail.Entry.Id);
        RefreshDetailStar();
        // Rebuild the grid behind the sheet so the card flips too and an
        // active "by stars" sort re-ranks.
        BuildCards();
    }

    private void BuildCards()
    {
        var cards = new List<StoreCard>();
        var installedList = PluginStore.Scan();

        // Filter first, sort second: the sort modes below work on the visible
        // set so a hidden (AI) entry can never surface through a sort.
        var list = _index.Plugins.Where(e =>
        {
            if (!AiToggle.IsOn && e.AiDeveloped) return false;
            if (_filter is not null && e.Kind != _filter) return false;
            if (_category is not null && e.CategoryKey != _category) return false;
            if (_search.Length > 0 && !Matches(e)) return false;
            return true;
        }).ToList();

        // 0 = index order; 1 = starred first, busier installs as a tiebreak;
        // 2 = install count. All counters are per-machine (see AppSettings).
        switch (AppSettings.StoreSort)
        {
            case 1:
                list = list
                    .OrderByDescending(e => AppSettings.IsStarred(e.Id) ? 1 : 0)
                    .ThenByDescending(e => AppSettings.InstallCount(e.Id))
                    .ToList();
                break;
            case 2:
                list = list
                    .OrderByDescending(e => AppSettings.InstallCount(e.Id))
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                break;
        }

        foreach (var e in list)
        {
            var local = installedList.FirstOrDefault(
                p => string.Equals(p.Id, e.Id, StringComparison.OrdinalIgnoreCase));
            var installed = local is not null;
            var updatable = installed && e.NewerThan(local!.Version);
            var iconPath = PluginRepository.CacheFile(e, e.Icon);
            var previewPath = PluginRepository.CacheFile(e, e.Screenshots.FirstOrDefault() ?? e.Icon);

            // Card status is a plain native WinUI button (accent styling comes
            // from the theme itself) — no custom badge colors anymore.
            string statusLine;
            if (updatable)
                statusLine = T("Plug_UpdateBadge") + " → v" + e.Version;
            else
                statusLine = installed ? T("Plug_Installed") : T("Plug_Install");

            var installs = AppSettings.InstallCount(e.Id);
            var starred = AppSettings.IsStarred(e.Id);

            cards.Add(new StoreCard
            {
                Entry = e,
                Name = e.Name,
                AuthorLine = e.Author + "  ·  v" + e.Version,
                Description = e.Description,
                Tags = string.Join(" · ", e.Tags.Take(3)),
                StatusLine = statusLine,
                KindLabel = T(e.KindKey),
                CategoryLabel = T(e.CategoryLocKey),
                AiBadgeVisibility = e.AiDeveloped ? Visibility.Visible : Visibility.Collapsed,
                StarGlyph = starred ? "\uE735" : "\uE734",
                StarTip = starred ? T("Plug_StarRemove") : T("Plug_StarAdd"),
                StarBrush = StarBrushFor(starred),
                StarBg = new SolidColorBrush(starred
                    ? Windows.UI.Color.FromArgb(0x2E, 0xEA, 0xC5, 0x4F)
                    : Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                InstallLine = installs > 0 ? string.Format(T("Plug_Installs"), installs) : "",
                InstallVisibility = installs > 0 ? Visibility.Visible : Visibility.Collapsed,
                KindBrush = BrushFor(e.Kind),
                Icon = Bitmap(iconPath),
                Preview = Bitmap(previewPath) ?? Bitmap(iconPath),
            });
        }
        StoreGrid.ItemsSource = cards;
        CountText.Text = string.Format(T("Plug_StoreCount"), cards.Count);
        EmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Search covers every user-visible field: name, author,
    /// description, tags and the raw category string.</summary>
    private bool Matches(StoreEntry e)
    {
        var q = _search;
        return e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Author.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))
               || e.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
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

    // ============ local install ============

    private async void OnLocalZip(object sender, RoutedEventArgs e)
        => await PickAndInstallAsync(allowZip: true, allowFolder: false);

    private async void OnLocalFolder(object sender, RoutedEventArgs e)
        => await PickAndInstallAsync(allowZip: false, allowFolder: true);

    private async Task PickAndInstallAsync(bool allowZip, bool allowFolder)
    {
        if (_busy) return;
        var shell = MainWindow.Shell;
        if (shell is null) return;

        if (allowZip)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(shell));
            picker.FileTypeFilter.Add(".zip");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            await InstallLocalAsync(file.Path);
        }
        else if (allowFolder)
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(shell));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await InstallLocalAsync(folder.Path);
        }
    }

    private async Task InstallLocalAsync(string path)
    {
        _busy = true;
        RefreshButton.IsEnabled = false;
        StatusText.Text = T("Plug_Installing");

        var (ok, message) = await PluginRepository.InstallFromPathAsync(path);
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();

        _busy = false;
        RefreshButton.IsEnabled = true;
        StatusText.Text = ok
            ? string.Format(T("Plug_InstallOk"), message)
            : string.Format(T("Plug_InstallFail"), message);
        BuildCards();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Plug_LocalInstall"),
            Content = ok
                ? string.Format(T("Plug_InstallOk"), message)
                : string.Format(T("Plug_InstallFail"), message),
            CloseButtonText = T("Plug_DeleteNo"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        try { await dialog.ShowAsync(); } catch (Exception) { }
        // Only after the local-install confirmation closes: two ContentDialogs
        // cannot be shown at once on the same XamlRoot.
        if (ok) MainWindow.Shell?.NotifyPluginChanged();
    }

    // ============ cards ============

    /// <summary>Keep the preview box at a true 16:9 ratio so the 1280x720
    /// poster fills it exactly — no cropping, no accent-coloured letterbox
    /// bars. Height follows the rendered width; the width-change guard stops
    /// the height write from re-triggering this handler in a loop.</summary>
    private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not FrameworkElement box) return;
        if (e.NewSize.Width <= 0) return;
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 0.5) return;

        var target = Math.Round(e.NewSize.Width * 9.0 / 16.0);
        if (Math.Abs(box.Height - target) > 0.5)
            box.Height = target;
    }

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
        StatusText.Text = OnlineStatusText();
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCategoryChips();
        await WarmThenRebuildAsync(index);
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
                          + "    " + T("Plug_Type") + ": " + T(e.KindKey)
                          + "    " + T("Plug_Category") + ": " + T(e.CategoryLocKey);
        DetailIcon.Source = card.Icon;
        // Each bridge plugin ships a real client package for its own desktop
        // host — surface a direct download on the matching detail page only.
        var isBridgeLinkCi = string.Equals(e.Id, "com.windf.bridge-link", StringComparison.OrdinalIgnoreCase);
        var isBridgeLinkCw = string.Equals(e.Id, "com.windf.bridge-link-cw", StringComparison.OrdinalIgnoreCase);
        DownloadClassIslandLink.Visibility = isBridgeLinkCi ? Visibility.Visible : Visibility.Collapsed;
        DownloadClassWidgetLink.Visibility = isBridgeLinkCw ? Visibility.Visible : Visibility.Collapsed;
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
        RefreshDetailStar();
        RefreshInstallButton();
        AnimateDetailOpen();
    }

    private void RefreshInstallButton()
    {
        if (_detail is null) return;
        var entry = _detail.Entry;
        var installed = PluginStore.IsInstalled(entry.Id);
        if (installed)
        {
            var local = PluginStore.Scan().FirstOrDefault(
                p => string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            InstallButton.Content = local is not null && entry.NewerThan(local.Version)
                ? T("Plug_Upgrade") + " → v" + entry.Version
                : T("Plug_Reinstall");
        }
        else
        {
            InstallButton.Content = T("Plug_Install");
        }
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

    private static readonly HttpClient ClientPluginHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Downloads a client plugin package (ClassIsland .cipx or Class Widgets 2
    /// .cwplugin) from this repository into the user's Downloads folder, then
    /// offers to open that folder. The client plugins are what actually surface
    /// SevenEndpoint status inside the respective desktop hosts.
    /// </summary>
    private async Task DownloadClientPluginAsync(string url, string fileName, string hostName, string installHint)
    {
        string message;
        bool ok = false;
        string? target = null;
        try
        {
            var bytes = await ClientPluginHttp.GetByteArrayAsync(url);
            var downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = Path.Combine(downloads, "Downloads");
            Directory.CreateDirectory(dir);
            target = Path.Combine(dir, fileName);
            File.WriteAllBytes(target, bytes);
            ok = true;
            message = $"已下载到：{target}\n\n{installHint}";
        }
        catch (Exception ex)
        {
            message = "下载失败：" + ex.Message;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = hostName + "端插件",
            Content = message,
            CloseButtonText = "关闭",
            PrimaryButtonText = ok ? "打开所在文件夹" : null,
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && ok && target is not null)
            {
                try
                {
                    await Windows.System.Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(target)!);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    private async void OnDownloadClassIsland(object sender, RoutedEventArgs e) =>
        await DownloadClientPluginAsync(
            "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/com.windf.bridge-link/classisland/sevenendpoint-classisland.cipx",
            "sevenendpoint-classisland.cipx",
            "ClassIsland",
            "在 ClassIsland「设置 → 插件 → 从文件安装」中选择此 .cipx 即可。");

    private async void OnDownloadClassWidget(object sender, RoutedEventArgs e) =>
        await DownloadClientPluginAsync(
            "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/com.windf.bridge-link-cw/classwidgets2/sevenendpoint-classwidgets2.cwplugin",
            "sevenendpoint-classwidgets2.cwplugin",
            "ClassWidget",
            "在 Class Widgets 2「插件 → 本地安装」中选择此 .cwplugin 即可（需 Class Widgets 2 API ≥ 0.6.0）。");

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _busy) return;
        _busy = true;
        InstallButton.IsEnabled = false;
        InstallButton.Content = T("Plug_Upgrading");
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
        if (ok) MainWindow.Shell?.NotifyPluginChanged();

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
