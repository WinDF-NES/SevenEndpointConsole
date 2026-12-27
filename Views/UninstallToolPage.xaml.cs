using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Installed programs with two ways out: the vendor's own uninstaller, or a
/// forced removal for the entries whose uninstaller is missing or broken.
/// <para>
/// The forced path is deliberately loud about what it does — it deletes a folder
/// and a registry key, and there is no undo — so it asks first, names the
/// program, and refuses to run when the recorded path is not a real program
/// folder.
/// </para>
/// </summary>
public sealed partial class UninstallToolPage : Page
{
    private List<InstalledApp> _all = new();
    private bool _loading;

    public UninstallToolPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;
        Loaded += async (_, _) => await ReloadAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        MainWindow.Shell?.OpenTag("dev");

    private async Task ReloadAsync()
    {
        if (_loading) return;
        _loading = true;

        try
        {
            _all = await Task.Run(InstalledApps.Read);
            ApplyFilter(SearchBox.Text);
        }
        catch (Exception ex)
        {
            App.DevLog("uninstall: reload failed — " + ex.Message);
            StatusText.Text = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchDebounce;

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Debounce: one filter pass per typing pause, not per keystroke —
        // every pass swaps ItemsSource and re-realizes the visible rows.
        // Loading the list programmatically still filters immediately.
        _searchDebounce ??= CreateDebounce(200, () => ApplyFilter(SearchBox.Text));
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    /// <summary>One-shot dispatcher timer used as a type-ahead debounce.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateDebounce(
        int ms, Action action)
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (s, e) => action();
        return t;
    }

    private void ApplyFilter(string? query)
    {
        var text = (query ?? "").Trim();

        var rows = text.Length == 0
            ? _all
            : _all.Where(a => a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                              || a.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();

        List.ItemsSource = rows;
        CountText.Text = string.Format(Localization.T("Un_Count"), rows.Count);

        StatusText.Text = rows.Count == 0 ? Localization.T("Un_Empty") : "";
        StatusText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstalledApp app }) return;

        var error = InstalledApps.LaunchUninstall(app);
        if (error is null) return;

        App.DevLog($"uninstall: '{app.Name}' could not start — {error}");
        StatusText.Text = string.Format(Localization.T("Un_Failed"), error);
        StatusText.Visibility = Visibility.Visible;
    }

    private void OnForceClick(object sender, RoutedEventArgs e)
        => App.Guard("uninstall.force", () => ForceClickCore(sender));

    private async Task ForceClickCore(object sender)
    {
        if (sender is not FrameworkElement { DataContext: InstalledApp app }) return;

        if (!await ConfirmForceAsync(app)) return;

        StatusText.Text = Localization.T("Un_Scanning");
        StatusText.Visibility = Visibility.Visible;

        var error = await Task.Run(() => InstalledApps.ForceRemove(app));

        if (error is not null)
        {
            App.DevLog($"uninstall: force '{app.Name}' failed — {error}");
            StatusText.Text = string.Format(Localization.T("Un_Failed"), error);
            StatusText.Visibility = Visibility.Visible;
            return;
        }

        App.DevLog($"uninstall: force-removed '{app.Name}'");
        await ReloadAsync();
        StatusText.Text = string.Format(Localization.T("Un_Done"), app.Name);
        StatusText.Visibility = Visibility.Visible;
    }

    private async Task<bool> ConfirmForceAsync(InstalledApp app)
    {
        var body = string.Format(Localization.T("Un_ForceConfirm"), app.Name);

        // Say where it will be deleted from: "force remove" with no path is a
        // button nobody can reason about before pressing it.
        if (app.InstallLocation.Length > 0)
        {
            body += "\n\n" + app.InstallLocation;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Localization.T("Un_Force"),
            Content = new TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                IsTextSelectionEnabled = true,
            },
            PrimaryButtonText = Localization.T("Un_Force"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);

        ShellTheme.ApplyTo(dialog);

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
    }
}
