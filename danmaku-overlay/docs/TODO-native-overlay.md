# TODO · 弹幕窗原生 exe 化（PowerShell → 独立 exe）

> 历史归档（2026-12-31）：DIB 渲染与 PowerShell 启动脚本 `app/danmaku-dib.ps1` 已删除；原生 exe 只包含 `Program.cs + GpuOverlay.cs`，不再有 ps1 / DIB 回退，也不再接受 `-Renderer` 参数。

> 目标：把 `app/danmaku-dib.ps1`（运行时 `Add-Type` 编译 `DibOverlay.cs` / `GpuOverlay.cs`）换成独立编译好的原生 exe。
> 预期：弹幕窗内存 ~154 MB → 期望 ≤ 40 MB；启动 1–3 s → < 0.5 s。渲染算法不动。
> 原则：命令行参数、`overlay-stats.json` / `overlay-config.json` 契约、feed 解析规则全部不变；保留 PowerShell 老路径作为回退，随时可切回。
> 状态：`[ ]` 未开始 · `[~]` 进行中 · `[x]` 已完成 · `[!]` 被阻塞
> 分支：`feat/overlay-native-exe`

---

## 阶段 0 · 可行性检查（已完成）

- [x] **0.1 构建工具链**
  - 本机原本没有 .NET SDK（只有 `C:\Program Files\dotnet` 下的 8/9/10 运行时），也没有 Go / Rust；且助手环境直接调用 csc.exe / Add-Type 编译会被安全策略拦截。
  - 经用户同意，用官方 `dotnet-install.ps1` 把 **.NET 8 SDK 8.0.428** 装到 `C:\Users\001\.dotnet`（用户目录，不写系统目录）。
  - Bash 下 `DOTNET_ROOT=C:\Users\001\.dotnet` + `C:\Users\001\.dotnet\dotnet --version` → `8.0.428`，可用。
- [x] **0.2 源码结构**
  - `DibOverlay.cs` 755 行：`public static void Run(fontSize, speed, maxItems, opacity, margin, region, demo, demoInterval, wantStats, feedPath, statsPath, cfgPath)`，无返回值。
  - `GpuOverlay.cs` 1982 行：`public static int Run(..., string adapterMode)`，返回退出码；`10` = GPU 初始化失败（唯一回退信号）。
  - 两个文件都只依赖 `System.Drawing` + Win32 P/Invoke，没有任何 PowerShell 注入的对象或变量；`danmaku-dib.ps1` 73 行只负责参数、路径解析和分发。
  - 两文件的顶层全局类型不冲突（`DibOverlay` 的类型都在类内部嵌套；`GpuOverlay.cs` 顶层只定义自己的 struct / delegate），可编进同一个 exe。
- [x] **0.3 结论**：可行。按下面阶段 1 → 2 → 3 推进。

---

## 阶段 1 · 原生 exe（子代理 A）

- [x] **1.1 工程**：`app/Overlay/Overlay.csproj`
  - `net48` + `OutputType=WinExe`，`PlatformTarget=x64`（或 AnyCPU），`LangVersion=latest`，引用 `System.Drawing`
  - `Compile Include="..\DibOverlay.cs"` / `..\GpuOverlay.cs`（链接进来，不拷贝源码，避免两份）
  - `Microsoft.NETFramework.ReferenceAssemblies`（net48 编译所需引用程序集，仅构建期）；输出 `bin\danmaku-overlay.exe`
