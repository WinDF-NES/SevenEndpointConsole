using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Remote desktop backend for the fleet console. Two halves:
///
///  - Capture: GDI screen grab of the primary monitor, downscaled and JPEG
///    encoded (~45 quality), uploaded as raw JPEG (binary frame route) while a
///    viewer is attached.
///  - Control: SendInput injection of mouse/keyboard events on the same
///    monitor. Coordinates arrive normalized (0..1) so the web console works
///    regardless of the two sides' resolutions.
///
/// Everything runs off the UI thread; failures degrade to receipts.
/// </summary>
public static class FleetScreen
{
    private const int MaxFrameWidth = 1280;
    private const long JpegQuality = 45L;
    private const int FrameMs = 250;          // 目标节奏 ~4 fps（按实际耗时自适应）
    private const int MaxSkippedFrames = 10;  // 画面没变时最多连续跳过 10 轮（~2.5s 强制刷新一帧）

    // ---- streaming session -------------------------------------------------
    private static volatile bool _viewerAttached;
    private static volatile bool _sessionRunning;
    private static volatile bool _allowView;
    private static int _failStreak;

    /// <summary>Called from the policy tick with the heartbeat's view flag.
    /// Starts/stops the capture-upload loop accordingly.</summary>
    public static void SetView(bool viewerAttached, bool allowView)
    {
        _allowView = allowView;
        _viewerAttached = viewerAttached && allowView;
        if (_viewerAttached && !_sessionRunning)
        {
            _sessionRunning = true;
            _failStreak = 0;
            _ = Task.Run(SessionLoop);
            App.DevLog("fleet.screen: view session started");
        }
    }

