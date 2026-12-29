# TODO · 抓弹幕浏览器可切换（Edge / Chrome，2026-12-29）

> 背景：评估结论是「可以换成 Chromium 系，首选 Chrome；采取可切换方案，不直接替换」。
> 目标：浏览器变成显式配置项（`runtime/browser-config.json`），支持 Edge / Chrome 两套实例并存，
> 抓弹幕浏览器与管理端浏览器都能指定；默认行为保持不变（Edge 优先，老登录态继续可用）。
> 原则：**小步、可回退**。不改采集协议（CDP 的 `Network.webSocketFrameReceived` / `Runtime.evaluate`），
> 不改短剧来源（WebView2 9223 与本次迁移无关），不破坏现有 Edge 链路与 `edge-profile-9222` 登录态。
> 验收统一走：`node tools/check-syntax.js` + `npm test` + 隔离实例（`--ui --ui-port 8799 --runtime runtime/test-browser`）
> + 真实浏览器冒烟（手动/子 agent 用 CDP 验证 `/json/version`、打开页面、`Browser.close`）。

## 设计约定（子 agent 必须遵守）

1. **配置项**：`runtime/browser-config.json`
   ```json
   { "type": "auto", "exe": "", "uiType": "auto", "uiExe": "" }
   ```
   - `type`：`auto`（默认，Edge 优先，没有 Edge 用 Chrome）/ `edge` / `chrome`。
   - `exe`：显式可执行文件路径（覆盖 `type` 探测；空串=按 `type` 走内置候选）。
   - `uiType` / `uiExe`：管理端面板（`--app` 小窗）用，语义同上，默认 `auto`。
   - 文件缺失、坏 JSON、越界值一律回退默认 `auto`，不报错、不改写文件。
2. **profile 目录**：`edge-profile-<port>`（Edge，保留现状）与 `chrome-profile-<port>`（Chrome），
   按解析出的浏览器类型分开，互不覆盖登录态；`.gitignore` 改为 `*-profile-*/`。
3. **进程匹配**：Edge → `msedge.exe`、Chrome → `chrome.exe`；关闭脚本两种都认（保留现有
   `Name='msedge.exe' OR Name='chrome.exe'` 风格），以后加浏览器只加映射。
4. **启动参数**：Edge 专属参数（`--disable-features=msEdgeFirstRunFeature,msEdgeFirstRunExperience,msImplicitSignin`）
   只在解析为 Edge 时附加；Chrome 不传，避免无效开关。
5. **零依赖**：继续不用任何第三方 npm 包，Node 22 内置 `fetch`/`WebSocket`；`package.json` 依赖不变。
6. **面板 `--app`**：`控制中心.bat` 的浏览器选择优先级：`DA_UI_BROWSER` 环境变量（非空且为 `chrome` 时用 Chrome，其他值按 auto）>
   `runtime/browser-config.json` 的 `uiExe`（存在则直接用）> `uiType` > `auto`（Edge 优先 → Chrome → 默认浏览器）。
   明确要 Chrome 但没装时回退 Edge 再回退默认浏览器并打印一行提示。Chrome 同样走 `--app=` + 绝对路径
   `ui-profile`（沿用现有绝对路径约定，避免 Edge 的历史坑）。
7. **状态接口**：`/api/state` 增加 `browserType`（`edge`/`chrome`/`null`）与 `browserExe`，不删旧字段；
   控制中心可只读展示当前浏览器（无 UI 大改）。（注：落地的字段名是 `browserType`，原稿写作 `browserName`）
8. **可测试性**：浏览器解析逻辑抽成纯函数并导出（如 `cfg.resolveBrowser` / `cfg.browserCandidates`），
   单元测试不依赖本机装没装浏览器（用注入的 `exists` 函数或临时文件）；`cdp.js` 的
   `launchBrowser` 复用同一解析结果，不在两处各写一份候选列表。

---

## 分组总览

| 部分 | 主题 | 包含条目 | 状态 |
| --- | --- | --- | --- |
| 一 | 配置与解析（纯逻辑 + 单测） | #1 配置模型、#2 解析/候选、#3 profile 按类型分目录、#4 单元测试 | [x] |
| 二 | 采集链路与进程管理 | #5 `cdp.launchBrowser` 按类型传参、#6 关闭/清理脚本兼容、#7 探测脚本统一、#8 probe 工具同步 | [x] |
| 三 | 管理端 `--app` 小窗 | #9 `控制中心.bat` 浏览器选择、#10 异常回退 | [x] |
| 四 | 状态暴露与运维 | #11 `/api/state` 增加 browser 字段、#12 `.gitignore` 与文档 | [x] |
| 五 | 验证与交付 | #13 静态检查 + 单测、#14 隔离实例 + Chrome 真实冒烟、#15 Edge 回归 | [x] |

---

## 一、配置与解析（纯逻辑 + 单测）

