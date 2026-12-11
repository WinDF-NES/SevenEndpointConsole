using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The one action engine every plugin surface routes through. A plugin
/// declares <c>"kind"</c> strings — "open:scan", "run:...", "set-theme:Dark",
/// "clean-now" — and this class executes them, wherever the declaration came
/// from: a feature page, a dashboard widget, an injected XAML card, or the
/// Bridge HTTP endpoint (ClassIsland / scripts on the same machine).
/// <para>
/// Previously this lived as instance code inside PluginPage; widgets and the
/// Bridge needed it too, so it moved here. The UI-thread contract stays: an
/// action that touches the shell (navigation, theme) must be invoked on the
/// DispatcherQueue thread — PluginPage and widgets always are, and
/// PluginBridge enqueues before calling in.
/// </para>
/// </summary>
public static class PluginActions
{
    /// <summary>Runs one action. The optional status TextBlock receives a
    /// one-line result, exactly like the old page bottom bar did. Returns true
    /// when the action was recognised and executed.</summary>
    public static async System.Threading.Tasks.Task<bool> RunAsync(
        string? kind, string? pluginId, TextBlock? status = null)
    {
        var body = kind ?? "";
        if (body.Length == 0) return false;

        void Say(string text)
        {
            if (status is not null) status.Text = text;
        }

        // "open:<tag>" jumps to any host page by its navigation tag (scan,
        // quarantine, plugins, store, …) and "open-plugin:<id>" opens another
        // installed feature plugin's page. Unknown tags are refused silently:
        // a typo in a plugin must not crash the shell.
        if (body.StartsWith("open:", StringComparison.OrdinalIgnoreCase))
        {
            var tag = body["open:".Length..].Trim();
            if (tag.Length > 0) MainWindow.Shell?.OpenTag(tag);
            return true;
        }
        if (body.StartsWith("open-plugin:", StringComparison.OrdinalIgnoreCase))
        {
            var target = body["open-plugin:".Length..].Trim();
            if (PluginRuntime.Find(target) is { Enabled: true } p && p.Kind == PluginKind.Feature)
                MainWindow.Shell?.OpenTag("plugin:" + p.Id);
            return true;
        }

        // "open-url:<address>" launches an external link in the user's browser.
        if (body.StartsWith("open-url:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = body["open-url:".Length..].Trim();
            if (Uri.TryCreate(raw, UriKind.Absolute, out var link)
                && link.Scheme is "http" or "https")
            {
                try { await Windows.System.Launcher.LaunchUriAsync(link); }
                catch (Exception) { }
            }
            return true;
        }

        // "set-theme:<Follow|Light|Dark>" and "set-backdrop:<Mica|MicaAlt|
        // Acrylic|None>" let a declarative page offer one-click appearance
        // switches. Both go through the same Set* paths the Settings page
        // uses, so the choice persists and repaints live.
        if (body.StartsWith("set-theme:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = body["set-theme:".Length..].Trim();
            if (Enum.TryParse<ThemeMode>(raw, true, out var mode) && mode != AppSettings.Theme)
            {
                AppSettings.SetTheme(mode);
                MainWindow.Shell?.ApplyThemeMode(AppSettings.Theme);
                Say(Localization.T("Plug_Applied") + ": " + mode);
            }
            return true;
        }
        if (body.StartsWith("set-backdrop:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = body["set-backdrop:".Length..].Trim();
            if (Enum.TryParse<BackdropKind>(raw, true, out var kindValue) && kindValue != AppSettings.Backdrop)
            {
                AppSettings.SetBackdrop(kindValue);
                MainWindow.Shell?.ApplyBackdrop(AppSettings.Backdrop);
                Say(Localization.T("Plug_Applied") + ": " + kindValue);
            }
            return true;
        }

        // "copy:<text-or-bind>" resolves like a row value (bind keys pull live
        // data) and drops the result on the clipboard.
        if (body.StartsWith("copy:", StringComparison.OrdinalIgnoreCase))
        {
            var text = ResolveValue(body["copy:".Length..].Trim(), status);
            if (text.Length > 0)
            {
                try
                {
                    var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    package.SetText(text);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                    Say(Localization.T("Plug_Copied") + ": " + text);
                }
                catch (Exception) { Say(Localization.T("Plug_InstallFail")); }
            }
            return true;
        }

        // "run:<command>" starts an arbitrary process. This is the full-power
        // lever: a plugin page can drive anything on the machine — open an
        // app, run a script, call a tool. The command is "exe [args]" with a
        // single space separating the two; shell execution rules apply.
        if (body.StartsWith("run:", StringComparison.OrdinalIgnoreCase))
        {
            var command = body["run:".Length..].Trim();
            if (command.Length > 0)
            {
                try
                {
                    var space = command.IndexOf(' ');
                    var file = space > 0 ? command[..space] : command;
                    var arguments = space > 0 ? command[(space + 1)..] : "";
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(file, arguments)
                        {
                            UseShellExecute = true,
                        });
                    Say(Localization.T("Plug_Applied") + ": " + file);
                }
                catch (Exception) { Say(Localization.T("Plug_InstallFail")); }
            }
            return true;
        }

        // "set-accent:<#RRGGBB>" — one-click accent from a plugin surface,
        // through the same Set* path the accent picker uses.
        if (body.StartsWith("set-accent:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = body["set-accent:".Length..].Trim();
            try
            {
                AppSettings.SetAccent(raw);
                AccentPalette.Apply(AppSettings.Accent);
                Say(Localization.T("Plug_Applied") + ": " + AppSettings.Accent);
            }
            catch (Exception) { Say(Localization.T("Plug_InstallFail")); }
            return true;
        }

        // "set-language:<id>" — switch the whole shell language.
        if (body.StartsWith("set-language:", StringComparison.OrdinalIgnoreCase))
        {
            var id = body["set-language:".Length..].Trim();
            if (Localization.IsKnownLanguage(id))
            {
                AppSettings.SetLanguage(id);
                Localization.SetLanguage(id);
                Say(Localization.T("Plug_Applied") + ": " + id);
            }
            else
            {
                Say(Localization.T("Plug_InstallFail"));
            }
            return true;
        }

        // "set:<key>=<value>" — one generic setter for any knob the host knows
        // how to apply. Unknown keys land in the flag table as booleans.
        if (body.StartsWith("set:", StringComparison.OrdinalIgnoreCase))
        {
            var kv = body["set:".Length..];
            var eq = kv.IndexOf('=');
            if (eq > 0) ApplySetting(kv[..eq].Trim(), kv[(eq + 1)..].Trim(), status);
            return true;
        }

        // "notify:<title>|<body>" — push a local notification into the console
        // feed from any surface (page, widget, XAML card, Bridge). The body is
        // optional; a missing title falls back to the plugin name.
        if (body.StartsWith("notify:", StringComparison.OrdinalIgnoreCase))
        {
            var text = body["notify:".Length..].Trim();
            var bar = text.IndexOf('|');
            var title = bar > 0 ? text[..bar].Trim() : text;
            var msg = bar > 0 ? text[(bar + 1)..].Trim() : "";
            if (title.Length == 0) title = PluginRuntime.Find(pluginId)?.Name ?? "SevenEndpoint";
            PluginNotifier.Push(title, msg, pluginId ?? "plugin");
            Say(Localization.T("Plug_Applied"));
            return true;
        }

        // "test-notify:<title>|<body>" — debug path for the ClassIsland link:
        // queues a payload on the Bridge snapshot (ClassIsland's provider
        // polls /api/status and pops it as a notification), and echoes a
        // local console notification so the sender sees immediate feedback.
        if (body.StartsWith("test-notify:", StringComparison.OrdinalIgnoreCase))
        {
            var text = body["test-notify:".Length..].Trim();
            var bar = text.IndexOf('|');
            var title = bar > 0 ? text[..bar].Trim() : text;
            var msg = bar > 0 ? text[(bar + 1)..].Trim() : "";
            var pushed = PluginBridge.PushTestNotification(title, msg);
            PluginNotifier.Push(title.Length == 0 ? "测试通知" : title,
                string.IsNullOrEmpty(msg) ? "已推送到 Bridge（等待 ClassIsland 轮询）" : msg,
                pluginId ?? "plugin");
            Say($"已推送测试通知 #{pushed.Id} —— 若 ClassIsland 已装端插件并开启 Bridge，将弹出提醒");
            return true;
        }

        // "clean-now" — run the junk-cleanup pass synchronously in the
        // background and report the freed size. This is the same engine the
        // Cleanup page drives (default-selected categories only); it is the
        // lever behind one-click "clean garbage" widgets.
        if (body.Equals("clean-now", StringComparison.OrdinalIgnoreCase))
        {
            Say(Localization.T("Plug_CleanRunning"));
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                var freed = AutoCleanService.RunNow(writeStamp: false);
                MainWindow.Shell?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (freed > 0)
                    {
                        PluginNotifier.Push(
                            Localization.T("Plug_AutoCleanTitle"),
                            string.Format(CultureInfo.CurrentCulture,
                                Localization.T("Plug_AutoCleanBody"), SystemLoad.Format(freed)),
                            pluginId ?? "plugin");
                    }
                    if (status is not null)
                        status.Text = freed > 0
                            ? string.Format(CultureInfo.CurrentCulture,
                                Localization.T("Plug_AutoCleanBody"), SystemLoad.Format(freed))
                            : Localization.T("Plug_AutoCleanNone");
                });
            });
            return true;
        }

