using System.Diagnostics;
using System.Drawing;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Live-screen transport for the fleet console, in the shape the v1.3 service
/// documents (REMOTE-STREAM-H264.md):
///
///   heartbeat { view, stream } ──► capture → H.264 encode → WebSocket binary
///   (one Annex-B access unit per message) → server caches the last GOP →
///   browser decodes with WebCodecs.
///
/// H.264 costs ~1.5–3 Mbps at 1080p instead of 24–64 Mbps of JPEG frames, and
/// only runs while a viewer is attached (the heartbeat's view flag).
///
/// Timing pipeline: capture on the calling thread, encode on the same thread,
/// await the socket send before capturing the next frame. If encoding or the
/// network falls behind we simply skip a frame — never queue — so latency stays
/// flat instead of growing.
///
/// Fallback ladder: no H.264 encoder MFT (or an older server without /push/) →
/// the v1.3 JPEG frame upload, which every server still accepts.
/// </summary>
public static class FleetStream
{
    private static readonly object Gate = new();
    private static volatile bool _viewerAttached;
    private static volatile bool _allowView = true;
    private static volatile bool _running;
    private static volatile FleetClient.StreamConfig _cfg = FleetClient.StreamConfig.Default;
    private static bool _jpegPreferred;

    /// <summary>Called from the policy tick with the heartbeat's view flag and
    /// stream config. Idempotent: extra calls just refresh the config.</summary>
    public static void SetView(bool viewerAttached, bool allowView, FleetClient.StreamConfig? cfg)
    {
        _allowView = allowView;
        if (cfg is not null) _cfg = cfg;
        _viewerAttached = viewerAttached && allowView;

        if (_viewerAttached)
        {
            lock (Gate)
            {
                if (_running) return;
                _running = true;
            }
            _ = Task.Run(SessionLoop);
            App.DevLog("fleet.stream: session started (" + _cfg + ")");
        }
    }

    private static async Task SessionLoop()
    {
        try
        {
            while (_viewerAttached)
            {
                try
                {
                    if (_jpegPreferred || !H264Encoder.IsAvailable())
                        await JpegLoop();
                    else
                        await H264Loop();
                }
                catch (Exception ex)
                {
                    App.DevLog("fleet.stream.EX: " + ex.GetType().Name + ": " + ex.Message);
                }
                if (!_viewerAttached) break;
                await Task.Delay(1000);   // reconnect: the doc asks for ~1s
            }
        }
        finally
        {
            lock (Gate) _running = false;
            _viewerAttached = false;
            App.DevLog("fleet.stream: session ended");
        }
    }

    private static (int w, int h) TargetSize(Rectangle screen, FleetClient.StreamConfig cfg)
    {
        double scale = Math.Min(1.0, Math.Min((double)cfg.maxW / screen.Width, (double)cfg.maxH / screen.Height));
        int w = (int)Math.Round(screen.Width * scale);
        int h = (int)Math.Round(screen.Height * scale);
        return (Math.Max(2, w & ~1), Math.Max(2, h & ~1));
    }