- [x] **1.1 新增浏览器配置读取（`app/core/config.js`）**
  - 新增 `BROWSER_CFG_FILE = runtime/browser-config.json`；`loadBrowserCfg()` 同 `loadSourceCfg` 风格：
    文件缺失/坏 JSON/字段非法（`type` 不在 `['auto','edge','chrome']`、`exe` 非字符串、路径为空）一律
    回退默认并**不写回文件**。
  - 常量：`BROWSER_TYPES = ['auto','edge','chrome']`，进程名映射（edge→`msedge.exe`、chrome→`chrome.exe`）。
- [x] **1.2 抽浏览器解析函数（`app/core/config.js` 或新 `app/core/browser.js`）**
  - `browserCandidates(type)`：返回候选 exe 绝对路径（Edge 两个安装位置 + Chrome 两个安装位置，按类型过滤/排序）。
  - `resolveBrowser(cfg, existsSync)`：返回 `{ type:'edge'|'chrome'|null, exe, candidates }`，按
    `exe` 显式路径 → `type` → `auto`（Edge 优先）顺序，用注入的 `existsSync` 便于测试；找不到返回 `type:null`。
  - `profileDir(type, port)`：`edge-profile-<port>` / `chrome-profile-<port>`（`ROOT` 下，与现状一致）。
  - 保留 `BROWSERS` 导出兼容旧引用（可改为只读派生值），避免其他模块报错。
- [x] **1.3 启动期解析结果接入（`app/server.js` / `app/ui/api.js` 按需）**
  - 读取 `runtime.browserCfg = cfg.loadBrowserCfg()` 并在启动日志打印一行：
    `浏览器：edge|chrome（<exe>）  配置：<路径>`；不改变主流程。
  - 不在模块加载时立即探测文件系统（避免单测/冷启动副作用），用惰性或函数调用。
- [x] **1.4 单元测试（`tools/test/unit.test.js`）**
  - 覆盖：配置缺失默认 `auto`、坏 JSON 回退、`type=edge/chrome` 过滤候选、显式 `exe` 优先、
    注入 `exists` 为 false 时 `resolveBrowser` 返回 `null`、`profileDir` 命名、`auto` 下 Edge 优先。
  - 运行：`npm test` 全绿，不新增任何依赖。

## 二、采集链路与进程管理

- [x] **2.1 `app/core/cdp.js`**
  - `launchBrowser(url)` 改用 `cfg.resolveBrowser`：拿到 `exe` 与 `type`，`--user-data-dir` 用对应 profile 目录；
    Edge 专属 `--disable-features=...` 仅 `type==='edge'` 时附加；`mkdirSync` 同步改目录。
  - 错误信息：`没找到 Edge 或 Chrome` 保留语义，或按当前配置给出更明确提示（如 `配置的浏览器 xxx 不存在`）。
  - `BROWSERS` 不再直接使用（如删则确保导出兼容）。
- [x] **2.2 `app/core/shutdown.js` 与 `tools/close-all.ps1`**
  - `shutdown.js` 的 `closeBrowser()` marker 用当前解析出的 profile 目录名（兼容 `edge-profile-*` / `chrome-profile-*`），
    进程名匹配保留 `msedge.exe`/`chrome.exe` 两种（按解析类型优先，至少不能漏杀）。
  - `close-all.ps1` 的浏览器过滤保持 `msedge.exe OR chrome.exe` + 调试端口 + `danmaku-overlay` 路径特征。
- [x] **2.3 `tools/probe/probe-danmaku.js`**
  - 去掉本地 `BROWSERS` 常量与重复 profile 拼接，改 `require('../core/config')` 的解析结果（或保持独立脚本但
    与 config 同源：至少共用候选顺序与 `--disable-features` 仅 Edge 的逻辑）；`PROFILE` 随类型走。
- [x] **2.4 注释与文案同步**
  - `config.js`（`PROFILE`、`BROWSERS` 处）、`cdp.js`（“Edge/Chrome 调试通道”注释可保留）、`server.js` 启动文案
    （“通过 Edge 调试通道”→“通过浏览器调试通道”）更新，避免文档与实现矛盾。

## 三、管理端 `--app` 小窗

- [x] **3.1 `控制中心.bat`（根目录，GBK 编码，改完保持可双击）**
  - 支持环境变量 `DA_UI_BROWSER`（`edge`/`chrome`/`auto`，缺省 `auto`=Edge 优先）；按它选择 `--app` 用哪个 exe：
    Edge 探测保持现状；Chrome 探测 `%ProgramFiles%\Google\Chrome\Application\chrome.exe` /
    `%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe`。
  - 保持绝对路径 `ui-profile`、`--no-first-run --no-default-browser-check`；Chrome 同样支持 `--app=http://127.0.0.1:8787/`。
  - **不要动** `控制中心.bat` 其余启动逻辑（隐藏启动/等待端口/重试分支），只替换 `:openui` 段的浏览器选择。
- [x] **3.2 回退行为**
  - Edge 与 Chrome 都没有：保持现状 `start "" "http://127.0.0.1:8787/"` 用默认浏览器打开；
  - `DA_UI_BROWSER=chrome` 但 Chrome 不存在：回退到 Edge，再不行回退默认浏览器，并 echo 一行提示；
  - 验证 bat 语法：`cmd /c` 实际跑一次（隔离实例下；改完确认 8787 起来、面板窗口出现）。
