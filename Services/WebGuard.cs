using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Site blocking that works without a proxy driver or a filter service: blocked
/// hosts are pointed at the loopback address, and a tiny HTTP server on port 80
/// answers with a warning page instead of the site.
/// <para>
/// Why loopback: the hosts file is the one interception point every Windows
/// install already honours, it needs no kernel component, and it can be undone
/// completely. The price is that only plain HTTP gets the page — an HTTPS site
/// fails its certificate check long before any content can be replaced, and the
/// browser shows its own error. The UI says so rather than pretending.
/// </para>
/// </summary>
public static class WebGuard
{
    private const string BeginMarker = "# >>> SevenEndpoint Web Guard >>>";
    private const string EndMarker = "# <<< SevenEndpoint Web Guard <<<";

    /// <summary>Port 80 is not negotiable: a hosts entry maps a name to an
    /// address, not to a port, so the page has to answer where the browser is
    /// already knocking.</summary>
    private const int Port = 80;

    private static readonly object Gate = new();

    private static TcpListener? _listener;
    private static CancellationTokenSource? _cancel;

    // ===================== state =====================

    private sealed class Store
    {
        public bool Enabled { get; set; }
        public List<string> Block { get; set; } = new();
        public List<string> Allow { get; set; } = new();
    }

    private static Store _store = new();
    private static bool _loaded;

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "webguard.json");

    private static Store State
    {
        get
        {
            lock (Gate)
            {
                if (_loaded) return _store;
                try
                {
                    if (File.Exists(StorePath))
                        _store = JsonSerializer.Deserialize<Store>(File.ReadAllText(StorePath)) ?? new Store();
                }
                catch (Exception ex)
                {
                    App.DevLog("webguard: settings unreadable — " + ex.Message);
                    _store = new Store();
                }
                _loaded = true;
                return _store;
            }
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(State,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            App.DevLog("webguard: save failed — " + ex.Message);
        }
    }

    public static bool Enabled => State.Enabled;

    public static IReadOnlyList<string> Blocklist => State.Block.ToArray();

    public static IReadOnlyList<string> Allowlist => State.Allow.ToArray();

    /// <summary>
    /// What actually goes into the hosts file: every domain of the enabled
    /// categories, plus the user's own entries, minus the allowlist. The
    /// allowlist wins over both — that is the whole point of having one.
    /// </summary>
    public static HashSet<string> EffectiveBlocklist()
    {
        var allowed = new HashSet<string>(State.Allow.ToArray(), StringComparer.OrdinalIgnoreCase);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var host in WebGuardRules.EnabledDomains())
        {
            if (!allowed.Contains(host)) set.Add(host);
        }

        foreach (var host in State.Block.ToArray())
        {
            if (!allowed.Contains(host)) set.Add(host);
        }

        return set;
    }

    /// <summary>Row count the page shows next to the master switch.</summary>
    public static int BlockedCount => EffectiveBlocklist().Count;

    public static bool Serving { get; private set; }

    /// <summary>True when the hosts file actually carries our block. Reading it
    /// needs no rights, so the page can tell a real "on" from a flag left on by
    /// a run where the elevated write never landed.</summary>
    public static bool HostsHasBlock()
    {
        try
        {
            using var stream = new FileStream(HostsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Contains(BeginMarker, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Clears the flag without touching the hosts file. Used to heal a
    /// state where the switch says on but no block was ever written.</summary>
    public static void ResetEnabled()
    {
        lock (Gate)
        {
            State.Enabled = false;
            Save();
        }
    }

    // ===================== list editing =====================

    /// <summary>
    /// Normalises user input to a bare host: strips the scheme, the path, the
    /// port and a leading "www.". Returns "" for anything that is not a host.
    /// </summary>
    public static string Normalize(string input) => Normalize(input, keepWww: false);

    /// <summary>
    /// Same cleanup, but able to keep the "www." label. A hosts file matches the
    /// exact name, so folding www.example.com into example.com both loses a real
    /// host and stops blocking the site people actually type: feed parsing must
    /// keep it, only typed input gets the convenience of stripping it.
    /// </summary>
    public static string Normalize(string input, bool keepWww)
    {
        var text = (input ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0) return "";

        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) text = text.Substring(scheme + 3);

        var slash = text.IndexOfAny(new[] { '/', '?', '#' });
        if (slash >= 0) text = text.Substring(0, slash);

        var colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(']') < 0) text = text.Substring(0, colon);

        if (!keepWww && text.StartsWith("www.", StringComparison.Ordinal)) text = text.Substring(4);
        if (text.StartsWith(".", StringComparison.Ordinal)) text = text.Substring(1);

        // A host has to have a dot and no spaces: "localhost" is not a site the
        // user means to block, and a typo must not end up in the hosts file.
        if (text.Length < 4 || text.IndexOf(' ') >= 0 || !text.Contains('.')) return "";
        return text;
    }

    public static void AddBlocked(string input)
    {
        var host = Normalize(input);
        if (host.Length == 0) return;

        lock (Gate)
        {
            State.Allow.RemoveAll(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
            if (!State.Block.Any(h => h.Equals(host, StringComparison.OrdinalIgnoreCase)))
            {
                State.Block.Add(host);
            }

            Save();
        }
    }

    public static void AddAllowed(string input)
    {
        var host = Normalize(input);
        if (host.Length == 0) return;

        lock (Gate)
        {
            State.Block.RemoveAll(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
            if (!State.Allow.Any(h => h.Equals(host, StringComparison.OrdinalIgnoreCase)))
            {
                State.Allow.Add(host);
            }

            Save();
        }
    }

    public static void Remove(string host, bool fromAllow)
    {
        lock (Gate)
        {
            if (fromAllow) State.Allow.RemoveAll(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
            else State.Block.RemoveAll(h => h.Equals(host, StringComparison.OrdinalIgnoreCase));
            Save();
        }
    }

    /// <summary>Imports a plain list, one host per line, ignoring # comments.</summary>
    public static int Import(string text, bool asAllow)
    {
        var added = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

            var host = Normalize(line);
            if (host.Length == 0) continue;

            if (asAllow) AddAllowed(host); else AddBlocked(host);
            added++;
        }

        return added;
    }

    // ===================== apply =====================

    /// <summary>
    /// Writes the hosts block and starts or stops the responder to match
    /// <see cref="Enabled"/>. Returns null on success, or what went wrong.
    /// <para>
    /// Runs on the thread pool on purpose: merging a quarter of a million names
    /// and handing a 7 MB file to the elevated worker takes seconds, and the
    /// worker itself is waited for synchronously — on the UI thread that is a
    /// frozen window with no progress, i.e. exactly what "the app hung" means.
    /// </para>
    /// </summary>
    public static Task<string?> ApplyAsync(bool enabled) => Task.Run(() => ApplyCoreAsync(enabled));

    private static async Task<string?> ApplyCoreAsync(bool enabled)
    {
        bool previous;
        lock (Gate)
        {
            previous = State.Enabled;
            State.Enabled = enabled;
            Save();
        }

        var error = await WriteHostsAsync();
        if (error is not null)
        {
            // A declined UAC prompt used to leave the flag on while nothing was
            // written, so the page claimed 已拦截 while the machine was not.
            lock (Gate)
            {
                State.Enabled = previous;
                Save();
            }

            return error;
        }

        // The hosts file is only half the change: a name that was resolved a
        // minute ago keeps answering from cache, so the block looks broken.
        DnsCache.Flush();

        if (enabled)
        {
            StartServer();

            // A blocked site that resolves to loopback and finds nobody listening
            // looks exactly like "the feature does nothing", so a refused bind is
            // reported instead of being swallowed into the log.
            if (!Serving)
            {
                // Roll the flag and hosts back: otherwise the UI claims the
                // block is on while port 80 belongs to another process.
                lock (Gate) { State.Enabled = false; Save(); }
                DnsCache.Flush();
                _ = await WriteHostsAsync();
                return Localization.T("Web_FailedPort");
            }
        }
        else
        {
            StopServer();
        }

        return null;
    }

    private static async Task<string?> WriteHostsAsync()
    {
        string content;
        try
        {
            using var stream = new FileStream(HostsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            content = await reader.ReadToEndAsync();
        }
        catch (Exception ex)
        {
            // A failed read must never fall through to a write: that would
            // replace the user's hosts file with only our block.
            App.DevLog("webguard: hosts unreadable, abort — " + ex.Message);
            return "hosts unreadable: " + ex.Message;
        }

        var stripped = StripBlock(content);
        var next = stripped.TrimEnd('\r', '\n');

        var blocked = EffectiveBlocklist();

        // Nothing to do, so nothing to ask permission for: switching a category
        // while the guard is off must not raise a UAC prompt for a no-op write.
        var hasBlock = content.Contains(BeginMarker, StringComparison.Ordinal);
        if (!State.Enabled && !hasBlock) return null;
        if (State.Enabled && blocked.Count == 0 && !hasBlock) return null;

        if (State.Enabled && blocked.Count > 0)
        {
            var body = new StringBuilder();
            body.Append('\n').Append(BeginMarker).Append('\n');
            body.Append("# ").Append(blocked.Count).Append(" domains\n");

            // Category lists already ship both the bare host and the www.
            // variant, so only the hand-typed entries need the extra line.
            var own = new HashSet<string>(State.Block, StringComparer.OrdinalIgnoreCase);
            foreach (var host in blocked)
            {
                body.Append("127.0.0.1 ").Append(host).Append('\n');
                if (own.Contains(host) && !host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                {
                    body.Append("127.0.0.1 www.").Append(host).Append('\n');
                }
            }

            body.Append(EndMarker).Append('\n');
            next += body;
        }

        next += "\n";
        if (next == content) return null;

        return await Task.Run(() => Elevation.Run("hosts", new { Content = next }));
    }

    private static string StripBlock(string content)
    {
        var begin = content.IndexOf(BeginMarker, StringComparison.Ordinal);
        if (begin < 0) return content;

        var end = content.IndexOf(EndMarker, StringComparison.Ordinal);
        if (end < 0) return content;

        end += EndMarker.Length;
        while (end < content.Length && (content[end] == '\r' || content[end] == '\n')) end++;

        return content.Substring(0, begin).TrimEnd('\r', '\n') + "\n" + content.Substring(end);
    }

    private static string HostsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    // ===================== responder =====================

    /// <summary>
    /// Test hook: bring the responder up without touching the hosts file, so the
    /// warning page can be fetched over plain HTTP while the app runs unelevated.
    /// </summary>
    public static void StartForProbe()
    {
        lock (Gate) { State.Enabled = true; }
        StartServer();
    }

    private static void StartServer()
    {
        if (Serving) return;

        try
        {
            var listener = new TcpListener(IPAddress.Loopback, Port);
            listener.Start(64);
            _listener = listener;
            _cancel = new CancellationTokenSource();
            Serving = true;

            var token = _cancel.Token;
            _ = Task.Run(() => AcceptLoop(listener, token), token);
            App.DevLog("webguard: warning page listening on 127.0.0.1:" + Port);
        }
        catch (Exception ex)
        {
            Serving = false;
            App.DevLog("webguard: cannot listen on port 80 — " + ex.Message);
        }
    }

    private static void StopServer()
    {
        Serving = false;

        try { _cancel?.Cancel(); } catch (Exception ex) { App.DevLog("webguard: cancel failed — " + ex.Message); }
        try { _listener?.Stop(); } catch { }

        _listener = null;
        _cancel = null;
    }

    private static async Task AcceptLoop(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch (Exception ex)
            {
                // Cancellation is the normal shutdown path; anything else is
                // a real listener fault — drop Serving so the UI stops claiming
                // the filter is running when the port is actually dead.
                if (token.IsCancellationRequested) return;
                App.DevLog("webguard: accept loop died — " + ex.Message);
                Serving = false;
                return;
            }

            _ = Task.Run(() => Handle(client), token);
        }
    }

    private static async Task Handle(TcpClient client)
    {
        try
        {
            using var _ = client;
            using var stream = client.GetStream();
            stream.ReadTimeout = 4000;
            stream.WriteTimeout = 4000;

            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer);
            if (read <= 0) return;

            var request = Encoding.ASCII.GetString(buffer, 0, read);
            var line = request.Split('\n')[0];
            var target = "/";

            var firstSpace = line.IndexOf(' ');
            if (firstSpace > 0)
            {
                var secondSpace = line.IndexOf(' ', firstSpace + 1);
                target = secondSpace > firstSpace
                    ? line.Substring(firstSpace + 1, secondSpace - firstSpace - 1)
                    : line.Substring(firstSpace + 1);
            }

            string body;
            var status = "200 OK";

            if (target.StartsWith("/allow", StringComparison.OrdinalIgnoreCase))
            {
                var host = QueryValue(target, "d");
                if (host.Length > 0)
                {
                    AddAllowed(host);
                    await WriteHostsAsync();
                    App.DevLog("webguard: user whitelisted " + host);
                }

                body = ConfirmPage(host);
            }
            else if (target.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase))
            {
                status = "204 No Content";
                body = "";
            }
            else
            {
                var host = HostFromRequest(request);
                body = WarningPage(host);
            }

            var payload = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                $"Content-Length: {payload.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n");

            await stream.WriteAsync(header);
            if (payload.Length > 0) await stream.WriteAsync(payload);
            await stream.FlushAsync();
        }
        catch
        {
            // A browser that hangs up mid-response is normal traffic here.
        }
    }

    private static string HostFromRequest(string request)
    {
        foreach (var line in request.Split('\n'))
        {
            if (!line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) continue;

            var value = line.Substring(5).Trim();
            var colon = value.IndexOf(':');
            return colon > 0 ? value.Substring(0, colon) : value;
        }

        return "";
    }

    private static string QueryValue(string target, string key)
    {
        var mark = target.IndexOf('?');
        if (mark < 0) return "";

        foreach (var pair in target.Substring(mark + 1).Split('&'))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (!pair.Substring(0, eq).Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

            return Normalize(Uri.UnescapeDataString(pair.Substring(eq + 1)));
        }

        return "";
    }

    // ===================== pages =====================

    private sealed record Copy(string Title, string Lead, string Line, string Allow, string Done);

    /// <summary>Wording per language, picked from the console's own language so
    /// the page a child sees matches the app the parent configured.</summary>
    private static readonly Dictionary<string, Copy> Text = new()
    {
        ["zh-CN"] = new("已拦截", "这个网站被安全策略拦截了。", "此页面由 SevenEndpoint 安全控制台提供。",
            "如果你认为这是个错误，那就把这个网站加进白名单", "已加入白名单，返回刚才的网站即可。"),
        ["zh-TW"] = new("已攔截", "這個網站被安全策略攔截了。", "此頁面由 SevenEndpoint 安全主控台提供。",
            "如果你認為這是個錯誤，那就把這個網站加入白名單", "已加入白名單，返回剛才的網站即可。"),
        ["en-US"] = new("Blocked", "This site was blocked by a security policy.",
            "Served by the SevenEndpoint security console.",
            "If you believe this is a mistake, add this site to the allowlist",
            "Added to the allowlist. Go back to the site."),
        ["ja-JP"] = new("ブロックされました", "このサイトはセキュリティポリシーによりブロックされました。",
            "このページは SevenEndpoint セキュリティコンソールが表示しています。",
            "誤りだと思われる場合は、このサイトを許可リストに追加してください",
            "許可リストに追加しました。元のサイトに戻ってください。"),
        ["ru-RU"] = new("Заблокировано", "Этот сайт заблокирован политикой безопасности.",
            "Страницу показывает консоль безопасности SevenEndpoint.",
            "Если это ошибка, добавьте сайт в список разрешённых",
            "Сайт добавлен в список разрешённых. Вернитесь на него."),
        ["es-ES"] = new("Bloqueado", "Este sitio ha sido bloqueado por una política de seguridad.",
            "Página servida por la consola de seguridad SevenEndpoint.",
            "Si crees que es un error, añade este sitio a la lista de permitidos",
            "Añadido a la lista de permitidos. Vuelve al sitio."),
        ["de-DE"] = new("Blockiert", "Diese Website wurde durch eine Sicherheitsrichtlinie blockiert.",
            "Bereitgestellt von der SevenEndpoint-Sicherheitskonsole.",
            "Wenn das ein Fehler ist, füge diese Website zur Ausnahmeliste hinzu",
            "Zur Ausnahmeliste hinzugefügt. Kehre zur Website zurück."),
        ["fr-FR"] = new("Bloqué", "Ce site a été bloqué par une stratégie de sécurité.",
            "Page fournie par la console de sécurité SevenEndpoint.",
            "Si vous pensez qu'il s'agit d'une erreur, ajoutez ce site à la liste autorisée",
            "Ajouté à la liste autorisée. Revenez au site."),
    };

    private static Copy Copy_ => Text.TryGetValue(Localization.Current, out var copy)
        ? copy
        : Text["en-US"];

    private static string WarningPage(string host)
    {
        var t = Copy_;
        var safeHost = WebUtility.HtmlEncode(host.Length == 0 ? "—" : host);
        var allowHref = "/allow?d=" + Uri.EscapeDataString(host);

        return $@"<!doctype html>
<html lang=""{Localization.Current}""><head><meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>{t.Title} · SevenEndpoint</title>
<style>
  html,body{{height:100%;margin:0}}
  body{{background:#B3121C;color:#fff;
        font-family:""Segoe UI Variable Display"",""Segoe UI"",system-ui,sans-serif;
        display:flex;align-items:center;justify-content:flex-end}}
  main{{text-align:right;padding:0 9vw 0 6vw;max-width:760px}}
  .mark{{width:96px;height:96px;margin-left:auto;display:block}}
  h1{{font-size:clamp(38px,6vw,68px);font-weight:600;letter-spacing:.01em;margin:18px 0 6px}}
  .lead{{font-size:clamp(15px,1.6vw,20px);opacity:.94;margin:0 0 4px}}
  .host{{font-family:Consolas,""Cascadia Mono"",monospace;font-size:clamp(13px,1.4vw,17px);
         opacity:.85;margin:14px 0 0;word-break:break-all}}
  .rule{{height:1px;background:rgba(255,255,255,.28);margin:26px 0 18px}}
  .foot{{font-size:13px;opacity:.72;margin:0 0 14px}}
  a{{color:#fff;font-size:15px;text-decoration:underline;text-underline-offset:3px;
     text-decoration-thickness:1px}}
  a:hover{{opacity:.85}}
</style></head>
<body><main>
  <svg class=""mark"" viewBox=""0 0 24 24"" fill=""none"" stroke=""#fff"" stroke-width=""1.4""
       stroke-linecap=""round"" stroke-linejoin=""round"">
    <path d=""M12 3 2.6 20h18.8z""></path>
    <path d=""M12 9v5""></path><path d=""M12 17.2v.1""></path>
  </svg>
  <h1>{t.Title}</h1>
  <p class=""lead"">{t.Lead}</p>
  <p class=""host"">{safeHost}</p>
  <div class=""rule""></div>
  <p class=""foot"">{t.Line}</p>
  <a href=""{allowHref}"">{t.Allow}</a>
</main></body></html>";
    }

    private static string ConfirmPage(string host)
    {
        var t = Copy_;
        var safeHost = WebUtility.HtmlEncode(host.Length == 0 ? "—" : host);

        return $@"<!doctype html>
<html lang=""{Localization.Current}""><head><meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>SevenEndpoint</title>
<style>
  html,body{{height:100%;margin:0}}
  body{{background:#101215;color:#f3f3f3;display:flex;align-items:center;
        justify-content:center;font-family:""Segoe UI Variable Display"",""Segoe UI"",system-ui,sans-serif}}
  main{{text-align:right;padding:0 9vw;max-width:720px}}
  h1{{font-size:clamp(28px,4vw,44px);font-weight:600;margin:0 0 12px}}
  .host{{font-family:Consolas,""Cascadia Mono"",monospace;opacity:.8;word-break:break-all}}
</style></head>
<body><main><h1>{t.Done}</h1><p class=""host"">{safeHost}</p></main></body></html>";
    }
}