    private static async Task SessionLoop()
    {
        try
        {
            ulong lastSig = 0;
            int skipped = 0, pollCountdown = 0, uploadFail = 0;
            while (_viewerAttached)
            {
                var t0 = Environment.TickCount64;
                var frame = Capture();
                if (frame is null || frame.Img.Length == 0)
                {
                    if (++_failStreak >= 4) break;   // screen gone / capture broken
                }
                else
                {
                    _failStreak = 0;
                    var sig = Sig(frame.Img);
                    // 画面没变就不传字节（服务端拉取端会拿到 204），定期强制刷新兜底
                    if (sig == lastSig && skipped < MaxSkippedFrames)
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
                            // Legacy servers answer with the viewer flag; the
                            // binary route does not, so only a false from a
                            // legacy reply ends the session here.
                            if (!r.view) break;
                        }
                        else if (++uploadFail >= 5)
                        {
                            App.DevLog("fleet.screen.upload gave up: " + r.error);
                            break;   // ~1.2s of hard failures; heartbeat retries the session
                        }
                    }
                }
                // 观看期间命令轮询也提速到 ~500ms，远程鼠标/键盘不用等 5s 心跳
                if (++pollCountdown >= 2) { pollCountdown = 0; _ = FleetPolicy.PollOnce(); }
                var elapsed = Environment.TickCount64 - t0;
                await Task.Delay(Math.Max(40, FrameMs - (int)elapsed));
            }
        }
        catch (Exception ex) { App.DevLog("fleet.screen.EX: " + ex.Message); }
        finally
        {
            _sessionRunning = false;
            _viewerAttached = false;
            App.DevLog("fleet.screen: view session ended");
        }
    }

    /// <summary>FNV-1a 64-bit over the JPEG bytes — cheap "did the screen change" test.</summary>
    private static ulong Sig(byte[] data)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in data)
        {
            h ^= b;
            h *= 1099511628211UL;
        }
        return h;
    }

    // ---- capture -----------------------------------------------------------
    public sealed record Frame(byte[] Img, int W, int H, int Sw, int Sh);

    public static Frame? Capture()
    {
        try
        {
            var bounds = GetPrimaryBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;
            using var full = new Bitmap(bounds.Width, bounds.Height);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size);
            }

            int w = bounds.Width, h = bounds.Height;
            if (w > MaxFrameWidth)
            {
                h = (int)((long)h * MaxFrameWidth / w);
                w = MaxFrameWidth;
            }

            using var outBmp = w == bounds.Width ? full : Scale(full, w, h);
            using var ms = new MemoryStream();
            SaveJpeg(outBmp, ms, JpegQuality);
            return new Frame(ms.ToArray(), w, h, bounds.Width, bounds.Height);
        }
        catch (Exception ex)
        {
            App.DevLog("fleet.screen.capture EX: " + ex.Message);
            return null;
        }
    }

    private static Bitmap Scale(Bitmap src, int w, int h)
    {
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.DrawImage(src, 0, 0, w, h);
        return bmp;
    }

    private static void SaveJpeg(Bitmap bmp, MemoryStream ms, long quality)
    {
        // Explicit null handling instead of passing a maybe-null codec into
        // Bitmap.Save (CS8604). A machine without the JPEG encoder is
        // pathological; the throw lands in Capture's catch, which logs and
        // returns null — the same net behaviour as the old ArgumentNullException.
        var enc = GetJpegEncoder()
            ?? throw new InvalidOperationException("No JPEG encoder available on this system");
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bmp.Save(ms, enc, ep);
    }

    private static ImageCodecInfo? GetJpegEncoder()
    {
        foreach (var c in ImageCodecInfo.GetImageEncoders())
            if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
        return null;
    }

    private static Rectangle GetPrimaryBounds()
    {
        // Virtual-screen metrics via GetSystemMetrics (WinForms' SystemInformation
        // is not referenced in this project). Captures all monitors as one canvas.
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77);
        int w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        if (w <= 0 || h <= 0) { w = 1920; h = 1080; x = 0; y = 0; }
        return new Rectangle(x, y, w, h);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    // ---- input injection ---------------------------------------------------
    // Virtual-key codes the web console may name; everything else travels as
    // unicode text.
    private static readonly Dictionary<string, ushort> VkMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 0x0D, ["backspace"] = 0x08, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["space"] = 0x20, ["delete"] = 0x2E, ["del"] = 0x2E,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["win"] = 0x5B, ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10,
    };

    /// <summary>Execute a normalized mouse event coming from the web console.</summary>
    public static string HandleMouse(Dictionary<string, object> payload)
    {
        if (!_allowControl) return "策略禁止远程控制";
        double x = ToD(payload, "x"), y = ToD(payload, "y");
        var action = (payload.TryGetValue("action", out var a) ? a?.ToString() : "click") ?? "click";
        var bounds = GetPrimaryBounds();
        int px = bounds.X + (int)(Math.Clamp(x, 0, 1) * bounds.Width);
        int py = bounds.Y + (int)(Math.Clamp(y, 0, 1) * bounds.Height);
        MoveTo(px, py);

        switch (action.ToLowerInvariant())
        {
            case "move":
                break;
            case "down":
                MouseDownLeft(); break;
            case "up":
                MouseUpLeft(); break;
            case "dbl":
                MouseClickLeft(); MouseClickLeft(); break;
            case "right":
                MouseClickRight(); break;
            case "wheel":
                int dy = (int)Math.Round(ToD(payload, "dy") * 120);
                MouseWheel(dy == 0 ? 120 : dy);
                break;
            case "click":
            default:
                MouseClickLeft();
                break;
        }
        return "";
    }

    /// <summary>Execute a keyboard event: either a named/special key or text.</summary>
    public static string HandleKey(Dictionary<string, object> payload)
    {
        if (!_allowControl) return "策略禁止远程控制";
        if (payload.TryGetValue("vk", out var vk) && vk is not null)
        {
            var code = Convert.ToUInt16(vk);
            TapKey(code);
            return "";
        }
        var text = payload.TryGetValue("text", out var t) ? t?.ToString() : null;
        if (string.IsNullOrEmpty(text)) return "按键内容为空";
        var low = text.ToLowerInvariant();
        if (text.Length == 1)
        {
            TypeText(text);
        }
        else if (VkMap.TryGetValue(low, out var k))
        {
            TapKey(k);
        }
        else
        {
            TypeText(text);
        }
        return "";
    }

    private static volatile bool _allowControl = true;

    public static void SetControlAllowed(bool allowed) => _allowControl = allowed;

    private static double ToD(Dictionary<string, object> p, string key)
    {
        return p.TryGetValue(key, out var v) && v is not null
            && double.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    // ---- SendInput interop -------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private static void MoveTo(int x, int y)
    {
        // Normalize to 0..65535 across the virtual screen, matching the
        // coordinates the capture uses.
        var vs = GetPrimaryBounds();
        int nx = (int)Math.Round((x - vs.X) * 65535.0 / Math.Max(1, vs.Width - 1));
        int ny = (int)Math.Round((y - vs.Y) * 65535.0 / Math.Max(1, vs.Height - 1));
        Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = nx, dy = ny, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE } } });
    }

    private static void MouseDownLeft() => Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } });
    private static void MouseUpLeft() => Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } } });
    private static void MouseClickLeft() { MouseDownLeft(); MouseUpLeft(); }
    private static void MouseClickRight()
    {
        Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_RIGHTDOWN } } });
        Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_RIGHTUP } } });
    }
    private static void MouseWheel(int delta) => Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } } });

    private static void TapKey(ushort vk)
    {
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk } } });
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } } });
    }

    private static void TypeText(string text)
    {
        foreach (var ch in text)
        {
            Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } } });
            Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
        }
    }

    private static uint Send(INPUT input)
    {
        var arr = new[] { input };
        return SendInput(1, arr, Marshal.SizeOf<INPUT>());
    }
}
