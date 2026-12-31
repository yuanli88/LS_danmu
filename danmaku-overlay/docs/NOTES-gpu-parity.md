# NOTES：弹幕窗 GPU 迁移行为等价清单（DIB 基线）

> 历史归档（2026-12-31）：DIB 渲染已删除（`app/DibOverlay.cs`、`app/danmaku-dib.ps1` 已移除，GPU 为唯一引擎）。本文保留作当时的行为对照记录，其中触及的 DIB 文件已不存在。

- 性质：只读分析笔记，供后续 `GpuOverlay.cs` 实现与验收对照；本次没有修改任何代码、配置或 runtime 文件。
- 基线：`app/DibOverlay.cs`、`app/danmaku-dib.ps1`、`app/core/overlay.js`、`app/core/config.js`、`app/core/state.js`、`app/core/text-clean.js`、`app/ui/api.js`、`app/control.html`。
- 行号以 2026-12-20 当前工作区为准。
- 结论先行：GPU 版应把「窗口/热键/feed 游标/队列与轨道仲裁/配置与统计文件契约」原样复用或逐项照搬；只替换「文字图块光栅化 + 每帧合成 + 提交」这一段，并单独决定帧提交节奏。

## 0. 先校正六个容易按旧文档做错的点

1. **当前渲染步长不是 8ms。** `DibOverlay.cs:291-305` 的目标是 90 帧：`wait = round(1000.0 / 90.0 - used)`，即约 11.11ms/帧，实测约 85.7–86.3 帧。`TODO-gpu-rendering.md:13,49` 里的「每 8ms / 对齐 8ms」沿用的是旧 WPF `danmaku.ps1` 的历史说法（`CHANGELOG.md:183`），不是 `DibOverlay.cs` 的现状。
2. **现有 CLI 没有 `-LaneGap`、`-QueuePolicy`、`-Renderer`。** 启动参数只有 `danmaku-dib.ps1:13-24` 的 10 个（见 §1）；`laneGap`、`queuePolicy` 是弹幕窗运行时从 `overlay-config.json` 读的；`renderer` 只出现在 `overlay-stats.json` 输出里，已从配置删掉（`CHANGELOG.md:509-514`）。
3. **没有按文本的全局图块缓存。** 每条弹幕在获得轨道后生成一次图块，图块随该条 `Item` 存活；队列里的消息不生成图块，不缓存同文本结果（`DibOverlay.cs:386-415,469-545`）。
4. **透明度作用在整层上，不是单条/只淡白字。** 白字和黑阴影像素都先按满不透明生成，`Present()` 用 `BLENDFUNCTION.SourceConstantAlpha = (byte)(opacity * 255)` 整体淡出（`DibOverlay.cs:453-464`）。
5. **`overlay-stats.json` 无条件每 3 秒写，与 `-Stats` 无关；`-Stats` 只多打 stdout。** 统计路径跟 `-Feed` 所在目录，不固定在生产 `runtime/`（`DibOverlay.cs:325,736-755`；`danmaku-dib.ps1:37-43`）。
6. **没有单实例保护。** 两个进程可以各开一个弹幕窗；`overlay.js` 只在单个控制端进程内用 `runtime.overlay` 防重复（`overlay.js:22-23`），第二个进程注册 `Ctrl+Alt+D` 失败会被忽略（`DibOverlay.cs:236` 不检查返回值）。

---

## 1. CLI 参数与入口

### 1.1 `danmaku-dib.ps1` 参数（`app/danmaku-dib.ps1:13-24`）

| 参数 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `-FontSize` | `[int]` | `30` | 微软雅黑常规，单位像素；启动参数，改了需重启弹幕窗。 |
| `-Speed` | `[double]` | `180` | 横移速度，像素/秒（1920 宽约 10.7 秒穿屏）；启动参数。 |
| `-MaxItems` | `[int]` | `0` | 同屏硬上限；`0` = 不设上限，由轨道让位决定。`>0` 时每放一条后从最旧挤掉（`dropOld++`）。控制中心/API 当前永远传 `0`。 |
| `-Opacity` | `[double]` | `0.95` | 整层初始透明度；启动初值，之后 `PollCfg` 以配置文件为准。 |
| `-Margin` | `[int]` | `48` | 顶部起始偏移（像素），不是四边对称边距；参与轨道数计算和图块最大宽度计算。控制中心不传、不展示。 |
| `-Region` | `[ValidateSet('full','half','quarter')][string]` | `'full'` | 覆盖主屏顶部多少高度；非法值由 PowerShell 参数绑定直接报错退出。 |
| `-Feed` | `[string]` | `''` | feed 路径；空 = `<项目根>\runtime\danmaku.jsonl`；相对路径按项目根解析，绝对路径直接用。`overlay-stats.json`、`overlay-config.json` 取 `-Feed` 的父目录。 |
| `-Stats` | `[switch]` | 关 | 只在启动和每 3 秒写统计时向 stdout 打一行；**不控制**统计文件是否写。 |
| `-DemoInterval` | `[int]` | `900` | `-Demo` 造弹幕间隔（毫秒）；只在 `-Demo` 下生效。 |
| `-Demo` | `[switch]` | 关 | 不读 `-Feed`，改为每 `DemoInterval` 往队列塞一条随机演示文本。 |

路径与编译（`danmaku-dib.ps1:26-51`）：

- `$ErrorActionPreference = 'Stop'`；`Add-Type -AssemblyName System.Drawing`。
- `$root = Split-Path -Parent $PSScriptRoot`（项目根）；`$feed = [IO.Path]::GetFullPath(...)`。
- `$runtimeDir = Split-Path -Parent $feed`；`$statsFile = <runtimeDir>\overlay-stats.json`；`$cfgFile = <runtimeDir>\overlay-config.json`。因此隔离实例必须把 `-Feed` 指到隔离目录，否则会覆盖生产配置/统计。
- `Add-Type -Path (Join-Path $PSScriptRoot 'DibOverlay.cs') -ReferencedAssemblies 'System.Drawing'`：每次启动现场编译 C#。
- 调用入口：

```csharp
// app/DibOverlay.cs:155-157
public static void Run(int fontSize, double speed, int maxItems, double opacity, int margin,
                       string region, bool demo, int demoInterval, bool wantStats,
                       string feedPath, string statsPath, string cfgPath)
```

- `danmaku-dib.ps1:50-51` 的实参顺序：`$FontSize, $Speed, $MaxItems, $Opacity, $Margin, $Region, [bool]$Demo, $DemoInterval, [bool]$Stats, $feed, $statsFile, $cfgFile`。
- **编码硬要求**：`DibOverlay.cs` 和 `danmaku-dib.ps1` 都是 UTF-8 带 BOM（`Read` 首字符可见 BOM；`CHANGELOG.md:437-442`）。PS 5.1 读无 BOM UTF-8 会按 GBK 误解；C# 源码走 `Add-Type -Path` 也必须带 BOM。新增 `GpuOverlay.cs` 同样应带 UTF-8 BOM，且避免 PS 5.1 自带编译器不支持的过新 C# 语法。

### 1.2 `overlay.js` 如何起进程（`app/core/overlay.js:22-64`）

- 防重：`if (runtime.overlay) return { ok: true, note: '已经在跑了' }`；脚本不存在则返回 `{ ok:false, note:'找不到 app\\danmaku-dib.ps1' }`。
- feed 按当前来源选：`runtime.sourceCfg.source === 'drama' ? DRAMA_FEED_FILE : FEED_FILE`，即 `runtime/danmaku-drama.jsonl` 或 `runtime/danmaku.jsonl`（都在 `--runtime` 下）。
- 实际 argv（`spawn(cfg.PS_EXE, argv, { windowsHide: false })`）：

```text
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File <ROOT>\app\danmaku-dib.ps1
  -Region <runtime.overlayCfg.region>
  -FontSize <runtime.overlayCfg.fontSize>
  -Speed <runtime.overlayCfg.speed>
  -Opacity <runtime.overlayCfg.opacity>
  -MaxItems <cfg.maxItemsFor(region)>          # 当前恒为 0
  -Feed <cfg.FEED_FILE 或 cfg.DRAMA_FEED_FILE>
  [extraArgs...]
```

- 即控制中心启动**不传** `-Demo`、`-Stats`、`-DemoInterval`、`-LaneGap`、`-QueuePolicy`、`-Renderer`。
- stdout/stderr 经管道回收，每行加 `[弹幕窗] ` 前缀写入控制端日志，单行截断 200 字符（`overlay.js:40-46`）。
- `startOverlay` 发出 spawn 后立即返回 `{ok:true,note:'已启动'}`，不等首帧；PowerShell 绑定/编译/初始化失败只能从之后的 `exit` 事件看到。
- 退出：`p.on('exit')` 清 `runtime.overlay = null`；`__stopping` 为真（控制端主动停）不打印异常；否则 `code !== 0` 打「弹幕窗异常退出（代码 N）」，`code === 0` 打「弹幕窗已关闭」（`overlay.js:48-57`）。`spawn 'error'` 清句柄并打「弹幕窗起不来」。
- 停止：`stopOverlay()` 先标记 `__stopping`、立即清空 `runtime.overlay`，再 `taskkill /PID <pid> /T /F` 杀整棵树（`overlay.js:66-76`）；`/F` 强杀不经过窗口清理。
- 退出码：`Ctrl+Alt+D` 正常 PostQuit → `Run` 返回 → PowerShell 退出码 `0`。参数校验失败、`Add-Type` 失败、`CreateWindowEx`/`CreateDIBSection` 抛异常 → PowerShell 未处理终止错误，退出码非 0（通常 1）。**渲染线程里的异常不会让进程退出**：`RenderLoop` 的 `try/catch` 吞掉后 `Thread.Sleep(16)`（`DibOverlay.cs:295-303`）。

