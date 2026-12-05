# SevenEndpoint 集控云端服务端

零依赖（仅需 Python 3.8+，纯标准库），单文件即可运行。

## 快速启动

```bash
python server.py                 # 监听 0.0.0.0:29531
python server.py --port 8080     # 自定义端口
python server.py --host 127.0.0.1 --port 9000   # 仅本机
python server.py --reset-admin admin newpass123 # 忘记密码时重置（重置后所有会话失效）
```

启动后：

| 入口 | 地址 |
|---|---|
| 网页管理端（账号登录） | `http://<主机>:<端口>/` |
| 健康检查 | `http://<主机>:<端口>/api/health` |
| 数据文件 | 同目录 `fleet_data.json`（自动创建） |

> **默认管理员账号：`admin / admin123`**，首次登录后请立即在右上角头像菜单中修改密码。

## 客户端接入

1. 打开 SevenEndpoint 控制台 → 集控页 → 填写服务器地址（如 `http://192.168.1.10:29531`）并保存；
2. 在网页管理端创建团队，得到 6 位**集控码**；
3. 客户端输入集控码发送加入申请；
4. 管理端「审批」页出现待审请求，把 6 位**验证码**告知客户端操作员；
5. 客户端输入验证码完成加入，之后心跳/策略/命令全部自动同步。

## 功能总览

- **账号登录**：网页管理端需账号登录；密码加盐 SHA-256 存储，会话 7 天有效，支持修改密码与退出
- **工作台**：登录后进入仿企业微信工作台——欢迎横幅 + 统计 + 常用功能宫格入口
- **深浅色主题**：浅色 / 深色 / 自动跟随系统三态，顶栏按钮循环切换，选择本地记忆，刷新不闪黑
- **团队管理**：创建/删除团队、成员审批/移除、集控码与验证码握手
- **策略下发**：禁用客户端功能（按导航 tag）、禁用软件（进程黑名单，30s 扫描击杀）、允许扫描/允许远程命令/静默模式
- **远程命令**：消息弹窗、触发扫描、锁屏、打开网址、重启客户端、关机、执行命令、刷新策略；支持全员/指定设备下发
- **远程桌面**：网页端实时观看设备屏幕（约 1 帧/秒，JPEG 1280 宽）；开启控制后可操作鼠标（点击/双击/右键/滚轮）与键盘；鼠标键盘事件不进命令历史、不写审计日志；策略开关「允许观看」「允许远程控制」独立控制，客户端双重校验
- **审计日志**：登录/加入/审批/策略变更/命令下发/回执全程留痕，网页端可查看与清空
- **命令回执**：客户端执行结果回传，管理端历史表可见送达与执行状态

> **权限边界**：客户端程序只含「加入团队 / 被管控 / 命令日志」，不带任何主控功能；建团、审批、下发命令、策略配置等全部只能在网页管理端操作。管理接口需登录会话，客户端接口用成员 token 鉴权，互不相通。

## API 一览

| 方法 | 路径 | 说明 | 鉴权 |
|---|---|---|---|
| POST | `/api/auth/login` | 登录，返回会话 token | 免 |
| GET | `/api/auth/me` | 当前登录用户 | 会话 |
| POST | `/api/auth/changepwd` | 修改密码（新密码 ≥6 位） | 会话 |
| POST | `/api/auth/logout` | 退出登录 | 会话 |
| GET | `/api/health` | 健康检查 | 免 |
| GET / POST | `/api/teams` | 团队列表 / 创建团队 | 会话 |
| GET / DELETE | `/api/teams/{code}` | 团队详情 / 删除 | 会话 |
| POST | `/api/teams/{code}/reject` · `/remove` | 拒绝 / 移除成员 | 会话 |
| PUT / POST | `/api/teams/{code}/policy` | 更新策略 | 会话 |
| POST | `/api/teams/{code}/commands` | 下发命令 | 会话 |
| DELETE | `/api/teams/{code}/commands/{id}` | 删除命令记录 | 会话 |
| GET / PUT | `/api/settings` · GET `/api/activity` · POST `/api/clearlogs` | 服务设置 / 日志 | 会话 |
| POST | `/api/teams/{code}/join` · `/verify` · `/heartbeat` · `/leave` | 客户端握手/心跳 | 成员 token / 免 |
| GET | `/api/teams/{code}/policy` · `/api/commands?code=&token=` | 客户端读策略/拉命令 | 成员 token |
| POST | `/api/commands/result` | 客户端回执 | 成员 token |
| POST | `/api/teams/{code}/frame` | 客户端上传截屏帧（远程桌面） | 成员 token |
| GET | `/api/teams/{code}/frame/{deviceId}?after={ts}` | 拉取最新帧（image/jpeg；带 after 时画面未更新返回 204 空响应，零带宽轮询） | 会话 |

管理接口鉴权方式：请求头 `X-Auth-Token: <token>`（或 `Authorization: Bearer <token>`）。

## 部署说明

- `server.py` + `web/` 目录整体拷贝即可部署；无需安装任何 pip 包
- 数据全部落盘 `fleet_data.json`，重启服务不丢数据
- 网页管理端托管在本服务 `/` 根路径；因响应带 CORS 头，也可把 `web/` 单独扔到任意静态服务器（Nginx / 对象存储），前端会直接跨域调用 API
- 默认监听 `0.0.0.0`（局域网可访问）。公网部署请务必：
  - 挂反向代理 + HTTPS；
  - 用防火墙限制 29531 端口来源 IP；
  - 管理端接口当前无独立鉴权，公网暴露前请自行加网关认证

## 兼容性

服务端兼容两种请求体传输方式：`Content-Length` 与 `Transfer-Encoding: chunked`（部分 HTTP 客户端库默认 chunked）。
