using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace SevenEndpoint.Crash;

public sealed partial class MainWindow : Window
{
    private string _mainExe = string.Empty;
    private string _logPath = string.Empty;

    /// <summary>Key + detail of the status bar currently on screen, so
    /// switching the language re-translates both instead of dropping the
    /// exception text or the repaired-item list.</summary>
    private string _statusKey = string.Empty;
    private string? _statusDetail;

    /// <summary>True while the plugin management sheet is on screen.</summary>
    private bool _pluginMode;

    public MainWindow()
    {
        InitializeComponent();

        // Default personalisation: standard Mica, system theme — never the
        // user's saved settings, which may be the crash cause.
        SystemBackdrop = new MicaBackdrop();
        Title = "SevenEndpoint Crash Diagnostics";

        // The default system caption is painted in the system's own colour,
        // which reads as a light strip on top of a dark Mica window. Extend the
        // content into the title bar instead: our own top row becomes the drag
        // region, so the whole frame is one continuous backdrop.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);

        Root.Loaded += (s, e) =>
        {
            StyleCaption();
            KeepLanguageComboClearOfCaptionButtons();
        };
        Root.ActualThemeChanged += (s, e) => StyleCaption();

        // argv: [0] this exe, [1] main app exe, [2] crash log path
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1]))
        {
            _mainExe = args[1];
        }

        if (args.Length > 2)
        {
            _logPath = args[2];
        }

        if (string.IsNullOrEmpty(_mainExe))
        {
            _mainExe = Path.Combine(AppFolder, "SevenEndpointConsole.exe");
        }

        if (string.IsNullOrEmpty(_logPath))
        {
            _logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SevenEndpoint", "crash-log.txt");
        }

        LangCombo.ItemsSource = CrashLoc.Languages.Select(l => l.Name).ToList();
        LangCombo.SelectedIndex = InitialLanguageIndex();
        ApplyTexts();
        ApplyAccentButtonForeground();

        // Test hook: open the recovery plugin sheet straight away, so the
        // enable/disable/delete paths can be verified without a real crash.
        if (Environment.GetCommandLineArgs().Any(
                a => string.Equals(a, "--plugins", StringComparison.OrdinalIgnoreCase)))
        {
            _pluginMode = true;
            PluginPanel.Visibility = Visibility.Visible;
            PluginsButton.Content = T("Plug_Back");
            BuildPluginRows();
        }

        // AppWindow.Resize takes physical pixels while the XAML layout is in
        // DIPs: size by the real DPI, or at 150% scaling the 660x500 DIP
        // content ends up clipped inside a 440x333 DIP window.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }
        AppWindow.Resize(new SizeInt32((int)(660 * scale), (int)(500 * scale)));
        CenterOnScreen();

        ApplyTaskbarIcon();
    }

    /// <summary>Forces the recovery glyph as the running window's icon so the
    /// taskbar and window icon match the exe file icon: extract the embedded
    /// .ico to a temp file and hand it to AppWindow. The crash symbol inside
    /// the window is separate and stays a red exclamation.</summary>
    private void ApplyTaskbarIcon()
    {
        try
        {
            const string resourceName = "SevenEndpoint.Crash.Assets.CrashRecovery.ico";
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return; // keep the product icon — cosmetic fallback
            }

            var path = Path.Combine(Path.GetTempPath(), "SevenEndpointCrashRecovery.ico");
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                stream.CopyTo(file);
            }
            AppWindow.SetIcon(path);
        }
        catch
        {
            // icon swap is cosmetic — never let it break the recovery window
        }
    }

    /// <summary>Puts the window in the middle of the monitor's work area
    /// (taskbar excluded). Runs after Resize, which sizes in physical pixels
    /// — the work-area rect is physical too, so the maths stays consistent.</summary>
    private void CenterOnScreen()
    {
        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            var x = area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - AppWindow.Size.Width) / 2);
            var y = area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - AppWindow.Size.Height) / 2);
            AppWindow.Move(new PointInt32(x, y));
        }
        catch
        {
            // no display area — leave the OS default placement
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    /// <summary>Caption buttons are drawn by the system in the top-right
    /// corner; keep the language combo clear of them at any DPI.</summary>
    private void KeepLanguageComboClearOfCaptionButtons()
    {
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        var inset = 150.0; // physical pixels, fallback before the inset is known
        try
        {
            var reported = AppWindow.TitleBar.RightInset;
            if (reported > 0)
            {
                inset = reported;
            }
        }
        catch
        {
            // older runtime — keep the fallback
        }

        LangCombo.Margin = new Thickness(0, 0, inset / scale + 12, 0);
    }

    /// <summary>Makes the system caption draw on top of the Mica backdrop
    /// instead of a solid strip, and picks glyph colours for the active theme.</summary>
    private void StyleCaption()
    {
        var dark = Root.ActualTheme != ElementTheme.Light;
        var glyph = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var glyphInactive = dark
            ? Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x99, 0x00, 0x00, 0x00);
        var hover = dark
            ? Windows.UI.Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x1A, 0x00, 0x00, 0x00);

        try
        {
            var bar = AppWindow.TitleBar;
            bar.BackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.InactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ForegroundColor = glyph;
            bar.InactiveForegroundColor = glyphInactive;
            bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonForegroundColor = glyph;
            bar.ButtonInactiveForegroundColor = glyphInactive;
            bar.ButtonHoverBackgroundColor = hover;
            bar.ButtonHoverForegroundColor = glyph;
            bar.ButtonPressedBackgroundColor = hover;
            bar.ButtonPressedForegroundColor = glyph;
        }
        catch
        {
            // unsupported combination on this runtime — the default caption stays
        }
    }

    /// <summary>
    /// The accent button's built-in foreground is a fixed black in this WinUI
    /// version, which disappears on a dark system accent colour (black text on
    /// navy). Pick black or white from the actual accent's relative luminance
    /// instead, so the button stays readable with whatever accent the user has.
    /// </summary>
    private void ApplyAccentButtonForeground()
    {
        var foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
        try
        {
            if (Application.Current.Resources.TryGetValue("SystemAccentColor", out var value) &&
                value is Windows.UI.Color accent)
            {
                static double Linear(byte channel)
                {
                    var s = channel / 255.0;
                    return s <= 0.03928 ? s / 12.92 : System.Math.Pow((s + 0.055) / 1.055, 2.4);
                }

                var luminance = 0.2126 * Linear(accent.R)
                              + 0.7152 * Linear(accent.G)
                              + 0.0722 * Linear(accent.B);
                if (luminance > 0.5)
                {
                    foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
                }
            }
        }
        catch
        {
            // keep white — the common case for a dark accent
        }

        RestartButton.Foreground = foreground;
    }

    private static string T(string key) => CrashLoc.T(key);

    /// <summary>Start in the OS display language when we have a translation,
    /// otherwise English. This reads Windows' language list — never the
    /// user's settings.json, which may be the very thing that crashed.</summary>
    private static int InitialLanguageIndex()
    {
        try
        {
            // GlobalizationPreferences reads the user's OS language list
            // directly. ApplicationLanguages would be capped to en-US by the
            // manifest's DefaultLanguage, which defeats auto-detection.
            foreach (var tag in Windows.System.UserProfile.GlobalizationPreferences.Languages)
            {
                // Windows reports zh-Hans-CN / zh-Hant-TW while our tables use
                // zh-CN / zh-TW. Match the two-letter language plus script
                // hint before the exact tag, then fall through to en-US.
                for (var i = 0; i < CrashLoc.Languages.Count; i++)
                {
                    var id = CrashLoc.Languages[i].Id;
                    if (string.Equals(id, tag, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }

                var normalized = tag.ToLowerInvariant();
                if (normalized.StartsWith("zh-hans")) return CrashLoc.IndexOf("zh-CN");
                if (normalized.StartsWith("zh-hant")) return CrashLoc.IndexOf("zh-TW");
                if (normalized.StartsWith("zh")) return CrashLoc.IndexOf("zh-CN");

                var prefix = normalized.Split('-')[0];
                for (var i = 0; i < CrashLoc.Languages.Count; i++)
                {
                    if (string.Equals(CrashLoc.Languages[i].Id.Split('-')[0], prefix,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }
        }
        catch
        {
            // language list unavailable — English default below
        }
        return CrashLoc.IndexOf(CrashLoc.DefaultId);
    }

    /// <summary>Folder of the real executable. A single-file publish unpacks to
    /// %TEMP% — which is what AppContext.BaseDirectory reports — so sibling
    /// lookups must go through the process path instead.</summary>
    private static string AppFolder =>
        Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? AppContext.BaseDirectory;

    private void ApplyTexts()
    {
        DescText.Text = T("Crash_Desc");
        var hasLog = File.Exists(_logPath);
        DetailCard.Visibility = hasLog ? Visibility.Visible : Visibility.Collapsed;
        DetailLabel.Text = hasLog ? T("Crash_Detail") : string.Empty;
        DetailPath.Text = hasLog ? _logPath : string.Empty;
        OpenLogButton.Content = T("Btn_OpenLog");
        OpenLogButton.Visibility = hasLog ? Visibility.Visible : Visibility.Collapsed;
        ExportLogButton.Content = T("Btn_ExportLog");
        RestoreButton.Content = T("Btn_Restore");
        RepairButton.Content = T("Btn_Repair");
        RestartButton.Content = T("Btn_Restart");
        PluginsButton.Content = _pluginMode ? T("Plug_Back") : T("Btn_Plugins");
        PluginTitle.Text = T("Plug_Title");
        PluginHint.Text = T("Plug_Hint");
        PluginEmpty.Text = T("Plug_Empty");
        PluginBack.Content = T("Plug_Back");
        FooterText.Text = T("Diag_Footer");
        if (_pluginMode) BuildPluginRows();
        Root.FlowDirection = CrashLoc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        RefreshStatus();
    }

    /// <summary>Re-renders the status bar from the stored key + detail, used
    /// by SetStatus and by language changes so neither piece is lost.</summary>
    private void RefreshStatus()
    {
        if (_statusKey.Length == 0)
        {
            StatusInfo.IsOpen = false;
            return;
        }

        StatusInfo.Message = _statusDetail is null
            ? T(_statusKey)
            : $"{T(_statusKey)} {_statusDetail}";
        StatusInfo.Severity = _statusKey switch
        {
            "St_Error" or "St_NoExe" => Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error,
            "St_RepairFixed" or "St_Restore" or "St_RestoreNone" or "St_RepairOk" or "St_Restart"
                => Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success,
            _ => Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational,
        };
        StatusInfo.IsOpen = true;
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LangCombo.SelectedIndex < 0)
        {
            return;
        }

        CrashLoc.SetLanguage(CrashLoc.Languages[LangCombo.SelectedIndex].Id);
        if (Root is not null)
        {
            ApplyTexts();
        }
    }

    /// <summary>Shows a status bar by localization key; <paramref name="detail"/>
    /// carries the exception text or repaired-item list after the prefix.</summary>
    private void SetStatus(string key, string? detail = null)
    {
        _statusKey = key;
        _statusDetail = detail;
        RefreshStatus();
    }

    /// <summary>Opens the crash log in Notepad so the reported location is
    /// actually reachable from the window instead of a dead text path.</summary>
    private void OnOpenLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(_logPath))
            {
                SetStatus("St_NoLog");
                return;
            }
            Process.Start(new ProcessStartInfo("notepad.exe")
            {
                UseShellExecute = false,
                ArgumentList = { _logPath },
            });
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }

    /// <summary>Log files the export bundles, in %LOCALAPPDATA%\SevenEndpoint.
    /// All four are optional — whatever exists ships, whatever does not is
    /// skipped without complaint.</summary>
    private static string[] LogFiles { get; } =
    {
        "crash-log.txt",
        "debug-log.txt",
        "crash-log.old.txt",
        "debug-log.old.txt",
    };

    /// <summary>Exports every log the recovery environment can see — the crash
    /// log, the debug log and their rotated copies — plus a small diagnostic
    /// summary, into one zip the user picks a destination for. A support
    /// request then needs a single attachment instead of a scavenger hunt
    /// through %LOCALAPPDATA%.</summary>
    private async void OnExportLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
                SuggestedFileName = $"SevenEndpoint-logs-{DateTime.Now:yyyyMMdd-HHmmss}",
            };
            picker.FileTypeChoices.Add("Zip archive", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

            var file = await picker.PickSaveFileAsync();
            if (file is null) return; // user cancelled

            var collected = LogFiles
                .Select(name => Path.Combine(SettingsDir, name))
                .Where(File.Exists)
                .ToList();

            // A crash log passed on the command line may live anywhere; bundle
            // it too when it is not one of the standard four.
            if (File.Exists(_logPath) &&
                !collected.Contains(_logPath, StringComparer.OrdinalIgnoreCase))
            {
                collected.Add(_logPath);
            }

            if (collected.Count == 0)
            {
                SetStatus("St_NoLogs");
                return;
            }

            var stream = await file.OpenStreamForWriteAsync();
            using (stream)
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var path in collected)
                {
                    zip.CreateEntryFromFile(path, Path.GetFileName(path), System.IO.Compression.CompressionLevel.Optimal);
                }

                // One human-readable header: version, time, paths, and the
                // plugin list the recovery window itself shows — the same rows
                // a support conversation starts from.
                var entry = zip.CreateEntry("diag-info.txt");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.WriteLine("SevenEndpoint Crash Diagnostics bundle");
                    writer.WriteLine("Created : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    writer.WriteLine("Main exe: " + _mainExe);
                    writer.WriteLine("Crash log: " + _logPath);
                    writer.WriteLine("Plugins :");
                    foreach (var p in SevenEndpoint.Console.Services.PluginStore.Scan())
                    {
                        writer.WriteLine($"  - {p.Id}  v{p.Version}  {(p.Enabled ? "enabled" : "disabled")}  ({p.Type})");
                    }
                }
            }

            SetStatus("St_Exported", file.Path);
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }

    private static string SettingsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SevenEndpoint");

    private static string SettingsFile => Path.Combine(SettingsDir, "settings.json");

    /// <summary>Backs up settings.json and removes it, so the next launch of
    /// the main app runs on factory defaults (OOBE included).</summary>
    // ===================== plugin management =====================

    private static Brush Res(string key, Brush fallback)
    {
        try
        {
            if (Application.Current.Resources[key] is Brush b) return b;
        }
        catch (Exception) { }
        return fallback;
    }

    /// <summary>Toggles between the diagnostics body and the plugin sheet.</summary>
    private void OnPluginsClick(object sender, RoutedEventArgs e)
    {
        _pluginMode = !_pluginMode;
        PluginPanel.Visibility = _pluginMode ? Visibility.Visible : Visibility.Collapsed;
        PluginsButton.Content = _pluginMode ? T("Plug_Back") : T("Btn_Plugins");
        PluginStatus.Text = "";
        if (_pluginMode) BuildPluginRows();
        else RefreshStatus();
    }

    /// <summary>Raw plugin type -> localised kind label.</summary>
    private static string KindLabel(string type) => type switch
    {
        "feature" => T("Plug_KindFeature"),
        "modification" => T("Plug_KindModification"),
        "resource" => T("Plug_KindResource"),
        _ => type,
    };

    private void BuildPluginRows()
    {
        PluginRows.Children.Clear();
        var list = SevenEndpoint.Console.Services.PluginStore.Scan();
        foreach (var p in list) PluginRows.Children.Add(PluginRow(p));
        PluginEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement PluginRow(SevenEndpoint.Console.Services.PluginManifest p)
    {
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80));
        var card = new Border
        {
            Background = Res("CardBackgroundFillColorDefaultBrush", transparent),
            BorderBrush = Res("CardStrokeColorDefaultBrush", stroke),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        info.Children.Add(new TextBlock
        {
            Text = p.Name,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = "v" + p.Version + "  ·  " + p.Author + "  ·  " + KindLabel(p.Type),
            FontSize = 11,
            Foreground = Res("TextFillColorSecondaryBrush", transparent),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(info, 0);

        var status = new TextBlock
        {
            Text = p.Enabled ? T("Plug_On") : T("Plug_Off"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 10, 0),
        };
        Grid.SetColumn(status, 1);

        var id = p.Id;
        var toggle = new Button
        {
            Content = p.Enabled ? T("Plug_Disable") : T("Plug_Enable"),
            MinWidth = 76,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        toggle.Click += (_, _) =>
        {
            if (!SevenEndpoint.Console.Services.PluginStore.SetEnabled(id, !p.Enabled)) return;
            PluginStatus.Text = p.Enabled
                ? string.Format(T("Plug_Disabled"), p.Name)
                : string.Format(T("Plug_Enabled"), p.Name);
            BuildPluginRows();
        };
        Grid.SetColumn(toggle, 2);

        var delete = new Button
        {
            Content = T("Plug_Delete"),
            MinWidth = 70,
            VerticalAlignment = VerticalAlignment.Center,
        };
        delete.Click += async (_, _) => await ConfirmPluginDelete(id, p.Name);
        Grid.SetColumn(delete, 3);

        grid.Children.Add(info);
        grid.Children.Add(status);
        grid.Children.Add(toggle);
        grid.Children.Add(delete);
        card.Child = grid;
        return card;
    }

    /// <summary>Deletion is destructive, so it always asks first. The dialog is
    /// parented to the window's XamlRoot, not the settings file that may be
    /// the very reason the console crashed.</summary>
    private async System.Threading.Tasks.Task ConfirmPluginDelete(string id, string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = T("Plug_Delete"),
            Content = string.Format(T("Plug_Confirm"), name),
            PrimaryButtonText = T("Plug_ConfirmYes"),
            CloseButtonText = T("Plug_ConfirmNo"),
            DefaultButton = ContentDialogButton.Close,
            // Dialogs live on the popup layer and resolve Default against the
            // OS, not this window's theme — stamp the app's choice on them.
            RequestedTheme = SevenEndpoint.Console.Services.ShellTheme.Resolve(
                SevenEndpoint.Console.Services.AppSettings.Theme),
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (!SevenEndpoint.Console.Services.PluginStore.Delete(id)) return;
        PluginStatus.Text = string.Format(T("Plug_Deleted"), name);
        BuildPluginRows();
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                Directory.CreateDirectory(SettingsDir);
                var backup = Path.Combine(SettingsDir, $"settings.json.bak-{DateTime.Now:yyyyMMdd-HHmmss}");
                File.Copy(SettingsFile, backup, overwrite: true);
                File.Delete(SettingsFile);
                SetStatus("St_Restore");
            }
            else
            {
                SetStatus("St_RestoreNone");
            }
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }

    /// <summary>Validates settings.json; if it does not parse, restores the
    /// newest backup or, failing that, removes the corrupt file. Beyond the
    /// settings file this sweep clears everything a killed run can leave
    /// behind: the lock-hardening policy values, a stale lock deadline, a
    /// stale or wrong autorun entry, a corrupt WebView2 profile, oversized
    /// logs and the legacy temp crash log. Every item reports itself, and the
    /// status line lists exactly what changed.</summary>
    private void OnRepairClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var fixedItems = new List<string>();

            RepairSettingsJson(fixedItems);
            RepairLockHardening(fixedItems);
            RepairLockDeadline(fixedItems);
            RepairAutorun(fixedItems);
            RepairWebView2Profile(fixedItems);
            RotateOversizedLogs(fixedItems);
            RemoveLegacyTempLog(fixedItems);

            if (fixedItems.Count > 0)
            {
                SetStatus("St_RepairFixed", string.Join(", ", fixedItems));
            }
            else
            {
                SetStatus("St_RepairOk");
            }
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }

    /// <summary>settings.json: restored from the newest backup when it does
    /// not parse, deleted when there is no backup to restore.</summary>
    private void RepairSettingsJson(List<string> fixedItems)
    {
        if (!File.Exists(SettingsFile)) return;

        try
        {
            using (JsonDocument.Parse(File.ReadAllText(SettingsFile)))
            {
                return; // parsed fine — nothing to do
            }
        }
        catch (JsonException)
        {
            var backups = Directory.Exists(SettingsDir)
                ? Directory.GetFiles(SettingsDir, "settings.json.bak-*")
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToArray()
                : Array.Empty<string>();

            if (backups.Length > 0)
            {
                File.Copy(backups[^1], SettingsFile, overwrite: true);
            }
            else
            {
                File.Delete(SettingsFile);
            }
            fixedItems.Add("settings.json");
        }
    }

    /// <summary>Lock-hardening policy values a killed lockout leaves behind.
    /// Only values that read exactly 1 are touched: a machine with genuine
    /// group policies configured keeps them.</summary>
    private void RepairLockHardening(List<string> fixedItems)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Policies\System", writable: true);
            if (key is null) return;

            var removed = false;
            foreach (var name in LockHardeningValues)
            {
                if (key.GetValue(name) is int v && v == 1)
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                    removed = true;
                }
            }
            if (removed) fixedItems.Add("lockscreen policies");
        }
        catch
        {
            // unelevated or denied — the main app cleans these at its own
            // launch, so this repair is best-effort
        }
    }

    /// <summary>A lock deadline in the past still on file. The next launch
    /// re-arms a lock that already expired, which reads as the machine being
    /// locked for no reason.</summary>
    private void RepairLockDeadline(List<string> fixedItems)
    {
        if (!File.Exists(SettingsFile)) return;

        string? lockUntil;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            lockUntil = GetStringProperty(doc.RootElement, "LockUntilUtc", "lockUntilUtc");
        }
        catch (JsonException)
        {
            return; // corrupt file — RepairSettingsJson handles it
        }

        if (string.IsNullOrEmpty(lockUntil) ||
            !DateTime.TryParse(lockUntil, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var deadline) ||
            deadline > DateTime.UtcNow)
        {
            return; // absent, unparseable, or still armed — not ours to clear
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.NameEquals("LockUntilUtc") || p.NameEquals("lockUntilUtc")) continue;
                    p.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            File.WriteAllText(SettingsFile, Encoding.UTF8.GetString(buffer.ToArray()));
            fixedItems.Add("expired lock deadline");
        }
        catch
        {
            // denied or rewritten underneath us — the main app clears a stale
            // lock at its own launch, so this stays best-effort
        }
    }

    /// <summary>Keeps the autorun entry consistent with the stored preference:
    /// writes the correct command when autoRun is on but the entry is missing
    /// or points at a dead path, deletes it when autoRun is off but the entry
    /// still exists.</summary>
    private void RepairAutorun(List<string> fixedItems)
    {
        var current = ReadRunKeyValue();
        var settings = ReadSettingsJson();
        // The settings file is written by the main app in PascalCase
        // ("AutoRun"); accept either spelling so a hand-edited file works too.
        var autoRun = settings is not null && GetBoolProperty(settings.RootElement, "AutoRun", "autoRun") == true;
        settings?.Dispose();

        const string runKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string valueName = "SevenEndpointConsole";

        if (autoRun && _mainExe.Length > 0)
        {
            var wanted = $"\"{_mainExe}\" --startup";
            var currentExe = current is null ? null : UnquotePath(current);
            if (!File.Exists(currentExe ?? "") ||
                !string.Equals(currentExe, _mainExe, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true)
                                     ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true);
                    if (key is null) return;
                    key.SetValue(valueName, wanted, Microsoft.Win32.RegistryValueKind.String);
                    fixedItems.Add(current is null ? "autorun entry" : "autorun path");
                }
                catch
                {
                    // best-effort; the main app re-points it at its own launch
                }
            }
        }
        else if (!autoRun && current is not null)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath, writable: true);
                key?.DeleteValue(valueName, throwOnMissingValue: false);
                fixedItems.Add("stale autorun entry");
            }
            catch
            {
                // registry denied — leave it, the main app can remove it too
            }
        }
    }

    /// <summary>A corrupt WebView2 "Local State" file crashes the attack-chain
    /// viewer on launch; deleting it makes Chromium rebuild the profile from
    /// scratch. Only an unparseable file is removed — a healthy one stays.</summary>
    private void RepairWebView2Profile(List<string> fixedItems)
    {
        var localState = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SevenEndpointConsole.exe.WebView2", "Local State");
        if (!File.Exists(localState)) return;

        try
        {
            using (JsonDocument.Parse(File.ReadAllText(localState)))
            {
                return; // healthy profile
            }
        }
        catch (JsonException)
        {
            try
            {
                File.Delete(localState);
                fixedItems.Add("webview2 profile");
            }
            catch
            {
                // locked or denied — the next run may succeed
            }
        }
    }

    /// <summary>Logs past 4 MB get rotated to *.old so the window's detail
    /// line stays readable and the files cannot grow forever.</summary>
    private void RotateOversizedLogs(List<string> fixedItems)
    {
        var rotated = false;
        var crashLog = Path.Combine(SettingsDir, "crash-log.txt");
        var debugLog = Path.Combine(SettingsDir, "debug-log.txt");
        rotated |= RotateLog(crashLog, crashLog.Replace(".txt", ".old.txt"));
        rotated |= RotateLog(debugLog, debugLog.Replace(".txt", ".old.txt"));
        if (rotated) fixedItems.Add("oversized logs");
    }

    private static bool RotateLog(string path, string backup)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length <= 4 * 1024 * 1024) return false;
            File.Move(path, backup, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveLegacyTempLog(List<string> fixedItems)
    {
        try
        {
            var legacy = Path.Combine(Path.GetTempPath(), "se_crash.txt");
            if (File.Exists(legacy))
            {
                File.Delete(legacy);
                fixedItems.Add("temp crash log");
            }
        }
        catch
        {
            // temp file locked — harmless
        }
    }

    /// <summary>Parses %LOCALAPPDATA%\SevenEndpoint\settings.json; null when
    /// absent or corrupt. The diagnostics window reads, never trusts: the
    /// settings file may itself be the crash cause.</summary>
    private static System.Text.Json.JsonDocument? ReadSettingsJson()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return null;
            return JsonDocument.Parse(File.ReadAllText(SettingsFile));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Case-insensitive string property lookup — the settings file is
    /// PascalCase from the main app, but hand-edited files vary.</summary>
    private static string? GetStringProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var p in element.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind == JsonValueKind.String)
                {
                    return p.Value.GetString();
                }
            }
        }
        return null;
    }

    /// <summary>Case-insensitive boolean property lookup.</summary>
    private static bool? GetBoolProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var p in element.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return p.Value.GetBoolean();
                }
            }
        }
        return null;
    }

    /// <summary>Strips surrounding quotes from a Run-key command line and
    /// trims the --startup flag, leaving the executable path.</summary>
    private static string? UnquotePath(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            return end > 0 ? trimmed[1..end] : null;
        }
        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static string? ReadRunKeyValue()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            return key?.GetValue("SevenEndpointConsole") as string;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The SAS-screen policy values the lockout hardening sets.</summary>
    private static readonly string[] LockHardeningValues =
    {
        "DisableTaskMgr",
        "DisableChangePassword",
        "DisableLockWorkstation",
        "HideFastUserSwitching",
    };

    /// <summary>Relaunches the main app and closes this window.</summary>
    private async void OnRestartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = File.Exists(_mainExe)
                ? _mainExe
                : Path.Combine(AppFolder, "SevenEndpointConsole.exe");

            if (!File.Exists(exe))
            {
                SetStatus("St_NoExe");
                return;
            }

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            SetStatus("St_Restart");

            await Task.Delay(900);
            Close();
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }
}
