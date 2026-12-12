# SevenEndpoint 远程画面 H.264 低带宽协议

## 1. 为什么改

原来的远程画面是把每一帧截屏编码成 JPEG，再通过 HTTP POST 上传。优点是简单，缺点是：

- 1080p 下每帧 JPEG 通常 150–400 KB，20 fps 就是 24–64 Mbps；
- 每帧一次 HTTP 请求，帧率越高，请求开销和抖动越明显；
- 服务端只能原样转发，无法利用视频编码的帧间压缩。

新链路改为：

```
客户端截屏 → H.264 硬件/软件编码 → WebSocket 上传 Annex-B 访问单元
        → 服务端按设备缓存最近一个 GOP
        → 浏览器 WebSocket 接收 → WebCodecs VideoDecoder 解码 → Canvas 显示
```

H.264 只传“变化”，1080p 24 fps 通常 1.5–3 Mbps，清晰度和流畅度都比 JPEG 好，延迟也更稳定。

旧 JPEG 方式保留，老客户端不需要改也能继续用；新客户端走 H.264 即可。

## 2. 客户端需要的接口

### 2.1 心跳里读取采集参数

`POST /api/teams/<code>/heartbeat` 的返回新增：

```json
{
  "ok": true,
  "view": true,
  "stream": {
    "transport": "ws",
    "videoCodec": "h264",
    "maxW": 1920,
    "maxH": 1080,
    "fps": 24,
    "bitrateKbps": 2200,
    "keyframeSec": 2
  }
}
```

- `view=true`：有管理端正在观看，客户端才开始采集/编码，没有人看时不要推流。
- `maxW` / `maxH`：建议的最大采集尺寸；屏幕更大时等比缩小。
- `fps`：目标帧率。
- `bitrateKbps`：目标码率。
- `keyframeSec`：关键帧间隔，默认 2 秒。

`GET /api/teams/<code>/policy?token=<token>` 的 `policy.clientConfig.stream` 也会返回同样字段，方便客户端统一从策略读取。

### 2.2 建立推流 WebSocket

```
wss://sevenep.newera2625.top/api/teams/<code>/push/<deviceId>?token=<memberToken>
```

- `memberToken` 就是客户端心跳用的成员 token，不是 SSO Cookie。
- 必须用 `wss://`（本地调试可用 `ws://`）。
- 反向代理需要支持 WebSocket Upgrade；站点现有的 `/api/teams/` 反代已经支持。

连接成功后服务端先发：

```json
{"type":"ready","transport":"ws-h264","maxFrameBytes":3145728,"stream":{...}}
```

### 2.3 先发编码配置

文本消息：

```json
{"type":"codec","codec":"avc1.42E01F","width":1920,"height":1080,"fps":24}
```

`codec` 必须和 SPS 中的 profile/level 一致，格式为 `avc1.PPCCLL`：

- `PP` = profile_idc 的十六进制，例如 Baseline 66 = `42`
- `CC` = constraint_set 标志，常见 `E0` / `00`
- `LL` = level_idc 的十六进制，例如 Level 3.1 = `1F`

常见值：

| 编码 | codec 字符串 |
|---|---|
| Baseline 3.1 | `avc1.42E01F` |
| Main 3.1 | `avc1.4D401F` |
| High 4.0 | `avc1.640028` |

服务端会回 `{"type":"codec-ok"}`；不支持的非 H.264 codec 会回 `{"type":"error"}`。

### 2.4 发送视频帧

每个 WebSocket **二进制消息 = 一个完整的 H.264 Annex-B 访问单元（Access Unit）**。

- 使用起始码 `00 00 01` 或 `00 00 00 01`；
- 每个访问单元建议以 AUD（NAL type 9）开头；
- 关键帧访问单元必须包含 SPS、PPS 和 IDR（NAL type 7、8、5）；
- 不要发送 AVCC/HVCC 长度前缀格式；
- 单帧最大 3 MB（`MAX_FRAME_BYTES`）；
- 关键帧间隔按 `keyframeSec`，默认每 2 秒一个 IDR；
- 不要使用 B 帧（低延迟），建议 `baseline` 或 `main` + `zerolatency`。

服务端不需要客户端上报每帧宽高；连接 query 可以带 `sw/sh/w/h`，也可以发文本：

```json
{"type":"meta","sw":1920,"sh":1080,"w":1920,"h":1080}
```

### 2.5 观看端

浏览器打开 `/web/rdp.html?code=<code>&device=<deviceId>`，前端会自动连接：

