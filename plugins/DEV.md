# SevenEndpoint 插件开发指南（DEV.md）

> 从零写一个能上架插件商店的扩展。三种插件类型、全部可写字段、测试与发布流程，一篇讲完。
> 配套示例：本仓库 `plugins/` 下的 15 个真实插件，全部字段均有可用参照。

---

## 1. 总览

插件是**声明式**的：没有可执行代码，全部能力来自 `plugin.json` + body 声明文件，宿主解析后渲染/应用。因此插件崩溃不了宿主——最坏的结局是写错 JSON 被忽略。

| 类型 | `type` | 能力 | 参照 |
|---|---|---|---|
| 功能性 | `feature` | 新增一个侧边栏页面（实时数据 + 按钮 + 链接） | `com.newera.live-overview`、`com.windf.sysinfo` |
| 修改性 | `modification` | 可逆地覆盖宿主外观与行为（主题/材质/强调色/隐藏页面/文案/开关/轮询） | `com.windf.midnight`、`com.newera.focus-mode` |
| 资源性 | `resource` | 向 Web 防护规则库合并扩展域名规则 | `com.windf.phish-rules`、`com.newera.ads-rules` |

**安全边界**（宿主强制，声明也无效）：
- 恢复环境是独立进程，任何插件都触不到；
- `hidePages` 永远无法隐藏 `dash / about / store / plugins / dev`——坏插件必须能被卸载；
- 插件不写 `settings.json`：修改性插件的覆盖只存在于内存，禁用即还原。

---

## 2. 目录结构

```
plugins/
  com.windf.midnight/          ← 目录名随意，id 才是唯一键
    plugin.json                ← 必须：清单
    icon.png                   ← 推荐：256×256 PNG，圆角底板自带
    screenshots/1.png          ← 可选：720×405 商店预览图
    body/
      page.json                ← feature 必需：页面声明
      modification.json        ← modification 必需：覆盖声明
      rules/xxx-extra.txt      ← resource 必需：规则文件
```

## 3. plugin.json 清单字段

| 字段 | 必需 | 说明 |
|---|---|---|
| `id` | ✅ | 全局唯一，习惯用 `com.<作者>.<名称>`；决定本地落盘目录 |
| `name` | ✅ | 商店与侧边栏显示名 |
| `version` | ✅ | 语义化版本，与商店 `index.json` 比较触发「可升级」 |
| `type` | ✅ | `feature` / `modification` / `resource` |
| `category` | ✅ | `report` / `appearance` / `security` / `tool` / `other`（决定商店分类 chip） |
| `author` | ✅ | 商店卡片署名行 |
| `description` | ✅ | 商店卡片描述（3 行内截断） |
| `homepage` / `homepageLabel` | 可选 | 详情页外链按钮 |
| `icon` | 可选 | 相对路径图标 |
| `navIcon` | 可选 | **侧边栏注入按钮的自定义图标**：单个 Segoe Fluent Icons 字符（JSON 写 `\uE9F5` 转义，[官方码点表](https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font)）或任意 emoji。优先级：`navIcon` → 插件 `icon.png` → 默认地球图标 |
| `screenshots` | 可选 | 相对路径数组，详情页轮播 |
| `tags` | 可选 | 参与商店搜索 |
| `minVersion` | 可选 | 要求的宿主最低版本 |
| `ai` | 可选 | `true` = **AI 开发产物**。商店默认隐藏这类插件，仅当搜索框旁的「显示 AI 产物」开关打开（默认关）时才出现在货架与分类 chip 中；开启后卡片署名行带 `AI` 徽标。搜索仍会覆盖这些条目（开关关闭时同样被过滤） |

---

## 4. 功能性插件：body/page.json

页面 = 标题 + 若干区块 + 底部动作栏。

