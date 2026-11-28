using System.Diagnostics;
using System.IO;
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

    /// <summary>Key of the status line currently on screen, so switching the
    /// language re-translates it instead of leaving it in the old language.</summary>
    private string _statusKey = string.Empty;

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
        LangCombo.SelectedIndex = CrashLoc.IndexOf(CrashLoc.DefaultId);
        ApplyTexts();
        ApplyAccentButtonForeground();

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

    /// <summary>Folder of the real executable. A single-file publish unpacks to
    /// %TEMP% — which is what AppContext.BaseDirectory reports — so sibling
    /// lookups must go through the process path instead.</summary>
    private static string AppFolder =>
        Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? AppContext.BaseDirectory;

    private void ApplyTexts()
    {
        DescText.Text = T("Crash_Desc");
        DetailLabel.Text = File.Exists(_logPath) ? T("Crash_Detail") : string.Empty;
        DetailPath.Text = File.Exists(_logPath) ? _logPath : string.Empty;
        RestoreButton.Content = T("Btn_Restore");
        RepairButton.Content = T("Btn_Repair");
        RestartButton.Content = T("Btn_Restart");
        FooterText.Text = T("Diag_Footer");
        Root.FlowDirection = CrashLoc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        if (_statusKey.Length > 0)
        {
            StatusText.Text = T(_statusKey);
        }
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

    /// <summary>Shows a status line by localization key; <paramref name="detail"/>
    /// carries the exception text after the translated prefix.</summary>
    private void SetStatus(string key, string? detail = null)
    {
        _statusKey = key;
        StatusText.Text = detail is null ? T(key) : $"{T(key)} {detail}";
        StatusText.Visibility = Visibility.Visible;
    }

    private static string SettingsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SevenEndpoint");

    private static string SettingsFile => Path.Combine(SettingsDir, "settings.json");

    /// <summary>Backs up settings.json and removes it, so the next launch of
    /// the main app runs on factory defaults (OOBE included).</summary>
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
    /// newest backup or, failing that, removes the corrupt file. Also clears
    /// the legacy temp crash log.</summary>
    private void OnRepairClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var repaired = false;

            if (File.Exists(SettingsFile))
            {
                try
                {
                    using (JsonDocument.Parse(File.ReadAllText(SettingsFile)))
                    {
                        // parsed fine — nothing to do
                    }
                }
                catch (JsonException)
                {
                    var backups = Directory.Exists(SettingsDir)
                        ? Directory.GetFiles(SettingsDir, "settings.json.bak-*")
                            .OrderByDescending(static f => f, StringComparer.Ordinal)
                            .ToArray()
                        : Array.Empty<string>();

                    if (backups.Length > 0)
                    {
                        File.Copy(backups[0], SettingsFile, overwrite: true);
                    }
                    else
                    {
                        File.Delete(SettingsFile);
                    }
                    repaired = true;
                }
            }

            // legacy crash log from earlier builds lived in %TEMP%
            var legacy = Path.Combine(Path.GetTempPath(), "se_crash.txt");
            if (File.Exists(legacy))
            {
                File.Delete(legacy);
            }

            SetStatus(repaired ? "St_RepairFixed" : "St_RepairOk");
        }
        catch (Exception ex)
        {
            SetStatus("St_Error", ex.Message);
        }
    }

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
