# SevenEndpoint 插件库

控制台插件商店的**上游目录**。每个插件是一个自包含文件夹，包含图标、元文件、插件本体与截图。

```
plugins/
├── index.json                      # 商店索引（商店启动时拉取，仓库内也有离线副本）
└── <plugin-id>/
    ├── plugin.json                 # 元文件：id / 名称 / 版本 / 类型 / 作者 / 介绍 / 主页 / 图标 / 截图
    ├── icon.png                    # 图标（256×256，透明底）
    ├── screenshots/               # 插件截图（商店详情页轮播）
    │   ├── 1.png
    │   └── 2.png
    └── body/                       # 插件本体（按类型不同）
        ├── page.json              # 功能性：声明式新增页面
        ├── modification.json     # 修改性：可逆覆盖层
        └── rules/*.txt            # 资源性：规则 / 主题 / 语言包等资源
```

## 三种插件

| 类型 | `type` | 作用 | 本体 |
|---|---|---|---|
| 功能性 | `feature` | 增加新功能，注入新的导航项与页面 | `body/page.json` |
| 修改性 | `modification` | 修改原有前端或后端（配色、文案、轮询速率等），全部为可逆覆盖 | `body/modification.json` |
| 资源性 | `resource` | 提供附加资源（规则库、主题、语言包），以并集方式合并 | `body/*` |

商店里每种类型有独立标签与配色。插件的启用 / 禁用 / 删除在「插件管理」页与**恢复环境**（崩溃诊断程序）里都能操作；修改性插件引发启动异常时，可在恢复环境里直接禁用。

## 发布一个新插件

完整流程与审核清单见 **[上架指南 PUBLISH.md](PUBLISH.md)**，页面/覆盖层开发协议见 **[开发文档 DEV.md](DEV.md)**。速览：

1. 复制任一示例目录，改 `plugin.json` 的 `id`（全局唯一，仅允许字母、数字、`.` `_` `-`）。
2. 放好 `icon.png` 与 `screenshots/*.png`；可选 `navIcon` 字段自定义侧边栏按钮图标（Segoe Fluent Icons 码点或 emoji）。
3. 按类型放好 `body/` 本体文件。
4. 运行 `python shots/_gen_index.py` 自动重新生成 `index.json`（文件清单与大小自动推导，不要手改）。
5. 提交到 `main` 分支即可，约 4 分钟后控制台商店自动可见。

`files` 必须与实际文件一致：商店离线安装时按同一清单从程序集内嵌资源读取，缺项会被跳过并在状态栏提示。

## 分类与搜索（v1.3 新增）

- `plugin.json` 与 `index.json` 均支持 `category` 字段，取值：`report`（报表）/ `appearance`（外观）/ `security`（安全）/ `tool`（工具）/ `other`（其他，缺省值）。商店会根据索引中出现过的分类自动生成类别筛选 chips，无需改宿主代码。
- 商店右上角有搜索框（防抖 250 ms），匹配名称、作者、描述、标签、分类与 id。

## 本地安装（v1.3 新增）

商店页「本地安装」按钮提供两种来源：

- **安装 .zip 扩展包**：压缩包内可以是 `plugin.json` 直接在根目录，也可以是包了一层同名文件夹（自动展平）。
- **安装扩展文件夹**：直接选择包含 `plugin.json` 的目录。

两者都走「staging → 校验 plugin.json / id → 原子提交」管线；`id` 决定落盘目录（文件夹名可以与 id 不同），重复安装即升级/修复，并保留原有禁用状态。

## 插件升级（v1.3 新增）

- 商店比较 `index.json` 中的 `version` 与本地已装版本（数字语义比较，`v1.2.0-beta` 取 `1.2.0` 参与），新版本存在时卡片显示橙色「可升级 → vX.Y.Z」徽标，详情按钮变为「升级」。
- 「插件管理」页每个插件行也会出现「升级 → vX.Y.Z」按钮，顶部显示「N 个扩展可升级」。升级即重装同 id 的新版本，禁用状态保留。

## 功能插件 page.json 自由度（v1.3 扩展）

### 行（rows）

| 字段 | 说明 |
|---|---|
| `label` / `value` / `hint` | 原有三列 |
| `type` | `metric`（默认，渲染数值行）或 `link`（渲染可点行：配 `url` 为超链接，配 `action` 为按钮） |
| `url` | `type: "link"` 时的外链地址（http/https） |
| `action` | `type: "link"` 时的内部动作，与底部动作栏同一套 kind |
| `bind` | 实时数据绑定键，设置后 `value` 被真实控制台数据替换 |

支持的 `bind` 键：`protection`（防护评分）、`protection-status`、`file-protect-status`、`blocked`（拦截计数）、`released`、`interceptions`（拦截记录数）、`notifications`、`chains`（权限链数）、`events`、`quarantine`（隔离区文件数）、`rules`（插件规则条数）、`plugins`（已装插件数）、`engine`（引擎在线状态）、`uptime`、`poll`（当前轮询间隔）。未知键回退到行自身的 `value`，不会报错。

### 区块（sections）

可选 `icon` 字段：Segoe Fluent Icons 字形（如 `\uE9D9`），显示在区块标题前。

### 动作（actions）

| `kind` | 行为 |
|---|---|
| `homepage` | 打开插件主页 |
| `export-csv` | 导出当前页面为 CSV |
| `refresh` | 重新渲染本页（刷新绑定数据） |
| `open:<tag>` | 跳转到宿主任意页面（`open:scan`、`open:plugins`、`open:store`…，与命令行 `--goto` 同一套 tag） |
| `open-plugin:<id>` | 打开另一个已启用的功能插件页面 |

### 修改性插件可覆盖的键（可触及宿主任意界面与行为，恢复环境除外）

| 键 | 取值 | 效果 |
|---|---|---|
| `accent` | `#RRGGBB` | 强调色（用户手选色优先于插件覆盖） |
| `pollRate` | `Fast` / `Normal` / `Eco` | 引擎轮询间隔 |
| `theme` | `Follow` / `Light` / `Dark` | 深浅色模式（实时切换，禁用即还原） |
| `backdrop` | `Mica` / `MicaAlt` / `Acrylic` / `None` | 窗口材质（实时切换） |
| `titleSuffix` | 任意文本 | 追加到页面标题与任务栏标题 |
| `flags.*` | `"true"` / `"false"` | 强制覆盖任意宿主行为开关（如 `privacy_enabled`） |
| `hidePages` | tag 数组 | 折叠侧边栏指定页面（`dash/about/store/plugins/dev` 受保护，永远不可隐藏） |
| `strings.*` | 任意词条 | 覆盖任意宿主文案（包括 Nav_*） |

安全边界：所有覆盖只存在于内存，禁用插件立即还原；恢复环境（崩溃诊断程序）是独立进程，从不读取这些覆盖——插件永远改不到恢复环境，这保证了坏插件总能在壳外被卸载。

## 资源插件

`body/rules/<category>[-extra].txt`：文件名映射到 Web 防护分类（`gambling`、`scam` 等，`phishing` 别名到 `scam`），`#` 开头为注释，以并集去重方式合并进规则库，不覆盖内置规则。

> 完整开发指南（从零写一个插件、全部字段、发布流程）：见 [DEV.md](DEV.md)
