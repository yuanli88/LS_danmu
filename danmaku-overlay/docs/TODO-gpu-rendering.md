# TODO：弹幕窗 GPU 渲染（D3D11 + D2D + DirectComposition）

> 历史归档（2026-12-31）：DIB 渲染已删除（`app/DibOverlay.cs`、`app/danmaku-dib.ps1` 已移除）；GPU 为唯一渲染引擎，初始化失败直接退出（退出码 10），不再回退 DIB。

- 状态：**P1/P2/P3 已实现（2026-12-20），待真机人工验收**（透明穿透实鼠标、F11 全屏、小黄鸭窗口捕获、125%/150% DPI、设备丢失重建未实测）
- 2026-12-20 修复卡顿/跳位置：旧版 2 缓冲 + `Present(0,0)` + 合成器时钟等待在真实速率下 Present 反压阻塞（独显最大 12–57ms）拉长帧间隔，位置按 `dt` 积分一次跳大段。改为 3 缓冲 + 活跃帧 `Present(1,0)`（DXGI/DWM 垂直同步节拍），空闲才用合成器时钟等待；`fps` 统计改为活跃期按呈现帧、空闲期按节拍计数。帧间隔 >10ms 从约 14% 降到 0.1–3.7%、>16ms 从约 4% 降到 0–0.3%。探针看门狗/hitprobe 改为限定本进程 PID 的窗口，避免误杀生产弹幕窗。见 CHANGELOG 第五十一节
- 2026-12-20 修复：窗口补 `WS_EX_LAYERED` + `SetLayeredWindowAttributes(0,255,LWA_ALPHA)` 才能跨进程穿透（原 `WS_EX_TRANSPARENT` 单独无效）；探针新增独立进程 `WindowFromPoint` 命中测试（`CLICK-THROUGH: PASS/FAIL`），见 CHANGELOG 第四十九节
- 2026-12-20 选卡：`-Adapter auto|discrete|integrated`（DXGI `IDXGIFactory6::EnumAdapterByGpuPreference` 显式选卡 + 失败回退 `auto`→WARP→exit 10）；`overlay-config.json` 新增 `gpuAdapter`，控制中心「显示」卡加「显卡」分段；stats 新增 `adapter`/`adapterMode`，见 CHANGELOG 第五十节
- 日期：2026-12-20
- 实现进展：
  - `app/GpuOverlay.cs`（1643 行）：D3D11 + Direct2D + DirectComposition 完整引擎；文字图块仍由 GDI+ 生成一次后上传 GPU（未用 DirectWrite，避免重写字体度量），每帧合成/提交走 GPU；帧节奏跟随显示器刷新（活跃帧 3 缓冲 `Present(1,0)` 垂直同步，本机 164Hz 实测约 161–165fps；空闲用合成器时钟，不可用或失败回退 90fps 定时）；空闲不重绘/不 Present，出屏时清屏一次；`overlay-stats.json` 带 `renderer:"gpu"`；初始化失败退出码 10。
  - `app/danmaku-dib.ps1` 加 `-Renderer dib|gpu`（默认 dib）；GPU 退出码 10 时打印回退并改跑 DIB。
  - `app/core/config.js` `renderer`（默认 `dib`）、`app/core/overlay.js` 透传 `-Renderer`、`app/ui/api.js` 切换重启、`app/control.html`「显示」卡新增 DIB/GPU 分段。
  - 验证：主 agent 复验探针 Demo+Stats 6s → exit 0、pacedFps 约 161–165、13 字段齐全、`renderer=gpu`；`danmaku-dib.ps1 -Renderer gpu` 隔离启动成功；`DANMAKU_GPU_SELFTEST_INITFAIL=1` 触发回退 DIB 正常；`npm test` 12/12、`node tools/check-syntax.js` 24 文件通过。
  - 交付物：`app/GpuOverlay.cs`、`tools/gpu-probe/run-gpu-probe.ps1`、`docs/NOTES-gpu-parity.md`；CHANGELOG 第四十八节。