---

## 2. 窗口与生命周期

### 2.1 启动顺序（`DibOverlay.cs:167-212`）

1. `EnableDpiAwareness()`：先试 `SetProcessDpiAwarenessContext(-4)`（Per-Monitor Aware V2），失败再 `SetProcessDPIAware()`（System Aware）（`DibOverlay.cs:85-97`）。
2. `timeBeginPeriod(1)`，让 `Thread.Sleep(1~8)` 按毫秒走而不是被抬到 15.6ms；退出时 `timeEndPeriod(1)`。
3. `GetSystemMetrics(0/1)` 在 DPI 感知设置**之后**、窗口创建之前取主屏物理像素：`winW = 主屏宽`，`winH` 按区域取 `scrH`、`floor(scrH*0.5)`、`floor(scrH*0.25)`（`DibOverlay.cs:172-176`）。
4. 算轨道 `laneH` / `laneCount`（§5），建 `Font`。
5. `CreateWindow()` → `CreateSurface()`。
6. 启渲染线程（Background、`ThreadPriority.AboveNormal`），随后主线程进入 `MessageLoop()`。
7. 主循环退出后：`running = false` → `Cleanup()` → `timeEndPeriod(1)`。渲染线程是后台线程且**没有 Join**，主线程返回后进程结束。

### 2.2 窗口属性（`DibOverlay.cs:215-238`）

- 注册类名 `DanmakuDibOverlay`，`hInstance = GetModuleHandle(null)`，`lpfnWndProc` 用静态字段 `keptProc` 防 GC；`RegisterClassEx` 返回值未检查。
- `CreateWindowEx` 扩展样式：`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`；普通样式：`WS_POPUP | WS_VISIBLE`；标题 `danmaku-dib`；位置 `(0,0)`；大小 `(winW, winH)`；无父窗口。
  - `WS_EX_TRANSPARENT`：鼠标点击穿透。
  - `WS_EX_TOOLWINDOW` + 无任务栏按钮、不显示在 Alt+Tab。
  - `WS_EX_NOACTIVATE`：不抢焦点。
  - `WS_EX_TOPMOST`：置顶。基线**没有** `WS_EX_NOREDIRECTIONBITMAP`（GPU P1 才加）。
  - `WS_VISIBLE` 不能省：`CreateWindowEx` 不自动显示窗口（`CHANGELOG.md:443-444`）。
- 创建后立即 `SetWindowPos(hwnd, HWND_TOPMOST, 0,0,0,0, SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE)`。
- **区域位置永远是左上角 `(0,0)` 起算**：`half`/`quarter` 是取主屏顶部 1/2、1/4 高度，不是贴底或居中（旧 WPF 的 `quarter 0,810` 已是历史，`CHANGELOG.md:176-178` 与当前 DIB 代码不同）。
- 仅覆盖主屏，多显示器副屏不显示；无边框、无标题栏、不可拖动。

### 2.3 热键

- `RegisterHotKey(hwnd, 1, 0x0001 | 0x0002, 0x44)`：`id=1`，`MOD_ALT(0x0001)|MOD_CONTROL(0x0002)`，`VK_D(0x44)` = **Ctrl+Alt+D**（`DibOverlay.cs:236`）。
- 返回值不检查；热键已被其他进程注册时本窗口无法用该热键退出。因为无单实例，若生产弹幕窗已运行，隔离测试实例也抢不到这个热键。
- `WndProc` 收到任意 `WM_HOTKEY` 即 `PostQuitMessage(0)`（`DibOverlay.cs:262-270`）。
- 没有托盘图标、没有右键菜单、没有其他退出入口；强制退出用 `taskkill`。

### 2.4 消息循环、定时器与清理

- 主线程 `GetMessage` / `TranslateMessage` / `DispatchMessage`，`WM_HOTKEY` 对应的 `PostQuitMessage(0)` 结束循环（`DibOverlay.cs:272-279`）。
- `SetTimer(hwnd, id=2, 2000ms, NULL)` 每 2 秒触发一次 `WM_TIMER`，`WndProc` 里重新 `SetWindowPos(HWND_TOPMOST, ...)` 把窗口重新钉回置顶（`DibOverlay.cs:237,265-268`）。这是 UI 线程消息定时器，**不是**渲染节拍器。
- `Cleanup()`（`DibOverlay.cs:281-288`）：`UnregisterHotKey(hwnd,1)`、`DestroyWindow`、`DeleteObject(hBitmap)`、`DeleteDC(memDC)`、`font.Dispose()`，全部各自 `try/catch`。
- 不处理 `WM_PAINT`、`WM_CLOSE`、`WM_DPICHANGED`、显示设置变化、休眠唤醒或设备丢失；没有重新建面逻辑，DPI/尺寸在启动时固定。

### 2.5 渲染节拍与其它时间常数

| 动作 | 周期 | 位置 |
| --- | --- | --- |
| 渲染目标帧率 | 90 fps 目标，`wait = round(1000.0/90.0 - used)` ms；实测约 85.7–86.3 fps | `DibOverlay.cs:291-305` |
| feed 轮询 / Demo 造弹幕 | `>= 120ms`（首次 tick 计时到 120ms 后） | `DibOverlay.cs:315-318` |
| 上屏仲裁 `AdmitAll` | `>= 70ms` | `DibOverlay.cs:319` |
| 配置热轮询 `PollCfg` | `>= 500ms` | `DibOverlay.cs:322` |
| 写统计 `WriteStats` | `>= 3000ms` | `DibOverlay.cs:325` |
| 重钉 TopMost | `SetTimer` 2000ms（UI 线程 `WM_TIMER`） | `DibOverlay.cs:237,265-268` |
| `-DemoInterval` | 默认 900ms，仅在 120ms 数据轮询里检查，受量化影响 | `DibOverlay.cs:315-318,724-734` |

- 渲染循环里 `dt = nowMs - lastTickMs`；`dt < 0.5ms` 直接 return（不位移、不合成、不计帧）。`lastTickMs` 在判断后立刻更新（`DibOverlay.cs:307-312`）。
- 各周期用 `Stopwatch` 起点毫秒数 `t0` 判断，不是固定 `SetTimer`；前 70ms 不仲裁、前 500ms 不读配置、前 3 秒不写统计。
- 每帧无论有无弹幕、是否暂停（没有暂停态）都走 `Move → Compose → Present`，并在 Present 后 `frames++`（`DibOverlay.cs:327-330`）。空屏也每帧清零整张 DIB 并 `UpdateLayeredWindow`。
- 不等待垂直同步；`fps` 是渲染循环完成帧数/3.0，不是显示器刷新率。

### 2.6 单实例 / 重复启动

- 无 Mutex、无窗口名查找、无 `FindWindow` 检查；`RegisterClassEx` 是进程内注册，类名相同不阻止多进程。
- 控制端同一 Node 进程内 `runtime.overlay` 存在时 `startOverlay()` 直接返回「已经在跑了」；控制端重启后旧弹幕窗若还活着，控制端不知道、会再起一个。
- 两个弹幕窗并存时：画面叠在一起；只有先注册热键的那个响应 `Ctrl+Alt+D`，另一个只能 taskkill；两者都从各自 feed 父目录读配置、写统计（只有喂同一个 feed 时才会互相覆盖同一份 `overlay-stats.json`）。
- 重复启动行为在 GPU 版不需要新增全局单实例（除非主 agent 另行决定）；若新增会改变既有 CLI 行为，应单列。

---

## 3. 配置热更新与状态契约

### 3.1 `overlay-config.json` 字段

文件位于 `-Feed` 同目录（生产 `runtime/overlay-config.json`），由控制端 API 写、弹幕窗直接读。**当前没有 `renderer` 字段**。

