using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Fleet client page (managed endpoint). Joining is deliberately two-step:
/// this machine sends a request with the control code, the operator reads the
/// verification code in the web admin console (account login required), and
/// the client must type it back. All master-control features (create teams,
/// approvals, command dispatch) live in the web console only.
/// </summary>
public sealed partial class FleetPage : Page
{
    private static string T(string key) => Localization.T(key);
    private readonly DispatcherQueueTimer _timer;
    private bool _busy;
    private string _lastHeartbeat = "";
    private string _lastStatusKey = "";
    private static FleetPage? _instance;

    /// <summary>Forwarded from the global policy engine so a "scan" command can
    /// navigate to the scan page even when this page is not currently shown.</summary>
    public static void RequestScan(string reason)
    {
        try { App.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (App.MainWindow is MainWindow mw) mw.RequestFleetScan(reason);
        }); }
        catch { }
    }

    private sealed class CommandRow
    {
        public string Time { get; set; } = "";
        public string Text { get; set; } = "";
    }

    public FleetPage()
    {
        InitializeComponent();
        _instance = this;
        FleetPolicy.CommandExecuted += OnPolicyCommandExecuted;
        FleetPolicy.MembershipInvalidated += OnMembershipInvalidated;
        Unloaded += (_, _) =>
        {
            FleetPolicy.CommandExecuted -= OnPolicyCommandExecuted;
            FleetPolicy.MembershipInvalidated -= OnMembershipInvalidated;
        };
        ApplyStrings();

        var id = AppSettings.EnsureFleetDeviceId();
        DeviceIdText.Text = id;
        if (string.IsNullOrWhiteSpace(AppSettings.FleetDeviceName))
            AppSettings.SetFleetDeviceName(Environment.MachineName);
        DeviceNameBox.Text = AppSettings.FleetDeviceName;
        // Seed the bind code ONCE. RefreshClient() runs every 6s and must never
        // overwrite what the user is typing -- a blind assignment here used to
        // wipe the box mid-typing, which looked like "cannot type the bind code".
        CodeBox.Text = AppSettings.FleetTeamCode;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(6);
        _timer.IsRepeating = true;
        _timer.Tick += async (_, _) => await Tick();
        Loaded += (_, _) =>
        {
            RefreshClient();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void ApplyStrings()
    {
        TitleText.Text = T("Fleet_Title");
        DescText.Text = T("Fleet_Desc");
        OpenBrowserButton.Content = T("Fleet_OpenBrowser");
        DeviceLabel.Text = T("Fleet_Device") + " ID";
        DeviceNameBox.Header = T("Fleet_DeviceName");
        SaveDeviceButton.Content = T("Plug_Save") == "Plug_Save" ? "保存" : T("Plug_Save");
        JoinStepTitle.Text = T("Fleet_Join");
        JoinHint.Text = T("Fleet_CodeHint");
        CodeLabel.Text = T("Fleet_Code");
        VerifyLabel.Text = T("Fleet_VerifyCode");
        JoinButton.Content = T("Fleet_Join");
        VerifyButton.Content = T("Fleet_Verify");
        TeamLabel.Text = T("Fleet_Team");
        CommandHeader.Text = T("Fleet_SendCmd");
        LeaveButton.Content = T("Fleet_Leave");
    }

    private void OnMembershipInvalidated(string reason)
    {
        try
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                RefreshClient();
                CommandList.ItemsSource = null;
                _lastHeartbeat = "";
            });
        }
        catch { }
    }

    // ------------------------------------------------------------- client UI
    private void RefreshClient()
    {
        var joined = !string.IsNullOrEmpty(AppSettings.FleetToken)
                     && !string.IsNullOrEmpty(AppSettings.FleetTeamCode);
        var leavePending = !string.IsNullOrEmpty(AppSettings.FleetLeaveRequestId);
        // Joined but the master switch is off: the client neither heartbeats nor
        // enforces anything, so say so instead of showing a silently dead state.
        var suffix = joined && !AppSettings.FleetEnabled ? " · " + T("Fleet_DisabledHint")
                   : leavePending ? " · " + T("Fleet_LeavePendingBadge") : "";
        StateText.Text = (joined ? T("Fleet_Joined") : T("Fleet_NotJoined")) + suffix;
        JoinedCard.Visibility = joined ? Visibility.Visible : Visibility.Collapsed;
        if (joined)
        {
            TeamValue.Text = string.IsNullOrEmpty(AppSettings.FleetTeamName)
                ? AppSettings.FleetTeamCode : AppSettings.FleetTeamName + " · " + AppSettings.FleetTeamCode;
            HeartbeatText.Text = T("Fleet_Heartbeat") + ": " + _lastHeartbeat;
        }
        // Deliberately NOT touching CodeBox.Text here: this method is called by
        // the 6s timer, and re-assigning even the same value resets the caret and
        // erases in-progress input. Seeded once in the constructor, cleared on leave.
        var sent = !string.IsNullOrEmpty(AppSettings.FleetRequestId);
        var statusKey = leavePending ? "leave" : sent ? "sent" : "";
        if (leavePending)
        {
            // The code box now belongs to the leave handshake.
            VerifyBox.IsEnabled = !_busy;
            VerifyButton.IsEnabled = !_busy;
            VerifyButton.Content = T("Fleet_LeaveConfirm");
        }
        else
        {
            VerifyBox.IsEnabled = !_busy;   // v1.3: the PIN is typed here BEFORE joining
            VerifyButton.IsEnabled = (sent || joined) && !_busy;
            VerifyButton.Content = T("Fleet_Verify");
        }
        // Only rewrite the status line when the underlying state changes, so a
        // transient error / "request sent" message is not erased on every tick.
        if (statusKey != _lastStatusKey)
        {
            _lastStatusKey = statusKey;
            JoinStatus.Text = leavePending ? T("Fleet_LeaveSent")
                            : sent ? T("Fleet_JoinSent") : "";
        }
        JoinButton.IsEnabled = !joined && !_busy;
    }

    private async void OnSaveDevice(object sender, RoutedEventArgs e)
    {
        var name = DeviceNameBox.Text.Trim();
        if (name.Length == 0) { DeviceNameBox.Text = Environment.MachineName; name = Environment.MachineName; }
        AppSettings.SetFleetDeviceName(name);
        if (!string.IsNullOrEmpty(AppSettings.FleetToken) && !_busy)
            _ = await FleetClient.Heartbeat(name);   // invalidation is handled by the global policy engine
    }

    private async void OnJoin(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var code = CodeBox.Text.Trim().ToUpperInvariant();
        var pin = VerifyBox.Text.Trim();
        if (code.Length < 4 || pin.Length == 0) { JoinStatus.Text = T("Fleet_CodeHint"); return; }
        _busy = true; RefreshClient();
        try
        {
            var (ok, error, requestId, token, team) = await FleetClient.RequestJoin(
                code, AppSettings.EnsureFleetDeviceId(), AppSettings.FleetDeviceName, pin);
            if (ok && !string.IsNullOrEmpty(token))
            {
                // v1.3 direct bind: token came back, membership is effective now.
                AppSettings.SetFleetState(code, team, token, "", "joined");
                AppSettings.SetFleetEnabled(true);
                App.GuardSync("fleet.policy.start", () => Services.FleetPolicy.Start(DispatcherQueue));
                VerifyBox.Text = "";
                JoinStatus.Text = "";
            }
            else if (ok)
            {
                // Legacy server: no token, only a pending request id.
                AppSettings.SetFleetState(code, team, "", requestId, "pending");
                JoinStatus.Text = T("Fleet_JoinSent");
            }
            else JoinStatus.Text = error;
        }
        catch (Exception ex) { JoinStatus.Text = ex.Message; }
        finally { _busy = false; RefreshClient(); }
    }

    private async void OnVerify(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var verify = VerifyBox.Text.Trim();
        // A pending leave request routes the same code box through the leave
        // handshake; otherwise this is the join verification.
        if (!string.IsNullOrEmpty(AppSettings.FleetLeaveRequestId))
        {
            if (verify.Length == 0) { JoinStatus.Text = T("Fleet_VerifyCode"); return; }
            _busy = true; RefreshClient();
            try
            {
                var (ok, error) = await FleetClient.VerifyLeave(AppSettings.FleetLeaveRequestId, verify);
                if (ok)
                {
                    VerifyBox.Text = "";
                    await FinishLeave();
                }
                else if (error.Contains("凭证已失效") || error.Contains("绑定码无效") || error.Contains("空间不存在"))
                {
                    // The admin already removed this device server-side; the
                    // goal (out of the team) is achieved either way.
                    VerifyBox.Text = "";
                    await FinishLeave();
                }
                else
                {
                    JoinStatus.Text = error;
                    if (error.Contains("已处理") || error.Contains("不存在"))
                    {
                        // The request was rejected or aged out — clear it so the
                        // user can simply file a new one instead of getting stuck.
                        AppSettings.SetFleetLeaveRequestId("");
                    }
                }
            }
            catch (Exception ex) { JoinStatus.Text = ex.Message; }
            finally { _busy = false; RefreshClient(); }
            return;
        }
        var code = string.IsNullOrEmpty(AppSettings.FleetTeamCode)
            ? CodeBox.Text.Trim().ToUpperInvariant() : AppSettings.FleetTeamCode;
        var requestId = AppSettings.FleetRequestId;
        if (requestId.Length == 0 || verify.Length == 0) { JoinStatus.Text = T("Fleet_VerifyCode"); return; }
        _busy = true; RefreshClient();
        try
        {
            var (ok, error, token, team) = await FleetClient.Verify(code, requestId, verify);
            if (ok)
            {
                AppSettings.SetFleetState(code, team, token, "", "joined");
                // Joining a team IS the intent to be managed: arm the engine here
                // so the user does not have to find the settings switch as well.
                // The settings master switch can still turn it all off.
                AppSettings.SetFleetEnabled(true);
                App.GuardSync("fleet.policy.start", () => Services.FleetPolicy.Start(DispatcherQueue));
                VerifyBox.Text = "";
                JoinStatus.Text = "";
            }
            else JoinStatus.Text = error;
        }
        catch (Exception ex) { JoinStatus.Text = ex.Message; }
        finally { _busy = false; RefreshClient(); }
    }

    private async void OnLeave(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!string.IsNullOrEmpty(AppSettings.FleetLeaveRequestId))
        {
            JoinStatus.Text = T("Fleet_LeaveSent");
            return; // a request is already pending — entering its code is the way out
        }
        _busy = true; RefreshClient();
        try
        {
            var (ok, error, requestId) = await FleetClient.RequestLeave();
            if (ok)
            {
                AppSettings.SetFleetLeaveRequestId(requestId);
                JoinStatus.Text = T("Fleet_LeaveSent");
            }
            else JoinStatus.Text = error;
        }
        catch (Exception ex) { JoinStatus.Text = ex.Message; }
        finally { _busy = false; RefreshClient(); }
    }

    /// <summary>The verified handshake completed: membership is gone, so the
    /// master switch follows it off and every local restriction is lifted.
    /// A restart is then requested — the fleet engine and page state were torn
    /// down live, and a clean start guarantees nothing stale lingers.</summary>
    private async Task FinishLeave()
    {
        AppSettings.SetFleetLeaveRequestId("");
        AppSettings.ClearFleetState();
        AppSettings.SetFleetEnabled(false);
        App.GuardSync("fleet.policy.disable", () => Services.FleetPolicy.Disable());
        CommandList.ItemsSource = null;
        _lastHeartbeat = "";
        // Membership is gone: clear both boxes so the next join starts fresh
        // (RefreshClient no longer resets them).
        CodeBox.Text = "";
        VerifyBox.Text = "";
        RefreshClient();
        await ShowRestartDialog();
    }

    /// <summary>Leave-complete dialog offering an immediate app restart.</summary>
    private async Task ShowRestartDialog()
    {
        try
        {
            var dlg = new ContentDialog
            {
                Title = T("Fleet_LeaveDone"),
                Content = T("Fleet_RestartBody"),
                PrimaryButtonText = T("Fleet_RestartNow"),
                CloseButtonText = T("Fleet_RestartLater"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };
            ShellTheme.ApplyTo(dlg);
            Services.ShellTheme.ApplyTo(dlg);
            var result = await dlg.ShowAsync();
            if (result == ContentDialogResult.Primary) RestartApp();
        }
        catch { }
    }

    /// <summary>Relaunch the app as a fresh process and exit this one.</summary>
    private static void RestartApp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
        Application.Current.Exit();
    }

    // ------------------------------------------------------------- browser
    private async void OnOpenBrowser(object sender, RoutedEventArgs e)
    {
        // 部署地址已锁定；直接进入「云管理」Web 工作台，而不是官网首页。
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(FleetCloud.BaseUrl + "/web/"));
        }
        catch (Exception ex) { JoinStatus.Text = ex.Message; }
    }

    // ----------------------------------------------------------- background
    /// <summary>Called by the global policy engine when a remote command runs.
    /// Mirrors it into the client-side command log for operator visibility.</summary>
    private void OnPolicyCommandExecuted(string time, string description)
    {
        try
        {
            var existing = CommandList.ItemsSource as List<CommandRow> ?? new List<CommandRow>();
            existing.Insert(0, new CommandRow { Time = time, Text = description });
            if (existing.Count > 100) existing.RemoveRange(100, existing.Count - 100);
            CommandList.ItemsSource = existing;
        }
        catch { }
    }

    private async Task Tick()
    {
        if (_busy) return;
        var joined = !string.IsNullOrEmpty(AppSettings.FleetToken);
        if (joined)
        {
            // Heartbeat, policy enforcement and command polling are owned by the
            // global FleetPolicy engine (runs even when this page is hidden).
            // Here we only refresh the local "last seen" label.
            _lastHeartbeat = DateTime.Now.ToString("HH:mm:ss");
        }
        RefreshClient();
    }
}
