# TODO：控制中心改用 WebView2 微型壳（控制中心.cmd → bin/control-center.exe）

> 目标：把「控制中心小窗」从完整 Edge/Chrome 的 `--app` 窗口换成自研的 WebView2 壳，
> 让控制中心的磁盘占用从 **550M（ui-profile）** 降到 **≤ 5.5M（减少 ≥100 倍）**，
> 页面本身（`app/control.html`）**不改样式、不改配色、不改字体**。
> 本文件是交给子 agent 的施工单，按阶段做完后逐项打勾并在文末记录实测数字。

---

## 0. 背景与现状（已核对的事实）

- 现状：`控制中心.bat`（根目录）等 8787 端口起来后，用 Edge/Chrome 的 `--app=http://127.0.0.1:8787/ --user-data-dir=<项目>/ui-profile` 开一个独立小窗（`控制中心.bat:128-150`）。
- `ui-profile` 清理后仍占 **550M**：Edge 自动下载组件缓存 350M（ProvenanceData 169M + component_crx_cache 181M）、Edge 功能组件/遥测 ~100M、可再生成缓存 ~36M、已删扩展残留 ~78M；真正属于控制中心的数据只有 ~3M（History 2.3M、Local Storage 14K、Preferences 38K）。
- 页面本身：`app/control.html` 纯本地单文件，**无任何外部 URL、无 `window.open`、无 `<a target=_blank>`**；页面只调同源 `/api/*`；只依赖以下浏览器能力：
  - `localStorage`（3 个外观偏好：`dyget-theme`、`dyget-shade`、`dyget-accent`，以及读取它们后给 `<html>` 设 `data-theme` / `data-shade` / `data-accent`，见 `control.html:15-36`）
  - `sessionStorage`（`dyget-shutdown-token`、`dyget-reloaded`，刷新撤回退出用，见 `control.html:1761-1793`）
  - `navigator.clipboard.writeText` / `document.execCommand('copy')`（复制按钮，`control.html:1400,1408`）
  - `confirm()`（一键退出确认，`control.html:1751`）
  - `fetch('/api/*')`、`navigator.sendBeacon('/api/shutdown-all', ...)`
- 关键行为：**关闭面板窗口 → `beforeunload`/`pagehide` → `sendBeacon('/api/shutdown-all')` → 1.8 秒后 Node 控制端退出并关闭所有服务**；刷新（F5）则新页面加载后 `POST /api/cancel-shutdown` 撤回（`control.html:1758-1793`、`app/ui/api.js:153-220`）。**这个行为必须原样保留。**
- 环境：本机 `dotnet` SDK 8.0.428（`C:\Users\001\.dotnet`）；WebView2 Runtime 已装 `159.0.4402.78`（`C:\Program Files (x86)\Microsoft\EdgeWebView\Application`）；Edge 同版本。NuGet 缓存里**没有** `Microsoft.Web.WebView2`，构建时需联网 `restore`（`api.nuget.org` 可达）。
- 构建链参照：`app/Overlay/Overlay.csproj`（net48 WinExe）+ `tools/build-overlay.ps1`（找 dotnet → `dotnet build` → 把产物复制到 `bin/`）。`bin/danmaku-overlay.exe` 是**生产弹幕窗，不许动**。

---

## 1. 交付物清单