```
wss://sevenep.newera2625.top/api/teams/<code>/ws/<deviceId>
```

服务端会先下发：

```json
{"type":"codec","codec":"avc1.42E01F","width":1920,"height":1080,"fps":24}
```

随后发送 Annex-B 二进制帧。浏览器用 WebCodecs `VideoDecoder` 解码，支持 Chrome / Edge；旧 JPEG 流会自动回退到 `createImageBitmap` 显示。

## 3. 推荐编码参数

| 场景 | 分辨率 | 帧率 | 码率 | 关键帧 |
|---|---|---|---|---|
| 低带宽优先 | 1280×720 | 20 | 800–1200 kbps | 2 s |
| 默认清晰 | 1920×1080 | 24 | 1800–2500 kbps | 2 s |
| 高画质 | 1920×1080 | 30 | 3000–4000 kbps | 2 s |

默认值由服务端下发：`1920×1080 / 24 fps / 2200 kbps / 2 s`。屏幕比例不是 16:9 时按长边缩放，保持原比例。

FFmpeg 推流示例（Windows gdigrab）：

```bash
ffmpeg -f gdigrab -framerate 24 -i desktop ^
  -vf "scale=1920:-2" ^
  -c:v libx264 -profile:v baseline -level 3.1 -preset veryfast -tune zerolatency ^
  -g 48 -keyint_min 48 -b:v 2200k -maxrate 2200k -bufsize 1100k ^
  -x264-params aud=1 -f h264 pipe:1
```

把 stdout 按 AUD 切成访问单元，逐个 WebSocket 二进制消息发送即可。示例发布脚本见 `tools/h264_publish.py`。

## 4. 客户端实现要点（C# / .NET）

1. **只在 `view=true` 时推流**：心跳每 2 秒一次，发现 `view=false` 立即停止采集并关闭推流 WS，避免占带宽。
2. **采集与编码分离**：抓屏线程只保留最新一帧；编码器跟不上时丢旧帧，不要排队。
3. **编码器低延迟**：
   - H.264 Baseline/Main；
   - 关闭 B 帧；
   - `zerolatency`；
   - GOP = `fps * keyframeSec`；
   - 码率控制 CBR 或 VBR capped。
4. **WebSocket 背压**：`ClientWebSocket.SendAsync` 未完成时不要继续发下一帧；宁可丢帧，也不要堆积。
5. **重连**：WS 断开后 1 秒重连；重连后先发 codec 配置，再立刻发一个 IDR 关键帧。
6. **关键帧**：每 2 秒强制一个 IDR；新观看端接入时服务端会从最近 GOP 的关键帧开始发，所以关键帧间隔不要太长。
7. **兼容**：旧版 JPEG 的 `POST /api/teams/<code>/frame` 保持可用；新客户端走 `/push/`，不要同时推两种。

C# 可使用：

- `System.Net.WebSockets.ClientWebSocket` 发送文本/二进制；
- Media Foundation `IMFTransform` H.264 编码器（硬件优先），或调用 ffmpeg 管道；
- 抓屏可用 `Graphics.CopyFromScreen` / Desktop Duplication API；
- 将编码器输出的 Annex-B 数据按 AUD 分组成访问单元，逐个 `SendAsync(Binary)`。

## 5. 旧 JPEG 兼容

服务端仍保留：

```
POST /api/teams/<code>/frame
Content-Type: application/json
{"token":"...","img":"<base64 jpeg>","w":1920,"h":1080,"sw":1920,"sh":1080}
```

或二进制：

```
POST /api/teams/<code>/frame/<deviceId>
Content-Type: image/jpeg
X-Device-Token: <token>
```

浏览器观看页会自动判断服务端给的是 H.264 还是 JPEG，不需要手动切换。

## 6. 故障排查

| 现象 | 原因 | 处理 |
|---|---|---|
| 状态一直“等待设备推流” | 客户端没有连 `/push/` 或没有发帧 | 检查 `view=true`、WS 握手、codec 消息 |
| 状态“H.264 初始化失败” | codec 字符串与 SPS 不一致 | 按 SPS 生成 `avc1.PPCCLL` |
| 花屏/黑屏 | 首个访问单元不是 IDR，或缺 SPS/PPS | 重连后先发 SPS/PPS + IDR |
| 画面卡顿 | 发送端堆积、码率过高、GOP 太长 | 丢旧帧、降码率、GOP 2 秒 |
| 手机浏览器无画面 | 浏览器不支持 WebCodecs H.264 | 使用 Chrome/Edge，或回退 JPEG |
