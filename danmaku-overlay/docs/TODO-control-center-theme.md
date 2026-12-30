# TODO · 控制中心外观配色参考 Arke 体系（2026-12-30）

> 范围：`app/control.html`（样式块 + 少量前端脚本）与 `app/ui/api.js` 的 manifest 两处色值；**不动后端逻辑、不动弹幕窗、不加依赖**。
> 依据：2026-12-30 与用户确认的方案（参考 Koimsurai/Arke 的配色架构，保留抖音弹幕青 `#25f4ee` 作为默认 signal）。
> 参考源：Arke `crates/ui/src/theme.rs`（`LIGHT` / `DARK` / `GRAY` / `PURE` 四套 Palette、`ACCENT_PRESETS` 九色、`ACCENT_CONTRAST=4.5`、`ACCENT_DARK_MAX_L=0.75`）。
> 状态：已完成（2026-12-30；T1 子 agent A、T2 子 agent B、T3 主 agent 复核，仅改 `app/control.html` + `app/ui/api.js` 两处 manifest 色值）。

## 决策摘要

1. 学 Arke 的**配色架构**，不照抄它的品牌橙：青 `#25f4ee` 保留为默认强调色（signal），粉 `#fe2c55` 退为 danger 专用。
2. 灰阶从中性化的「近黑 + 纯灰」体系取值：`#101012 / #18191b / #222326`，去掉现有 `#0b0d10 / #14171c / #232830` 的冷蓝偏色。
3. 层级用 `ink` 透明度派生（分割线 8–10%、悬停 4.5%、选中 signal 10–12%），不再堆写死的灰。
4. 从两档主题（白天/夜间）扩到四档：浅色 / 深色（默认）/ 深灰 / 纯黑（OLED）；用 `data-theme` + `data-shade` 表达，兼容旧的 `dyget-theme` 存储值。
5. 侧栏「主题」从两个文字 chip 换成色块选择器；新增「强调色」色块（默认青 + Arke 九预设），选中态用外环 + 勾双编码，强调色按对比度自动校正（浅色 ≥4.5:1、暗色 L≤0.75）。
6. 本轮不做自定义 hex 输入、不加背景 tint/图片，避免范围膨胀。

## 子任务与分派

| 编号 | 内容 | 负责 | 依赖 | 产出 |
| --- | --- | --- | --- | --- |
| T0 | 写本 TODO、派单、复核 | 主 agent | — | 本文档 + 验收记录 |
| T1 | 阶段 1+2：配色令牌替换 + 语义收拢（`--signal` / `--danger`） | 子 agent A | — | `control.html` 样式与脚本，`api.js` manifest 色值 |
| T2 | 阶段 3：四档主题（`data-shade`）+ 主题色块 + 强调色色块 | 子 agent B | T1 | `control.html` 样式 + 脚本 |
| T3 | 对比度复算、`node --check`、diff 审查、文档收尾 | 主 agent | T1, T2 | 验收结论 |

## 阶段 1：令牌值替换（T1，必须严格按表）

> 只改 CSS 变量值，不改规则结构。`:root` 是默认深色，`html[data-theme="light"]` 整组覆盖。

### 深色（`:root`）

