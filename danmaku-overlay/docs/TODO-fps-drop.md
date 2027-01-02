# 小黄鸭补帧掉帧（约 5 fps）排查与优化方案

> 状态：**逐项确认中**（O5 已于 2027-01-02 实施，自检通过，LS 实测收益待测；O7 已于 2027-01-02 实测**不采用**——去掉 `WS_EX_LAYERED` 后跨进程点击穿透回归，代码已回滚；其余待确认）
> 创建：2027-01-02
> 依据：对当前源码的静态阅读（行号基于当日代码快照，后续改动可能漂移）
> 现象：点击「开始抓弹幕」并渲染弹幕后，小黄鸭（Lossless Scaling）补帧输出帧率比未开启时低约 5 fps；要求弹幕显示（内容、可读性）与补帧效果（输出帧率、顺滑度）均保持正常

---

## 0. 当前链路（便于对照）

```
抖音直播页 / 短剧播放器
  ├─ CDP 旁听：Network.enable → webSocketFrameReceived（全量 CDP 消息 JSON.parse）
  ├─ protobuf 解码 → 清洗/去重/关键词/冷却过滤
  ├─ appendFeed：每条弹幕 fs.appendFileSync 追加到 runtime/danmaku*.jsonl
  ├─ collector.loop：每 200ms Runtime.evaluate(readExpr)；每 2s 注入 hide/pageClean
  └─ writeState：每 800ms 覆盖写 state.json

弹幕窗 danmaku-overlay.exe（D3D11 + D2D + DirectComposition，独立进程）
  ├─ 窗口：WS_POPUP | WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP
  │        宽 = 全屏宽（GetSystemMetrics(0)），高 = full / half / quarter
  ├─ 渲染线程（AboveNormal）：
  │     每 120ms  PollFeed（File.Exists + FileInfo + 打开读）
  │     每 70ms   AdmitAll（最多 6 条）→ MakeTile（GDI+ 生成文字图 + 两遍盒式模糊 + 预乘 + 上传 D2D 位图）
  │     每 500ms PollCfg；每 3000ms WriteStats
  │     有弹幕 → 每帧 Clear 全屏 + 画位图 + Present(1,0) 阻塞到 vblank + DComp Commit
  │     无弹幕 → 不绘制，但按合成器时钟/90fps 定时器唤醒
  └─ 小黄鸭：捕获画面（窗口捕获或全屏/显示器捕获）→ 光流插帧 → 输出
```

---

## 1. 可能原因及依据

