using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Hidden page unlocked by six taps on the About-page logo. Carries the
/// developer switches (managed crash test, debug logging, single-process limit,
/// crash diagnostics auto-launch) plus one-shot diagnostics tools.
/// </summary>
public sealed partial class DevPage : Page
{
    private static string CfgDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint");

    public DevPage()
    {
        InitializeComponent();

        // reflect the persisted switches; guard against double events while
        // the initial assignment lands
        DemoSwitch.IsOn = AppSettings.DemoData;
        DebugSwitch.IsOn = AppSettings.DebugMode;
        SingleSwitch.IsOn = AppSettings.SingleInstance;
        DiagSwitch.IsOn = AppSettings.Diagnostics;
        ShowOptionsSwitch.IsOn = AppSettings.ShowDevOptions;
        RainbowDevSwitch.IsOn = AppSettings.RainbowDev;
        // From here on the toggles are the user's: the Hydrate guard stops the
        // debug switch from dragging the display switch on while the page is
        // only reflecting what is already stored.
        _wired = true;

        // console wiring: the engine address is a troubleshooting knob, so it
        // lives here instead of in the settings page
        var vm = MainWindow.Shell?.Vm;
        if (vm is not null)
        {
            ApiBox.Text = vm.ApiBaseUrl;
        }

        BuildPollPicker();
        BuildTools();
    }

    // ===================== tool cards =====================

