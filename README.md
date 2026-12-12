# SevenEndpoint Security Console

**WinUI 3 打造的 Windows 11 安全终端** —— 单文件 EXE，零安装，开箱即用。当前版本 **v1.2.0**。

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011-blue)
![UI](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4)

## v1.2.0 亮点

-  **插件系统**：GitHub 仓库内置插件库，商店支持图标 / 截图 / 名称 / 介绍 / 作者 / 插件页面，三类插件标签筛选，一键安装（离线也能装，插件库随 EXE 内嵌）
-  **插件管理 + 恢复环境**：控制台「关于 → 恢复环境」与崩溃诊断程序里都能单独禁用 / 启用 / 删除某个插件，修改性插件引发异常时无需还原全部设置
-  **可逆覆盖层**：修改性插件改配色 / 文案 / 轮询速率全部走内存覆盖，不写 `settings.json`，禁用即还原
-  **切页体验重构**：全部 16 页启用页面缓存（状态保留、滚动/勾选/输入不丢）+ Windows 11 风格的滑动过渡动画，切页瞬时完成
-  **窗口记忆**：记住上次的位置与大小，重启精确还原；显示器拔掉后自动回中，不会丢在屏外
-  **本地查杀引擎重构**：PE 候选枚举 + 硬链接暂存分批扫描，全盘查杀不再卡死；真实进度百分比；威胁逐项勾选处置
-  **主题系统修复**：全部代码赋色改为主题跟随的动态画刷，浅色/深色切换即时重着色，16 个页面视觉审计通过
-  **体积减半**：单文件 EXE 从 175 MB 压缩至 77 MB（内嵌 SevenEngine 引擎与 ONNX 模型）
-  **18 语言全表对齐**：每种语言 572 键完整覆盖，无回退缺口

## 特性

| 模块 | 说明 |
|---|---|
| 实时防护仪表板 | 系统状态总览、通知列表、拦截事件 |
| 扫描引擎 | 本地引擎 + 云查杀联动，YARA 规则库（赌博/诈骗/成人/广告等分类） |
| 存储清理 | 自动识别大文件（归属应用）、系统缓存、更新缓存、回收站等 12 类垃圾，可勾选清理 |
| 电脑加速 | 内存释放、DNS 缓存清理、卓越性能电源计划、系统盘 TRIM、进程管理 |
| 拦截与网络防护 | Web 防护规则、下载防护、键盘防护、锁屏加固、区域策略 |
| 隔离区 | 隔离文件还原 / 删除 |
| 实用工具 | 开机自启动管理、软件卸载 |
| U盘浮窗 | 插入存储设备桌面滑入 Mica 浮窗：容量一览、全盘查杀、直接打开；可设置插入自动查杀 |
| 本地查杀 | 独立查杀页：文件 / 快速 / 全盘（勾选磁盘，可含系统目录）/ U盘四种模式，内置 SevenEngine 本地模型，真实进度百分比，威胁逐项勾选处置（隔离 / 删除 / 保留），可一键跳转云扫描 |
| 云查杀 | 引擎状态、手动扫描（大小与 PE 预检、上传进度、可取消、威胁处置）、本机扫描记录、云端历史 |
| 18 种语言 | 中 / 英 / 日 / 韩 / 法 / 德 / 西 / 俄 / 阿 / 葡 等 |
| 托盘常驻 | 右键菜单、通知 |
| 归档源码 | 设备弹窗已从产品中移除，源码与资源保留在本仓库（`Services/DevicePopups.cs` 等，不参与编译） |
| 插件商店 | GitHub `plugins/` 目录为上游，展示图标、截图、名称、介绍、作者与插件页面（GitHub / 哔哩哔哩），按功能性 / 修改性 / 资源性筛选 |
| 插件管理 | 启用 / 禁用 / 删除，恢复环境与关于页均可进入 |
| 集控（云管理） | 绑定码加入、心跳与策略下发、8 类远程命令、H.264 实时画面与远程控制（无人观看时不上传，老服务端自动回退 JPEG） |
| 崩溃上报 | 独立 CrashDiagnostics 子程序 + watchdog，内置插件管理 |

## 下载

前往 [Releases](../../releases) 下载（最新 `v1.4.0`）：

- `SevenEndpointConsole.exe` — 主程序，单文件（约 147 MB，自包含运行时，无需安装）
- `WebView2Loader.dll` — **必须与 EXE 放在同一文件夹**；缺失会报"找不到指定的模块 (0x8007007E)"
- `SevenEndpoint-FleetServer.zip` — 集控服务端（可选，自建用；Python 3 直接跑 `server.py`）
- `sevenendpoint-classwidgets2.cwplugin` — Class Widgets 2 端插件（可选；在其「插件 → 本地安装」中选择文件）
- `sevenendpoint-classisland.cipx` — ClassIsland 端插件（可选；「设置 → 插件 → 从文件安装」）
- `SevenEndpointCrashDiagnostics.exe` — 崩溃诊断辅助（可选，见 v1.2.0）