| 编号 | 原因 | 依据（源码位置） |
|---|---|---|
| R1 | **渲染线程同步执行重活且优先级偏高**（最可能主因）。弹幕密时单次 Tick 被 GDI+ 逐条 `MakeTile` 拉长到数十毫秒，占满 CPU 时间片；弹幕窗渲染线程 `AboveNormal`，会抢占普通优先级的小黄鸭补帧线程 | `GpuOverlay.cs:793` `renderThread.Priority = AboveNormal`；`1442-1449` Tick 顺序执行 `PollFeed`/`AdmitAll`/`PollCfg`/`WriteStats`；`1467-1486` 每 70ms 最多 6 条；`1512` 每条新弹幕同步 `MakeTile`；`1631-1707` GDI+ 每次新建 `Bitmap`/`Graphics`、`MeasureString` 超长时循环重测、`DrawString`、`Blur`（`1710-1748`，纯 C# 两遍 7 抽头循环）、逐像素 alpha 预乘（`1687-1705`） |
| R2 | **全屏透明层每帧 Present，抢占 GPU 与同一 vblank**。活跃期无条件 `Present(1,0)` 阻塞到 vblank，无论画面是否变化均按显示器刷新率提交；与 LS 输出窗争用同一合成器/vblank 队列，偶发 miss 就丢帧。每帧全屏 Clear（约 8MB@1080p×60≈480MB/s） | `GpuOverlay.cs:738` `winW = GetSystemMetrics(0)`；`858-860` 窗口全屏宽+topmost；`1588` 每帧全屏 Clear；`1615` `Present(1,0)`（上方 `1610-1614` 注释明确会阻塞到 vblank）；`1624` DComp Commit；`1363-1368` 活跃帧由 Present 节奏驱动 |
| R3 | **`WS_EX_LAYERED` 透明分层窗阻断视频的硬件叠加平面（MPO）**，DWM 合成多一层全屏 alpha 混合，可能使视频回退 GPU 合成，进一步挤占 LS 光流所需的 GPU/显存带宽。透明度实际由 DComp EffectGroup 承担，`LWA_ALPHA(255)` 基本冗余 | `GpuOverlay.cs:859` 扩展样式含 `WS_EX_LAYERED`；`866-867` `SetLayeredWindowAttributes(...,255,LWA_ALPHA)`；`1225-1250` 已有 `IDCompositionEffectGroup` 设整体 opacity；`543` 注释说明 `WS_EX_LAYERED + WS_EX_TRANSPARENT` 是点击穿透组合 |
| R4 | **采集端 CDP 全量放大负载**。`Network.enable` 使浏览器把所有网络事件与每个 WS 二进制帧以 JSON（含 base64）发给 Node；Node 对每条 CDP 消息 `JSON.parse`，双端 CPU 放大，干扰浏览器视频渲染调度。另有 200ms 一次页面主线程 `Runtime.evaluate`、每 2 秒两次样式注入 | `collector.js:88` `Network.enable`；`cdp.js:28` 每条消息 `this.handle(ev.data)`，`cdp.js:34` 无条件 `JSON.parse`；`collector.js:157` 每 200ms `cdp.ev(readExpr)`，`249` 循环 `sleep(200)`；`collector.js:216-226` 每 2s `hideExpr`/`pageClean.apply` |
| R5 | **同步文件 IO、定时器唤醒与执行顺序**。每条弹幕 `appendFileSync` 同步写 Node 主线程；弹幕窗每 120ms 执行 `File.Exists/FileInfo/FileStream` 打开（60 次/秒）触发 Defender 扫描；`timeBeginPeriod(1)` + 空闲 60~90fps 唤醒。**顺序问题**：若 LS 为全屏/显示器捕获，topmost 弹幕层会被一起抓进补帧（文字移动是最耗光流场景，且易出伪影）；若弹幕窗先出现，LS 选窗易抓错 | `state.js:103` `fs.appendFileSync`；`collector.js:242` 800ms `writeState`；`GpuOverlay.cs:1754-1771` 每 120ms 打开 feed 文件；`GpuOverlay.cs:736` `timeBeginPeriod(1)`；`1399` `clockWait(..., 100)` / `1427-1429` 90fps 定时 `Thread.Sleep` |

---

## 2. 解决方案及优先级（逐项待确认）

> 状态标记：`[ ] 待确认` → `[~] 已确认待实施` → `[x] 已实施并验证` / `[-] 不采用`
> 总原则：先 P0 零代码定位与止血；再 P1 渲染端减负（不改观感）；再 P2 采集端降载 / 帧提交取舍；P3 架构级仅兜底。