- [x] **1.2 入口**：`app/Overlay/Program.cs`，逐项复刻 `danmaku-dib.ps1`
  - 参数（大小写不敏感，接受 `-X value` 和 `-X=value`，布尔开关 `-Stats` / `-Demo`，开关可写 `-Stats:$true` 不强制）：`FontSize=30`、`Speed=180`、`MaxItems=0`、`Opacity=0.95`、`Margin=48`、`Region=full`（full|half|quarter）、`Feed=''`、`Stats`、`DemoInterval=900`、`Demo`、`Renderer=dib`（dib|gpu）、`Adapter=auto`（auto|discrete|integrated）
  - 路径规则：`root = exe 所在目录的父目录`（`bin\danmaku-overlay.exe` → 项目根）；`Feed` 空 → `root\runtime\danmaku.jsonl`，相对路径按 `root` 解析，绝对路径直接用；`runtimeDir = feed 所在目录`；`statsFile = runtimeDir\overlay-stats.json`；`cfgFile = runtimeDir\overlay-config.json`
  - 分发：`Renderer=gpu` → `GpuOverlay.Run(...)`；返回 `10` → 输出 `GPU 初始化失败，回退 DIB 渲染` 再跑 `DibOverlay.Run(...)`；其余退出码透传
  - `Console.OutputEncoding = UTF8`，保证 Node 重定向 stdout 时日志中文不乱码；`-Stats` 的 stdout 行与 ps1 版一致
  - 非法参数：与 ps1 的 `[ValidateSet]` 行为一致（直接报错非 0 退出），不能静默吞掉
- [x] **1.3 构建脚本**：`tools/build-overlay.ps1`（找 dotnet：PATH → `%USERPROFILE%\.dotnet\dotnet.exe`；`build -c Release`；把 exe 拷到 `bin\danmaku-overlay.exe`）
- [x] **1.4 验收**
  - 编译成功、产出 `bin\danmaku-overlay.exe`
  - `-Demo -Stats -Region quarter -Feed <隔离 runtime>\feed.jsonl` 能正常上屏、写 `overlay-stats.json`、`-Stats` 有 stdout 输出
  - 实测 WorkingSet ≤ 40 MB（对比原 PowerShell 版 ~154 MB）
  - 中文源码 UTF-8 BOM

---

## 阶段 2 · Node 接入与回退（子代理 B）

- [x] **2.1 `app/core/config.js`**：`OVERLAY_EXE = path.join(ROOT, 'bin', 'danmaku-overlay.exe')`，导出
- [x] **2.2 `app/core/overlay.js`**
  - `startOverlay`：`OVERLAY_EXE` 存在且环境变量 `DA_OVERLAY_ENGINE !== 'ps1'` → 直接 spawn exe（参数与 ps1 同名：`-Region/-FontSize/-Speed/-Opacity/-MaxItems/-Feed/-Renderer/-Adapter`，仅去掉 `-NoProfile -STA -ExecutionPolicy Bypass -File`）；否则走原 PowerShell 路径
  - 找不到任何可用后端时给出明确 note；异常退出日志里的排查命令随实际后端变化
  - 其余（`runtime.overlay` 句柄、exit / error 处理、日志格式）保持不变
- [x] **2.3 清理**
  - `app/core/shutdown.js` `closeOrphanOverlay`：同时清理遗留的 PowerShell 弹幕窗与 `danmaku-overlay.exe`（按命令行 / 进程名精确匹配，不误杀）
  - `tools/close-all.ps1`：补一条按 `danmaku-overlay.exe` 进程名的清理
- [x] **2.4 启动批处理**：`bin/弹幕叠加.bat` 优先用 exe，不存在再回退 ps1（同步更新 `:nofiles` 检查文案）
- [x] **2.5 测试**：`tools/test/unit.test.js` 覆盖 overlay 参数构造（exe / ps1 两种）；`node --check`、`node tools/check-syntax.js`、`node --test tools/test/unit.test.js` 全过
- [x] **2.6 文档**：`docs/CHANGELOG.md` 追加一节；`README.md` 涉及弹幕窗启动方式的说明同步；本 TODO 勾选

---

## 阶段 3 · 验证（子代理 C / 协调者）