| 字段 | 默认 | JS 读取/API 校验 | 原生 `DibOverlay` 读取与范围 | 生效方式 |
| --- | --- | --- | --- | --- |
| `region` | `'full'` | `loadOverlayCfg` 只认 `full/half/quarter`；API 非法值保留旧值 | 启动参数，`RunCore` 算高度/轨道；不热读 | 改了需重启弹幕窗（API 自动 stop+start）。 |
| `fontSize` | `30` | `loadOverlayCfg`：任意 finite 数照收；API clamp 为整数 `18..60`；控制端滑块 `18..60` step 1 | `new Font(..., fontSize, ...)`，启动时建 `Font` | 重启生效。 |
| `speed` | `180` | `clampSpeed`：非有限返回 null；否则 clamp `60..600` 并四舍五入取整；滑块 `60..600` step 10 | `Move`: `shift = speed * dt / 1000.0`，启动参数 | 重启生效。 |
| `opacity` | `0.95` | `clampOpacity`：clamp `0.2..1`，保留两位小数；API 遇 `<=0` 或非有限值视为「没改」保留旧值；滑块 20–100 step 5 | 启动初值来自 `-Opacity`；`PollCfg` 每 500ms 读文件，`Math.Max(0.2, Math.Min(1.0, v))`（**不**做两位取整） | 即时生效，不重启、不清屏。 |
| `laneGap` | `48`（仅 C# 字段初值） | `loadOverlayCfg` **不读也不导出**；控制中心不展示；`saveCfg()` 通过读旧文件再合并来保留手工值（`state.js:130-142`） | `PollCfg` 每 500ms 读，非数字保持当前；clamp 到 `0..800` 后 `Math.Round` 取整 | 即时生效；只影响之后新上屏的让位判断，已在屏上条目不变。启动后前 500ms 为 48。 |
| `queuePolicy` | `'queue'` | `QUEUE_POLICIES=['queue','drop']`，非法值在 `loadOverlayCfg` 回退 `queue`；API 非法保留旧值 | C# 字段初值 `"queue"`；`PollCfg` 仅当读到精确 `"queue"`/`"drop"` 才切换，其余保持 | 即时生效；启动后前 500ms 恒为 `queue`，即使文件已写 `drop`。 |
| `maxItems` | API 快照里 = `maxItemsFor(region)`，当前恒 `0` | `MAX_ITEMS = {full:0,half:0,quarter:0}`；不从 `overlay-config.json` 读；API `/api/state` 额外拼 `maxItems/speedMin/speedMax` 给前端 | 只来自 CLI `-MaxItems`，默认 0；不热读 | CLI 启动参数。手动往配置文件塞 `maxItems` 不生效（`saveCfg` 合并时会保留，但没人读）。 |

补充契约：

- `loadOverlayCfg` 默认返回 `{region:'full', fontSize:30, opacity:0.95, speed:180, queuePolicy:'queue'}`（`config.js:126-138`）。配置文件缺失、坏 JSON 时整体走默认；单个字段非法则该字段默认。
- API `/api/overlay/config`（`api.js:392-438`）只管理 `region/fontSize/speed/opacity/queuePolicy`。`changed = region/fontSize/speed 变化` 会 `stopOverlay()+startOverlay()` 重启并返回「弹幕窗重启了」；`opacityChanged` / `policyChanged` 不重启，返回「即时生效」（弹幕窗没跑则「开弹幕窗时生效」）。`laneGap` 不走 API，改文件即时生效。
- `saveCfg()`（`state.js:130-142`）：先读旧 `overlay-config.json` 的对象，`Object.assign({}, old, runtime.overlayCfg)` 写回（2 空格缩进，UTF-8）。这样 `laneGap` 等不受控字段不会因控制端保存透明度而丢失；控制端不重启仍可能丢 `laneGap` 是历史说明（`CHANGELOG.md:1632`），当前代码已带合并保护。
- `PollCfg()`（`DibOverlay.cs:677-696`）**不是**通用 JSON 解析：原始文本里按 `"字段名"` 查找，跳过空格/Tab，解析数字或字符串（`JsonNumber` / `JsonField`）；`catch` 时保持当前值。配置写入非原子，读到半个文件的那一次可能整体保持或只更新已完整可解析的字段，下一轮再补；不触发窗口重建、不清 `items`/`queue`。
- 配置字段的解析允许键与冒号、冒号与值之间有空格/Tab（`server.js` 写的是 `JSON.stringify(..., null, 2)` 紧凑 `"key": value` 形式；手工造的空格格式也应能读）。
- `--runtime` 隔离链路：`config.js:19-34` 用 `path.resolve(ROOT, opt('runtime','runtime'))` 得到 `RUNTIME`，所有 `FEED_FILE/DRAMA_FEED_FILE/OVERLAY_STATS_FILE/CFG_FILE` 都在其下；`overlay.js` 传对应 feed；弹幕窗把 stats/config 派生到 feed 父目录。因此用 `--runtime runtime/test-xxx` 启动控制端 + 由控制端拉起弹幕窗，生产 `runtime/overlay-*.json` 不会被碰。

### 3.2 `overlay-stats.json` 字段与写入口径（`DibOverlay.cs:736-755`）

每 3 秒（Tick 中 `nowMs - lastStatsMs >= 3000`）调用 `WriteStats()`，无 `-Stats` 也写。UTF-8 无 BOM，直接 `File.WriteAllText` 覆盖（非原子；控制端读到半个文件会 `JSON.parse` 失败当作没统计）。异常被空 `catch` 吞掉；写失败时 `frames` 不清零。

输出字段固定顺序（`opacity` 是未加引号的数字，格式 `0.00`；`fps` 是数字，格式 `N1`）：

```json
{"onscreen":12,"queued":0,"lanes":21,"lanesUsed":10,"dropQueue":0,"dropOld":0,"fps":86.0,"region":"full","renderer":"dib","opacity":0.95,"at":1797729306,"dropFull":0,"queuePolicy":"queue"}
```

| 字段 | 类型 | 含义 / 口径 |
| --- | --- | --- |
| `onscreen` | int | `items.Count`，当前屏上条目数（含刚上屏、起始 X=winW 尚在右边界外一帧的条目）。 |
| `queued` | int | 当前 `queue.Count`，等待上轨条数；上限 60。 |
| `lanes` | int | 总轨道数 `laneCount`（按区域/字号/margin 算）。 |
| `lanesUsed` | int | `items` 里出现过的不同 `Lane` 数量（不是条目数）。 |
| `dropQueue` | int | 累计：入队时队列超过 60，挤掉队首的最旧条数（feed 与 Demo 共用）。 |
| `dropOld` | int | 累计：`maxItems > 0` 时，每放一条后从屏上最旧挤掉的条数；默认 `maxItems=0` 恒为 0。 |
| `fps` | number(1 位小数) | `frames / 3.0`。`frames` 是本统计周期内成功走完 `Present` 的 Tick 次数；写文件成功后清零。若写失败则累积到下次成功。 |
| `region` | string | 启动时的 `region`。 |
| `renderer` | string | 基线固定 `"dib"`；GPU 版应报实际生效的渲染器（如 `"gpu"`；控制端当前不显示该字段）。 |
| `opacity` | number(2 位小数) | 当前 `opacity`，`ToString("0.00", InvariantCulture)`，不加引号。1 显示 `1.00`。 |
| `at` | int | 写入时刻 Unix 秒（`DateTimeOffset.Now.ToUnixTimeSeconds()`）。 |
| `dropFull` | int | 累计：`queuePolicy=drop` 时，`AdmitAll` 因无可用轨道直接丢弃的条数。 |
| `queuePolicy` | string | 写入时的当前策略 `"queue"` 或 `"drop"`。 |

消费方契约：

- `overlay.readOverlayStats()`（`overlay.js:11-20`）读的是**控制端** `RUNTIME/overlay-stats.json`；合法条件：JSON 对象、`typeof o.at === 'number'`、且 `now()/1000 - o.at <= 15`（超过 15 秒没更新视为没在跑），否则返回 null。
- 控制面板用 `onscreen`、`queued`、`lanes`、`lanesUsed`、`dropQueue`、`dropOld`、`dropFull`、`fps`（`control.html:781-804`）；`lost = dropQueue + dropOld + dropFull`，据此显示「满屏丢弃 / 队列满 / 到上限挤掉」明细。`at` 是新鲜度门槛。`renderer`、`opacity`、`queuePolicy`、`region` 当前面板不直接展示，但属于 stats 契约，仍应按基线保留。
- 统计文件路径跟 `-Feed` 目录；若手工起弹幕窗时 `-Feed` 指到控制端 `--runtime` 之外，控制端读不到这份统计（`readOverlayStats` 返回 null，状态卡停在「弹幕窗已启动，等待回报」）。
- `-Stats` 额外 stdout（`DibOverlay.cs:205,751-753`）：启动时一行 `win=0,0 {winW}x{winH}  lanes={laneCount}  renderer=dib`；之后每 3 秒一行 `fps={fps:N1}  onscreen={items.Count}  lanes={lanesUsed}/{laneCount}  queued={queue.Count}`。`-Stats` 不影响统计文件。

---

## 4. Feed 读取

### 4.1 行格式与字段消费

- 采集端只追加 UTF-8 JSONL，每行一条（`state.js:101-114`）：
  - 抖音：`{"id":<seq>,"ts":<ms>,"u":"<user>","t":"<cleaned text>","k":"chat"}`（`collector.js:68`）。
  - 短剧：`{"id":<seq>,"ts":<ms>,"u":"...","t":"<cleaned text>","k":"chat","src":"drama","mt":<timeMs>}`（`collector-drama.js:114`）。
