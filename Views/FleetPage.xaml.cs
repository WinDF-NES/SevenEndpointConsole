using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Central-control client + local simulated cloud console. The join handshake
/// is deliberately two-step: this machine sends a request with the control
/// code, the operator reads the verification code on the cloud side, and the
/// client must type it back. That is the same UX a real backend will use.
/// </summary>
public sealed partial class FleetPage : Page
{
    private static string T(string key) => Localization.T(key);
    private readonly DispatcherQueueTimer _timer;
    private bool _busy;
    private string _selectedCode = "";
    private string _lastHeartbeat = "";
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

    private sealed class RequestRow
    {
        public string Id { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string VerificationCode { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string CopyLabel { get; set; } = "";
        public string RejectLabel { get; set; } = "";
    }
    private sealed class MemberRow
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Status { get; set; } = "";
        public string LastSeen { get; set; } = "";
        public string RemoveLabel { get; set; } = "";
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
        Unloaded += (_, _) => { FleetPolicy.CommandExecuted -= OnPolicyCommandExecuted; };
        ApplyStrings();

        var id = AppSettings.EnsureFleetDeviceId();
        DeviceIdText.Text = id;
        if (string.IsNullOrWhiteSpace(AppSettings.FleetDeviceName))
            AppSettings.SetFleetDeviceName(Environment.MachineName);
        DeviceNameBox.Text = AppSettings.FleetDeviceName;
        ServerUrlBox.Text = AppSettings.FleetServerUrl;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(6);
        _timer.IsRepeating = true;
        _timer.Tick += async (_, _) => await Tick();
        Loaded += (_, _) =>
        {
            RefreshClient();
            _ = RefreshTeams();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void ApplyStrings()
    {
        TitleText.Text = T("Fleet_Title");
        DescText.Text = T("Fleet_Desc") + "  " + T("Fleet_LocalCloud");
        OpenBrowserButton.Content = T("Fleet_OpenBrowser");
        ClientTabText.Text = T("Fleet_ClientTab");
        CloudTabText.Text = T("Fleet_CloudTab");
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
        CreateTitle.Text = T("Fleet_CreateTeam");
        NewTeamBox.Header = T("Fleet_TeamName");
        CreateButton.Content = T("Fleet_Create");
        NewCodeLabel.Text = T("Fleet_TeamCode");
        CopyCodeButton.Content = T("Fleet_Copy");
        RequestsTitle.Text = T("Fleet_Requests");
        MembersTitle.Text = T("Fleet_Members");
        CommandTitle.Text = T("Fleet_SendCmd");
        CloudCommandBox.Header = T("Fleet_CmdHint");
        CloudSendButton.Content = T("Fleet_SendCmd");
        RefreshButton.Content = "↻";
        NoRequestsText.Text = T("Fleet_NoRequests");
        NoMembersText.Text = T("Fleet_NoMembers");
    }

    // ------------------------------------------------------------- client UI
    private void RefreshClient()
    {
        var joined = !string.IsNullOrEmpty(AppSettings.FleetToken)
                     && !string.IsNullOrEmpty(AppSettings.FleetTeamCode);
        StateText.Text = joined ? T("Fleet_Joined") : T("Fleet_NotJoined");
        JoinedCard.Visibility = joined ? Visibility.Visible : Visibility.Collapsed;
        if (joined)
        {
            TeamValue.Text = string.IsNullOrEmpty(AppSettings.FleetTeamName)
                ? AppSettings.FleetTeamCode : AppSettings.FleetTeamName + " · " + AppSettings.FleetTeamCode;
            HeartbeatText.Text = T("Fleet_Heartbeat") + ": " + _lastHeartbeat;
        }
        else
        {
            CodeBox.Text = AppSettings.FleetTeamCode;
        }
        var sent = !string.IsNullOrEmpty(AppSettings.FleetRequestId);
        JoinStatus.Text = sent ? T("Fleet_JoinSent") : "";
        VerifyBox.IsEnabled = sent || joined;
        VerifyButton.IsEnabled = (sent || joined) && !_busy;
        JoinButton.IsEnabled = !joined && !_busy;
    }

    private async void OnSaveServer(object sender, RoutedEventArgs e)
    {
        var url = ServerUrlBox.Text.Trim();
        if (url.Length == 0) { ServerUrlBox.Text = AppSettings.FleetServerUrl; return; }
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ServerStatus.Text = "地址需以 http:// 或 https:// 开头";
            return;
        }
        AppSettings.SetFleetServerUrl(url);
        ServerStatus.Text = "连接测试…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var text = await http.GetStringAsync(AppSettings.FleetServerUrl + "/api/health");
            ServerStatus.Text = text.Contains("\"ok\":true") || text.Contains("\"ok\": true")
                ? "✓ 已连接" : "无法连接云端";
        }
        catch (Exception) { ServerStatus.Text = "无法连接云端，请检查地址与服务"; }
    }

    private async void OnSaveDevice(object sender, RoutedEventArgs e)
    {
        var name = DeviceNameBox.Text.Trim();
        if (name.Length == 0) { DeviceNameBox.Text = Environment.MachineName; name = Environment.MachineName; }
        AppSettings.SetFleetDeviceName(name);
        if (!string.IsNullOrEmpty(AppSettings.FleetToken) && !_busy)
            await FleetClient.Heartbeat(name);
    }