| 编号 | 优先级 | 动作 | 状态 | 预期收益 / 代价 |
|---|---|---|---|---|
| O1 | P0 | **消融对照定位**：四组各跑 3 分钟——只开 LS；加采集不开弹幕窗；只开弹幕窗 `-Demo` 不采集；全开。分清 5 fps 中采集端 vs 渲染端各占多少 | [x] 已完成（2027-01-02）：**仅采集不掉帧，开启渲染弹幕后掉帧 → 渲染端为主** | 无代码改动；一次定位主因，决定后续取舍 |
| O2 | P0 | **拆显卡**：双显卡机器用现有 `-Adapter` 把弹幕窗放核显，LS/视频留在独显（零代码，先试） | [ ] 待确认 | 可能直接拿回全部 5 fps；单显卡无效 |
| O3 | P0 | **LS 改窗口捕获视频窗口**，不捕获显示器/全屏；LS 侧关闭无关特效与垂直同步排队（若原本已是窗口捕获取后一半） | [ ] 待确认 | 去掉「弹幕进光流」的光流负载与补帧伪影；配置级，零代码 |
| O4 | P0 | **弹幕窗 `region` 从 `full` 降到 `half`/`quarter`**（先量化收益再决定是否保留；当前 `runtime/overlay-config.json` 已是 `half`，只剩 `quarter` 可试） | [ ] 待确认（降级：已是 half） | 透明层面积/合成带宽大幅下降；代价：弹幕覆盖区域受限，属视觉取舍 |
| O5 | P1 | **渲染线程降优先级 + 去掉 `timeBeginPeriod(1)`**（`AboveNormal`→`Normal/BelowNormal`），让 LS 优先调度 | [x] 已实施（默认 `BelowNormal`；可用环境变量 `DANMAKU_GPU_PRIORITY=below\|normal\|above` 对照；`winmm` 两个 P/Invoke 与全部调用已删） | 低风险、小改动；预期拿回大部分 CPU 抢占部分 |
| O6 | P1 | **空闲改为事件等待**：无弹幕时不按 60~90fps 唤醒，入队有新弹幕再唤醒 | [ ] 待确认 | 减少空闲期唤醒与功耗；改动集中在渲染循环 `Pace` |
| O7 | P1 | **去掉 `WS_EX_LAYERED` + `LWA_ALPHA`**，保留 DComp 透明度；点击穿透改用 `WM_NCHITTEST` 返回 `HTTRANSPARENT` | [-] 不采用（实测跨进程穿透回归：非分层窗下 WS_EX_TRANSPARENT + WM_NCHITTEST→HTTRANSPARENT 只对同线程生效，与 CHANGELOG 第四十九节一致） | 给视频恢复硬件叠加平面/减少一层 DWM 重定向的机会；需实测视觉与穿透无回归 |
| O8 | P1 | **`MakeTile` 去同步化**：① 按「文本+字号」LRU 缓存（短剧历史弹幕重复率高）② 复用同一 `Graphics` 做 `MeasureString` ③ `MakeTile`/模糊移到后台生产者线程，渲染线程只提交就绪贴图，未就绪下一帧上屏 ④（更彻底）DirectWrite 替代 GDI+ | [ ] 待确认 | 性价比最高的代码项，消除渲染线程长阻塞；代价：上屏最多晚 1 帧（~16ms），缓存内存很小 |
| O9 | P2 | **CDP 旁听降载**：`Conn.handle` 在 `JSON.parse` 前用子串预筛（非 `webSocketFrameReceived` 直接丢）；`Network.enable` 传小缓冲参数；`readExpr` 200ms→500ms；样式注入只在 URL 变化时做；更大改动为页面内 hook WebSocket 替代全量 CDP | [-] O1 后暂缓（仅采集不掉帧，非主因） | 降低浏览器与 Node CPU；代价：上屏延迟多几十~一两百 ms，hook 方案要处理 CSP/刷新 |
| O10 | P2 | **文件 IO 合批/降频**：`appendFeed` 每 100ms 合批写；`writeState` 800ms→2s；弹幕窗 `PollFeed` 120ms→200~250ms 或改修改时间触发 | [-] O1 后暂缓（仅采集不掉帧，非主因） | 减少同步写盘与 60 次/秒打开关闭引起的抖动；代价：延迟微增 |
| O11 | P2 | **帧提交策略**：弹幕内容按 30fps 提交（隔一个 vblank `Present(0,0)`，保留 3 缓冲避免 12~57ms 背压）；或每帧只清脏矩形/只刷弹幕带 | [ ] 待确认 | vblank/填充率占用减半；代价：高速滚动顺滑感略降，脏矩形需防残影 |
| O12 | P3 | **架构级兜底（不推荐）**：弹幕改回视频页内 canvas/合成层（rAF）渲染，去掉第二顶层窗与跨进程文件；或 LS 独占全屏 + 弹幕走独立叠加通道 | [ ] 待确认 | 理论上限最高；破坏「采集/渲染隔离」架构、侵入目标页面、成本与风险最高，仅当 O1~O11 仍差 >2fps 时考虑 |

---

## 3. 适用场景与权衡

- **单显卡**：O2 无效；主要靠 O5~O8 降渲染开销 + O9~O10 降采集负载 + O11 降提交频率。
- **双显卡**：O2（弹幕窗核显）优先验证，可能是零改动拿回 5 帧的唯一路径。
- **LS 全屏/显示器捕获**：O3 优先，否则弹幕文字既拖光流又可能出补帧伪影，收益大于任何代码优化。
- **120/144Hz**：全屏透明层每帧提交代价更高，O4 与 O11 收益被放大。
- **直播突发弹幕 / 互动多**：渲染端（O8）与采集端（O9）都要做；低密度房间主要受 O8 的同步阻塞影响。
- **代价底线**：O4（缩窗）、O11（30fps）、O9/O10（延迟增）是可见取舍，按「先做不改变观感的 O5~O8，再看是否接受 O4/O11」的顺序推进。

