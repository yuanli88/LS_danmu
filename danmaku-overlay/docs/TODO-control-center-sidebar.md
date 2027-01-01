# TODO · 控制中心左侧菜单与分类重构（2026-12-29）

> 范围：`app/control.html` 单文件（HTML 结构 + CSS + 前端脚本）。
> **不改后端**（`app/ui/api.js`、`app/core/*`、`app/server.js` 一律不动），不引第三方依赖。
> 状态：已完成（2026-12-29，仅改 `app/control.html` + 文档，后端未动）。
> 依据：2026-12-29 与用户确认的分类方案。
> 后续变更（2027-01-01）：本文档里的「弹幕显示 / 过滤 / 直播页整理」三个独立页面已合并为单个「设置」页（页内三张卡片，旧 hash `#display/#filter/#live` 兼容跳到对应卡片），见 `CHANGELOG.md` 第六十二节；下文保留当时的分阶段记录，不再代表现状。

## 用户已确认的三条决策

1. 「常用直播间」**并入「总览」页**，不再单独占菜单项。
2. 短剧来源下，抖音专属菜单项（直播页整理、里面的内容）**隐藏**，不停留在隐藏页。
3. **本轮不做装饰**（不加背景纹理、光晕、插画、图标、动效、预览窗等新东西），先把分类和布局骨架做好；只允许做轻量的尺寸/留白放大，避免每页太空。

## 目标结构

左侧固定菜单 208px + 右侧内容区（顶部条常驻主操作 + 页面滚动区）。

```
侧栏                                  内容区
┌──────────────┐  ┌──────────────────────────────────────┐
│ 图标 弹幕控制中心 │  │ 页面标题 + 一句说明        [开始/停止抓弹幕] │
│ ● 状态 阶段 时长 │  ├──────────────────────────────────────┤
│              │  │                                      │
│ 运行          │  │  当前页面的卡片内容                    │
│   总览 (默认)  │  │                                      │
│   日志         │  │                                      │
│              │  │                                      │
│ 设置          │  │                                      │
│   弹幕显示     │  │                                      │
│   过滤         │  │                                      │
│   直播页整理*  │  │                                      │
│              │  │                                      │
│ ─────────    │  │                                      │
│ 弹幕来源 [抖音][短剧]│  │                                      │
│ 主题   [白天][夜间] │  │                                      │
│ 一键全部退出   │  │                                      │
└──────────────┘  └──────────────────────────────────────┘
* 直播页整理 = 仅抖音（短剧时整项隐藏）
```

### 页面与现有内容映射

| 页面 (`data-page`) | hash | 收纳内容（**元素 id 全部保留**） |
| --- | --- | --- |
| 总览 `overview` | `#overview` | 原 `#sec-status` 整块（指标 `s-rate/s-total/s-overlay`、来源条、漏斗、详情折叠）、快捷操作卡（`#b-open` 打开抖音、`#b-ls` 启动小黄鸭、查看日志跳转按钮）、原 `#sec-rooms` 常用直播间整块 |
| 日志 `log` | `#log` | 原 `#sec-log` 整块（`#log`、`#log-err`、`#log-follow`、`#log-copy`、`#log-new`、`#logbox`） |
| 弹幕显示 `display` | `#display` | 原 `#sec-display` 整块（`#regions`、`#fs`、`#fs-val`、`#sp`、`#sp-val`、`#op`、`#op-val`、`#queue-policy`、`#renderers`、`#adapters`、`#ls-path`、`#ls-save`、`#ls-detect`、`#ls-status`） |
| 过滤 `filter` | `#filter` | 原 `#sec-filter` 整块（`#cd`、`#cd-val`、`#cd-scope`、`#dz-dedup`、`#kw`、`#kw-add`、`#kf-sum`、`#kwlist`、`#cd-tip`） |
| 直播页整理 `live` | `#live` | 原 `#sec-live` 整块（`#tidy-auto`、`#clean-presets`），整页带 `only-dy` |

### 全局常驻（不放进单页）

- 侧栏顶部：`<img class="mark">`、`<h1>弹幕控制中心</h1>`、`#dot`、`#s-phase`（`role="status"`）、`#s-uptime`
- 侧栏底部：`#sources`（抖音直播/短剧播放器 chips）、`#theme-sw`（白天/夜间 chips）、`#b-quit` 一键全部退出
- 内容区顶部条：页面标题（`h2#page-title`）+ 一句说明（`p#page-desc`）+ 主按钮 `#b-start`（始终可见）
- `#offline` 断线横幅保留在内容区顶部条下方、页面区上方

## 硬约束（不能破）

