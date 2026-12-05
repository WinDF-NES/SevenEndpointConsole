# SevenEndpoint 插件上架指南

从写完插件到出现在所有用户的插件商店里，完整流程一遍过。开发协议（三种插件类型、22 个绑定键、9 种动作、修改性覆盖层）见 [`DEV.md`](DEV.md)，本文只讲**上架**。

---

## 1. 上架条件自查

| 项 | 要求 |
|---|---|
| 插件 id | `com.<作者或组织>.<名称>`，只允许 `a-z 0-9 . _ -`，长度 2–64，**上架后不可更改**（id 是安装目录名与更新判定的主键） |
| `plugin.json` | 字段完整且 JSON 合法；`id` 与文件夹名**完全一致** |
| 图标 | `icon.png`，256×256，透明底，扁平风格；商店卡片与侧边栏都会用到 |
| 截图 | `screenshots/1.png`（至少 1 张，建议 2–3 张，1264×720 或相近比例） |
| 本体 | `body/` 按类型放 `page.json` / `modification.json` / 规则文件 |
| 版本号 | 语义化 `x.y.z`；商店用它判定更新（数字前缀比较，`1.2.0-beta` 按 `1.2.0` 算） |
| 兼容性 | `minVersion` 填你实测通过的最低控制台版本（如 `1.2.0`） |

## 2. 目录与文件清单

```
plugins/<plugin-id>/
├── plugin.json
├── icon.png
├── screenshots/
│   ├── 1.png
│   └── 2.png
└── body/
    └── page.json            # 或 modification.json / rules/
```

`plugin.json` 示例：

```json
{
  "id": "com.windf.sysinfo",
  "name": "系统信息中心",
  "version": "1.0.0",
  "type": "feature",
  "category": "tool",
  "author": "WinDF-NES",
  "description": "一句话介绍，显示在商店卡片上。",
  "homepage": "https://github.com/...",
  "homepageLabel": "GitHub",
  "icon": "icon.png",
  "navIcon": "\uE9F5",
  "tags": ["系统", "信息"],
  "minVersion": "1.3.0"
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` / `name` / `version` / `type` / `author` / `description` | ✅ | 商店卡片与详情页展示 |
| `category` | 建议 | `report` / `appearance` / `security` / `tool`，缺省归入「其他」 |
| `homepage` / `homepageLabel` | 建议 | 详情页「插件主页」按钮 |
| `icon` | 建议 | 默认 `icon.png` |
| `navIcon` | 可选 | **侧边栏注入按钮的自定义图标**：一个 Segoe Fluent Icons 字符（JSON 里写 `\uE9F5` 这类码点转义）或任意 emoji。不填则用插件自己的 `icon.png`，再不行用默认地球图标 |
| `tags` | 可选 | 卡片上显示的标签（最多取 3 个） |
| `minVersion` | 建议 | 低于该版本的控制台不显示安装按钮 |
| `ai` | 可选 | `true` = AI 开发产物。商店**默认隐藏**，仅当用户打开搜索框旁的「显示 AI 产物」开关（默认关）时才展示，开启后卡片署名行带 `AI` 徽标 |
| `screenshots` | 由索引生成器从文件推导 | 见第 3 步 |

## 3. 生成商店索引（不要手改 index.json）

`index.json` 由生成器从各插件目录的 `plugin.json` 自动推导，元数据（作者、标签、文件清单、大小）**不会漂移**：

```bash
python shots/_gen_index.py
```

生成器会为每个插件目录：
- 读取 `plugin.json`，合并 `category` / `tags`
- 递归列出全部文件写入 `files` 清单（含图标与截图）
- 统计总字节写入 `size`
- 写出 `path`（商店下载前缀）与 `updated` 时间戳

生成后**在本地跑一遍控制台**确认商店卡片、详情页、安装、启用全链路正常，再提交。

## 4. 提交与发布

1. 新增/变更只允许出现在 `plugins/<你的插件>/` 与 `plugins/index.json`
2. 提交并推送到 `main`：

   ```bash
   git add plugins/<plugin-id> plugins/index.json
   git commit -m "plugins: add <plugin-id> v1.0.0"
   git push origin main
   ```

3. 推送后约 **4 分钟**（raw CDN 传播时间）商店即生效；控制台商店页点「刷新」即可拉到
4. 已装用户的更新提示：把 `version` 提高后重新生成索引并推送，管理页会出现「有可用更新」

EXE 内嵌一份插件库的离线副本（构建时打包 `plugins/`），所以即便 GitHub 不通或被墙，商店照常可装。在线索引拉取失败时自动走镜像（gh-proxy.com / ghproxy.net），再失败回落内嵌副本。

## 5. 更新已有插件

| 场景 | 操作 |
|---|---|
| 改 `body/` 内容或图标 | 改文件 → 提高 `version` → `python shots/_gen_index.py` → 提交推送 |
| 改名称 / 描述 / 截图 | 改 `plugin.json` 或截图 → 重新生成索引 → 推送（不需要提版本号，但建议顺手提） |
| 下架 | 从 `index.json` 的 `plugins` 数组移除条目（重新生成）→ 推送。已装用户不受影响，仍可在管理页删除 |

## 6. 审核清单（推送前过一遍）

- [ ] `plugin.json` 的 `id` 与文件夹名一致，且符合命名规则
- [ ] `icon.png` 存在、256×256 透明底
- [ ] 至少一张截图，内容真实反映插件运行效果
- [ ] `minVersion` 已填实测通过的版本
- [ ] 功能插件：`page.json` 里每个 `bind` / `action` 在最新版控制台实测可用
- [ ] 修改性插件：覆盖键全部在 DEV.md 列出的协议内；禁用后主机视觉完全还原
- [ ] 资源插件：规则文件编码 UTF-8，每行一条，注释用 `#`
- [ ] `python shots/_gen_index.py` 已重新生成 `index.json`
- [ ] 本地单文件发布版实测：商店 → 安装 → 启用 → 页面正常 → 禁用 → 删除，全链路无残留

## 7. 常见问题

**Q：侧边栏按钮图标能自定义吗？**
能。`plugin.json` 里加 `"navIcon": "\uE9F5"`（Segoe Fluent Icons 码点，[官方图标表](https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font) 挑一个），或直接填 emoji。不填则显示插件的 `icon.png`。

**Q：商店里图片加载慢/失败？**
商店优先走镜像；截图和图标是文件清单的一部分，跟着本体一起下载。确认 `index.json` 的 `files` 里包含它们（生成器自动包含，手改清单漏掉是最常见原因）。

**Q：装了插件的用户怎么收到更新？**
同一个 `id` 下提高 `version` 并推送即可，控制台插件管理页会标出「有可用更新」。

**Q：可以上架修改性插件吗？**
可以。修改性插件的能力边界见 DEV.md 第 5 节——包括任意设置键、任意主题画刷、隐藏任意侧边栏入口。全都是可逆覆盖：禁用即还原。写清楚自己改了什么，避免与其他插件的同类键冲突。