    // ---- H.264 over WebSocket ---------------------------------------------
    private static async Task H264Loop()
    {
        var uri = FleetClient.PushUri();
        if (uri is null) { await Task.Delay(500); return; }

        var bounds = FleetScreen.ScreenBounds();
        var (w, h) = TargetSize(bounds, _cfg);

        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        using var cts = new CancellationTokenSource();
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(8));
                await ws.ConnectAsync(uri, connectCts.Token);
            }

            // Server hello: {"type":"ready","transport":"ws-h264","stream":{...}}
            var hello = await ReceiveText(ws, TimeSpan.FromSeconds(6), cts.Token);
            if (hello is null)
            {
                App.DevLog("fleet.stream: no ready frame, falling back to JPEG");
                _jpegPreferred = true;
                return;
            }
            App.DevLog("fleet.stream.ready: " + hello);

            // Server-side errors (bad token, policy) mean this route is unusable.
            using var closeWatcher = cts;
            var receiveTask = Task.Run(() => PumpIncoming(ws, cts.Token));

            using var enc = new H264Encoder(w, h, _cfg.fps, _cfg.bitrateKbps, _cfg.keyframeSec,
                                            m => App.DevLog("h264: " + m));
            bool codecSent = false;
            var pace = Stopwatch.StartNew();
            int sent = 0;
            long nextTick = 0;
            int pollCountdown = 0;
            long frameMs = Math.Max(1, 1000 / Math.Max(1, _cfg.fps));

            while (_viewerAttached && ws.State == WebSocketState.Open)
            {
                var t0 = Environment.TickCount64;
                using var frame = FleetScreen.CaptureBitmap();
                if (frame is null) { await Task.Delay(200); continue; }

                var au = enc.Encode(frame);
                if (au is not null)
                {
                    if (!codecSent && enc.CodecString.Length > 0)
                    {
                        codecSent = true;
                        await SendText(ws, $"{{\"type\":\"codec\",\"codec\":\"{enc.CodecString}\"," +
                                           $"\"width\":{enc.Width},\"height\":{enc.Height},\"fps\":{enc.Fps}}}", cts.Token);
                        await SendText(ws, $"{{\"type\":\"meta\",\"sw\":{bounds.Width},\"sh\":{bounds.Height}," +
                                           $"\"w\":{enc.Width},\"h\":{enc.Height}}}", cts.Token);
                    }

                    // Backpressure: if the send is still in flight we drop this
                    // frame instead of queueing — a backlog would show up as
                    // ever-growing lag on the viewer side.
                    if (ws.State == WebSocketState.Open)
                    {
                        await ws.SendAsync(new ArraySegment<byte>(au), WebSocketMessageType.Binary, true, cts.Token);
                        sent++;
                    }
                }

                // Keep remote mouse/keyboard responsive while streaming.
                if (++pollCountdown >= Math.Max(1, _cfg.fps))
                {
                    pollCountdown = 0;
                    _ = FleetPolicy.PollOnce();
                }

                // Pace to the target fps; the elapsed time is subtracted so a slow
                // frame does not shift the whole cadence.
                long elapsed = Environment.TickCount64 - t0;
                long wait = frameMs - elapsed;
                if (wait > 0) await Task.Delay((int)wait);
                nextTick += frameMs;
                if (pace.ElapsedMilliseconds - nextTick > 2000) nextTick = pace.ElapsedMilliseconds;

                if (receiveTask.IsCompleted && ws.State != WebSocketState.Open) break;
            }

            App.DevLog($"fleet.stream: h264 session closed after {sent} frames");
        }
        catch (WebSocketException ex)
        {
            // 404/403 means this server predates /push/ (or refuses it): the
            // JPEG route still works, so remember that and stop retrying H.264.
            var msg = ex.Message;
            App.DevLog("fleet.stream.ws EX: " + msg);
            if (msg.Contains("404") || msg.Contains("403") || msg.Contains("not found", StringComparison.OrdinalIgnoreCase))
                _jpegPreferred = true;
            try { ws.Abort(); } catch { }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.DevLog("fleet.stream.h264 EX: " + ex.Message);
        }
    }

    private static async Task PumpIncoming(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (res.MessageType == WebSocketMessageType.Close) break;
                if (res.MessageType == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, res.Count);
                    if (text.Contains("\"error\"")) App.DevLog("fleet.stream.server: " + text);
                }
            }
        }
        catch { }
    }

    private static async Task<string?> ReceiveText(ClientWebSocket ws, TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        var buffer = new byte[8 * 1024];
        try
        {
            var res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), linked.Token);
            return res.MessageType == WebSocketMessageType.Text ? Encoding.UTF8.GetString(buffer, 0, res.Count) : null;
        }
        catch { return null; }
    }

    private static Task SendText(ClientWebSocket ws, string text, CancellationToken ct)
        => ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, ct);

    // ---- JPEG fallback (older servers / no encoder) ------------------------
    private static async Task JpegLoop()
    {
        ulong lastSig = 0;
        int skipped = 0, pollCountdown = 0, uploadFail = 0;
        long frameMs = Math.Max(1, 1000 / Math.Max(1, Math.Min(_cfg.fps, 8)));

        while (_viewerAttached)
        {
            var t0 = Environment.TickCount64;
            var frame = FleetScreen.Capture();
            if (frame is null || frame.Img.Length == 0)
            {
                if (++uploadFail >= 4) break;
            }
            else
            {
                var sig = Fnv(frame.Img);
                if (sig == lastSig && skipped < 10)
                {
                    skipped++;
                }
                else
                {
                    lastSig = sig;
                    skipped = 0;
                    var r = await FleetClient.UploadFrame(frame.Img, frame.W, frame.H, frame.Sw, frame.Sh);
                    if (r.ok)
                    {
                        uploadFail = 0;
                        if (!r.view) break;
                    }
                    else if (++uploadFail >= 5)
                    {
                        App.DevLog("fleet.stream.jpeg gave up: " + r.error);
                        break;
                    }
                }
            }
            if (++pollCountdown >= 2) { pollCountdown = 0; _ = FleetPolicy.PollOnce(); }
            var elapsed = Environment.TickCount64 - t0;
            await Task.Delay(Math.Max(40, (int)frameMs - (int)elapsed));
        }
    }

    private static ulong Fnv(byte[] data)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in data) { h ^= b; h *= 1099511628211UL; }
        return h;
    }
}
