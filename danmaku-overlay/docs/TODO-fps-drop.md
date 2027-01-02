# 小黄鸭补帧掉帧（约 5 fps）排查与优化方案

> 状态：**逐项确认中**（O5 已于 2027-01-02 实施，自检通过，LS 实测收益待测；O7 已于 2027-01-02 实测**不采用**——去掉 `WS_EX_LAYERED` 后跨进程点击穿透回归，代码已回滚；O8 已于 2027-01-02 实施 ①②③（LRU 缓存 + 复用测量 Graphics + 后台贴图线程，④ DirectWrite 未做），自检通过，LS 实测收益待测；O11 已于 2027-01-02 实施**提交节奏分数开关** `DANMAKU_GPU_PRESENT=full|half|m/n`（默认仍 `full` 不改现状，`half` 兼容旧配置，新增 `3/5` 本机 165Hz 实测 ≈99fps，脏矩形未做，LS 实测收益待用户 A/B 后决定是否改默认）；其余待确认）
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
| O8 | P1 | **`MakeTile` 去同步化**：① 按「文本+字号」LRU 缓存（短剧历史弹幕重复率高）② 复用同一 `Graphics` 做 `MeasureString` ③ `MakeTile`/模糊移到后台生产者线程，渲染线程只提交就绪贴图，未就绪下一帧上屏 ④（更彻底）DirectWrite 替代 GDI+ | [x] 已实施（2027-01-02）：①②③ 已做——LRU 缓存（text+fontSize，≤400 条/≤16MB）+ 复用测量 Graphics + `danmaku-tile` 后台线程（BelowNormal）栅格化，未就绪贴图 `Bmp=null` 跳过、下帧上屏，失败回退同步路径；④ DirectWrite 未做（见第 5 节） | 性价比最高的代码项，消除渲染线程长阻塞；代价：上屏最多晚 1 帧（~16ms），缓存内存很小 |
| O9 | P2 | **CDP 旁听降载**：`Conn.handle` 在 `JSON.parse` 前用子串预筛（非 `webSocketFrameReceived` 直接丢）；`Network.enable` 传小缓冲参数；`readExpr` 200ms→500ms；样式注入只在 URL 变化时做；更大改动为页面内 hook WebSocket 替代全量 CDP | [-] O1 后暂缓（仅采集不掉帧，非主因） | 降低浏览器与 Node CPU；代价：上屏延迟多几十~一两百 ms，hook 方案要处理 CSP/刷新 |
| O10 | P2 | **文件 IO 合批/降频**：`appendFeed` 每 100ms 合批写；`writeState` 800ms→2s；弹幕窗 `PollFeed` 120ms→200~250ms 或改修改时间触发 | [-] O1 后暂缓（仅采集不掉帧，非主因） | 减少同步写盘与 60 次/秒打开关闭引起的抖动；代价：延迟微增 |
| O11 | P2 | **帧提交策略**：弹幕内容按 30fps 提交（隔一个 vblank `Present(0,0)`，保留 3 缓冲避免 12~57ms 背压）；或每帧只清脏矩形/只刷弹幕带 | [x] 已实施（2027-01-02）：**半频提交开关** `DANMAKU_GPU_PRESENT=half`（隔一个 vblank 提交一帧，60Hz≈30fps、本机 165Hz≈82fps）；**默认仍 `full`**，需 LS 实测 A/B 后由用户决定是否改默认；脏矩形未做（D2D 抗锯齿文字重叠下清脏矩形残影风险高，不采用）；2027-01-02 扩展为通用分数 **`DANMAKU_GPU_PRESENT=m/n`**（`1<=m<n<=16`，`half` 保留为 `1/2` 兼容、无效值回退 `full`），本机 165Hz 实测 **`3/5`≈99fps**（avgPacedFps=99.3、slowFrames=0），回归 full≈165、half≈82.9，见第 5 节 O11 与 CHANGELOG 七十 | vblank/填充率占用按比例下降（3/5 约省 40%）；代价：高速滚动顺滑感略降（165Hz 下 3/5 变化很小，60Hz 下 60→36 更明显） |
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
| O8 | 已确认并实施（2027-01-02）：①②③ 已做，④ DirectWrite 不做 | **实现**（`app/GpuOverlay.cs`，纯 ASCII / C# 5，未改采集端/窗口样式/其它项）：<br>① 渲染线程只做测量/截断（`MeasureTile`，复用单个 1×1 `Bitmap`+`Graphics`+预设 flags 的 `StringFormat`，替代每条 `new Bitmap/Graphics/StringFormat`），`MeasureString` 参数、截断循环与 w/h 公式与原 `MakeTile` 一致；<br>② LRU 缓存（`Dictionary`+`LinkedList`，key=`text+"|"+fontSize`，value=成品预乘紧凑 BGRA `{pix,w,h}`），上限 ≤400 条且 ≤16MB；命中时只 `CreateTileBitmap` 上传，不碰 GDI+；<br>③ 后台生产者线程 `danmaku-tile`（`IsBackground`、`BelowNormal`、自建同参 `Font`，GDI+ 对象线程私有）；`RasterizeTile` 为原栅格化/`Blur`/预乘/repack 原样迁移；请求队列（渲染→生产者）与完成队列（生产者→渲染）由 `tileLock` 保护并用 `AutoResetEvent` 唤醒；同 key 在途 job 由 `TileWait` 合并（后来者挂同一 job，结果出来逐个建 bitmap，请求不随重复文本膨胀）；`Tick` 开头 `DrainTiles()` 非阻塞收割：结果入缓存，存活 `Item` 挂 `Bmp`（下一帧起上屏，≤1 帧延迟），已被 `Move`/`maxItems` 淘汰的只入缓存不建 bitmap（不泄露 COM 引用）；`Bmp==null` 的贴图 `DrawFrame` 原本就跳过，`Move`/`FreeLane` 用同步测得的 W，车道语义不变；<br>④ 同步回退：producer 启动失败 / 字体创建失败 / 中途退出 / 单 job 出错时，渲染线程在 `SyncResolveWait` 里用 `MakeTile`（自己的 `font`）同步栅格化，功能不瘫；<br>⑤ 诊断（仅进 verbose 日志，stats JSON 15 字段契约未动、未加键）：`GPU init complete ... tiles=async+lru`（回退 `tiles=sync`）；2s `tick` 行追加 `tileHits tileMiss tilePending tileMsAvg measMsAvg tileCache`；`render loop end` 追加 `tileHits/tileMiss/tilePending/tileCache`；<br>⑥ 退出：`CleanupGpu` 先 `StopTileProducer()`（通知 + `Join(500)`，超时放生后台线程，释放生产者 `Font`），再 Dispose 渲染线程的测量 `StringFormat/Graphics/Bitmap` 并清空缓存/等待表。<br>**像素一致性**：独立脚本对 13 组文本（含超长截断、ASCII/emoji/中英混排、200 字压力串）× 字号 30/20 比较旧 `MakeTile`（每条新建 GDI+ 对象）与新路径（复用测量 + `RasterizeTile`）：w/h/字节全等（diff=0，如 fs30 超长 1181×56、fs20 超长 1173×43）。<br>**实测**（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；以下各轮均 `tiles=async+lru`（回退轮除外）、`stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、`exitCode=0`）：<br>- 基线：`-Demo -Stats -DemoInterval 300 -Region quarter -Opacity 0.0 -Seconds 10` → `avgPacedFps=166.1 slowFrames=0`；2s `tick` 中 `tileHits` 2→7→10→15→17、`tileMiss=8`（8 个 demo 词各 1 次）、`tilePending=0`、`tileMsAvg` 0.82~4.08ms、`measMsAvg` 0.13~1.21ms、`tileCache=8`。<br>- 高密度：`-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 12` → `avgPacedFps=164.9 slowFrames=0`，`tileHits=89 tileMiss=8 tilePending=0 tileCache=8`，`tileMsAvg` 2.0~2.5ms；`dropQueue/dropOld/dropFull=0`；无 fatal/tile 失败日志。<br>- 缓存/截断正确性（非 Demo feed，20 行含 2 条超长、短文本、重复 5+ 次、ASCII/emoji/中英混排，共 11 个唯一文本）：`-Feed <temp>\o8-feed.jsonl -FeedLines 0 -Seconds 12 -Region half -FontSize 30 -Opacity 0.55 -ShotPath ...` → `avgPacedFps=165.2 slowFrames=0`，`tileHits=9 tileMiss=11 tilePending=0 tileCache=11 onscreen=20`（20 条全部上屏，重复全部缓存命中）；`-Opacity 0.0` 同 feed → `avgPacedFps=165.6 tileHits=9 tileMiss=11 tilePending=0 onscreen=20 dropOld=0`；第二轮 `-Seconds 15 -Speed 140 -ShotDelayMs 13500` 截图确认超长文本带 `…` 截断不变形（如「这是一条非常非常长的弹幕用来测试超出屏幕宽度之后的省略号截断逻辑是否正常工作…」「Mixed long line: … 这个赛季刀…」），重复文本多条正常，白字+柔和黑阴影、半透明约 55%，无缺字/黑块/错位/残影/半成品（emoji 为 GDI+ 字体回退字形，与旧路径一致）。<br>- 视觉：`-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath ...` → `avgPacedFps=165.9 slowFrames=0`；截图字号 34 弹幕（“666”“钻石点点点”）半透明白字+黑阴影、清晰可读，与同屏生产字号 20 弹幕观感一致。<br>- 旧契约：`-Demo -Stats -DemoInterval 200 -Region full -MaxItems 15 -HotCfg -Opacity 0.0 -Seconds 10` → 热更新生效（policy queue→drop、laneGap 48→200、opacity 0.2→0.349）；`MaxItems=15` 生效 `onscreen=15 dropOld=21`；`tileHits=32 tileMiss=8 tilePending=0`；`avgPacedFps=165.2 slowFrames=0`；`CLICK-THROUGH: PASS`。<br>- 同步回退路径：临时强制 `StartTileProducer` 返回 false（跑完已还原，不留开关）跑 `-Demo -Stats -DemoInterval 300 -Region quarter -Opacity 0.0 -Seconds 8` → `tiles=sync`、`tileHits` 1→13、`tileMiss=7`、`tilePending=0`、`avgPacedFps=165.6 slowFrames=0`、15 字段齐全、`CLICK-THROUGH: PASS`。<br>**exe**：`tools\build-overlay.ps1` 重建 0 警告 0 错误，`bin\danmaku-overlay.exe` 68,608 字节（旧 61,440 字节改名 `bin\danmaku-overlay.prev-20270102-174629.exe`；构建时未见运行中的 danmaku-overlay 进程，仍按 O5 做法留旧件；如有旧实例在跑仍是旧代码，用户停一次弹幕窗即用新 exe，旧文件停后可删）。<br>**未做项 ④ DirectWrite**：替换 GDI+ 文本栈改动面大、文字栅格化/阴影像素观感会变，视觉一致性风险高于 ①②③ 的收益，留待以后。LS 输出 FPS 的实际收益待按第 4 节实测。 |
| O9 | | |
| O10 | | |
| O11 | 已确认并实施（2027-01-02）：**半频提交开关已落地，默认仍 `full`**（不改现状）；脏矩形未做；LS 实测收益待用户 A/B | **开关**：`DANMAKU_GPU_PRESENT=half` 开启（`Trim().ToLowerInvariant()` 后等于 `half`，大小写/空白容错，其余/空/未设 = `full`）；默认 `full` 时节奏/日志/统计与改前一致，仅 `GPU init complete` 末尾新增 `present=full`（verbose 另有 `init: present=full`）。回退/关闭：删掉该环境变量（或设为非 `half` 任意值）。是否把默认改成 `half` 由用户小黄鸭实测 A/B 后决定，本次不改默认。<br>**实现**（`app/GpuOverlay.cs`，纯 ASCII / C# 5，未改采集端/窗口样式/`WS_EX_LAYERED`/O8 贴图缓存与后台线程/stats JSON 15 字段契约）：<br>- `ResolvePresentMode()` 仿 `ResolveRenderPriority()`，`RunCore()` 里与 `renderPriority` 同处赋值到 `presentHalfRate`；`GPU init complete` 行尾（`tiles=` 之后）追加 `present=full\|half`。<br>- 活跃帧 `presented && vsyncPaced` 分支：`pacedFrames++; pacedTotal++;` 后若 `presentHalfRate` 调用纯等待 helper `WaitNextVblank()`（内部只调现有 `clockWait(0, IntPtr.Zero, 100)`，**不新增 P/Invoke**，不碰 `pacedFrames/pacedTotal/lastFramePeriodMs/clockModeOk/clockFailStreak/clockFailTotal`；`clockWait==null`/`!clockModeOk`/抛异常/返回非 0 时退化为 `Thread.Sleep(8)`）；`lastFramePeriodMs` 在等待后按完整 2-vblank 周期重算（`frameMs≈12.0ms`）。空闲 `Pace()` 完全未动（空闲不提交帧本就零开销）；clear-only 过渡帧 `DrawFrame(true)` 同样按提交帧处理、无特殊分支。<br>- `slowFrames` 阈值按模式取：`full` 仍 `34.0ms`；`half` 取 `50.0ms`（60Hz 名义 33.3ms，允许偶发多漏 1 个 vblank 才记 slow）。<br>- 未改 `DrawFrame` 的 `Present(1,0)` 参数、未加新环境变量；`fps`（`WriteStats` 用 `pacedFrames` 计）与 `pacedTotal`/`presentedTotal` 在 `half` 下随提交频率同步减半，语义仍是「活跃期每提交一帧计一次」。<br>**关键实测发现（为什么等 2 个 tick 而不是 1 个）**：<br>- 初版「Present 后等 1 个合成器 tick」实测 **half 仍是 165fps**（`-Opacity 0.0` 与 `-Opacity 0.9` 两轮均如此：`avgPacedFps=165.0/164.9`、`pacedTotal≈1634`、`frameMs=6.0~6.1`，但 `drawMsAvg` 从 full 的 `6.0ms` 掉到 `0.6~0.7ms`）。原因：一旦线程自己等待，`Present(1,0)` 在 3 缓冲 flip 队列未满时**立即返回**（帧只是入队），紧随其后的第 1 个合成器 tick 正好就是「把本帧上屏」的 vblank，等于顶替了 Present 原本的阻塞，速率不变。<br>- 改为 `WaitNextVblank()` 调两次（tick 1 = 本帧上屏 vblank，tick 2 = 跳过的那一个 vblank）后，实测落到 83.2fps（见下）。<br>**实现选择与原方案对比**：原方案「隔一个 vblank `Present(0,0)`」需要额外提交空帧，会占用 flip 队列并可能重新引入 2 缓冲时代的 12~57ms 背压；本实现保留 `Present(1,0)` 负责上屏，用现有 `DCompositionWaitForCompositorClock(0,NULL,100)` 在两帧之间空等一个 vblank，达到同样的「每 2 个 vblank 提交 1 帧」且不产生额外提交/背压，也未新增 P/Invoke。<br>**实测矩阵**（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；四轮均 `stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、`exitCode=0`、无 `fatal`、`tiles=async+lru`）：<br>- **① full 基线（默认，不设环境变量）**：`-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 10` → 日志 `init: present=full`、`GPU init complete (... paced=present-vsync/idle-compositor-clock prio=BelowNormal ... tiles=async+lru present=full)`；2s `tick`：pacedFps=166.7/165.0/165.0/165.0，frameMs≈5.7~6.2，drawMsAvg≈6.0，tileHits 9→25→41→58、tileMiss=8、tilePending=0；`render loop end: pacedTotal=1632 presentedTotal=1608 elapsed=9.88s avgPacedFps=165.2 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats `fps=165.8/165.0/165.0/165.0`（与 1608/9.88≈162.8、窗口内节奏 165 一致）。<br>- **② half 模式（同参数 + `DANMAKU_GPU_PRESENT=half`；另以 `'  HALF '` 验证大小写/空白容错，日志同为 `present=half`）**：日志 `init: present=half`、`GPU init complete (... tiles=async+lru present=half)`；2s `tick`：pacedFps=88.5/82.5/82.0/81.0（首个 2s 窗口含启动瞬间略高），frameMs=12.0~12.3，drawMsAvg=0.83~1.74，slowFrames 全程 0，tileHits 9→25→41→57、tileMiss=8、tilePending=0；`render loop end: pacedTotal=823 presentedTotal=801 elapsed=9.89s avgPacedFps=83.2 slowFrames=0 remainingItems=80 exitCode=0 clockFailTotal=0 tileHits=72 tileMiss=8 tilePending=0 tileCache=8`；stats `fps=86.1/82.2/81.5`。与 full 比值：pacedTotal 823/1632=0.504、presentedTotal 801/1608=0.498、avgPacedFps 83.2/165.2=0.504、stats `fps`≈1/2（≈0.50），`presentedTotal/elapsed=801/9.89≈81.0fps` 与 stats fps 一致、无虚高；两种模式下 `pacedTotal≈presentedTotal`（差 ~22 为启动/激活前节奏 tick）；O8 未受影响（tileHits/tileMiss/tilePending=0 正常、`tiles=async+lru`）。<br>- **③ half 视觉**：`DANMAKU_GPU_PRESENT=half -Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\o11-half-shot.png` → `present=half`、`win=0,0 1920x540 lanes=9`，`slowFrames=0`，tick pacedFps 124.4（低密度空闲 tick 混合）→82.5→82.0，frameMs≈12.0，drawMsAvg 0.64~1.15，tileHits=2 tileMiss=5 tilePending=0，`avgPacedFps=94.4`（含空闲）`remainingItems=7 exitCode=0`。ViewImage 看截图：探针字号 34 弹幕（如右侧「主播今天状态不错」）半透明白字黑阴影清晰（约 55%）、多条分布自然，无残影/黑块/半成品/错位，与同屏生产弹幕观感一致。<br>- **④ half 滚动连续性**：`DANMAKU_GPU_PRESENT=half -Demo -Stats -DemoInterval 3000 -Speed 800 -Region full -Opacity 0.0 -Seconds 12` → tick onscreen 0→1→0→1→11（每 3s 一条、间隔期走空闲 clock 路径 ≈165fps，活跃帧 frameMs=12.1），`slowFrames=0` 全程；`render loop end: pacedTotal=1316 presentedTotal=640 elapsed=11.90s avgPacedFps=110.6 slowFrames=0 remainingItems=0 exitCode=0 ... tileHits=0 tileMiss=3 tilePending=0`。末态 `onscreen=0`、`remainingItems=0`，弹幕按 speed×dt 按时滚出，不加速不卡住（Move 的 `dt` 积分在半频下正确）。<br>**已知风险/边界**：① 等 2 个 tick 的模型基于本机实测（Present 立即返回、第 1 个 tick 对齐上屏 vblank）；若个别驱动/场景下 Present 阻塞到 vblank 后才返回，则该次过渡帧间隔会短暂变成 3 个 vblank（60Hz ≈50ms，恰在 half 的 50ms 阈值边缘，仅偶发），稳态仍为 2 个 vblank；② 合成器时钟不可用/失败时退化为每次 `Thread.Sleep(8)`×2≈16ms，不严格锁 2 个 vblank（仅异常回退路径）；③ 本机为 165Hz，60Hz 下 60→30fps 的实际顺滑度未实机验证；④ LS 场景下 half 实际能拿回多少输出 FPS 待用户小黄鸭 A/B（建议在 LS 运行、正常「开始抓弹幕」下分别以默认 `full` 与 `DANMAKU_GPU_PRESENT=half` 各看 2~3 分钟输出 FPS 与肉眼顺滑度后决定是否改默认）。<br>**构建**：`tools\build-overlay.ps1` 0 警告 0 错误，`bin\danmaku-overlay.exe` 69,120 字节；因当时有运行中的 `danmaku-overlay.exe`（PID 34308）占用旧文件，沿用 O5/O8 做法先把旧 exe（68,608 字节）改名 `bin\danmaku-overlay.prev-20270102-180552.exe` 再覆盖；**运行中实例仍旧代码，停一次弹幕窗（重新打开）即生效**；旧 `prev-*.exe` 停后可删。<br>**O11 扩展（2027-01-02，CHANGELOG 七十）：`DANMAKU_GPU_PRESENT` 支持通用分数 `m/n`，`3/5` 实测 ≈99fps@165Hz**<br>需求：用户 165Hz 屏实测 `half`≈82fps「有一点卡」，要求按分数比例跳 vblank，选 **3/5**（165×3/5=99fps）。<br>**解析**：`ResolvePresentMode(out num, out den, out mode)`：`""`/`full` → 1/1 `full`；`half` → 1/2 `half`（与 O11 行为逐字节等价）；`m/n`（trim、小写；正整数且 `1<=m<n<=16`）→ 规范化 `m/n`；其余/非法（如 `weird`、`3/1`、`0/5`、`3/17`）→ 回退 1/1 `full`，不崩不报错。旧字段 `presentHalfRate` 已清理，改为 `presentNum/presentDen/presentMode`；`VLog("init","present="+presentMode)` 与 `GPU init complete ... present=<mode>` 行尾同前。<br>**跳 vblank 算法**：`presentDen > presentNum` 才进入等待分支（full 一次 `WaitNextVblank()` 都不调）。Bresenham 式均摊：`presentSkipAccum += presentDen - presentNum; skips = presentSkipAccum / presentNum; presentSkipAccum %= presentNum;` 然后 `WaitNextVblank()`（本帧显示 tick）+ 循环 `skips` 次 `WaitNextVblank()`（= 1 次显示 + skips 次跳过），最后重算 `lastFramePeriodMs`。序列自检与实测：half(1/2) 每帧 skips=1（共 2 tick）；3/5 skips=0,1,1,0,1,1…（每 3 帧共 5 tick）；2/3 为 0,1 交替（每 2 帧 3 tick）；1/4 每帧 skips=3（共 4 tick）。`Pace()`、`clockModeOk/clockFailStreak/clockFailTotal`、`pacedFrames/pacedTotal` 语义未动（每次提交计 1 帧）。<br>**slowFrames 阈值**：`Math.Max(34.0, 25.0 * presentDen / (double)presentNum)`（60Hz 基准 16.7ms×1.5=25ms/每帧占的 vblank 数，下限 34）→ full 34（现状）、half 50（同 O11）、3/5 41.67、2/3 37.5。<br>**实测**（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；各轮均 `stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、`exitCode=0`、`tiles=async+lru`、无 `fatal`）：<br>- ① `3/5`（`DANMAKU_GPU_PRESENT=3/5`）`-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 10`：`init: present=3/5`、`GPU init complete (... present=3/5)`；2s `tick` pacedFps=103.3/98.9/98.4/97.5、frameMs 6.0~6.4（3/5 中不跳帧的 tick 间隔 6ms、跳帧 12ms，均值 10.1ms）、drawMsAvg 0.62~1.44、tileHits 9→25→41→57、tileMiss=8、tilePending=0；`render loop end: pacedTotal=980 presentedTotal=959 elapsed=9.87s avgPacedFps=99.3 slowFrames=0 remainingItems=80 exitCode=0 clockFailTotal=0 tileHits=72 tileMiss=8 tilePending=0 tileCache=8`；stats fps=97.8；**avgPacedFps=99.3，与 165×3/5=99 偏差 +0.3（±3 内）**。另 `' 3/5 '`（首尾空白）日志同为 `present=3/5`（100.3fps）；`2/3` 日志 `present=2/3`、avgPacedFps=110.9（165×2/3=110，符合）。<br>- ② 回归 `full`（不设环境变量）同参数：`present=full`；tick pacedFps=166.5/165.1/165.0/165.0、drawMsAvg≈6.0、frameMs 5.9~6.8；`render loop end: pacedTotal=1637 presentedTotal=1614 elapsed=9.91s avgPacedFps=165.2 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats fps=165.0。与 O11 基线（165.2）一致。<br>- ③ 回归 `half`（`DANMAKU_GPU_PRESENT=half`）同参数：`present=half`；tick pacedFps=87.8/82.5/82.2/81.8、frameMs≈12.0~12.1（个别 tick 17.8 为偶发）；`render loop end: pacedTotal=821 presentedTotal=800 elapsed=9.90s avgPacedFps=82.9 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats fps=82.0。与 O11 实测（83.2）一致，half 行为未变。<br>- ④ 无效值回退：`DANMAKU_GPU_PRESENT=weird` 与 `3/1`（m>=n 非法）各跑 `-Demo -Stats -DemoInterval 100 -Region quarter -Opacity 0.0 -Seconds 7`：两轮均 `init: present=full`、`GPU init complete (... present=full)`、stats 15 字段齐全、`CLICK-THROUGH: PASS`、`exitCode=0`、无残留窗；`weird` 轮 avgPacedFps=165.6 pacedTotal=1141 slowFrames=0；`3/1` 轮 avgPacedFps=165.3 pacedTotal=1140 slowFrames=1（full 路径 34ms 阈值下偶发一次调度抖动，跑满约 1140 帧仅 1 次，重测/其余轮为 0，与本次改动无关）。<br>- ⑤ 视觉（3/5，`-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\p35-shot.png`）：`present=3/5`、`win=0,0 1920x540 lanes=9`、slowFrames=0、frameMs 12.1~12.2（跳帧帧）/5.6（不跳帧帧）、drawMsAvg 0.65~1.04、tileHits=4 tileMiss=3 tilePending=0、avgPacedFps=108.2（低密度含空闲 tick）、remainingItems=7 exitCode=0；截图确认字号 34 的 Demo 弹幕（「钻石点点点」「666」「刚来，讲到哪了」「这个赛季刀皮十连发」）半透明白字+黑阴影、大字清晰、位置分布自然，无残影/黑块/半成品/位置跳变异常，与同屏生产弹幕（字号 20）观感一致。<br>- ⑥ 滚动收尾（3/5，`-Demo -Stats -DemoInterval 3000 -Speed 800 -Region full -Opacity 0.0 -Seconds 12`）：tick onscreen 0→1→0→1→1（间隔期走空闲 clock 路径），slowFrames=0；`render loop end: pacedTotal=1438 presentedTotal=769 elapsed=11.89s avgPacedFps=120.9 slowFrames=0 remainingItems=0 exitCode=0 clockFailTotal=0 tileHits=0 tileMiss=3 tilePending=0 tileCache=3`，末态 onscreen 回落、remainingItems=0，弹幕按 speed×dt 按时滚出，dt 积分正常。<br>- 静态：`LC_ALL=C grep -nP '[^\\x00-\\x7F]' app/GpuOverlay.cs` 无输出；探针 PS 5.1 Add-Type（C# 5）编译通过。<br>**构建**：`tools\build-overlay.ps1` 0 警告 0 错误，`bin\danmaku-overlay.exe` 69,632 字节；构建时有运行中的 `danmaku-overlay.exe`（PID 15960）占用旧文件，先把旧 exe（69,120 字节）改名 `bin\danmaku-overlay.prev-20270102-192931.exe` 再覆盖；**运行中实例仍旧代码，重启弹幕窗（重新打开）后生效**，旧 `prev-*.exe` 停后可删。<br>**未改**：采集端（Node）、窗口样式/`WS_EX_LAYERED`、O8 贴图缓存/后台线程、stats JSON 15 字段契约、`Present(1,0)` 参数、`Pace()`。 |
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
| 5 | **O8 MakeTile 去同步化**（缓存 + 后台线程） | 渲染端最大 CPU 热点：GDI+、模糊、逐像素都在渲染线程同步做 | **已实施（2027-01-02）**：①②③ 落地（LRU 缓存 + 复用测量 Graphics + 后台 `danmaku-tile` 线程），探针自检 `slowFrames=0`、`avgPacedFps≈165`、重复文本命中缓存、像素与旧版全等，见第 5 节 O8；LS 输出 FPS 收益待测；④ DirectWrite 未做 |
| 6 | **O11 帧提交降半（30fps）或脏矩形** | 若前几项还差 1~2 fps，用它收尾 | 肉眼顺滑度 + FPS。**已实施（2027-01-02）**：只做「隔一个 vblank 提交」的半频开关 `DANMAKU_GPU_PRESENT=half`（默认仍 `full`，不改现状）；实测 half 提交节奏≈full 的 1/2（165.2→83.2fps）、`slowFrames=0`、视觉/滚动无回归，见第 5 节 O11；脏矩形未做（风险高）；LS 输出 FPS 收益待用户 A/B 后决定是否改默认；**扩展（2027-01-02）**：`DANMAKU_GPU_PRESENT` 支持通用分数 `m/n`（`1<=m<n<=16`，`half` 保留兼容、无效值回退 `full`），`3/5` 实测 ≈99fps@165Hz（avgPacedFps=99.3、slowFrames=0），回归 full 165.2 / half 82.9，见第 5 节 O11 与 CHANGELOG 七十 |
| 7 | **O6 空闲唤醒 / O4 试 quarter** | 低优先：O6 只影响空闲期；O4 当前已是 `half`，只有 `quarter` 可试 | 低收益，按需 |
| — | O9 / O10 | O1 证明采集端非主因，已标 `[-]` 暂缓 | — |