| 令牌 | 旧值 | 新值 |
| --- | --- | --- |
| `--bg` | `#0b0d10` | `#101012` |
| `--panel` | `#14171c` | `#18191b` |
| `--panel-2` | `#0e1116` | `#141517` |
| `--line` | `#232830` | `rgba(205,208,213,.08)` |
| `--line-control` | `#545f6e` | `#73767b`（对 panel ≥3:1，须复算） |
| `--line-hover` | `#5a6675` | `#9a9da2` |
| `--text` | `#e8ecf1` | `#cdd0d5` |
| `--dim` | `#8b95a3` | `#a3a6aa` |
| `--placeholder` | `#8a94a3` | `#818387` |
| `--cyan` | `#25f4ee` | `#25f4ee`（保留） |
| `--pink` | `#fe2c55` | 并入 `--danger`（见阶段 2） |
| `--danger-text` | `#ff5c7a` | `#f07a8c` |
| `--ok` | `#3ddc84` | `#6ccb5f` |
| `--warn` | `#ffb020` | `#f2c661` |
| `--surface-hover` | `#1a1e25` | `rgba(205,208,213,.045)` |
| `--surface-sel` | `#10201f` | `rgba(37,244,238,.10)`（叠 panel 约 `#192f30`） |
| `--surface-sel-hover` | `#122725` | `rgba(37,244,238,.15)` |
| `--edge-sel` | `#2a7f7c` | `rgba(37,244,238,.55)`（叠 panel 约 `#1e7c7a`） |
| `--btn-go-bg` | `#25f4ee` | `var(--signal)`（阶段 2 前先保留 `#25f4ee`） |
| `--btn-go-fg` | `#04211f` | 保留 |
| `--btn-go-hover` | `#5ff7f2` | `#5ff7f2` |
| `--btn-stop-bg` | `#d81f43` | `#d13438` |
| `--btn-stop-fg` | `#ffffff` | 保留 |
| `--btn-stop-hover` | `#e0244a` | `#bb2f33`（白字仍 ≥4.5:1） |
| `--surface-danger` | `#1e1216` | `#331e20` |
| `--edge-danger` | `#6b2a37` | `rgba(240,122,140,.42)`（叠 panel 约 `#6e4048`） |
| `--track` | `#2c333d` | `#2b2d30` |
| `--log-text` | `#b6c0cd` | `#b7babe` |
| `--banner-bg` | `#231a10` | `#2a271f` |
| `--banner-line` | `#5a4320` | `#6e5a30` |
| `--toast-bg` | `#1b2027` | `#222326` |
| `--toast-hover` | `#2a3038` | `#2c2d30` |
| `--topbar-bg` | `rgba(11,13,16,.96)` | `rgba(16,16,18,.96)` |
| `--shadow-card` | `0 1px 2px rgba(0,0,0,.35)` | `0 1px 2px rgba(0,0,0,.4)` |

### 浅色（`html[data-theme="light"]`）

| 令牌 | 旧值 | 新值 |
| --- | --- | --- |
| `--bg` | `#f4f6f9` | `#f3f3f3` |
| `--panel` | `#ffffff` | `#fbfbfb` |
| `--panel-2` | `#f1f4f8` | `#f0f0f0` |
| `--line` | `#d8dfe8` | `rgba(27,27,27,.10)` |
| `--line-control` | `#6e7b8c` | `#6b6b6b` |
| `--line-hover` | `#3f4b5b` | `#3f3f3f` |
| `--text` | `#151a21` | `#1b1b1b` |
| `--dim` | `#596472` | `#4c4c4c` |
| `--placeholder` | `#5c6878` | `#6e6e6e` |
| `--cyan` | `#0a6b66` | `#0b6e69` |
| `--pink` | `#c81e3f` | 并入 `--danger` |
| `--danger-text` | `#c0203c` | `#c4314b` |
| `--ok` | `#127a48` | `#107c10` |
| `--warn` | `#8a5600` | `#875000` |
| `--surface-hover` | `#edf1f6` | `rgba(27,27,27,.045)` |
| `--surface-sel` | `#e2f5f3` | `rgba(11,110,105,.12)`（叠 panel 约 `#deeae9`） |
| `--surface-sel-hover` | `#d7efec` | `rgba(11,110,105,.17)` |
| `--edge-sel` | `#0b746e` | `#0b6e69` |
| `--btn-go-bg` | `#0b746e` | `#0b6e69` |
| `--btn-go-fg` | `#ffffff` | 保留 |
| `--btn-go-hover` | `#0a6660` | `#0a605c` |
| `--btn-stop-bg` | `#c81e3f` | `#c4314b` |
| `--btn-stop-hover` | `#b01a37` | `#ad2a41` |
| `--surface-danger` | `#fdeef1` | `#fde7e9` |
| `--edge-danger` | `#c81e3f` | `#c4314b` |
| `--track` | `#c6ced9` | `#d5d5d5` |
| `--log-text` | `#2a3340` | `#2a2a2a` |
| `--banner-bg` | `#fff5e3` | `#fbf3e0` |
| `--banner-line` | `#e8b96a` | `#d8b064` |
| `--toast-bg` | `#ffffff` | 保留 |
| `--toast-hover` | `#eef2f6` | `#f0f0f0` |
| `--topbar-bg` | `rgba(244,246,249,.96)` | `rgba(243,243,243,.96)` |
| `--shadow-card` | `0 1px 2px rgba(20,30,45,.08)` | `0 1px 2px rgba(0,0,0,.10)` |