- `DibOverlay` **只取 `t` 字符串**（`PollFeed` 里的 `JsonField(s, "t")`，`DibOverlay.cs:620-629`）；`u/ts/k/color` 等一律忽略，不显示用户名，不支持颜色。
- 文本清洗在采集侧完成，渲染端不再清洗（§6.7）。`t` 为空/缺失/非字符串的行跳过。

### 4.2 游标与增量策略（`DibOverlay.cs:590-635`）

- 只在渲染线程 Tick 中每 `>=120ms` 调一次 `PollFeed()`；无 `FileSystemWatcher`，无后台读线程，无阻塞等待新数据。
- 状态只有 `bool feedPrimed`、`long feedPos`（初始 0）。
- 精确流程：
  1. `if (!File.Exists(feedPath)) return;` —— 文件不存在时**不** prime、不改位置，下次再试。
  2. `len = new FileInfo(feedPath).Length`。
  3. `if (!feedPrimed) { feedPrimed = true; feedPos = len; return; }` —— 第一次看见文件时直接跳到当前末尾，**丢弃此前所有历史**（包括进程启动到第一次轮询之间已经写入的行）。
  4. `if (len < feedPos) { feedPos = len; return; }` —— 文件变短/被清空：跳到新的末尾，不回放；此时新文件里已有的内容也被跳过（等后续追加）。
  5. `if (len == feedPos) return;`。
  6. 以 `FileShare.ReadWrite` 打开，`Seek(feedPos)`，按刚才快照的 `len - feedPos` 读字节并 UTF-8 解码。
  7. 只处理**完整行**：找 `txt.LastIndexOf('\n')`；没有换行则整段不处理、位置不动，留到下次（半行不会进队列）。`ok = txt[0..lastNl)`；`feedPos += UTF8.GetByteCount(ok) + 1`（+1 是那个 `\n`）。
  8. `ok.Split('\n')`，逐行 `Trim()`、跳过空行；`JsonField(line, "t")` 非空则入队；每入一条后 `while (queue.Count > 60) { queue.RemoveAt(0); dropQueue++; }`。
  9. `catch {}`：任何异常保持 `feedPos`/`feedPrimed` 不变，下一轮原位置重试；**不**归零游标。
- 文件被删行为：运行中删除后 `File.Exists=false` 的轮询直接返回，`feedPos` 保留；重建后按第 3/4/5 步处理——若重建文件长度 `< feedPos` 则跳到新末尾；若恰好等于 `feedPos` 不读；若重建后长度 `> feedPos` 会从旧的 `feedPos` 偏移继续读（因为只按长度判断是否截断，不校验文件身份/inode）。这是现有实现的边界行为，照搬游标逻辑即可等价。
- 追加与读取竞态：读取长度是轮询开始时的快照，读期间新追加的字节留到下一轮；不会重复读已消费完整行。
- `-Demo` 下根本不调用 `PollFeed`（`Tick` 里 `if (demo) MakeDemo(...) else PollFeed()`），feed 文件完全不被打开，`feedPrimed/feedPos` 永远保持初始值。
- 历史回放取舍：启动后只显示「打开弹幕窗之后」的行；重启弹幕窗会丢屏上/队列的纯内存状态，并重新 prime 跳过历史，且从 prime 到下一次轮询之间的新行也会被跳过（约 120ms 窗口）。

---

## 5. 上屏 / 轨道算法

### 5.1 区域、轨道数、轨道高度（`DibOverlay.cs:113-120,172-192`）

设主屏物理像素为 `W × H`（`winW=W`）。窗口高：

- `region == "full"`：`winH = H`
- `region == "half"`：`winH = (int)(H * 0.5)`
- `region == "quarter"`：`winH = (int)(H * 0.25)`

轨道高度/条数（`HALF_LANES = 12`，所有 `/` 为 C# 整数除法）：

```text
autoLaneH = ceil(fontSize * 1.55)
if region == "half":
    fitH      = max(1, (winH - margin) / 12)
    laneH     = max(autoLaneH, fitH)
    laneCount = max(1, min(12, (winH - margin) / laneH))
else:  # full / quarter
    laneH     = autoLaneH
    laneCount = max(1, (winH - margin) / laneH)
```

- 第 `i` 条轨道（`0 <= i < laneCount`）的顶边：`Y_i = margin + i * laneH`。所有条目 `y` 是整数，条目高度由图块决定（§6）；基线不按图块高度裁剪轨道，只用上面公式。
- `margin` 只作为顶部起始偏移，并在算 `(winH - margin)` 时扣一次；底部没有另扣 margin。
- `half` 是「目标 12 条，均分 `winH - margin` 高度；字号太大导致 `autoLaneH > fitH` 时以字号行距优先，条数缩到 ≤12」，**不是固定永远 12 条**。
- 1080p、`margin=48` 实例：

| 区域 | 字号 | `autoLaneH` | `fitH` | `laneH` | `laneCount` |
| --- | --- | --- | --- | --- | --- |
| full | 30 | 47 | — | 47 | `(1080-48)/47 = 21` |
| half | 30 | 47 | `(540-48)/12 = 41` | 47 | `min(12, 492/47=10) = 10` |
| quarter | 30 | 47 | — | 47 | `(270-48)/47 = 4` |
| half | 24 | 38 | 41 | 41 | `min(12, 492/41=12) = 12` |
| half | 20 | 31 | 41 | 41 | `12` |
| half | 18 | 28 | 41 | 41 | `12` |

- 字号、`margin`、区域只在启动时参与以上计算；运行中改配置不会变轨道，必须重启。
- 仅主屏；`window` 位置 `(0,0)`，半屏/四分之一屏都在顶部。

### 5.2 队列与每条数据的生命周期

- 队列元素只有 `T`（清洗后的文本）；队列 `List<FeedMsg>` 加 `queueLock`（目前只有渲染线程和读/写队列都在这一个线程里，锁是为语义明确保留）。
- 入队（PollFeed / MakeDemo）：尾插；超过 60 丢队首最旧并 `dropQueue++`。
- 出队/上屏全部在渲染线程 `AdmitAll()`（每 70ms，`DibOverlay.cs:346-369`）：
  - `n`（成功上屏数）上限 6，`tries` 上限 120；`while (n < 6 && tries < 120)`，每轮先 `tries++`。
  - 从队首取一条（FIFO）。`AddBubble(text)` 返回 `true` 则 `n++`；返回 `false` 表示没有可用轨道：
    - `queuePolicy == "queue"`：把该条 `Insert(0, msg)` 放回队首，`break`。**严格队头阻塞**，队首上不去，后面的也不越过它。
    - `queuePolicy == "drop"`：直接丢弃，`dropFull++`，`continue` 继续消化队列（不会放回；一轮最多丢到 `tries=120` 或队空）。
- `AddBubble`（`DibOverlay.cs:386-416`）：
  1. `if (string.IsNullOrEmpty(text)) return true;`（不建条目、不占轨、也不计 `n` 的条目，但 `AdmitAll` 会把它当成功消费；正常 feed 和 Demo 不会产生空文本）。
  2. **先 `FreeLane()` 拿轨道**；返回 `<0` 直接 `false`，不做文字测量/图块光栅化（`CHANGELOG.md:1508` 特别修过：避免轨道满时每 70ms 重新光栅化同一条）。
  3. 有轨道后才 `MakeTile(text)` 生成图块（§6）。
  4. 建 `Item`：`X = winW`（从窗口右边界外起步）、`Y = margin + lane * laneH`、`Lane = lane`；加入 `items` 尾部，`laneLast[lane] = it`。
  5. 若 `maxItems > 0`：`while (items.Count > maxItems)` 移除 `items[0]`（最早进入屏的），若 `laneLast[old.Lane] == old` 置 null，`dropOld++`。
- `FreeLane()`（`DibOverlay.cs:371-384`）：
  - 遍历所有轨道：`laneLast[i] == null` 的进 `empty`；否则若 `last.X + last.W + laneGap <= winW` 进 `ready`。`last` 是该轨最近一次放上去且仍在屏上的条目（通常最靠右，因为新条目从右边进入；条目从左侧出屏或 maxItems 挤掉时才清 `laneLast`）。
  - 优先在所有 `empty` 轨道里用共享 `Random rand` 均匀随机选一条；没有空轨再在 `ready` 里随机选一条；都没有返回 `-1`。
  - 注意让位条件用的是**图块宽度 `W`（含左右各 8px `Pad`）**，不是字形实际墨迹宽，也不是条目刚进屏的初始位置；`laneGap` 量到图块右缘。`laneGap` 默认 48，并且新条目 `X=winW`，所以要让上一条图块右缘退到离右边界至少 `laneGap`，下一条才可进入同一轨。
  - 空轨优先于已让开轨；随机选择影响同屏分布和 `lanesUsed`，属于可观察行为。