- 目标：把弹幕窗的渲染从 CPU（32 位 DIB + GDI+ + `UpdateLayeredWindow`）迁到 GPU 合成，降低满屏弹幕时的 CPU 占用，保持现有采集、过滤、轨道、配置、快捷键行为不变
- 关联模块：`app/DibOverlay.cs`、`app/GpuOverlay.cs`、`app/danmaku-dib.ps1`、`app/core/overlay.js`、`app/core/config.js`、`app/ui/api.js`、`app/control.html`、`docs/CHANGELOG.md`
- 参考实测环境：Edge 9222、直播间 `live.douyin.com/504448096643`、主屏 1920×1080、`source: douyin`

---

## 1. 背景事实

- 现状：每 8ms 把整屏 DIB 清零 → GDI+ 预渲染文字图块贴图 → `UpdateLayeredWindow` 提交 8MB；实测满屏约 80 条时 85.7 fps、单核 61%（不设上限档，见 CHANGELOG 第十六/十七节）。
- 瓶颈是 CPU 清零 + 混贴 + 整屏拷贝，不是屏幕刷新率。
- 纯文本渲染足够：`WebcastChatMessage.content` 只有文本，表情是 `[捂脸]` 占位符、协议不带图片；`text-clean.js` 已按微软雅黑 cmap 去掉缺字字符，迁移后必须保留。
- 弹幕窗是**被小黄鸭捕获窗口之外**的独立置顶透明层，GPU 化不能改变“弹幕不进捕获画面”的前提。
- 行业现状：B 站网页播放器弹幕层是 Canvas 2D（`.bpx-player-video-danmaku`，按 DPR 放大）；抖音网页直播是 xgplayer 系 `CanvasDanmakuPlugin`（Canvas 2D）——它们靠浏览器统一 GPU 合成；本项目是独立 Win32 透明窗口，要自己接 DirectX。

## 2. 方案选型

| 方案 | 结论 | 理由 |
| --- | --- | --- |
| **D3D11 + Direct2D/DirectWrite + DirectComposition（预乘 alpha）** | **选定** | 真正的 GPU 合成；窗口用 `WS_EX_NOREDIRECTIONBITMAP` 裸 Win32；CPU 只做排版/仲裁，不再整屏拷贝 |
| D2D 渲染到离屏 RT → 回读 → UpdateLayeredWindow | 否 | 仍要回读 + 8MB 拷贝，只解决文字光栅，收益有限 |
| WebView2 / Electron + Canvas | 否 | 多带一个 Chromium、透明分层窗口合成更重、破坏零依赖 |
| 纯 GDI+ / WPF | 否 | 已是现状或已被淘汰（WPF 在 90 条以上掉到 60 帧、单核 87%） |
| 原地优化 DIB（分块/少清零） | 备选 | GPU 不可用时兜底，不解决根因 |

## 3. 任务清单

### P0 基线（低）

- [ ] 记录当前满屏（~80 条）与 26 条两档的 CPU、帧率、内存；确认显示器刷新率与期望帧率
- [ ] 确认 `DibOverlay.cs` 里可复用的部分：窗口创建、热键 `Ctrl+Alt+D`、feed 读取、轨道/队列逻辑，与光栅化的边界
- [ ] 记录现有 `-Demo` / `-Stats` 行为，保证 GPU 版同样支持

### P1 原型 spike（中，独立文件，不动 DIB）

- [ ] 新建 `app/GpuOverlay.cs`（无第三方包，C# 直接 P/Invoke + COM 互操作）
- [ ] 创建 `WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` 窗口 + D3D11 设备 + DComp target/visual + flip-model 预乘 alpha swapchain；WndProc 返回 `HTTRANSPARENT` 保证鼠标穿透
- [ ] D2D + DirectWrite 画几条匀速左移的微软雅黑文本（灰度抗锯齿，避免透明底 ClearType 彩边），实现阴影/描边
- [ ] 实测并记录：逐像素透明、置顶、点击穿透、任务栏不显示、不抢焦点、多 DPI（125%/150%）、F11 全屏视频之上可见
- [ ] 实测小黄鸭：窗口捕获模式下抓浏览器画面**不含**弹幕窗；弹幕窗自身不触发捕获/补帧阈值变化

### P2 迁移引擎（高）

