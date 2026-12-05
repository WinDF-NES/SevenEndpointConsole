using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Graphics;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The behaviour-consent dialog: a centred, always-on-top window that appears
/// when <see cref="BehaviorMonitor"/> raises a request. Left column = the
/// program (icon, name, publisher, path, size); right column = the behaviour
/// and what exactly was asked; the engine's verdict gets its own line; bottom =
/// Allow once / Always allow / Deny with a countdown that falls back to the
/// engine's advice.
/// <para>
/// Requests queue up: one window, shown one at a time.
/// </para>
/// </summary>
public sealed partial class ConsentWindow : Window
{
    private static readonly object Gate = new();
    private static readonly Queue<ConsentRequest> Pending = new();
    private static ConsentWindow? _active;

    /// <summary>Feeds one request into the dialog queue; shows the window if
    /// it is not already up.</summary>
    public static void Enqueue(ConsentRequest request)
    {
        lock (Gate)
        {
            Pending.Enqueue(request);
            if (_active is not null) { _active.ShowCurrent(); return; }
            _active = new ConsentWindow();
        }
        _active.Activate();
        _active.ShowCurrent();
    }

    // ------------------------------------------------------------ state

    private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

    private ConsentRequest _current = new("cam", "", "");
    private DispatcherTimer? _countdown;
    private int _secondsLeft = 30;
    private string _advice = "unknown";
    private bool _decided;