    /// <summary>
    /// The developer tools. They were a sidebar page of their own; they are
    /// here now, one card each, so the everyday shell keeps its list short
    /// and the page still answers to the unlock that guards this one.
    /// </summary>
    private void BuildTools()
    {
        ToolList.ItemsSource = new List<ToolEntry>
        {
            new()
            {
                Tag = "autorun",
                Glyph = "\uE945",   // lightning: something that starts itself
                Title = Localization.T("Tool_AutorunTitle"),
                Description = Localization.T("Tool_AutorunDesc"),
            },
            new()
            {
                Tag = "uninstall",
                Glyph = "\uE74D",   // bin
                Title = Localization.T("Tool_UninstallTitle"),
                Description = Localization.T("Tool_UninstallDesc"),
            },
        };
    }

    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolEntry entry })
        {
            return;
        }

        App.DevLog("developer tool: open " + entry.Tag);
        MainWindow.Shell?.OpenTag("tool-" + entry.Tag);
    }

    /// <summary>
    /// The refresh-rate picker. Built in code because the menu is opened by a
    /// popup that needs its own item list; the three labels come from the
    /// string table so they follow the selected language.
    /// </summary>
    private void BuildPollPicker()
    {
        var labels = new[]
        {
            Localization.T("Dev_PollFast"),
            Localization.T("Dev_PollNormal"),
            Localization.T("Dev_PollEco"),
        };

        var picker = new Controls.PickerMenu { AccessibleName = Localization.T("Dev_Poll") };
        picker.SetItems(labels, (int)AppSettings.Poll, OnPollPicked);
        PollPanel.Children.Clear();
        PollPanel.Children.Add(picker);
    }

    private void OnPollPicked(int index)
    {
        if (index < 0 || index >= 3)
        {
            return;
        }

        AppSettings.SetPoll((PollRate)index);
        MainWindow.Shell?.ApplyPollInterval();
    }

    private void OnApiUrlChanged(object sender, TextChangedEventArgs e)
    {
        var vm = MainWindow.Shell?.Vm;
        if (vm is not null)
        {
            vm.ApiBaseUrl = ApiBox.Text;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.ReturnToAbout();

    /// <summary>Throws on the UI thread. If diagnostics mode is on, the app
    /// exits and the crash diagnostics window appears; the flow the window
    /// automates is exactly what this button exercises.</summary>
    private async void OnTestCrash(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = Localization.T("Dev_Crash"),
            Content = Localization.T("Dev_CrashConfirm"),
            PrimaryButtonText = Localization.T("Dev_CrashGo"),
            SecondaryButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Secondary,
            XamlRoot = XamlRoot,
        };
        ShellTheme.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        App.DevLog("developer crash test triggered");
        throw new InvalidOperationException(
            "Developer crash test: unhandled exception thrown on the UI thread.");
    }

    /// <summary>
    /// Fills the console with the fixed sample in <see cref="DemoData"/> while
    /// the switch is on. Only takes effect when the engine is not answering:
    /// a real engine always wins, so this cannot disguise a live machine.
    /// </summary>
    private void OnDemoToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.SetDemoData(DemoSwitch.IsOn);
        App.DevLog($"demo data = {DemoSwitch.IsOn}");
        // Refresh now instead of waiting for the next poll, so the dashboard
        // changes under the switch that was just flipped.
        _ = MainWindow.Shell?.Vm?.RefreshAsync();
    }

    private void OnDebugToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.SetDebugMode(DebugSwitch.IsOn);
        if (DebugSwitch.IsOn)
        {
            App.DevLog($"debug mode enabled v{typeof(DevPage).Assembly.GetName().Version}");

            // Reaching this switch is how a new install gets in here at all, so
            // turning debug logging on brings the developer rows with it.
            // Turning it off leaves them alone: hiding them is the display
            // switch's job, not the log's.
            if (_wired && !AppSettings.ShowDevOptions)
            {
                AppSettings.SetShowDevOptions(true);
                _suppressShowOptions = true;
                try
                {
                    ShowOptionsSwitch.IsOn = true;
                }
                finally
                {
                    _suppressShowOptions = false;
                }
            }
        }
    }

    /// <summary>True once the stored values have been reflected into the
    /// toggles. Programmatic IsOn assignments raise Toggled as well, and the
    /// page must not treat its own hydration as a user decision.</summary>
    private bool _wired;

    private bool _suppressShowOptions;

    private void OnShowOptionsToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressShowOptions) return;
        AppSettings.SetShowDevOptions(ShowOptionsSwitch.IsOn);
        App.DevLog($"developer options visible = {ShowOptionsSwitch.IsOn}");
    }

    /// <summary>
    /// The rainbow has its own switch: whether the two rows exist in Settings
    /// and whether the accent actually walks the wheel. Turning it on starts the
    /// effect immediately when the effect switch is already on, so the person
    /// flipping it sees something happen instead of a silent flag.
    /// </summary>
    private void OnRainbowDevToggled(object sender, RoutedEventArgs e)
    {
        var on = RainbowDevSwitch.IsOn;
        AppSettings.SetRainbowDev(on);
        if (!_wired) return;

        App.DevLog($"rainbow dev = {on} (effect={AppSettings.AccentRainbow})");
        if (!on)
        {
            AccentPalette.StopRainbow();
        }
        else if (AppSettings.AccentRainbow)
        {
            AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
        }
    }


    private void OnSingleToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.SetSingleInstance(SingleSwitch.IsOn);
        App.DevLog($"single-instance limit = {SingleSwitch.IsOn} (applies on next launch)");
    }

    private void OnDiagToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.SetDiagnostics(DiagSwitch.IsOn);
        App.DevLog($"crash diagnostics auto-launch = {DiagSwitch.IsOn}");
    }


    // ---------------- diagnostics tools ----------------

    private void SetStatus(string key) => ToolStatus.Text = Localization.T(key);

    private void OnOpenConfig(object sender, RoutedEventArgs e)
    {
        App.DevLog("open config folder");
        try
        {
            Process.Start(new ProcessStartInfo { FileName = CfgDir, UseShellExecute = true });
        }
        catch
        {
            SetStatus("Dev_ActionFail");
        }
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        App.DevLog("open crash log");
        var path = Path.Combine(CfgDir, "crash-log.txt");
        if (!File.Exists(path))
        {
            SetStatus("Dev_LogNone");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch
        {
            SetStatus("Dev_ActionFail");
        }
    }

    private void OnClearLogs(object sender, RoutedEventArgs e)
    {
        App.DevLog("clear logs");
        foreach (var name in new[] { "crash-log.txt", "debug-log.txt" })
        {
            try
            {
                var p = Path.Combine(CfgDir, name);
                if (File.Exists(p)) File.Delete(p);
            }
            catch
            {
                // a locked log must not stop the shell
            }
        }
        SetStatus("Dev_Cleared");
    }

    private void OnResetOobe(object sender, RoutedEventArgs e)
    {
        AppSettings.ResetOobe();
        App.DevLog("first-run flow reset");
        SetStatus("Dev_OobeHint");
    }

    /// <summary>Plays the download-guard toast once, so its look and progress
    /// animation can be checked without waiting for a real download. Nothing is
    /// scanned: the toast is a window, the shell only drives it.</summary>
    private void OnTestScanToastSafe(object sender, RoutedEventArgs e) => PlayToastDemo(false);

    private void OnTestScanToastUnsafe(object sender, RoutedEventArgs e) => PlayToastDemo(true);

    private void PlayToastDemo(bool threat)
    {
        var started = MainWindow.Shell?.PlayScanToastDemo(threat) ?? false;
        App.DevLog("developer toast preview " + (threat ? "threat" : "safe") +
                   (started ? " started" : " skipped"));
        if (started)
        {
            SetStatus(threat ? "Dev_ToastUnsafeOn" : "Dev_ToastSafeOn");
        }
    }

    private void Simulate(EnginePhase? phase)
    {
        if (MainWindow.Shell?.Vm is ConsoleViewModel vm) vm.SimulatePhase(phase);
    }

    private void OnSimWaiting(object sender, RoutedEventArgs e) => Simulate(EnginePhase.Waiting);
    private void OnSimConnected(object sender, RoutedEventArgs e) => Simulate(EnginePhase.Connected);
    private void OnSimDisconnected(object sender, RoutedEventArgs e) => Simulate(EnginePhase.Disconnected);
    private void OnSimAbnormal(object sender, RoutedEventArgs e) => Simulate(EnginePhase.Abnormal);
    private void OnSimReset(object sender, RoutedEventArgs e) => Simulate(null);

    private void OnExportDiagnostics(object sender, RoutedEventArgs e)
    {
        App.DevLog("export diagnostics pack");
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var zip = Path.Combine(desktop, $"SevenEndpoint-diagnostics-{stamp}.zip");
            var tmp = Path.Combine(Path.GetTempPath(), "se_diag_" + stamp);

            Directory.CreateDirectory(tmp);
            foreach (var name in new[] { "settings.json", "crash-log.txt", "debug-log.txt" })
            {
                var src = Path.Combine(CfgDir, name);
                if (File.Exists(src)) File.Copy(src, Path.Combine(tmp, name));
            }
            ZipFile.CreateFromDirectory(tmp, zip);
            Directory.Delete(tmp, true);

            App.DevLog($"diagnostics pack -> {zip}");
            SetStatus("Dev_Exported");
        }
        catch
        {
            SetStatus("Dev_ExportFail");
        }
    }
}

/// <summary>One card on the developer tool grid.</summary>
public sealed class ToolEntry
{
    public string Tag { get; init; } = "";
    public string Glyph { get; init; } = "\uE8A5";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
}