- 位置更新 `Move(dt)`（`DibOverlay.cs:333-344`）：逆向遍历 `items`，`it.X -= speed * dt / 1000.0`（每秒 `speed` 像素）；当 `it.X + it.W < 0`（完全越过左边界，严格小于）移除；若 `laneLast[it.Lane] == it` 清空该轨。条目首次加入后在同一 Tick 的 `Move(dt)` 中就开始左移。

### 5.3 每帧合成与提交（`DibOverlay.cs:307-331,419-464`）

Tick 顺序固定：

```text
dt 守卫(<0.5ms 返回)
1) 120ms 到 → Demo? MakeDemo : PollFeed
2) 70ms 到  → AdmitAll
3) 500ms 到 → PollCfg
4) 3000ms 到 → WriteStats
5) Move(dt)
6) Compose()
7) Present()
8) frames++
```

- `Compose`：整张 `dst`（`winW * winH * 4`，预乘 BGRA）`Array.Clear` 清零；按 `items` 入屏顺序逐条贴图；`x0 = (int)Math.Round(it.X)`（默认银行家舍入，取整到物理像素），`y0 = it.Y`；对窗口做像素裁剪（`x<0 / x>=winW / y<0 / y>=winH` 跳过）。对每个非零 alpha 像素：`dst = src + dst*(255-a)/255`（逐通道整数，src 已是预乘）。最后 `Marshal.Copy` 整张 `dst` 到 DIB 位图内存（`DibOverlay.cs:421-450`）。
- `Present`：每帧调用 `UpdateLayeredWindow(hwnd, NULL, dstPt=(0,0), size=(winW,winH), memDC, srcPt=(0,0), 0, bf, ULW_ALPHA)`；`bf.BlendOp=AC_SRC_OVER(0)`、`BlendFlags=0`、`SourceConstantAlpha=(byte)max(0,min(255,(int)(opacity*255)))`（截断，不四舍五入；0.95→242）、`AlphaFormat=AC_SRC_ALPHA(1)`。返回值不检查（`DibOverlay.cs:453-464`）。
- 屏上没有条目、队列为空、所有图块都在窗外时仍然每帧清零、Present、`frames++`；没有暂停/隐藏/节能状态。
- 位置平滑性：位置是双精度 `X`，每帧 `dt` 累加（不是固定 8ms 或固定像素步长），画面逐帧取整到整数像素。`speed` 只影响位移量，不受帧率影响快慢；实际渲染采样约 86 fps，屏上采样位置按真实经过时间推进，没有追帧补间。
- 坐标/尺寸全部为物理像素（进程已 PMv2 DPI 感知）；没有按 DPI 再乘缩放系数，也没有 `WM_DPICHANGED` 处理。
- 统计 `fps`、`onscreen`、`queued`、`lanesUsed`、累计丢弃的口径见 §3.2；`frames` 只统计完整执行的 Tick。

---

## 6. 文字渲染

### 6.1 字体与文本预处理（`DibOverlay.cs:192,469-493`）

- 字体固定：`new Font("Microsoft YaHei", fontSize, FontStyle.Regular, GraphicsUnit.Pixel)`——微软雅黑**常规**（非粗体），像素单位，无配置项、无按条目变化（`CHANGELOG.md:1596-1604`）。
- 测量使用 `StringFormat.GenericTypographic`，并加 `StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces`；`Graphics.MeasureString(text, font, (0,0), sf)` 得到排版尺寸 `sz`。
- 截断：`maxW = Math.Min(winW - 2 * margin, winW * 0.62) - Pad * 2`（`Pad = 8`，所以再扣 16）。
  - 若 `sz.Width > maxW`：从 `n = text.Length - 1` 递减到 1，测 `text.Substring(0,n) + "…"`，第一个 `Width <= maxW` 就采用；若 `n == 1` 仍超宽则强制 `shown = "…"` 并重测。
  - 细节：`Length == 1` 的短文本不进 `for`（`n=0` 不满足 `>0`），不会加省略号；截断判断用的是字符数 `Substring`，不是字素簇。
- 图块尺寸：`w = ceil(sz.Width) + Pad*2`，`h = max(ceil(sz.Height), ceil(font.GetHeight())) + Pad*2`。
- 文本位置：左上角 `(Pad, Pad)`；条目位置 `(X, Y)` 是整张图块（含四周 8px padding）的左上角，不是文字墨迹原点。

### 6.2 图块生成流水线（`DibOverlay.cs:495-545,547-587`）

每条新弹幕在获得轨道后生成一次，步骤顺序不可颠倒：

1. `Bitmap(w, h, Format32bppArgb)`；`Graphics` 设 `TextRenderingHint.AntiAlias`（灰度抗锯齿，**关 ClearType**，避免透明底彩边）、`SmoothingMode.AntiAlias`、`Clear(Color.Transparent)`。
2. 以 `SolidBrush(Color.Black)` 在 `(Pad, Pad)` 用同一 `font`/`StringFormat.GenericTypographic + NoWrap` 画 `shown`（黑字作为阴影源）。
3. `LockBits` 取整张位图，执行 `Blur(buf, stride, w, h, r=3, passes=2)`：可分离 box blur（先横后纵，每遍窗口 `2r+1=7`，边界不足时按实际像素数取均值，alpha 与 RGB 一起平均），两遍近似高斯；**纯黑、无偏移、半径为 3、2 遍**。
4. 解回位图后，以 `SolidBrush(Color.White)` 在 `(Pad, Pad)` 画 `shown`（白字盖在模糊黑影上）。
5. 转预乘：读回像素，对 `a==0` 的像素 RGB 置 0；`0<a<255` 的像素 RGB 各乘 `a/255`（整数除）；`a==255` 不动；alpha 不变。若 `LockBits` 的 stride 不等于 `w*4` 则按行压平成紧凑 BGRA，`st = w*4`。
6. 得到的 `pix` 是预乘 BGRA、紧凑 `w*4` 行跨度，随 `Item.Pix` 保存直到条目出屏/被挤掉（之后由 GC 回收）。**没有以文本为键的共享缓存/图集**；同一句话再次上屏会重新光栅化。GPU 版如果加文本缓存，需要自行设计淘汰并保证不改变每条的视觉结果；P2 要求的只是「每条进场生成一次，之后每帧只画四边形」。

### 6.3 阴影/描边/颜色/透明度的准确语义

- 文字颜色：纯白 `#FFFFFF`；阴影纯黑 `#000000`；没有描边参数、没有彩色弹幕、没有描边偏移。视觉上的「柔光晕」来自「黑字 → 半径3两遍模糊 → 白字覆盖」，黑影以文字为中心向四周扩散（最远约 6px，`Pad=8` 用于不切边）。
- 抗锯齿：GDI+ `TextRenderingHint.AntiAlias`（灰度级覆盖率），不是 ClearType 子像素。
- 透明度：图块生成阶段完全不应用 `opacity`；预乘只做 alpha 预乘。`opacity` 仅在 `Present()` 以整层 `SourceConstantAlpha` 应用；白字、抗锯齿边和黑影同时按同一 alpha 变淡（`CHANGELOG.md:653-699`）。`byte` 截断换算见 §5.3。
- 图块按整数物理像素 1:1 贴到 `dst`（`x0=Round(X)`、`y0=Y`），不缩放图块；不同 DPI 下通过 `fontSize` 的像素单位 + 进程 DPI 感知让字号按物理像素计。

### 6.4 与 `text-clean.js` 的边界（`app/core/text-clean.js:1-135`）

- 清洗发生在采集侧、写 feed 之前：`collector.js` 的 `pushText()`（`collector.js:28-68`）和 `collector-drama.js` 的 `pushDramaItem()`（`collector-drama.js:78-114`）调用 `cleanText()`；渲染端不做任何清洗、表情映射或缺字替换。
- `cleanText` 口径：
  1. 删除表情占位符 `/\[[^\[\]\s]{1,8}\]/g`（如 `[捂脸]`、`[666]`，保留该条其余文字）。
  2. 按 Unicode 码点遍历，删除渲染字体没有字形的码点：优先读 `%SystemRoot%\Fonts\msyh.ttc`（常规；`msyhbd.ttc` 兜底）解析 TTC/TTF 的 cmap（format 12 或 4 区间）判断；读不到字体时用内置区间兜底（ASCII 保留、补充平面/变体选择符/零宽/`0x2600..0x27BF` 等剔除）。注释明确要与渲染端 `Microsoft YaHei Regular` 对齐。
  3. `cp < 0x20` 或 `0x7F` 的控制字符替换为空格；随后 `\s+` 压成单个空格并 `trim()`。
  4. 结果为空串 = 整条丢弃，采集侧计入漏斗 `emoji`，不写 feed。
