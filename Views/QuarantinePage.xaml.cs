using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class QuarantinePage : Page
{
    public QuarantinePage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;

        QuarantineStore.Changed += OnStoreChanged;
        Unloaded += (_, _) => QuarantineStore.Changed -= OnStoreChanged;
        Loaded += (_, _) => UpdateRows();
    }

    private void OnStoreChanged()
    {
        DispatcherQueue?.TryEnqueue(() => UiSafe.Run("QuarantinePage:24", UpdateRows));
    }

    private void UpdateRows()
    {
        var rows = QuarantineStore.Entries.Select(e => new QuarantineRow(e)).ToList();
        foreach (var row in rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(QuarantineRow.IsSelected))
                {
                    SyncSelectAll(rows);
                }
            };
        }
        QuarList.ItemsSource = rows;
        QuarEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = string.Format(Localization.T("Quar_Count"), rows.Count);
        SyncSelectAll(rows);
    }

    private void SyncSelectAll(System.Collections.Generic.List<QuarantineRow> rows)
    {
        var selected = rows.Count(r => r.IsSelected);
        RestoreButton.IsEnabled = selected > 0;
        DeleteButton.IsEnabled = selected > 0;
        _suppressSelectAll = true;
        SelectAllBox.IsChecked = rows.Count > 0 && selected == rows.Count;
        _suppressSelectAll = false;
    }

    private bool _suppressSelectAll;

    private void OnSelectAllChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectAll || QuarList.ItemsSource is not System.Collections.Generic.List<QuarantineRow> rows)
        {
            return;
        }
        var on = SelectAllBox.IsChecked == true;
        foreach (var row in rows)
        {
            row.IsSelected = on;
        }
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
        => App.Guard("quar.restore", RestoreCore);

    private async Task RestoreCore()
    {
        if (QuarList.ItemsSource is not System.Collections.Generic.List<QuarantineRow> rows) return;

        // Restore one at a time; a failed move leaves the entry in place so
        // nothing is silently lost.
        foreach (var row in rows.Where(r => r.IsSelected).ToList())
        {
            if (!QuarantineStore.Restore(row.Entry))
            {
                var dlg = new ContentDialog
                {
                    Title = row.Name,
                    Content = Localization.T("Cloud_CloudFail"),
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot,
                };
                ShellTheme.ApplyTo(dlg);
                await dlg.ShowAsync();
                return;
            }
        }
        UpdateRows();
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (QuarList.ItemsSource is not System.Collections.Generic.List<QuarantineRow> rows) return;

        foreach (var row in rows.Where(r => r.IsSelected).ToList())
        {
            QuarantineStore.Delete(row.Entry);
        }
        UpdateRows();
    }
}
