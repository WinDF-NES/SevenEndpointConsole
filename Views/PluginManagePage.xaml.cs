using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Installed-plugin manager. Lives both under the tools rail and behind the
/// "recovery environment" card on the About page, so a plugin that breaks the
/// shell can always be switched off. The crash diagnostics app offers the same
/// three actions from outside the process.
/// </summary>
public sealed partial class PluginManagePage : Page
{
    private readonly ConsoleViewModel _vm;
    /// <summary>Batch-delete mode. While on, every row carries a checkbox and
    /// the header shows a "delete selected (N)" action; selections survive
    /// rebuilds so toggling a switch mid-selection doesn't clear the set.</summary>
    private bool _selectMode;
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    public PluginManagePage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
        Loaded += (_, _) =>
        {
            Build();
            LoadedRefreshAsync();
        };
    }

    private static string T(string key) => Localization.T(key);

    private static Brush TextBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0xE4, 0x00, 0x00, 0x00));

    private static Brush MutedBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x00, 0x00, 0x00));

    private static Brush AccentBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xD9, 0x84))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1C, 0xAF, 0x52));

    private static Brush KindBrush(PluginKind kind) => kind switch
    {
        PluginKind.Modification => new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0x46, 0xC8)),
        PluginKind.Resource => new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x78, 0x18)),
        _ => new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1D, 0x8A, 0x4E)),
    };

    private void Build()
    {
        Rows.Children.Clear();
        var list = PluginStore.Scan();
        foreach (var p in list) Rows.Children.Add(Row(p));
        EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RulesText.Text = string.Format(T("Plug_RulesLoaded"), PluginRuntime.ResourceRuleCount());

        // Prune selections that no longer resolve to an installed plugin.
        _selected.IntersectWith(list.Select(p => p.Id));
        UpdateBatchUi();

        var index = PluginRepository.LastIndex;
        if (index is not null)
        {
            var updates = list.Count(p => index.Plugins.Any(
                e => string.Equals(e.Id, p.Id, StringComparison.OrdinalIgnoreCase) && e.NewerThan(p.Version)));
            UpdatesText.Text = updates > 0 ? string.Format(T("Plug_UpdatesCount"), updates) : "";
            UpdatesText.Visibility = updates > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Fetches the store index once per page visit so the update
    /// buttons appear even on the very first load after an offline launch.</summary>
    private async void LoadedRefreshAsync()
    {
        var (_, online) = await PluginRepository.GetIndexAsync();
        if (online) Build();
    }

    private UIElement Row(PluginManifest p)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 12),
        };

        var grid = new Grid();
        // slot 0: batch-mode checkbox (collapsed outside select mode), 1: icon,
        // 2: info, 3: enabled text, 4: optional actions, 5: toggle, 6: delete.
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        BitmapImage? icon = null;
        if (p.IconPath.Length > 0)
        {
            try { icon = new BitmapImage(new Uri(p.IconPath, UriKind.Absolute)); }
            catch (Exception) { }
        }

        // Rounded icon tile with a store-glyph fallback, so a missing icon
        // file still reads as a plugin row instead of an empty hole.
        var image = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(10),
            Background = ShellTheme.IsDark()
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };
        image.Child = icon is not null
            ? new Image { Source = icon, Width = 40, Height = 40 }
            : (UIElement)new FontIcon { Glyph = "\uEA86", FontSize = 20, Foreground = AccentBrush() };
        Grid.SetColumn(image, 1);

        // Batch-delete checkbox: hidden unless the user is in select mode.
        var id = p.Id;
        var check = new CheckBox
        {
            IsChecked = _selected.Contains(id),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            Visibility = _selectMode ? Visibility.Visible : Visibility.Collapsed,
        };
        check.Checked += (_, _) => { _selected.Add(id); UpdateBatchUi(); };
        check.Unchecked += (_, _) => { _selected.Remove(id); UpdateBatchUi(); };
        grid.Children.Add(check);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        info.Children.Add(new TextBlock
        {
            Text = p.Name,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TextBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var badge = new Border
        {
            Background = KindBrush(p.Kind),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
        };
        badge.Child = new TextBlock
        {
            Text = T(p.KindKey),
            FontSize = 11,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
        };
        meta.Children.Add(badge);
        meta.Children.Add(new TextBlock
        {
            Text = p.DisplayVersion + "   ·   " + p.Author,
            FontSize = 12,
            Foreground = MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        info.Children.Add(meta);
        info.Children.Add(new TextBlock
        {
            Text = p.Description,
            FontSize = 12,
            Foreground = MutedBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
        });
        Grid.SetColumn(info, 2);

        var status = new TextBlock
        {
            Text = p.Enabled ? T("Plug_StatusOn") : T("Plug_StatusOff"),
            FontSize = 12,
            Foreground = p.Enabled ? AccentBrush() : MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 16, 0),
        };
        Grid.SetColumn(status, 3);

        // Slot 3 stacks the optional actions: "open" for enabled feature
        // plugins, "update" when the store carries a newer release.
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };

        // Enabled feature plugins can be opened straight from the manager.
        if (p.Kind == PluginKind.Feature && p.Enabled)
        {
            var open = new Button
            {
                Content = T("Plug_Open"),
                MinWidth = 64,
                VerticalAlignment = VerticalAlignment.Center,
            };
            open.Click += (_, _) => MainWindow.Shell?.OpenTag("plugin:" + p.Id);
            actions.Children.Add(open);
        }

        var storeEntry = PluginRepository.LastIndex?.Plugins.FirstOrDefault(
            e => string.Equals(e.Id, p.Id, StringComparison.OrdinalIgnoreCase));
        if (storeEntry is not null && storeEntry.NewerThan(p.Version))
        {
            var upgrade = new Button
            {
                Content = T("Plug_Upgrade") + " → v" + storeEntry.Version,
                MinWidth = 64,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            };
            upgrade.Click += async (_, _) => await UpgradeAsync(storeEntry);
            actions.Children.Add(upgrade);
        }
        if (actions.Children.Count > 0) grid.Children.Add(actions);
        Grid.SetColumn(actions, 4);

        // The switch itself is the state: no separate enable/disable label
        // pair to re-read on every row.
        var toggle = new ToggleSwitch
        {
            IsOn = p.Enabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        toggle.Toggled += (_, _) => Toggle(id, toggle.IsOn);
        Grid.SetColumn(toggle, 5);

        var delete = new Button
        {
            Content = T("Plug_Delete"),
            MinWidth = 76,
            VerticalAlignment = VerticalAlignment.Center,
        };
        delete.Click += async (_, _) => await ConfirmDelete(id, p.Name);
        Grid.SetColumn(delete, 6);

        grid.Children.Add(image);
        grid.Children.Add(info);
        grid.Children.Add(status);
        grid.Children.Add(toggle);
        grid.Children.Add(delete);
        card.Child = grid;
        return card;
    }

    private void Toggle(string id, bool enabled)
    {
        if (!PluginStore.SetEnabled(id, enabled)) return;
        ApplyChange(enabled
            ? string.Format(T("Plug_Enabled"), PluginRuntime.Find(id)?.Name ?? id)
            : string.Format(T("Plug_Disabled"), PluginRuntime.Find(id)?.Name ?? id));
    }

    private async System.Threading.Tasks.Task UpgradeAsync(StoreEntry entry)
    {
        StatusText.Text = T("Plug_Upgrading");
        var (ok, message) = await PluginRepository.InstallAsync(entry);
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();
        if (ok) MainWindow.Shell?.NotifyPluginChanged();
        StatusText.Text = ok
            ? string.Format(T("Plug_InstallOk"), message)
            : string.Format(T("Plug_InstallFail"), message);
        Build();
    }

    private async System.Threading.Tasks.Task ConfirmDelete(string id, string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Plug_Delete"),
            Content = string.Format(T("Plug_DeleteConfirm"), name),
            PrimaryButtonText = T("Plug_DeleteYes"),
            CloseButtonText = T("Plug_DeleteNo"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (!PluginStore.Delete(id)) return;
        ApplyChange(string.Format(T("Plug_Deleted"), name));
    }

    /// <summary>Batch-delete checkbox: hidden unless the user is in select mode.</summary>
    private void OnBatchDelete(object sender, RoutedEventArgs e)
    {
        _selectMode = !_selectMode;
        if (!_selectMode) _selected.Clear();
        Build();
    }

    /// <summary>Refreshes the header's batch buttons from the current state.</summary>
    private void UpdateBatchUi()
    {
        var show = _selectMode;
        DeleteSelButton.Visibility = show && _selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteSelButton.Content = string.Format(T("Plug_DeleteSel"), _selected.Count);
    }

    private async void OnDeleteSelected(object sender, RoutedEventArgs e)
    {
        if (_selected.Count == 0) return;
        var count = _selected.Count;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Plug_BatchDelete"),
            Content = string.Format(T("Plug_BatchConfirm"), count),
            PrimaryButtonText = T("Plug_DeleteYes"),
            CloseButtonText = T("Plug_DeleteNo"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        foreach (var id in _selected.ToList()) PluginStore.Delete(id);
        _selected.Clear();
        _selectMode = false;
        ApplyChange(string.Format(T("Plug_BatchDeleted"), count));
    }

    /// <summary>Imports one or more .zip plugin packages (or nothing — the
    /// folder variant lives in the store's local-install menu). Each package
    /// goes through the same staging → manifest → atomic commit pipeline as a
    /// store install; the summary reports successes and failures separately.</summary>
    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var shell = MainWindow.Shell;
        if (shell is null) return;
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(shell));
        picker.FileTypeFilter.Add(".zip");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        StatusText.Text = T("Plug_Installing");
        int ok = 0, fail = 0;
        foreach (var file in files)
        {
            var (success, _) = await PluginRepository.InstallFromPathAsync(file.Path);
            if (success) ok++; else fail++;
        }
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();
        if (ok > 0) MainWindow.Shell?.NotifyPluginChanged();
        StatusText.Text = string.Format(T("Plug_ImportSummary"), ok, fail);
        Build();
    }

    /// <summary>Opens the on-disk plugin folder in Explorer for manual inspection.</summary>
    private async void OnOpenDir(object sender, RoutedEventArgs e)
    {
        PluginStore.EnsureRoot();
        try
        {
            await Windows.System.Launcher.LaunchFolderPathAsync(PluginStore.RootDir);
        }
        catch (Exception)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + PluginStore.RootDir + "\""); }
            catch (Exception) { }
        }
    }

    private void ApplyChange(string message)
    {
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();
        StatusText.Text = message;
        Build();
        MainWindow.Shell?.NotifyPluginChanged();
    }

    private void OnOpenStore(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("store");

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        PluginRuntime.Refresh();
        Build();
        StatusText.Text = "";
    }
}
