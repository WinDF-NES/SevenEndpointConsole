# SevenEndpoint Security Console

**WinUI 3 打造的 Windows 11 安全终端** —— 单文件 EXE，零安装，开箱即用。当前版本 **v1.1.0**。

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011-blue)
![UI](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Windows%20App%20SDK-0078D4)

## v1.1.0 亮点

- 🖥️ **切页体验重构**：全部 16 页启用页面缓存（状态保留、滚动/勾选/输入不丢）+ Windows 11 风格的滑动过渡动画，切页瞬时完成
- 🪟 **窗口记忆**：记住上次的位置与大小，重启精确还原；显示器拔掉后自动回中，不会丢在屏外
- 🛡️ **本地查杀引擎重构**：PE 候选枚举 + 硬链接暂存分批扫描，全盘查杀不再卡死；真实进度百分比；威胁逐项勾选处置
- 🎨 **主题系统修复**：全部代码赋色改为主题跟随的动态画刷，浅色/深色切换即时重着色，16 个页面视觉审计通过
- 📦 **体积减半**：单文件 EXE 从 175 MB 压缩至 77 MB（内嵌 SevenEngine 引擎与 ONNX 模型）
- 🌍 **18 语言全表对齐**：每种语言 572 键完整覆盖，无回退缺口

## 特性

| 模块 | 说明 |
|---|---|
| 🛡️ 实时防护仪表板 | 系统状态总览、通知列表、拦截事件 |
| 🧬 扫描引擎 | 本地引擎 + 云查杀联动，YARA 规则库（赌博/诈骗/成人/广告等分类） |
| 🗑️ 存储清理 | 自动识别大文件（归属应用）、系统缓存、更新缓存、回收站等 12 类垃圾，可勾选清理 |
| 🚀 电脑加速 | 内存释放、DNS 缓存清理、卓越性能电源计划、系统盘 TRIM、进程管理 |
| 🚫 拦截与网络防护 | Web 防护规则、下载防护、键盘防护、锁屏加固、区域策略 |
| 📦 隔离区 | 隔离文件还原 / 删除 |
| 🧰 实用工具 | 开机自启动管理、软件卸载 |
| 🔌 U盘浮窗 | 插入存储设备桌面滑入 Mica 浮窗：容量一览、全盘查杀、直接打开；可设置插入自动查杀 |
| 🛡️ 本地查杀 | 独立查杀页：文件 / 快速 / 全盘（勾选磁盘，可含系统目录）/ U盘四种模式，内置 SevenEngine 本地模型，真实进度百分比，威胁逐项勾选处置（隔离 / 删除 / 保留），可一键跳转云扫描 |
| ☁️ 云查杀 | 引擎状态、手动扫描（大小与 PE 预检、上传进度、可取消、威胁处置）、本机扫描记录、云端历史 |
| 🌐 18 种语言 | 中 / 英 / 日 / 韩 / 法 / 德 / 西 / 俄 / 阿 / 葡 等 |
| 🪟 托盘常驻 | 右键菜单、通知 |
| 🗃️ 归档源码 | 设备接入弹窗已从产品中移除，源码与资源保留在本仓库（`Services/DevicePopups.cs` 等，不参与编译） |
| 💥 崩溃上报 | 独立 CrashDiagnostics 子程序 + watchdog |

## 下载

前往 [Releases](../../releases) 下载：

- `SevenEndpointConsole.exe` — 主程序，单文件（约 209 MB，自包含运行时，无需安装）
- `SevenEndpointCrashDiagnostics.exe` — 崩溃诊断辅助（可选）
- `使用说明.txt` — 使用说明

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
├── CrashDiagnostics/ # 崩溃诊断子程序
└── echo-cave/       # 回声洞文本库（独立仓库，submodule）
```

## 许可

[MIT](LICENSE) © 2026 新启年工作室 (NewEra Studio)