- 因此 GPU 渲染端**不应再次调用**占位符删除/文本清洗；但要保证字体选择与缺字表现不回退成比 DIB 多渲染东西：
  - 固定 `Microsoft YaHei` Regular（不是 Bold、不是系统默认 UI 字体）。
  - DirectWrite/D2D 默认字体回退可能把缺字/彩色 emoji 画出来，而 DIB+GDI+ 会画方框；虽然正常 feed 已被 `text-clean.js` 清过，手工喂的旧/脏 feed 或字体差异仍可能让 GPU 版出现额外字形/彩色 emoji。若要严格等价，应避免自动 fallback/彩色字形，或保证清洗层始终先过滤。
  - GDI+ 与 DirectWrite 的字体度量、行高、字距、抗锯齿覆盖不同，会改变图块 `w/h`，进而通过 `laneGap` 判定改变轨道让位和同屏条数；这是行为层不只是外观层（见 §8 风险）。

---

## 7. 特殊模式

| 模式 | 行为差异 | 不改变的部分 |
| --- | --- | --- |
| 正常运行（无 `-Demo`） | 每 120ms `PollFeed()` 增量读 `-Feed`；首次 prime 跳末尾。 | 其余全部相同。 |
| `-Demo` | `Tick` 的数据轮询改调 `MakeDemo()`，**完全不打开/不读 `-Feed`**（`feedPrimed`/`feedPos` 保持初值，feed 文件可不存在）。每 `DemoInterval` 往队列尾插一条从 8 个固定词里随机选的文本（`这波操作可以 / 主播今天状态不错 / 钻石点点点 / 这个地图我熟 / 下班了明天见 / 666 / 刚来，讲到哪了 / 这个赛季刀皮十连发`）；`names` 数组定义了但未使用。仍受队列 60 上限、`queuePolicy`、`laneGap`、`opacity`、`PollCfg`、`AdmitAll`、统计文件约束。 | 窗口/热键/文字渲染/统计文件/配置热更新全部照常。 |
| `-DemoInterval` | 默认 900ms；只在 `-Demo` 下被检查。`lastDemoMs` 初始 0，所以首个演示条目要等到 `nowMs >= demoInterval`，不是启动立刻；检查挂在 120ms 数据轮询上，实际间隔向上量化到约 120ms 的倍数（例如 150 → 约 240ms 才首条，之后约每 240ms 一条；`<=0` 则每次数据轮询一条）。 | 与 speed/轨道几何无关；不会一次补发错过的多条（每轮最多一条）。 |
| `-Stats` | 只增加 stdout：启动时 `win=0,0 WxH  lanes=N  renderer=dib`；之后每次 `WriteStats` 成功时打一行 `fps=... onscreen=... lanes=used/total queued=...`。 | `overlay-stats.json` 不管有没有 `-Stats` 都写；`fps`/丢弃计数口径不变。 |

- 控制中心/`overlay.js` 启动时不传 `-Demo`/`-Stats`/`-DemoInterval`；它们用于命令行直跑、排查和压测。`startOverlay(extraArgs)` 预留的 `extraArgs` 只给代码内调用（当前 `/api/overlay/start` 调 `overlay.startOverlay()` 不传任何额外参数，`api.js:546`）。
- 因为 `-Demo` 下队列来源和 DEMO 文本固定，`-Demo -Stats -DemoInterval 150` 是压满轨道、验证 `dropFull`、让位与队列淘汰的推荐手测方式；注意配置目录必须存在，否则统计写入会被 `catch` 吞掉。

---

## 8. GPU 迁移必须保持的等价点清单

> 用法：实现子 agent 每完成一项勾一项；验收时逐条对照。标「需拍板」的条目不是基线代码能单独回答的，必须由主 agent 明确选择后再视为通过。

### A. 入口、构建与路径

- [ ] `danmaku-dib.ps1` 现有全部参数名/类型/默认值不变（`FontSize=30, Speed=180, MaxItems=0, Opacity=0.95, Margin=48, Region='full', Feed='', Stats, DemoInterval=900, Demo`）。
- [ ] `--runtime runtime/test-*` 隔离：config/stats 从 `-Feed` 父目录派生；控制端启动的弹幕窗 feed 指向当前 `RUNTIME`；不改写生产 `runtime/overlay-*.json`。
- [ ] 新增 C# 文件/脚本保持 UTF-8 BOM，能被 PS 5.1 `Add-Type -Path` 编译；不引入第三方包。
- [ ] 正常退出码 0（热键/正常返回）、初始化失败以非 0 退出；渲染循环内异常处理策略不悄悄让窗口消失或无限崩溃。
- [ ] `overlay.js` 的命令行、日志前缀/截断、`runtime.overlay` 句柄、退出事件、`taskkill /PID /T /F`、`__stopping` 语义保持不变；`-Renderer gpu|dib` 若新增只做向后兼容的追加参数，不替换旧参数。

### B. 窗口与生命周期

- [ ] DPI 感知在取屏幕尺寸前设置（PMv2，失败退 System Aware）；尺寸按主屏物理像素；`winW = 主屏宽`，`winH = scrH / floor(scrH*0.5) / floor(scrH*0.25)`，左上角 `(0,0)` 覆盖顶部。
- [ ] 透明、置顶、点击穿透、任务栏不显示、Alt+Tab 不显示、启动不抢前台焦点；窗口尺寸/位置与 DIB 版一致。
- [ ] 置顶每 2 秒重新钉一次；窗口被其他 topmost 挤压后能恢复。
- [ ] `Ctrl+Alt+D`（id 1，`MOD_ALT|MOD_CONTROL`，VK `0x44`）能正常退出并释放资源；注册失败不崩；关闭后统计停止更新、`overlay.js` 清 `runtime.overlay`。
- [ ] 无单实例限制的行为保持一致（或主 agent 明确决定新增）；重复启动不会互相杀死、不会误写生产配置。
- [ ] 退出资源清理：热键、窗口、统计/线程收尾；`timeBeginPeriod(1)` 与 `timeEndPeriod(1)` 成对；不残留后台线程/进程。

### C. 时间与渲染循环

- [ ] 各轮询/仲裁/配置/统计节奏保持：数据 120ms、仲裁 70ms、配置 500ms、统计 3000ms、`dt<0.5ms` 跳过；计时用单调高精度时钟而非固定帧数。
- [ ] 位移按 `speed * dt / 1000`（像素/秒）积分，帧率变化不改变横穿时间；出屏严格在 `X + W < 0` 时移除。
- [ ] **需拍板**：帧提交节奏。基线是独立线程目标 90 fps（约 11.11ms，不等垂直同步），空屏也每 Tick Present 并计 `frames`；GPU 若跟随显示器 VSync（60/120/144Hz）或空闲停刷，`fps` 数字和每秒采样次数会与 DIB 不同。无论选哪种，位置/队列/统计的去重口径必须说明并验证。
- [ ] **需拍板**：空闲/无弹幕时是否仍持续提交帧（基线是持续）；若改为按需提交，`fps` 的定义和「弹幕窗是否还在跑」的统计表象需另行约定。
- [ ] 空白帧/窗口刚启动到首条上屏的表现一致：无残留、无花屏、无黑底、无闪白；标题/窗口不可见状态不影响热键退出。

### D. Feed、队列与轨道

- [ ] 300 行历史在启动时被跳过（不产生 `onscreen/queued/dropQueue`）；启动后追加 5 行能全部上屏；首次 prime 在 `File.Exists` 之后，文件不存在不会把游标留在 0。
- [ ] 只读完整 `\n` 行；半行不解析、不推进游标；空行跳过；只取 `t` 字符串并做 `Trim`（行级）；无效行不使整个进程崩。
- [ ] 文件被截断/清空时 `feedPos = len` 跳过已有内容、不回放；异常时游标保持不动；删除重建的边界行为不被无意改成从头回放。
- [ ] 队列上限 60，超出丢队首并 `dropQueue++`；FIFO 顺序；`queuePolicy=queue` 严格队头阻塞、放回队首；`queuePolicy=drop` 无轨道即丢弃并 `dropFull++` 且继续排水；每轮最多成功 6 条、最多尝试 120 次。
- [ ] `FreeLane` 优先级：空轨优先于已让位轨；空轨和 ready 轨内都用随机选择；`last == null` 或 `last.X + last.W + laneGap <= winW` 的判定使用**图块宽（含 Pad）**；进入新轨的条目从 `X=winW` 开始。
- [ ] `AdmitAll` 先拿轨道、拿到才生成图块；轨道满时不光栅化、不重复排队抽取；`maxItems > 0` 时从最早条目挤掉并正确清理 `laneLast`、`dropOld` 计数（默认 0 不触发）。
- [ ] 半屏 12 条目标与自动缩条公式、其余区域公式、`margin` 扣减和 `Y = margin + lane*laneH` 逐字一致；改区域/字号/速度/`margin` 只能重启生效，运行中不动态改轨道。
- [ ] `-Demo` 不读 feed、按 `DemoInterval`（受 120ms 量化）从同词表随机造条；`-Stats` 只影响日志；Demo 仍受配置/统计/策略约束。

### E. 配置与统计文件