| # | 新增 / 修改 | 路径 | 说明 |
|---|---|---|---|
| 1 | 新增工程 | `app/ControlCenter/ControlCenter.csproj` | net48 / WinExe / x64，引用 `Microsoft.Web.WebView2` NuGet（锁一个稳定版本，如 `1.0.2903.40` 或当前最新 1.0.x） |
| 2 | 新增源码 | `app/ControlCenter/Program.cs`、`MainForm.cs`（+ `app.manifest`） | 壳逻辑全部在这里，见第 2 节 |
| 3 | 新增构建脚本 | `tools/build-control-center.ps1` | 参照 `build-overlay.ps1`：找 dotnet（PATH → `%USERPROFILE%\.dotnet\dotnet.exe` → `%DOTNET_ROOT%` → Program Files）→ `dotnet build app\ControlCenter\ControlCenter.csproj -c Release` → 复制 `control-center.exe` 及运行所需 DLL 到 `bin\` |
| 4 | 改入口 | `控制中心.bat` | 见第 3 节 |
| 5 | 改清理 | `tools/close-all.ps1` | 见第 4 节 |
| 6 | 文档 | `danmaku-overlay/README.md`、`docs/CHANGELOG.md` | 记录新壳、占用数字、主题偏好存储位置变化；README 第 27 行「存在 ui-profile 里」需更新 |
| 7 | 入库 | `bin/control-center.exe` + 依赖 DLL | 与 `bin/danmaku-overlay.exe` 同策略：构建产物入库，便于免构建直接运行；`app/ControlCenter/bin|obj` 应被 gitignore 忽略（参照 `app/Overlay/.gitignore`） |

`ui-profile` 旧目录**先不删**：等新壳验收全部通过、用户确认后再删（550M）。

---

## 2. 壳的行为规格（app/ControlCenter）

### 2.1 进程与单实例
- `OutputType=WinExe`（无控制台黑窗），`PlatformTarget=x64`，`LangVersion=latest`，`ApplicationIcon` 用现成图标（把 `app/assets/icon.ico` 作为嵌入图标或复制到工程目录；窗口/任务栏图标与原来一致）。
- 单实例：命名 Mutex（如 `Local\DanmakuControlCenter`）。已有实例在跑 → 直接退出 0（不弹第二个窗口、不弹错误框）。
- 命令行参数（便于隔离测试与自动化验收）：
  - `--url <地址>`：默认 `http://127.0.0.1:8787/`
  - `--udf <目录>`：WebView2 用户数据目录，默认 `%TEMP%\danmaku-control-center`
  - `--prefs <文件>`：偏好/窗口几何 JSON 路径，默认 `<项目根>\runtime\control-center-prefs.json`
  - `--selftest --result <json路径> [--seconds n]`：自动验收模式（见第 6 节）

### 2.2 WebView2 初始化
- UDF 用命令行参数指定的目录（默认 `%TEMP%\danmaku-control-center`，绝对路径）。**每次启动前先尝试清空 UDF 目录**（清不掉就换个 `-<pid>` 后缀的新目录），保证异常崩溃留下的残留不会累积；**正常关闭窗口后删除 UDF**（先 Dispose WebView2 + 等 `CoreWebView2` 进程退出，删不掉就重试 3 次、每次间隔 300ms，仍失败则留着下次启动清）。
- `CoreWebView2EnvironmentOptions.AdditionalBrowserArguments` 建议加上（压运行期 TEMP 峰值，可选调）：
  `--disable-component-update --disable-background-networking --disk-cache-size=1 --disable-gpu-shader-disk-cache`
- 访问的 `http://127.0.0.1:8787` 是 http 本地地址：不需要额外的网络权限，也不要做 https/证书处理。
- 默认设置（Release 下）：
  - `AreDevToolsEnabled = false`、`IsStatusBarEnabled = false`、`IsZoomControlEnabled = false`（保持和 Edge 小窗一样的 100% 缩放）。
  - `AreDefaultContextMenusEnabled`：面板需要复制（房间号、链接、昵称），保持默认右键菜单或至少保留 `Ctrl+C`（WebView2 快捷键默认可用即可，`AreBrowserAcceleratorKeysEnabled` 默认 true 别关）。
  - 保留 F5 刷新（页面靠它 + `cancel-shutdown` 实现「刷新不退出」）。
- 事件处理：
  - `NewWindowRequested`：`e.Handled = true`，把目标 URL 用系统默认浏览器打开（`Process.Start(new ProcessStartInfo(url){UseShellExecute=true})`）——以后页面若加外链不至于弹孤立窗。
  - `PermissionRequested`：仅当来源是 `127.0.0.1` / `localhost` 时放行 `ClipboardRead` / `ClipboardWrite`，其余一律 `Deny`；未知权限 `Deny`。
  - `DocumentTitleChanged`：把窗口 `Text` 同步为 `CoreWebView2.DocumentTitle`（页面 `<title>弹幕控制中心</title>`），初始也设这个标题。
  - `NavigationCompleted`：失败（`IsSuccess=false`）时自动重试导航 3 次、间隔 800ms；仍失败则在窗口里显示一行本地提示「控制端未启动或连接失败：127.0.0.1:8787」并起 1.5 秒定时器持续重试（控制端可能还在起）。
