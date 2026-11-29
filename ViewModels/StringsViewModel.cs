using System.ComponentModel;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.ViewModels;

/// <summary>
/// Bindable projection of <see cref="Localization"/>. XAML binds to properties
/// here instead of literal strings, so switching language only needs one
/// PropertyChanged broadcast with a null name (which refreshes every binding).
/// </summary>
public sealed class StringsViewModel : INotifyPropertyChanged
{
    public static StringsViewModel Instance { get; } = new();

    private StringsViewModel()
    {
        Localization.Changed += (s, e) => RaiseAll();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Lookup for text built in code-behind rather than XAML.</summary>
    public string T(string key) => Localization.T(key);

    // ---- hidden developer page (About-page logo, six clicks) ----
    public string Dev_Title => T("Dev_Title");
    public string Dev_Desc => T("Dev_Desc");
    public string Dev_Crash => T("Dev_Crash");
    public string Dev_CrashDesc => T("Dev_CrashDesc");
    public string Dev_CrashGo => T("Dev_CrashGo");
    public string Dev_CrashConfirm => T("Dev_CrashConfirm");
    public string Dev_Debug => T("Dev_Debug");
    public string Dev_DebugDesc => T("Dev_DebugDesc");
    public string Dev_ShowOptions => T("Dev_ShowOptions");
    public string Dev_ShowOptionsDesc => T("Dev_ShowOptionsDesc");
    public string Dev_Single => T("Dev_Single");
    public string Dev_SingleDesc => T("Dev_SingleDesc");
    public string Dev_Diag => T("Dev_Diag");
    public string Dev_DiagDesc => T("Dev_DiagDesc");
    public string Dev_Demo => T("Dev_Demo");
    public string Dev_DemoDesc => T("Dev_DemoDesc");
    public string Dev_Tools => T("Dev_Tools");
    public string Dev_ToolsSection => T("Dev_ToolsSection");
    public string Dev_ToolsSectionDesc => T("Dev_ToolsSectionDesc");
    public string Dev_OpenCfg => T("Dev_OpenCfg");
    public string Dev_OpenCfgDesc => T("Dev_OpenCfgDesc");
    public string Dev_OpenLog => T("Dev_OpenLog");
    public string Dev_OpenLogDesc => T("Dev_OpenLogDesc");
    public string Dev_ClearLogs => T("Dev_ClearLogs");
    public string Dev_ClearLogsDesc => T("Dev_ClearLogsDesc");
    public string Dev_ResetOobe => T("Dev_ResetOobe");
    public string Dev_ResetOobeDesc => T("Dev_ResetOobeDesc");
    public string Dev_Export => T("Dev_Export");
    public string Dev_ExportDesc => T("Dev_ExportDesc");
    public string Dev_ToastTest => T("Dev_ToastTest");
    public string Dev_ToastTestDesc => T("Dev_ToastTestDesc");
    public string Dev_ToastTestGo => T("Dev_ToastTestGo");
    public string Dev_ToastSafeGo => T("Dev_ToastSafeGo");
    public string Dev_ToastUnsafeGo => T("Dev_ToastUnsafeGo");
    public string Dev_Experimental => T("Dev_Experimental");
    public string Dev_PopupMaster => T("Dev_PopupMaster");
    public string Dev_PopupMasterDesc => T("Dev_PopupMasterDesc");
    public string Dev_PopupMatte => T("Dev_PopupMatte");
    public string Dev_PopupMatteDesc => T("Dev_PopupMatteDesc");
    public string Dev_SoundTitle => T("Dev_SoundTitle");
    public string Dev_SoundDesc => T("Dev_SoundDesc");
    public string Dev_Rainbow => T("Dev_Rainbow");
    public string Dev_RainbowDesc => T("Dev_RainbowDesc");
    public string Dev_LogNone => T("Dev_LogNone");
    public string Dev_Cleared => T("Dev_Cleared");
    public string Dev_OobeHint => T("Dev_OobeHint");
    public string Dev_Exported => T("Dev_Exported");
    public string Dev_ExportFail => T("Dev_ExportFail");
    public string Dev_ActionFail => T("Dev_ActionFail");

    public string About_Copyright => T("About_Copyright");
    public string About_Channel => T("About_Channel");
    // ---- cloud scan (Beta) ----
    public string Nav_CloudScan => T("Nav_CloudScan");
    public string Cloud_Beta => T("Cloud_Beta");
    public string Cloud_Status => T("Cloud_Status");
    public string Cloud_Ready => T("Cloud_Ready");
    public string Cloud_Offline => T("Cloud_Offline");
    public string Cloud_Checking => T("Cloud_Checking");
    public string Cloud_Dims => T("Cloud_Dims");
    public string Cloud_Threshold => T("Cloud_Threshold");
    public string Cloud_Uptime => T("Cloud_Uptime");
    public string Cloud_Manual => T("Cloud_Manual");
    public string Cloud_Pick => T("Cloud_Pick");
    public string Cloud_Scanning => T("Cloud_Scanning");
    public string Cloud_ResultClean => T("Cloud_ResultClean");
    public string Cloud_ResultMalware => T("Cloud_ResultMalware");
    public string Cloud_ResultError => T("Cloud_ResultError");
    public string Cloud_Score => T("Cloud_Score");
    public string Cloud_Ms => T("Cloud_Ms");
    public string Cloud_Cached => T("Cloud_Cached");
    public string Cloud_History => T("Cloud_History");
    public string Cloud_HistoryEmpty => T("Cloud_HistoryEmpty");
    public string Cloud_HistoryDesc => T("Cloud_HistoryDesc");
    public string Cloud_CloudFail => T("Cloud_CloudFail");
    public string Cloud_Guard => T("Cloud_Guard");
    public string Cloud_GuardHint => T("Cloud_GuardHint");
    public string Cloud_GuardOn => T("Cloud_GuardOn");
    public string Cloud_GuardOff => T("Cloud_GuardOff");
    public string Cloud_Records => T("Cloud_Records");
    public string Cloud_RecordsEmpty => T("Cloud_RecordsEmpty");
    public string Cloud_RecordsDesc => T("Cloud_RecordsDesc");
    public string Cloud_ColName => T("Cloud_ColName");
    public string Nav_Quarantine => T("Nav_Quarantine");
    public string Set_CloudGuard => T("Set_CloudGuard");
    public string Set_CloudGuardDesc => T("Set_CloudGuardDesc");
    public string Set_MalwareDecision => T("Set_MalwareDecision");

    // ---- toolbox tools ----
    public string Tool_AutorunTitle => T("Tool_AutorunTitle");
    public string Tool_AutorunDesc => T("Tool_AutorunDesc");
    public string Tool_UninstallTitle => T("Tool_UninstallTitle");
    public string Tool_UninstallDesc => T("Tool_UninstallDesc");
    public string Tool_WebGuardTitle => T("Tool_WebGuardTitle");
    public string Tool_WebGuardDesc => T("Tool_WebGuardDesc");
    public string Tool_DeviceTitle => T("Tool_DeviceTitle");
    public string Tool_DeviceDesc => T("Tool_DeviceDesc");
    public string Auto_Intro => T("Auto_Intro");
    public string Auto_Refresh => T("Auto_Refresh");
    public string Auto_Empty => T("Auto_Empty");
    public string Auto_SourceReg => T("Auto_SourceReg");
    public string Auto_SourceFolder => T("Auto_SourceFolder");
    public string Auto_SourceTask => T("Auto_SourceTask");
    public string Auto_On => T("Auto_On");
    public string Auto_Off => T("Auto_Off");
    public string Auto_Admin => T("Auto_Admin");
    public string Auto_Scanning => T("Auto_Scanning");
    public string Un_Intro => T("Un_Intro");
    public string Un_Search => T("Un_Search");
    public string Un_Empty => T("Un_Empty");
    public string Un_Normal => T("Un_Normal");
    public string Un_Force => T("Un_Force");
    public string Un_Admin => T("Un_Admin");
    public string Un_Scanning => T("Un_Scanning");
    public string Web_Intro => T("Web_Intro");
    public string Web_On => T("Web_On");
    public string Web_Off => T("Web_Off");
    public string Web_AddPlaceholder => T("Web_AddPlaceholder");
    public string Web_Add => T("Web_Add");
    public string Web_Block => T("Web_Block");
    public string Web_Allow => T("Web_Allow");
    public string Web_Empty => T("Web_Empty");
    public string Web_Note => T("Web_Note");
    public string Web_NeedAdmin => T("Web_NeedAdmin");
    public string Web_NeedAdminHint => T("Web_NeedAdminHint");
    public string Web_RestartAdmin => T("Web_RestartAdmin");
    public string Web_AdminRunning => T("Web_AdminRunning");
    public string Web_Cats => T("Web_Cats");
    public string Web_CatsDesc => T("Web_CatsDesc");
    public string Web_CatAds => T("Web_CatAds");
    public string Web_CatAdsDesc => T("Web_CatAdsDesc");
    public string Web_CatGambling => T("Web_CatGambling");
    public string Web_CatGamblingDesc => T("Web_CatGamblingDesc");
    public string Web_CatAdult => T("Web_CatAdult");
    public string Web_CatAdultDesc => T("Web_CatAdultDesc");
    public string Web_CatScam => T("Web_CatScam");
    public string Web_CatScamDesc => T("Web_CatScamDesc");
    public string Web_CatSilverfox => T("Web_CatSilverfox");
    public string Web_CatSilverfoxDesc => T("Web_CatSilverfoxDesc");
    public string Web_BuiltinCount => T("Web_BuiltinCount");
    public string Web_LiveCount => T("Web_LiveCount");
    public string Web_UpdatedAt => T("Web_UpdatedAt");
    public string Web_NotUpdated => T("Web_NotUpdated");
    public string Web_Update => T("Web_Update");
    public string Web_Updating => T("Web_Updating");
    public string Web_UpdateDone => T("Web_UpdateDone");
    public string Web_UpdateFail => T("Web_UpdateFail");
    public string Web_Total => T("Web_Total");
    public string Web_Selected => T("Web_Selected");
    public string Web_FailedPort => T("Web_FailedPort");
    public string Web_NotApplied => T("Web_NotApplied");
    public string Web_NoRules => T("Web_NoRules");
    public string Web_Custom => T("Web_Custom");
    public string Web_AllowTitle => T("Web_AllowTitle");
    public string Web_AllowHint => T("Web_AllowHint");
    public string Device_Intro => T("Device_Intro");
    public string Dev_PopupImage => T("Dev_PopupImage");
    public string Dev_PopupImageReset => T("Dev_PopupImageReset");
    public string Dev_PopupTest => T("Dev_PopupTest");
    public string Set_MalwareDecisionDesc => T("Set_MalwareDecisionDesc");
    public string Decision_Ask => T("Decision_Ask");
    public string Decision_Keep => T("Decision_Keep");
    public string Decision_Delete => T("Decision_Delete");
    public string Decision_Quarantine => T("Decision_Quarantine");
    public string Quar_Empty => T("Quar_Empty");
    public string Quar_Restore => T("Quar_Restore");
    public string Quar_Delete => T("Quar_Delete");
    public string Quar_SelectAll => T("Quar_SelectAll");
    public string About_ChannelDesc => T("About_ChannelDesc");
    public string About_ChannelGA => T("About_ChannelGA");
    public string About_ChannelPreview => T("About_ChannelPreview");
    public string About_ChannelExp => T("About_ChannelExp");
    public string About_GitHub => T("About_GitHub");
    public string About_GitHubDesc => T("About_GitHubDesc");
    public string About_GitHubOpen => T("About_GitHubOpen");
    public string About_Description => T("About_Description");
    public string About_Developer => T("About_Developer");
    public string About_PoweredBy => T("About_PoweredBy");
    public string About_Restore => T("About_Restore");
    public string About_RestoreDesc => T("About_RestoreDesc");
    public string About_SectionApp => T("About_SectionApp");
    public string About_SectionMaint => T("About_SectionMaint");
    public string About_SectionTech => T("About_SectionTech");
    public string About_Service => T("About_Service");
    public string About_ServiceValue => T("About_ServiceValue");
    public string About_Stack => T("About_Stack");
    public string About_StackValue => T("About_StackValue");
    public string About_Studio => T("About_Studio");
    public string About_Title => T("About_Title");
    public string About_Update => T("About_Update");
    public string About_UpdateDesc => T("About_UpdateDesc");
    public string About_Version => T("About_Version");
    public string Cave_Title => T("Cave_Title");
    public string Cave_Desc => T("Cave_Desc");
    public string Cave_Hint => T("Cave_Hint");
    public string Cave_Offline => T("Cave_Offline");
    public string Set_Cave => T("Set_Cave");
    public string Set_CaveDesc => T("Set_CaveDesc");
    public string Accent_Amber => T("Accent_Amber");
    public string Accent_Blue => T("Accent_Blue");
    public string Accent_Cyan => T("Accent_Cyan");
    public string Accent_Green => T("Accent_Green");
    public string Accent_Purple => T("Accent_Purple");
    public string Accent_Red => T("Accent_Red");
    public string Accent_Slate => T("Accent_Slate");
    public string Accent_Teal => T("Accent_Teal");
    public string Action_Open => T("Action_Open");
    public string Action_Quarantined => T("Action_Quarantined");
    public string Action_Terminated => T("Action_Terminated");
    public string App_Name => T("App_Name");
    public string App_Subtitle => T("App_Subtitle");
    public string Chain_Empty => T("Chain_Empty");
    public string Chain_Error => T("Chain_Error");
    public string Chain_OpenBrowser => T("Chain_OpenBrowser");
    public string Chain_Title => T("Chain_Title");
    public string Col_Action => T("Col_Action");
    public string Col_Generated => T("Col_Generated");
    public string Col_Path => T("Col_Path");
    public string Col_Pid => T("Col_Pid");
    public string Col_Process => T("Col_Process");
    public string Col_Report => T("Col_Report");
    public string Col_Threat => T("Col_Threat");
    public string Col_Time => T("Col_Time");
    public string Col_Type => T("Col_Type");
    // SevenAgent ETA event stream (S53): the events page and its header.
    public string Event_Blocked => T("Event_Blocked");
    public string Event_BlockedLabel => T("Event_BlockedLabel");
    public string Event_Detail => T("Event_Detail");
    public string Event_Desc => T("Event_Desc");
    public string Event_Empty => T("Event_Empty");
    public string Event_Event => T("Event_Event");
    public string Event_Released => T("Event_Released");
    public string Event_ReleasedLabel => T("Event_ReleasedLabel");
    public string Event_Score => T("Event_Score");
    public string Event_Status => T("Event_Status");
    public string Event_TableTitle => T("Event_TableTitle");
    public string Event_Title => T("Event_Title");
    public string Flag_policy_autorepair_Desc => T("Flag_policy_autorepair_Desc");
    public string Flag_policy_autorepair_Label => T("Flag_policy_autorepair_Label");
    public string Dash_Active => T("Dash_Active");
    public string Dash_FileProtect => T("Dash_FileProtect");
    public string Dash_Interceptions => T("Dash_Interceptions");
    public string Dash_NoInterceptions => T("Dash_NoInterceptions");
    public string Dash_NoNotifications => T("Dash_NoNotifications");
    public string Dash_Protection => T("Dash_Protection");
    public string Dash_RecentInterceptions => T("Dash_RecentInterceptions");
    public string Dash_RecentNotifications => T("Dash_RecentNotifications");
    public string Dash_Uptime => T("Dash_Uptime");
    public string Detail_Checking => T("Detail_Checking");
    public string Detail_Close => T("Detail_Close");
    public string Detail_CommandLine => T("Detail_CommandLine");
    public string Detail_Exited => T("Detail_Exited");
    public string Detail_Loading => T("Detail_Loading");
    public string Detail_Local => T("Detail_Local");
    public string Detail_Network => T("Detail_Network");
    public string Detail_NoConnections => T("Detail_NoConnections");
    public string Detail_NoPid => T("Detail_NoPid");
    public string Detail_Path => T("Detail_Path");
    public string Detail_Pid => T("Detail_Pid");
    public string Detail_Process => T("Detail_Process");
    public string Detail_ProcessName => T("Detail_ProcessName");
    public string Detail_Proto => T("Detail_Proto");
    public string Detail_QueryFailed => T("Detail_QueryFailed");
    public string Detail_Remote => T("Detail_Remote");
    public string Detail_Running => T("Detail_Running");
    public string Detail_State => T("Detail_State");
    public string Detail_Status => T("Detail_Status");
    public string Detail_Unavailable => T("Detail_Unavailable");
    public string Flag_DefenseMode_Desc => T("Flag_DefenseMode_Desc");
    public string Flag_DefenseMode_Label => T("Flag_DefenseMode_Label");
    public string Flag_auto_handle_Desc => T("Flag_auto_handle_Desc");
    public string Flag_auto_handle_Label => T("Flag_auto_handle_Label");
    public string Flag_cloud_scan_Desc => T("Flag_cloud_scan_Desc");
    public string Flag_cloud_scan_Label => T("Flag_cloud_scan_Label");
    public string Flag_dll_sideload_protect_Desc => T("Flag_dll_sideload_protect_Desc");
    public string Flag_dll_sideload_protect_Label => T("Flag_dll_sideload_protect_Label");
    public string Flag_edr_protect_Desc => T("Flag_edr_protect_Desc");
    public string Flag_edr_protect_Label => T("Flag_edr_protect_Label");
    public string Flag_enhanced_mode_Desc => T("Flag_enhanced_mode_Desc");
    public string Flag_enhanced_mode_Label => T("Flag_enhanced_mode_Label");
    public string Flag_etw_telemetry_Desc => T("Flag_etw_telemetry_Desc");
    public string Flag_etw_telemetry_Label => T("Flag_etw_telemetry_Label");
    public string Flag_file_modify_monitor_Desc => T("Flag_file_modify_monitor_Desc");
    public string Flag_file_modify_monitor_Label => T("Flag_file_modify_monitor_Label");
    public string Flag_file_protect_Desc => T("Flag_file_protect_Desc");
    public string Flag_file_protect_Label => T("Flag_file_protect_Label");
    public string Flag_high_sensitivity_Desc => T("Flag_high_sensitivity_Desc");
    public string Flag_high_sensitivity_Label => T("Flag_high_sensitivity_Label");
    public string Flag_menu_scan_Desc => T("Flag_menu_scan_Desc");
    public string Flag_menu_scan_Label => T("Flag_menu_scan_Label");
    public string Flag_privacy_enabled_Desc => T("Flag_privacy_enabled_Desc");
    public string Flag_privacy_enabled_Label => T("Flag_privacy_enabled_Label");
    public string Flag_process_protect_Desc => T("Flag_process_protect_Desc");
    public string Flag_process_protect_Label => T("Flag_process_protect_Label");
    public string Flag_realtime_protect_Desc => T("Flag_realtime_protect_Desc");
    public string Flag_realtime_protect_Label => T("Flag_realtime_protect_Label");
    public string Inter_Empty => T("Inter_Empty");
    public string Inter_Result => T("Inter_Result");
    public string Inter_Confidence => T("Inter_Confidence");
    public string Inter_Reveal => T("Inter_Reveal");
    public string Inter_Title => T("Inter_Title");
    public string Logs_Empty => T("Logs_Empty");
    public string Logs_Title => T("Logs_Title");
    public string Nav_About => T("Nav_About");
    public string Nav_AttackChains => T("Nav_AttackChains");
    public string Nav_Cleanup => T("Nav_Cleanup");
    public string Nav_Dashboard => T("Nav_Dashboard");
    public string Nav_Events => T("Nav_Events");
    public string Nav_Interceptions => T("Nav_Interceptions");
    public string Nav_Logs => T("Nav_Logs");
    public string Nav_Notifications => T("Nav_Notifications");
    public string Nav_Settings => T("Nav_Settings");

    // ---- cleanup page ----
    // The storage cleanup page. The category names, the owner labels and the
    // confirmation sentences are read from the table in code, so only the
    // ones the XAML binds need a property here.
    public string Clean_Title => T("Clean_Title");
    public string Clean_Desc => T("Clean_Desc");
    public string Clean_Scan => T("Clean_Scan");
    public string Clean_Scanning => T("Clean_Scanning");
    public string Clean_StatReclaim => T("Clean_StatReclaim");
    public string Clean_StatCategories => T("Clean_StatCategories");
    public string Clean_StatItems => T("Clean_StatItems");
    public string Clean_SectionCategories => T("Clean_SectionCategories");
    public string Clean_SectionCategoriesDesc => T("Clean_SectionCategoriesDesc");
    public string Clean_SectionBigFiles => T("Clean_SectionBigFiles");
    public string Clean_SectionBigFilesDesc => T("Clean_SectionBigFilesDesc");
    public string Clean_ColFile => T("Clean_ColFile");
    public string Clean_ColOwner => T("Clean_ColOwner");
    public string Clean_ColSize => T("Clean_ColSize");
    public string Clean_ColModified => T("Clean_ColModified");
    public string Clean_BigEmpty => T("Clean_BigEmpty");
    public string Clean_SelectedNone => T("Clean_SelectedNone");
    public string Clean_SelectedHint => T("Clean_SelectedHint");
    public string Clean_CleanSelected => T("Clean_CleanSelected");

    // ---- boost page ----
    public string Nav_Boost => T("Nav_Boost");
    public string Boost_Title => T("Boost_Title");
    public string Boost_Desc => T("Boost_Desc");
    public string Boost_StatMemory => T("Boost_StatMemory");
    public string Boost_StatCpu => T("Boost_StatCpu");
    public string Boost_StatAvailable => T("Boost_StatAvailable");
    public string Boost_OneClick => T("Boost_OneClick");
    public string Boost_MemoryTitle => T("Boost_MemoryTitle");
    public string Boost_CpuTitle => T("Boost_CpuTitle");
    public string Boost_SectionActions => T("Boost_SectionActions");
    public string Boost_SectionActionsDesc => T("Boost_SectionActionsDesc");
    public string Boost_SectionProcs => T("Boost_SectionProcs");
    public string Boost_SectionProcsDesc => T("Boost_SectionProcsDesc");
    public string Boost_ColProcess => T("Boost_ColProcess");
    public string Boost_ColPid => T("Boost_ColPid");
    public string Boost_ColMemory => T("Boost_ColMemory");
    public string Boost_ColCpu => T("Boost_ColCpu");
    public string Boost_ProcEmpty => T("Boost_ProcEmpty");

    // ---- toolbox ----
    // Every key the toolbox page binds has to be spelled out here: this class is
    // a hand-written property table, not an indexer, so a missing property makes
    // the bound control render empty rather than fall back to anything.
    public string Nav_Toolbox => T("Nav_Toolbox");
    public string Tool_HashTitle => T("Tool_HashTitle");
    public string Tool_HashDesc => T("Tool_HashDesc");
    public string Tool_ChooseFile => T("Tool_ChooseFile");
    public string Tool_NoFile => T("Tool_NoFile");
    public string Tool_Hashing => T("Tool_Hashing");
    public string Tool_ComparePlaceholder => T("Tool_ComparePlaceholder");
    public string Tool_Match => T("Tool_Match");
    public string Tool_Mismatch => T("Tool_Mismatch");
    public string Tool_NetTitle => T("Tool_NetTitle");
    public string Tool_StartTitle => T("Tool_StartTitle");
    public string Tool_ColProcess => T("Tool_ColProcess");
    public string Tool_ColRemote => T("Tool_ColRemote");
    public string Tool_ColState => T("Tool_ColState");
    public string Tool_ColName => T("Tool_ColName");
    public string Tool_ColScope => T("Tool_ColScope");
    public string Tool_ScopeUser => T("Tool_ScopeUser");
    public string Tool_ScopeSystem => T("Tool_ScopeSystem");
    public string Tool_EmptyNet => T("Tool_EmptyNet");
    public string Tool_EmptyStart => T("Tool_EmptyStart");
    public string Tool_Refresh => T("Tool_Refresh");
    public string Tool_StateEstablished => T("Tool_StateEstablished");
    public string Tool_StateListen => T("Tool_StateListen");
    public string Tool_Back => T("Tool_Back");

    // Refresh-rate picker. It used to live on the experimental page; with that
    // page gone it sits on the developer page, which is where the other
    // console-wiring knobs are.
    public string Dev_Poll => T("Dev_Poll");
    public string Dev_PollDesc => T("Dev_PollDesc");
    public string Dev_PollFast => T("Dev_PollFast");
    public string Dev_PollNormal => T("Dev_PollNormal");
    public string Dev_PollEco => T("Dev_PollEco");
    public string Noti_Empty => T("Noti_Empty");
    public string Noti_PidPrefix => T("Noti_PidPrefix");
    public string Noti_ProcessPrefix => T("Noti_ProcessPrefix");
    public string Noti_Title => T("Noti_Title");
    public string Set_Accent => T("Set_Accent");
    public string Set_AccentCustom => T("Set_AccentCustom");
    public string Set_AccentCustomTitle => T("Set_AccentCustomTitle");
    public string Action_OK => T("Action_OK");
    public string Action_Cancel => T("Action_Cancel");
    public string Set_AccentDesc => T("Set_AccentDesc");
    public string Set_ApiUrl => T("Set_ApiUrl");
    public string Set_ApiUrlDesc => T("Set_ApiUrlDesc");
    public string Set_Appearance => T("Set_Appearance");
    public string Set_AppearanceDesc => T("Set_AppearanceDesc");
    public string Set_Console => T("Set_Console");
    public string Set_Display => T("Set_Display");
    public string Set_General => T("Set_General");
    public string Set_Language => T("Set_Language");
    public string Set_LanguageDesc => T("Set_LanguageDesc");
    public string Set_ScanModel => T("Set_ScanModel");
    public string Set_ScanModelDesc => T("Set_ScanModelDesc");
    public string Set_Section => T("Set_Section");
    public string Set_ThemeDark => T("Set_ThemeDark");
    public string Set_ThemeFollow => T("Set_ThemeFollow");
    public string Set_ThemeLight => T("Set_ThemeLight");

    public string Oobe_Hello => T("Oobe_Hello");
    public string Oobe_WelcomeTitle => T("Oobe_WelcomeTitle");
    public string Oobe_WelcomeDesc => T("Oobe_WelcomeDesc");
    public string Oobe_GetStarted => T("Oobe_GetStarted");
    public string Oobe_LanguageTitle => T("Oobe_LanguageTitle");
    public string Oobe_LanguageDesc => T("Oobe_LanguageDesc");
    public string Oobe_RegionTitle => T("Oobe_RegionTitle");
    public string Oobe_RegionDesc => T("Oobe_RegionDesc");
    public string Oobe_RegionSearch => T("Oobe_RegionSearch");

    // ---- restricted-region warning ----
    public string Region_BlockedTitle => T("Region_BlockedTitle");
    public string Region_BlockedCaps => T("Region_BlockedCaps");
    public string Region_AcceptRisk => T("Region_AcceptRisk");
    public string Region_Continue => T("Region_Continue");
    public string Region_Exit => T("Region_Exit");
    public string Region_NeedTick => T("Region_NeedTick");

    // ---- capability names, listed by the warning ----
    public string Cap_FullUse => T("Cap_FullUse");
    public string Cap_DeveloperOptions => T("Cap_DeveloperOptions");
    public string Cap_UpdateCheck => T("Cap_UpdateCheck");
    public string Cap_CloudScan => T("Cap_CloudScan");
    public string Cap_DiagnosticsUpload => T("Cap_DiagnosticsUpload");

    public string Set_Region => T("Set_Region");
    public string Set_RegionDesc => T("Set_RegionDesc");
    public string Dash_RegionRestricted => T("Dash_RegionRestricted");
    public string Dev_RegionBlocked => T("Dev_RegionBlocked");
    public string About_UpdateBlocked => T("About_UpdateBlocked");
    public string Oobe_AppearanceTitle => T("Oobe_AppearanceTitle");
    public string Oobe_AppearanceDesc => T("Oobe_AppearanceDesc");
    public string Oobe_AccentTitle => T("Oobe_AccentTitle");
    public string Oobe_AccentDesc => T("Oobe_AccentDesc");
    public string Oobe_ReadyTitle => T("Oobe_ReadyTitle");
    public string Oobe_ReadyDesc => T("Oobe_ReadyDesc");
    public string Oobe_Next => T("Oobe_Next");
    public string Oobe_Back => T("Oobe_Back");
    public string Oobe_Finish => T("Oobe_Finish");
    public string Oobe_Rerun => T("Oobe_Rerun");

    private void RaiseAll() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