- [ ] `overlay-config.json` 默认值、合法值、clamp：region `full/half/quarter`；fontSize 默认 30（API 18–60 取整）；speed 默认 180（60–600 取整）；opacity 默认 0.95（0.2–1，API 保留两位；`<=0` 忽略）；`laneGap` 默认 48（0–800 取整，`config.js` 不导出但 `saveCfg` 合并保留）；`queuePolicy` 默认 `queue`（只认 `queue/drop`）。
- [ ] 热读行为：opacity/laneGap/queuePolicy 每 500ms 从 `-Feed` 目录的 `overlay-config.json` 读取并即时生效；启动后前 500ms 采用 CLI/C# 初值（`laneGap=48`、`queuePolicy=queue`）；`laneGap` 只影响之后的新让位，`queuePolicy` 影响之后的仲裁；不因这些热更新清屏或重启。
- [ ] `saveCfg` 合并旧文件字段不丢 `laneGap`；控制端只对 region/fontSize/speed 变化重启，opacity/queuePolicy 不重启；保持 `/api/state` 里 `overlayCfg` 的 `maxItems=0, speedMin=60, speedMax=600` 等现有契约不被破坏。
- [ ] `overlay-stats.json` 每 3 秒无条件写，字段名/类型/顺序保持：`onscreen, queued, lanes, lanesUsed, dropQueue, dropOld, fps, region, renderer, opacity, at, dropFull, queuePolicy`；`opacity` 为两位小数 JSON 数字，`fps=frames/3.0` 一位小数，`at` 为 Unix 秒；`at` 不超过 15 秒旧值；写失败/文件不存在不崩。
- [ ] `renderer` 值反映实际渲染引擎；若 GPU 失败回退 DIB，应报回退后的真实引擎（P3 失败回退本身另列，不在本次 DIB 基线内）。
- [ ] `-Stats` 的 stdout 两行格式可用于人工比对；控制端启动不传 `-Stats` 仍能拿到统计。

### F. 文字、透明度与视觉

- [ ] 字体仍是 `Microsoft YaHei` 常规、像素单位；没有按条目变粗/彩色/描边/用户名。
- [ ] 图块/文字外包框口径一致：同 `fontSize` 下测得的宽高（含 `Pad=8`）与 DIB 版足以保持 `laneGap` 让位、截断宽度、换行和同屏条数一致；文字超长时同样按 `maxW = min(winW-2*margin, winW*0.62) - 16` 截断并加 `…`，单字符不截断的边界可保留。
- [ ] 阴影是「黑字→半径 3、2 遍可分离 box blur→白字覆盖」的居中柔光效果（无偏移硬描边）；灰阶抗锯齿、无 ClearType 彩边；透明底正确预乘 alpha，无黑边/发白/色晕。
- [ ] 透明度整层生效（白字与黑影按同一比例淡出），效果等价于 `SourceConstantAlpha` 字节/截图对照；不能只淡白字或每条各自乘 alpha。缩放后像素对齐方式不产生明显发虚/抖动。
- [ ] 文本清洗仍在采集侧；渲染端不重复清洗；GPU 不开会让缺字/emoji 比 DIB 多显示内容的自动彩色 fallback（至少要有意说明差异）。
- [ ] 多 DPI（100%/125%/150%）下：窗口大小、图块尺寸、定位按物理像素；多屏时仍只覆盖主屏（或主 agent 明确扩展并验证）。

### G. 其它

- [ ] 没有要求改动采集端 `collector*.js`、`room-tidy.js`、`page-clean.js`、`filter.js` 等；GPU 迁移不破坏控制端其它接口。
- [ ] 1 小时以上运行无内存/GDI/COM/GPU 资源增长，退出后无残留进程。

---

## 9. 容易踩的行为差异风险（按优先级）

1. **帧节奏错位（最高优先）**：TODO 写「8ms」，实际是 90 fps 目标（11.11ms）。如果 GPU 版改成 8ms 或 60Hz VSync，`fps` 会从约 86 变成 125 或 60；`fps` 是控制端/统计文件展示的一部分。位置按 `dt` 积分所以速度不会变，但每帧采样次数、CPU/GPU 用量、演示压测密度观感会变。必须把「帧节拍」与「时间积分」分开，先由主 agent 定口径；不要无意把 DIB 的 8ms 注释当实现。
2. **D2D/DirectWrite 与 GDI+ 的字体度量/抗锯齿/阴影不一致**：图块宽高不同会改变 `last.X + W + laneGap <= winW` 的 ready 时刻，从而改变同屏条数、`lanesUsed`、`dropFull`/`dropQueue`；阴影从「半径3两遍 box blur」换成 D2D 高斯/硬描边/投影会明显改变观感。可用 GDI+ 测量或按基线截图校准宽高与阴影，不要只验证「能显示」。
3. **DirectWrite 自动 fallback 渲染 emoji/彩色字形**：DIB/GDI+ 缺字画方框，GPU 版可能把未清洗或旧 feed 中的 emoji/变体渲染成彩色图形；`text-clean.js` 只在采集侧，手工测试 feed 或旧数据可能绕过它。建议禁用字体 fallback/彩色字形，并同时更新 `text-clean.js` 与渲染字体口径时保持一致（但本次只读不要求改采集端）。
4. **透明度做成单条或只淡白字**：当前 opacity 是整层 `SourceConstantAlpha`，白字、抗锯齿边、黑影一起淡出；且字节是截断 `(int)(opacity*255)` 而非四舍五入/浮点。DComp `Visual.Opacity` 是浮点，若直接用 `0.95` 会与 242/255 有极小差异；一般可接受，但「只淡白字」不可接受。
5. **空屏/队列行为**：当前没有暂停、没有空闲停刷，空屏也每 Tick 清零、Present、计 `frames`；如果 GPU 版用脏矩形/按需提交，统计 `fps` 会骤降，控制端或日志可能误以为卡顿/没跑。这是需要显式决定的行为差异，不应顺手改掉。
6. **Feed 游标 prime 时机**：prime 必须在 `File.Exists` 之后；`len < feedPos` 要跳到 `len` 而非 0；`catch` 不能重置 `feedPos`；只消费完整 `\n` 行。任何一条做错都会导致历史弹幕回放（启动瞬间大量 `dropQueue`）或半行 JSON 丢失/重复。
7. **队列满屏语义**：`queue` 是严格队头阻塞（队首放不回就停下，后面的不越过）；`drop` 是继续消费并 `dropFull++`，不是把队列清空；每轮成功上限 6、尝试上限 120；队列上限 60 丢队首并 `dropQueue++`。三个计数（`dropQueue`/`dropFull`/`dropOld`）不能混用，控制端会把三者相加显示「已丢」。
8. **配置热更新的初值与持久化**：C# 字段初值 `laneGap=48`、`queuePolicy=queue`，要等第一次 500ms 轮询才读文件；`opacity` 启动先取 `-Opacity`；`laneGap` 不在 `loadOverlayCfg` 返回对象里，控制端保存靠 `saveCfg` 合并旧字段来保留，写回时不要只写 `overlayCfg` 五字段而丢掉它；`fontSize` API 夹 18–60，而 `loadOverlayCfg` 本身不夹。改 `region/fontSize/speed` 触发重启并清空屏上/队列，改 `opacity/queuePolicy/laneGap` 不能重启。
9. **统计写入与读取路径**：`overlay-stats.json` 无条件写、非原子、异常吞掉；控制端通过自己的 `RUNTIME/overlay-stats.json` 读并检查 `at` 15 秒新鲜度。把 stats 写回固定生产 `runtime/` 会破坏 `--runtime runtime/test-*` 隔离；写入时缺 `at`/`at` 不是数字会让 `readOverlayStats()` 返回 null。
10. **窗口合成属性与捕获**：`WS_EX_LAYERED` 换成 `WS_EX_NOREDIRECTIONBITMAP` + DComp 后，要重新实测透明、置顶、点击穿透、任务栏隐藏、不抢焦点、F11 之上可见，以及小黄鸭窗口捕获不把弹幕窗抓进去；`WS_VISIBLE` 必须有，`WS_EX_TRANSPARENT` 和 `WS_EX_TOOLWINDOW`/`NOACTIVATE` 的语义不要因换窗口类丢失。渲染循环异常不能把问题表现成窗口静默消失。
11. **热键被生产实例占用**：`RegisterHotKey` 失败不报错，若生产弹幕窗正在运行，隔离实例无法用 `Ctrl+Alt+D` 验证退出/清理；需要先与用户协调停生产或直接按测试实例 PID 核验。不要为了测试杀掉所有 PowerShell 进程（可能伤到生产/控制端）。
12. **编译/编码与 PS 兼容性**：新 C# 源码无 BOM、用 C# 9+ 语法或走 `Add-Type -TypeDefinition` 中文字符串通道，PS 5.1 可能报「常量中有换行符」或乱码；沿用 `.cs` 文件 + UTF-8 BOM + `Add-Type -Path`。`-STA` 由 `overlay.js` 传入，DirectComposition/COM 初始化需在该线程模型下验证。

---

## 10. 手动验证步骤（隔离 runtime，不动生产）