- WebView2 Runtime 缺失（`CoreWebView2Environment.GetAvailableBrowserVersionString()` 抛 `WebView2RuntimeNotFoundException`）：不弹技术性错误框，直接用系统默认浏览器打开 `--url`（`Process.Start`），退出 0 —— 保证「换台没装 WebView2 的机器」仍能用。

### 2.3 窗口尺寸、位置与外观
- 分辨率缩放：宿主必须做 PerMonitorV2 DPI 感知（`app.manifest` 里 `dpiAware/dpiAwareness=PerMonitorV2`，或 `Main` 里 `SetProcessDpiAwarenessContext`），否则高 DPI 下文字发虚，和 Edge 不一样。
- 首次默认大小：接近改版前 `--app` 小窗表现（约 1180×840 逻辑像素），最小尺寸 `Width ≥ 900`、`Height ≥ 620`；`StartPosition = CenterScreen`。
- 几何持久化：窗口大小、位置、是否最大化写入 `--prefs` 指定的 JSON（和下面 2.4 的外观的字段放同一个文件）。恢复时做屏幕可见性校验（窗口至少有一部分在任一显示器工作区内，否则回到居中默认尺寸）。
- 标题栏：原生 WinForms 窗口边框即可（与 Edge `--app` 的差别仅标题栏配色跟随系统；不要求自绘标题栏）。**页面内容区（HTML/CSS）与原来完全一致**，见第 5 节说明。

### 2.4 外观偏好（localStorage 三键）的保存与恢复
- 因为 UDF 退出即删，`localStorage` 不会保留。做法：
  - **启动时**：`AddScriptToExecuteOnDocumentCreatedAsync(<注入脚本>)`，从 `--prefs` 文件读 `theme/shade/accent`（缺省 `dark/black/cyan`），在页面脚本运行前 `localStorage.setItem('dyget-theme'|'dyget-shade'|'dyget-accent', ...)`。这样页面自带的防闪烁脚本会直接拿到上次的选择，**不会闪一下默认色**。
  - **关闭窗口前**（`FormClosing`，WebView 还没 Dispose 时）：`ExecuteScriptAsync` 读回三个 `localStorage` 值（返回 JSON 字符串），和窗口几何一起原子写入 `--prefs` 文件（写临时文件再 rename；文件很小 <1KB，放 `runtime/` 已被 .gitignore 忽略）。
  - 文件格式建议：`{ "theme":"dark", "shade":"black", "accent":"cyan", "x":.., "y":.., "w":.., "h":.., "max":false }`。
- 说明：旧 `ui-profile` 里的 localStorage 不自动迁移；首次启动用默认 `dark/black/cyan`。若用户此前改过配色，需要重新点一次（或在交付说明里写清楚；可在 `--prefs` 里手填初值）。

### 2.5 关闭窗口 / 一键退出 / 单点刷新（必须逐条实测）
- **点窗口 X**（以及 Alt+F4）：
  1. `FormClosing` 里先执行 JS 触发页面原有逻辑：`typeof requestFullShutdown === 'function' && requestFullShutdown()`（页面全局函数，会带 token 发 `sendBeacon('/api/shutdown-all')`；若页面自身 `beforeunload` 也触发了，`_shutdownSent` 会去重）。
  2. 等待约 250ms → Dispose WebView2 → 写 prefs → 删除 UDF → 退出进程。
  3. 结果：约 1.8 秒后 Node 控制端退出、8787 释放（与现在 Edge 小窗行为一致）。
- **页面里点「一键退出」按钮**：页面已 `POST /api/shutdown-all` 并 toast「这个网页可以关了」；壳检测到控制端没了（见下条）自动关窗退出即可。
- **控制端自己没了**（`一键关闭.bat`/`close-all.ps1` 或页面按钮）：壳后台每 1.5 秒 `GET <origin>/api/state`（HttpClient 超时 2 秒），连续 3 次失败 → `Close()` 退出（避免变成僵尸窗口）。注意 shell 自己启动时控制端可能刚好在重启，首轮失败不要立刻关，等连续 3 次。
- **F5 刷新**：页面 `beforeunload` 发 shutdown-all（带 token）→ 新页面 `POST /api/cancel-shutdown` 撤回；壳不拦截刷新、不能因为 `NavigationStarting`/`NavigationCompleted` 就关窗。实测：F5 后 3 秒，`http://127.0.0.1:8787/api/state` 仍 200。