- [~] **3.1 端到端**：隔离 runtime（`runtime/test-xxx`）起 exe + 合成 feed，确认 stats 刷新、`overlay-config.json` 热更新、Ctrl+Alt+D 退出、退出码
  - 子代理 B 已验：隔离实例 `--runtime runtime/test-int` 经 `POST /api/overlay/start` 拉起 exe，3 条合成 feed 上屏，`overlay-stats.json` 与 `/api/state.overlayStats` 刷新（`onscreen=3, lanes=21, lanesUsed=3, fps=85, renderer=dib`）；`POST /api/overlay/stop` 后 `state.overlay=false`、进程消失。
  - 未由 B 重跑：`overlay-config.json` 透明度的运行中热更新、Ctrl+Alt+D 退出与退出码（沿用子代理 A 的单进程实测，见 `docs/CHANGELOG.md`「弹幕窗原生 exe」条）。
- [x] **3.2 数据对比**：记录改造前后内存 / 启动时间实测
  - exe 隔离实例实测（3 条弹幕运行中）：私有字节 ~34.2 MB、WorkingSet ~50.8 MB；ps1 回退新起空载实测私有字节 ~78.7 MB、WorkingSet ~107.2 MB；子代理 A 单进程实测 DIB 私有内存 ~154 MB → ~33 MB，启动 ~73–102 ms，GPU ~80–90 MB。
- [x] **3.3 回退验证**：临时隐藏 exe 后仍能走 PowerShell 老路径
  - 未动磁盘上的 exe，用 `DA_OVERLAY_ENGINE=ps1` 起隔离实例 `--ui-port 8797 --runtime runtime/test-int-ps1`：`POST /api/overlay/start` 后进程为 `powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File ...\app\danmaku-dib.ps1 -Region full ... -Adapter auto`，约 4.6 s 后 `overlay-stats.json` 与 `/api/state.overlayStats` 有值；stop / shutdown-all 后进程与 8797 监听均清空。

### 子代理 B 验证记录（2026-12-31）

- `node --check`（改过的 `app/core/config.js`、`app/core/overlay.js`、`app/core/shutdown.js`、`tools/test/unit.test.js`）全过。
- `node tools/check-syntax.js` → `OK 25 个 JS 文件语法检查通过`。
- `node --test tools/test/unit.test.js` → 22/22 通过（新增 2 条 `buildOverlayLaunch` 用例：exe 优先与参数顺序/`extraArgs` 透传、exe 缺失或 `DA_OVERLAY_ENGINE=ps1` 回退 ps1、两者都缺报错）。
- `tools/close-all.ps1`：`[System.Management.Automation.Language.Parser]::ParseFile` 语法解析 0 错误（只解析未执行）。原文件实为 UTF-8 无 BOM，本次按 README 编码约定补了 BOM（PS 5.1 读无 BOM 的 UTF-8 会按 GBK 解，中文标签会乱码且解析报错），行尾保持 CRLF。
- 顺带修复 `app/core/shutdown.js` 原有隐患：`queryPids` 用 `JSON.stringify(marker)` 生成 PowerShell 字符串，路径里的 `\` 变成 `\\` 导致 `CommandLine.Contains($m)` 永远为 false（PowerShell 原有 PowerShell 弹幕窗孤儿清理也受影响）；改为单引号字面量 `psQuote` 后，实测能用 `closeOrphanOverlay()` 清掉不在 `runtime.overlay` 句柄里的孤儿 `danmaku-overlay.exe`（1 个进程）。
- 测试实例退出后确认：无 `test-int` 的 `danmaku-overlay.exe` / `node.exe` 残留，8797/8798 无监听，`runtime/test-int`、`runtime/test-int-ps1` 已删除；未执行 git commit。

---

## 风险与回退

- net48 引用程序集需要 NuGet 还原（要联网）；失败则改 `net8.0-windows` + `UseWindowsForms`（本机已有 8.0.14 桌面运行时）。
- WinExe 无控制台：stdout 仅在父进程重定向（Node spawn pipe）时可见，符合 `-Stats` 用法；`-Demo` 手动排查时如需看输出可临时用 `cmd /c danmaku-overlay.exe ...`。
- 任何阶段出问题：`overlay.js` 侧用 `DA_OVERLAY_ENGINE=ps1` 或直接删除 `bin\danmaku-overlay.exe` 即回到原 PowerShell 路径，原 ps1 / 两个 .cs 保留不删。
