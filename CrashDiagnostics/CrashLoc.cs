using System;
using System.Collections.Generic;

namespace SevenEndpoint.Crash;

/// <summary>One selectable UI language of the crash diagnostics window.</summary>
public sealed record CrashLanguage(string Id, string Name);

/// <summary>
/// String tables for the crash diagnostics window. Same eighteen languages as
/// the main shell, switched at runtime from the combo in the top-right corner.
/// The big headline stays "App Crash!" in every language by design.
/// The crash window never reads the user's settings.json: defaulting to
/// English is deliberate, because the crash may itself be caused by a
/// corrupted settings file.
/// </summary>
public static class CrashLoc
{
    public const string DefaultId = "en-US";

    public static IReadOnlyList<CrashLanguage> Languages { get; } = new[]
    {
        new CrashLanguage("zh-CN", "简体中文"),
        new CrashLanguage("zh-TW", "繁體中文"),
        new CrashLanguage("en-GB", "English (United Kingdom)"),
        new CrashLanguage("en-US", "English (United States)"),
        new CrashLanguage("ja-JP", "日本語"),
        new CrashLanguage("ru-RU", "Русский"),
        new CrashLanguage("es-ES", "Español"),
        new CrashLanguage("ko-KR", "한국어"),
        new CrashLanguage("fr-FR", "Français"),
        new CrashLanguage("de-DE", "Deutsch"),
        new CrashLanguage("it-IT", "Italiano"),
        new CrashLanguage("pt-BR", "Português (Brasil)"),
        new CrashLanguage("vi-VN", "Tiếng Việt"),
        new CrashLanguage("th-TH", "ไทย"),
        new CrashLanguage("id-ID", "Bahasa Indonesia"),
        new CrashLanguage("pl-PL", "Polski"),
        new CrashLanguage("tr-TR", "Türkçe"),
        new CrashLanguage("ar-SA", "العربية"),
    };

    private static string _current = DefaultId;

    public static string Current => _current;

    public static int IndexOf(string id)
    {
        for (var i = 0; i < Languages.Count; i++)
        {
            if (Languages[i].Id == id)
            {
                return i;
            }
        }
        return IndexOf(DefaultId);
    }

    public static void SetLanguage(string id)
    {
        if (Tables.ContainsKey(id))
        {
            _current = id;
        }
    }

    public static string T(string key)
    {
        if (Tables.TryGetValue(_current, out var table) && table.TryGetValue(key, out var value))
        {
            return value;
        }
        return Tables[DefaultId].TryGetValue(key, out var fallback) ? fallback : key;
    }

    /// <summary>Languages written right-to-left; the window mirrors itself for these.</summary>
    private static readonly HashSet<string> RightToLeft = new() { "ar-SA" };

    public static bool IsRightToLeft => RightToLeft.Contains(_current);