### 2.6 启动流程
- 由 `控制中心.bat` 在确认 8787 已监听后 `start "" "bin\control-center.exe"`（bat 立即退出；不 `/wait`，不要留黑窗）。
- 壳构造时读 `--prefs` → 创建窗口 → 初始化 WebView2 → 注入偏好脚本 → `Navigate(url)` → 进消息循环。

---

## 3. 控制中心.bat 改造

- 在 `:openui` 处优先级调整为：**新壳 > 旧浏览器逻辑**。
  1. 若环境变量 `DA_UI_SHELL=0` → 跳过新壳，直接走旧浏览器路径（逃生开关）。
  2. 若 `bin\control-center.exe` 存在 → `start "" "bin\control-center.exe"` 然后 `exit /b 0`（注意 bat 第 3 行已 `cd /d "%~dp0danmaku-overlay"`，用相对路径 `bin\control-center.exe` 即可；`start ""` 的第一个空引号必须保留）。
  3. 否则（exe 被删/尚未构建）→ 原样保留现有 `:ui_probe` → Edge/Chrome/默认浏览器 整套回退逻辑（**不要删旧逻辑**，它就是回退路径）。
- 其余部分（找 node、等 8787、server.log、错误提示）不动。
- `DA_UI_BROWSER` 旧环境变量语义保持不变（只影响回退路径）。

---

## 4. 一键关闭与清理脚本

- `tools/close-all.ps1`：补一段按进程名结束控制中心壳（仿照 `Stop-ByMarker 'danmaku-overlay.exe' "Name='danmaku-overlay.exe'"`）：
  `Stop-ByMarker 'control-center.exe' "Name='control-center.exe'" '控制中心窗口'`（或直接用 `Get-Process -Name control-center -ErrorAction SilentlyContinue | Stop-Process -Force`；注意排除 `$PID`，本机只有本项目用这个 exe 名）。
  放在调用 `/api/shutdown-all` 之后、检查 8787 端口之前即可。
- 给 `control-center.exe` 起一个不会和系统进程重名的名字（就叫 `control-center.exe` 可以）。

---

## 5. 会影响 / 不会影响什么（写在施工单里防止过度设计）

**不会变**（因为 WebView2 与 Edge 同为 Chromium 内核，本机两者都是 159.0.4402.78）：
- 布局：同一套 HTML/CSS、同一 viewport 规则、同一渲染引擎与缩放行为；只要窗口内容区像素尺寸一样，排版就一样（首启默认尺寸尽量贴近原窗口；用户拖过的尺寸由壳记住）。
- 颜色：`control.html` 的主题令牌全是 CSS 变量 + `<html data-theme|data-shade|data-accent>`，不依赖浏览器 UI；主题三键通过 2.4 的注入脚本恢复，视觉和以前一致。透明/滚动条/字体渲染都不用改。
- 字体：页面字体栈 `"Microsoft YaHei UI","Segoe UI",system-ui,sans-serif`（`control.html:140`）是系统字体，WebView2 用同一台机器同一套字体回退（Windows 上即 Microsoft YaHei UI）。**前提：宿主做了 PerMonitorV2 DPI 感知**（见 2.3），高缩放下不发虚、不缩放错位。
- 页面 `control.html` 本身 **不改任何 CSS/JS**。

**会变的（都是窗口外壳层面的小事）**：
- 窗口边框/标题栏由 Windows 原生 WinForms 绘制：不再有 Edge `--app` 那种按 `theme-color` 染色的标题栏（深色页面 + 系统浅色主题时，标题栏可能是浅色）。可接受；若想更好看，可选用 DWM `DWMWA_USE_IMMERSIVE_DARK_MODE` 让标题栏跟随面板主题（加分项，非必须）。
- 启动时浏览器外壳是 WebView2 运行时（不是完整浏览器），无地址栏、无标签页、无扩展——和原来 `--app` 外观一致。
- 旧 `ui-profile` 停用后可删；面板不再有 History/扩展等。
- 外观三键首次需重选一次（不自动迁移旧 profile，见 2.4）。