### 同步点（同一子任务内完成）

- `control.html` 头部 `<meta name="theme-color" content="#101012">`，防闪脚本里的 light/dark 两值改为 `#f3f3f3` / `#101012`。
- `control.html` 脚本 `THEME_COLOR = { dark:'#101012', light:'#f3f3f3' }`。
- `app/ui/api.js` 的 `webmanifest()`：`background_color` / `theme_color` 由 `#0b0d10` 改 `#101012`。
- 校验：用 node 单行脚本复算深/浅两套关键对比度（正文、dim、placeholder、signal、danger、ok、warn、主按钮字/底、`--line-control` 对 panel ≥3:1），全部达 WCAG 2.2 AA，结果记入交付说明。

## 阶段 2：语义收拢（T1）

- 新增规范名 `--signal` 等于当前强调色；`--cyan: var(--signal)` 作为旧名别名保留，样式规则统一改为 `var(--signal)`。
- 新增 `--danger`（深 `#f07a8c` / 浅 `#c4314b`）替代 `--danger-text`；`--danger-text: var(--danger)`、`--pink: var(--danger)` 保留为别名；规则里的 `var(--pink)`（`.kw .del:hover` 等）改为 `var(--danger)`。
- CSS 注释同步：把「默认（夜间）是深色」等说明改成中性描述，注明色值来自 Arke 体系映射。
- 验收：`grep -n "#0b0d10\|#14171c\|#0e1116\|#232830\|#25f4ee"` 后，旧色值只应出现在被明确保留的位置（`#25f4ee` 作强调色值仍可保留）。

## 阶段 3：四档主题 + 色块 UI（T2）

### 3A 四档主题

- 属性：`data-theme="light" | "dark"`（沿用）；`data-shade="black" | "gray" | "pure"`（仅深色生效，默认 `black` 即现有深色）。
- 存储：保留 `dyget-theme`；新增 `dyget-shade`。防闪脚本先读两个键再设置属性。
- 选择器：`html[data-theme="dark"][data-shade="gray"]` 与 `html[data-theme="dark"][data-shade="pure"]` 只覆盖有差异的令牌（其余继承 `:root`）。
- 深灰 `gray`：`--bg:#1c1c1c`、`--panel:#272727`、`--panel-2:#212121`、`--line:rgba(243,243,243,.09)`、`--line-control:#8a8a8a`、`--line-hover:#b5b5b5`、`--text:#f3f3f3`、`--dim:#b3b3b3`、`--placeholder:#8f8f8f`、`--surface-hover:rgba(243,243,243,.05)`、`--surface-sel:rgba(37,244,238,.15)`、`--surface-sel-hover:rgba(37,244,238,.20)`、`--surface-danger:#442726`、`--edge-danger:rgba(240,122,140,.45)`、`--track:#3f3f3f`、`--log-text:#d0d0d0`、`--banner-bg:#332918`、`--banner-line:#6e5a30`、`--toast-bg:#353535`、`--toast-hover:#404040`、`--topbar-bg:rgba(28,28,28,.96)`。
- 纯黑 `pure`：`--bg:#000`、`--panel:#000`、`--panel-2:#0b0b0c`、`--line:rgba(205,208,213,.14)`、`--surface-hover:rgba(205,208,213,.07)`、`--surface-sel:rgba(37,244,238,.14)`、`--surface-sel-hover:rgba(37,244,238,.19)`、`--toast-bg:#1a1b1e`、`--toast-hover:#242527`、`--topbar-bg:rgba(0,0,0,.96)`、`--shadow-card:none`。
- 验收：切浅色时 `data-shade` 不应产生任何覆盖（`light` 选择器优先级高于或重置 shade 规则）。