- **JS 逻辑基本不动**：`paint()`、`renderRooms()`、`renderFilter()`、`renderLog()`、所有事件绑定、`refresh()` 轮询保持原样；只允许新增「页面路由 / 导航高亮 / 短剧 guard」一小段脚本，以及必要的标题文案映射。
- **现有元素 id 一个都不能少、不能重复**（`paint()` 靠 `$('id')` 取元素）。新增的 id 用 `page-*`、`page-title`、`page-desc`、`b-goto-log` 等，避免撞名。
- 不得改 `body.src-drama` 的切换规则；短剧专属/抖音专属隐藏仍走现有 `.only-dy` / `.dz-only` CSS。
- 每秒 `refresh()` 不允许重置当前页面、滚动位置、输入框焦点；切页不重新请求数据、不 reload。
- 明暗两套主题都正常（只使用现有 CSS 变量，不写死颜色）；不新增颜色 token 除非轮播主题里成对补齐亦可，优先复用现有变量。
- 不碰生产实例：任何启动测试只能用隔离 runtime（`--runtime runtime/test-sidebar`）和空闲端口（如 `--ui-port 8899`），不得占用 8787/9222/9223，测试完立刻关闭。
- 全部中文文案；代码注释风格与现有文件一致（说明「为什么」）。

## 任务清单

### 1. 页面骨架与侧栏

- [x] 1.1 删除旧 `header.topbar` 结构；新建 `.shell` = `<aside class="sidebar">` + `<div class="content">`。
- [x] 1.2 侧栏结构：`.brand`（logo + h1 + 状态行：`#dot`、`#s-phase`、`#s-uptime`）→ `<nav class="nav" aria-label="主导航">`（分组标题「运行」「设置」，5 个菜单 `<button type="button" class="nav-item" data-page="...">`）→ `.side-foot`（来源、主题、`#b-quit`）。
- [x] 1.3 菜单项：运行 = 总览 `overview`、日志 `log`；设置 = 弹幕显示 `display`、过滤 `filter`、直播页整理 `live`（该按钮加 `only-dy`）。
- [x] 1.4 内容区：`header.content-top`（`#page-title`、`#page-desc`、`#b-start`）→ `#offline` → `<main>` 内 5 个 `<section class="page" data-page="..." id="page-...">`，非当前页加 `hidden`。
- [x] 1.5 删除不再使用的旧顶栏 CSS（`.topbar/.tb-*/.bar` 等），保留仍被复用的（`.src-group`、`.theme-group`、`.chips`、`.chip` 等）；新增侧栏/页面/顶部条样式。
- [x] 1.6 主按钮 `#b-start` 挪到 `header.content-top` 右侧；`#b-open`、`#b-ls` 挪到总览页的「快捷操作」卡里，**`paint()` 依赖的 textContent/disabled/style.display/className 行为不变**。

### 2. 内容搬迁（对照映射表逐块移动，id 保持）

- [x] 2.1 总览页：`#sec-status`（指标、now 条、漏斗、详情）→ 快捷操作卡（打开抖音、启动小黄鸭、查看日志按钮 `#b-goto-log`）→ `#sec-rooms` 常用直播间。
- [x] 2.2 弹幕显示页：整块 `#sec-display` 内容；原 h2「显示」改为页内不重复的大标题（保留区块小标题即可）。
- [x] 2.3 过滤页：整块 `#sec-filter` 内容。
- [x] 2.4 直播页整理页：整块 `#sec-live` 内容，页面 section 加 `only-dy`。
- [x] 2.5 日志页：整块 `#sec-log`；日志框撑满可用高度（`min-height: calc(100vh - 190px)` 或等效 flex 方案，保证 `pre` 可滚动、`#log` 不塌陷）。
- [x] 2.6 快捷操作卡中的「查看日志」点击切到 `#log` 页（用现有路由函数，不新增接口）。

### 3. 路由与菜单行为（新增 JS，保持最小）

- [x] 3.1 页面集合 `['overview','log','display','filter','live']`；默认 `overview`；从 `location.hash` 读取（`#log` 等），无效 hash 回落到 `overview`。
- [x] 3.2 `showPage(key)`：切换 `.page[hidden]`、同步菜单 `aria-current="page"` 与选中样式、更新 `#page-title`/`#page-desc`/`document.title`；`history.replaceState` 或写 hash（不刷新）；`main.scrollTop = 0`；不触碰任何输入值/日志跟随状态。
- [x] 3.3 菜单点击调用 `showPage`；监听 `hashchange`；`showPage` 触发后把焦点放到 `#page-title`（`tabindex="-1"`，仅切页时）。
- [x] 3.4 短剧 guard：`body.classList.contains('src-drama')` 时，若当前停在 `live` 页，自动 `showPage('overview')`；在切页和 `paint()` 切换 `src-drama` 后都要检查（可在 `paint()` 末尾加一行调用 `ensureVisiblePage()`）。
- [x] 3.5 菜单项键盘可达（原生 button 即可）；选中态不能只靠颜色，用左侧指示条 + 底色 + `aria-current`。
- [x] 3.6 页面标题/说明文案表（中文）：
  - overview：总览 / 当前状态、快捷操作与常用直播间
  - log：日志 / 运行日志，最多保留最近 120 行
  - display：弹幕显示 / 区域、字号、流速、透明度与渲染方式
  - filter：过滤 / 冷却、去重与关键词屏蔽
  - live：直播页整理 / 进房自动整理与画面清理（仅抖音直播）

### 4. 轻量尺寸/留白调整（不做装饰）

只允许改现有元素的 CSS 尺度，不新增装饰元素/背景纹理/插画/动画：