---

## 6. 验收标准（全部要给出实测证据，不能只写"应该没问题"）

> 测试隔离：用 `node app/server.js --ui --ui-port 18787 --runtime <系统临时目录>\cc-test-runtime` 起隔离控制端；壳用 `--url http://127.0.0.1:18787/ --udf <系统临时目录>\cc-test-udf --prefs <临时目录>\cc-prefs.json`。**不要动生产 runtime/，不要占 8787**。GUI 进程用完要结束，临时目录用完删掉。

1. **能构建**：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-control-center.ps1` 成功；`bin\control-center.exe` 及依赖 DLL 存在；`bin` 下新增文件合计 ≤ 5 MB（实测并记录）。首次 `dotnet restore` 若因网络失败，记录报错并给出解决步骤，不许跳过。
2. **占用**（核心目标）：
   - 全新跑一轮（启动壳 → 页面加载完 → 等 5 秒 → 正常关窗）后：`%TEMP%\danmaku-control-center` 已删除或不存在；`runtime\control-center-prefs.json` ≤ 1 KB；`ui-profile` 大小没有增长（mtime 不变）；项目内**新增常驻文件只有 `bin` 下的 exe/DLL**。
   - 记录「控制中心相关磁盘 = `bin` 新增文件 + prefs」的总数，对照 550M 得出倍数，**必须 ≥ 100 倍**（即 ≤ 5.5 MB；预期 1～3 MB）。
   - 等 5 秒内 UDF 峰值体积也记录一下（供参考，不计入常驻）。
3. **功能不回归**（隔离实例上，看 `/api/state` 与日志确认）：
   - 页面能加载（`NavigationCompleted IsSuccess`，标题 `弹幕控制中心`）。
   - 主题三键：在页面里切换主题 → 关窗 → 重新打开，`<html>` 的 `data-theme/data-shade/data-accent` 仍是上次选择（`--prefs` 文件内容随之变化）。
   - 复制按钮能写入剪贴板（`clipboard.writeText` 不被拒）。
   - 一键退出 `confirm` 弹窗能出现、点确定后 toast 出现。
   - `--selftest --result <json>` 模式可实现自动化冒烟：加载完成后在页面上下文 `ExecuteScriptAsync` 返回 `{title, theme: html[data-theme], stateStatus: fetch('/api/state')...}` 写到 result 文件再退出（WinExe 没有 stdout，用文件）。此模式供以后冒烟脚本复用。
4. **关窗联动**：隔离实例下启动壳 → 用窗口消息/`CloseMainWindow` 或 `--selftest` 触发正常关窗 → 约 1.8～4 秒内 `18787` 端口释放、node 控制端进程消失（查 `Get-NetTCPConnection -LocalPort 18787` 和进程）。记录实际耗时。
5. **刷新不退出**：架好隔离实例 + 壳，等页面加载完，调 `webView.Reload()` 或模拟 F5（可用 `--selftest` 扩展或 CDP 注入 `location.reload()`）→ 3 秒后 `/api/state` 仍返回 200。
6. **控制端消失时壳自己关**：隔离实例下直接杀掉 node → 3～5 秒内 `control-center.exe` 进程消失。
7. **单实例**：连续启动两次 `control-center.exe`，只有 1 个进程存活。
8. **回退路径**：临时把 `bin\control-center.exe` 改名（测完改回）→ 双击 `控制中心.bat` 仍能用 Edge/Chrome/默认浏览器打开面板（旧逻辑没被弄坏）；`DA_UI_SHELL=0` 也走旧路径。
9. **回归**：`node tools/check-syntax.js` 全过；`node --test tools/test/unit.test.js` 全过（原 25 个）；`一键关闭.bat` 流程在隔离/生产上都不报错（close-all.ps1 语法 `powershell -NoProfile -Command "& { [scriptblock]::Create((Get-Content -Raw '<path>')) | Out-Null }"` 检查）。
10. 实测跑完 `git status` 确认没有把临时文件/构建中间目录（`app/ControlCenter/bin|obj`）带进版本库。

---

## 7. 建议实施顺序（给子 agent 的 checklist）

- [x] 阶段 1：建 `app/ControlCenter` 工程 + `build-control-center.ps1`，最小壳能把 `http://127.0.0.1:8787/` 显示出来（先用生产或隔离实例看一眼），记录 `bin` 新增文件体积。
- [x] 阶段 2：窗口几何持久化、DPI、图标、标题、单实例、NewWindowRequested / PermissionRequested、NavigationCompleted 重试。
- [x] 阶段 3：UDF 启动前清空 + 退出删除；localStorage 三键注入恢复与关窗前导出；`--prefs` 原子写。
- [x] 阶段 4：关窗触发 `requestFullShutdown()`、轮询 `/api/state` 自动退出、`--selftest` 自动化验收模式。
- [x] 阶段 5：改 `控制中心.bat`（新壳优先 + 旧路径回退 + `DA_UI_SHELL=0`）和 `tools/close-all.ps1`。
- [x] 阶段 6：按第 6 节逐项实测并记录数字（在本文末尾「实施记录」追加）；更新 README / CHANGELOG；确认 `.gitignore` 忽略 `app/ControlCenter/bin|obj`。
- [ ] 阶段 7（交给用户确认，不在子 agent 手自动做）：删除旧 `ui-profile`（550M）；`git add` 提交。

