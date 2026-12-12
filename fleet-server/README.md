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

## 设备绑定

每个 SSO 账号自动拥有一个个人空间，包含两个固定值：

- **绑定码**：6 位大写字母/数字，标识账号空间。
- **绑定验证码**：6 位数字，绑定设备时校验。

客户端直接提交 `deviceId + deviceName + pin` 到 `/api/teams/<code>/join`，验证通过立即获得成员 token；没有待审批队列，不需要人工审核。重装客户端用同样两码重绑时，旧 token 自动失效。

## 远程画面协议

- 客户端二进制推帧：`POST /api/teams/<code>/frame/<device>`，`Content-Type: image/jpeg`，请求头 `X-Device-Token`、`X-Screen-W/H`、`X-Frame-W/H`，body 为原始 JPEG。
- Web 实时观看：`WSS /api/teams/<code>/ws/<device>`，服务端推送二进制 JPEG 帧，浏览器 Canvas 绘制；只保留最新帧，不排队。
- 兼容旧接口：`POST /api/teams/<code>/frame`（JSON base64）与 `GET /api/teams/<code>/frame/<device>?after=<ts>` 仍可用。
- 控制命令仍走 `POST /api/teams/<code>/commands`，`mouse` / `key` 类型；权限由 `allowView`、`allowControl` 控制。

## 目录

- `site/` 官网静态资源。
- `web/` 用户控制台、后台与远程桌面页面。
- `server.py` 单文件 API / 静态服务 / WebSocket 画面流。
- `fleet_data.json` 运行时数据，不随源码 ZIP 分发。

## 部署提示

- 必须启用 HTTPS；WebSocket 在 HTTPS 下自动使用 `wss://`。
- nginx 反代 `/` 与 `/api/` 时需保留 `Upgrade` / `Connection` 头，WebSocket 才能握手。
- 定期备份 `fleet_data.json`。