### 3B 强调色色块

- 预设（`data-accent`，首位默认「弹幕青」）：`cyan #25f4ee`（默认）、`blue #0078d4`、`indigo #5b5fc7`、`purple #8e4ec6`、`pink #d6338a`、`red #d13438`、`amber #c27c0e`、`green #2e8b3a`、`teal #0e8a8a`、`graphite #69797e`。
- 机制（参照 Arke 规则，可用近似实现）：
  - 选中预设后，按当前亮/暗主题把预设色换算成可用的 `--signal`：对当前 `--panel` 的文字对比度 ≥4.5:1；暗色再多一条「相对亮度/OKLCH L ≤0.75」上限（超出就压暗）。浅色通常压暗、深色通常提亮。
  - `--on-signal`：`--signal` 的相对亮度 >0.4 用深字 `#04211f`（或 `#101012`），否则用白字；主按钮 `--btn-go-bg: var(--signal)`、`--btn-go-fg: var(--on-signal)`。
  - 派生色用 `color-mix(in srgb, var(--signal) N%, var(--panel))`（或等价 rgba）：`--surface-sel` 10–12%、`--surface-sel-hover` 15–17%、`--edge-sel` 55%、`--btn-go-hover: color-mix(in srgb, var(--signal) 86%, var(--bg))`；`--focus` 环用 `var(--signal)`。需保证各档主题下 `--btn-go-fg` 对 `--btn-go-bg` ≥4.5:1，`--signal` 作文字对 panel ≥4.5:1。
  - 存储：`dyget-accent`（存预设 id；缺省/默认时可不写或写 `cyan`）。
  - 约束：强调色只换 `--signal` 及其派生，不覆盖 danger / ok / warn。
- 验收：10 个预设 × 4 档主题，用 node 脚本按同一公式复算：`--signal` 对 panel ≥4.5:1、`--on-signal` 对 `--signal` ≥4.5:1、主按钮两态均 ≥4.5:1。

### 3C 色块 UI（替换侧栏「主题」+ 新增「强调色」）

- 位置：侧栏 `.side-foot` 的 `.theme-group` 内，把现有 `#theme-sw` 的两个文字 chip 换成 4 个色块按钮（`<button class="swatch theme-swatch" data-theme="light|dark" data-shade="black|gray|pure">`，尺寸约 28×28、圆角 6px、内部用内联样式/micro-element 画出「底 + 面板 + signal 点」三层缩影）。
- 新增一行「强调色」：`<div class="chips accent-sw" id="accent-sw" role="group">`，10 个 `button.accent-dot`（24px 圆点，`data-accent` 为预设 id，`title` 写中文名，`aria-label` 写「强调色：xx」）。
- 选中态双编码：色块/圆点加 2px 外环（浅色底用 `var(--text)` 或 `var(--signal)`，保证可见）并在内部加 ✓（`::after` 或内联 SVG；对比不足时改用描边勾）；同步 `aria-pressed`。
- 可访问性：按钮保留 `type="button"`；键盘可 Tab 到达、`:focus-visible` 有可见外环；侧栏在 `<900px` 横向布局下允许换行（`.chips` 已有 flex-wrap，圆点行 `flex-wrap:wrap`；208px 宽时每行约 5 个，两行）。
- 响应式：`@media (max-width:899px)` 下 `.theme-group`/新增 `.accent-group` 保持行内水平排布。
- 交互细节：点击已选中项不重复应用；主题切换后 `THEME_COLOR` / `<meta theme-color>` 同步为新 `--bg`（浅 `#f3f3f3`、深 `#101012`、灰 `#1c1c1c`、纯黑 `#000000`）。
- 本轮不做：自定义 hex 输入、背景 tint/图片、动效加码。

## 验收清单（T3，主 agent 复核）

