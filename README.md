<div align="center">

# ClaudeStats

**Claude Desktop / Codex Desktop 的余额、Token、速度与耗时统计悬浮挂件**

在工作的地方直接看到花了多少 token、多少钱、多快、还剩多少额度。

![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?logo=dotnet&logoColor=white)
![Version](https://img.shields.io/badge/version-1.8.0-22C55E)
![License](https://img.shields.io/badge/license-MIT-blue)
![Dependencies](https://img.shields.io/badge/dependencies-仅%20Windows%20自带%20.NET%20%2B%20可选本地网关-64748B)

[功能特性](#-功能特性) · [界面预览](#-界面预览) · [安装](#-安装) · [使用方法](#-使用方法) · [工作原理](#-工作原理) · [常见问题](#-常见问题) · [从源码构建](#-从源码构建)

</div>

---

## ✨ 这是什么

**ClaudeStats** 是一个轻量的 Windows 桌面悬浮挂件（单个 `.exe`，不修改、不注入任何应用）。它会自动找到 **Claude Desktop** 或 **Codex Desktop（ChatGPT 桌面应用的 Codex 模式）** 的聊天输入框，把一条精致的统计条**贴在输入框正上方、左对齐**（托盘右键菜单可改贴到输入框正下方）：

- 正在生成时显示这一轮实时消耗：**token 数 · 已用时 · 生成速度**
- 生成结束后显示**每段回复**下方的小标签：`▍128.4万 token · 1分42秒 · 84.2 token/秒 · 0.018元`（Claude Desktop 与 Codex Desktop 均已支持）
- 点一下统计条展开**任务统计面板**：会话合计、套餐额度、每一轮的明细、token 构成占比一目了然
- 任务栏托盘常驻 **¥** 图标：悬停看摘要，右键可开关悬浮窗、把悬浮条移到聊天框下方（或移回上方）、展开详情、复制统计摘要或退出

> 适合在用 Claude Desktop / Codex 写代码、跑长任务时，随时知道"这一轮花了多少、还剩多少额度、模型有多快"。

---

## 🚀 功能特性

| | 功能 | 说明 |
|---|---|---|
| 📊 | **实时悬浮统计条** | 贴靠 Claude Desktop / Codex Desktop 输入框正上方并左对齐（托盘菜单可改为正下方，此时隐藏套餐段、宽 484 px）；三段式信息：`本轮/末轮` → `会话` → `套餐/余额` |
| ⚡ | **生成速度** | `输出 token ÷ 接口耗时`，单位 `token/秒`；生成中每秒走秒，空闲时显示末轮 |
| 📐 | **一键收缩为速度胶囊** | 统计条最右端有 `»` 收缩图标，点击后整条收缩为一枚小胶囊（152 px），只显示当前 token 速度并实时更新；点胶囊或 `«` 图标恢复完整统计条（v1.7.0） |
| ↕ | **悬浮条可停靠聊天框下方** | 托盘右键菜单新增「将悬浮条移到聊天框下方 / 移回聊天框上方」：移到下方后统计条贴在输入框正下方、左对齐，并自动隐藏「套餐名 + 本月剩余」一段使统计条更短（484 px），少遮挡底部内容；选择会记住，重启后保持（v1.8.0） |
| 🧾 | **每段回复用量小标签** | Claude Desktop 与 Codex Desktop 每段已完成回复底部操作行右侧显示：tokens · 耗时 · 速度 · 金额（v1.5.0 起 Codex 同样支持） |
| 🗂 | **任务统计详情面板** | 点统计条展开：四磁贴（token 总量 / 输出 / 花费+请求数 / 用时+段数）、输入/缓存读/缓存写/输出明细、每轮卡片（时间、耗时、速度、金额、请求数、接口耗时、提问摘要、三色占比条） |
| 🎟 | **套餐额度卡片** | 适配 OpenCode Go 等订阅套餐：5小时 / 7天 / 本月 三个窗口分行展示「剩余百分比 + 重置时间 + 进度条」，颜色随余量变化（>30% 绿 / ≤30% 橙 / ≤10% 红） |
| 🤖 | **双应用自动停靠** | Claude Desktop（进程 `claude`）与 Codex Desktop（进程 `ChatGPT`）同时支持；在哪个应用里工作就贴着哪个的输入框，未聚焦时保持上一个；分屏 / 窄窗口同样跟随 |
| 💬 | **只在聊天页面显示** | 通过 UI Automation 确认当前页面存在聊天输入框才显示统计条、面板与回复小标签；设置、插件、账户等没有输入框的页面自动隐藏，回到聊天页面立即恢复（v1.6.0） |
| 🧵 | **自动跟随会话** | Claude：跟随侧边栏当前选中的对话；Codex：跟随当前打开的线程（切换线程自动切换数据） |
| 🈶 | **中文单位** | token 数用 `万/亿`，金额 `元`，耗时 `秒/分/小时`，速度 `token/秒` |
| 🎨 | **浅色 / 深色主题** | 跟随 Windows 应用模式自动切换；支持 Per-Monitor DPI 缩放 |
| 🖱 | **系统托盘图标** | 蓝→绿渐变 ¥ 图标：左键展开/收起面板；右键菜单「关闭悬浮窗 / 打开悬浮窗」「将悬浮条移到聊天框下方 / 移回聊天框上方」「展开/收起详情」「复制统计摘要」「退出」；悬停提示实时摘要 |
| 🔔 | **桌面快捷方式** | 双击桌面 `ClaudeStats`：未运行时启动；已运行时切换展开/收起面板 |
| 🔁 | **开机自启** | 安装时写入启动文件夹快捷方式，可随时删除 |
| 🛡 | **绿色安全** | 纯绿色包 + 纯文本 PowerShell 安装/卸载脚本，不含内嵌释放器（见[为什么没有 Setup.exe](#-关于安装包与杀毒软件误报)） |
| 🌐 | **零额外依赖** | 仅需 Windows 自带的 .NET Framework 4.8；不装运行时、不联网（除本机网关外） |

---

## 🖼 界面预览

### 悬浮统计条（贴在输入框正上方，左对齐）

![悬浮统计条](docs/bar.svg)

- **① 本轮 / 末轮**（正在发生）：生成中有绿点 `● 本轮 284.2万 token · 4分5秒 · 88.4 token/秒`，空闲时显示 `末轮 …`
- **② 会话**（本次对话累计）：`会话 1451.9万 token · 0.139元`
- **③ 套餐 / 余额**（额度）：迷你进度条 + `OpenCode Go 5小时 剩94%`；若网关返回现金余额则先显示 `余额 xx元`，无余额时只显示套餐
- 宽度自适应：最大 680 CSS px，**永不超过输入框宽度**；较窄的窗口里自动等比缩放
- 最右端 `▾` 是展开详情指示，旁边的 `»` 是收缩图标：点击后整条收缩为一枚只显示 token 速度的小胶囊 `78.5 token/秒 «`（生成中实时更新，空闲显示末轮速度），点胶囊或 `«` 恢复完整统计条

### 任务统计详情面板（点统计条展开，与统计条同左对齐向上展开）

![任务统计面板](docs/panel.svg)

- **标题行**：`任务统计 · 会话名`；右侧 `会话id前8位 · ● 生成中 / 已空闲`（Codex 会话带 `Codex · ` 前缀）
- **绿色额度条**：现金余额 + 套餐额度卡片（每个窗口一列：重置时间、大号剩余%、细进度条）
- **四块磁贴**：token 总量 / 输出 token / 花费 + 请求数 / 用时 + 段数
- **明细行**：输入 · 缓存读 · 缓存写 · 输出 · 更新时间
- **每轮明细卡片**（最新在上）：`#序号` 徽标、开始时间、耗时胶囊（进行中为绿色并走秒）、右侧 `tokens · 金额`、第二行彩色指标（速度/输入/缓存读/输出/请求数/接口耗时）、提问摘要、底部 token 构成条（输入蓝 / 缓存读浅蓝灰 / 输出绿）

### 每段回复后的用量小标签（Claude Desktop 与 Codex Desktop）

```
▍128.4万 token  ·  1分42秒  ·  84.2 token/秒  ·  0.018元
```

- **Claude Desktop**：显示在每条已完成回复的底部操作行右侧（与「复制 / 固定为章节」等按钮同一行）
- **Codex Desktop**：显示在每段最终回复底部「复制 / 更多操作 / HH:mm」操作行的右侧（与操作行同一水平线、右缘与消息列对齐）
- 每个已完成轮次显示该轮的合计 tokens · 耗时 · 速度 · 金额；进行中的轮次看统计条的「本轮」，工具调用/过程性消息不显示

---

## 📦 安装

### 系统要求

- Windows 10 / 11 **x64**
- .NET Framework 4.8（Windows 10 1903+ / Windows 11 自带，无需安装）
- 可选：本地 **magpie** 网关（OpenAI / Anthropic 兼容，默认 `http://127.0.0.1:3425`）
  - 提供后：额外显示 **余额 / 套餐额度 / 花费金额 / 接口耗时（用于精确速度）**
  - 未运行时：仍正常显示 token 数与耗时，速度用整轮耗时估算，余额显示「—」

### 下载与安装

1. 打开本仓库的 [Releases](../../releases) 页面，下载最新 `ClaudeStats-<版本>-win64.zip`
2. 解压到任意目录，**双击 `install.cmd`**（或在 PowerShell 中运行 `powershell -ExecutionPolicy Bypass -File install.ps1`）
3. 安装脚本会：
   - 关闭正在运行的旧实例（如有）
   - 复制文件到 `%LOCALAPPDATA%\ClaudeStats`
   - 创建**桌面快捷方式**与**开机启动快捷方式**
   - 写入卸载信息（设置 → 应用 → 已安装的应用 中出现 `ClaudeStats`）
   - 启动 ClaudeStats

> 打开 Claude Desktop 或 Codex 后，统计条会出现在输入框正上方。什么都不会自动弹窗或改你的应用设置。

### 安装脚本参数

| 参数 | 作用 |
|---|---|
| `-NoDesktop` | 不创建桌面快捷方式 |
| `-NoStartup` | 不设置开机自启 |
| `-NoLaunch` | 安装完成后不自动启动 |
| `-Dir <目录>` | 自定义安装目录（默认 `%LOCALAPPDATA%\ClaudeStats`） |

### 卸载

- 方式一：Windows「设置 → 应用 → 已安装的应用」→ **ClaudeStats** → 卸载
- 方式二：运行 `<安装目录>\uninstall.ps1`（可加 `-Silent` 静默）
- 卸载会关闭程序，并删除桌面/开机启动快捷方式、卸载注册项与安装目录（含脚本自身）

---

## 🎮 使用方法

### 统计条

| 操作 | 效果 |
|---|---|
| 鼠标悬停 | 统计条背景渐变加深 |
| **左键单击统计条** | 向上展开 / 收起「任务统计」面板 |
| 展开面板后再次单击 | 收起面板 |
| **左键单击最右侧的 `»` 收缩图标** | 统计条收缩为一枚只显示 token 速度的小胶囊（面板展开时一并收起；仍左对齐输入框） |
| **左键单击收缩后的胶囊（或其中的 `«` 图标）** | 恢复完整的悬浮统计条 |

### 任务栏托盘 ¥ 图标

- **悬停**：显示实时摘要，例如 `套餐 5小时 剩94% | 会话 1451.9万 token·0.139元 · 本轮 1分42秒`
- **左键单击**：展开 / 收起详情面板（悬浮窗关闭时则重新打开悬浮窗）
- **右键菜单**（精简为 5 项，不再带顶部摘要标题行）：

  | 菜单项 | 作用 |
  |---|---|
  | **关闭悬浮窗 / 打开悬浮窗** | 隐藏或重新显示悬浮统计条、详情面板与回复小标签；托盘图标保留、提示照常更新 |
  | **将悬浮条移到聊天框下方 / 将悬浮条移回聊天框上方** | 在输入框下沿与上沿之间切换停靠位置；移到下方时统计条贴输入框正下方、左对齐，隐藏「套餐名 + 本月剩余」段并把宽度收窄到 484 px，避免遮挡底部内容（详情面板内仍完整显示套餐额度）。选择写入 `HKCU\Software\ClaudeStats\BarBelow`，重启后保持（v1.8.0） |
  | 展开 / 收起详情 | 切换详情面板 |
  | 复制统计摘要 | 把完整统计（含每轮明细）复制到剪贴板，方便贴到聊天或文档 |
  | 退出 ClaudeStats | 完全退出程序（同时恢复屏幕阅读器标志，见下） |

### 桌面快捷方式

- 未运行时双击：启动程序
- 已运行时双击：切换展开 / 收起详情面板
- 悬浮窗被关闭时双击：重新打开悬浮窗

### 跟随规则

- **停靠对象**：哪个应用在前台（Claude Desktop 或 Codex Desktop）就贴到哪个的输入框上方（托盘菜单选了「移到聊天框下方」时贴在输入框正下方）；两者都没聚焦（例如点了其他程序、托盘、桌面）时保持停靠在最近一次的应用上
- **只在聊天页面显示**：只有当前页面存在聊天输入框（composer）时才显示悬浮条、详情面板和回复小标签；打开设置、插件、账户等没有输入框的界面时约 0.3 秒内自动隐藏，回到聊天页面后自动重新出现（隐藏期间统计照常在后台更新）
- **纵向跟随**：输入框随输入内容变高时，统计条自动上移（输入框顶部向上扩展）
- **窗口移动 / 缩放 / 分屏**：约 0.2–1 秒内自动重新对齐（位置轮询 200ms，UI Automation 定位约每秒刷新一次）；切换 Claude / Codex 或重新打开窗口时立即触发刷新
- **Claude**：跟随侧边栏中当前选中的对话（最近聚焦的会话）
- **Codex**：跟随当前打开的线程（读取窗口标题/文档标题与 `session_index.jsonl` 匹配）

### 中文单位与颜色约定

| 项目 | 格式 | 示例 | 颜色（浅色主题） |
|---|---|---|---|
| token 数 | 万 / 亿 | `41.3万`、`1.43亿` | 深灰（主文字） |
| 金额 | 元 | `0.018元`、`1.10元` | 绿色 |
| 耗时 | 秒 / 分 / 小时 | `14秒`、`1分42秒`、`2小时` | 深灰（数值）/ 灰（辅助） |
| 速度 | token/秒 | `88.4 token/秒` | 蓝色 |
| 套餐剩余 | 百分比 | `剩余 91%` | >30% 绿 · ≤30% 橙 · ≤10% 红 |
| 辅助说明 / 标签 | — | `输入`、`缓存读`、`接口` | 灰色 |

---

## 🔬 工作原理

```mermaid
flowchart LR
    subgraph DATA["数据采集（每 1 秒）"]
        A1["Claude Desktop<br/>会话记录 local_*.json<br/>transcript *.jsonl"]
        A2["Codex Desktop<br/>~/.codex/sessions/*.jsonl<br/>session_index.jsonl"]
        B["magpie 本地网关<br/>:3425 /v1/magpie/quotas<br/>/v1/magpie/usage/requests"]
    end
    UIA["Windows UI Automation<br/>输入框位置 · 线程标题 · 回复操作行"]
    subgraph UI["悬浮界面（WPF）"]
        BAR["悬浮统计条"]
        PANEL["任务统计面板"]
        CHIPS["每段回复用量小标签<br/>（点击穿透覆盖层）"]
        TRAY["托盘 ¥ 图标 + 右键菜单"]
    end
    A1 --> M["统计模型<br/>轮次 · tokens · 耗时 · 速度 · 金额"]
    A2 --> M
    B --> M
    M --> BAR & PANEL & TRAY
    UIA --> P["定位 & 匹配"] --> BAR & PANEL & CHIPS
```

### 数据来源

| 应用 | 数据 | 来源 |
|---|---|---|
| **Claude Desktop** | 当前会话 | `%LOCALAPPDATA%\Claude-3p\claude-code-sessions\**\local_*.json` 中 `lastFocusedAt` 最大的非归档会话 |
| | 消息与用量 | `%USERPROFILE%\.claude\projects\<项目>\<cliSessionId>.jsonl`：每条 assistant 消息的 `usage`（input / output / cache_read / cache_creation），按 `message.id` 去重；用户提问划分轮次；最终回复文本用于匹配回复操作行 |
| **Codex Desktop** | 会话列表与标题 | `%USERPROFILE%\.codex\session_index.jsonl`（`id` ↔ `thread_name` ↔ `updated_at`） |
| | 线程记录 | `%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*<会话id>.jsonl`（共享读，生成中也能增量读取）：`session_meta`、`event_msg.task_started / task_complete`（`duration_ms`）、`item_completed`（UserMessage 提问）、`token_usage_record`（每次请求的 `response_id` 与 `usage`） |
| **额度 / 金额 / 接口耗时** | 余额与套餐窗口 | `GET http://127.0.0.1:3425/v1/magpie/quotas`：`kind=balance` → 现金余额；`windows` → 套餐额度（名称、used/remaining、resetsAt；`display` 文本直接展示） |
| | 每次请求的计费与耗时 | `GET /v1/magpie/usage/requests?agent=claude-desktop&q=<会话id>` 与 `?agent=codex&q=<会话id>`：按 `response_id` 精确匹配到转录里的每条请求，取 `cost`（金额）与 `ms`（接口耗时） |
| **界面坐标** | 输入框位置、线程标题、回复操作行 | Windows UI Automation（只读；不注入、不修改目标应用） |

### 计算口径

- **总 token** = 输入 + 缓存读 + 缓存写 + 输出（Claude 直接取 usage；Codex 中 `输入 = input_tokens − cached_input_tokens − cache_write_input_tokens`）
- **速度** = 输出 token ÷ 接口耗时 `ms`（`token/秒`）；无接口耗时时用整轮耗时估算
- **金额** = 该轮所有请求在网关中的计费之和（`cost`）
- **轮次耗时** = 用户提问时刻 → 该轮最后一次回复时刻（Claude）；Codex 使用 `task_complete.duration_ms`
- **生成中判定**：最后一段尚未结束且最近仍有活动（Claude：非最终 stop_reason 且 120 秒内有事件；Codex：未收到 `task_complete`、开始 < 4 小时且 3 分钟内有事件）

### 输入框定位（左对齐的秘密）

两个应用都是 Electron 界面，输入框（composer）在 UI Automation 树里都能找到一个 `Edit` 控件。程序据此：

1. 取窗口下半部分面积最大的 `Edit` 作为输入编辑器
2. 向上回溯祖先容器，收集所有「像卡片」的祖先（宽 300–820 CSS px、高 40–45% 窗口高以内等规则）
3. 以最外层卡片为基准；若内层候选与外层**上下边界相同、宽度更小、左右留白对称**（例如 Codex 输入框外层的透明光环），则改取内层的**可见卡片**为对齐基准
4. 统计条左缘 = 输入框卡片左缘；底边距输入框顶边 6 CSS px；面板与统计条同左对齐向上展开

> **关于"屏幕阅读器"标志**：ChatGPT（Codex Desktop）默认不向系统暴露 UI Automation 树。ClaudeStats 启动时若 Windows 的「屏幕阅读器运行」标志（`SPI_GETSCREENREADER`）为 0，会临时将其置 1，仅用于读取当前线程标题与输入框位置；**退出程序时恢复原值**。Claude Desktop 不受影响。

### 每段回复用量小标签

**Claude Desktop**

- 读取 Claude 窗口里每条消息的底部操作行（折叠按钮 `显示 Claude回复：<预览> 的消息操作` / 展开的 `消息操作` 工具栏 / `Claude 已回复` 行）
- 用预览文字 / 该消息块内的文本与该轮最终回复的开头做匹配；匹配不到时按屏幕顺序与轮次顺序配对

**Codex Desktop**

- ChatGPT/Codex 的 UI Automation 树中每条消息都有操作栏：助手回复为 `复制` + `更多操作` + 时间 `HH:mm`，用户消息为 `复制消息` + `编辑消息`
- 匹配到助手回复操作栏后，向前收集该回复的文本（以「上一个操作栏 / `用时 …` 徽标 / `ChatGPT 说：` 标记」为界），与该轮 rollout 中 `final_answer` 消息的开头做匹配
- 兜底：若文本匹配不到，则用操作栏的时间 `HH:mm` 与 `final_answer` 时间戳比对（±1 分钟）；仍不行且屏幕上未匹配的回复数恰好等于未匹配轮次数时，按上下顺序配对
- 每个 Codex 轮次标注的是**该轮合计**（tokens · 耗时 · 速度 · 金额），显示在该轮最终回复 `final_answer` 的操作行右侧；过程性 commentary 消息、工具调用、正在生成的回复不显示

**共同机制**：标签绘制在一个整窗大小的**鼠标穿透**透明覆盖层上，位于统计条与面板之下，不影响点击与选择文字；滚动后 ≤1 秒跟随；被虚拟化的旧消息滚回可见区后自动出现。

---

## 📁 项目结构

```
ClaudeStats/
├─ ClaudeStats.cs          主程序源码（C# 5，单文件，约 3500 行）
├─ AssemblyInfo.cs         版本信息与图标元数据
├─ app.manifest            清单（Per-Monitor V2 DPI 感知）
├─ ClaudeStats.exe.config  运行时配置
├─ claude-stats.ico        应用图标（16/32/48/64/256，蓝→绿渐变 ¥）
├─ install.ps1 / install.cmd   绿色安装脚本（复制文件、快捷方式、卸载项）
├─ uninstall.ps1           卸载脚本（安装时复制到安装目录）
├─ build.ps1               编译主程序（.NET Framework 自带 csc，无需 SDK）
├─ build_dist.ps1          打包：编译 + 组装 dist/ClaudeStats-<版本>/ 与 zip
├─ README.md               本文件（GitHub 主页）
├─ README.txt              详细中文使用手册（安装包内附带）
├─ LICENSE                 MIT
└─ docs/
   ├─ bar.svg              悬浮统计条示意图
   └─ panel.svg            任务统计面板示意图
```

---

## 🛠 从源码构建

只需 Windows 自带的 .NET Framework 4.8 编译器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），**不需要安装 Visual Studio 或 .NET SDK**。

```powershell
# 编译主程序 → ClaudeStats.exe
powershell -ExecutionPolicy Bypass -File build.ps1

# 打包绿色发布包 → dist\ClaudeStats-<版本>\ 与 dist\ClaudeStats-<版本>-win64.zip
powershell -ExecutionPolicy Bypass -File build_dist.ps1
```

`build_dist.ps1` 内置检查：包内除 `ClaudeStats.exe` 外不得包含任何其它 exe，并对 PowerShell 脚本做语法解析校验；脚本自动以 UTF-8 BOM 保存，保证 Windows PowerShell 5.1 正确读取中文。

**单文件即可构建**：`ClaudeStats.cs` 依赖 `System.Windows.Forms`（托盘/图标）、WPF（`PresentationFramework` / `PresentationCore` / `WindowsBase`，透明分层窗口与矢量 UI）、`UIAutomationClient` / `UIAutomationTypes`。

---

## 🔐 隐私说明

- **全部在本机运行**：不联网上传任何数据——程序只访问两个只读来源：本机会话记录文件与 `http://127.0.0.1:3425` 本地网关
- **只读**：不修改 Claude / Codex 的会话文件或设置，不注入进程
- **UI Automation**：仅读取窗口元素的位置与文本（用于定位输入框、识别当前线程、匹配回复），不截屏、不读取按键
- **剪贴板**：仅在你点击「复制统计摘要」时写入
- **无遥测**：代码中不含任何统计上报

---

## ❓ 常见问题

<details>
<summary><b>为什么余额显示「—」或没有金额？</b></summary>

余额、套餐额度、金额与接口耗时都来自本地网关（`http://127.0.0.1:3425`）。网关未运行、或当前路由的账号没有返回余额/用量时，对应项显示「—」；token 数与耗时仍正常统计。启动网关后几秒内自动恢复。
</details>

<details>
<summary><b>为什么有时统计条位置慢半拍？</b></summary>

拖动/缩放窗口或切换分屏时，位置轮询每 200ms 检查一次窗口/屏幕变化，输入框坐标由 UI Automation 约每秒刷新一次，统计条最多滞后约 1 秒自动对齐。启动最初的几秒内若读不到输入框，会先用居中估算位置兜底。v1.5.1 起数据刷新与网关请求分属两个后台线程：本地统计先送达界面，网关慢或超时不会卡住统计条的显示与定位；切换 Claude / Codex 或重新打开窗口时约 0.3–0.6 秒内切换显示。
</details>

<details>
<summary><b>安装包里有 Setup.exe 吗？为什么？</b></summary>

没有，而且是刻意为之。早期版本的自解压安装程序（内嵌主程序、自我复制为 uninstall.exe、写注册表）会被 Microsoft Defender 的启发式规则判定为"释放器"并隔离。现在发布的是**纯绿色包**：一个普通的 `ClaudeStats.exe` + 纯文本 PowerShell 安装/卸载脚本，包内除主程序外没有任何 exe。若仍遇到杀软误报，可给 exe 做代码签名、向微软提交误报样本，或在安全中心为安装目录添加排除项。
</details>

<details>
<summary><b>为什么 Codex 里只有部分回复显示用量小标签？</b></summary>

Codex 的标签只挂在每个已完成轮次的**最终回复（final_answer）**操作行右侧，并且只对当前滚动在可见区域内的回复显示：过程性的 commentary 消息、工具调用、正在生成的回复不显示；滚出屏幕被虚拟化的旧回复不显示，滚回来约 1 秒内自动出现。
</details>

<details>
<summary><b>为什么运行期间系统"屏幕阅读器"标志变成了 1？</b></summary>

Codex Desktop（Electron）默认关闭 UI Automation 树，只有该标志为 1 时才暴露线程标题与输入框位置。ClaudeStats 启动时若它原本为 0 才临时置 1，退出时（托盘 → 退出 ClaudeStats）恢复为 0。若程序被强杀，该标志可能保持为 1（不影响正常使用；重新启动并正常退出即可恢复）。
</details>

<details>
<summary><b>支持哪些套餐？</b></summary>

所有网关 `/v1/magpie/quotas` 返回带 `windows` 的套餐账号都支持，并按账号渲染成额度卡片；窗口名自动中文化（`5 hours → 5小时`、`7 days → 7天`、`Month → 本月` 等），重置时间本地化（`03:08重置` / `明天 08:00重置` / `1月26日 22:05重置`）。统计条优先展示 `opencode-go` 套餐的最紧窗口。带 `display` 文本的窗口（如积分/额度数字）直接展示其文本。
</details>

<details>
<summary><b>能在别的 Claude Desktop 发行版 / 不同目录结构上用吗？</b></summary>

Claude 会话目录默认按 `%LOCALAPPDATA%\Claude-3p\claude-code-sessions` 与 `%USERPROFILE%\.claude\projects` 读取；Codex 目录为 `%USERPROFILE%\.codex`。若你的发行版路径不同，可修改 `ClaudeStats.cs` 中 `DataEngine` 构造函数里的路径常量后重新编译。
</details>

<details>
<summary><b>能改网关地址吗？</b></summary>

可以：修改 `ClaudeStats.cs` 中 `DataEngine.BaseUrl`（默认 `http://127.0.0.1:3425`）后重新 `build.ps1`。
</details>

---

## 🧱 已知限制

- 仅支持 Windows（依赖 WPF 与 Windows UI Automation）
- 每段回复小标签只给"已完成轮次的最终回复"显示；Codex 中一段长任务里的多条过程性消息不会逐条显示（只在该轮最终回复处显示整轮合计）
- Codex 的"当前线程"通过文档标题 + `session_index.jsonl` 匹配；若在应用里同时打开多个窗口/分屏且标题相同，可能需 1 秒左右修正
- 金额为网关侧计费值（订阅套餐也按等价 API 价格估算），不代表实际账单
- 悬浮窗显示/隐藏状态与收缩状态不持久化，下次启动默认显示完整的悬浮统计条；停靠在聊天框上方还是下方会持久化（`HKCU\Software\ClaudeStats\BarBelow`，卸载时一并清除）
- 界面元素定位基于 Claude Desktop / Codex Desktop 当前版本的 UI Automation 结构；若应用大版本更新导致结构变化，可能需要调整 `QueryComposer` / `QueryChips` 的匹配规则

---

## 🗓 版本历史

| 版本 | 主要变化 |
|---|---|
| **v1.8.0** | **悬浮条可停靠到聊天框下方**：托盘右键菜单新增「将悬浮条移到聊天框下方 / 将悬浮条移回聊天框上方」；位于下方时统计条贴在输入框正下方并左对齐，自动隐藏「套餐名（OpenCode Go）+ 本月剩余」一段，宽度由 680 px 收窄到 484 px，减少对底部内容的遮挡；详情面板仍向上弹出并完整显示套餐额度；选择持久化到注册表，重启保持 |
| **v1.7.0** | **悬浮条可收缩为 token 速度胶囊**：统计条右端新增 `»` 收缩图标，点击后整条收缩成一枚 152 px 小胶囊，只显示当前 token 速度（生成中实时刷新，空闲显示末轮速度）和 `«` 恢复图标；胶囊悬停高亮，点胶囊任意位置或 `«` 恢复完整统计条；详情面板展开时点 `»` 会连同面板一起收起；收缩状态在隐藏/重新显示、切换聊天页后保留 |
| **v1.6.0** | **只在聊天页面显示**：以 UI Automation 找到聊天输入框作为「聊天页面」的判据，设置、插件、账户等没有输入框的页面自动隐藏悬浮条、详情面板与回复小标签（不再用估算位置兜底显示）；单次识别失败会 250ms 后复核避免闪烁，非聊天页面每 400ms 轻量轮询，回到聊天页自动恢复 |
| **v1.5.1** | **精简托盘菜单 + 启动与显示提速**：托盘右键菜单去掉顶部套餐摘要标题行，只保留 4 个可点项；数据引擎改为「界面线程 + 网络线程」双线程（本地数据先出、网关请求不再阻塞显示）；切换 Claude / Codex 或重开窗口立即刷新；网关用量改为增量拉取；详情面板首次展开时才构建、托盘图标空闲时创建；统计条与每轮卡片带签名缓存，数据没变不重绘布局 |
| **v1.5.0** | **Codex Desktop 每段回复后的用量小标签**：按 `复制/更多操作` 操作栏 + final_answer 文本匹配（时间/顺序兜底），与 Claude 同样显示 tokens · 耗时 · 速度 · 金额 |
| **v1.4.2** | 托盘右键菜单新增「关闭悬浮窗 / 打开悬浮窗」；隐藏时任意"显示"手势（托盘左键 / 桌面快捷方式）重新打开 |
| **v1.4.1** | 修复 Codex 悬浮条左对齐偏移（识别外层透明光环，对齐内层可见输入卡片） |
| **v1.4.0** | 适配 **Codex Desktop**：双应用自动停靠、Codex 轮次/请求/金额/速度、线程跟随；Codex 额度卡片 |
| **v1.3.1** | 套餐额度卡片重新设计（三列窗口格：标签+重置时间 / 大号剩余% / 进度条），不再截断；面板高度 480 |
| **v1.3.0** | 悬浮条重新设计（680×30 渐变大胶囊：本轮→会话→套餐；套餐进度条；全单位文案）；去掉 Setup.exe 改为绿色包；修分屏定位 |
| **v1.2.0** | 统计条移到输入框正上方并左对齐（UI Automation 实时定位） |
| **v1.1.0** | 适配 OpenCode Go 套餐：窗口中文化、剩余% 与重置时间、套餐卡片、托盘提示 |
| **v1.0.0** | 首个正式版：悬浮统计条、详情面板、每段回复小标签、托盘、安装/卸载程序、开机自启、桌面快捷方式 |

---

## 📄 许可

本项目基于 [MIT License](LICENSE) 开源。