---

## 4. 验证指标

| 指标 | 测法与目标 |
|---|---|
| 小黄鸭输出 FPS 均值/最低值/1% low | 同场景（同一房间/同一集、同画质、同 LS 设置）3 分钟 ×3 次取中位；基线=不开采集不开弹幕窗，目标差距 ≤1~2 fps 且 1% low 不恶化 |
| LS 帧时间分布与丢帧计数 | PresentMon 或 LS 自带统计：p50/p99 帧时间、dropped/missed 帧数 |
| 弹幕窗自身健康度 | `overlay-stats.json`：`pacedFps` 稳定、`slowFrames` 下降、`drawMsAvg`/`frameMs` 不恶化 |
| CPU 占用 | 弹幕窗进程、Node 进程、浏览器 renderer/GPU 进程分别对比 |
| GPU 占用与合成方式 | 任务管理器 GPU 3D/Copy 占比；PresentMon 的 PresentMode 是否由 Composed 回到 Hardware/Overlay（对应 MPO 恢复） |
| 弹幕功能回归 | 上屏条数/成功率、`ts→上屏` 延迟分布、字体/描边/滚动视觉无变化 |
| 稳定性 | 长跑 30 分钟无 `slowFrames` 累积、无 `D2DERR_RECREATE_TARGET`/Present 失败、LS 输出无闪烁卡顿 |

---

## 附录 A：O1 消融对照操作手册（A 基线 / B 只采集 / C 只渲染 / D 全开）

目标：判断 5 fps 损失中「采集端」与「渲染端」各占多少。

### A0 准备（全程不变）
- 场景固定：同一个直播间（挑平时最卡、弹幕较密的那个），**全程不切房、不刷新页面、不改清晰度**。
- 小黄鸭设置固定并先记下来：帧生成倍率、捕获 API（自动/WGC）、缩放模式、显示器分辨率/刷新率。
- 关掉无关程序；电源模式固定（高性能）；小黄鸭先正常工作。
- 当前控制中心弹幕窗参数（C 组要用同样的）：`region=half, fontSize=20, speed=130, opacity=0.55, maxItems=0, gpuAdapter=discrete`
- 控制中心接口地址：`http://127.0.0.1:8787`

### 第 0 步：预热 + 隐藏网页自带弹幕
控制中心点「开始抓弹幕」→ 等弹幕窗起来、有弹幕在滚（约 10 秒）→ 点「停止抓弹幕」。
之后**不要刷新浏览器页面**（隐藏网页弹幕的样式已注入页面，停止后仍在）。若误刷新/换房，重做本步。

### 第 1 组 A：只补帧（基线）
- 状态：采集停、弹幕窗关（控制中心按钮显示「开始抓弹幕」）。
- 等 15 秒 → 计时 2~3 分钟 → 每 30 秒记一次小黄鸭 FPS 读数（4~6 个），填入下表。
> 备注：小黄鸭画面里此时已无网页自带弹幕（样式仍生效），与 B/C/D 画面一致。

### 第 2 组 B：只采集、不渲染
- 控制中心点「开始抓弹幕」（采集+弹幕窗一起起）；等弹幕窗起来 2 秒后单独关弹幕窗：
  ```powershell
  Invoke-RestMethod -Method Post http://127.0.0.1:8787/api/overlay/stop
  ```
- 确认：控制中心弹幕数在涨、弹幕窗已关（屏上无弹幕）。
- 等 15 秒 → 计时 2~3 分钟 → 每 30 秒记一次 FPS；同时记「当前 N 条/10 秒」的典型值（取 3 次）。

### 第 3 组 C：只渲染、不采集（Demo 弹幕）
- 先停采集（确认弹幕窗也关着）：
  ```powershell
  Invoke-RestMethod -Method Post http://127.0.0.1:8787/api/stop
  ```
- 启动 Demo 弹幕窗（`-DemoInterval` = 10000 ÷ B 组每秒条数；例：20 条/10 秒 = 2 条/秒 → 500）：
  ```powershell
  & "C:\Users\001\danmaku-overlay\danmaku-overlay\bin\danmaku-overlay.exe" -Demo -DemoInterval 500 -Region half -FontSize 20 -Speed 130 -Opacity 0.55 -MaxItems 0 -Adapter discrete
  ```