        // "boost-now" — trim working sets + empty standby-ish pass via the
        // same PerformanceTools the Boost page uses.
        if (body.Equals("boost-now", StringComparison.OrdinalIgnoreCase))
        {
            Say(Localization.T("Plug_Applied"));
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var result = PerformanceTools.TrimWorkingSets();
                    MainWindow.Shell?.DispatcherQueue.TryEnqueue(() =>
                    {
                        var summary = result.Message.Length > 0 ? result.Message : result.Ok ? "ok" : "—";
                        if (status is not null) status.Text = summary;
                        PluginNotifier.Push(Localization.T("Plug_BoostTitle"),
                            summary, pluginId ?? "plugin");
                    });
                }
                catch (Exception) { }
            });
            return true;
        }

        // "export-csv:<plugin-id?>" — dump the calling plugin's page rows
        // (or another plugin's) to a CSV next to the store root.
        if (body.StartsWith("export-csv", StringComparison.OrdinalIgnoreCase))
        {
            var id = body.Length > "export-csv".Length
                ? body["export-csv:".Length..].Trim()
                : pluginId;
            var model = PluginRuntime.PageModel(id);
            if (model is null) { Say(Localization.T("Plug_InstallFail")); return true; }
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("section,label,value,hint");
                foreach (var section in model.Sections)
                    foreach (var row in section.Rows)
                    {
                        var value = row.Bind.Length > 0 ? PluginBindings.Raw(row.Bind, status?.ActualTheme == ElementTheme.Dark) ?? row.Value : row.Value;
                        sb.AppendLine(string.Join(",",
                            Csv(section.Title), Csv(row.Label), Csv(value), Csv(row.Hint)));
                    }
                var dir = Path.GetDirectoryName(PluginStore.RootDir) ?? PluginStore.RootDir;
                var file = Path.Combine(dir, "plugin-report-" + id + ".csv");
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                Say(Localization.T("Plug_Exported") + ": " + file);
            }
            catch (Exception) { Say(Localization.T("Plug_InstallFail")); }
            return true;
        }

        // "homepage" — open the plugin's own homepage.
        if (body.Equals("homepage", StringComparison.OrdinalIgnoreCase))
        {
            var manifest = PluginRuntime.Find(pluginId);
            if (manifest is not null && Uri.TryCreate(manifest.Homepage, UriKind.Absolute, out var uri))
            {
                try { await Windows.System.Launcher.LaunchUriAsync(uri); }
                catch (Exception) { }
            }
            return true;
        }

        return false;
    }

    /// <summary>Resolves a value string through the bind surface; plain text
    /// passes through. Used by "copy:" and any widget text that wants live data.</summary>
    public static string ResolveValue(string key, TextBlock? status)
    {
        var value = PluginBindings.Raw(key, status?.ActualTheme == ElementTheme.Dark);
        return value ?? key;
    }

    /// <summary>The shared routing behind "set:<key>=<value>". Every branch
    /// goes through the same Set* path the Settings page uses, so choices
    /// persist and repaint live; "flag:<key>" writes the boolean flag table.</summary>
    public static void ApplySetting(string key, string value, TextBlock? status)
    {
        if (key.Length == 0) return;
        void Say(string text) { if (status is not null) status.Text = text; }
        try
        {
            switch (key.ToLowerInvariant())
            {
                case "theme":
                    if (Enum.TryParse<ThemeMode>(value, true, out var mode))
                    {
                        AppSettings.SetTheme(mode);
                        MainWindow.Shell?.ApplyThemeMode(AppSettings.Theme);
                        Say(Localization.T("Plug_Applied") + ": " + mode);
                    }
                    break;

                case "backdrop":
                    if (Enum.TryParse<BackdropKind>(value, true, out var kindValue))
                    {
                        AppSettings.SetBackdrop(kindValue);
                        MainWindow.Shell?.ApplyBackdrop(AppSettings.Backdrop);
                        Say(Localization.T("Plug_Applied") + ": " + kindValue);
                    }
                    break;

                case "accent":
                    AppSettings.SetAccent(value);
                    AccentPalette.Apply(AppSettings.Accent);
                    Say(Localization.T("Plug_Applied") + ": " + AppSettings.Accent);
                    break;

                case "language":
                    if (Localization.IsKnownLanguage(value))
                    {
                        AppSettings.SetLanguage(value);
                        Localization.SetLanguage(value);
                        Say(Localization.T("Plug_Applied") + ": " + value);
                    }
                    break;

                case "pollrate":
                    if (Enum.TryParse<PollRate>(value, true, out var rate))
                    {
                        AppSettings.SetPoll(rate);
                        MainWindow.Shell?.ApplyPollInterval();
                        Say(Localization.T("Plug_Applied") + ": " + rate);
                    }
                    break;

                default:
                    if (key.StartsWith("flag:", StringComparison.OrdinalIgnoreCase))
                    {
                        key = key["flag:".Length..].Trim();
                    }
                    if (bool.TryParse(value, out var flagValue))
                    {
                        AppSettings.SetFlag(key, flagValue);
                        // "bridge" is special: an explicit close must stick even
                        // though an enabled link plugin is itself an opt-in. Keep
                        // the inverse in bridge_optout so PluginBridge.Enabled
                        // honours the user's last decision either way.
                        if (string.Equals(key, "bridge", StringComparison.OrdinalIgnoreCase))
                            AppSettings.SetFlag("bridge_optout", !flagValue);
                        Say(Localization.T("Plug_Applied") + ": " + key + "=" + flagValue);
                        PluginRuntime.Refresh(invalidateRules: false);
                        MainWindow.Shell?.ApplyPluginOverlays();
                    }
                    else
                    {
                        // Non-boolean knobs (autoCleanHours, bridgePort, any
                        // future plugin-defined value) persist in the prefs
                        // store instead of vanishing on the next launch.
                        PluginPreferences.Set(key, value);
                        Say(Localization.T("Plug_Applied") + ": " + key + "=" + value);
                        if (string.Equals(key, "bridgePort", StringComparison.OrdinalIgnoreCase))
                        {
                            try { PluginBridge.Restart(); }
                            catch (Exception) { }
                        }
                    }
                    break;
            }
        }
        catch (Exception) { Say(Localization.T("Plug_InstallFail")); }
    }

    private static string Csv(string value)
        => "\"" + value.Replace("\"", "\"\"") + "\"";
}
