# SevenEndpoint 联动（ClassIsland 端）

让 ClassIsland 直接读取本机 SevenEndpoint 控制台的防护状态，并把扫描进度做成提醒和桌面组件。

## 前置条件

1. 本机已安装并运行 SevenEndpoint 控制台（v1.2.0+）。
2. 控制台内已开启本机 Bridge：插件页「ClassIsland 联动助手」→「开启 Bridge」，或设置里把 `bridge` 标志设为 `true`。
3. Bridge 默认只监听 `127.0.0.1:29527`，不对外网开放。改过端口时，给 ClassIsland 进程设置环境变量 `SEVENENDPOINT_BRIDGE_PORT=<你的端口>`。

## 功能

- **桌面组件（6 个，各显示一项仪表盘数据）**：主界面组件库中出现 6 个独立组件，按需挑选拖到桌面：
  - 「SevenEndpoint 安全状态」（盾形图标）— 防护状态
  - 「SevenEndpoint 引擎状态」（闪电图标）— 实时引擎运行中 / 已关闭
  - 「SevenEndpoint 拦截 / 隔离」（禁止图标）— 累计拦截数与隔离数
  - 「SevenEndpoint 实时扫描」（放大镜图标）— 扫描中显示百分比与已查/总数，空闲显示「空闲」
  - 「SevenEndpoint Bridge 端口」（链接图标）— Bridge 当前端口
  - 「SevenEndpoint 状态地址」（地球图标）— /api/status 完整 URL
- **防护通知提醒**：设置 → 提醒 → 提醒提供方 中出现「SevenEndpoint 防护通知」。点开设置可选择要提醒的类别：
  - 扫描进度（可设间隔：5 / 10 / 25 / 50%）
  - 扫描结果（安全 / 发现威胁 / 已取消）
  - 发现威胁（立即提醒）
  - Bridge 离线（默认关闭）
- **测试通知**：在控制台的「ClassIsland 联动助手」插件功能页 →「联动调试」区输入标题正文后点「发送测试通知」，本提供方会立即弹出一条测试提醒，用于验证联动是否打通。

## 说明

- 控制台未运行或 Bridge 未开启时，组件显示「未连接」，提醒保持静默，不影响 ClassIsland 其它功能。
- 本插件只读取本机状态，不上传任何数据，也不修改防护策略。
- 源码与问题反馈：https://github.com/WinDF-NES/SevenEndpointConsole