- [ ] 把 `DibOverlay.cs` 的 feed 读取、上屏筛选、轨道分配、队列/丢弃、透明度/字号/区域配置、`overlay-config.json` 热更新、`overlay-stats.json` 回报原样迁到 `GpuOverlay.cs`
- [ ] 文字缓存：每条弹幕进场时用 DirectWrite/D2D 生成一次位图（或字形图集），每帧只画纹理四边形；`laneGap`、`opacity`、`queuePolicy` 语义不变
- [ ] 位置由时间推导（`x(t)=W−speed·(t−t0)`），帧步进对齐当前 8ms；Present 跟随垂直同步或 DComp 提交，不设硬上限
- [ ] `text-clean.js` 缺字清洗口径不变（字体固定 Microsoft YaHei）
- [ ] `danmaku-dib.ps1` 增加 `-Renderer gpu|dib`（或自动），`app/core/overlay.js` 透传；现有 `-Feed`、`-Region`、`-FontSize`、`-Stats` 等参数不变

### P3 控制中心与回退（低）

- [ ] `app/core/config.js` / `control.html`：显示/切换渲染方式（默认先 `dib`，稳定后再定），切换后重启弹幕窗
- [ ] GPU 初始化失败（RDP、老显卡、设备丢失、swapchain 创建失败）自动回退 DIB，并在日志/状态里标明原因
- [ ] 处理 `DXGI_ERROR_DEVICE_REMOVED` / 显卡驱动更新后的重建
- [ ] 更新 `README.md`、`docs/CHANGELOG.md`，修正旧 WPF 遗留说明中的误导表述（如有）

## 4. 验收标准

- [ ] 满屏 80+ 条、1920×1080：CPU 单核占用显著低于当前 61%，目标 < 10%；帧率稳定跟随显示器刷新（60/120/144Hz）
- [ ] 区域/字号/速度/透明度/`laneGap`/`queuePolicy` 行为与 DIB 版一致
- [ ] 透明、置顶、点击穿透、`Ctrl+Alt+D` 关闭、演示模式、隔离 `--runtime` 均正常
- [ ] 小黄鸭窗口捕获模式：弹幕不进入补帧画面；补帧帧数稳定不掉
- [ ] 无气泡/无内存增长（弹幕持续 1 小时以上）；GPU 占用在合理范围（目测 < 10–15%）
- [ ] 失败回退：GPU 不可用时 DIB 路径仍可用，日志有明确原因

## 5. 风险与对策

- 裸 COM 互操作代码量大 → 先只打通 P1 最小路径，vtable 用 `Marshal`/delegate 手写，不引 NuGet
- DComp + 透明穿透 + 置顶组合在 Win10/11 各版本表现不一 → P1 实机验证；必要时用 `SetWindowLong` 补 `WS_EX_TRANSPARENT`
- 双显卡笔记本 / RDP → 自动回退 DIB；启动前做设备能力探测
- 字体渲染差异（GDI+ vs DirectWrite）→ 固定字号/行高口径，对比截图确认不“变虚”
- 改动集中在渲染端 → 采集端零改动，不碰 `collector.js` / `room-tidy.js` / `page-clean.js`

## 6. 待确认

已确认决策（用户，2026-12-20）：
1. **DIB 与 GPU 可切换**：`overlay-config.json` 的 `renderer`，控制中心「显示 → 渲染」分段切换（默认 `dib`，切换重启弹幕窗；GPU 初始化失败自动回退 DIB）。
2. **帧率跟随显示器刷新**（2026-12-20 修订，见 CHANGELOG 第五十一节）：活跃帧用 3 缓冲 flip-model 交换链 `Present(1,0)` 随 DWM 垂直同步节拍；空闲用 `DCompositionWaitForCompositorClock` 合成器节拍（不可用/失败回退 90fps 定时）；位置按经过时间推导。
3. **空闲不重绘/不 Present**（从有到无时清屏 Present 一次），统计 `fps` 活跃期按呈现帧、空闲期按合成器/定时器节拍频率计，不归零。
4. 本期只做等价迁移，不做彩色/顶部固定弹幕。

待人工验收：真实鼠标点击穿透、F11 全屏视频之上、小黄鸭窗口捕获不含弹幕窗、125%/150% DPI、设备丢失/长时间稳定性；另外 `README.md`、`docs/CHANGELOG.md` 已同步，`docs/NOTES-gpu-parity.md` 为 P2 行为对照笔记。