    // ============================ en-US (default) ============================
    private static readonly Dictionary<string, string> EnUS = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "SevenEndpoint Security Console has stopped working unexpectedly.",
        ["Crash_Detail"] = "Technical details have been saved to:",
        ["Btn_OpenLog"] = "Open log",
        ["Btn_Restore"] = "Restore all settings",
        ["Btn_Repair"] = "Try to repair",
        ["Btn_Restart"] = "Restart",
        ["Diag_Footer"] = "Diagnostic Mode",
        ["St_Restore"] = "All settings have been restored to defaults.",
        ["St_RestoreNone"] = "No settings file found — already at defaults.",
        ["St_RepairFixed"] = "Repairs completed:",
        ["St_RepairOk"] = "Nothing needed repairs — everything checked is intact.",
        ["St_Restart"] = "Restarting the app…",
        ["St_NoExe"] = "Could not locate the main app executable.",
        ["St_NoLog"] = "No crash log was found on disk.",
        ["St_Error"] = "Action failed:",
        ["Btn_ExportLog"] = "Export logs",
        ["St_Exported"] = "Logs exported:",
        ["St_NoLogs"] = "No logs were found on disk.",
    };

    private static readonly Dictionary<string, string> EnGB = new(EnUS);

    // ============================ zh-CN ============================
    private static readonly Dictionary<string, string> ZhCN = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "插件管理",
        ["Plug_Title"] = "已安装的插件",
        ["Plug_Empty"] = "还没有安装任何插件。",
        ["Plug_On"] = "已启用",
        ["Plug_Off"] = "已禁用",
        ["Plug_Enable"] = "启用",
        ["Plug_Disable"] = "禁用",
        ["Plug_Delete"] = "删除",
        ["Plug_Deleted"] = "已删除 {0}",
        ["Plug_Enabled"] = "已启用 {0}",
        ["Plug_Disabled"] = "已禁用 {0}",
        ["Plug_Confirm"] = "确定删除插件「{0}」？",
        ["Plug_ConfirmYes"] = "删除",
        ["Plug_ConfirmNo"] = "取消",
        ["Plug_Back"] = "返回",
        ["Plug_Hint"] = "插件引发崩溃时，可在这里单独禁用，无需还原全部设置。",
        ["Plug_KindFeature"] = "功能性",
        ["Plug_KindModification"] = "修改性",
        ["Plug_KindResource"] = "资源性",

        ["Crash_Desc"] = "SevenEndpoint 安全控制台意外停止工作。",
        ["Crash_Detail"] = "技术详情已保存至：",
        ["Btn_OpenLog"] = "打开日志",
        ["Btn_Restore"] = "还原所有设置",
        ["Btn_Repair"] = "尝试修复",
        ["Btn_Restart"] = "重启",
        ["Diag_Footer"] = "诊断模式",
        ["St_Restore"] = "所有设置已还原为默认值。",
        ["St_RestoreNone"] = "未找到设置文件——本来就是默认状态。",
        ["St_RepairFixed"] = "修复完成：",
        ["St_RepairOk"] = "没有需要修复的项目——所有检查项均正常。",
        ["St_Restart"] = "正在重启应用…",
        ["St_NoExe"] = "无法找到主程序可执行文件。",
        ["St_NoLog"] = "磁盘上未找到崩溃日志。",
        ["St_Error"] = "操作失败：",
        ["Btn_ExportLog"] = "导出日志",
        ["St_Exported"] = "日志已导出：",
        ["St_NoLogs"] = "磁盘上没有可导出的日志。",
    };

    // ============================ zh-TW ============================
    private static readonly Dictionary<string, string> ZhTW = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "外掛管理",
        ["Plug_Title"] = "已安裝的外掛",
        ["Plug_Empty"] = "還沒有安裝任何外掛。",
        ["Plug_On"] = "已啟用",
        ["Plug_Off"] = "已停用",
        ["Plug_Enable"] = "啟用",
        ["Plug_Disable"] = "停用",
        ["Plug_Delete"] = "刪除",
        ["Plug_Deleted"] = "已刪除 {0}",
        ["Plug_Enabled"] = "已啟用 {0}",
        ["Plug_Disabled"] = "已停用 {0}",
        ["Plug_Confirm"] = "確定刪除外掛「{0}」？",
        ["Plug_ConfirmYes"] = "刪除",
        ["Plug_ConfirmNo"] = "取消",
        ["Plug_Back"] = "返回",
        ["Plug_Hint"] = "外掛引發崩潰時，可在這裡單獨停用，無需還原全部設定。",
        ["Plug_KindFeature"] = "功能性",
        ["Plug_KindModification"] = "修改性",
        ["Plug_KindResource"] = "資源性",

        ["Crash_Desc"] = "SevenEndpoint 安全主控台意外停止運作。",
        ["Crash_Detail"] = "技術詳細資訊已儲存至：",
        ["Btn_OpenLog"] = "開啟記錄檔",
        ["Btn_Restore"] = "還原所有設定",
        ["Btn_Repair"] = "嘗試修復",
        ["Btn_Restart"] = "重新啟動",
        ["Diag_Footer"] = "診斷模式",
        ["St_Restore"] = "所有設定已還原為預設值。",
        ["St_RestoreNone"] = "找不到設定檔——本來就是預設狀態。",
        ["St_RepairFixed"] = "修復完成：",
        ["St_RepairOk"] = "沒有需要修復的項目——所有檢查項均正常。",
        ["St_Restart"] = "正在重新啟動應用程式…",
        ["St_NoExe"] = "找不到主程式可執行檔。",
        ["St_NoLog"] = "磁碟上找不到崩潰記錄檔。",
        ["St_Error"] = "操作失敗：",
        ["Btn_ExportLog"] = "匯出記錄檔",
        ["St_Exported"] = "記錄檔已匯出：",
        ["St_NoLogs"] = "磁碟上沒有可匯出的記錄檔。",
    };

    // ============================ ja-JP ============================
    private static readonly Dictionary<string, string> JaJP = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "SevenEndpoint セキュリティ コンソールが予期せず停止しました。",
        ["Crash_Detail"] = "技術的な詳細は次の場所に保存されました：",
        ["Btn_Restore"] = "すべての設定を復元",
        ["Btn_Repair"] = "修復を試みる",
        ["Btn_Restart"] = "再起動",
        ["Diag_Footer"] = "診断モード",
        ["St_Restore"] = "すべての設定を既定値に戻しました。",
        ["St_RestoreNone"] = "設定ファイルが見つかりません——既に既定の状態です。",
        ["St_RepairFixed"] = "修復が完了しました：",
        ["St_RepairOk"] = "修復が必要な項目はありません。すべて正常です。",
        ["St_Restart"] = "アプリを再起動しています…",
        ["St_NoExe"] = "メイン アプリの実行ファイルが見つかりません。",
        ["St_Error"] = "操作に失敗しました：",
        ["Btn_ExportLog"] = "ログをエクスポート",
        ["St_Exported"] = "ログをエクスポートしました：",
        ["St_NoLogs"] = "エクスポートできるログがありません。",
        ["Btn_OpenLog"] = "ログを開く",
        ["St_NoLog"] = "ディスクにクラッシュ ログが見つかりません。",
    };

    // ============================ ru-RU ============================
    private static readonly Dictionary<string, string> RuRU = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "Консоль безопасности SevenEndpoint неожиданно остановила работу.",
        ["Crash_Detail"] = "Технические сведения сохранены в:",
        ["Btn_Restore"] = "Восстановить все настройки",
        ["Btn_Repair"] = "Попробовать исправить",
        ["Btn_Restart"] = "Перезапустить",
        ["Diag_Footer"] = "Режим диагностики",
        ["St_Restore"] = "Все настройки восстановлены по умолчанию.",
        ["St_RestoreNone"] = "Файл настроек не найден — уже заводское состояние.",
        ["St_RepairFixed"] = "Исправления завершены:",
        ["St_RepairOk"] = "Ничего не требовало исправления — все проверки в порядке.",
        ["St_Restart"] = "Перезапуск приложения…",
        ["St_NoExe"] = "Не удалось найти исполняемый файл приложения.",
        ["St_Error"] = "Действие не удалось:",
        ["Btn_ExportLog"] = "Экспортировать журналы",
        ["St_Exported"] = "Журналы экспортированы:",
        ["St_NoLogs"] = "На диске нет журналов для экспорта.",
        ["Btn_OpenLog"] = "Открыть журнал",
        ["St_NoLog"] = "На диске не найден журнал сбоев.",
    };

    // ============================ es-ES ============================
    private static readonly Dictionary<string, string> EsES = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "La consola de seguridad SevenEndpoint dejó de funcionar inesperadamente.",
        ["Crash_Detail"] = "Los detalles técnicos se guardaron en:",
        ["Btn_Restore"] = "Restaurar todos los valores",
        ["Btn_Repair"] = "Intentar reparar",
        ["Btn_Restart"] = "Reiniciar",
        ["Diag_Footer"] = "Modo de diagnóstico",
        ["St_Restore"] = "Todos los valores se restauraron a los predeterminados.",
        ["St_RestoreNone"] = "No se encontró el archivo de configuración; ya está por defecto.",
        ["St_RepairFixed"] = "Reparaciones completadas:",
        ["St_RepairOk"] = "Nada necesitaba reparación — todo está en orden.",
        ["St_Restart"] = "Reiniciando la aplicación…",
        ["St_NoExe"] = "No se encontró el ejecutable de la aplicación principal.",
        ["St_Error"] = "La acción falló:",
        ["Btn_ExportLog"] = "Exportar registros",
        ["St_Exported"] = "Registros exportados:",
        ["St_NoLogs"] = "No hay registros que exportar en el disco.",
        ["Btn_OpenLog"] = "Abrir registro",
        ["St_NoLog"] = "No se encontró ningún registro de errores en el disco.",
    };

    // ============================ ko-KR ============================
    private static readonly Dictionary<string, string> KoKR = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "SevenEndpoint 보안 콘솔이 예기치 않게 중지되었습니다.",
        ["Crash_Detail"] = "기술 정보가 다음 위치에 저장되었습니다:",
        ["Btn_Restore"] = "모든 설정 복원",
        ["Btn_Repair"] = "복구 시도",
        ["Btn_Restart"] = "다시 시작",
        ["Diag_Footer"] = "진단 모드",
        ["St_Restore"] = "모든 설정이 기본값으로 복원되었습니다.",
        ["St_RestoreNone"] = "설정 파일을 찾을 수 없습니다. 이미 기본 상태입니다.",
        ["St_RepairFixed"] = "복구 완료:",
        ["St_RepairOk"] = "복구가 필요한 항목이 없습니다. 모두 정상입니다.",
        ["St_Restart"] = "앱을 다시 시작하는 중…",
        ["St_NoExe"] = "기본 앱 실행 파일을 찾을 수 없습니다.",
        ["St_Error"] = "작업 실패:",
        ["Btn_ExportLog"] = "로그 내보내기",
        ["St_Exported"] = "로그를 내보냈습니다:",
        ["St_NoLogs"] = "디스크에 내보낼 로그가 없습니다.",
        ["Btn_OpenLog"] = "로그 열기",
        ["St_NoLog"] = "디스크에서 충돌 로그를 찾을 수 없습니다.",
    };

    // ============================ fr-FR ============================
    private static readonly Dictionary<string, string> FrFR = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "La console de sécurité SevenEndpoint a cessé de fonctionner de manière inattendue.",
        ["Crash_Detail"] = "Les détails techniques ont été enregistrés dans :",
        ["Btn_Restore"] = "Restaurer tous les paramètres",
        ["Btn_Repair"] = "Tenter une réparation",
        ["Btn_Restart"] = "Redémarrer",
        ["Diag_Footer"] = "Mode diagnostic",
        ["St_Restore"] = "Tous les paramètres ont été restaurés par défaut.",
        ["St_RestoreNone"] = "Fichier de paramètres introuvable — déjà à l'état d'usine.",
        ["St_RepairFixed"] = "Réparations terminées :",
        ["St_RepairOk"] = "Rien à réparer — tout est intact.",
        ["St_Restart"] = "Redémarrage de l'application…",
        ["St_NoExe"] = "Impossible de localiser l'exécutable de l'application principale.",
        ["St_Error"] = "Échec de l'action :",
        ["Btn_ExportLog"] = "Exporter les journaux",
        ["St_Exported"] = "Journaux exportés :",
        ["St_NoLogs"] = "Aucun journal à exporter sur le disque.",
        ["Btn_OpenLog"] = "Ouvrir le journal",
        ["St_NoLog"] = "Aucun journal d'incident trouvé sur le disque.",
    };

    // ============================ de-DE ============================
    private static readonly Dictionary<string, string> DeDE = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "Die SevenEndpoint-Sicherheitskonsole wurde unerwartet beendet.",
        ["Crash_Detail"] = "Technische Details wurden gespeichert unter:",
        ["Btn_Restore"] = "Alle Einstellungen wiederherstellen",
        ["Btn_Repair"] = "Reparatur versuchen",
        ["Btn_Restart"] = "Neustart",
        ["Diag_Footer"] = "Diagnosemodus",
        ["St_Restore"] = "Alle Einstellungen wurden auf die Standardeinstellungen zurückgesetzt.",
        ["St_RestoreNone"] = "Keine Einstellungsdatei gefunden – bereits Werkseinstellung.",
        ["St_RepairFixed"] = "Reparaturen abgeschlossen:",
        ["St_RepairOk"] = "Nichts zu reparieren — alles ist in Ordnung.",
        ["St_Restart"] = "Die App wird neu gestartet…",
        ["St_NoExe"] = "Die Programmdatei der Haupt-App wurde nicht gefunden.",
        ["St_Error"] = "Aktion fehlgeschlagen:",
        ["Btn_ExportLog"] = "Protokolle exportieren",
        ["St_Exported"] = "Protokolle exportiert:",
        ["St_NoLogs"] = "Keine Protokolle zum Exportieren gefunden.",
        ["Btn_OpenLog"] = "Protokoll öffnen",
        ["St_NoLog"] = "Auf der Festplatte wurde kein Absturzprotokoll gefunden.",
    };

    // ============================ it-IT ============================
    private static readonly Dictionary<string, string> ItIT = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "La console di sicurezza SevenEndpoint ha smesso di funzionare in modo imprevisto.",
        ["Crash_Detail"] = "I dettagli tecnici sono stati salvati in:",
        ["Btn_Restore"] = "Ripristina tutte le impostazioni",
        ["Btn_Repair"] = "Prova a riparare",
        ["Btn_Restart"] = "Riavvia",
        ["Diag_Footer"] = "Modalità diagnostica",
        ["St_Restore"] = "Tutte le impostazioni sono state ripristinate ai valori predefiniti.",
        ["St_RestoreNone"] = "File di impostazioni non trovato: già allo stato predefinito.",
        ["St_RepairFixed"] = "Riparazioni completate:",
        ["St_RepairOk"] = "Niente da riparare — tutto è in ordine.",
        ["St_Restart"] = "Riavvio dell'applicazione…",
        ["St_NoExe"] = "Impossibile trovare il file eseguibile dell'app principale.",
        ["St_Error"] = "Azione non riuscita:",
        ["Btn_ExportLog"] = "Esporta registri",
        ["St_Exported"] = "Registri esportati:",
        ["St_NoLogs"] = "Nessun registro da esportare sul disco.",
        ["Btn_OpenLog"] = "Apri registro",
        ["St_NoLog"] = "Nessun registro degli errori trovato sul disco.",
    };

    // ============================ pt-BR ============================
    private static readonly Dictionary<string, string> PtBR = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "O console de segurança SevenEndpoint parou de funcionar inesperadamente.",
        ["Crash_Detail"] = "Os detalhes técnicos foram salvos em:",
        ["Btn_Restore"] = "Restaurar todas as configurações",
        ["Btn_Repair"] = "Tentar reparar",
        ["Btn_Restart"] = "Reiniciar",
        ["Diag_Footer"] = "Modo de diagnóstico",
        ["St_Restore"] = "Todas as configurações foram restauradas para o padrão.",
        ["St_RestoreNone"] = "Arquivo de configurações não encontrado — já está no padrão.",
        ["St_RepairFixed"] = "Reparos concluídos:",
        ["St_RepairOk"] = "Nada precisou de reparo — tudo está em ordem.",
        ["St_Restart"] = "Reiniciando o aplicativo…",
        ["St_NoExe"] = "Não foi possível localizar o executável do aplicativo principal.",
        ["St_Error"] = "Falha na ação:",
        ["Btn_ExportLog"] = "Exportar logs",
        ["St_Exported"] = "Logs exportados:",
        ["St_NoLogs"] = "Nenhum log para exportar no disco.",
        ["Btn_OpenLog"] = "Abrir log",
        ["St_NoLog"] = "Nenhum log de falha encontrado no disco.",
    };

    // ============================ vi-VN ============================
    private static readonly Dictionary<string, string> ViVN = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "Bảng điều khiển bảo mật SevenEndpoint đã dừng hoạt động ngoài ý muốn.",
        ["Crash_Detail"] = "Chi tiết kỹ thuật đã được lưu tại:",
        ["Btn_Restore"] = "Khôi phục mọi cài đặt",
        ["Btn_Repair"] = "Thử sửa chữa",
        ["Btn_Restart"] = "Khởi động lại",
        ["Diag_Footer"] = "Chế độ chẩn đoán",
        ["St_Restore"] = "Đã khôi phục tất cả cài đặt về mặc định.",
        ["St_RestoreNone"] = "Không tìm thấy tệp cài đặt — vốn đã ở trạng thái mặc định.",
        ["St_RepairFixed"] = "Đã sửa chữa xong:",
        ["St_RepairOk"] = "Không có gì cần sửa chữa — mọi thứ đều nguyên vẹn.",
        ["St_Restart"] = "Đang khởi động lại ứng dụng…",
        ["St_NoExe"] = "Không tìm thấy tệp thực thi của ứng dụng chính.",
        ["St_Error"] = "Thao tác thất bại:",
        ["Btn_ExportLog"] = "Xuất nhật ký",
        ["St_Exported"] = "Đã xuất nhật ký:",
        ["St_NoLogs"] = "Không có nhật ký để xuất trên đĩa.",
        ["Btn_OpenLog"] = "Mở nhật ký",
        ["St_NoLog"] = "Không tìm thấy nhật ký lỗi trên đĩa.",
    };

    // ============================ th-TH ============================
    private static readonly Dictionary<string, string> ThTH = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "คอนโซลความปลอดภัย SevenEndpoint หยุดทำงานโดยไม่คาดคิด",
        ["Crash_Detail"] = "บันทึกรายละเอียดทางเทคนิคไว้ที่:",
        ["Btn_Restore"] = "คืนค่าการตั้งค่าทั้งหมด",
        ["Btn_Repair"] = "พยายามซ่อมแซม",
        ["Btn_Restart"] = "รีสตาร์ท",
        ["Diag_Footer"] = "โหมดวินิจฉัย",
        ["St_Restore"] = "คืนค่าการตั้งค่าทั้งหมดเป็นค่าเริ่มต้นแล้ว",
        ["St_RestoreNone"] = "ไม่พบไฟล์การตั้งค่า — เป็นค่าเริ่มต้นอยู่แล้ว",
        ["St_RepairFixed"] = "ซ่อมแซมเสร็จสิ้น:",
        ["St_RepairOk"] = "ไม่มีสิ่งใดที่ต้องซ่อมแซม — ทุกอย่างอยู่ในสภาพปกติ",
        ["St_Restart"] = "กำลังรีสตาร์ทแอป…",
        ["St_NoExe"] = "ไม่พบไฟล์เรียกทำงานของแอปหลัก",
        ["St_Error"] = "การดำเนินการล้มเหลว:",
        ["Btn_ExportLog"] = "ส่งออกบันทึก",
        ["St_Exported"] = "ส่งออกบันทึกแล้ว:",
        ["St_NoLogs"] = "ไม่พบบันทึกที่จะส่งออกบนดิสก์",
        ["Btn_OpenLog"] = "เปิดบันทึก",
        ["St_NoLog"] = "ไม่พบบันทึกข้อขัดข้องบนดิสก์",
    };

    // ============================ id-ID ============================
    private static readonly Dictionary<string, string> IdID = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "Konsol keamanan SevenEndpoint berhenti bekerja secara tak terduga.",
        ["Crash_Detail"] = "Detail teknis disimpan di:",
        ["Btn_Restore"] = "Pulihkan semua pengaturan",
        ["Btn_Repair"] = "Coba perbaiki",
        ["Btn_Restart"] = "Mulai ulang",
        ["Diag_Footer"] = "Mode diagnostik",
        ["St_Restore"] = "Semua pengaturan telah dipulihkan ke bawaan.",
        ["St_RestoreNone"] = "Berkas pengaturan tidak ditemukan — sudah dalam kondisi bawaan.",
        ["St_RepairFixed"] = "Perbaikan selesai:",
        ["St_RepairOk"] = "Tidak ada yang perlu diperbaiki — semuanya dalam kondisi baik.",
        ["St_Restart"] = "Memulai ulang aplikasi…",
        ["St_NoExe"] = "Tidak dapat menemukan berkas eksekusi aplikasi utama.",
        ["St_Error"] = "Tindakan gagal:",
        ["Btn_ExportLog"] = "Ekspor log",
        ["St_Exported"] = "Log diekspor:",
        ["St_NoLogs"] = "Tidak ada log untuk diekspor di disk.",
        ["Btn_OpenLog"] = "Buka log",
        ["St_NoLog"] = "Tidak ada log kerusakan yang ditemukan di disk.",
    };

    // ============================ pl-PL ============================
    private static readonly Dictionary<string, string> PlPL = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "Konsola zabezpieczeń SevenEndpoint nieoczekiwanie przestała działać.",
        ["Crash_Detail"] = "Szczegóły techniczne zapisano w:",
        ["Btn_Restore"] = "Przywróć wszystkie ustawienia",
        ["Btn_Repair"] = "Spróbuj naprawić",
        ["Btn_Restart"] = "Uruchom ponownie",
        ["Diag_Footer"] = "Tryb diagnostyczny",
        ["St_Restore"] = "Wszystkie ustawienia przywrócono do domyślnych.",
        ["St_RestoreNone"] = "Nie znaleziono pliku ustawień — już ustawienia fabryczne.",
        ["St_RepairFixed"] = "Naprawy zakończone:",
        ["St_RepairOk"] = "Nic nie wymagało naprawy — wszystko jest w porządku.",
        ["St_Restart"] = "Ponowne uruchamianie aplikacji…",
        ["St_NoExe"] = "Nie można odnaleźć pliku wykonywalnego głównej aplikacji.",
        ["St_Error"] = "Akcja nie powiodła się:",
        ["Btn_ExportLog"] = "Eksportuj dzienniki",
        ["St_Exported"] = "Dzienniki wyeksportowano:",
        ["St_NoLogs"] = "Brak dzienników do wyeksportowania na dysku.",
        ["Btn_OpenLog"] = "Otwórz dziennik",
        ["St_NoLog"] = "Na dysku nie znaleziono dziennika awarii.",
    };

    // ============================ tr-TR ============================
    private static readonly Dictionary<string, string> TrTR = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "SevenEndpoint güvenlik konsolu beklenmedik şekilde durdu.",
        ["Crash_Detail"] = "Teknik ayrıntılar şuraya kaydedildi:",
        ["Btn_Restore"] = "Tüm ayarları geri yükle",
        ["Btn_Repair"] = "Onarmayı dene",
        ["Btn_Restart"] = "Yeniden başlat",
        ["Diag_Footer"] = "Tanılama modu",
        ["St_Restore"] = "Tüm ayarlar varsayılan değerlere geri yüklendi.",
        ["St_RestoreNone"] = "Ayarlar dosyası bulunamadı — zaten varsayılan durumda.",
        ["St_RepairFixed"] = "Onarımlar tamamlandı:",
        ["St_RepairOk"] = "Onarım gerektiren bir şey yok — her şey sağlam.",
        ["St_Restart"] = "Uygulama yeniden başlatılıyor…",
        ["St_NoExe"] = "Ana uygulamanın yürütülebilir dosyası bulunamadı.",
        ["St_Error"] = "İşlem başarısız oldu:",
        ["Btn_ExportLog"] = "Günlükleri dışa aktar",
        ["St_Exported"] = "Günlükler dışa aktarıldı:",
        ["St_NoLogs"] = "Diskte dışa aktarılacak günlük bulunamadı.",
        ["Btn_OpenLog"] = "Günlüğü aç",
        ["St_NoLog"] = "Diskte kilit günlüğü bulunamadı.",
    };

    // ============================ ar-SA ============================
    private static readonly Dictionary<string, string> ArSA = new()
    {
        // ---- plugin system ----
        ["Btn_Plugins"] = "Plugins",
        ["Plug_Title"] = "Installed plugins",
        ["Plug_Empty"] = "No plugins installed.",
        ["Plug_On"] = "Enabled",
        ["Plug_Off"] = "Disabled",
        ["Plug_Enable"] = "Enable",
        ["Plug_Disable"] = "Disable",
        ["Plug_Delete"] = "Delete",
        ["Plug_Deleted"] = "Deleted {0}",
        ["Plug_Enabled"] = "Enabled {0}",
        ["Plug_Disabled"] = "Disabled {0}",
        ["Plug_Confirm"] = "Delete plugin \"{0}\"?",
        ["Plug_ConfirmYes"] = "Delete",
        ["Plug_ConfirmNo"] = "Cancel",
        ["Plug_Back"] = "Back",
        ["Plug_Hint"] = "If a plugin causes a crash, disable it here without restoring all settings.",
        ["Plug_KindFeature"] = "Feature",
        ["Plug_KindModification"] = "Modification",
        ["Plug_KindResource"] = "Resource",

        ["Crash_Desc"] = "توقفت وحدة تحكم الأمان SevenEndpoint عن العمل بشكل غير متوقع.",
        ["Crash_Detail"] = "تم حفظ التفاصيل التقنية في:",
        ["Btn_Restore"] = "استعادة جميع الإعدادات",
        ["Btn_Repair"] = "محاولة الإصلاح",
        ["Btn_Restart"] = "إعادة التشغيل",
        ["Diag_Footer"] = "وضع التشخيص",
        ["St_Restore"] = "تمت استعادة جميع الإعدادات إلى الوضع الافتراضي.",
        ["St_RestoreNone"] = "لم يتم العثور على ملف الإعدادات — الحالة الافتراضية أصلاً.",
        ["St_RepairFixed"] = "تمت الإصلاحات:",
        ["St_RepairOk"] = "لا شيء يحتاج إلى إصلاح — كل شيء سليم.",
        ["St_Restart"] = "جارٍ إعادة تشغيل التطبيق…",
        ["St_NoExe"] = "تعذر العثور على الملف القابل للتنفيذ للتطبيق الرئيسي.",
        ["St_Error"] = "فشل الإجراء:",
        ["Btn_ExportLog"] = "تصدير السجلات",
        ["St_Exported"] = "تم تصدير السجلات:",
        ["St_NoLogs"] = "لا توجد سجلات للتصدير على القرص.",
        ["Btn_OpenLog"] = "فتح السجل",
        ["St_NoLog"] = "لم يتم العثور على سجل أعطال على القرص.",
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new()
    {
        ["en-US"] = EnUS,
        ["en-GB"] = EnGB,
        ["zh-CN"] = ZhCN,
        ["zh-TW"] = ZhTW,
        ["ja-JP"] = JaJP,
        ["ru-RU"] = RuRU,
        ["es-ES"] = EsES,
        ["ko-KR"] = KoKR,
        ["fr-FR"] = FrFR,
        ["de-DE"] = DeDE,
        ["it-IT"] = ItIT,
        ["pt-BR"] = PtBR,
        ["vi-VN"] = ViVN,
        ["th-TH"] = ThTH,
        ["id-ID"] = IdID,
        ["pl-PL"] = PlPL,
        ["tr-TR"] = TrTR,
        ["ar-SA"] = ArSA,
    };
}