    private async void OnJoin(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var code = CodeBox.Text.Trim().ToUpperInvariant();
        if (code.Length < 4) { JoinStatus.Text = T("Fleet_CodeHint"); return; }
        _busy = true; RefreshClient();
        try
        {
            var (ok, error, requestId, team) = await FleetClient.RequestJoin(
                code, AppSettings.EnsureFleetDeviceId(), AppSettings.FleetDeviceName);
            if (ok)
            {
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
        var code = string.IsNullOrEmpty(AppSettings.FleetTeamCode)
            ? CodeBox.Text.Trim().ToUpperInvariant() : AppSettings.FleetTeamCode;
        var requestId = AppSettings.FleetRequestId;
        var verify = VerifyBox.Text.Trim();
        if (requestId.Length == 0 || verify.Length == 0) { JoinStatus.Text = T("Fleet_VerifyCode"); return; }
        _busy = true; RefreshClient();
        try
        {
            var (ok, error, token, team) = await FleetClient.Verify(code, requestId, verify);
            if (ok)
            {
                AppSettings.SetFleetState(code, team, token, "", "joined");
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
        _busy = true; RefreshClient();
        try
        {
            await FleetClient.Leave();
            AppSettings.ClearFleetState();
            CommandList.ItemsSource = null;
            _lastHeartbeat = "";
        }
        catch (Exception ex) { JoinStatus.Text = ex.Message; }
        finally { _busy = false; RefreshClient(); }
    }

    // ------------------------------------------------------------ cloud UI
    private async void OnCreateTeam(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var name = NewTeamBox.Text.Trim();
        if (name.Length == 0) { CloudStatus.Text = T("Fleet_TeamName"); return; }
        _busy = true;
        try
        {
            var (ok, error, code) = await FleetClient.CreateTeam(name);
            if (ok)
            {
                NewCodeText.Text = code;
                NewCodeRow.Visibility = Visibility.Visible;
                CloudStatus.Text = "";
                NewTeamBox.Text = "";
                await RefreshTeams();
            }
            else CloudStatus.Text = error;
        }
        catch (Exception ex) { CloudStatus.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async void OnCopyCode(object sender, RoutedEventArgs e)
        => await Copy(NewCodeText.Text);

    private async void OnCopyVerify(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string code) await Copy(code);
    }

    private static async Task Copy(string text)
    {
        try
        {
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        }
        catch (Exception) { }
    }

    private async Task RefreshTeams()
    {
        if (_busy) return;
        var teams = await FleetClient.Teams();
        var keep = _selectedCode;
        TeamPicker.ItemsSource = teams;
        TeamPicker.DisplayMemberPath = "Name";
        if (teams.Length > 0)
        {
            var pick = teams.FirstOrDefault(t => t.Code == keep) ?? teams[0];
            _selectedCode = pick.Code;
            TeamPicker.SelectedItem = pick;
            await RefreshDetail(_selectedCode);
        }
        else
        {
            _selectedCode = "";
            TeamPicker.SelectedItem = null;
            RequestList.ItemsSource = null;
            MemberList.ItemsSource = null;
            NoRequestsText.Visibility = Visibility.Visible;
            NoMembersText.Visibility = Visibility.Visible;
        }
    }

    private async void OnTeamPicked(object sender, SelectionChangedEventArgs e)
    {
        if (TeamPicker.SelectedItem is FleetClient.TeamRow row && row.Code != _selectedCode)
        {
            _selectedCode = row.Code;
            await RefreshDetail(_selectedCode);
        }
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshTeams();

    private async Task RefreshDetail(string code)
    {
        if (string.IsNullOrEmpty(code)) return;
        var (ok, _, _, requests, members) = await FleetClient.TeamDetail(code);
        if (!ok) return;
        RequestList.ItemsSource = requests.Select(r => new RequestRow
        {
            Id = r.id, DeviceName = r.deviceName, VerificationCode = r.verificationCode,
            CreatedAt = r.createdAt, CopyLabel = T("Fleet_Copy"), RejectLabel = T("Fleet_Reject"),
        }).ToList();
        MemberList.ItemsSource = members.Select(m => new MemberRow
        {
            DeviceId = m.deviceId, DeviceName = m.deviceName, Status = m.status,
            LastSeen = m.lastSeen, RemoveLabel = T("Plug_Uninstall") == "Plug_Uninstall" ? "移除" : T("Plug_Uninstall"),
        }).ToList();
        NoRequestsText.Visibility = requests.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMembersText.Visibility = members.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnReject(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string id && _selectedCode.Length > 0)
        {
            await FleetClient.Reject(_selectedCode, id);
            await RefreshDetail(_selectedCode);
        }
    }

    private async void OnRemoveMember(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string id && _selectedCode.Length > 0)
        {
            await FleetClient.RemoveMember(_selectedCode, id);
            await RefreshTeams();
        }
    }

    private async void OnSendCommand(object sender, RoutedEventArgs e)
    {
        if (_selectedCode.Length == 0) { CloudStatus.Text = T("Fleet_Team"); return; }
        var text = CloudCommandBox.Text.Trim();
        if (text.Length == 0) return;
        var (ok, error) = await FleetClient.SendCommand(_selectedCode, text);
        if (ok) { CloudCommandBox.Text = ""; CloudStatus.Text = ""; }
        else CloudStatus.Text = error;
    }

    private async void OnOpenBrowser(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(FleetCloud.BaseUrl + "/"));
        }
        catch (Exception ex) { CloudStatus.Text = ex.Message; }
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
        if (Tabs.SelectedIndex == 1 && !string.IsNullOrEmpty(_selectedCode))
        {
            try { await RefreshDetail(_selectedCode); } catch (Exception) { }
        }
        RefreshClient();
    }
}