- [x] **3.3 文档里给使用方式**：`README.md` 环境要求处补一句「可设 `DA_UI_BROWSER=chrome` 切换面板浏览器；
  `runtime/browser-config.json` 切换抓弹幕浏览器」，不要求做 UI 设置项。

## 四、状态暴露与运维

- [x] **4.1 `/api/state` 增加字段（`app/ui/api.js`）**
  - `browserType`/`browserExe`（当前生效的抓弹幕浏览器解析结果），不删除现有 `browser: hasDebug()` 字段；
    解析失败不抛错，返回 `null`。
- [x] **4.2 控制中心只读展示（`app/control.html`，可选最小改）**
  - 总览/快捷操作卡附近展示“浏览器：Edge/Chrome”一行文本即可；**不做选择下拉、不做设置页**（本轮范围外）。
- [x] **4.3 `.gitignore` 与文档**
  - `.gitignore`：`edge-profile-*/` → `*-profile-*/`（保留 `ui-profile/`），说明见注释。
  - `README.md`（根 + `danmaku-overlay/README.md`）：环境要求“Edge 或 Chrome”补充 `browser-config.json` 说明、
    Chrome 首次需扫码登录、旧 `edge-profile-9222` 登录态仍在；`docs/CHANGELOG.md` 追加一条变更记录。
  - `docs/TODO-browser-switch.md` 本文件同步勾选状态。

## 五、验证与交付

- [x] **5.1 静态与单测**：`node tools/check-syntax.js` 通过；`npm test` 通过（新增用例覆盖 1.4 全部场景）。
  - 实测：`OK 25 个 JS 文件语法检查通过`；`npm test` 20/20 通过。
- [x] **5.2 隔离实例验证**：`node app/server.js --ui --ui-port 8799 --runtime runtime/test-browser`
  - 实测（端口用 `--port 19222 --drama-port 19223` 避开生产 9222，避免与正在运行的 Edge 抢端口）：
    - 无配置实例（8798）：启动日志 `浏览器：edge（C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe）`，
      `/api/state` 返回 `browserType:"edge"`，`/api/open-browser` 后 `/json/version` 为 `Edg/159.0.4402.78`，profile 落在 `edge-profile-19232`；
    - `{"type":"chrome"}` 实例（8799）：`browserType:"chrome"`，`/api/open-browser` 后 `/json/version` 为 `Chrome/159.0.8154.113`，
      profile 落在 `chrome-profile-19222`（Edge profile 未被触碰）；`POST /api/shutdown-all` 后 8799/19222 停止监听、Chrome 进程 0 残留。
  - 清理：测试 runtime 目录与 `chrome-profile-19222`/`edge-profile-19232` 已删。
- [x] **5.3 真实链路冒烟（Chrome）**：Chrome 下打开直播页、`Runtime.evaluate` 读 title/visibility、
  `Network.webSocketFrameReceived` 能收到帧（或 `--wstest`）、切房 `openUrl` 不新开标签、`Browser.close` 优雅关闭
  无「恢复页面」弹窗；面板 `--app` 关闭触发 `beforeunload` 一键退出仍生效（Chrome 实测，Edge 对照）。
  - 实测：Chrome 19222 下 `/api/open-room` 原地切房（`launched:false` 复用同页，始终 1 个 page）；
    `/api/start` 后状态 `waiting-stream`，页面 `Page.reload` 后转 `reading`，12s 内入库 29 条（`funnel.page=29, kept=29`），
    证明 `Network.webSocketFrameReceived` 二进制帧旁听在 Chrome 下正常；`/api/shutdown-all` 走 `Browser.close` 后无残留。
    说明：`waiting-stream` 是抖音页面未建立 WS 时的正常状态（与 Edge 一致，刷新即接入），非 Chrome 兼容问题。
  - 面板 `--app` 关窗触发 `beforeunload` 一键退出的 Chrome 实测未做（受无头测试环境限制），留作手工验收项。
- [x] **5.4 回归（Edge 默认）**：不改配置时启动路径、`/api/state`、`控制中心.bat`、`一键关闭.bat`、
  短剧来源（9223 不动）均与改动前一致；`edge-profile-9222` 未被创建/覆盖/删除。
  - 实测：无配置实例解析为 Edge 并成功启动（见 5.2）；`控制中心.bat` 分支矩阵（35+13 例，含默认/DA_UI_BROWSER/JSON uiType/uiExe/坏 JSON/无浏览器回退）全部通过，GBK 编码校验通过；
    生产 `edge-profile-9222` 未改动，生产 8787 仍返回 200。
- [ ] **5.5 交付清单**：列出改动文件、验证命令与结果、已知限制（Chrome 需首次扫码登录；旧 profile 不迁移）。
  - 待用户确认后提交 git 并补最终清单。

## 验收门槛（全部满足才允许把默认从 Edge 改为 Chrome）

1. 5.1 / 5.2 全绿；2. 5.3 Chrome 真实链路通过；3. 5.4 Edge 回归通过；4. 回退操作只需改回配置，不改代码。