```json
{
  "title": "页面标题",
  "subtitle": "副标题",
  "sections": [
    {
      "title": "区块标题",
      "icon": "\uE946",
      "rows": [
        { "label": "防护评分", "bind": "protection", "hint": "说明文字" },
        { "label": "GitHub ↗", "type": "link", "url": "https://…", "hint": "外部链接" },
        { "label": "切深色", "type": "link", "action": "set-theme:Dark", "hint": "内跳动作" }
      ]
    }
  ],
  "actions": [
    { "label": "打开扫描", "kind": "open:scan" },
    { "label": "导出 CSV", "kind": "export-csv" }
  ]
}
```

### 4.1 行（rows）字段

| 字段 | 说明 |
|---|---|
| `label` | 左列文字 |
| `value` | 右列默认值（被 `bind` 覆盖） |
| `hint` | 右列下方小字 |
| `type` | `metric`（默认，数值行）或 `link`（按钮行） |
| `url` | `type:"link"` 时的外部地址（http/https） |
| `action` | `type:"link"` 时的内跳动作，见 4.3 |
| `bind` | 实时数据绑定键，见 4.2 |

### 4.2 `bind` 实时数据键（32 个）

| 键 | 含义 |
|---|---|
| `protection` | 防护评分 |
| `protection-status` | 防护状态文字 |
| `file-protect-status` | 文件防护开关状态 |
| `blocked` / `released` | 拦截 / 放行计数 |
| `interceptions` | 拦截记录条数 |
| `notifications` | 通知条数 |
| `chains` | 权限链条目数 |
| `events` | 事件数 |
| `quarantine` | 隔离区文件数 |
| `rules` | 插件贡献的规则条数 |
| `plugins` | 已装插件数 |
| `engine` | 引擎在线状态 |
| `uptime` | 本次运行时长 |
| `poll` | 当前轮询间隔 |
| `version` | 控制台程序集版本 |
| `channel` | 更新通道（Ga/Preview/Exp） |
| `theme` | 当前主题（深色/浅色） |
| `backdrop` | 当前材质 |
| `accent` | 当前强调色十六进制 |
| `language` | 当前语言 ID |
| `cpu` | CPU 占用（缓存 2 秒，仪表盘友好） |
| `ram` | CPU 占用（`cpu` 的别名） |
| `ram-percent` | 内存占用百分比 |
| `ram-used` / `ram-free` | 内存已用 / 可用（人类可读） |
| `disk-free` | 系统盘剩余空间 |
| `recycle` | 回收站体积 |
| `cleaning` | 清理引擎状态（清理中 / 空闲） |
| `bridge-port` / `bridge-url` | 联动 Bridge 端口与状态地址 |

未知键回退到行自身 `value`，不报错。

此外还有三个**通配键**，任何键名都可读：

| 键 | 含义 |
|---|---|
| `flag:<key>` | 读取任意行为开关（`AppSettings.Flag`），显示为已启用/已禁用 |
| `setting:<key>` | 读取修改性插件覆盖表的原始条目（theme/backdrop/accent/…） |

### 4.3 动作（actions 与 link 行的 `action` 通用）

| `kind` | 行为 |
|---|---|
| `open:<tag>` | 跳转宿主任意页面，tag 与 `--goto` 相同（`scan` `quar` `cleanup` `boost` `cloud` `tool-autorun` `tool-uninstall` `inter` `chains` `notis` `events` `logs` `perm` `set` `plugins` `store`…） |
| `open-plugin:<id>` | 打开另一个已启用的功能插件页面 |
| `open-url:<http(s)地址>` | 浏览器打开外部链接 |
| `set-theme:<Follow\|Light\|Dark>` | 切换主题（立即生效并持久化） |
| `set-backdrop:<Mica\|MicaAlt\|Acrylic\|None>` | 切换材质（立即生效并持久化） |
| `set-accent:<#RRGGBB>` | 切换强调色（立即生效并持久化） |
| `set-language:<语言ID>` | 切换整壳语言（如 `zh-CN`、`en-US`） |
| `set:<键>=<值>` | 通用设置：`theme` / `backdrop` / `accent` / `language` / `pollRate` / `flag:<key>` |
| `run:<exe 参数>` | 启动任意进程（`exe [参数]`，ShellExecute 规则）——插件页面可以驱动机器上的任何程序 |
| `copy:<文字或 bind 键>` | 解析后复制到剪贴板 |
| `homepage` | 打开插件主页 |
| `refresh` | 重新渲染本页（刷新绑定数据） |
| `export-csv[:<插件id>]` | 把页面数据导出为 CSV（可指定另一插件） |
| `clean-now` | **立即清理垃圾**：跑默认选中类目的扫描+清理，完成后推送通知并回显释放体积 |
| `boost-now` | **内存提速**：修剪后台进程工作集，完成后推送通知 |
| `notify:<标题>\|<正文>` | 推送一条本地通知进控制台通知流（正文可省略） |

