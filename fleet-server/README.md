# SevenEndpoint 官网与 Web 控制台

零第三方依赖：服务端只用 Python 3.8+ 标准库，网页是原生 HTML/CSS/JS，不需要 Node、npm、数据库或额外 Python 包。

## 启动

解压 ZIP，在包含 `server.py` 的目录运行：

```sh
python server.py --host 127.0.0.1 --port 12502
```

正式环境用 systemd / supervisor 托管，并让 nginx 反代到本机端口。数据默认写入同目录 `fleet_data.json`，可用 `SEVEN_DATA_FILE` 指定持久化路径；该文件不包含在源码 ZIP 中。

| 地址 | 内容 |
| --- | --- |
| `/` | 官网，默认跳转 `/zh/` |
| `/zh/` | 简体中文官网 |
| `/web/` | 用户控制台，登录统一走新启年 SSO |
| `/admin` | 管理后台，仅 `is_admin=true` 的 SSO 账号可访问，非管理员返回 404 |
| `/api/health` | 健康检查 |

控制台不保存密码、不签发本地会话；登录态来自 SSO 的 `auth_token` Cookie（Domain `.newera2625.top`），退出也由 SSO 统一处理。

## 签名密钥（必配）

服务端不内置任何默认签名密钥。启动前必须用环境变量 `SEVEN_SSO_SECRET` 提供与 SSO 签发端一致的 HMAC-SHA256 密钥；没有它，服务端照常启动，但所有登录凭证都会被判为无效，启动日志里会打印警告。

```sh
export SEVEN_SSO_SECRET="<与 SSO 签发端一致的密钥>"
python server.py --host 127.0.0.1 --port 12502
```

密钥只放在进程环境或密钥管理里，不要写进源码、启动脚本或提交到仓库。密钥一旦进过仓库（哪怕后来删掉）就按已泄露处理：在 SSO 签发端换新密钥并同步更新这里，旧密钥签发的登录态随之全部失效，用户需要重新登录。

## 设备绑定

每个 SSO 账号自动拥有一个个人空间，包含两个固定值：

- **绑定码**：6 位大写字母/数字，标识账号空间。
- **绑定验证码**：6 位数字，绑定设备时校验。

客户端直接提交 `deviceId + deviceName + pin` 到 `/api/teams/<code>/join`，验证通过立即获得成员 token；没有待审批队列，不需要人工审核。重装客户端用同样两码重绑时，旧 token 自动失效。

## 远程画面协议

主链路是 H.264 over WebSocket：客户端把屏幕编码成 Annex-B 访问单元推上来，浏览器用 WebCodecs 解码画到 Canvas。1080p 大约 1.5–3 Mbps，比逐帧 JPEG 省一个数量级。完整字段与时序见同目录 `REMOTE-STREAM-H264.md`。

- 采集参数：`POST /api/teams/<code>/heartbeat` 返回 `view` 与 `stream{transport,videoCodec,maxW,maxH,fps,bitrateKbps,keyframeSec}`，默认 `ws/h264/1920×1080/24/2200/GOP 2s`，可用策略 `clientConfig.stream` 覆盖。
- 客户端推流：`WSS /api/teams/<code>/push/<device>?token=<成员token>`；服务端先发 `{"type":"ready",...}`，客户端回 `{"type":"codec",...}`，之后每条二进制消息 = 一个访问单元。
- Web 实时观看：`WSS /api/teams/<code>/ws/<device>`，服务端先下发 `{"type":"codec",...}` 再发二进制访问单元；只缓存最近一个 GOP，落后时从最新关键帧重开。
- 无人观看不推流：心跳 `view=false` 时客户端立即停止采集。
- 兼容旧接口：`POST /api/teams/<code>/frame/<device>`（二进制 JPEG）、`POST /api/teams/<code>/frame`（JSON base64）与 `GET /api/teams/<code>/frame/<device>?after=<ts>` 全部保留，老客户端照常可用。
- 控制命令仍走 `POST /api/teams/<code>/commands`，`mouse` / `key` 类型；权限由 `allowView`、`allowControl` 控制。
- `tools/h264_publish.py` 是用 ffmpeg 推流的参考实现。

## 自测

`tools/` 下有两套冒烟测试。它们各自启动一个临时服务端（随机签名密钥、临时数据文件），不接触线上数据，改完服务端或控制台后各跑一遍即可：

| 命令 | 覆盖内容 |
| --- | --- |
| `python tools/smoke_server.py` | 登录凭证校验、跨站防护、绑定验证码防爆破、策略与命令入参清洗、画面中转与空闲占用、分享密码及旧记录升级、数据落盘 |
| `node tools/smoke_console.mjs` | 用本机 Chrome / Edge 的无头模式走一遍控制台：启动、远程桌面自动开播、原地切页后回收画面连接、失效分享链接提示（需要 Node 22+） |

仓库根目录的 `_e2e_test.py` 与 `_e2e_h264_test.py` 覆盖设备绑定到远程命令的完整链路和 H.264 推流。

## 目录

- `site/` 官网静态资源。
- `web/` 用户控制台、后台与远程桌面页面。
- `server.py` 单文件 API / 静态服务 / WebSocket 画面流。
- `fleet_data.json` 运行时数据，不随源码 ZIP 分发。

## 部署提示

- 必须启用 HTTPS；WebSocket 在 HTTPS 下自动使用 `wss://`。
- 启动前先配好 `SEVEN_SSO_SECRET`，否则重启后所有人都登录不了（见上文「签名密钥」）。
- nginx 反代 `/` 与 `/api/` 时需保留 `Upgrade` / `Connection` 头，WebSocket 才能握手。
- 反代请透传 `X-Real-IP`。绑定验证码的防爆破按「绑定码 + 来源地址」计数，不透传时所有人共用反代的地址：针对同一个绑定码，任何人连错 5 次都会让这个地址上的其他人 10 分钟内也绑不上。
- 定期备份 `fleet_data.json`。