1. `git diff --stat` 只涉及 `app/control.html`、`app/ui/api.js`、`docs/TODO-control-center-theme.md`（以及可选 CHANGELOG）。
2. 提取 `control.html` 内联 `<script>` 做 `node --check` 通过。
3. 旧色值 grep 干净（保留项除外）。
4. 对比度脚本复算通过：深/浅/灰/纯黑四档 + 正文/弱化/强调/危险/成功/警告/主按钮 + 10 预设。
5. 关键行为静态核对：防闪脚本读两键 → `applyTheme` / `applyShade` / `applyAccent` 一致；`localStorage` 键兼容旧 `dyget-theme`（旧值为 `light|dark`）。
6. 文档：`docs/CHANGELOG.md` 追加一条；本 TODO 标为已完成并写验收结论。

## 执行结果与验收记录（2026-12-30）

- **T1（子 agent A）**：`:root` 与 `html[data-theme="light"]` 全部令牌按表替换；新增 `--signal` / `--danger`，旧名 `--cyan` / `--danger-text` / `--pink` 保留为别名；规则层 12 处 `var(--cyan)`、6 处 `var(--danger-text)`、1 处 `var(--pink)` 改为规范名；`--on-signal`（深 `#04211f` / 浅 `#ffffff`）提前加入并让 `--btn-go-fg` 指向它。同步 `<meta theme-color>`、防闪脚本、`THEME_COLOR` 与 `api.js` 的 `webmanifest()`（`#101012`）。
- **T2（子 agent B）**：head 防闪脚本扩为读 `dyget-theme` / `dyget-shade` / `dyget-accent` 三键；CSS 新增 10 组 `html[data-accent=*]`（`--acc-dark / --acc-on-dark / --acc-light / --acc-on-light`）与 `gray` / `pure` 两档覆盖块；派生色 `--surface-sel* / --edge-sel / --btn-go-hover` 改为 `color-mix` 跟随 `--signal`；侧栏「主题」替换为 4 个色块（`button.swatch`，`data-theme` + `data-shade`），新增「强调色」10 个圆点（`button.accent-dot`，`#accent-sw`）；JS 拆为 `applyTheme` / `applyShade` / `applyAccent` / `syncAppearanceUI` / `initAppearance`，点击已选项不重复写入。
  - 与初稿的偏差（已复核接受）：① 深色预设按最浅的深色面板 `#272727` 校正（amber 因此由 `#c27c0e` 微调为 `#c47e12`），使 black / gray / pure 三档都达标；② `cyan` 保留 `#25f4ee`（OKLCH L 0.876，高于 0.75，作为默认色例外）；③ `gray` / `pure` 不再写死 `--surface-sel*`，统一由 `color-mix` 从 `--signal` 与 `--panel` 派生。
- **T3（主 agent 复核）证据**：
  - 内联 `<script>` 两段 `node --check` 通过；`node tools/check-syntax.js` 25 个 JS 文件通过。
  - 独立复算（node，解析文件内实际值）：10 预设 ×（black / gray / pure / light）中 `--signal` 对 `--panel` 最低 4.50:1、`--on-signal` 对 `--signal` 最低 4.66:1、`--btn-go-hover` 对 `--on-signal` 最低 5.70:1；`--line-control` 对 `--panel`：black 3.86 / gray 4.33 / pure 4.61 / light 5.15，均 ≥3:1。
  - 旧色值 grep：`#0b0d10` `#14171c` `#0e1116` `#232830` `#f4f6f9` `#f1f4f8` `#e8ecf1` `#8b95a3` `#ff5c7a` `#3ddc84` `#ffb020` `#fe2c55` 与 `#theme-sw .chip` 均 0 残留；三组 localStorage 键在两段脚本中各出现 3 次、命名一致。
  - 无头 Edge 渲染（file:// 直接打开 `control.html`，深色默认与强制浅色两份截图）：主题四档色块、选中外环 + ✓、10 个强调色圆点（5+5 两行）、主按钮/卡片/边框/文字层级正常，无布局溢出；浅色底上色块与圆点边框可辨。**未做**：接真实控制端的点击全链路（切换主题/强调色后写盘、刷新后保持）由子 agent B 报告已用无头 Edge 验证，本轮主 agent 未在隔离实例上重跑。
- **回滚**：`git checkout -- danmaku-overlay/app/control.html danmaku-overlay/app/ui/api.js`（本文件为新增未跟踪文件，另删）。改动尚未提交。