> 两个端插件也可以直接在商店里「Bridge 联动」插件详情页点下载，等价于上面两个附件。

## 系统要求

- Windows 11（Windows 10 19041+ 理论可运行，未全面测试）
- WebView2 Runtime（Win11 内置）

## 从源码构建

```bash
dotnet publish -c Release -r win-x64 \
  -p:Platform=x64 \
  -p:PublishSingleFile=true \
  -p:SelfContained=true \
  -p:WindowsAppSDKSelfContained=true
```

产物位于 `bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\publish\`。
注意：必须带 `-p:Platform=x64` 与 `-p:WindowsAppSDKSelfContained=true`，否则出 113MB 缺件版。

## 项目结构

```
├── Views/           # 页面（仪表板/扫描/清理/加速/设置/锁屏/托盘…）
├── Services/        # 业务（扫描引擎/清理扫描器/提权/网络防护/本地化…）
├── ViewModels/      # 图标工厂 / 字符串视图模型
├── Controls/        # StatCard 等通用控件
├── Theme/           # 主题资源字典
├── Assets/          # 图标、YARA 规则库
├── plugins/         # GitHub 插件库（商店上游：index.json + 每个插件的图标/截图/元文件/本体）
├── Services/Plugins/# 插件仓库、商店客户端、运行时宿主
├── CrashDiagnostics/ # 崩溃诊断子程序（恢复环境，可管理插件）
└── echo-cave/       # 回声洞文本库（独立仓库，submodule）
```

## 插件系统

商店上游就是仓库根目录的 [`plugins/`](plugins/README.md) 目录，每个插件一个自包含文件夹：

```
plugins/
├── index.json                 # 商店索引（含每个插件的完整文件清单）
├── com.newera.endpoint-health/    # 功能性：新增「终端健康周报」页面
├── com.newera.stealth-shell/      # 修改性：覆盖强调色 / 文案 / 轮询速率
└── com.newera.cn-threat-rules/    # 资源性：合并 142 条中文威胁规则
    ├── plugin.json             # 元文件：id / 名称 / 版本 / 类型 / 作者 / 介绍 / 主页
    ├── icon.png                # 图标
    ├── screenshots/*.png       # 插件截图（商店详情页轮播）
    └── body/                   # 插件本体
```

| 类型 | `type` | 作用 | 本体 |
|---|---|---|---|
| 功能性 | `feature` | 增加新功能，自动注入导航项与页面 | `body/page.json` |
| 修改性 | `modification` | 修改原有前端或后端（配色、文案、轮询速率），全部可逆 | `body/modification.json` |
| 资源性 | `resource` | 提供规则库 / 主题 / 语言包，以并集合并 | `body/*` |

商店优先从 `raw.githubusercontent.com` 拉最新索引，网络不通时自动使用 EXE 内嵌的**同一份**插件库，图标、截图、本体照常可装。插件装到 `%LOCALAPPDATA%\SevenEndpoint\Plugins\<id>\`，启用状态用一个 `.disabled` 标记文件表示，因此崩溃诊断程序（独立进程）不需要读主程序的配置就能管理插件。索引里 `ai: true` 的条目（AI 开发插件）默认不在商店展示，需在搜索框旁打开「显示 AI 产物」开关（默认关），开启后卡片带 `AI` 徽标。

启用 / 禁用 / 删除有三个入口：控制台工具组「插件管理」、关于页「恢复环境 · 插件管理」、以及崩溃后弹出的恢复环境窗口。修改性插件的覆盖只存在于内存，禁用即还原，永远不会污染 `settings.json`。

插件开发文档（三种类型、页面声明协议、修改性覆盖层）：[`plugins/DEV.md`](plugins/DEV.md)。插件上架指南（从目录结构到商店发布的完整流程与审核清单）：[`plugins/PUBLISH.md`](plugins/PUBLISH.md)。侧边栏按钮图标可通过 `plugin.json` 的 `navIcon` 字段自定义（Segoe Fluent Icons 码点或 emoji，不填则用插件 `icon.png`）。

## 许可

[MIT](LICENSE) © 2026 新启年工作室 (NewEra Studio)

> **命名变更（v1.2.1 · 2026-12-06）**：功能名「设备接入」→「集控」；云端空间「我的空间 / 云空间」→「云管理」；接入凭证「集控码 / 团队码」→「绑定码」；「加入团队」→「申请加入」；「退出组织 / 退出团队」→「退出云管理」。Windows 客户端 18 种语言与本文档已全部同步。客户端集控地址写死为 `https://sevenep.newera2625.top`，客户端内无任何修改入口（Web 工作台的 API 地址设置仅影响网页自身）。