- [x] 4.1 侧栏 208px，`background: var(--panel-2)`，右侧 1px `var(--line)`；菜单项高约 40px、字号 14px；分组标题 12px `var(--dim)`；激活项：`background: var(--surface-sel)` + 左侧 3px `var(--cyan)` + 文字加粗。
- [x] 4.2 顶部条高约 64px，`#page-title` 20–22px，`#page-desc` 12–13px `var(--dim)`；主按钮 `#b-start` padding 约 `12px 22px`、字号 15px（保留现有青/红两态）。
- [x] 4.3 内容区滚动在 `main`（`overflow:auto`），页面 padding 约 `20px 24px 24px`，卡片间距 16px，卡片内边距约 20–22px；总览三张指标数字放大到 28–30px。
- [x] 4.4 `.page[hidden]{display:none !important}` 必须写，避免 `.page{display:flex}` 覆盖 `hidden`。
- [x] 4.5 不加：点阵/渐变背景、光晕、插画、菜单图标、预览窗、新开关、新接口。

### 5. 响应式（沿用现有断点思路）

- [x] 5.1 `>= 900px`：左栏布局（上述）。
- [x] 5.2 `< 900px`：`.shell` 改为纵向；侧栏变顶部区域（品牌行 + 横向可滚动的菜单行 + 来源/主题收在同一行或折叠行），`body` 恢复整页滚动；菜单项保持可点。
- [x] 5.3 `< 600px`：保留/适配原 `560px` 规则（指标单列、`.row>.k` 换行等）；确认没有横向溢出、日志框仍可用。

### 6. 验证与文档

- [x] 6.1 提取页面最后一个 `<script>` 用 `node --check` 校验语法（临时文件放系统临时目录或 `runtime/`，不要留在项目里）。
- [x] 6.2 静态核对 id：以下 id 必须各出现一次：
  `dot, s-phase, s-uptime, b-open, b-ls, b-start, b-quit, sources, theme-sw, offline, offline-retry, s-rate, s-rate-s, s-total, s-overlay, s-overlay-s, now-dot, now-main, now-sub, f-in, f-loss, f-out, f-pct, s-funnel, status-detail, s-ov, s-phase2, s-room, s-anchor, s-drama-title, s-drama-t, s-browser, s-drama-tip, s-size, s-tidy, s-clean, s-drama-hide, s-drama-lat, room-input, room-add, room-cur, room-sum, roomlist, regions, fs, fs-val, sp, sp-val, op, op-val, queue-policy, renderers, adapters, ls-path, ls-save, ls-detect, ls-status, cd, cd-val, cd-scope, dz-dedup, kw, kw-add, kf-sum, kwlist, tidy-auto, clean-presets, log, log-err, log-follow, log-copy, log-new, logbox, toast, toast-msg, toast-close`
- [x] 6.3 如果条件允许：用隔离实例 `node danmaku-overlay/app/server.js --ui --ui-port 8899 --runtime runtime/test-sidebar` 起服务，请求 `/` 确认返回新页面；用无头 Edge 截图 `1280x800` 与 `800x900` 检查布局（侧栏/五页切换/日志页高度），确认后立刻 `POST /api/shutdown-all` 关闭，并清理 `runtime/test-sidebar`。**不要关闭用户正在运行的生产实例（8787）。**
- [x] 6.4 用脚本或人工检查 `showPage` 各页或 hash 直达 `#display`、`#filter`、`#live`、`#log`、`#overview` 均无 JS 报错；`#live` 在短剧来源下会被弹回 `#overview`。
- [x] 6.5 在 `docs/CHANGELOG.md` 追加一节改动记录（格式参考最近几节）；README 如提到控制中心布局，补一句。**不改动其他文档。**

## 验收标准（全部满足才算完成）

1. 左侧菜单 5 项两组，默认落在总览；点击/键盘/hash 均可切换；刷新后停在原页面。
2. 原顶栏的来源切换、主题切换、一键全部退出在侧栏底部可用；开始/停止抓弹幕在任意页可点；打开抖音、小黄鸭按钮在总览可点且短剧下按原逻辑隐藏。
3. 短剧来源下「直播页整理」菜单和页面隐藏，若之前在 `#live` 会自动回到总览。
4. 所有原有功能不丢：指标/漏斗/详情、常用直播间增删打开、显示设置各控件（含小黄鸭目录/检测）、过滤冷却/去重/关键词、自动整理/画面清理四档、日志三工具 + 自动跟随 + 新日志提示。
5. 每秒刷新时页面不跳、不重置输入、日志不乱滚；`#log-follow` 行为与之前一致。
6. 明暗主题都正常；无硬编码颜色；焦点可见；`aria-current` 正确。
7. `node --check` 通过；无控制台报错；窄宽度（≈800px、≈560px）不横向溢出。

## 明确不做

- 不做背景纹理、渐变描边、光晕、空态插画、菜单图标、实时弹幕预览窗等任何装饰/新功能。
- 不改后端接口、不改采集/渲染端、不改资源文件、不装依赖、不提交 git（除非用户另行要求）。