---

## 8. 坑与注意事项

- `bin/control-center.exe` 是 WinExe：**没有控制台输出**，调试一律写文件（`--result` / 日志到 `%TEMP%`）；不要依赖 `Console.WriteLine` 能看到。
- 本机 `dotnet` 不在默认 PATH，构建脚本需沿用 `build-overlay.ps1` 的候选路径探测（先看 `C:\Users\001\.dotnet\dotnet.exe` 兜底）。
- net48 工程引用 WinForms 要手动加 `Reference`：`System.Windows.Forms`、`System.Drawing`（参考 `Overlay.csproj` 的写法，`UseWindowsForms` 属性只对 net6+ 有效）。
- 目录名含中文（项目根 `danmaku-overlay` 无中文，但 bat/脚本有中文内容）：bat 用 UTF-8 保存（现有 bat 就是）；PowerShell 脚本注意编码与引号。
- WebView2 的 UDF 被旧 WebView2 子进程占用时删不掉：删除前确保已 `Dispose()`；失败重试并保留「下次启动清空」兜底。
- `requestFullShutdown` 是 `control.html` 里顶层 `function`，但页面脚本整体在 `<script>` 里、可能处于非严格模式；调用前先判断 `typeof ... === 'function'`，失败时退化为直接 `navigator.sendBeacon('/api/shutdown-all', new Blob([JSON.stringify({token: 'page-'+Math.random()})], {type:'application/json'}))`。
- 不要改 `/api/*` 的任何行为、不要改 `control.html` 的 CSS/JS（除非发现 WebView2 下确实不兼容，需在实施记录里写明证据）。
- 测试期间不要删除生产的 `runtime/`、`chrome-profile-9222`；`ui-profile` 也先留着（回退路径还在用它）。
- 如果 `dotnet restore` 拉不到 `Microsoft.Web.WebView2`：先确认能访问 `https://api.nuget.org/v3/index.json`；备选是单独的本地包目录 `--source`。实在不行立刻停下回报，不要手写 COM 互操作。

---

## 9. 实施记录（子 agent 填写）