> 以下命令均假设当前目录是 `C:\Users\001\danmaku-overlay\danmaku-overlay`（项目根）；只在隔离 `runtime/test-*` 目录读写。不要把 `-Feed` 指到生产 `runtime/`。启动任何测试实例前先确认生产弹幕窗是否在跑：若在跑，热键测试需要与用户协调暂停生产弹幕窗，或改为核对测试进程 PID 的退出；绝不能用 `taskkill /IM powershell.exe`。

### 10.1 隔离 Demo：窗口、文字、轨道与压测

```bash
mkdir -p runtime/test-gpu-parity
printf '%s\n' '{"region":"half","fontSize":30,"opacity":0.8,"speed":180,"laneGap":48,"queuePolicy":"queue"}' > runtime/test-gpu-parity/overlay-config.json
powershell -NoProfile -STA -ExecutionPolicy Bypass -File app\danmaku-dib.ps1 \
  -Feed runtime/test-gpu-parity/danmaku.jsonl \
  -Region half -FontSize 30 -Speed 180 -Opacity 0.8 \
  -Demo -DemoInterval 150 -Stats
```

把上面的 `danmaku-dib.ps1` 换成 GPU 版入口/渲染器参数后重复同一场景，逐项观察：

- [ ] 启动 stdout 是否打印 `win=0,0 1920x1080  lanes=10  renderer=...`（按实际屏幕分辨率；half + 30 + margin 48 应为 10 条轨道）。
- [ ] 1–2 秒后出现演示弹幕；满屏压测下 `runtime/test-gpu-parity/overlay-stats.json` 每 3 秒刷新一次；`fps` 量级约 86（DIB 基线）或按主 agent 拍板的 GPU 节拍；`onscreen`、`queued`、`lanesUsed`、`lanes` 合理；`queuePolicy=queue` 时 `dropQueue` 在极压测下增长、`dropFull=0`。
- [ ] 另开终端每 1–2 秒 `cat runtime/test-gpu-parity/overlay-stats.json`；检查 `renderer`、`region`、`opacity`、`queuePolicy` 与 `at` 新鲜度。
- [ ] 运行中把同一个配置文件的 `opacity` 改为 `0.3`（保留其余字段），1 秒内白字和黑影整体变淡，PID 不变、窗口不闪清屏；再改 `laneGap` 为 `250` 观察同轨间距变大（只影响新上屏）；改 `queuePolicy` 为 `drop` 后压测观察 `dropFull` 上升、`queued` 不积压、PID 不变。
- [ ] 关闭方式：无生产弹幕窗占用热键时按 `Ctrl+Alt+D`，窗口消失、进程退出码 0、统计文件停止更新；也可仅对测试 PID `taskkill /PID <测试PID> /T /F`。
- [ ] 视觉/交互：背景透明、始终置顶；点击弹幕文字能穿透到下面窗口；任务栏与 Alt+Tab 没有弹幕窗；启动不抢焦点；Windows 显示缩放调到 125%/150% 后重启，尺寸/文字不糊、轨道仍按物理分辨率计算；多显示器只在主屏出现。
- [ ] 满屏 80+ 条（可临时压测 `-DemoInterval 80 -Region full -FontSize 30`）观察无闪烁、无撕裂、无残影；对比 DIB 截图字形、阴影、颜色、透明度；弹幕从右边界进入、左边界完全离开后 `onscreen` 下降。

### 10.2 隔离控制端 API：启动、热更新与重启

终端 A（只读/启动隔离服务；端口用高位，`--runtime` 必须隔离）：

```bash
node app/server.js --ui --runtime runtime/test-gpu-parity-ui --ui-port 8799 --port 19222 --drama-port 19223
```

终端 B：

```bash
curl -s http://127.0.0.1:8799/api/state
curl -s -X POST -H 'Content-Type: application/json' -d '{"region":"half","fontSize":30,"speed":180,"opacity":0.8,"queuePolicy":"queue"}' http://127.0.0.1:8799/api/overlay/config
curl -s -X POST http://127.0.0.1:8799/api/overlay/start
# 等待 4 秒，检查隔离目录里的统计与配置，不要读生产 runtime/
sleep 4
cat runtime/test-gpu-parity-ui/overlay-stats.json
cat runtime/test-gpu-parity-ui/overlay-config.json
curl -s http://127.0.0.1:8799/api/state
```

继续验证：

- [ ] `POST /api/overlay/config {"opacity":0.55}`：返回「即时生效」，`/api/state` 的 `overlayPid` 不变，2 秒内 stats 的 `opacity` 变 `0.55`；弹幕窗调用方不重启。
- [ ] `POST /api/overlay/config {"queuePolicy":"drop"}`：返回即时生效且 PID 不变；高密度 Demo/压测下 `dropFull` 增长。
- [ ] `POST /api/overlay/config {"region":"quarter"}` 或改字号/流速：返回「弹幕窗重启了」，`overlayPid` 变化；重启后 `overlay-stats.json` 的 `region`/`lanes`/`lanesUsed` 按新几何更新；重启前屏上条目被清空（这是基线行为）。
- [ ] 手动把 `laneGap` 写进隔离 `overlay-config.json`，再用 API 改一次 opacity 后检查该文件：`laneGap` 仍在（`saveCfg` 合并）。
- [ ] `/api/overlay/stop` 后 `overlayPid=0`，随后 `overlay-stats.json` 超过 15 秒不再新鲜；面板/`/api/state` 的 `overlayStats` 变 null。
- [ ] 测试结束只停隔离服务/隔离弹幕窗，删除的只应是 `runtime/test-gpu-parity*` 这些测试目录。

### 10.3 隔离真实 feed：prime、截断、半行

```bash
mkdir -p runtime/test-gpu-parity-feed
for i in $(seq 1 300); do
  printf '{"id":%d,"ts":0,"u":"tester","t":"history-%d","k":"chat"}\n' "$i" "$i"
done > runtime/test-gpu-parity-feed/danmaku.jsonl
powershell -NoProfile -STA -ExecutionPolicy Bypass -File app\danmaku-dib.ps1 \
  -Feed runtime/test-gpu-parity-feed/danmaku.jsonl -Region quarter -FontSize 30 -Stats
```

- [ ] 不传 `-Demo`，启动约 3 秒后读 `runtime/test-gpu-parity-feed/overlay-stats.json`：`onscreen=0, queued=0, dropQueue=0`（300 行历史一条都不回放）。
- [ ] 另开终端追加 5 条新行：

```bash
for i in 1 2 3 4 5; do printf '{"t":"live-%d"}\n' "$i"; done >> runtime/test-gpu-parity-feed/danmaku.jsonl
```

等 4 秒：`onscreen` 应出现 5 条（四分之一屏 4 条轨道会分两轮上屏），`queued` 不长期堆积；`onscreen` 随弹幕离屏在约 10 秒内回到 0。

- [ ] 半行：先 `printf '{"t":"half' >> runtime/test-gpu-parity-feed/danmaku.jsonl`，等 2 个统计周期 `onscreen` 不因半行增加、`queued` 不出现垃圾；再 `printf 'line"}\n' >> ...` 补全后该条「halfline」正常上屏。
- [ ] 截断：运行中 `printf '{"t":"after-clear"}\n' > runtime/test-gpu-parity-feed/danmaku.jsonl`（长度变短），等 2 个统计周期：新行上屏，历史不再回放；`dropQueue` 不增加。
- [ ] 删除：运行中删除测试 feed，再重建并追加新行，确认进程不崩、按 §4.2 的游标规则继续；不要用生产 feed 做这一步。

### 10.4 小黄鸭与生产路径回归（主 agent/用户确认）

- [ ] 仅在生产实例按既定流程回归（普通权限启动，不要用会杀进程的脚本）：小黄鸭窗口捕获模式下抓浏览器画面不含弹幕窗；补帧帧数不因弹幕窗波动。
- [ ] 检查生产 `runtime/overlay-stats.json` 的 `at` 在 15 秒内、`renderer` 正确；控制中心面板「弹幕窗」行正常显示，不把 `queued`/`dropQueue`/`dropFull` 混在一起。
- [ ] 确认 `C:\Users\001\danmaku-overlay\runtime\`（仓库外空目录）未被误写；所有临时测试目录已清理。

### 11. 选卡（2026-12-20 追加，CHANGELOG 第五十节）

- `GpuOverlay.Run` 现在是 13 参（第 13 参 `adapterMode`：`auto`/`discrete`/`integrated`）；`danmaku-dib.ps1 -Adapter` 透传。`auto` 时行为与第 1–10 节记录完全一致（`D3D11CreateDevice(HARDWARE)` 默认顺序）。
- `overlay-stats.json` 在 GPU 下多出 `adapter`（实际适配器名）与 `adapterMode`（**实际生效**模式；显式选卡失败回退后为 `auto`）。DIB 统计不带这两个字段。
- 因此上文 §3.1 关于 `loadOverlayCfg` / `/api/overlay/config` 的字段清单、§3.2 的 13 字段清单，已是选卡之前的状态；现状：`loadOverlayCfg` 还返回 `renderer`、`gpuAdapter`，API 的 `changed` 还包含 `renderer`、`gpuAdapter`。