所有动作跑同一条引擎（`PluginActions`），页面、仪表盘小组件、XAML 自绘卡、Bridge 命令全走它。

### 4.4 仪表盘小组件：body/widgets.json（首页小组件化）

功能插件可以往**首页仪表盘**钉卡片。每个启用的功能插件贡献 0..N 张，按 `order` 排序、按 `span` 排行；禁用即消失。

```json
[
  { "id": "recycle", "title": "回收站", "icon": "", "type": "stat",
    "bind": "recycle", "span": 1, "order": 10 },
  { "id": "cpu", "title": "CPU 占用", "type": "progress", "bind": "cpu" },
  { "id": "quick", "title": "一键操作", "type": "buttons",
    "buttons": [ { "label": "清理垃圾", "action": "clean-now" } ] },
  { "id": "custom", "title": "完全体", "type": "xaml", "span": 2,
    "xaml": "body/widget-clean.xaml" }
]
```

| 字段 | 说明 |
|---|---|
| `id` / `title` / `subtitle` / `icon` | 卡片标识与头部（icon 为 Segoe Fluent Icons 字形） |
| `type` | `stat`（大数值）/ `progress`（进度条）/ `list`（行表）/ `buttons`（动作条）/ `xaml`（自由 UI） |
| `bind` / `value` | 实时绑定键 / 静态回退值 |
| `max` | progress 进度上限（默认 100） |
| `rows` | list 行：`label` + `bind`/`value`，或 `label` + `action`（渲染成按钮） |
| `buttons` | buttons 卡的动作条，`label` + `action`（同 4.3 引擎） |
| `xaml` | 插件内 XAML 文件相对路径 |
| `span` | 宽度格数 1..4（1=四分之一，2=半宽，4=整行） |
| `order` | 全局排序键 |

**`xaml` 类型 = 完全自由 UI**：宿主用 `XamlReader.Load` 加载插件给的整棵 XAML 树——任意布局、任意控件、`{ThemeResource ...}` 画刷可用，无 DLL 无代码。接线靠 Tag 约定：任何元素 `Tag` 以动作前缀开头（`open:` `set:` `run:` `clean-now` `notify:` …），宿主自动把 `Button`/`HyperlinkButton` 的 Click、`ToggleSwitch` 的 Toggled（Tag 写 `set:<key>`，开关状态即值）、其他元素的 Tapped 接到动作引擎。坏 XAML 只丢弃该卡，宿主不倒。

---

## 5. 修改性插件：body/modification.json

修改性插件可以**随意修改 SevenEndpoint 的任何内容**：文字、颜色、材质、设置、侧栏、窗口标题、语言，乃至给画刷表里塞新键。`overrides` 下的每个键都是**可逆覆盖层**——启用即生效，禁用即还原，永不写 `settings.json`。

```json
{
  "overrides": {
    "theme": "Dark",
    "backdrop": "Acrylic",
    "accent": "#3D6EFF",
    "pollRate": "Eco",
    "titleSuffix": " · 深空",
    "flags": { "privacy_enabled": "true" },
    "hidePages": ["cloud", "tool-uninstall", "tool-autorun"],
    "strings": { "Dash_Protection": "防护状态（青少年模式）" },
    "settings": {
      "windowTitle": "SevenEndpoint 深空控制台",
      "language": "zh-CN",
      "theme": "Dark",
      "flag:quiet_start": "true"
    },
    "resources": {
      "Accent": "#3D6EFF",
      "Panel": "#CC1B1E27",
      "Bg": "#00000000",
      "Muted": "#9EFFFFFF",
      "MyCustomBrush": "#FF112233"
    }
  }
}
```

