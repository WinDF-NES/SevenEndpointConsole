using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Permission chain: switches for the five behaviour watchers, the list of
/// permanently-trusted programs (revocable), and the request log. Cached page:
/// Loaded fires on every visit and rebuilds the rows from the live store.
/// </summary>
public sealed partial class PermissionsPage : Page
{
    public sealed class TrustRow
    {
        public required string Hash { get; init; }
        public required string Name { get; init; }
        public required string Path { get; init; }
        public required string Decision { get; init; }
        public required Brush DecisionBrush { get; init; }
        public required string Behavior { get; init; }
        public required string Time { get; init; }

        /// <summary>Checked by the row'sCheckBox; read by "remove selected".</summary>
        public bool IsSelected { get; set; }
    }

    public sealed class LogRow
    {
        public required string Time { get; init; }
        public required string Program { get; init; }
        public required string Behavior { get; init; }
        public required string Detail { get; init; }
        public required string Advice { get; init; }
        public required string Decision { get; init; }
    }

    public PermissionsPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;
        Loaded += (_, _) => RefreshAll();
        TrustStore.Changed += OnStoreChanged;
        Unloaded += (_, _) => TrustStore.Changed -= OnStoreChanged;
    }

    private void OnStoreChanged()
    {
        DispatcherQueue?.TryEnqueue(() => UiSafe.Run("PermissionsPage:55", RefreshAll));
    }

    private void RefreshAll()
    {
        RefreshTrusted();
        RefreshLog();
    }

    // The watcher switches moved to Settings ▸ protection rules (WatcherRow
    // went with them): they belong next to the other behaviour switches, not
    // three screens away from them. This page keeps the trust list and log.

    private void RefreshTrusted()
    {
        var rows = TrustStore.Trusted.Select(e => new TrustRow
        {
            Hash = e.Hash,
            Name = System.IO.Path.GetFileName(e.Path) is { Length: > 0 } n ? n : e.Path,
            Path = e.Path,
            Decision = e.Decision == "allow"
                ? Localization.T("Perm_DecisionAllow")
                : Localization.T("Perm_DecisionDeny"),
            DecisionBrush = Palette.DynamicBrush(e.Decision == "allow" ? "Ok" : "Bad"),
            Behavior = BehaviorLabel(e.Behavior),
            Time = e.Time.ToString("MM-dd HH:mm"),
        }).ToList();
        TrustList.ItemsSource = rows;
    }

    private void RefreshLog()
    {
        var rows = TrustStore.LogEntries.Select(l => new LogRow
        {
            Time = l.Time.ToString("MM-dd HH:mm:ss"),
            Program = l.Program,
            Behavior = BehaviorLabel(l.Behavior),
            Detail = l.Detail,
            Advice = l.Advice switch
            {
                "deny" => Localization.T("Perm_AdviceDeny"),
                "allow" => Localization.T("Perm_AdviceAllow"),
                "pending" => "…",
                _ => "-",
            },
            Decision = DescribeDecision(l.Decision),
        }).ToList();
        LogList.ItemsSource = rows;
    }

    /// <summary>"allow (timeout)" → "允许 · 超时自动处理"; raw values never
    /// leak into the page.</summary>
    private static string DescribeDecision(string d)
    {
        const string suffix = " (timeout)";
        var timedOut = d.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        var core = timedOut ? d[..^suffix.Length] : d;
        var text = core switch
        {
            "allow" => Localization.T("Perm_DecisionAllow"),
            "deny" => Localization.T("Perm_DecisionDeny"),
            "asked" => Localization.T("Perm_DecisionPending"),
            _ => core,
        };
        return timedOut ? text + " · " + Localization.T("Perm_Timeout") : text;
    }

    private static string BehaviorLabel(string behavior) => behavior switch
    {
        "cam" => Localization.T("Perm_BehaviorCam"),
        "mic" => Localization.T("Perm_BehaviorMic"),
        "autorun" => Localization.T("Perm_BehaviorAutorun"),
        "network" => Localization.T("Perm_BehaviorNetwork"),
        "assoc" => Localization.T("Perm_BehaviorAssoc"),
        "browser" => Localization.T("Perm_BehaviorBrowser"),
        "tasks" => Localization.T("Perm_BehaviorTasks"),
        _ => Localization.T("Perm_BehaviorSystem"),
    };

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TrustRow row) return;
        TrustStore.Remove(row.Hash);
        TrustHint.Text = Localization.T("Perm_Removed");
    }

    private void OnRemoveSelected(object sender, RoutedEventArgs e)
    {
        // TrustList.ItemsSource holds the live TrustRow instances; pick the
        // checked ones and remove them from the store by hash.
        var selected = (TrustList.ItemsSource as IEnumerable<TrustRow>)
            ?.Where(r => r.IsSelected).Select(r => r.Hash).ToList() ?? new List<string>();
        if (selected.Count == 0)
        {
            TrustHint.Text = Localization.T("Perm_NoSelection");
            return;
        }
        foreach (var hash in selected) TrustStore.Remove(hash);
        TrustHint.Text = string.Format(Localization.T("Perm_RemovedCount"), selected.Count);
    }

    private void OnClearTrusted(object sender, RoutedEventArgs e)
    {
        TrustStore.ClearAll();
        TrustHint.Text = Localization.T("Perm_Cleared");
    }

    private void OnClearLog(object sender, RoutedEventArgs e)
    {
        TrustStore.ClearLogs();
    }
}