    private ConsentWindow()
    {
        InitializeComponent();

        Title = "SevenEndpoint · " + Localization.T("Perm_Title");
        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));

        // The prompt is its own window, so it does not inherit the shell's
        // RequestedTheme: without this it would follow the OS while the
        // console behind it follows the saved setting, and the two would
        // disagree.
        Root.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);

        if (_appWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
        }
        MakeToolWindow();                            // no taskbar button (set once —
        ApplyWindowIcon();                           // EXSTYLE survives activation)

        ApplyBackdrop();

        // The caption strip is ours to draw, but the buttons are the system's.
        // Extending the content into the title bar is what lets the Mica run
        // under them instead of stopping at a solid band, and it is also what
        // turns the strip into the drag region.
        ExtendsContentIntoTitleBar = true;
        _appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        ApplyCaptionColors();

        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
            _appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        var work = area.WorkArea;
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        var w = (int)(720 * scale); var h = (int)(470 * scale);
        _appWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        _appWindow.Closing += (s, e) =>
        {
            // Closing the window is a decision: fall back to the advice so a
            // request can never be dismissed into limbo.
            if (!_decided) Decide(_advice == "allow" ? "allow" : "deny");
        };

        Root.ActualThemeChanged += (_, _) => ApplyCaptionColors();
    }

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newLong);

    /// <summary>360-style: a consent popup must not plant a taskbar button —
    /// the default WinUI "blue window" glyph users kept seeing. Adding
    /// WS_EX_TOOLWINDOW before first activation keeps the popup topmost and
    /// focused while it never appears in the taskbar or Alt-Tab.</summary>
    private void MakeToolWindow()
    {
        try
        {
            var style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            if ((style & WS_EX_TOOLWINDOW) == 0)
            {
                SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_TOOLWINDOW));
            }
        }
        catch { /* cosmetic — never block the consent flow */ }
    }

    /// <summary>Reuses the product shield shipped beside the exe so the window
    /// carries the app's mark wherever the shell shows it.</summary>
    private void ApplyWindowIcon()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "SevenEndpointLogo.ico");
            if (File.Exists(path))
            {
                _appWindow.SetIcon(path);
            }
        }
        catch { /* cosmetic */ }
    }

    /// <summary>
    /// The material follows the saved backdrop choice and the OS transparency
    /// switch via <see cref="ShellMaterial"/>; when no material applies the
    /// window paints an opaque panel so text never sits on the bare desktop.
    /// </summary>
    private void ApplyBackdrop()
    {
        if (ShellMaterial.TryApply(this))
        {
            Root.Background = null;   // let the material show through
        }
        else
        {
            try { SystemBackdrop = null; } catch { }
            Root.Background = Palette.Brush("PanelSolid");
        }
    }

    /// <summary>
    /// The caption buttons are painted by the system, from the OS theme rather
    /// than the app's. Over a dark Mica that leaves a black X on a black
    /// strip, so the colours are set explicitly and re-set whenever the
    /// theme flips underneath the window.
    /// </summary>
    private void ApplyCaptionColors()
    {
        try
        {
            var dark = ShellTheme.IsDark();
            var tb = _appWindow.TitleBar;
            tb.BackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            tb.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            tb.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);

            if (dark)
            {
                tb.ButtonForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
                tb.ButtonInactiveForegroundColor = Rgb(0x8A, 0x8A, 0x8A);
                tb.ButtonHoverForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
                tb.ButtonPressedForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
                tb.ButtonHoverBackgroundColor = Rgb(0x33, 0x33, 0x33);
                tb.ButtonPressedBackgroundColor = Rgb(0x3F, 0x3F, 0x3F);
            }
            else
            {
                tb.ButtonForegroundColor = Rgb(0x1F, 0x29, 0x37);
                tb.ButtonInactiveForegroundColor = Rgb(0x9C, 0xA3, 0xAF);
                tb.ButtonHoverForegroundColor = Rgb(0x1F, 0x29, 0x37);
                tb.ButtonPressedForegroundColor = Rgb(0x1F, 0x29, 0x37);
                tb.ButtonHoverBackgroundColor = Rgb(0xE3, 0xE8, 0xEF);
                tb.ButtonPressedBackgroundColor = Rgb(0xCB, 0xD5, 0xE1);
            }
        }
        catch { /* cosmetic */ }

        static Windows.UI.Color Rgb(byte r, byte g, byte b) =>
            Windows.UI.Color.FromArgb(255, r, g, b);
    }

    // ------------------------------------------------------------ flow

    private void ShowCurrent()
    {
        ConsentRequest req;
        lock (Gate)
        {
            if (Pending.Count == 0) { CloseQuietly(); return; }
            req = Pending.Dequeue();
        }
        _current = req;
        _decided = false;
        _advice = "unknown";

        // ---- chrome ----
        TitleText.Text = Localization.T("Perm_Title");
        BehaviorText.Text = BehaviorLabel(req.Behavior);
        Title = "SevenEndpoint · " + Localization.T("Perm_Title");
        PublisherLabel.Text = Localization.T("Perm_Publisher");
        PathLabel.Text = Localization.T("Perm_Path");
        SizeLabel.Text = Localization.T("Perm_MetaLabel");
        DetailLabel.Text = Localization.T("Perm_RequestDetail");

        // ---- left column ----
        // Guarded as a whole: a fault here once aborted ShowCurrent mid-way
        // and blanked every control below it - the card the user then saw had
        // a spinner and no words. Each section dies alone now; whatever runs
        // after it still fills in.
        UiSafe.Run("consent.left-column", () => FillLeftColumn(req));

        AdviceRing.Visibility = Visibility.Visible;
        AdviceTitle.Text = Localization.T("Perm_Scanning");
        AdviceDetail.Text = Localization.T("Perm_ScanningDetail");
        ApplyAdviceColors("unknown");

        // ---- right column ----
        UiSafe.Run("consent.right-column", () => FillRightColumn(req));

        // ---- buttons ----
        DenyButton.Content = Localization.T("Perm_Deny");
        AlwaysButton.Content = Localization.T("Perm_AlwaysAllow");
        AllowButton.Content = Localization.T("Perm_Allow");

        // ---- engine advice in the background ----
        // Never block the UI thread on the engine: a cold scan extracts the
        // model and can take seconds, which leaves this window a black
        // rectangle before XAML gets a chance to paint. Cached verdicts are
        // applied immediately; a cold scan runs on the pool and posts back.
        App.GuardSync("consent.advice", () =>
        {
            string? cached = null;
            try { cached = TrustStore.GetAdvice(req.Program); }
            catch (Exception ex) { App.DevLog("consent: advice cache read - " + ex.Message); }

            if (cached is not null || req.Program.StartsWith('('))
            {
                ApplyVerdict(req, cached ?? "unknown");
                return;
            }

            _ = Task.Run(async () =>
            {
                string advice = "unknown";
                try { advice = await ScanForAdviceAsync(req.Program); }
                catch (Exception ex) { App.DevLog("consent: engine scan failed - " + ex.Message); }
                try { TrustStore.SetAdvice(req.Program, advice); }
                catch (Exception ex) { App.DevLog("consent: advice cache write - " + ex.Message); }
                ApplyVerdict(req, advice);
            });
        });

        // ---- countdown ----
        _secondsLeft = 30;
        RestartCountdown();
    }

    /// <summary>Left column: who is asking. Each read degrades on its own - a
    /// failed publisher or size lookup yields an empty field, never a dead
    /// card.</summary>
    private void FillLeftColumn(ConsentRequest req)
    {
        // "(hosts)" / "(browser)" style entries are system-level changes with
        // no single program behind them: the name is the behaviour label, the
        // tile is the shield glyph, and the file scan is skipped entirely —
        // there is no file to scan.
        var systemEntry = req.Program.StartsWith('(');
        if (systemEntry)
        {
            _programName = BehaviorLabel(req.Behavior);
            ProgramName.Text = _programName;
            ToolTipService.SetToolTip(ProgramName, _programName);
            ProgramPublisher.Text = Localization.T("Perm_SystemEntry");
            ProgramPath.Text = req.Program;
            ProgramSize.Text = Localization.T("Perm_SystemEntry");
            IconLetter.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            IconLetter.Text = "";                 // shield
            ProgramIconImage.Visibility = Visibility.Collapsed;
            IconLetter.Visibility = Visibility.Visible;
        }
        else
        {
            var name = Path.GetFileName(req.Program);
            _programName = name.Length == 0 ? req.Program : name;
            ProgramName.Text = _programName;
            ToolTipService.SetToolTip(ProgramName, _programName);
            ProgramPublisher.Text = FileVersionInfoOf(req.Program, "CompanyName") is { Length: > 0 } pub
                ? pub : Localization.T("Perm_UnknownPublisher");
            // The path is the one thing the user may want to copy, so it is shown
            // in full (it wraps) rather than cut short.
            ProgramPath.Text = req.Program;
            var size = FileSizeOf(req.Program);
            ProgramSize.Text = size is null
                ? Localization.T("Perm_SystemEntry")
                : HumanSize(size.Value);

            // The tile shows the program's own icon; until it arrives (and when
            // there is none) the first letter of the name stands in.
            // WinUI 3 rejects null FontFamily ('Unknown' is not valid), so
            // restore the normal text font instead of clearing it.
            IconLetter.FontFamily = new FontFamily("Segoe UI");
            IconLetter.Text = _programName.Length > 0
                ? _programName[..1].ToUpperInvariant()
                : "?";
            ProgramIconImage.Visibility = Visibility.Collapsed;
            IconLetter.Visibility = Visibility.Visible;
            _ = LoadIconAsync(req.Program);
        }
    }

    private void FillRightColumn(ConsentRequest req)
    {
        RequestTitle.Text = string.Format(Localization.T("Perm_RequestTitle"), _programName, BehaviorLabel(req.Behavior));
        RequestDetail.Text = req.Detail;
        DetailCard.Visibility = string.IsNullOrEmpty(req.Detail)
            ? Visibility.Collapsed
            : Visibility.Visible;
        RequestNote.Text = BehaviorNote(req.Behavior);
    }

    private void ApplyVerdict(ConsentRequest req, string advice)
    {
        _advice = advice;
        _queue.TryEnqueue(() =>
            UiSafe.Run("ConsentWindow:ApplyVerdict", () =>
            {
                if (_decided || _current != req) return;
                AdviceRing.Visibility = Visibility.Collapsed;
                ApplyAdvice(advice);
                RestartCountdown();
            }));
    }

    private string _programName = "";

    /// <summary>
    /// Pulls the program's own icon out of its executable and puts it in the
    /// tile. The icon IS the identity of the request — a row of generic
    /// glyphs tells the user nothing about who is asking.
    /// </summary>
    private async Task LoadIconAsync(string program)
    {
        var source = await Services.ProgramIcon.LoadAsync(program);
        if (source is null || _decided) return;

        _queue.TryEnqueue(() =>
        UiSafe.Run("ConsentWindow.xaml.cs:341", () => {
            if (_current.Program != program) return;
            ProgramIconImage.Source = source;
            ProgramIconImage.Visibility = Visibility.Visible;
            IconLetter.Visibility = Visibility.Collapsed;
        }));
    }

    private async Task<string> ScanForAdviceAsync(string program)
    {
        try
        {
            var verdict = await LocalEngineService.ScanFileAsync(program,
                System.Threading.CancellationToken.None);
            if (verdict.Malware) return "deny";
            if (verdict.Clean) return "allow";
        }
        catch (Exception ex)
        {
            App.DevLog("consent: engine advice — " + ex.Message);
        }
        return "unknown";
    }

    private void ApplyAdvice(string advice)
    {
        switch (advice)
        {
            case "deny":
                AdviceTitle.Text = Localization.T("Perm_AdviceDeny");
                AdviceDetail.Text = Localization.T("Perm_AdviceDenyDetail");
                ApplyAdviceColors("bad");
                break;
            case "allow":
                AdviceTitle.Text = Localization.T("Perm_AdviceAllow");
                AdviceDetail.Text = Localization.T("Perm_AdviceAllowDetail");
                ApplyAdviceColors("ok");
                break;
            default:
                AdviceTitle.Text = Localization.T("Perm_AdviceUnknown");
                AdviceDetail.Text = Localization.T("Perm_AdviceUnknownDetail");
                ApplyAdviceColors("unknown");
                break;
        }
    }

    /// <summary>The verdict colours the accent bar and the title together, so
    /// the line reads green / red / grey at a glance.</summary>
    private void ApplyAdviceColors(string kind)
    {
        var key = kind == "bad" ? "Bad" : kind == "ok" ? "Ok" : "Muted";
        AdviceAccent.Background = Palette.Brush(key);
        AdviceTitle.Foreground = Palette.Brush(key);
    }

    private void RestartCountdown()
    {
        _countdown?.Stop();
        _secondsLeft = 30;
        UpdateCountdownText();
        _countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) =>
        {
            _secondsLeft--;
            if (_secondsLeft > 0) { UpdateCountdownText(); return; }
            _countdown?.Stop();
            // Timeout falls back to the advice; unknown advice errs on the
            // side of not breaking whatever the user is doing.
            Decide(_advice == "deny" ? "deny" : "allow", timedOut: true);
        };
        _countdown.Start();
    }

    private void UpdateCountdownText() =>
        CountdownText.Text = string.Format(Localization.T("Perm_Countdown"), _secondsLeft,
            _advice == "deny" ? Localization.T("Perm_Deny") : Localization.T("Perm_Allow"));

    private void OnDeny(object sender, RoutedEventArgs e) => Decide("deny");
    private void OnAlways(object sender, RoutedEventArgs e) => Decide("always");
    private void OnAllow(object sender, RoutedEventArgs e) => Decide("allow");

    private void Decide(string decision, bool timedOut = false)
    {
        if (_decided) return;
        _decided = true;
        _countdown?.Stop();

        var program = _current.Program;
        if (program.StartsWith('('))
        {
            // System-level changes have no single program to trust; only the
            // verdict on the change itself is stored, per change signature.
            TrustStore.AddLog(program, _current.Behavior, _current.Detail, _advice,
                timedOut ? decision + " (timeout)" : decision);
        }
        else
        {
            // "Always allow" stores a permanent allow; plain deny also stores a
            // permanent deny (防篡改): the same program will not ask again.
            TrustStore.SetDecision(program, decision == "always" ? "allow" : decision,
                _current.Behavior);
            TrustStore.AddLog(Path.GetFileName(program), _current.Behavior, _current.Detail,
                _advice, timedOut ? decision + " (timeout)" : decision);
        }

        BehaviorMonitor.Execute(_current, decision == "always" ? "allow" : decision);

        lock (Gate)
        {
            if (Pending.Count > 0) { ShowCurrent(); return; }
            _active = null;
        }
        CloseQuietly();
    }

    private void CloseQuietly()
    {
        _countdown?.Stop();
        try { Close(); } catch { }
    }

    // ------------------------------------------------------------ helpers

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

    private static string BehaviorNote(string behavior) => behavior switch
    {
        "cam" or "mic" => Localization.T("Perm_NoteDevice"),
        "autorun" => Localization.T("Perm_NoteAutorun"),
        "network" => Localization.T("Perm_NoteNetwork"),
        "assoc" => Localization.T("Perm_NoteAssoc"),
        "browser" => Localization.T("Perm_NoteBrowser"),
        "tasks" => Localization.T("Perm_NoteTasks"),
        _ => Localization.T("Perm_NoteSystem"),
    };

    private static string FileVersionInfoOf(string path, string field)
    {
        try
        {
            return field switch
            {
                "CompanyName" => NativeVersion.CompanyOf(path),
                _ => "",
            };
        }
        catch { return ""; }
    }

    /// <summary>
    /// Reads the PE version resource with version.dll P/Invoke instead of the
    /// managed <c>System.Diagnostics.FileVersionInfo</c>. That managed
    /// assembly failed to load at JIT time inside the single-file build — the
    /// empty-message FileNotFoundException escaped the method's own try/catch
    /// because the method body never ran (it never compiled) — and the fault
    /// aborted ShowCurrent mid-way, leaving the consent card without
    /// publisher, path, size, request text, button captions or countdown
    /// while the advice spinner spun forever. A native DLL has no managed
    /// assembly to load, so this path cannot reproduce that failure.
    /// </summary>
    private static class NativeVersion
    {
        [DllImport("version.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileVersionInfoSizeW(string fileName, out uint handle);

        [DllImport("version.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetFileVersionInfoW(string fileName, uint handle, uint size, byte[] buffer);

        [DllImport("version.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool VerQueryValueW(byte[] block, string subBlock, out IntPtr pointer, out uint length);

        public static string CompanyOf(string path)
        {
            var size = GetFileVersionInfoSizeW(path, out _);
            if (size == 0) return "";

            var buffer = new byte[size];
            if (!GetFileVersionInfoW(path, 0, size, buffer)) return "";

            // The query hands back a pointer into the buffer, so the array
            // stays pinned until every read is done — between calls the GC
            // would happily relocate it and the pointer would dangle.
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                if (!VerQueryValueW(buffer, @"\VarFileInfo\Translation", out var langPtr, out var langLen)
                    || langLen < 4)
                {
                    return "";
                }

                var language = Marshal.ReadInt16(langPtr);
                var codePage = Marshal.ReadInt16(langPtr, 2);
                var sub = $@"\StringFileInfo\{language:X4}{codePage:X4}\CompanyName";
                if (!VerQueryValueW(buffer, sub, out var textPtr, out var textLen) || textLen < 2)
                {
                    return "";
                }

                return Marshal.PtrToStringUni(textPtr, (int)textLen - 1) ?? "";
            }
            finally
            {
                pin.Free();
            }
        }
    }

    private static long? FileSizeOf(string path)
    {
        try
        {
            if (path.StartsWith('(')) return null;
            return new FileInfo(path).Length;
        }
        catch { return null; }
    }

    /// <summary>Byte count → compact human string (B/KB/MB/GB).</summary>
    private static string HumanSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0
            ? $"{bytes} B"
            : string.Format("{0:0.#} {1}", v, units[u]);
    }
}