| 键 | 取值 | 行为 |
|---|---|---|
| `theme` | `Follow` / `Light` / `Dark` | 实时切换深浅色 |
| `backdrop` | `Mica` / `MicaAlt` / `Acrylic` / `None` | 实时切换材质 |
| `accent` | `#RRGGBB` | 覆盖强调色（用户手动选过色则用户优先） |
| `pollRate` | `Fast` / `Normal` / `Eco` | 引擎轮询间隔 |
| `titleSuffix` | 任意文字 | 追加到页面标题与任务栏标题 |
| `flags.<key>` | `"true"` / `"false"` | 强制覆盖任意行为开关（如 `privacy_enabled`） |
| `hidePages` | tag 数组 | 折叠侧边栏任意入口，**包括商店与管理页**——恢复环境（独立进程）永远能停用插件，所以藏掉卸载入口也藏不坏宿主 |
| `strings.<词条>` | 任意文字 | 覆盖宿主本地化词条（如 `Dash_Protection`、`Nav_*`） |
| `settings.<键>` | 任意值 | **自由设置覆盖表**：键原样进入插件覆盖层，宿主按需消费（`windowTitle` 改窗口标题、`language` 切语言（需为已注册语言 ID）、`theme`/`backdrop`/`accent`/`pollRate` 同上、`flag:<key>` 写行为开关……以后新增的旋钮自动可被覆盖，无需改协议） |
| `resources.<键>` | `#RGB` / `#RRGGBB` / `#AARRGGBB` | **任意画刷覆盖**：改写 Theme.xaml 调色板里的任何键（`Bg` `Panel` `Text` `Muted` `Border` `Accent` `Sidebar`…），不存在的键会作为新画刷注册；整壳实时重绘，禁用即逐键还原 |

多个修改性插件同时启用时后装者覆盖先装者；同类键冲突不做仲裁，请在自己的插件里写清说明。

---

## 6. 资源性插件：body/rules/

文件名映射规则分类：`<分类>-extra.txt` → `gambling` `scam` `phishing`（别名到 scam）等。`#` 开头为注释，每行一个域名，以**并集去重**合并进内置规则库——不覆盖任何内置条目；禁用插件即从规则库移除，无需重启。

---

## 7. 测试与发布

### 本地测试（三选一）

