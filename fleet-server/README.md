# SevenEndpoint 集控云端服务端

零依赖（仅需 Python 3.8+，纯标准库），单文件即可运行。

## 快速启动

```bash
python server.py                 # 监听 0.0.0.0:29531
python server.py --port 8080     # 自定义端口
python server.py --host 127.0.0.1 --port 9000   # 仅本机
```

启动后：

| 入口 | 地址 |
|---|---|
| 网页管理端 | `http://<主机>:<端口>/` |
| 健康检查 | `http://<主机>:<端口>/api/health` |
| 数据文件 | 同目录 `fleet_data.json`（自动创建） |

## 客户端接入

1. 打开 SevenEndpoint 控制台 → 集控页 → 填写服务器地址（如 `http://192.168.1.10:29531`）并保存；
2. 在网页管理端创建团队，得到 6 位**集控码**；
3. 客户端输入集控码发送加入申请；
4. 管理端「审批」页出现待审请求，把 6 位**验证码**告知客户端操作员；
5. 客户端输入验证码完成加入，之后心跳/策略/命令全部自动同步。

## 功能总览

- **团队管理**：创建/删除团队、成员审批/移除、集控码与验证码握手
- **策略下发**：禁用客户端功能（按导航 tag）、禁用软件（进程黑名单，30s 扫描击杀）、允许扫描/允许远程命令/静默模式
- **远程命令**：消息弹窗、触发扫描、锁屏、打开网址、重启客户端、关机、执行命令、刷新策略；支持全员/指定设备下发
- **审计日志**：加入/审批/策略变更/命令下发/回执全程留痕，网页端可查看与清空
- **命令回执**：客户端执行结果回传，管理端历史表可见送达与执行状态

## API 一览

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/health` | 健康检查 |
| GET / POST | `/api/teams` | 团队列表 / 创建团队 |
| GET / DELETE | `/api/teams/{code}` | 团队详情 / 删除 |
| POST | `/api/teams/{code}/join` | 客户端申请加入 |
| POST | `/api/teams/{code}/verify` | 验证码核验（返回成员 token） |
| POST | `/api/teams/{code}/reject` · `/remove` · `/leave` | 拒绝 / 移除 / 离开 |
| POST | `/api/teams/{code}/heartbeat` | 成员心跳 |
| GET / PUT | `/api/teams/{code}/policy` | 读取 / 更新策略 |
| POST | `/api/teams/{code}/commands` | 下发命令 |
| DELETE | `/api/teams/{code}/commands/{id}` | 删除命令记录 |
| GET | `/api/commands?code=&token=` | 客户端拉取命令（送达即标记） |
| POST | `/api/commands/result` | 客户端回执 |
| GET | `/api/activity?limit=` | 审计日志 |
| POST | `/api/clearlogs` | 清空日志 |
| GET / PUT | `/api/settings` | 服务端设置 |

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
