# SevenEndpoint 联动插件（Class Widgets 2）

将本机 SevenEndpoint Security 控制台的防护 / 扫描状态联动到 [Class Widgets 2](https://github.com/RinLit-233-shiroko/Class-Widgets-2) 桌面小组件，并按可配置规则同步课程运行态。

## 安装

- 分发包：`sevenendpoint-classwidgets2.cwplugin`（9 个文件：清单、图标、入口、联动逻辑、README 与四个 QML 页面）
- 在 Class Widgets 2 插件管理中选择本地安装该文件，或直接把整个 `classwidgets2/` 目录放入其插件目录。

## 组件

| widget_id | 名称 | 用途 |
|---|---|---|
| `com.windf.bridge-link.security` | SevenEndpoint 安全状态 | 防护状态 / 引擎 / 拦截与隔离计数 |
| `com.windf.bridge-link.scan` | SevenEndpoint 实时扫描 | 扫描进度 / 威胁数 / 当前文件 |
| `com.windf.bridge-link.course` | SevenEndpoint 课程联动 | 当前课程 / 剩余时间 / 下一项 |

每个组件独立添加；QML 通过 `backend` 属性读取数据（`title` / `value` / `detail` / `tone` / `progress` / `online`）。

## 数据来源

- **本机 Bridge**：轮询 `http://127.0.0.1:<port>/api/status`（异步 Qt 网络访问，不阻塞宿主 UI；同一时刻仅一个在途请求）。需要在 SevenEndpoint 控制台开启 Bridge 服务；**安装并启用联动助手插件后 Bridge 会自动开启**（仍可在插件页手动关闭）。端口按「环境变量 → 配置端口 → 29527 → 30000 → 40000」顺序探测，任一端口应答后锁定，控制台改端口也能自动重连。
- **Class Widgets 运行时**：订阅 `runtime.updated` / `statusChanged` / `entryChanged`，并在设置变更后主动刷新快照。

## 通知提醒

通过 `api.notification` 注册「SevenEndpoint 防护提醒」提供者（支持系统通知，宿主不支持时静默降级）。事件去重、边沿触发，不会每秒重复弹窗：

| 事件 | 提醒 |
|---|---|
| 控制台推送测试通知 | `测试通知 · <标题>`（id 递增去重，对应主控插件页「发送测试通知」） |
| 扫描开始 | 来源：本地引擎 / 下载防护 / U 盘扫描 |
| 扫描中发现威胁 | 已发现 N 项威胁（本轮首次） |
| 扫描结束 | 扫描完成 / 取消 / 出错 + 威胁数 |
| Bridge 由在线转离线 | 一次「未连接」提醒（重连后重置） |

## 配置项

| 字段 | 默认 | 说明 |
|---|---|---|
| `enabled` | `true` | 总开关；关闭后所有组件显示「联动已停用」 |
| `bridge_port` | `29527` | 本机 Bridge 端口（1024–65535） |
| `poll_interval_ms` | `1000` | Bridge 轮询间隔（500–10000 ms） |
| `rules_json` | 内置 4 条 | 联动规则文档（JSON 数组） |

设置页（`assets/settings.qml`）通过 `get_settings_json` / `apply_settings_json` / `reset_rules` / `refresh_now` 四个 Slot 与插件后端通信；非法规则在保存前被拒绝，正在运行的配置不会被破坏。

## 联动规则

规则文档是 JSON 数组，**顺序即优先级；每个组件只被第一条命中它的规则驱动**（first-match），后续规则仍可驱动未被占用的组件。

```jsonc
[
  {
    "name": "发现威胁",
    "all": [ { "path": "scan.threats", "gt": 0 } ],   // 或 "any": [...]，二选一
    "targets": ["security", "scan"],                  // security | scan | course，不重复
    "set": {
      "title": "SevenEndpoint 防护告警",
      "value": "发现 {scan.threats} 个威胁",           // {path} 内嵌占位符 → 字符串
      "progress": "{scan.percent}",                   // 独占占位符 → 保留数值类型
      "tone": "danger",                               // muted | accent | ok | danger
      "enabled 兜底字段": "detail 同样支持占位符"
    }
  }
]
```

### 条件

- `path`：点分路径，如 `scan.threats`、`bridge.online`、`runtime.status`；缺失一律按 `null` 参与，比较失败不抛错。
- 操作符（**有且仅有一个**）：`eq` `ne` `gt` `ge` `lt` `le` `contains` `in`。
- 可选 `enabled: false` 跳过该规则。

### set 字段

仅允许 `title` / `value` / `detail` / `tone` / `progress`；`progress` 会被钳制到 0–100。

### 内置状态路径

| 路径 | 内容 |
|---|---|
| `bridge.online` / `bridge.port` / `bridge.error` | Bridge 连接状态 |
| `protection.status` / `protection.engine` / `protection.interceptions` / `protection.quarantine` | 防护概要 |
| `scan.active` / `percent` / `checked` / `total` / `threats` / `source` / `current` / `phase` / `verdict` | 扫描快照 |
| `runtime.status` / `title` / `subject` / `remaining` / `progress_percent` / `next` | 课程运行态 |

默认规则：Bridge 离线 → 发现威胁 → 扫描进行中 → 课程进行中（离线时自动清空威胁残留，避免控制台关闭后组件停留在告警态）。

## 生命周期与清理

`on_load`：注册配置模型 → 校验规则 → 注册 3 个组件（单个失败不影响其余）→ 注册设置页 → 订阅运行时事件 → 启动轮询。
`on_unload`：停表、断开全部信号、中止在途请求、注销设置页、组件置「已卸载」态并解除引用。`WidgetsAPI` 当前无公开注销接口，模型随 Qt 父子关系回收。

## 验证要点

- 规则引擎回归：`python _cw2_rules_test.py`（27 断言：多目标分发、first-match、all/any、占位符、8 类非法配置拒绝、null 安全）。
- Qt 层冒烟：stub `ClassWidgets.SDK` 后 `python _cw2_qt_test.py`（22 断言：钳制、信号批处理、payload 容错、离线重置、dispatch 端到端、unload 安全）。
- 实机：安装后添加三个组件，启动 / 关闭控制台 Bridge 观察「未连接 ↔ 防护中」切换；发起扫描观察进度；课程时段观察课程组件。