- 等 15 秒 → 计时 2~3 分钟 → 每 30 秒记一次 FPS。
- 结束后关掉：
  ```powershell
  taskkill /IM danmaku-overlay.exe /F
  ```

### 第 4 组 D：全开（现状）
- 控制中心点「开始抓弹幕」（采集+弹幕窗一起开）。等 15 秒 → 计时 2~3 分钟 → 每 30 秒记一次 FPS；记「当前 N 条/10 秒」。

### 记录表（填完回传）
| 组 | 说明 | 4~6 个 FPS 读数 | 中位 / 最低 | 弹幕速率(条/10秒) | 备注 |
|---|---|---|---|---|---|
| A | 只补帧 | | | — | |
| B | 只采集 | | | | |
| C | 只渲染(Demo) | | | — | |
| D | 全开 | | | | |

### 判定规则（拿到数据后一起看）
- `A−B ≥ 3~4` → 采集端为主 → 走 O9 / O10
- `A−C ≥ 3~4` → 渲染端为主 → 走 O5~O8 / O11 / O4
- B、C 各自掉得少、D 掉得多 → 两端叠加或共享资源争用（CPU 核 / GPU / vblank）
- 都几乎不掉 → 本轮未复现，换回真正掉帧时的房间/场景再测

---

## 5. 逐项确认记录（对话中逐条勾选后回填）