- 构建结果 / bin 新增文件与体积：`tools\build-control-center.ps1`（探测 dotnet → `dotnet build -c Release`）成功，0 警告 0 错误；NuGet restore 拉取 `Microsoft.Web.WebView2 1.0.4402.50`（与本机 WebView2 Runtime 159.0.4402.78 同代；包内另带 `Microsoft.NETFramework.ReferenceAssemblies 1.0.3`）。`bin\` 新增 4 个文件：`control-center.exe` 111,104 + `Microsoft.Web.WebView2.Core.dll` 703,840 + `Microsoft.Web.WebView2.WinForms.dll` 38,792 + `WebView2Loader.dll` 195,424 = **1,049,160 字节（1.00 MB）**。
- 全新一轮后的 UDF / prefs / 项目常驻占用（含 550M → ? 的倍数）：起隔离控制端（18787）→ 起壳 → 页面加载完等 5 秒 → 正常关窗：UDF 峰值约 2.6MB～7.8MB（2.0～2.6 秒时采样，仅供参照），关窗后 `%TEMP%\cc-test-udf` 不存在；`cc-prefs.json` 126 字节（生产默认路径 `runtime\control-center-prefs.json` 同样 ≤1KB，测试期未生成）；`ui-profile` 测试前后未增长。**常驻 = bin 1,049,160 + prefs 126 = 1,049,286 字节（1.00 MB）；对照 550M（实测基线 571,860,860 字节）≈ 545 倍**，达到 ≥100 倍目标。
- 功能验收逐项结果（1-10 条，含实测耗时）：
  1. 构建：通过（见上）。`app\ControlCenter\bin|obj` 被 `.gitignore` 忽略，`git status -uall` 无构建中间产物。
  2. 占用：通过，545 倍（见上）。
  3. 功能不回归：页面加载成功（`NavigationCompleted IsSuccess`，标题「总览 · 弹幕控制中心」，`loadMs` 约 2.3～2.6 秒）；主题三键 light+blue → 关窗写 prefs → 重开 `data-theme=light / data-shade=black / data-accent=blue` 且 localStorage 三键一致；复制按钮写入剪贴板成功（toast「已复制 10 行日志」）；「一键退出」`confirm` 出现、确定后 toast 出现、node 日志「所有服务已关闭」；`--selftest --result` 输出 JSON（`loaded/error/loadMs/window/title/doc` 字段）可用。扩展参数 `--selftest-reload`、`--selftest-eval` 为自动化验收补充。
  4. 关窗联动：`CloseMainWindow` 后壳 1,034ms 退出（exit 0），node 2,492ms 退出，18787 于 3,217ms 释放（另一次复核：关窗后约 1.1 秒内释放）。实测启动前 UDF 已删除、prefs 126 字节。
  5. 刷新不退出：`--selftest-reload` 刷新后 `/api/state` 仍 200，node 日志「取消退出：控制中心继续运行」。
  6. 控制端消失：杀掉 node 后壳 4.0～4.5 秒自动退出（exit 0），UDF 删除、prefs 写入。实现用 0.9s 节拍 + 800ms 超时（本机连已关闭回环端口约 2 秒才返回，串行 1.5s/2s 会拖到约 10 秒）。
  7. 单实例：第二个实例 58ms 退出（exit 0），存活 1 个。
  8. 回退路径：临时改名 exe 后 `控制中心.bat` 走 Edge `--app`（窗口标题「总览 · 弹幕控制中心」）；`DA_UI_SHELL=0` 同样走 Edge `--app`；exe 在位时只起壳、无 Edge 进程。
  9. 回归：`node tools/check-syntax.js` 26 个文件通过；`node --test tools/test/unit.test.js` 25/25 通过；`close-all.ps1`、`build-control-center.ps1` 语法检查通过；`close-all.ps1` 在隔离 8787 上实测输出「已关闭控制中心窗口（1 个进程） 完成。」且端口释放、壳退出；导航失败重试与本地提示页、几何恢复/越界回默认/最小夹紧/最大化记忆均实测通过。
  10. git 状态：新增/改动文件均为预期源码、文档与 `bin\` 壳产物；`app\ControlCenter\bin|obj` 未入库。
- 已知问题 / 留给用户的决定：
  - **本机（WorkBuddy 受限沙箱）WebView2 浏览器子进程无 `--no-sandbox` 启动会崩**（`GpuProcessExited/UtilityProcessExited/RenderProcessExited` 三连、无导航事件）；壳的做法是第 0 次用标准参数，`ProcessFailed` 时换新控件加 `--no-sandbox` 重试一次。沙箱内所有实测都是降级路径（`initAttempt=1`），**正常桌面首次成功路径未能在本环境实测**，需在真实桌面双击 `控制中心.bat` 目视确认一次。
  - 旧 `ui-profile`（回退测试启动 Edge 后又长回约 761MB）先保留，确认新壳无误后由用户决定删除；旧 `ui-profile` 里的主题偏好不迁移，首次启动是 `dark/black/cyan`。
  - 未装 WebView2 Runtime 的机器：壳改用系统默认浏览器打开面板后退出 0（代码路径已写，本机未实测该分支）。
  - 标题栏 DWM 深色跟随只做了代码实现，未在高对比度主题下逐项目视验收。
  - 本次改动均未 git commit（交用户确认后提交）。