1. **直接拷贝**：把插件目录（去掉 `screenshots/`）拷到 `%LOCALAPPDATA%\SevenEndpoint\Plugins\<id>\`，重启控制台。
2. **商店「本地安装」**：把目录压成 zip（或直接选文件夹）从商店页安装——生产路径，会走完整校验。
3. **zip 结构**：`plugin.json` 可在压缩包根目录，或包一层同名文件夹（自动展平）。

### 上架商店

1. 在 `plugins/` 下建好完整插件目录；
2. 跑 `python shots/_gen_index.py`——它会读取每个 `plugin.json` 自动重建 `index.json`（文件清单 + 体积，`ai` 等 manifest 字段原样带入索引）；
3. 提交推送 `main`，商店约 5 分钟后拉到新索引（raw CDN 缓存）；
4. 升级版本时改 `plugin.json` 的 `version` 并重跑第 2 步，老用户商店卡片出现「可升级」徽标。

**关于 AI 产物**：商店把 `ai: true` 的条目视为 AI 开发插件（当前索引中为 `NewEraAgent` / `一只大肥鱼` 署名的 30 个）。它们默认不出现在商店首页，只有用户打开搜索框旁的「显示 AI 产物」开关才会显示；「全部 / 分类」chip 行也会随之隐藏只含 AI 插件的分类，避免出现空货架。该偏好持久化在设置里，重启保留。

### 图标与截图规格

- `icon.png`：256×256，圆角底板配色任意，宿主会再裁圆角；
- `screenshots/*.png`：720×405，商店详情页 FlipView 轮播。

---

## 8. 完整最小示例

「Hello 页」功能插件，两个文件即可上架：

`plugins/com.example.hello/plugin.json`
```json
{
  "id": "com.example.hello",
  "name": "Hello 页",
  "version": "1.0.0",
  "type": "feature",
  "category": "other",
  "author": "你的名字",
  "description": "最小功能插件示例。",
  "icon": "icon.png",
  "tags": ["示例"]
}
```

`plugins/com.example.hello/body/page.json`
```json
{
  "title": "Hello",
  "subtitle": "我的第一个插件",
  "sections": [
    { "title": "实时数据", "rows": [
      { "label": "拦截", "bind": "blocked" },
      { "label": "版本", "bind": "version" }
    ]}
  ],
  "actions": [ { "label": "打开仪表板", "kind": "open:dash" } ]
}
```

---

## 9. 字段速查（打印 friendly）

- **feature**：`title` `subtitle` `sections[].{title,icon,rows[].{label,value,hint,type,url,action,bind}}` `actions[].{label,kind}`
- **modification**：`overrides.{theme,backdrop,accent,pollRate,titleSuffix,flags{},hidePages[],strings{}}`
- **resource**：`body/rules/<分类>-extra.txt`

---

## 10. ClassIsland 联动 Bridge（本机 HTTP API）

控制台内置一个 **localhost Bridge**，其他程序（ClassIsland 插件、脚本、任何本机进程）可以直接读写。默认关闭；开启方式三选一：

- 插件 overlay：`"flags": { "bridge": "true" }`
- 插件动作：按钮 `"action": "set:flag:bridge=true"`
- 设置页任意自定义 flag 开关（键名 `bridge`）

端口用插件覆盖键 `bridgePort`（默认 **29527**）。只绑 `127.0.0.1`，永不监听外网。

| 端点 | 说明 |
|---|---|
| `GET /` | 能力说明（端点与动作清单） |
| `GET /api/status` | 状态快照 JSON：版本、防护状态、拦截/通知/隔离计数、CPU、内存%、回收站体积、自动清理状态、实时扫描进度（`scan`） |

`scan` 字段是三类扫描（本地引擎 / 下载守卫 / U 盘）汇聚的**当前进度快照**，ClassIsland 轮询即可显示实时通知：

```json
"scan": {
  "active": true, "source": "engine", "percent": 42,
  "checked": 840, "total": 2000, "threats": 1,
  "current": "C:\\Users\\...", "phase": "scan", "verdict": ""
}
```

`source` 取值 `engine` / `guard` / `usb`；`active=false` 时读 `verdict`（`clean` / `threats` / `canceled` / `error` / `blocked`）判断本次结果。15 秒无 producer 上报会自动转 inactive，扫描崩溃不会卡住状态。
| `GET /api/plugins` | 已装插件列表（id/名称/版本/类型/启停） |
| `POST /api/command` | `{"cmd":"open:scan"}` —— 执行任意 4.3 动作（与按钮同管线，UI 线程） |

**ClassIsland 接入示例**：ClassIsland 插件里 `HttpClient` 每 2 秒 `GET http://127.0.0.1:29527/api/status`，把 `protectionStatus` 显示在桌面卡片；触发器绑定 `POST /api/command {"cmd":"clean-now"}` 一键清理。C# 示例：

```csharp
var status = await new HttpClient()
    .GetFromJsonAsync<BridgeStatus>("http://127.0.0.1:29527/api/status");
await new HttpClient().PostAsJsonAsync("http://127.0.0.1:29527/api/command",
    new { cmd = "open:cloud" });
```

**现成的 ClassIsland 端插件**：`plugins/com.windf.bridge-link/classisland/` 是一个完整的 ClassIsland 2.x 插件源码（**net8.0 + Avalonia + ClassIsland.PluginSdk 2.1.0.1**，与本机 ClassIsland 2.1.0.1 完全匹配；用更高版本 SDK 编译会因 `ClassIsland.Core` 程序集版本不一致而加载失败）。它已经实现：

- **防护通知提醒提供方**：轮询 `/api/status`，按用户自选类别弹提醒 —— 扫描进度（间隔 5/10/25/50% 可调）、扫描结果（安全 / 发现威胁 / 取消）、发现威胁即时告警、Bridge 离线（默认关）。对应 `ScanProgressNotificationProvider`（`NotificationProviderBase<ScanNotificationSettings>` + 代码构建的设置面板 `ScanNotificationSettingsControl`，经 `AddNotificationProvider<T, TControl>` 注册）。
- **安全状态桌面小组件**：在 ClassIsland 主界面显示防护状态 / 引擎 / 拦截统计 / 实时扫描百分比，对应 `SecurityStatusComponent`（`AddComponent` 注册）。
- **测试通知**：控制台任意入口执行 `test-notify:<标题>|<正文>`（插件详情页调试区、Bridge `/api/command`、小组件按钮均可），会写入 `/api/status` 的 `testNotification` 字段（自增 id），端插件看到新 id 即弹提醒。
- **README.md 随 cipx 分发**：ClassIsland 插件详情页的「概览」直接渲染它，缺这个文件详情页会报「无法加载文档」。

商店里 `com.windf.bridge-link` 详情页的「下载 ClassIsland 端插件」按钮会把 `sevenendpoint-classisland.cipx` 下载到「下载」文件夹；在 ClassIsland「设置 → 插件 → 从文件安装」选择它即可。端口非默认 29527 时，给 ClassIsland 进程设环境变量 `SEVENENDPOINT_BRIDGE_PORT=<端口>`。

## 11. 自动清理垃圾（host 能力，插件可驱动）

自动清理是宿主内置服务（`AutoCleanService`）：后台定时跑默认类目的扫描+清理，结果推送通知，时间戳记录在 `%LOCALAPPDATA%\SevenEndpointautoclean.stamp`。默认关闭，插件可这样驱动：

- overlay 强开：修改性插件 `"flags": { "autoClean": "true" }` + `"settings": { "autoCleanHours": "12" }`
- 页面/小组件按钮：`"action": "set:flag:autoClean=true"`、`"action": "set:autoCleanHours=12"`、`"action": "clean-now"`
- `clean-now` 是手动触发，不写周期戳；定时跑才写

安全边界与清理页一致：只清扫描器已知根目录下、默认选中的缓存类目，用户文件永不自动删除。

---

## 12. 示例插件 com.windf.cleaner（照抄起点）

仓库 `plugins/com.windf.cleaner/` 是上面全部能力的完整示例：首页 6 张小组件（stat / 2×progress / buttons / list / XAML 卡）、清理页（实时绑定 + clean-now / boost-now / 自动清理开关）、通知演示。装上即见，是二次开发最好的抄写起点。

---

## 13. 安装 / 卸载 / 启停后的重启提示

商店和管理页的**安装、卸载、启用、禁用**操作成功后会弹出提示：“插件改动需要重启控制台才能全部生效”，可选 **立刻重启**（复用托盘重启路径，正确释放单实例互斥锁）或 **稍后重启**。选“稍后”后，侧栏左下角出现一个带刷新图标和**待重启改动次数**的快捷按钮，点它即重启。插件的 `set:<key>=<value>` 动作里非布尔值（如 `autoCleanHours=12`、`bridgePort=30000`）会写入 `%LOCALAPPDATA%\SevenEndpoint\plugin-prefs.json`，不会随重启丢失。

宣传图规格：`screenshots/1.png` 建议 1280×720 独立主题横图（仓库 15 个插件已各配一版，见 `shots/_gen_promos.py` 与 `shots/_gen_new_plugin_art.py` 生成脚本），不要多个插件复用同一张页面截图。
