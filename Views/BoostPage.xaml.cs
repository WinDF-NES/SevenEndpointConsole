using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The boost page: what the machine is doing right now, and the four things
/// that actually change it.
/// <para>
/// The page never pretends. The memory numbers are the system's own, the
/// action that needs administrator rights says so and is run through the
/// elevated worker, and an operation that did not work says why instead of
/// claiming a success. The processes at the bottom are listed so the user can
/// end one themselves — the shell only ends what the user points at, and
/// never the ones that would take the session down with them.
/// </para>
/// </summary>
public sealed partial class BoostPage : Page
{
    private readonly List<ActionRow> _actions = new();
    private bool _busy;

    public BoostPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;

        // The rocket: the official Fluent System Icons stroke path, already
        // in the XAML; only scaled from its 24 grid to the header's 22 px.
        RocketHead.Data.Transform = new ScaleTransform
        {
            ScaleX = 22 / 24.0,
            ScaleY = 22 / 24.0,
        };

        BuildActions();

        Loaded += async (_, _) =>
        {
            await RefreshAsync();
        };
    }

    // ===================== action rows =====================

    /// <summary>
    /// One row per thing the page can do. The rows are built in code because
    /// each one carries its own result line: the page is a list of actions
    /// that answer back, not a settings screen.
    /// </summary>
    private void BuildActions()
    {
        _actions.Add(new ActionRow
        {
            Id = "trim",
            Title = Localization.T("Boost_TrimTitle"),
            Description = Localization.T("Boost_TrimDesc"),
        });

        _actions.Add(new ActionRow
        {
            Id = "dns",
            Title = Localization.T("Boost_DnsTitle"),
            Description = Localization.T("Boost_DnsDesc"),
        });

        _actions.Add(new ActionRow
        {
            Id = "power",
            Title = Localization.T("Boost_PowerTitle"),
            Description = Localization.T("Boost_PowerDesc"),
            NeedsAdmin = true,
        });

        _actions.Add(new ActionRow
        {
            Id = "disk",
            Title = Localization.T("Boost_DiskTitle"),
            Description = Localization.T("Boost_DiskDesc"),
            NeedsAdmin = true,
        });

        _actions.Add(new ActionRow
        {
            Id = "startup",
            Title = Localization.T("Boost_StartupTitle"),
            Description = Localization.T("Boost_StartupDesc"),
        });

        ActionList.ItemsSource = _actions;
    }

    // ===================== refresh =====================

    private async Task RefreshAsync()
    {
        var load = await Task.Run(PerformanceTools.ReadLoad);

        StatMem.Text = $"{load.MemoryPercent}%";
        StatCpu.Text = $"{load.CpuPercent}%";
        StatAvail.Text = load.AvailableLabel;

        MemBar.Value = load.MemoryPercent;
        CpuBar.Value = load.CpuPercent;
        MemText.Text = $"{load.UsedLabel} / {load.TotalLabel}";
        CpuText.Text = $"{load.CpuPercent}%";

        var procs = await Task.Run(() => PerformanceTools.TopProcesses());
        ProcList.ItemsSource = procs;
        ProcEmpty.Visibility = procs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var plan = await Task.Run(PerformanceTools.CurrentPowerPlan);
        PowerPlanText.Text = plan.Length > 0
            ? string.Format(Localization.T("Boost_PowerPlan"), plan)
            : "";
    }

    // ===================== actions =====================

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ActionRow row }) return;
        // Guard at the async boundary: an exception after the first await in an
        // async void handler reaches the global handler and exits the process.
        App.Guard("boost.action", () => ActionClickCore(sender, row));
    }

    private async Task ActionClickCore(object sender, ActionRow row)
    {
        if (_busy) return;

        _busy = true;
        row.SetResult(string.Empty, Palette.Brush("Muted"));

        try
        {
            switch (row.Id)
            {
                case "trim":
                {
                    var result = await Task.Run(() => PerformanceTools.TrimWorkingSets());
                    row.SetResult(result.Message, result.Ok ? Palette.Brush("Accent") : ErrorBrush());
                    break;
                }

                case "dns":
                {
                    var ok = await Task.Run(DnsCache.Flush);
                    row.SetResult(
                        ok ? Localization.T("Boost_DnsOk") : Localization.T("Boost_DnsFail"),
                        ok ? Palette.Brush("Accent") : ErrorBrush());
                    break;
                }

                case "power":
                {
                    // The plan switch needs administrator rights, so it goes
                    // through the elevated worker rather than pretending.
                    var error = await Task.Run(() => Elevation.Run("boost", new { Op = "power" }));
                    row.SetResult(
                        error is null ? Localization.T("Boost_PowerOk") : error,
                        error is null ? Palette.Brush("Accent") : ErrorBrush());
                    break;
                }

                case "disk":
                {
                    var error = await Task.Run(() => Elevation.Run("boost", new { Op = "trim", Drive = "C:" }));
                    row.SetResult(
                        error is null ? Localization.T("Boost_TrimOk") : error,
                        error is null ? Palette.Brush("Accent") : ErrorBrush());
                    break;
                }

                case "startup":
                {
                    var items = await Task.Run(AutorunItems.Read);
                    row.SetResult(
                        string.Format(Localization.T("Boost_StartupCount"), items.Count),
                        Palette.Brush("Muted"));
                    MainWindow.Shell?.OpenTag("tool-autorun");
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("boost: action failed — " + ex.Message);
            row.SetResult(ex.Message, ErrorBrush());
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    /// <summary>
    /// The one-click pass: the two actions that need nothing from the user
    /// and nothing from Windows either.
    /// </summary>
    private void OnBoostAllClick(object sender, RoutedEventArgs e)
        => App.Guard("boost.all", () => BoostAllCore());

    private async Task BoostAllCore()
    {
        if (_busy) return;
        _busy = true;
        BoostAllButton.IsEnabled = false;

        try
        {
            var trim = await Task.Run(() => PerformanceTools.TrimWorkingSets());
            var dns = await Task.Run(DnsCache.Flush);

            var parts = new List<string>(2);
            if (trim.Ok) parts.Add(trim.Message);
            if (dns) parts.Add(Localization.T("Boost_DnsOk"));

            var row = _actions.FirstOrDefault(a => a.Id == "trim");
            row?.SetResult(
                parts.Count > 0 ? string.Join(" · ", parts) : Localization.T("Boost_AllNoop"),
                parts.Count > 0 ? Palette.Brush("Accent") : Palette.Brush("Muted"));
        }
        catch (Exception ex)
        {
            App.DevLog("boost: one-click failed — " + ex.Message);
        }
        finally
        {
            _busy = false;
            BoostAllButton.IsEnabled = true;
            await RefreshAsync();
        }
    }

    private void OnKillClick(object sender, RoutedEventArgs e)
        => App.Guard("boost.kill", () => KillClickCore(sender));

    private async Task KillClickCore(object sender)
    {
        if (sender is not Button { DataContext: Services.ProcRow row }) return;

        var ok = await Task.Run(() => PerformanceTools.EndProcess(row.Pid));
        App.DevLog($"boost: end pid {row.Pid} ({row.Name}) -> {ok}");

        await RefreshAsync();
    }

    /// <summary>The one brush the page needs that the theme does not carry:
    /// the red for "that did not work".</summary>
    private static Brush ErrorBrush() =>
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE5, 0x48, 0x4D));
}

/// <summary>
/// One action on the boost page: what it is, what it needs, and what
/// happened when it ran.
/// </summary>
public sealed class ActionRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public bool NeedsAdmin { get; init; }

    public string NeedsAdminLabel =>
        NeedsAdmin ? Localization.T("Clean_NeedsAdmin") : "";

    public string ButtonText => Localization.T("Boost_Run");

    private string _resultText = "";
    public string ResultText
    {
        get => _resultText;
        private set
        {
            if (_resultText == value) return;
            _resultText = value;
            Raise(nameof(ResultText));
        }
    }

    private Brush _resultBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    public Brush ResultBrush
    {
        get => _resultBrush;
        private set
        {
            _resultBrush = value;
            Raise(nameof(ResultBrush));
        }
    }

    public void SetResult(string text, Brush brush)
    {
        ResultText = text;
        ResultBrush = brush;
    }

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