| 编号 | 确认结论 | 备注/实测结果 |
|---|---|---|
| O1 | 已确认（2027-01-02）：**仅采集不掉帧，开启渲染弹幕后掉帧 → 渲染端为主** | 按附录 A 的 A/B 两组对照观察；B（只采集）FPS 与基线基本一致，渲染弹幕（C/D）才下降。O9/O10 降为暂缓；优先序见第 6 节 |
| O2 | | |
| O3 | | |
| O4 | | |
| O5 | 已确认并实施（2027-01-02） | 渲染线程 `AboveNormal`→`BelowNormal`（默认；`DANMAKU_GPU_PRIORITY=normal\|above` 可 A/B 对照）；删除 `timeBeginPeriod(1)` / `timeEndPeriod(1)` 及两条 winmm P/Invoke；`init: GPU init complete` 日志新增 `prio=`。隔离目录 + `-Opacity 0.0` 不可见 Demo 自检：日志 `prio=BelowNormal`，进程线程表出现 BasePriority 7 线程；compositor-clock 空闲路径正常，活跃 Demo `pacedFps≈166`、`slowFrames=0`；`DANMAKU_GPU_SELFTEST_PACE=timer` 回退路径空闲节奏由 90fps 变为约 64~65fps（默认 ~15.6ms Sleep 粒度，仅空闲轮询，不影响出弹幕帧）。LS 输出 FPS 实际收益待结合 O1 实测。 |
| O6 | | |
| O7 | 已实测，**不采用**（2027-01-02）：非分层窗下跨进程点击穿透回归，代码已回滚 | 按施工单实施试验改动（`GpuOverlay.cs`：exStyle 去掉 `WS_EX_LAYERED`、删 `SetLayeredWindowAttributes` 及其 P/Invoke/`LWA_ALPHA`/`WS_EX_LAYERED` 常量，保留 DComp effect group 透明度与 `WM_NCHITTEST→HTTRANSPARENT`，`LogWindowChecks` 同步去 LAYERED 字段）后用隔离探针实测。<br>**探针命令**：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -Region full -Opacity 0.0 -Seconds 8`（隔离 runtime `%TEMP%\danmaku-gpu-probe-28768`，不碰生产实例/runtime）。<br>**exstyle 实测**：`[gpu] window: hwnd=0x12B0934 ... exstyle=0x082000A8`，hitprobe 读回 `exstyle=0x082000A8 layered=False transparent=True noredirection=True`（已无 0x80000 `WS_EX_LAYERED`）。<br>**hitprobe 关键行**：`found=1 ownerPid=28768 hitprobePid=31500`、`point=960,540 wfp=0x12B0934 isSelf=True`、`point=480,270 wfp=0x12B0934 isSelf=True`、`point=1440,540 wfp=0x12B0934 isSelf=True`（命中 hwnd 即探针自己的窗，非生产窗，结果可信）→ **`CLICK-THROUGH: FAIL`**。<br>**渲染/性能未回归**：`GPU init complete (... paced=present-vsync/idle-compositor-clock prio=BelowNormal opacity=effect-group)`；`avgPacedFps=165.1 slowFrames=0 exitCode=0`；`stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`。<br>**视觉实测**（`-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\o7-shot.png`）：截图中字号 34 的探针弹幕（“主播今天状态不错”“这个赛季……”）清晰上屏、半透明约 55%（暗底白色文字最亮采样 lum≈152，与 0.55×255+0.45×27≈152 吻合）、无花屏/黑底/残影；同屏生产弹幕（字号 20，如“反向扶贫的来了”“关键是有也不说”）观感一致可读。该轮 half 区域 hitprobe 采样点 480,270 同样 `wfp=0x1B057E isSelf=True`，`CLICK-THROUGH: FAIL`；`avgPacedFps=165.2 slowFrames=0 exitCode=0`。<br>**结论**：与 CHANGELOG 第四十九节历史实测互证——非分层窗下 `WS_EX_TRANSPARENT` + `HTTRANSPARENT` 只对同线程窗口生效（进程内 `WindowFromPoint isSelf=False` 是同线程假象，跨进程 hitprobe `isSelf=True` 才是真判据），**保留 `WS_EX_LAYERED` 是跨进程点击穿透的必要代价**。改动已 `git checkout -- app/GpuOverlay.cs` 回滚，`bin\danmaku-overlay.exe` 未重建未替换。 |
| O8 | | |
| O9 | | |
| O10 | | |
| O11 | | |
| O12 | | |

---

## 6. O1 之后的处理顺序（2027-01-02 判定：渲染端为主）

**结论**：只采集不掉帧，开启渲染弹幕后才掉 → 优先做渲染端（O2/O3/O7/O8/O11 + 复测 O5）；采集端 O9/O10 暂缓。

原则：每步只改一项 → 测 2~3 分钟 → 记读数 → 有效保留、无效回滚，避免多项叠加后说不清归因。

| 顺序 | 项 | 为什么先做 | 怎么验 |
|---|---|---|---|
| 1 | **先复测 O5 现状** | O5 已实施（渲染线程 `BelowNormal` + 删 `timeBeginPeriod`），但还没在补帧场景量过 | 开 LS + 正常「开始抓弹幕」看 2~3 分钟 FPS，对比你之前记的「掉 5 帧」；已回上就停在这里，不用继续动刀 |
| 2 | **O3 确认 LS 捕获方式** | 若 LS 是全屏/显示器捕获，弹幕文字会进光流；「渲染才掉」最直接的零成本解释 | 看 LS 里选的是窗口还是全屏/显示器；若是全屏改为捕获视频窗口后重测 |
| 3 | **O2 拆显卡**（仅双显卡） | 当前 `runtime/overlay-config.json` 里 `gpuAdapter=discrete`（弹幕窗在独显）；若 LS 也在独显，改放核显是关键 | 控制中心「选卡」切到核显重启弹幕窗，重测 2 分钟 |
| 4 | **O7 去 `WS_EX_LAYERED` + `LWA_ALPHA`** | 分层透明窗阻断 MPO、多一层 DWM 重定向；DComp 已能承接透明度 | 改后确认弹幕视觉/点击穿透无回归 + FPS。**已测（2027-01-02），不采用**：去 LAYERED 后跨进程穿透回归（hitprobe `CLICK-THROUGH: FAIL`），代码已回滚，见第 5 节 O7 |
| 5 | **O8 MakeTile 去同步化**（缓存 + 后台线程） | 渲染端最大 CPU 热点：GDI+、模糊、逐像素都在渲染线程同步做 | FPS + 控制中心弹幕窗统计（`drawMsAvg`/`slowFrames`） |
| 6 | **O11 帧提交降半（30fps）或脏矩形** | 若前几项还差 1~2 fps，用它收尾 | 肉眼顺滑度 + FPS |
| 7 | **O6 空闲唤醒 / O4 试 quarter** | 低优先：O6 只影响空闲期；O4 当前已是 `half`，只有 `quarter` 可试 | 低收益，按需 |
| — | O9 / O10 | O1 证明采集端非主因，已标 `[-]` 暂缓 | — |
