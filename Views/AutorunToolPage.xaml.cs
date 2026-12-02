using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Everything that starts with Windows, in one list, with a switch each.
/// <para>
/// The three mechanisms behind the list behave differently, so the page never
/// claims more than it does: switching a row off removes the trigger, not the
/// entry. That is what Task Manager does too, and it keeps the action reversible
/// — which matters more here than tidiness.
/// </para>
/// </summary>
public sealed partial class AutorunToolPage : Page
{
    private List<AutorunItem> _items = new();
    private bool _loading;

    public AutorunToolPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;
        Loaded += async (_, _) => await ReloadAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        MainWindow.Shell?.OpenTag("dev");

    private void OnRefreshClick(object sender, RoutedEventArgs e)
        => App.Guard("autorun.refresh", ReloadAsync);

    private async Task ReloadAsync()
    {
        if (_loading) return;
        _loading = true;

        StatusText.Text = Localization.T("Auto_Scanning");
        StatusText.Visibility = Visibility.Visible;

        try
        {
            // Task Scheduler enumeration is a COM walk over every folder: keep it
            // off the UI thread or the page freezes for a second on open.
            _items = await Task.Run(AutorunItems.Read);
            List.ItemsSource = _items;

            StatusText.Text = _items.Count == 0 ? Localization.T("Auto_Empty") : "";
            StatusText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            App.DevLog("autorun: reload failed — " + ex.Message);
            StatusText.Text = ex.Message;
            StatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnRowToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: AutorunItem item }) return;
        App.Guard("autorun.toggle", () => RowToggledCore(sender, item));
    }

    private async Task RowToggledCore(object sender, AutorunItem item)
    {
        if (sender is not ToggleSwitch toggle) return;

        // The binding is one-way on purpose: the model is only updated once the
        // machine has actually accepted the change, so a refused write leaves the
        // switch where it was instead of lying.
        if (toggle.IsOn == item.Enabled) return;

        var wanted = toggle.IsOn;
        var error = AutorunItems.SetEnabled(item, wanted);

        // A machine-wide entry needs administrator rights to flip; the elevated
        // worker does exactly that and nothing else.
        if (error is not null && item.Source == AutorunSource.Task)
        {
            error = await Task.Run(() => Elevation.Run("task", new { Path = item.TaskPath, On = wanted }));
            if (error is null) item.Enabled = wanted;
        }

        if (error is not null)
        {
            App.DevLog($"autorun: '{item.Name}' refused — {error}");
            toggle.IsOn = item.Enabled;
            StatusText.Text = string.Format(Localization.T("Auto_Failed"), error);
            StatusText.Visibility = Visibility.Visible;
            return;
        }

        item.Enabled = wanted;
        if (StatusText.Visibility == Visibility.Visible && _items.Count > 0)
        {
            StatusText.Visibility = Visibility.Collapsed;
        }
    }
}
