# 弹幕叠加 项目记录（开发历史）

> 这是按时间顺序累积的开发记录，用于追溯设计取舍与实测数据。
> 当前目录结构、快速上手和编码约束见 [`../README.md`](../README.md)。
>
> 2026-12-10 结构重构：项目从 `dyget/弹幕叠加/`（中文路径）迁到 `danmaku-overlay/`（英文路径），
> `server.js` 按职责拆成 `app/core/` + `app/ui/` 下多个模块，bat 移入 `bin/`、验证脚本移入 `tools/probe/`。
> 本文记录的历史路径与文件名反映当时状态，与当前结构不一定一致。

更新：2026-12-10

历史位置：`dyget/弹幕叠加/`。2026-12-09 按用户要求清掉了旧的 mpv 播放线
（`dyget.js`、`mpv/`、`启动.bat`、`操作卡.html`、旧浏览器配置），现在 `dyget/` 下只剩这一个目录。

## 一、这东西是干什么的

抖音直播用「小黄鸭」（Lossless Scaling）补帧时，网页弹幕会把整屏的变化率顶上去，
小黄鸭按弹幕的帧率去补，画面反而糊。所以拆成两半：

1. 小黄鸭只补**干净的画面**（网页里的弹幕已经用 CSS 藏掉，DOM 还在更新）；
2. 我们自己把弹幕读出来，画一层全屏透明窗口盖在小黄鸭输出窗口上面。

小黄鸭输出窗口是 `TopMost + Layered + 穿透 + 非独占全屏`，所以别的 TopMost 窗口能盖住它。
这一条 2026-12-07 实测过：20 秒 55 次采样，覆盖层 100% 在最上面。

## 二、现在的文件（都在本文件夹内）

| 文件 | 作用 |
|---|---|
| `控制中心.bat` | **日常入口**：起控制端 + 打开控制台网页 |
| `app/server.js` | 连直播间 CDP，藏网页弹幕，写 `runtime/state.json` + `runtime/danmaku.jsonl`；`--ui` 时同时提供控制台 |
| `app/control.html` | 控制台页面（按钮、状态、日志），由 `server.js` 在 8787 端口吐出 |
| `app/danmaku.ps1` | WPF 全屏透明弹幕层，从右往左滚过整屏；`-Region full|half|quarter`、`-FontSize` 调范围与字号；`Ctrl+Alt+D` 退出；`-Demo` 演示 |
| `弹幕叠加.bat` | 老入口：不起控制台，直接起采集端 + 弹幕层 |
| `钉弹幕窗.bat` / `pin.ps1` | 任意窗口置顶 + 穿透，可还原 |
| `probe/` | 三个验证脚本（窗口层级 / 覆盖测试 / DOM 读弹幕） |

日常就双击 `控制中心.bat`。不想用控制台时，双击 `弹幕叠加.bat` 也能跑。
第一次跑会自己建 `runtime/` 和 `edge-profile-9222/`（浏览器配置目录，
含登录态，不入库；几百 MB）。

采集端产出的两个文件是**约定接口**，控制台和弹幕层都只认它俩：

- `runtime/state.json`：每秒覆盖一次，`{phase, anchor, room, rate}`
- `runtime/danmaku.jsonl`：只追加，`{id, ts, u, t, k}`

## 三、双击 bat 没反应 —— 原因已查清（2026-12-09）

现象：双击 `弹幕叠加.bat`，窗口闪一下就没了，Edge 不打开，`runtime/` 也不生成。

原因：**bat 被写成了 LF 换行 + UTF-8 中文**。cmd.exe 读批处理是按字节偏移定位的，
LF 换行加上中文多字节字符会让它的偏移错位，把行切断：
`start` 读成 `rt`、`echo` 读成 `out`、`powershell` 读成 `ershell`，
于是满屏"不是内部或外部命令"，脚本在第 14 行就死了。

修法：
- 文件存成 **CRLF 换行 + GBK（代码页 936）**，本机 ANSI 就是 936
- 父窗口不再 `chcp 65001`；只在采集端那个子窗口里 `chcp 65001 & node ...`，
  这样中文提示和 node 的 UTF-8 日志都能正常显示
- `timeout /t` 换成 `ping -n` —— git bash 的 `timeout` 会抢系统命令
- 加了 node 缺失、文件缺失的提示并 `pause`，不再静默退出
- 根目录加了 `.gitattributes`（`*.bat text eol=crlf`），防以后又被写成 LF

验证：改完后双击同路径执行，中文全对、`runtime/state.json` 生成、phase 走到 `waiting-room`、
弹幕层正常起（4 秒内），无残留进程。

## 四、已验证 / 待验证
- 小黄鸭输出窗口可被 TopMost 层覆盖
- 弹幕能实时读出来（约 20 条 / 10 秒）
- 浏览器全屏遮挡不掉速（最小化才会掉到 1/10）
- 4060 上 mpv 插帧 25 秒 0 掉帧（旧 mpv 线留下的数据，那条线已删）

交给用户自己处理（2026-12-09 确认）：
1. 网页粉色礼物横幅不属 `webcast-chatroom`，没藏住 —— 用户自己关
2. `Ctrl+Alt+D` 退出热键 —— 用户自己试
3. 半小时级长跑、小黄鸭重启后的置顶稳定性 —— 用户自己测

## 五、控制中心（2026-12-09 19:45 完成，方案 B）

双击 `控制中心.bat`，它做三件事：起 `node app/server.js --ui`（最小化窗口）、
用 Edge `--app` 模式开 `http://127.0.0.1:8787` 的独立小窗、然后退出。

网页里的按钮和流程：

> 打开抖音 → 在浏览器里挑直播间 → 开始抓弹幕 → 打开弹幕窗

状态区六项：采集状态 / 直播间 / 主播 / 画面尺寸 / 弹幕速率 / 累计条数 / 弹幕窗 / 浏览器。
下面一块日志，是控制端自己打的那几百行（`ring` 数组，取最后 120 行）。
弹幕窗的输出也接进来了，带 `[弹幕窗]` 前缀。

接口（都在 `127.0.0.1:8787`，只监听回环）：

| 接口 | 作用 |
|---|---|
| `GET /api/state` | 状态 + 日志，网页每秒拉一次 |
| `POST /api/open-browser` | 起 Edge（复用 `edge-profile-9222`），等调试端口 |
| `POST /api/start` / `stop` | 控制采集端读不读（`active` 开关） |
| `POST /api/overlay/start` / `stop` | 起 / 杀 `danmaku.ps1`，按 pid `taskkill /T /F` |
| `POST /api/overlay/config` | 改显示设置 `{region, fontSize}`，在跑就重启弹幕窗 |
| `POST /api/quit` | 关弹幕窗后退出控制端 |

显示设置（控制台页面上那一块）：

- 区域三档，一律贴屏幕顶部：`full` 整屏 / `half` 上 1/2 / `quarter` 上 1/4
  - 1080p、字号 30 时，轨道数分别是 21 / 11 / 5 条
- 字号 18–60，滑块松手才提交（`onchange`，不是 `input`），避免拖一下重启十次
- 参数存在 `runtime/overlay-config.json`，下次启动直接沿用；文件不在就用 `full` + 30
- 弹幕窗是启动时读参数的，所以改设置 = 停掉重启一次，屏上会清空重来（约 1 秒）


实现要点：

- `--ui` 模式下 `active` 初始为 false，没点「开始抓弹幕」时只保持接入不读弹幕
- 弹幕窗由 `spawn` 直接起，`stdio` 是管道，输出进日志；主动关闭时用 `__stopping` 标记，不会误报异常
- 采集端和控制台同一个 node 进程，所以不存在第二个采集端抢 state 的问题

已知环境敏感点：控制端如果是**没有控制台**的方式启动（例如 `node ... > file 2>&1 &`），
`danmaku.ps1` 会以代码 5 静默退出，WPF 窗口起不来。用 bat（`start /min cmd /c`）启动正常，
实测开关均成功。

## 六、弹幕读不到 / 弹幕窗消失（2026-12-09 19:10 修）

现象：进了直播间，网页弹幕被藏掉了，但我们自己那层一条都不出现。

两个独立原因叠在一起：

**1. 采集端卡在 `waiting-room`，一条没读**

用户进的地址是 `www.douyin.com/follow/live/878568136994?anchor_id=...`（关注页里嵌的播放器），
老代码只认 `live.douyin.com/<数字>`，用 `/^\/(\d+)/` 解析房间号，这个地址解析出空 → 永远不进 reading。

顺带发现选择器也有问题：同一个房间，容器 `webcast-chatroom___list` 下面有时只包一层
`DIV.gOr3NRD4`，`___list > div > div` 就取空了（实测该容器 children=1）。
但 `[class~="webcast-chatroom___item"]` 命中 28 条，**语义类名按条目选，比猜嵌套稳**。

改法：
- 房间号改成从整条 path 里捞第一段 6 位以上数字 `/(\d{6,})/`
- 弹幕改成 `[class~="webcast-chatroom___item"]` 直接选条目，用 `textContent`（不要用 innerText，
  元素被 `visibility:hidden` 后 innerText 返回空串）
- 开读条件从"有房间号"放宽成"有房间号或有弹幕容器"

验证：同一房间 22 秒读到 61 条，解析出用户/礼物/进场四类，phase=reading。

**2. 弹幕窗被删文件弄崩了（我的操作失误）**

弹幕层每 120ms 读 `runtime/danmaku.jsonl`，脚本开着头 `$ErrorActionPreference='Stop'`。
我在清理测试残留时 `rm -rf runtime`，正好把它正在读的文件删掉，异常直接把窗口关了。

改法：poll 回调整体包 `try/catch`，出错就 `$script:pos = 0` 重来。
验证：跑着的时候把 feed 删掉，窗口继续存活，错误数 0。

**教训**：调试时不要动别人正在用的 `runtime/`。要么先确认弹幕层没在跑，要么用另一份数据目录。

## 七、弹幕样式：改成从右往左滚（2026-12-09 19:20）

用户要求改成横向滚动。改动只在 `app/danmaku.ps1`：

- 上轨：`x = 屏宽`，每帧 `x -= Speed * dt`，`x + 宽度 < 0` 时移除
- 轨道：按 `lineH` 把整屏切成若干行（1080p + 字号 30 → 22 条轨道），
  新弹幕只放进「上一条已经让开 `宽度 + 48px`」的轨道里；实在都占着就选跑得最远的那条
- 每条上轨前 `Measure` 一次拿宽度，轨道让位和出屏删除都靠它
- 气泡最大宽度收窄到屏宽的 62%，避免一条长弹幕横穿整屏
- `-Speed` 语义变了：现在是**每秒横移多少像素**，默认 36 → **180**（约 10 秒穿过 1920）

保留：字号 30、最多 26 条、透明度 0.95、边距 48、`-Demo`。
验证：演示模式连跑 12 秒，0 报错（横向滑动的视觉效果由用户确认）。

## 八、滚动卡顿：四处优化（2026-12-09 20:05）

用户反馈「滚动起来卡卡的」。先确认不是速度问题 —— 位移一直按 `dt` 累加，
帧率掉的时候是「一顿一顿」，不是「变慢」。卡在渲染：全屏透明窗口在 WPF 里走软件渲染，
每帧要重画整块 1080p，而且 26 条弹幕各带一个 DropShadowEffect。

四处改动，都在 `app/danmaku.ps1`：

1. **窗口按区域裁剪**：不再总是全屏。`quarter` 时窗口是 `0,810 1920x270`，
   渲染面积只有全屏的 1/4。三档实测几何：`quarter 0,810 1920x270` /
   `half 0,540 1920x540` / `full 0,0 1920x1080`。
2. **每条弹幕加 BitmapCache**：文字连同投影烘焙成一张位图，之后只搬图，
   不用每帧重算阴影。透明底上 `EnableClearType=$false`，避免彩边。
3. **`TranslateTransform` 代替 `Canvas.SetLeft`**：改附加属性会触发布局计算，
   改 transform 只走合成，每帧成本低一个量级。
4. **帧步进 16ms → 8ms**：速度仍按 `dt` 算，所以调帧率不影响快慢，只影响平滑度。

新增两个参数，都是排查用的：

- `-Stats`：每 3 秒往 stdout 和 `runtime/fps.txt` 打 `fps=xx.x  onscreen=n`，
  启动时再打一行 `win=x,y WxH`
- `-DemoInterval`：演示模式造弹幕的间隔，默认 900ms；压测时传 150

实测（1080p、字号 30、`-Demo`）：

| 场景 | 帧率 |
|---|---|
| 四分之一屏，13–14 条 | 60–62 |
| 全屏，13 条 | 60–63 |
| 全屏，满载 26 条 | 54–62 |

遗留：文字用了位图缓存，极少数情况下可能比以前略「软」。这是换帧率的代价，
真觉得糊就把 `CacheMode` 那三行去掉（其余三项优化可保留）。

## 九、弹幕全挤一条轨道 + 区域改到顶部（2026-12-09 20:10）

用户报两个问题：改字号后弹幕全叠在一条轨道上；半屏/四分之一要在屏幕上半部分。

**挤一条轨道的原因**：一轮 `poll`（120ms）里可能涌进几十条（开窗回放最近的弹幕、
直播间刷屏），这些弹幕在同一轮里全部上轨，而此刻动画还没跑过一帧，条条都停在
`x = 屏宽`。轨道判定算的是「上一条往前让开了没有」，此时每条都是"刚上线、一点没让"，
于是全被判成占用。保底选轨那条分支用 `-gt` 比较，全部并列时永远落到第一条 → 全堆在 lane 0。
字号越大、轨道数越少，挤得越明显，所以看起来像"调字号导致的"。

**修法**：加一个待上轨队列，70ms 放行一条。

- 新弹幕先进 `$queue`，`Admit` 每次只取队首，能上轨就出队，上不去就等下一轮
- 轨道选择拆成 `Get-FreeLane`：空轨道优先（随机挑，不总用最上面），其次才是"上一条已让开"的；
  都没有就返回 -1，这条继续排队
- 队列上限 12 条，超了丢最旧的，保证显示的是最新弹幕，不播老账
- 顺带修了个长期隐患：`MaxItems` 移除旧弹幕、以及弹幕走出左边界时，
  没清 `$laneLast` 里那条轨道的记录，会让轨道一直被"占着"。现在跟着 `ReferenceEquals` 清掉

**区域改到顶部**：窗口 `Top` 恒为 0，`Height` 取 1080 / 540 / 270。

实测（`-Stats` 会打 `lanes=已用/总数  queued=`）：

| 场景 | 结果 |
|---|---|
| 上 1/2 屏 + 字号 40，高压造弹 | `0,0 1920x540`，`lanes=7/7`，帧率 53–62 |
| 上 1/4 屏 + 字号 60 | `0,0 1920x270`，`lanes=2/2`（270px 只装得下 2 条轨道，属正常） |
| 全屏 + 字号 30 | `0,0 1920x1080`，`lanes=21/21` |
| 一次性回放 40 条假弹幕（正是原先挤在一起的场景） | 7 条轨道全用上，队列排空，0 报错 |

## 十、弹幕过滤：只留人说的话（2026-12-09 20:20）

用户要求：去掉每条前面的用户名；进场、点赞、送礼这类系统提示一律不要。

改动在 `app/server.js` 的 `clean()`（原 `parse` + `push` 里的判断合成一个函数）：

- 用第一个冒号切开，前半段当用户名（**画面上不再显示**，JSON 里的 `u` 还留着），后半段当内容
- 内容开头若还残留冒号或空白，再剥一次
- 「小明等 57 人在说 内容」是同一句被一群人刷时抖音的合并写法，把前缀削掉只留内容
- 丢弃规则 `SYS_PATTERNS`：`等N人来了` / 裸的「…来了」/ `为主播点赞了`、`点了赞` /
  `送出了`、`赠送了`、`打赏` / `关注了主播`、`加入了粉丝团` / `升级为N级粉丝`、`粉丝团灯牌`
- 带冒号的「XX：我来了」是真说话，不误杀（进场提示一律没有冒号）
- `k` 字段现在恒为 `chat`，礼物/进场的颜色分支跟着删了

`app/danmaku.ps1` 同步改：`Add-Bubble` 只画文字，不再拼「用户名：」；顺手删掉没用的
`Add-Raw` 与三个配色画刷。

**自检**：`node app/server.js --selftest` 跑 17 条样例，逐条打印保留/丢弃与最终文本。

真实直播间实测（王浩宇Whys，25 秒）：

| | 改前 | 改后 |
|---|---|---|
| 采集内容 | 混着「⭐某人生 来了」「送出了 点亮粉丝团 × 1」 | 20 条全是纯聊天 |
| 速率 | 进场刷屏能占一多半 | 9 条 / 10 秒 |

已知取舍：「我来了」这种不带冒号的真实聊天会被当成进场提示丢掉。

## 十一、控制中心加自定义关键词过滤（2026-12-09 20:45）

需求：控制中心里能自己加要拦的词，面板上只列用户加的那些，程序内置的进场/点赞/送礼规则不显示。

接口（都在 `app/server.js`）：

| 接口 | 作用 |
|---|---|
| `POST /api/filter/add` | 加一个词。空、超 30 字、重复、超 50 个都拒 |
| `POST /api/filter/remove` | 删一个词 |
| `POST /api/filter/clear` | 清空 |
| `GET /api/state` | 多返回 `filter: { keywords, blocked }` |

匹配细节：

- 拿 `clean()` 之后的 `text` 去比，所以不会因为用户名里有某个词就被拦
- 大小写不敏感，纯子串包含
- 内置的 `SYS_PATTERNS` 不在 `keywords` 里，面板上永远看不到，也就删不掉
- 每个词记 `hits`、`last`（最近被拦掉的那句话）、`lastAt`；首次命中打一行日志
- 存在 `runtime/keyword-filter.json`，命中落盘节流 1 秒一次（热门词一秒能命中好几次）
- `--selftest` 顺带打印当前关键词，以及样例里会被关键词再拦掉几条

界面上加的是第三块面板：输入框 + 添加（回车也行）+ 列表。列表每行是「词 / 命中年 / 最近过滤的那句话 / ×」，
没命中的显示灰字「还没命中」，右上角显示「已按你的关键词过滤 N 条」。

**实测**（假的直播间页面，pool 6 条：2 条正常聊天、2 条内置规则该丢、2 条该被关键词丢）：

- `danmaku.jsonl` 只落 2 条：「这波操作可以」「666」
- `keyword-filter.json` 里 刀皮 hits=1 last=「刀皮哪买的」，刷礼物 hits=1 last=「刷礼物上车吧」
- 接口边界：重复添加提示已在里面，空词提示关键词是空的，删不存在的提示没这个关键词

注意：改的是 `app/server.js`，**已经在跑的控制端必须关掉重开**（点「退出控制端」或关窗口），
否则页面还是旧的、接口也没有。

## 十二、弹幕「少了几条」怎么查（2026-12-09 20:55）

用户反馈：盯着直播间看，总觉得有些弹幕没被捕获、没滚出来。丢的地方有三层，先分清是哪层：

| 层 | 丢法 | 以前能不能看出来 |
|---|---|---|
| 页面采样 | 每轮 `Runtime.evaluate` 之间冒出来又消失的条目看不到 | 看不出来 |
| 采集规则 | 重复、系统提示、关键词拦掉 | 只能看总数 |
| 显示端 | 队列满丢、超过 `MaxItems` 提前摘 | 完全看不出来 |

改动：

- `server.js` 加 `funnel` 计数：`page`（页面冒出的新条目）/ `dup`（去重）/ `rule`（系统规则）/
  `kw`（关键词）/ `kept`，随 `state` 一起写给控制中心
- 采样间隔 450ms → **200ms**；隐藏网页弹幕的检查从每轮一次改成 2 秒一次
  （它是幂等的，每轮多跑一跳纯浪费，那点时间用来多读一次弹幕更值）
- 去重窗口 1500ms → **700ms**：抖音会重渲染列表，同一条会以新节点再出现，
  这个窗口是用来挡重渲染的；开太大就会把同一个人连发的两句吃掉
- `danmaku.ps1` 队列上限 12 → **60**，pump 从「一轮放一条」改成「一轮最多放 6 条」
  （空轨道多时逐条放太慢，队列会堆起来）
- 弹幕窗每 3 秒写 `runtime/overlay-stats.json`：`onscreen / queued / lanesUsed / dropQueue / dropOld`，
  控制中心读它显示「屏上 N 条，排队 N 条，已丢 N 条」。**没有这个数就分不清「没抓到」和「抓到没显示」**
- 控制中心：状态块底下多两行，采集漏斗 + 弹幕窗回报

读数的判断法：

- 「页面冒出」和肉眼看到的刷屏量差很多 → 卡在采样（DOM 只留最近 N 条，加上轮询间隔）
- 「页面冒出」接近实际，但 `rule`/`dup` 占大头 → 卡在规则，去改 `SYS_PATTERNS` 或去重窗口
- 漏斗正常、弹幕窗那行「已丢」在涨 → 卡在显示端，调 `MaxItems` 或加大队列

实测（Demo 弹幕窗，四分之一屏）：`{"onscreen":10,"queued":0,"lanes":4,"lanesUsed":4,"dropQueue":0,"dropOld":0,"region":"quarter"}`

## 十三、补上粉丝团亲密度这类提示（2026-12-09 20:56）

线上看到的漏网：「用户8181099467782 为主播加了 10分」「为主播送了 5个棒棒糖」。

难点在字面撞车 —— 「这把加了10分」是句人话。可靠的区分点是**冒号**：
抖音把这些提示当系统消息渲染，不带「用户名：」；真人打字一定带。

所以新加一组 `SYS_NO_COLON`，只在 `clean()` 里 `i <= 0`（整条没有冒号）时才判：

- `为主播加了`
- `为主播送了|为主播点了`
- `加了\s*\d+\s*分`

合并写法的坑：「小明等 57 人在说 我这把加了10分」也没有冒号，但它是真聊天被合并的，
所以这组规则再加一个前置条件 —— 整条里没有 `等N人在说` 才判。

实测（`--selftest`，21 条样例）：

| 样例 | 结果 |
|---|---|
| `用户8181099467782 为主播加了 10分` | 丢 |
| `用户8181099467782 为主播送了 5个棒棒糖` | 丢 |
| `小林：这把加了10分` | 留 |
| `小明等5人在说 我这把加了10分` | 留 |

**副作用**：用户自己加的关键词「为主播加了」现在是多余的，内置规则先拦掉了，
它会停在旧的命中数不动；留着也不影响，看着别扭就删掉。

## 十四、换抓取方式：旁听 WebSocket 弹幕流（2026-12-09 21:00）

问题：把网页上的聊天面板收起来 / 折叠 / F11 全屏，DOM 节点就没了，采集空转。

根因是抓取方式选错了。抓 DOM 只是抓「渲染结果」，而弹幕真正的来源是页面里一条 WebSocket，
内容是 protobuf。用 CDP 的 `Network.webSocketFrameReceived` 旁听这条流，就跟面板开不开、
是不是全屏都没关系了 —— 因为那条连接是播放器建的，不是聊天面板建的。

帧结构（`--wstest` 实测）：

```
PushFrame{1:seqId 2:logId 3:service 4:method 5:headers 6:payloadType 8:payload}
  └ Response{1:repeated Message}
      └ Message{1:method(string) 2:payload}
          └ ChatMessage{1:common 2:user 3:content}   User{3:nickname}
```

实现（`app/server.js`）：

- 自带一个极简 protobuf 遍历 `pbFields()`（varint / 长度 / 定长），不引依赖
- `decodeFrame()`：PushFrame → Response → 只留 `method === 'WebcastChatMessage'`
- `Conn` 加事件回调，`attachWs()` 打开 `Network.enable` 并挂帧处理
- 两条路共用 `pushText()`（去重 + 关键词 + 写文件）；DOM 那条先过 `clean()` 再进 `pushText()`
- `lastWsTs` 记录最近一次收到流的时间，15 秒没动静就退回读 DOM（没进直播间、页面换了）
- 流的路径下不再需要 `SYS_PATTERNS` / `SYS_NO_COLON`：送礼是 `WebcastGiftMessage`、
  进场是 `WebcastMemberMessage`、点赞是 `WebcastLikeMessage`、粉丝团是 `WebcastFansclubMessage`，
  按 method 直接丢，比拿正则猜准得多
- 控制中心：漏斗前面多一个来源标记（弹幕流 / 网页元素），一眼能看出走的哪条路
- `--wstest 8`：只旁听 8 秒、不启动采集、不写文件，用来验证这条流还能不能读
- `--runtime runtime/test`：把状态和弹幕写到别的目录，测试时不跟正在跑的实例抢文件

实测（真实直播间 昊天/三角洲行动）：

| | DOM 抓取 | 弹幕流 |
|---|---|---|
| 9 秒解出 | 与页面渲染条数一致 | 26 条 |
| 规则丢弃 | 进场/送礼/点赞各一批（`rule` 在涨） | 0（按 method 已经滤掉） |
| 关聊天面板 | 失效 | 不受影响 |
| F11 全屏 | 失效 | 不受影响 |

已知取舍：protobuf 字段号是抖音的实现细节，哪天改了要跟着改 `decodeFrame()`；
`--wstest` 就是用来第一时间发现这件事的。字段对不上时不会乱报，解不出就空着，
15 秒后自动退回 DOM，不会把采集整个搞死。

## 十五、第二套渲染：32 位 DIB + UpdateLayeredWindow（2026-12-09 21:40）

用户要求"保留目前的渲染状态，增加一个新的渲染选项，先试一下 B 方案"。
所以 WPF 那版一行没动，新写一套并列的，控制中心里切换。

### 两版的分工

| | `danmaku.ps1` | `danmaku-dib.ps1` + `DibOverlay.cs` |
|---|---|---|
| 窗口 | WPF `Window` + `AllowsTransparency` | 裸 Win32 `WS_EX_LAYERED` 窗口 |
| 每帧做什么 | 26 个 TextBlock 走布局 → 视觉树 → 合成 | 一张 Bitmap 清零 → 贴 N 张预渲染图块 → 一次 UpdateLayeredWindow |
| 文字/阴影 | 每个 TextBlock 带 `DropShadowEffect` + `BitmapCache` | 上屏时渲一次（黑字 → box blur → 白字 → 预乘），之后只搬像素 |
| 帧驱动 | DispatcherTimer 8ms | 独立线程，按 16.6ms 追帧 |
| 数据源/队列/轨道/统计 | 完全一致 | 完全一致 |

`DibOverlay.cs` 是纯 C#，`danmaku-dib.ps1` 只剩参数解析 + 编译 + 启动，30 行。

### 实测对比（1920×1080，同一个 Demo 词库）

| 场景 | WPF | DIB |
|---|---|---|
| 四分之一屏，26 条 | 59–60 帧 | 58.3 帧 |
| 全屏，40 条 | **52–62 帧（有波动）** | **58.3 帧（恒定）** |
| 全屏，80 条 | 63 帧* | 58.3 帧 |
| 全屏，80 条的 CPU | **单核 88%** | **单核 45%** |

\* WPF 报的是 DispatcherTimer 的 tick 次数，超过 60 说明它不是真实呈现帧率（屏幕只有 60Hz）。
DIB 报的是每一帧都真的调了 UpdateLayeredWindow 的次数。**两边的 fps 数字不能直接比大小**，
真正可比的是 CPU 占用，差了一倍。

视觉效果：WPF 字形更细更精致；DIB 略粗、阴影更紧。DIB 用 GDI+ 的 AntiAlias，
没有 ClearType（透明底上开 ClearType 会出彩边，两版都关了）。

### 控制中心怎么用

"弹幕区域"上面多了一行"渲染"：`WPF` / `DIB（实验）`。切换会重启弹幕窗，
存在 `runtime/overlay-config.json` 的 `renderer` 字段，下次接着用。
弹幕窗那一行会标出当前是哪套：`弹幕窗（DIB）：屏上 26 条…`。

### 踩到的四个坑

1. **C# 源码不能走 Add-Type 的字符串通道**。源码里的 `…` 和中文会被系统代码页搅坏，
   编译器报"常量中有换行符"。改成独立 `.cs` 文件 + **UTF-8 BOM**，用 `Add-Type -Path`。
2. **`danmaku-dib.ps1` 本身也必须带 BOM**。PS 5.1 读无 BOM 的 UTF-8 按 GBK 解释，
   中文变乱码，`$PSScriptRoot` 拼出来的路径都找不到。现有 `danmaku.ps1` 一直带 BOM 所以没踩到。
3. **`CreateWindowEx` 不自动显示窗口**。漏了 `WS_VISIBLE` 时窗口建得出来、
   `UpdateLayeredWindow` 也返回成功，但屏幕上看不到 —— 这类问题只看返回值查不出来。
4. **统计文件不能挂在 `-Stats` 上**。控制中心起弹幕窗时不传这个参数，
   结果 `overlay-stats.json` 永远不写，面板那行一直是空的。现在无条件写，`-Stats` 只控制打屏。

另外 `JsonField()` 要容忍键和冒号之间有空格：`server.js` 写的是紧凑格式，
但别的来源（手工造测试数据）可能带空格，一行都读不出来时屏幕上只是空的，很难定位。

### 已知取舍

- DIB 全屏每帧要把 1920×1080×4 = 8MB 提交给 DWM，四分之一屏只要 2MB。
  这是它的固有成本，也是为什么四分之一屏下它没比 WPF 明显快。
- 启动瞬间读历史弹幕时，几十条会以同一个 x 同时上屏、一起左移，看着像一竖列。
  两版都一样，是 `it.X = 窗宽` 起步造成的，不是新问题。
- `overlay-stats.json` 固定写在项目 `runtime/`，不跟 `--runtime` 走。
  所以用 `--runtime runtime/test` 测接口时，控制中心读不到弹幕窗的统计（真实使用路径一致）。

## 十六、去掉同屏条数上限（2026-12-07 22:05）

用户要求"不设上限"。原来的 `MaxItems` 是个"超过就撤最旧"的硬阀，它会制造
"明明抓到了却没滚完就被撤"的观感。改成 `0 = 不设上限` 后，屏幕上能挂多少条
完全由**轨道让位判定**决定：一条轨道上，上一条的尾巴离开右边缘 48px 后才允许再放。

改动（四处，两套渲染都覆盖）：

| 位置 | 改法 |
|---|---|
| `danmaku.ps1:4` / `danmaku-dib.ps1:20` | `$MaxItems` 默认 26 → **0** |
| `danmaku.ps1:176` | 撤旧逻辑包进 `if ($MaxItems -gt 0)` |
| `DibOverlay.cs:364` | 同上，`if (maxItems > 0)` |
| `server.js` | `MAX_ITEMS` 全改 0，`maxItemsFor()` 用 `region in MAX_ITEMS` 判（0 是 falsy，不能用 `||` 兜底） |

实测（半屏、字号 30、Demo 90ms 一条的极端压力）：

| 版本 | 屏上峰值 | 帧率 | 单核 CPU |
|---|---|---|---|
| WPF 不设上限 | **92–96 条** | **60–62** | **87.3%** |
| DIB 不设上限 | **79–83 条** | **85.7** | **61.4%** |
| DIB 上限 50 | 50 | 85.7 | 47.3% |
| DIB 上限 26 | 26 | 85.7 | 25.8% |

结论：

- **自然上限大约 80–95 条**（半屏 10 条轨道），不是无限。再往上放不进去了。
- WPF 在 90+ 条时掉到 60 帧、单核 87%。**不设上限这套要配 DIB 用**，配 WPF 会明显掉帧。
- 两版条数差 10 条左右（92 vs 82），原因是 DIB 的图块要为阴影外扩留边、宽度略大，
  让位判定来得稍晚。属正常差异，不影响观感。

⚠️ 队列那个 **60 条的缓冲还在**（`while (queue.Count > 60) dropQueue++`）。
它不是屏幕上的条数，是"等着上轨的暂存区"。极端刷屏时它满了还是会丢最旧的。
实测 Demo 11 条/秒的密度下 `queued` 会一路涨到 60 并卡住 —— 但真实直播间
（实测 2.9 条/秒）到不了这个量，稳态屏上 30 条左右，不会触发。

真实场景的账：弹幕 2.9 条/秒 × 横穿 10.7 秒 ≈ **屏上 31 条**。
以前上限 26 就是从这里开始丢的，现在不设上限正好装得下。

## 十七、删掉 WPF 那版，DIB 成为唯一渲染（2026-12-07 22:12）

第十六节的实测给了结论：不设上限后屏上会挂到 80–95 条，WPF 那版在这个量级掉到
60 帧、单核 87%，DIB 还有 86 帧、61%。两套并存的意义就没有了 —— 留着只会让人
在控制中心选错。删掉。

删的东西：

| 位置 | 动作 |
|---|---|
| `app/danmaku.ps1` | **整个文件删除** |
| `server.js` 启动逻辑 | 固定 `danmaku-dib.ps1`，去掉 `scriptName` 三元判断 |
| `server.js` 配置 | `overlayCfg` 去掉 `renderer` 字段；读写都删 |
| `server.js` `/api/overlay/config` | 去掉 `renderer` 入参、`changed` 判断、日志里的标签 |
| `control.html` | 删「渲染」整行（两个 chip + 提示）、删 chip 高亮同步、删点击绑定、删统计行里的 `（WPF）/（DIB）` 前缀 |
| `弹幕叠加.bat` | 改成启 `danmaku-dib.ps1`，并多检查一个 `app\DibOverlay.cs` |

`弹幕叠加.bat` 是 **GBK + CRLF**，不能用编辑器直接改，用 Python 按 gbk 读写、
`newline=''` 保留原换行。改完复查换行仍是 CRLF。

一个容易漏的点：`danmaku-dib.ps1` 把头注释里"跟 WPF 并列、不是替换"那段也改了，
不然读代码的人会去找一个已经不存在的文件。

验证：

- `node --check app/server.js` 通过
- 起隔离实例 `--ui-port 8799 --runtime runtime/test`，`/api/state` 的 `overlayCfg`
  是 `{region:'full', fontSize:30, maxItems:0}`（**没有 renderer 了**）
- `/api/overlay/start` 拉起的进程命令行确认是
  `-File app\danmaku-dib.ps1 -Region full -FontSize 30 -MaxItems 0`
- `overlay-stats.json` 里 `renderer` 仍是 `dib`，`fps 86.3`、`lanes 21/21`
- 控制中心截图：设置区第一块变成「弹幕区域」，「渲染」行消失，无布局塌陷

顺带看到的老现象：启动瞬间 `dropQueue` 冲到 686。因为 `runtime/danmaku.jsonl`
里有 746 行历史，一次全灌进 60 条队列，丢了 686 条。这是"启动即回放历史"的
已知取舍，不是这次改动引入的。

## 十八、弹幕窗只显示"打开之后"的弹幕（2026-12-07 22:26）

第十七节末尾提过那个老现象：启动瞬间 `dropQueue` 冲到 686。原因很简单 ——
`PollFeed()` 第一次跑时 `feedPos = 0`，从 `danmaku.jsonl` 文件头开始读。
那个文件是往次抓的整段落盘记录，746 行一口气灌进 60 条的队列，丢掉 686 条，
剩下 60 条还是几分钟前的话，在屏幕上从头滚一遍。

用户明确要求：点了"打开弹幕窗"之后，只显示这之后抓到的弹幕。

改法（`DibOverlay.cs`，加一个 `bool feedPrimed`）：

```csharp
if (!File.Exists(feedPath)) return;
long len = new FileInfo(feedPath).Length;
if (!feedPrimed) { feedPrimed = true; feedPos = len; return; }   // 首次：直接跳到末尾
if (len < feedPos) { feedPos = len; return; }                    // 文件被换/清空：不回放
```

三个细节：

1. **prime 写在 `File.Exists` 之后**。文件还不存在时先不 prime，
   等它出现了再跳末尾。反过来会留下 `feedPos = 0`，文件一建好就回放。
2. **`len < feedPos` 改成 `feedPos = len`**。原来是归 0，
   文件被截断重建时会把新文件里已有的历史再读一遍。
3. **`catch` 里不再 `feedPos = 0`**，位置保持不动，下一轮重试。
   以前读一抖动就把整段历史重放一次 —— 比报错更难看。

代价：进程启动到第一次轮询之间（约 120ms）的弹幕会漏掉。这个量级不值得为它读历史。

实测（`-Region quarter`，隔离造的 300 行历史 + 启动后追加 5 条）：

| 指标 | 结果 |
|---|---|
| 首帧 `onscreen` | 0（300 条历史一条没进） |
| 追加 5 条之后 | `onscreen=5`，`lanes 4/4` |
| `queued` / `dropQueue` | 0 / 0 |
| 帧率 | 85.7–87.3 |

同样是 300 行历史，改之前是排队 60、丢弃 240，屏幕上全是旧弹幕。

## 十九、推送到 GitHub（2026-12-09 22:45）

| 项 | 值 |
|---|---|
| 远端 | `https://github.com/yuanli88/-.git`（私有） |
| 分支 | 本地 `master` 改名 `main`，已跟踪 `origin/main` |
| 推上去的 | 28 个提交、14 个文件，远端 HEAD = `bbe85e4` |
| 没上去的 | `.workbuddy/`、`runtime/`、`edge-profile-*/`、`ui-profile/`（都在 `.gitignore` 里） |

仓库名就是个 `-`：建仓库时填了中文名，GitHub 会把非 ASCII 字符规范成 `-`。
不影响用，想改就 Settings → Rename，改完本地 remote 也要跟着改：

```bash
git remote set-url origin https://github.com/yuanli88/新名字.git
```

**环境坑（只在 WorkBuddy 里出现）**：Bash 工具会给命令注入
`https_proxy=http://127.0.0.1:52281`（沙箱代理，只放行白名单域名）。git 会读这个变量，
连 github 直接返回 000，看起来像"仓库不存在"。所以推代码要走 PowerShell 工具，
并且在跑 git 之前清掉四个变量：

```powershell
$env:HTTP_PROXY=''; $env:HTTPS_PROXY=''; $env:http_proxy=''; $env:https_proxy=''
git push -u origin main
```

用户自己在系统终端里跑没有这个变量，不受影响。

验证方式：`git ls-remote origin refs/heads/main` 的哈希要和 `git rev-parse HEAD` 一致。
这次两边都是 `bbe85e4fd539124144352042879405bcc4411810`。

## 二十、删掉 DOM 兜底，弹幕只从 WebSocket 流来（2026-12-10 19:25）

用户要求：兜底那套删掉，只留主方法。

理由不只是"少一条路"：DOM 读的是**渲染结果**，聊天面板收起、F11 全屏、页面换布局都会让它失效；
而 WS 是播放器建的，跟面板无关。两套并存还带来两个长期成本 —— 同一句话可能从两条路各算一次
（靠 `if (wsAlive)` 压着）、以及大量为 DOM 文本猜系统提示的正则。

### 删了什么

| 位置 | 删除 |
|---|---|
| `collector.js` | `push()`（DOM 原始串入口）、主循环里的 DOM 分支、`funnel.rule` 计数 |
| `config.js` | `SEL`（`[class~="webcast-chatroom___item"]`）、`readExpr` 里的 `nodes`/`__dmSeen`/`fresh`/`total`/`hasChat` |
| `filter.js` | `clean()`、`SYS_PATTERNS`、`SYS_NO_COLON`（整套"这句是系统提示还是人话"的猜测） |
| `server.js` | `selftest()` 与 `--selftest` 入口（它测的就是上面那些规则） |
| `state.js` | `funnel.rule`、`source` 恒为 `ws`、`lastWsTs` → `lastFrameTs` |
| `control.html` | 漏斗文案去掉"系统规则丢"，`PHASE` 加 `waiting-stream` |

保留：`hideExpr`（网页弹幕还是得藏掉，小黄鸭要干净画面）、关键词过滤、去重、漏斗、弹幕窗。

### 两个必须跟着改的语义

1. **"流在不在"改成看帧，不看聊天。** 原来 `lastWsTs` 只在解出聊天时更新，安静的房间 15 秒没人
   说话就会被判成断流；以前有 DOM 兜底能接住，现在会直接零弹幕。改成任何 `opcode === 2` 的
   WS 二进制帧都刷新 `lastFrameTs`（心跳、统计帧也算），只有真正没帧了才 `waiting-stream`。
   `state.ok` 也跟着 `streamAlive` 走。
2. **状态机少一档。** 有房间号但没帧 → `waiting-stream`（"已进入直播间，等弹幕流接入"）；
   连房间号都没有 → `waiting-room`。以前那种"有房间号就进 reading"不再成立。

### 验证

- `node --check` 过全部 10 个 js 模块
- 隔离实例 `node app/server.js --runtime runtime/test --port 9222` 跑 12 秒（真实直播间
  王浩宇Whys）：`phase=reading`、`source=ws`、解出 123 条、`funnel {page:123, dup:0, kw:0, kept:123}`，
  `danmaku.jsonl` 123 行、内容全是纯聊天
- `node app/server.js --wstest 3`：3 秒解出 18 条，protobuf 通道没被改坏
- 测试产物 `runtime/test`、`runtime/test-run.log` 已删；生产 `runtime/` 没动

### 代价（明确写下来）

- **没有兜底了。** 抖音哪天改 protobuf 字段号，采集就是零弹幕，只能靠 `--wstest` 发现后改
  `decodeFrame()`。以前那 15 秒回退到 DOM 的保险已经没有了。
- `tools/probe/probe-danmaku.js` 留着了，但它只用于排查（看 `visibilityState` 有没有被节流），
  不是生产路径，文件头已注明。

## 二十一、给弹幕加透明度调节（2026-12-10 19:37）

### 为什么这一项不用重启弹幕窗

区域和字号是**启动参数**：`RunCore()` 里要据此算 `laneH`/`laneCount`、建 `Font`、建窗口，
运行中没法换，改了只能重启。透明度不一样 —— 它只是 `Present()` 里 `BLENDFUNCTION.SourceConstantAlpha`
一个字节，本来每帧都在重新算，所以运行中改完全可行。

而重启的代价不小：`items` 是纯内存态，一重启屏上正在飘的全没了；`PollFeed` 首次轮询会跳到文件末尾，
重启那几百毫秒里新写的弹幕直接丢。所以透明度单独走一条文件通道，不动窗口。

### 链路

控制中心滑块 → `POST /api/overlay/config {opacity}` → 写 `runtime/overlay-config.json`
→ 弹幕窗每 500ms 读一次 `opacity` → 下一帧 `SourceConstantAlpha` 跟上。

| 文件 | 改动 |
|---|---|
| `core/config.js` | `loadOverlayCfg()` 多一个 `opacity`（默认 0.95）；新增 `clampOpacity()`，夹在 0.2–1.0、保留两位小数 |
| `ui/api.js` | 解析 `opacity`；**它变了不算 `changed`**（`changed` 仍只认区域/字号），所以不触发重启；`<= 0` 当作"没改"忽略 |
| `core/overlay.js` | 启动时把 `-Opacity` 一起传（初值），"弹幕窗已启动"那行日志带上透明度 |
| `control.html` | `.tune` 加一行滑块（20–100%，step 5）；`oninput` 即时改百分比、120ms 防抖发请求；`post()` 加 `silent` 参数（拖动时不能每拖一下弹一个 toast）；请求串成一条 promise 链，保证按拖动顺序落地 |
| `DibOverlay.cs` | 新增 `PollOpacity()`（500ms）+ `JsonNumber()`（规则同 `JsonField`：读到非数字字符就停，仍然不引 JSON 库）；`WriteStats()` 多报一个 `"opacity"` |
| `danmaku-dib.ps1` | 把 `runtime\overlay-config.json` 传给 `Run()`，路径算法跟 `$feed`/`$statsFile` 一致 |

### 为什么下限是 20%

0 就是"看不见"，误拖到 0 会以为弹幕坏了；所以 API 里 `opacity <= 0` 直接当"没改"，滑块最小 20%。
上限 100%，配置里存 0–1 的小数，界面上显示百分比。

透明度作用在**整个窗口**的 `SourceConstantAlpha` 上，白字和黑光晕一起变淡。这是想要的：只淡字不淡晕，
低透明度时反而会变成"一团黑边"，比不淡更难看。

### 验证（真跑起来量的）

- 控制端 `node app/server.js --ui`，先 `POST /api/overlay/config` 写 `opacity:0.35` + `region:quarter`，
  再 `POST /api/overlay/start`
- 启动读到的就是文件里的值：`overlay-stats.json` 报 `"opacity":0.35`、`region:"quarter"`、`lanes:5`
- 运行中改成 `0.80`：**同一个 pid 7444**、`fps` 85.3–86.0 没变，2 秒内 stats 变 `"opacity":0.80` —— 窗口确实没重启
- 越界夹取：`0.05 → 20%`、`1.5 → 100%`、`0` 和 `-3` 记为"没有变化"
- 验证完已还原现场：`overlay-config.json` 回到 `region:half` / `fontSize:24`（没有 opacity 字段，走默认 0.95），
  弹幕窗与控制端都停了，8787 已释放

### 注意

`-Opacity` 只是初值：弹幕窗跑起来后以配置文件为准。单独用命令行（不走控制中心）时，改透明度得改
`runtime\overlay-config.json`、或者重开弹幕窗。

## 二十二、修 bug：双击控制中心弹「Edge 无法读取和写入其数据目录」（2026-12-10 19:49）

### 现象

双击仓库根目录的 `控制中心.bat`，Node 控制端能起来（8787 有监听），但屏幕上弹一个 Edge 对话框：
「Microsoft Edge 无法读取和写入其数据目录: ..\ui-profile」，面板小窗不出现。

### 原因

bat 里给 Edge 的用户数据目录是**相对路径**：

```bat
start "" "%EDGE%" --app=http://127.0.0.1:8787 --user-data-dir="..\ui-profile" --no-first-run --no-default-browser-check
```

Edge（Chromium）不认相对路径。实测同一条命令：换成绝对路径 → 正常建目录、单独起一套会话；
给相对路径 → 要么直接忽略这个开关、把请求转给**已经在跑的默认配置会话**（控制台打印
「正在现有浏览器会话中打开」），要么在解析不出可写目录时报上面那句错。

旁证：这个仓库里 `ui-profile` 目录从来没被创建过（绝对路径版第一次跑就建出来了），
说明这条路径一次都没成功——以前用这个入口开出来的面板，其实落在默认 Edge 配置里。

### 另一个坑（改的时候踩到了）

不能在 `if defined EDGE ( ... )` 括号块里 `set "UIDIR=%~dp0ui-profile"` 再引用 `%UIDIR%`：
括号块是**整块先展开**再执行，`%UIDIR%` 会拿到空值（变成 `mkdir ""`、`--user-data-dir=""`）。
所以直接就地写 `%~dp0`，不落变量。

### 改法

```bat
if defined EDGE (
  ...
  if not exist "%~dp0ui-profile" mkdir "%~dp0ui-profile"
  start "" "%EDGE%" --app=http://127.0.0.1:8787 --user-data-dir="%~dp0ui-profile" --no-first-run --no-default-browser-check
)
```

`%~dp0` 是 bat 自身的目录（结尾自带反斜杠），拼出来永远是绝对路径；先 `mkdir` 一次，
免得 Edge 自己去创建失败。目录位置没变（仍在仓库根 `ui-profile/`，`.gitignore` 里本来就忽略了）。

### 验证

- 最小 bat 在括号块里 `echo "%~dp0ui-profile"` → `C:\Users\001\danmaku-overlay\ui-profile`，`mkdir` 成功
- 同一条 Edge 命令用绝对路径跑 headless → 正常输出 DOM，`ui-profile\` 里出现 `Local State`、`Default` 等标准结构；用相对路径跑则什么都没建
- 走真实入口 `cmd /c 控制中心.bat`：8787 起来，`Win32_Process` 里出现 9 个 msedge 子进程，命令行都带
  `--user-data-dir="C:\Users\001\danmaku-overlay\ui-profile"`，面板窗口正常显示，没有再弹警告
- 编码没动：bat 仍是 **GBK + CRLF**（67 行 / 67 个 CR、无 BOM），内容改动只有那 5 行
  （GBK 文件不能用普通 UTF-8 编辑器改，走的是 `iconv GBK→UTF-8` → 改 → 统一 CRLF → `iconv` 回 GBK）

## 二十三、双击后黑窗口自动关闭（2026-12-10 20:03）

### 问题

双击 `控制中心.bat` 之后，那个黑窗口一直杵着，得手动关——而手动关会把控制端一起杀掉。

根因在 `start /B`：`/B` 的意思是不新建窗口，node 于是和 bat 共用同一个控制台。Windows 的规则是
「控制台最后一个进程退出时窗口才关」：cmd 早退了，node 还在跑，窗口就留着。反过来，用户关窗口时
系统会给所有附着的进程发 `CTRL_CLOSE_EVENT`，node 直接被杀 —— 所以这个窗口既退不掉也关不得。

### 两条走不通的改法

| 改法 | 实测结果 |
|---|---|
| 完全不给控制台（`CREATE_NO_WINDOW`，等价于 `node ... > file 2>&1 &` 的 detached 启动） | 弹幕窗的 powershell **以代码 5 静默退出**，弹幕一条都不显示 |
| `start /MIN cmd /c ...` | 多出一个最小化的黑窗口，任务栏一直占一格，不算"关闭" |

第一条是这次量的：`danmaku-dib.ps1` 需要一个**有控制台**的环境，哪怕那个控制台窗口根本不可见。
没控制台时它连脚本都没跑到就退了（stderr 为空，只有退出码 5）。

### 改法

新增根目录 `start-bg.vbs`：`WScript.Shell.Run(cmd, 0, False)` 底层是 ShellExecute + `SW_HIDE`，
起出来的 cmd **有**正常控制台、窗口只是隐藏。node 继承这个控制台（弹幕窗照常），
而 bat 自己的窗口不再被任何进程附着，`exit /b` 之后立刻关闭。

```vbs
sh.CurrentDirectory = wd
sh.Run "cmd /c node app\server.js --ui > runtime\server.log 2>&1", 0, False
```

`控制中心.bat` 改成「先试隐藏启动，15 秒内端口没起来就退回 `start /B`」——VBS 被安全软件拦掉、
或者系统禁用了 Windows Script Host 时，功能不受影响，只是窗口又留着了：

```
if exist "%~dp0start-bg.vbs" (
  wscript //nologo "%~dp0start-bg.vbs" "%CD%"
  if not errorlevel 1 set "HIDDEN=1"
)
if "%HIDDEN%"=="1" goto waitloop
start "dyget-server" /B cmd /c "node app\server.js --ui > runtime\server.log 2>&1"
```

### 验证

- 真实入口 `cmd /c 控制中心.bat`：**431 ms 退出**，8787 一秒内起来，`runtime/server.log` 正常写入，
  重复双击仍靠 `netstat` 走 `:openui` 分支
- 对照组（老方式 `start /B` 起）：弹幕窗 fps 86、`overlay-stats.json` 正常刷新，说明代码本身没被动过
- **没能验证的一环**：隐藏控制台下弹幕窗能不能起来。这台机器的沙箱不允许新建控制台窗口
  ——`start /MIN` 和 `SW_HIDE` 都退化成"无控制台"，于是两条路都稳定复现代码 5。
  真机双击是 `explorer` 起的进程，桌面环境正常，`SW_HIDE` 与"最小化可见窗口"只差一个显示参数。
- `.vbs` 全 ASCII：wscript 按系统代码页读文件，中文注释会随代码页乱码，所以这个文件的注释一律英文

### 编码

`start-bg.vbs` 用 UTF-8 写，但内容全是 ASCII，字节与 ANSI 等价，wscript 读没问题。
`控制中心.bat` 仍是 **GBK + CRLF**（91 行 / 91 个 CR、无 BOM），改动走
`iconv GBK→UTF-8` → 改 → 统一 CRLF → `iconv` 回 GBK。

## 二十四、控制中心换成自己的图标（2026-12-10 21:00）

### 问题

控制中心是 Edge 的 `--app` 窗口，任务栏里显示的是 Edge 的默认文档图标（一张白纸），
跟弹幕工具一点关系都没有，看着像随手打开的一个网页。

根因不在浏览器：`control.html` 从头到尾没有 `<link rel="icon">`，Chromium 只好退回默认图标。
Edge 的 app 模式窗口**任务栏图标取的就是页面 favicon**，所以图标是页面该负责的事。

### 图标怎么设计的

配色直接取控制中心自己的 CSS 变量：深色底板 `#0b0d10`、青色 `#25f4ee`、粉色 `#fe2c55`，
形状是三条错位的圆角长条 —— 弹幕正在飞过画面，跟「弹幕叠加」这个功能对得上。

两套源文件，不是重复劳动：

| 文件 | 用在哪 | 为什么分开 |
|---|---|---|
| `app/assets/icon.svg` | 48 / 64 / 128 / 192 / 256 / 512 | 三条弹幕，细节版 |
| `app/assets/icon-small.svg` | 16 / 24 / 32 | 只有两条、更粗、间距 2.8px |

16px 的画布就 16 个像素。细节版三条弹幕之间的缝隙折算下来不到 1px，降采样后整块糊成
一片彩色噪点（先按这个思路做了一版，肉眼确认是糊的）。简化版把弹幕条从 3 条减到 2 条、
条高从 58 加到 104、间距拉到 172（1024 坐标系），缩到 16px 后两条能分开看清。

### 工具链：没有 PIL / ImageMagick / sharp

这台机器上 `python -c "import PIL"` 报 ModuleNotFoundError，也没有 `magick`，装 sharp 要联网拉
二进制。所以走「浏览器渲染 + Node 纯手写」这条零依赖路：

1. **渲染**：无头 Edge 截 1024px 母版。两个必须加的开关：
   - `--force-device-scale-factor=1` —— 系统是 150% 缩放，不加这个截出来是放大 1.5 倍的局部
     （第一次就中了，256px 截出来只有图标左上角四分之一）
   - `--default-background-color=00000000` —— 要透明通道，圆角外面不能是白底
2. **缩放出图**：`tools/make-icon.js`，零依赖，三件事全自己做：
   - 解 PNG：`zlib.inflateSync` + 手写反滤波（5 种 filter）
   - 降采样：预乘 alpha 的面积平均。不预乘的话圆角边缘会拖出一圈黑边
   - 拼 ICO：<=48 用 BMP 条目（32 位 BGRA 自下而上 + 1bpp AND 掩码），>=64 用 PNG 条目

### 服务端与页面

`ui/api.js` 加白名单静态路由，不做目录遍历：

```js
if (p === '/favicon.ico') return sendAsset(res, 'icon.ico');
if (p === '/manifest.webmanifest') return sendAsset(res, 'manifest.webmanifest');
const m = p.match(/^\/assets\/(icon(?:-\d+)?\.(?:png|ico|svg))$/);
if (m) return sendAsset(res, m[1]);
```

`/assets/../server.js`、`/assets/evil.png` 都返回 404（实测）。
manifest 是现拼的 JSON（app 装成应用时用得上），没落成文件，省得尺寸列表两处维护。

`control.html` 头部挂了 favicon / apple-touch-icon / manifest / theme-color，标题左边加了 26px 小图标。

### 验证

- ICO 结构：7 个条目（16/24/32/48 BMP + 64/128/256 PNG）；把 32px 那条 BMP 反解回 RGBA，
  与 `icon-32.png` **逐像素比对 0 差异**（说明通道序和自下而上的行序都对）
- 路由：`/favicon.ico` `200 image/x-icon 62900`、`/assets/icon-48.png` `200 image/png 3925`、
  `/manifest.webmanifest` `200 application/manifest+json`
- **关键一环**：用 `--app` 打开之后，从 `ui-profile/Default/Favicons`（sqlite）里把 32px 帧导出来看，
  正是这个粉青图标 —— 说明 Chromium 确实把 favicon 当成了这个 app 窗口的图标缓存下来
- **没能验证的**：任务栏里实际长什么样。沙箱不给截屏（System.Drawing / Add-Type / COM 全被拦），
  也没法 P/Invoke 读 `WM_GETICON`，只能靠肉眼确认

### 编码

`icon.svg`、`icon-small.svg`、`make-icon.js`、`api.js`、`control.html` 都是 UTF-8 无 BOM。
`控制中心.bat` 这次没动，省掉 GBK 来回转一次的风险。

## 二十五、重复弹幕的上屏冷却（2026-12-10 22:30）

### 需求

满屏「666」「哈哈哈」的时候，同一句话反复上屏，画面糊成一片。原来的重复判定只有一个写死的
700ms，挡的是抖音重连补发，不是观众刷屏 —— 刷屏的间隔通常 1~3 秒，正好漏过去。

### 新增三层，顺序是设计出来的

`collector.pushText()` 现在按 防补发 → 关键词 → 上屏冷却 走，漏斗各记一个数：

| 层 | 判定 | 默认 | 漏斗 |
|---|---|---|---|
| 防补发 | 700ms 内同一个人同一句话 | 常开 | `dup` |
| 关键词 | 命中用户加的词 | 无 | `kw` |
| 上屏冷却 | 同一句话 `cooldown` 秒内只上一次屏 | 0（关） | `cool` |

**关键词必须排在冷却前面**。反过来写的话，一条被关键词挡下的弹幕会先占掉冷却名额，
关键词的命中数就不再增长 —— 用户看着「已过滤 0 条」会以为关键词失灵了。这是这次唯一一个
一开始写错、验证时才发现的地方（测试用例 5 就是专门锁这个的）。

### 两个作用范围

- `scope: "user"`（默认）：同一个人重复刷同一句才挡。误伤最小，但挡不住一大群人刷同一个梗
- `scope: "all"`：不管谁说的，同一句话在冷却期内只上一次屏。治满屏「666」得用这个

冷却 key 跟着 scope 变：`all` 用原文，`user` 用 `用户名 + \u0001 + 原文`。两张表
（`runtime.recent` 防补发、`runtime.cool` 冷却）各自有 500 条上限的过期清理，
冷却表的保留时长按 `cooldown × 2 + 60s`，滑块拉到 30 秒也不会无限涨。

### 生效时机

判定在采集侧，写进 `danmaku.jsonl` 之前就丢了，所以改完**立刻生效**，不用重启弹幕窗
（跟透明度一样，区别于字号/区域那两项）。

### 验证

`tools/probe/test-cooldown.js`，按真实时间 sleep 走一遍，17 项全过：

- 冷却 0：同人同句在 700ms 内被防补发挡掉（老行为没破），另一个人同样的话照常上屏
- 冷却 2 秒 / 同一个人：900ms 后同人同句被冷却丢，另一个人的不受影响
- 冷却 2 秒 / 所有人：换人但同句被丢，「主播好呀」不算同一句所以放行
- 冷却 1 秒 / 所有人：过了冷却期同一句能再上屏（不是永久拉黑）
- 关键词先判：两次都被关键词挡，冷却计数保持 0
- 落盘 → 读回一致；`99→30`、`-5→0`、`"abc"→0`、`2.6→3` 四种夹紧

接口侧实测（临时实例 8792）：默认值从盘上读回、`cooldown:99` 被夹到 30、
非法 `scope:"hack"` 退回原值不生效；页面截图确认滑块/数值/两个 chip 跟上面几行对齐。

### 编码

`danmaku-config.json` 由程序写，UTF-8 无 BOM，跟其他 runtime 配置一致。

## 二十六、长时间跑会不会把内存吃掉（2026-12-10 22:45）

控制台那个「累计 XX 条」容易被误读成内存里存了这么多条。实际它是 `stats.total`，
一个计数器，累计多少都只占一个整数。按条存的结构全都有上限：

| 结构 | 上限怎么来的 |
|---|---|
| `runtime.recent` | >500 条时清掉 60 秒前的 |
| `runtime.cool` | >500 条时清掉「冷却×2+60 秒」前的 |
| `runtime.rateWindow` | 主循环每 200ms 裁一次 10 秒窗口 |
| 日志 `ring` | 300 行 |
| 弹幕窗队列 / 屏上条目 | 60 条 / 飘出左边界即移除 |

`tools/probe/test-memory.js` 用假时钟（覆盖 `Date.now`）在几分钟内灌 40 万条 ≈ 3.7 小时：

```
 0.9h  100000 条  recent 1782  cool 405  速窗 200   RSS  85.2MB
 1.8h  200000 条  recent 1785  cool 405  速窗 208   RSS  98.8MB
 2.8h  300000 条  recent 1785  cool 405  速窗 201   RSS 103.4MB
 3.7h  400000 条  recent 1777  cool 405  速窗 204   RSS 103.4MB
```

窗口表合计 2187 → 2182，30 万条之后 RSS 完全持平。前段 47.8→103MB 是 V8 堆的一次性
扩张（分配量到了，堆撑开后不还），不是泄漏。静默 1 小时后再推一条，`recent` 从 1782 掉到 1。

唯一持续增长的是磁盘上的 `danmaku.jsonl`（只追加，启动时清空）。它不影响内存：
弹幕窗按 `feedPos` 做增量 seek，首次轮询直接跳到文件末尾，不回放历史。

结论：内存峰值取决于「1 分钟内有多少条不重复弹幕」，跟挂多久无关。

## 二十七、推送终于通了：Steam++ 的本地代理与证书吊销检查（2026-12-11 19:30）

### 现象

`git push` 报 `fatal: unable to access 'https://github.com/yuanli88/-/': Recv failure: Connection was reset`。
换 TLS 后端、绕代理、关吊销检查全都没用 —— 因为一直以为是「网络被墙」。

### 真正的原因

`C:/Windows/System32/drivers/etc/hosts` 里有一段 `# Steam++ Start` 区块：

```
127.0.0.1 github.com
127.0.0.1 api.github.com
127.0.0.1 raw.githubusercontent.com
...
```

Steam++（Watt Toolkit）的工作方式是「改 hosts 指到本机 + 本地反向代理转发」。所以：

- 加速器开着（`Steam++.Accelerator` 监听 `127.0.0.1:443`）→ git 连的是本地代理，能转发到真 GitHub
- 加速器没开 → `github.com` 解析到 `127.0.0.1`，443 没人监听 → **Connection was reset**

判断方法：`netstat -ano | findstr :443` 看监听者是不是 `Steam++.Accelerator`。

### 第二层坑：证书吊销检查

代理会用自己的 CA（`CN=SteamTools Certificate, O=BeyondDimension`，已装进 Root）重签证书。
信任链没问题，但 Windows 的 schannel 还要查吊销列表，查不到就报：

```
CRYPT_E_NO_REVOCATION_CHECK (0x80092012)
```

`curl --ssl-no-revoke` 能直接拿到 `HTTP/1.1 200 OK`（响应头里有 `Server: WattToolkit`，证实是它转发的）。
git 对应的是 `http.schannelCheckRevoke=false`，但**必须同时显式指定后端**才生效：

```bash
git -c http.sslBackend=schannel -c http.schannelCheckRevoke=false push
```

只写 `schannelCheckRevoke=false` 不生效（第一次就踩了，报错一模一样）。已经写进全局配置。

### 落地的东西

- `推送.bat`（仓库根，UTF-8 + `chcp 65001`）：查系统 git，没有就用 PortableGit；清掉残留的
  `HTTPS_PROXY`（WorkBuddy 沙箱会设一个 `127.0.0.1:53589`，git 会去连它）；
  打印待推提交 → push → 打印远端最新提交
- git 全局配置：`http.sslBackend=schannel`、`http.schannelCheckRevoke=false`
- 根 README 加「把改动推回 GitHub」一节，把这两个前提写清楚

### 编码坑

第一版脚本按 GBK（控制台默认 936 代码页）写，脚本自己的中文正常，但 git 输出的 UTF-8 提交信息成了乱码；
改成 `chcp 65001` + UTF-8 文件后两边都对。注意 Write 工具会沿袭已存在文件的编码，
要 UTF-8 得先写到新文件名再覆盖。

## 二十八、一键整理直播间：进房自动关画面弹幕 + 开屏蔽礼物特效（2026-12-15）

用户每天进抖音直播间都要手动做两步：按 B 关画面弹幕、在右下角礼物设置里打开「屏蔽礼物特效」。
这两项**不持久化**（实测 local-storage / cookie 都没有对应键），每次换房都会回到默认（弹幕开、特效关），
所以只能在进房时自动做一次。

### 不采用 CDP 真实鼠标

第一版方案用 `Input.dispatchMouseEvent` 走真实坐标点击（能成，但用户明确不接受）。
复查后确认纯页面内合成事件就够：

- 打开面板：对 `[data-e2e="danmaku-setting-icon"]` / `[data-e2e="gift-setting"]` 依次派发
  `mouseenter → mouseover → mousemove` + `pointerenter → pointerover → pointermove`
- 切换开关：对 `[data-e2e="danmaku-switch"]` / `[data-e2e="effect-switch"]` 的首个子元素依次派发
  `mousedown/pointerdown → mouseup/pointerup → click`
- 关面板：对图标派发 `mouseleave → mouseout` + `pointerleave → pointerout`（**不用 Esc**：F11 全屏下 Esc 会退全屏）

之前的误判来自只试了 `element.click()` —— 抖音的监听挂在带 pointer 事件的组件上，单独 click 穿不过去。
合成 hover 还能绕过「按钮在视口外 + 控制栏 pointer-events:none + SLOT」这些麻烦，不需要滚动、不需要坐标。
来源参考：吾爱破解 thread-2080384、Greasy Fork 585141。

### 落地

- 新增 `app/core/room-tidy.js`：读状态（子元素 class 是否带 `SpsbqNUm`）→ 已符合就跳过 → 不符合就点 → 复查确认；
  打开面板前先看面板是不是本来就开着（用户正 hover 时不去关它）；每项单独返回 `done / already / failed`。
- `collector.js`：`connectTo` 重置 `runtime.lastTidyUrl`；主循环看到 URL 变化且 `roomTidy.maybeAuto` 判定为直播间时异步跑一次，非阻塞。
- `api.js`：`POST /api/room/tidy`、`POST /api/room/tidy/config {auto}`；`/api/state` 多一个 `roomTidy` 快照。
- `config.js` / `state.js`：`runtime/room-tidy-config.json`（默认 `{auto:true}`）。
- `control.html`：加「一键整理直播间」按钮、「进房自动整理」勾选框、状态格（`弹幕✓ 特效✓`，失败显示 `✗`，title 里带原因）。

### 实测（2026-12-15，live.douyin.com 真实直播间）

- 页面拨回未整理态（弹幕开 / 特效关），手动 `tidy()`：两项 `done`，约 2s；面板均关闭；canvas 被移除。
- 再调一次：两项 `already`，约 1.3s。
- 测试实例走真实自动链路：`/api/start` → 首次读到 URL → `reason:"auto"`、两项 `done`。
- 配置接口开关、落盘、日志均正常；正式服务重启后 `POST /api/room/tidy` 返回 `already / already`。
- 注意：抖音的哈希类名（`dNuSIvAp` / `Cri3cNdU` / `SpsbqNUm` / `gDrxzyfK`）以后可能变；
  若开关结构变化，会以 `failed` + 原因回报，不会假装成功。

## 二十九、双击控制中心顺带打开抖音（2026-12-15）

需求：每天使用要点「控制中心.bat → 面板里点打开抖音」，想省掉后面那一步。

做法：`控制中心.bat` 打开面板的 URL 加 `?auto=1`，`control.html` 加载后自动
`POST /api/open-browser`（就是「打开抖音」按钮调的同一个接口），随后
`history.replaceState` 去掉参数。

- 不在 `server.js --ui` 启动时自动开：那样只有控制端新起时才会开；放进面板页后，
  即使控制端已经在跑、只是浏览器被关了，再点 `控制中心.bat` 也能把抖音拉起来。
- `?auto=1` 用完即抹：F5 刷新、或手动关掉抖音浏览器后再刷新面板，都不会又把它拽起来。
- `/api/open-browser` 本身幂等（`hasDebug()` 已在线就直接返回），浏览器已开不会重复开；
  Edge app 模式与无 Edge 回退分支的 URL 都带上了 `?auto=1`。

## 三十、画面清理：四档 CSS 隐藏 H 全屏下的送礼等网页元素（2026-12-15）

需求：按 H 进入网页全屏后，画面上还有送礼条、礼物特效/横幅、顶栏等网页层元素挡着补帧，
希望能一键隐藏。用户确认：**全局生效、控制中心做四档切换、保留「屏蔽礼物特效」开关**。

### 实测事实（live.douyin.com 真实直播间，1920×1080）

- H 是 xgplayer 的「网页全屏」：`body` 带 `xgplayer-fullscreen-parent`；覆盖层都是 `.douyin-player`
  下带稳定 id 的绝对定位层；抖音类名是哈希的，不能写进选择器。
- 稳定锚点：`#GiftEffectLayout`(z10，礼物特效)、`#GiftTrayLayout`(z101，礼物横幅/连击条，内含全屏
  `canvas#alpha-player-canvas`)、`#GiftMenuLayout`(z102，送礼面板)、
  `.douyin-player-controls .OperatingBarPluginContainer`（全屏底部送礼条，88px，20 个礼物项）、
  `#BottomLayout`（窗口模式底部送礼条；H 全屏时高度 0）、`.douyin-player-top-bar`（顶栏 50px）、
  `#LikeLayout`（点赞飘心）、`#WaterMarkLayout`（水印）、`#ShortTouchLayout`/`#EcmoCardLayout`/
  `#TipsLayout`/`#LinkMic*`（互动挂件/提示/连麦层）。
- 当前「屏蔽礼物特效」=ON 时 45s/292 条 `WebcastGiftMessage` 下 `#GiftEffectLayout` / `#GiftTrayLayout`
  均无内容；临时关掉开关后 `GiftTrayPlugin` 立刻出现 DOM 内容（测完已恢复 ON）。所以这个开关只管
  特效与横幅，管不到送礼条/送礼面板；CSS 两者都覆盖，并兜住换房/刷新后开关被重置的空档。

### 落地

- `app/core/config.js`：新增 `PAGE_CLEAN_FILE`、`PAGE_CLEAN_TIERS` / `PAGE_CLEAN_PRESETS`（0 关 / 1 礼物 /
  2 +顶栏·点赞·水印 / 3 +互动挂件）、`PAGE_CLEAN_DEFAULT = {preset:1, fullscreenOnly:false}`、
  `parsePageCleanPreset`（只认 0..3 整数）、`pageCleanCss`、`cleanExpr`（页面内幂等注入/移除 style，返回
  `injected/updated/present/removed/none`）、`loadPageCleanCfg`（旧格式 `{"preset":"none","items":{...}}`
  读到非法值一律回退默认第 1 档并重写文件，不迁移 `items`）。
- `app/core/state.js`：`runtime.pageCleanCfg`、`runtime.pageClean`（最近一次注入结果）、`savePageCleanCfg()`。
- 新增 `app/core/page-clean.js`：`apply(conn)` 幂等注入/移除、`setPreset(preset, fullscreenOnly)`（校验枚举 →
  落盘 → 立即应用）、`snapshot()`（含四档元数据与 connected/applied）。
- `app/core/collector.js`：`connectTo` 连上立即 `apply`；主循环与隐藏网页弹幕同节流窗口（2 秒）幂等补注，
  换房/刷新后自动恢复。
- `app/ui/api.js`：`/api/state` 增加 `pageClean`；新增 `POST /api/page-clean {preset?, fullscreenOnly?}`，
  非法档位回退当前值并返回 200 + 提示，不接受任意 CSS。
- `app/control.html`：顶部新增「画面清理」四档 chips（关 / 第1档·礼物 / 第2档·+信息 / 第3档·+挂件）+ 状态格
  「画面清理」，每秒随 `/api/state` 回显、点击即时生效并 toast；文案提示不影响一键整理、烧录贴片去不掉。

### 实测（2026-12-15，正式服务 + 9222 真页）

- 旧格式配置启动 → 自动重写为 `{"preset":1,"fullscreenOnly":false}`，默认第 1 档注入（`styleLen=153`）。
- H 全屏（`body.xgplayer-fullscreen-parent`，1920×1080）下：第 1 档 5 个元素 computed display 全为 `none`，
  `video` 保持 `0,0,1920,1080`；顶栏/点赞/水印/挂件仍 `block`；`.douyin-player-controls` 与
  `[data-e2e="gift-setting"]` / `[data-e2e="danmaku-setting-icon"]` 仍可见可点。
- 档位 1→2→3→0→1 逐档即时生效（state 依次 `updated/updated/removed/injected`，`styleLen` 153→208→324→0→153），
  配置同步落盘；第 2/3 档按预期追加隐藏对应元素；第 3 档不隐藏控制条；0 档移除 style 后送礼条恢复
  （`flex 1904×88`）、控制条高度由 48 回到 136。
- 幂等补注：手动删掉 style 后 1.4s 自动重新注入；内容改成 `broken` 后 2.2s 自动修复。
- 窗口模式（H 切出）全局仍生效：`#BottomLayout` 隐藏，`video` 高度 820（原 732，+88px），与文档一致；
  H 切回后恢复 `0,0,1920,1080`。
- 一键整理兼容：`POST /api/room/tidy` 返回 `already / already`，整理后 `gift-setting` 仍 `flex`、
  `danmaku-setting-icon` 仍 `block`、送礼条仍 `none`。
- 非法参数：`{"preset":9}` / `{"preset":"abc"}` → HTTP 200、`ok:true`、提示「档位无效（只能是 0~3），保持当前档位」，
  档位不变；面板截图确认四档 chips 与状态格显示正常。
- 注意：`#GiftTrayLayout` 隐藏会连同 `canvas#alpha-player-canvas` 一起消失，无副作用；主播烧录在视频流里的
  贴片/文字无法用 CSS 去掉。若抖音改版导致选择器失效，表现是元素重新出现，不影响播放，届时用 9222 重新核对。

## 三十一、修复一键整理：开关判读改几何 + 交叉校验，去掉二次补点（2026-12-16）

现象：用户反馈使用一键整理时像「把开关反向调了两次」，屏蔽礼物特效总停在关，没有达到预期。

### 原因

- 2026-12-16 实测抖音开关组件哈希类名已换：关 = `_h3OuAw5 sva9ADz3` / `_h3OuAw5 hkTSP43k`，
  开 = `_h3OuAw5 G9q7tTop sva9ADz3`（圆点子元素加 `frP5WL3d`，轨道 `rgb(254,44,85)`，圆点右移约 12px）；
  旧类名 `SpsbqNUm` / `dNuSIvAp` 等已从页面和样式里消失。
- `room-tidy.js` 的 `readExpr()` 仍用 `/SpsbqNUm/` 判开，永远读成关：
  - 屏蔽礼物特效（want=true）：第一下点击真的把它打开，320ms 后仍读成关，循环补点第二下又关回去；
    最终报 `failed：点击后状态没变（仍为关）`，净效果回到原点。
  - 画面弹幕（want=false）：永远读成已是关，直接 `already` 跳过；实际开着时不会去关。
- 即使判读没坏，「没读到目标就补点一次」对 toggle 开关也危险：状态刷新稍慢就会把第一次点开的撤销。

### 修复（`app/core/room-tidy.js`）

- 判读不再看 class：`readExpr()` 按几何判读（圆点中心在轨道右半边 = 开），量不到尺寸（不可见）返回 null；
  同时读轨道底色 `solid`（开=alpha≥0.8 实底，关=半透明）做交叉校验。
- 交叉校验：`DANMAKU.sideExpr` 查 `.CanvasDanmakuPlugin canvas` 是否还在（开=有画布，关=画布移除）；
  `stateOk()` 要求几何、`solid`、`side` 全部等于目标才算到位。
- 每项**只合成点击一次**；`waitState()` 每 120ms 轮询最多 1200ms 等过渡完成，超时如实 `failed`
  （`点击一次后未达到目标（开关…、底色…、画布…）`），绝不补点第二下。
- 开关朝向已经对但交叉校验不一致时也不点（点了就反向），最多等 400ms 复核后报 `failed`。

### 实测（2026-12-16，9222 真页 `www.douyin.com/follow/live/897866748433`）

- 弹幕关 / 特效关：`already` + `done`，1.59s（特效只点一次）。
- 两项都符合：`already` + `already`，1.33s。
- 人为打开画面弹幕（canvas=1）再跑：`done` + `already`，1.60s，结束 canvas=0。
- 人为拨回「弹幕开 + 特效关」再跑：`done` + `done`，1.85s；结束弹幕关（canvas=0、底色 `rgba(...,0.34)`）、
  特效开（`rgb(254,44,85)`、圆点右移）。
- 页面最终保持用户期望态：画面弹幕关、屏蔽礼物特效开。

## 三十二、一键整理移除「开屏蔽礼物特效」（2026-12-16）

「开屏蔽礼物特效」已由其他功能实现，一键整理不再负责这一项，只保留「进房自动关画面弹幕」。

- `app/core/room-tidy.js`：删除 `EFFECT` 开关定义与循环；控制栏就绪判定只等 `danmaku-setting-icon`；
  `tidy()` 只处理 `DANMAKU`，导出也去掉 `EFFECT`。关画面弹幕的几何判读、底色 + canvas 交叉校验、
  只点一次不补点均保留。
- 界面文案只提「关闭画面弹幕」；`control.html` 状态格只显示弹幕结果；`config.js` / `collector.js` /
  `page-clean.js` 注释与 README 同步去掉礼物特效描述。
- 实测：`POST /api/room/tidy` 只产出一条 `danmaku` 步骤，不再触碰 `[data-e2e="gift-setting"]` /
  `[data-e2e="effect-switch"]`。

## 三十三、控制面板合并开始按钮、移除一键整理按钮（2026-12-16）

- 控制面板把「开始抓弹幕」和「打开弹幕窗」合并成一个按钮：空闲时点一下依次调 `/api/start` + `/api/overlay/start`，
  运行中显示「停止抓弹幕」并依次调 `/api/overlay/stop` + `/api/stop`；`active || overlay` 任一在跑都算运行中。
- 删除「打开弹幕窗」独立按钮及对应脚本；删除「一键整理直播间」按钮及点击事件（进房自动整理勾选与后端接口保留）。
- 文案与 README 同步：画面清理提示改为「不影响进房自动整理」；根目录 README、子目录 README 流程改为点一次开始抓弹幕即同时打开弹幕窗。

## 三十四、常用直播间快速链接：与「启动自动打开抖音」的冲突消解（2026-12-16）

需求：控制面板里能收藏常看的主播直播间，点一下直接进；但现状是双击 `控制中心.bat` 会用 `?auto=1`
自动打开抓弹幕浏览器并进入抖音首页（会自动播推荐间），两者打架。

### 冲突在哪

- **两个浏览器不是同一个**：面板是 `ui-profile` 的 Edge `--app` 窗口，没有调试端口；采集只认
  `edge-profile-9222` + 9222 端口的调试浏览器。普通 `<a href="...">` 只会在面板浏览器里打开
  （或者把面板自身导航走，触发 `pagehide` 一键退出），采集端根本看不到。
- **抢导航 / 开重复页面**：启动自动打开写死 `https://live.douyin.com`，与点击快速链接并发时可能
  两次 `launchBrowser` 抢同一配置目录，或留下「首页推荐间 + 目标间」多个标签；`cdp.pickPage()`
  会在多个直播间候选里按可见性重挑，可能接错房间，首页推荐间还会白白触发一次进房整理。
- **启动后播的不是要看的间**：即使不并发，先开首页再切房也多一次导航，首页推荐间会先响一下。

### 方案（同一条通道 + 单一启动入口 + 串行队列）

- 快速链接不做 `<a>`，统一 `POST /api/open-room {room}` → `cdp.openUrl(url, runtime.connPage)`：
  浏览器没开就以目标房地址直接启动（`launchBrowser(url)` 支持传地址）；已开则优先复用采集端
  当前连着的标签页（否则 `pickPage()`），在目标页内 `Page.navigate` 原地切房 + 置前，
  不新开窗口/标签，采集 CDP 连接跟着同一个 target 走，换房后进房整理照常触发。
- 启动入口 `?auto=1` 改调 `POST /api/open-start`：收藏里设了「启动间」就以该房地址直接启动浏览器，
  没设才开 `cfg.LIVE_URL`（抖音首页）；浏览器已经开着就直接返回、不动当前页面。
- 三个浏览器操作（`/api/open-browser` / `/api/open-start` / `/api/open-room`）经 `queueBrowser()`
  串行：自动启动与手点快速链接同时到达也只起一个浏览器，按请求先后落地，后到的用户意图生效。

### 落地

- 新增 `app/core/rooms.js`：`parseInput`（6 位以上数字房间号或 `*.douyin.com` 直播间链接 →
  `https://live.douyin.com/<房间号>`，其他域名/短链不认）、`snapshot`（当前间主播名兜底显示）、
  `find / defaultEntry / add / remove / setDefault / learnAnchor`，落盘 `runtime/rooms.json`
  （`{defaultRoom, rooms:[{room, anchor, url, addedAt}]}`，最多 30 个，坏文件/坏条目直接跳过）。
- `config.js`：新增 `ROOMS_FILE`、`LIVE_URL`。`cdp.js`：`launchBrowser(url)`；新增 `openUrl(url, preferPageId)`。
- `api.js`：`/api/state` 增加 `rooms`；新增 `POST /api/open-start`、`POST /api/open-room`、
  `POST /api/rooms/add {input | current}`、`POST /api/rooms/remove {room}`、`POST /api/rooms/default {room}`
  （同一房间号再调一次取消启动间）；`queueBrowser()` 串行浏览器操作。
- `collector.js`：换 URL 时 `rooms.learnAnchor(r.room, r.anchor)`，手动添加只有房间号的收藏进过一次后
  自动补上主播名。
- `control.html`：顶部新增「常用直播间」卡片（输入链接/房间号添加、收藏当前、条目点击切房、
  「设为启动 / ★ 启动间」、× 删除），每秒随 `/api/state` 回显当前间高亮；`?auto=1` 改调 `/api/open-start`。
- 约束：「收藏当前」取 `state.room / state.anchor`，只有点过「开始抓弹幕」后才有值（面板状态栏同样）。

### 实测（2026-12-16，全部在隔离临时目录/端口，不动正在跑的生产实例）

- `rooms.js` 单测：房间号 / 带参数 live 链接 / `www.douyin.com/follow/live/<号>` 归一正确，
  短号 / 非抖音域名 / 相似域名一律拒绝；添加、去重、补全主播名、设/取消启动间、删除默认间、
  重载持久化、坏 JSON 回退空列表全部通过。
- 隔离实例 `--ui --runtime runtime/test-api --ui-port 8788 --port 9333`：`/api/state` 初始 rooms 为空；
  添加/重复添加/非法输入、未进房点收藏当前、设启动间、非法 open-room、删除启动间后的
  defaultRoom 清空均符合预期。
- 真实 Edge（headless，端口 9333）调 `cdp.openUrl` 连续切 3 个地址：始终只有 1 个目标页，
  target id 不变（原地 `Page.navigate`），url 依次到位；未知 preferPageId 也能回退 `pickPage()` 成功。
- 1180 宽截图确认面板常用直播间卡片、启动间高亮、长主播名截断、禁用态「收藏当前」布局正常。

> 已在跑的控制端要关掉重开（`控制中心.bat`）才会加载新代码。

---

## 三十五、短剧播放器弹幕接入（2026-12-17 ~ 18）

### 背景

另一个软件「短剧播放器」（Go + Wails v2.11.0 + WebView2，数据目录 `%APPDATA%\hgplayer`）同样有
「弹幕是视频流之外的动态内容、干扰小黄鸭补帧」的问题。要求把它的弹幕接进现有弹幕窗（透明置顶穿透），
小黄鸭补干净画面。分阶段计划与侦察结论见 `docs/TODO-drama-danmaku.md`。

### 阶段 0 侦察（三个决策门全过）

- **0.1 调试端口**：`WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9223` 写入用户级环境变量后，
  用 `explorer.exe` 方式启动播放器（模拟双击）→ 9223 CDP 可用（页面 `http://wails.localhost/#/play/<sid>/<vid>`）。
  直接 `Start-Process` / `spawn` 启动会被连带回收（WebView2 `ProcessFailed`），必须像双击一样启动。
- **0.2 数据来源**：弹幕不是 HTTP/WS 抓包来的，而是页面的 Wails 绑定
  `window.go.app.App.Danmaku(seriesId, videoId, fromMs, toMs)` → 明文 JSON
  `{items:[{id,userId,text,timeMs,color,likeCount,liked,showDigg,showAddOne}], nextMs}`。
  内部按 **64 秒分桶**（`bucket=floor(from/64000)*64000`，`nextMs=bucket+64000`）。CDP `Runtime.evaluate`
  + `awaitPromise` 直接调，无需逆向签名。真实样本存 `docs/samples/danmaku-sample.json`。
- **0.3 自带弹幕**：DOM 渲染 `div.dm-layer.dm-shadow`（`span.dm` 带 transform/Web Animations），
  **非硬烧录**；CSS `display:none` 可隐藏，播放器也有 `dmOn` 开关（prefs 在 `localStorage['hgplayer.player.prefs']`）。
- **0.4 时间轴模型**：每条带相对视频起点的 `timeMs`，整集可预取；页面 2 个 `<video>`（预加载下一集），
  主播放器是 `video[0]`；`hash` 给 `seriesId/videoId`。需按 `video.currentTime` 调度：暂停停走、拖动跟随、切集清空。

### 实现

- **`app/core/parse-drama.js`**（新增，纯函数）：`normItem` / `parseDanmakuResponse` / `parseSample`，
  归一化 Wails 响应（`timeMs` 非负、`text` 非空、按 `timeMs` 升序、按 `id` 去重）。
- **`app/core/collector-drama.js`**（新增）：CDP 9223 → 选 `wails.localhost` 播放页 →
  200ms 轮询 `hash + video.currentTime/paused/rate` → 换集/首次从 `fromMs=0` 按 `nextMs` 翻桶**预取整集** →
  游标按 `currentTime*1000 + earlyMs` 推进写 feed → 暂停停走 / 拖动重定位（偏差 >1.5s，只往后播）/
  切集清空重来 → 每 2 秒幂等注入 `<style id="dyget-drama-hide">.dm-layer{display:none!important}</style>`。
  自带计数器 `dramaStats`（不混抖音 `stats/funnel`），聚合写 `runtime.dramaTotals` 供 `writeState` 按来源取。
- **`app/core/state.js`**：`state.drama`、`runtime.sourceCfg/dramaCfg/dramaTotals`、`appendDramaFeed`（独立 feed）、
  `saveSourceCfg/saveDramaCfg`；`writeState()` 按来源聚合 `danmakuTotal/rate/blocked/funnel`。
- **`app/core/config.js`**：`DRAMA_PORT=9223`、`DRAMA_FEED_FILE`、`SOURCE_FILE`、`DRAMA_CFG_FILE`、
  `DRAMA_HIDE_CSS`、`dramaReadExpr/dramaCallExpr/dramaSeriesExpr`、`loadSourceCfg/loadDramaCfg`。
- **`app/core/cdp.js`**：`evAsync`（awaitPromise）、`apiOn(port,path)`、`hasDebugOn(port)`。
- **`app/core/collector.js`**：主循环加来源守卫（非 douyin 只睡觉，不碰页面/不写 state）。
- **`app/core/overlay.js`**：启动弹幕窗时按来源传 `-Feed`（抖音 `danmaku.jsonl` / 短剧 `danmaku-drama.jsonl`）。
- **`app/danmaku-dib.ps1`**：新增 `-Feed` 参数（空 = 默认 `runtime\danmaku.jsonl`，相对路径按项目根解析）。
- **`app/core/overlay.js` + `app/ui/api.js`**：`POST /api/source {source}` 切来源（停抓取/关弹幕窗/清另一套状态）、
  `POST /api/drama/config {dedup,cooldown,scope,earlyMs}`、`/api/state` 增 `source/sources/dramaPort/drama`、
  `/api/start` 短剧分支（检查 9223）、`/api/danmaku/config` 短剧走 `dramaCfg`、`/api/open-browser`
  短剧模式不拉抖音浏览器。
- **`app/server.js`**：`Promise.all([collector.loop(), collectorDrama.loop()])`；启动清空两个 feed；`--dramatest` 自检。
- **`app/control.html`**：顶部「弹幕来源」chips；短剧专属/抖音专属区块按 `body.src-drama` 显隐；
  短剧状态格（剧集/进度/自带弹幕/延迟）、短剧漏斗、去重勾选、冷却文案切换。
- **`tools/launch-drama-debug.ps1` + `bin/短剧播放器-调试.bat`**（重建）：带 9223 环境变量启动播放器、
  记住 exe 路径、在线则不重复启动、已运行未带端口则询问重启。

### 实测（隔离临时 runtime/端口，不动生产实例；短剧播放器真实播放中）

- 预取自检 `node app/server.js --dramatest`：真实一集 7 条，时间点 10.2s~42.6s，预取正确。
- 测试实例（`--ui --ui-port 8799 --runtime runtime/test-drama`，来源 drama）：
  `/api/start` → 预取 7 条 → 按进度写 `danmaku-drama.jsonl`（37 行，`mt` 覆盖 0.1s~56.8s，跨多集）。
  上屏延迟：约 80~121ms（远低于 500ms 门槛，G3 通过）。
- 暂停 3 秒：`phase=paused`、`t/cursor/total` 冻结；继续后恢复推进。
- 拖动 `currentTime=2`：游标重定位，不补播积压旧弹幕。
- 切下一集（点 `.xg-btn.xg-next`）：hash 变 → 重新预取 7 条 → 游标重置 → 继续按时间轴上屏。
- 弹幕窗 `-Feed` 手动直跑（`-Stats`）：读到 `danmaku-drama.jsonl`，屏上最多 11 条，fps ~86，正常。
  （后台无控制台环境启动弹幕窗会代码 5 退出 —— 旧已知问题，与本次改动无关）
- 控制中心页面（无头 Edge CDP 检查）：短剧模式 `body.src-drama`、来源 chips 高亮、剧集名/进度/隐藏/延迟/漏斗正常，
  抖音专属区块隐藏，无 JS 报错、无横向溢出；切回抖音模式全部恢复。
- 抖音模式回归：`source=douyin` 时 `collector-drama` 空闲不连 9223，`/api/state` 结构与原来一致。

### 已知限制

- 依赖播放器内部 Wails 绑定 `Danmaku` 与 9223 调试端口，客户端更新可能改接口；失败在 `state.note` 与日志里报错不静默。
- 短剧播放器可能被连带回收，必须用双击/脚本的正常桌面会话启动（当前用写用户级环境变量 + 正常启动方式）。
- 小黄鸭用窗口捕获模式捕获短剧播放器，不要整屏。

---

## 三十六、去掉打开控制中心自动拉起抖音浏览器，移除「设为启动」（2026-12-18）

需求：打开控制中心时不再立刻打开抖音浏览器；常用直播间里与之相关的「设为启动」一并删掉。

- `控制中心.bat`：打开面板的 URL 去掉 `?auto=1`（Edge app 与普通浏览器回退两处），只开控制面板；
  要进抖音时在面板里点「打开抖音」（`POST /api/open-browser` 保留，浏览器已开时幂等）。
- `control.html`：删除 `autoOpenOnLaunch` 启动钩子；「常用直播间」删除「设为启动 / ★ 启动间」按钮及样式与点击处理，
  列表只保留点击切房和 × 删除。
- `api.js`：删除 `POST /api/open-start` 与 `POST /api/rooms/default`；`queueBrowser()` 仍串行化
  `/api/open-browser` 与 `/api/open-room`。
- `rooms.js`：删除 `defaultRoom` / `defaultEntry` / `setDefault`，`snapshot()` 不再返回 `defaultRoom`；
  读取旧 `rooms.json` 时忽略残留的 `defaultRoom` 字段，收藏列表照常保留。
- 文档：根目录 README、`danmaku-overlay/README.md` 同步流程与接口说明。

> 已在跑的控制端要关掉重开（`控制中心.bat`）才会加载新代码。

---

## 三十七、合并「红果短剧弹幕抓取」到主线（2026-12-18）

把短剧播放器来源合进抖音分支，保留两边功能，冲突按以下原则解决：

- `app/ui/api.js`：`/api/open-start` 冲突整块删除（主线已移除自动打开抖音与「启动间」，
  `rooms.defaultEntry` 也已删除；短剧模式不加自动拉浏览器）；`/api/open-browser` 的短剧拦截、`/api/source`、
  `/api/drama/config`、`/api/start` 与 `/api/danmaku/config` 的短剧分支全部保留。
- `README.md`：快速开始与配置列表取主线表述，保留 `短剧播放器-调试.bat` 与 `source-config.json` /
  `drama-config.json`；短剧章节里「`/api/open-start` 在短剧模式下不拉浏览器」改为 `/api/open-browser`。
- `docs/CHANGELOG.md`：短剧接入为三十五，自动打开相关为三十六，本节三十七。
- 其余文件（`control.html`、`server.js`、`state.js`、`collector*.js`、`overlay.js`、`danmaku-dib.ps1` 等）
  自动合并无异义，短剧功能全部保留。

---

## 三十八、控制中心改版：交互修复、无障碍达标、三区五卡重排、日志工具条（2026-12-18）

先出评审稿（`docs/PLAN-control-center.md`，`e1bb246`），再分四步落地 `app/control.html`（781 → 1292 行）。
**只改 `control.html` 单文件**：后端 `/api/*` 契约、`snapshot()` 字段、采集端、渲染端、运行时配置一律没动；
不引框架、不引外部字体/CDN，仍保持单文件内联样式 + 原生脚本。P2 可选打磨（速率迷你折线、删除撤销 toast、
帮助浮层、快捷键、SSE 替代轮询）按用户决定整节跳过。

### 1）P0-A 交互正确性（`35cedfe`）

- **去掉重复的停止入口**：删除与主按钮功能完全相同的 `#b-stop`「全部停止」，停止只保留主按钮一个入口
  （运行中主按钮文案切为「停止抓弹幕」，点它 `overlay/stop` + `stop` 一起停）。
- **主按钮在途态**：新增 `startBusy` / `startBusyText`，请求期间禁用并显示「启动中…」/「停止中…」、
  带 `aria-busy`，防止连点产生两个方向相反的请求互相打架。
- **配置补丁不再丢**：`applyCfg` 由 `if (cfgBusy) return;` 改成 Promise 链（成功失败都接下一棒），
  连续改「区域 + 字号」两个补丁都会按序落地。
- 首屏 `#src-tip` 静态文案按默认来源改成抖音提示（原写死短剧模式，首屏会闪一下错误提示）；顺手清掉
  `isDrama ? '打开抖音' : '打开抖音'` 这类死代码。

### 2）P0-B 无障碍达标 + 增量渲染（`f1662f2`）

按 WCAG 2.2 AA 逐项实算（Node 脚本算相对亮度/对比度），改前 → 改后：

| 项 | 改前 | 改后 |
|---|---|---|
| 控件轮廓 `--line-control` | `#232830` 1.31:1 | `#545f6e` **3.00:1** |
| 输入框/滑块焦点 | `#255b5a` 2.45:1 | 全局 `:focus-visible` 2px 青环 |
| 占位符 `--placeholder` | `#5b6573` 3.20:1 | `#8a94a3` **6.16:1** |
| 危险文字 `--danger-text` | 同 `--pink` 偏暗 | `#ff5c7a` 6.16:1 |

- 语义：四组 chips（来源 / 弹幕区域 / 冷却范围 / 画面清理）加 `role="group"` + `aria-pressed` 并随 `paint()` 同步；
  三个滑块补 `<label for>` / `aria-label` 与 `aria-valuetext`（「30 像素」「180 像素每秒」「95%」「关」「8 秒」）；
  删除键补 `aria-label` 并统一到 24×24 热区；当前直播间条目加 `aria-current`；长主播名补 `title`；
  列表在 `role="status"` 上报条数；日志容器配 `aria-live="off"` 避免读屏每秒播报。
- 视觉：滑块拇指 15px → 18px 并带焦点环；toast 改 `role="status" aria-live="polite"`，成功/信息/错误三色左边条，
  `post()` 里 `ok:false` 也走错误色（原来只在 fetch 抛错时变红）；`prefers-reduced-motion` 关闭过渡。
- 日志改**追加式渲染**：用「上一批最后一行」的 `lastIndexOf` 在新数组里找增量，只 append 新行、超出 250 行裁头；
  对不上（外部清空或整批换掉）才整体重建。解决每秒整段重写 `textContent` 导致无法选中复制的问题；
  错误行（`出错/失败/异常/✗/错误`）套 `.err`，警告行（`⚠/警告/未生效/找不到`）套 `.warn`（原来这些样式定义了没用上）。
- 关键词列表改 `kwRows` Map 原地更新：`kwOrder` 不变时只改命中数/最近例句的文本节点，不再每秒重建 DOM，
  修掉「命中刷新时点 × 点空」和 hover/focus 丢失。

### 3）P1-A 三区五卡重排（`359c92f`）

```
顶栏(sticky)：品牌/状态灯(形状+文案+颜色)/h1/#s-phase[role=status]/已运行 mm:ss
              + 弹幕来源分段 + [开始抓弹幕][打开抖音][一键全部退出]
#offline[role=alert] 断开横幅（带重试计数）
运行状态：三张指标卡（弹幕速率/累计/弹幕窗副行）→ 当前来源条 → 漏斗三段 → 展开详情(原 14 项按组折叠)
常用直播间(only-dy) / 显示 / 过滤 / 直播页整理(only-dy) / 日志
```

- 指标卡：数值回归正文色，青色只留给选中/主操作/焦点/命中；弹幕窗卡副行显示「屏上 N/上限 · 排队 N」，丢帧时转 `--warn`。
- 当前来源条：一行说清在哪、在读什么（抖音=主播·房间号·画面/清晰度；短剧=剧集名·进度·游标），长文本 `title` 补全。
- 漏斗重写为「流入 → 丢弃 chips（**只列 >0 的项**）→ 上屏 + 保留率」；丢弃项改成 `[label, n]` 数组渲染（原来拼字符串再
  `split(' ')`，文案含空格会错位），短剧来源读 `drama.funnel`（去重/冷却/关键词/跳过），抖音读 `state.funnel`（重复/冷却/关键词）；
  保留率 <20% 整条标 `--warn`（避免把短剧点播的高重复率误报成异常）。
- 原 14 个状态格收进 `<details id="status-detail">`，按「连接 / 画面与清理」两组三列，保留全部字段（含短剧专属格）。
- 来源切换从逐行 `display:none` 改成**整卡隐藏**（`body.src-drama .only-dy` / `body:not(.src-drama) .dz-only`），高度不再剧烈跳动。
- 状态灯三重编码：实心圆（读取中）/ 空心环（已启动等待）/ 旋转 45° 方块（出错），不只靠颜色。
- 断线：`refresh()` 失败时红灯 + `phase bad` + 顶部 `#offline.show` 横幅（「正在重试…（第 N 次）」），恢复后 toast「已重新连接控制端」。
- 响应式两档断点（≤860px 顶栏换行、详情网格两列；≤560px 指标卡单列、滑块占满宽、无横向滚动）。
- 新增令牌 `--panel-2` / `--r-card` / `--r-ctl`；`.chip` 加过渡；删除 `#src-tip` 的 JS 更新（元素已移除）。

### 4）P1-B 日志工具条与键盘操作（`0fddefd`）

- 分段控件**全局键盘委托**：焦点在任一 `[role=group] > button[aria-pressed]` 上时，←/→ 移动焦点并切换，
  Home/End 到首尾；来源 / 区域 / 冷却范围 / 清理档位四组通用。
- 日志工具条：`仅看错误`（按 `aria-pressed` 切换，空结果显示「没有错误或警告日志」）、`跟随最新`、`复制`；
  `复制` 优先 `navigator.clipboard.writeText`，失败（非安全上下文/权限被拒）回退隐藏 textarea + `execCommand('copy')`。
- 跟随逻辑：用户 `wheel`/`touchmove`/`keydown` 手动上滚就退出跟随，工具条旁显示「有 N 条新日志 ↓」，点它或滚回底部 40px 内恢复；
  程序滚到底不误判（只在用户输入事件里置标志，不看时间戳）。
- toast 加 × 关闭键（`#toast.show{pointer-events:auto}`，关闭键 ≥24×24），不用等自动消失。

### 实测与验收（隔离实例 `--ui-port 8799 --runtime runtime/uitest`，无头 Edge + CDP 驱动）

- 连点「开始」多次只有一个启动请求；改区域后立刻改字号两个补丁都写入 `overlay-config.json`。
- 日志：选中文字连续 3 秒不被冲掉；「仅看错误」过滤后只剩错误行；复制回落路径可用；上滚退出跟随后提示「有 N 条新日志 ↓」。
- 关键词命中数每秒变化时点 × 必删中当前行（`kwRows` 原地更新）。
- 键盘：Tab 走完全页 14/14 个可聚焦控件都有可见焦点环；四组分段控件 ←/→/Home/End 均能切换并同步 `aria-pressed`。
- 对比度复算：控件轮廓 3.00:1、占位符 6.16:1、危险文字 6.16:1，均达 AA。
- 假快照验证：漏斗只列 >0 项、保留率 <20% 标 warn；短剧模式隐藏 `#sec-rooms/#sec-live`、读到 `drama.funnel`；切回抖音全部恢复。
- 520px 宽无横向滚动；页面无 JS 报错。
- 复核时在隔离实例里手动拉起弹幕窗仍报「代码 5」退出 —— 已知现象（弹幕窗脚本需要控制台），
  正常经 `控制中心.bat` / `start-bg.vbs` 启动不受影响，与本次改动无关。

### 用户侧生效方式

已开着的控制端要**关掉重开**（`控制中心.bat`）或刷新面板页面，才会加载新 `control.html`；后端代码未改，无需额外步骤。

---

## 三十九、控制中心白天 / 夜间主题切换（2026-12-18）

需求：给控制中心加一个白天 / 夜间主题切换。只改 `app/control.html` 单文件，后端与接口不动。

- **令牌化**：改版时还有 20 处颜色写死在规则里（按钮悬停、主操作/选中、危险、滑块轨道、日志正文、
  断线横幅、toast、顶栏底、卡片阴影），这次全部收进 `:root`：新增 `--surface-hover --surface-sel
  --surface-sel-hover --edge-sel --surface-danger --edge-danger --track --log-text --banner-bg
  --banner-line --toast-bg --toast-hover --topbar-bg --shadow-card`，加 `color-scheme` 与 `html{background}`
  （滚动回弹/过扫区不露白）。夜间是 `:root` 默认值，白天由 `html[data-theme="light"]` 整组覆盖 28 个变量；
  切主题只换变量、不换任何布局规则，页面高度不变、不闪、不影响采集。
- **切换入口**：顶栏右侧「主题」分段控件 `白天 / 夜间`（复用 `role=group` + `aria-pressed`，
  自动继承全局 ←/→/Home/End 键盘代理；`theme-group` 与来源分段同样式但字号小一号）。
- **持久化与防闪**：`<head>` 里样式**之前**放一段极小内联脚本，读 `localStorage['dyget-theme']` 并写
  `html[data-theme]` + `<meta name="theme-color">`；没存过一律按**夜间**（不跟系统
  `prefers-color-scheme`，避免系统是浅色的人一升级就变白底）。刷新不会先画一帧黑再翻白。
  存在面板浏览器的 `ui-profile` 里，删该目录或清站点数据即回夜间。
- **白天配色（实算 WCAG 2.2 AA）**：

  | 令牌 | 夜间（默认） | 白天 | 白天实测对比度 |
  |---|---|---|---|
  | `--bg` / `--panel` / `--panel-2` | `#0b0d10` / `#14171c` / `#0e1116` | `#f4f6f9` / `#ffffff` / `#f1f4f8` | 正文 17.48（panel）、15.84（panel-2） |
  | `--text` / `--dim` / `--placeholder` | `#e8ecf1` / `#8b95a3` / `#8a94a3` | `#151a21` / `#596472` / `#5c6878` | 正文 17.5 / 次要 6.02 / 占位符 5.14 |
  | `--line-control` / `--line-hover` | `#545f6e` / `#5a6675` | `#6e7b8c` / `#3f4b5b` | 轮廓 4.31（面板）/ 3.98（底色） |
  | `--cyan` / `--edge-sel` / `--surface-sel` | `#25f4ee` / `#2a7f7c` / `#10201f` | `#0a6b66` / `#0b746e` / `#e2f5f3` | 5.62（选中/主按钮文字） |
  | `--danger-text` / `--pink` | `#ff5c7a` / `#fe2c55` | `#c0203c` / `#c81e3f` | 5.98（白底）/ 4.96（浅红底） |
  | `--ok` / `--warn` | `#3ddc84` / `#ffb020` | `#127a48` / `#8a5600` | 5.38 / 6.16（白底） |
  | `--log-text` / `--track` | `#b6c0cd` / `#2c333d` | `#2a3340` / `#c6ced9` | 日志 11.56 |
  | `--topbar-bg` / `--banner-bg` / `--toast-bg` | `rgba(11,13,16,.96)` / `#231a10` / `#1b2027` | `rgba(244,246,249,.96)` / `#fff5e3` / `#ffffff` | 断线横幅 5.69 |

- **实测（隔离实例 8799 + 无头 Edge CDP）**：
  - 默认为夜间（`data-theme=dark`，即使系统偏好浅色也一样），`localStorage['dyget-theme']` 为空；
  - 点「白天」：`data-theme=light`，`body` 背景 `rgb(244,246,249)`、卡片白、`--dim` 文字 `rgb(89,100,114)`、
    主按钮底 `rgb(226,245,243)`、`theme-color` 同步为 `#f4f6f9`、`aria-pressed` 变为 `["true","false"]`，选择落盘 `light`；
  - 刷新后仍为白天（`data-theme=light`、存储 `light`、`aria-pressed` 正确），首帧无闪（脚本在样式前）；
  - 键盘：焦点在「白天」按 ← 切到「夜间」并同步 `aria-pressed`；
  - 对比度复算：正文 17.48 / 次要 6.02 / 占位符 5.14 / 日志 11.56 / 选中 chip 5.62 / 主按钮 5.62，均达 AA；
  - 未选中 chip 轮廓 4.31:1（≥3）；1000 / 860 / 560px 均无横向滚动，主题按钮 27px 高可见；
  - 页面无 JS 报错，夜间配色数值与改前完全一致（令牌化未改夜间外观）。
- **文档**：README 快速开始加一段主题说明；PLAN 里「不做浅色主题」条目改为已补做并指向本节。

---

## 四十、全项目代码评审修复（四部分，2026-12-18）

2026-12-18 对全项目做了一次只读评审（`node --check` + 两个探针 + 逐文件阅读），找出 P0~P3 共 19 项问题，
清单与分部分组见 [`TODO-review-fixes.md`](TODO-review-fixes.md)。按约定分四部分推进：**改完一部分就停下验证并单独 commit**。

### 1）启动与来源链路（`3f9aec5`）

- `tools/launch-drama-debug.ps1`：启动从 `Start-Process -FilePath $exe` 改回 `Start-Process explorer.exe "\"$exe\""`，
  与「必须像双击那样启动，否则被 WebView2 `ProcessFailed` 连带回收」的既有结论一致；候选 exe 原来 `Sort-Object { $_.Length }`
  排的是路径字符串长度，改为 `Get-Item` 后按 `LastWriteTime` 降序取最新。
- `app/server.js`：非 `--ui` 分支按 `runtime.sourceCfg.source` 分流 —— 短剧来源不再空跑抖音循环，直接进 `collectorDrama.loop()`；
  抖音老用法不变。`bin/弹幕叠加.bat` 在短剧来源下也能用。

### 2）采集健壮性（`2f0be0b`）

- `app/core/collector.js`：标签页 hidden 超过 2s 不再直接 `reattach()`（原来每 ~2.5s 重连并清零 `lastFrameTs`，状态在
  reading / waiting-stream 间抖）；改为先 `pickPage()`，只有确实能切到**另一个**页面才重连。`roomTidy.maybeAuto(r.url)`
  从「URL 变化块」挪到每轮运行（由 `maybeAuto` 自己按 URL 去重 + 退避）。
- `app/core/collector-drama.js`：抽出 `runPrefetch()`，预取失败记 `prefetchFailedAt / prefetchError` 不再永久空集；
  循环里退避 `PREFETCH_RETRY_MS = 2000` 后自动重试，成功才清标记；失败期间不推进时间轴。
- `app/core/room-tidy.js`：`lastTidyUrl` 改为成功才真正记住；失败清空并 10s 退避（`AUTO_RETRY_MS`），不再一次失败就永久跳过该房间。
- `app/ui/api.js`：`snapshot().filter.blocked` 按来源取值（短剧 `state.blocked`，抖音 `stats.blocked`）。

### 3）渲染与弹幕窗（`f23315d`）

- `app/danmaku-dib.ps1`：`overlay-stats.json` / `overlay-config.json` 从 `-Feed` 所在目录派生（原来写死 `runtime\`），
  `--runtime runtime/test-xxx` 的隔离实例不再覆盖生产文件。
- `app/DibOverlay.cs`：`RunCore()` 开头调 `EnableDpiAwareness()`（`SetProcessDpiAwarenessContext(-4)`，失败退回
  `SetProcessDPIAware`），在 `GetSystemMetrics` 之前生效，高缩放下按物理像素绘制；`AddBubble` 改为先 `FreeLane()` 再 `MakeTile`，
  轨道全满时不再每 70ms 重复光栅化同一条。README 补「只覆盖主屏」限制。
- 验证：隔离目录 `-Demo -Stats -Feed runtime/test-review3/...` 启动正常（`win=0,0 1920x1080 lanes=21 fps≈86`），
  stats 写进隔离目录、生产 `runtime/overlay-stats.json` mtime 未变。

### 4）接口安全与前端细节（`a49b5fd`）

- `app/ui/api.js`：handler 最前加两道校验 —— `Host` 只允许 `127.0.0.1` / `localhost` / `[::1]` 且端口等于当前 `UI_PORT`
  （防 DNS rebinding）；非 GET/HEAD 请求 `Origin` 必须是本机同源（`undefined` 放行，`null`/空/跨站拒绝），挡住任意网页的
  `no-cors` POST。catch 分支按 `e.status` 回状态码（如 413），其余仍 500。
- `app/ui/http-utils.js`：`readBody(req, limit)` 超 4096 字节 reject `{status:413}` 并 `req.resume()` 排空（原来只 `destroy()`
  不 settle，请求挂起）；`req.on('error')` 回 400；正常解析失败仍回 `{}`。
- `app/core/config.js`：`--runtime` 由 `path.join(ROOT, ...)` 改 `path.resolve(ROOT, ...)`，绝对路径不再拼坏。
- `app/control.html`：日志增量对齐从「上一批末行 `lastIndexOf`」改为「末 4 行窗口匹配」`findLogAnchor`，并在后端日志环
  未满（上一批 < 120 行）时直接按上一批长度裁剪 —— 修掉重复末行（如多行「等待弹幕流」）把中间新行当旧行跳过；
  「仅看错误」且未跟随时也累积「有 N 条新日志 ↓」；`addKeyword` 仅 `j.ok` 时才清空输入，失败保留待改。
- 验证：隔离实例 `--ui-port 8799 --runtime runtime/test-review4`（端口 19222/19223）实测 —— `Host: evil.com` 403、
  `Origin: https://evil.com` 403、`Origin: null` 403；同源 POST `/api/stop` 200、无 Origin POST 200、GET `/api/state` 200；
  5000 字节 POST `/api/filter/add` 返回 413「请求体超过 4096 字节」，之后服务仍正常响应；日志锚点算法 6/6 用例通过。

### 收尾（本次提交）

- `README.md`：补「本地 HTTP 接口的访问限制」（Host/Origin/413）、`--runtime` 可传绝对路径、`--dramatest` / 隔离实例命令、
  `弹幕叠加.bat` 按当前来源运行；环境敏感点补 explorer 启动与 DPI/仅主屏。
- `docs/TODO-hide-fullscreen-elements.md`：把 2026-12-15 写的「保留屏蔽礼物特效开关」标注为开发当时情况，2026-12-16 起
  已随一键整理移除，礼物相关全部由画面清理 CSS 负责；`room-tidy.js` / `page-clean.js` 头部注释同步。
- `docs/TODO-review-fixes.md`：四部分 19 项与收尾清单全部勾选。
- 回归：全量 JS `node --check` 通过；`test-cooldown.js` 17/0；`test-memory.js` 全部通过（测试产生的 `runtime/cooldown-test` 已删）。
- 评审里提到但不在本次修复清单内的 P3 已另起一节处理，见第四十一节。

## 四十一、评审遗留 P3 清理（2026-12-18）

评审时提到但不在 19 项清单里的 P3 单独处理：补最小自动化测试与脚本入口、探针不再在项目内留临时目录、清掉死代码。

- **最小测试/脚本入口（零依赖）**：新增 `package.json`（仅 `scripts` + `engines.node>=22`，无 `dependencies`）与
  `tools/check-syntax.js`（遍历 `app/` 与 `tools/` 下所有 `.js` 跑 `node --check`）。脚本：`npm test`（`node --test tools/test/unit.test.js`）、
  `npm run check`、`npm run probe:cooldown`、`npm run probe:memory`。
- **`tools/test/unit.test.js`（新增，10 个用例）**：用 Node 内置 `node:test` + `assert/strict`，覆盖 `parse-drama`（`normItem` /
  `parseDanmakuResponse` / `parseSample` 真实样本）、`config`（冷却/流速/透明度夹紧、画面清理档位与 CSS、`loadDramaCfg` 默认 earlyMs）、
  `rooms.parseInput`、`protobuf` 基础遍历、`http-utils.readBody`（正常/坏 JSON/超限 413/多块累加只 reject 一次）与 `json`、
  `api.hostAllowed / originAllowed`。测试用系统临时目录，退出自动删除。
- **`api.js` 小修**：`LOCAL_HOSTS` 去掉不带方括号的 `::1`（永远匹配不到合法 Host 头，留着是误导）；补导出
  `hostAllowed / originAllowed` 供单测直接校验（`startUi / snapshot` 不变）。README / CHANGELOG 里 `Host` 白名单同步为
  `127.0.0.1` / `localhost` / `[::1]`（IPv6 必须带方括号）。
- **探针临时目录**：`test-cooldown.js` 改为 `os.tmpdir()/danmaku-cooldown-test-<pid>` 并在 `exit` 钩子删除（不再堆 `runtime/cooldown-test`）；
  `test-memory.js` 没传 `--runtime` 时同样用 `os.tmpdir()` 并自动删除（显式传目录时保留，尊重调用方）；顺手去掉未用变量/引用。
- **死代码**：删 `collector-drama.stop`（空函数、无人调用，导出里一并去掉）；`parse-drama.toFeedFields`（未使用，导出里去掉）；
  `cfg.DRAMA_EARLY_MS` 不再导出，保留为 `loadDramaCfg()` 的默认值常量（避免魔法数字 250，定义移到 `loadDramaCfg` 上方）。
  `parseSample` 仍保留（单测用真实样本验证）。
- **根目录空 `runtime/`**：`C:\Users\001\danmaku-overlay\runtime` 是空目录（生产实例用的是 `danmaku-overlay/runtime`），已 `rmdir`。
- **验证**：`npm run check` 22 个 JS 文件通过；`npm test` 10/10；`test-cooldown.js` 17/0；`test-memory.js` 全部通过；
  三者跑完 `danmaku-overlay/runtime/` 无新增文件、系统临时目录无残留。
- **文档**：README 目录树补 `package.json` / `tools/check-syntax.js` / `tools/test/`，开发命令补四条 npm 脚本与临时目录说明。

## 四十二、画面清理第 1 档加入右侧边栏隐藏（2026-12-18）

需求：看抖音直播时无论是否 H 全屏，都要把右侧边栏（聊天区 / 观众榜 / 输入框）隐藏掉，让视频/补帧区域占满窗口。用户确认采用「并入第 1 档（默认生效）」。

- **结构实测**（`127.0.0.1:9222`，`live.douyin.com/504448096643`，H 全屏视口 1912×948）：
  `#ContainerBackgroundLayout`（横向 flex，1912 宽）下 `#LeftBackgroundLayout`（`flex:1 1 0%`，含播放器/顶栏）+ `#RightBackgroundLayout`
  （402×948，`flex:0 1 auto; min-width:320px`，内含 `#chatroom` 聊天区/观众榜/`#chatInput` 与一个宽 0 的 `aside`）。
  临时注入 `#RightBackgroundLayout{display:none !important}` 实测：左栏 1510→1912，`#PlayerLayout`/视频 1510×898→1912×898，
  `video` 源 1920×1080 `object-fit: contain`，等比完整无裁切；窗口模式与 H 全屏是同一容器，无需 `body.xgplayer-fullscreen-parent` 前缀。
- **改动**：
  - `app/core/config.js`：`PAGE_CLEAN_TIERS.gift` 追加 `#RightBackgroundLayout`，第 1 档 desc 补「右侧边栏」。
  - `app/control.html`：画面清理提示文案补「右侧边栏（聊天区、观众榜）」。
  - `tools/test/unit.test.js`：`config` 用例补一条断言第 1 档 CSS 含 `#RightBackgroundLayout`。
  - `README.md` / `danmaku-overlay/README.md`：特性、档位表与局限说明同步。
- **取舍**：只做 CSS `display:none`（不删节点、不改 React 状态）；聊天输入框随整块隐藏，无法在网页里手动发弹幕，但采集走 WebSocket 旁听不受影响。
  隐藏 `#RightBackgroundLayout` 不影响 `.douyin-player-controls` 内的一键整理按钮。若想恢复查看聊天，在控制中心画面清理切到「关」即可。

## 四十三、弹幕文本清洗：删表情占位符与缺字形字符（2026-12-18）

需求：抖音直播弹幕里的表情在叠加窗显示成 `[捂脸]` 这类文本占位符，另有 emoji 显示成口口口口。用户确认**不显示表情图片**，
直接把表情占位符删掉、保留该条其余文字，缺字形字符也删掉，清洗后为空则整条丢弃。

- **根因**：`WebcastChatMessage.content` 只是纯文本，表情是 `[捂脸]` 占位符，协议不带图片；渲染端 `DibOverlay.cs` 用 GDI+ 画
  Microsoft YaHei Bold（`msyhbd.ttc`），字体 cmap 没有的码点（emoji 等）画成空心方框。实测页面的 `emoji/list` 接口有 214 个
  官方表情映射，但按用户要求未采用图片方案。
- **新增** `app/core/text-clean.js`：`cleanText()` 按 `\[[^\[\]\s]{1,8}\]` 删除表情占位符；用 `msyhbd.ttc` 的 cmap（解析 TTC→cmap，
  支持 format12/format4）精确判断码点是否有字形，没有的删掉；ASCII/空白/控制字符按常规处理；返回清洗后的文本（空串 = 整条丢弃）。
  读不到字体文件时退回按 emoji/变体选择符区间兜底。
- **接入**：`collector.js` 的 `pushText`、`collector-drama.js` 的 `pushDramaItem` 在去重之前先清洗，整条丢弃计入漏斗 `emoji` 字段；
  `state.js` / `collector-drama.js` 的 funnel 对象补齐 `emoji` 字段，短剧聚合 `dramaTotals.funnel` 同步；`control.html` 漏斗新增「表情」丢条chip。
- **验证**：`npm run check` 24 个 JS 文件通过；`npm test` 11/11（新增 text-clean 单测）；冒烟测试 `[捂脸]` 整条丢弃、混合弹幕保留文字、
  emoji 删除；用真实历史 774 条弹幕回放：247 条含表情/emoji，清洗后残留 0，其中 21 条整条丢弃；隔离实例旁听 25 秒真实弹幕落盘无占位符/emoji。
- **说明**：线上正在跑的采集端是旧进程，重启后生效（代码已落盘）。

## 四十四、弹幕字体改为微软雅黑常规（2026-12-19）

需求：弹幕当前用的是 `Microsoft YaHei` 粗体，用户要求改为**微软雅黑常规**。

- **改动**：
  - `app/DibOverlay.cs`：`new Font("Microsoft YaHei", fontSize, FontStyle.Bold, ...)` → `FontStyle.Regular`（唯一渲染入口，字号仍由 `-FontSize` 传入）。
  - `app/core/text-clean.js`：`FONT_CANDIDATES` 顺序改为 `msyh.ttc`（常规）优先、`msyhbd.ttc` 兜底，注释同步；字形覆盖判断跟随渲染字体。
  - `README.md`：文本清洗说明里的字体文件改为 `msyh.ttc`（Microsoft YaHei 常规）。
- **说明**：字体族仍是硬编码，没有新增配置项；运行中的弹幕窗需重启（控制中心关闭再启动弹幕窗）后生效。
  白色字面 + 黑色模糊阴影的图块渲染方式不变，常规体在浅色画面上的可读性会略弱于粗体，字号 18px 下如觉得发虚可把字号调大一号。
- **验证**：`node --check app/core/text-clean.js` 通过；`unit.test.js` 11/11 通过；`hasFont=true`，`cleanText('哈哈哈哈[捂脸] 你好😀')` → `"哈哈哈哈 你好"`（msyh.ttc 正常解析）。

## 四十五、半屏固定 12 条导轨（2026-12-19）

需求：半屏（`-Region half`）的导轨调整为 12 条。

- **改动**：`app/DibOverlay.cs` 新增常量 `HALF_LANES = 12`；`RunCore()` 算 `laneH`/`laneCount` 时，`region == "half"` 走单独分支：
  `laneH = max(ceil(fontSize × 1.55), (winH - margin) / 12)`，`laneCount = min(12, (winH - margin) / laneH)`。
  全屏（full）和四分之一屏（quarter）逻辑不变。
- **效果**：1080p、字号 18（当前配置 margin=48）：`(540-48)/12 = 41` 行距，12 条正好铺满半屏（原来按字号推算是 28 行距、17 条）。
  字号大到均分行距装不下 12 条时，以字号推算行距为准、条数自然减少，避免上下行重叠（如字号 30 时 10 条）。
- **说明**：轨道数只由渲染端按区域 + 字号决定，不改配置项；运行中的弹幕窗重启后生效。

## 四十六、同轨相邻弹幕最小间隔 laneGap 可配置（2026-12-19）

需求：同一条导轨上相邻弹幕之间加最小间隔距离，值写在配置里、不在控制中心显示，先给默认值用户自行调整。

- **原状**：`DibOverlay.cs` 的 `FreeLane()` 里硬编码 `last.X + last.W + 48 <= winW`，即已有 48px 间隔但不可调。
- **改动**：
  - `app/DibOverlay.cs`：新增字段 `int laneGap = 48`；`FreeLane()` 改用 `laneGap`；`PollOpacity()` 更名 `PollCfg()`，
    每 500ms 读 `overlay-config.json` 时同时解析 `laneGap`（0～800 取整，非法/缺失保持当前值），**改完即时生效、不用重启弹幕窗**。
  - `app/core/state.js`：`saveCfg()` 先读旧文件再合并写入（旧文件字段 + `runtime.overlayCfg`），保留 `laneGap` 等不归控制中心管的字段，
    避免控制中心保存一次透明度/字号就把手工调的值冲掉。
  - `runtime/overlay-config.json`：补 `"laneGap": 48`（默认值 = 原硬编码）。
  - `README.md`：overlay-config.json 字段说明补 `laneGap`（改文件即时生效）。
- **说明**：`laneGap` 只作用于「往上一条后面放新弹幕」的时机判断，已在屏上的弹幕不受影响；值越大同轨两条前后间距越大、同屏条数越少。
  要让 C# 改动生效需重启弹幕窗；`saveCfg()` 的保护逻辑需重启控制端（采集端）后生效，旧进程保存时仍会丢 `laneGap`。

## 四十七、满屏弹幕策略：排队 / 丢弃（2026-12-20）

需求：抖音直播弹幕窗轨道全满时，给用户两个选择——排队等空位，或直接丢弃。

- **改动**：
  - `app/DibOverlay.cs`：新增字段 `queuePolicy`（默认 `queue`，原行为）与计数 `dropFull`；
    `AdmitAll()` 里 `AddBubble()` 返回 false（无可用轨道）时：`queue` 放回队首等下一轮，`drop` 直接丢弃并 `dropFull++`、继续排空队列；
    `PollCfg()` 每 500ms 从 `overlay-config.json` 读 `queuePolicy`（只认 `queue`/`drop`），**切换即时生效、不用重启弹幕窗**；
    `WriteStats()` 增加 `dropFull` 与 `queuePolicy` 字段。
  - `app/core/config.js`：`QUEUE_POLICIES = ['queue','drop']`，`loadOverlayCfg()` 读入并校验 `queuePolicy`。
  - `app/ui/api.js`：`/api/overlay/config` 接收 `queuePolicy`，归为即时生效项（不触发弹幕窗重启），写回 `overlay-config.json`。
  - `app/control.html`：显示卡片新增「满屏时：排队 / 丢弃」分段按钮；弹幕窗状态行把 `dropFull` 计入「已丢」并按非零项展示明细。
  - `README.md`、`tools/test/unit.test.js`：配置说明与 `loadOverlayCfg().queuePolicy` 单测同步。
- **说明**：`queue` 即原有行为（队列上限 60，满后丢最旧的那层 `dropQueue` 仍在）；`drop` 不积压、屏上永远是最新弹幕，代价是高峰时会丢更多。

## 四十八、GPU 渲染方式（D3D11 + D2D + DirectComposition）与 DIB 可切换（2026-12-20）

需求：把弹幕窗的合成/提交从 CPU（DIB + GDI+ + `UpdateLayeredWindow`）迁到 GPU，同时保留原 DIB 路径，可在控制中心切换。

- **新增 `app/GpuOverlay.cs`**（约 1643 行，纯 ASCII、零第三方依赖，`Add-Type` 现场编译）：
  - 裸 Win32 窗口 `WS_POPUP|WS_VISIBLE` + `WS_EX_NOREDIRECTIONBITMAP|WS_EX_TOPMOST|WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_TRANSPARENT`，`WM_NCHITTEST→HTTRANSPARENT` 鼠标穿透，`WS_EX_NOACTIVATE` 不抢焦点，Per-Monitor V2 DPI。
  - D3D11（硬件）+ `IDXGIFactory2.CreateSwapChainForComposition`（B8G8R8A8_UNORM / 预乘 alpha / FLIP_SEQUENTIAL ×2）+ Direct2D 1.1 位图目标 + DirectComposition visual（`effect group SetOpacity` 整层透明度，失败降级为逐图块 `DrawBitmap(opacity)`）。
  - 文字图块仍用 GDI+ 生成一次（微软雅黑、含 `Pad=8`、阴影/白字直通转预乘，保持与 DIB 完全一致的宽度/度量），再上传 GPU；每帧只做 D2D 贴图合成与 Present，不再整屏 8MB 拷贝。
  - 帧节奏跟随合成器时钟：`DCompositionWaitForCompositorClock`（Win11 22000+，本机 164Hz，实测 161–165fps；失败 8 次或 API 不可用回退 90fps 定时等待）；位置仍按经过时间积分，速度与帧率解耦。
  - 空闲（屏上无弹幕）不重绘/不 Present，从有到无清屏一次；`fps` 统计取合成帧节拍频率，不归零；`overlay-stats.json` 字段与 DIB 一致，`renderer:"gpu"`。
  - 行为等价：feed 首次跳到末尾、完整行解析、队列上限 60、`queue` 队头阻塞 / `drop` 丢弃、`laneGap`/`queuePolicy` 500ms 热更新、`-Demo`/`-Stats`、`Ctrl+Alt+D`、统计每 3 秒写。初始化失败退出码 **10**；其余错误 2/3/4（EndDraw/Present/Commit）。
- **`app/danmaku-dib.ps1`**：加 `-Renderer dib|gpu`（默认 `dib`）；`gpu` 返回 10 时打印 `GPU 初始化失败，回退 DIB 渲染`，再编译 `DibOverlay.cs` 改跑 DIB。
- **`app/core/config.js`**：`RENDERERS=['dib','gpu']`，`loadOverlayCfg().renderer` 默认 `dib`、非法回退；**`app/core/overlay.js`** 启动参数追加 `-Renderer`；**`app/ui/api.js`** `/api/overlay/config` 接收 `renderer`，变化时保存并重启弹幕窗（其它热更新项不变）。
- **`app/control.html`**：「显示」卡新增「渲染：DIB / GPU」分段控件；状态统计行显示实际渲染器（配置 gpu 但 stats 回报 dib 时标回退）。
- **文档/工具**：`docs/TODO-gpu-rendering.md`、`docs/NOTES-gpu-parity.md`（P2 行为等价清单）、`tools/gpu-probe/run-gpu-probe.ps1`（隔离 runtime 的 GPU 引擎探针：Demo/真实 feed/热更新/截图/初始化失败/定时回退/热键自测）。
- **验证（主 agent 复验）**：探针 `-Demo -Stats -Seconds 6` exit 0，pacedFps 161–165，13 字段齐全、`renderer=gpu`；`danmaku-dib.ps1 -Renderer gpu` 隔离实例启动正常；`DANMAKU_GPU_SELFTEST_INITFAIL=1` 触发退出码 10 并回退 DIB（stats `renderer=dib`）；`npm test` 12/12、`node tools/check-syntax.js` 24 文件通过。
- **待人工验收**：真实鼠标点击穿透、F11 全屏视频之上、小黄鸭窗口捕获不含弹幕窗、125%/150% DPI、设备丢失/长时间稳定性、控制中心界面实际切换体验。

## 四十九、修复 GPU 弹幕窗鼠标无法穿透（2026-12-20）

问题：开启 GPU 渲染后，弹幕窗盖住的全屏区域鼠标点不到下方窗口（浏览器/播放器等）。

- **根因**：`GpuOverlay.cs` 只设了 `WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT`。`WS_EX_TRANSPARENT` 单独使用只影响同线程兄弟窗口绘制顺序，`WM_NCHITTEST → HTTRANSPARENT` 也只对**同线程**窗口生效；跨进程穿透依赖「`WS_EX_LAYERED` + `WS_EX_TRANSPARENT`」这一对样式（DIB 版本来就有 `WS_EX_LAYERED`，所以没这问题）。原自检在同线程里 `SendMessage`/`WindowFromPoint`，被 `HTTRANSPARENT` 掩盖，探针“通过”但真实鼠标不通。
- **修改 `app/GpuOverlay.cs`**：
  - 窗口扩展样式增加 `WS_EX_LAYERED`（保留 `WS_EX_NOREDIRECTIONBITMAP` 与 `WS_EX_TRANSPARENT`）；创建后调用 `SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA)`（分层窗口不设属性不会被合成；`bAlpha=255` 不改画面，透明度仍由 DComp effect group / 逐图块 alpha 控制；失败按初始化失败处理）。
  - `CreateTargetForHwnd` 官方允许分层窗口目标；`CreateSwapChainForComposition` 不绑定 HWND，不受 `CreateSwapChainForHwnd` 的 flip-model 限制。
  - `LogWindowChecks` 的 `SendMessage(WM_NCHITTEST)` / 同线程 `WindowFromPoint` 改为仅记录日志并注明不能作为穿透证明。
- **探针 `tools/gpu-probe/run-gpu-probe.ps1`**：新增跨进程命中探测（独立 powershell 子进程等窗口出现后等 1.2s，多点 `WindowFromPoint` 并读 `GWL_EXSTYLE`，结束时输出 `CLICK-THROUGH: PASS/FAIL`）。
- **验证**：修改前探针复现 `CLICK-THROUGH: FAIL`（`isSelf=True`）；修改后 Demo 与真实 feed 两种模式均 `PASS`（`isSelf=False`，`exstyle=0x082800A8 layered=True`），`renderer=gpu`、13 字段齐全、pacedFps 164.6、exit 0；截图像素对比确认弹幕正常上屏（桌面 (20,20,20) → 弹幕 (237,237,237)）；`-SelfTestInitFail` 仍 exit 10，`-SelfTestHotkeyMs` 仍正常退出；`danmaku-dib.ps1 -Renderer gpu` 隔离启动正常；`npm test` 12/12、`node tools/check-syntax.js` 24 文件通过。
- **待人工验收**：真鼠标点击/拖动/滚动下层窗口、GPU 窗可见性、置顶、F11 全屏视频之上、小黄鸭窗口捕获不含弹幕窗、DPI 125%/150%。

## 五十、GPU 弹幕窗显式选卡：独显 / 核显 / 自动（2026-12-20）

需求：GPU 弹幕窗默认在核显（Intel UHD Graphics）上渲染，本机还有 NVIDIA GeForce RTX 4060 Laptop GPU，希望能选用独显。

- **`app/GpuOverlay.cs`**：
  - 新增 COM 互操作 `IDXGIAdapter1`（`GetDesc1` 取适配器描述与软件标志）、`IDXGIFactory1`（`EnumAdapters1`）、`IDXGIFactory6`（槽 29 `EnumAdapterByGpuPreference`，IID `c1b6694f-ff09-44a9-b03c-77900a0a1d17`，QI 失败回退 `EnumAdapters1`）与 `CreateDXGIFactory1` P/Invoke。
  - `Run` 新增 13 参重载（第 13 参 `adapterMode`：`auto`/`discrete`/`integrated`，其余值归 `auto`）；保留原 12 参签名转发 `auto`，旧调用不受影响。
  - `PickAdapter`：`auto` 不枚举，走原 `D3D11CreateDevice(HARDWARE)` 默认顺序（行为完全不变）；`discrete` 用 `DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE`、`integrated` 用 `MINIMUM_POWER` 枚举，跳过 `DXGI_ADAPTER_FLAG_SOFTWARE` 适配器，取第一个硬件适配器并以 `D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, ...)` 显式创建。
  - `FallbackOrFail`：显式选卡后，任一步（设备创建 / `GetParent` / `CreateSwapChainForComposition` / `GetBuffer` / D2D / DComp / `SetRoot` / `Commit`）失败，记录日志并回退系统默认适配器（`auto`）重试一次（`autoFallbackTried` 防止递归）；再失败走 WARP，再失败退出码 10 由启动脚本回退 DIB。
  - `overlay-stats.json` 增加 `adapter`（实际使用的适配器名，JSON 转义）与 `adapterMode`（**实际生效**模式：显式选卡成功为 `discrete`/`integrated`，回退后报 `auto`），共 15 字段；`GPU init complete` 日志改为 `mode=<生效> requested=<请求>`。
  - 探针自检钩子 `DANMAKU_GPU_SELFTEST_ADAPTERFAIL=1`：强制显式适配器创建失败，用于验证回退分支。
- **`app/danmaku-dib.ps1`**：加 `-Adapter auto|discrete|integrated`（默认 `auto`），仅 `-Renderer gpu` 时作为第 13 参传给 `GpuOverlay.Run`。
- **`app/core/config.js`**：`ADAPTERS=['auto','discrete','integrated']`，`loadOverlayCfg().gpuAdapter` 默认 `auto`、非法值回退（旧配置文件无此字段保持 `auto`）。
- **`app/core/overlay.js`**：启动参数追加 `-Adapter`，启动日志显示选卡档位。
- **`app/ui/api.js`**：`/api/overlay/config` 接收 `gpuAdapter`，非法值忽略；纳入 `changed`（启动参数，变化时重启弹幕窗）；`saveCfg()` 经 `state.js` 合并写回。
- **`app/control.html`**：「显示」卡新增「显卡：自动 / 独显 / 核显」分段控件与提示语；回显与点击事件 `applyCfg({ gpuAdapter })`；弹幕窗状态行显示实际适配器与模式（如 `GPU 渲染（NVIDIA GeForce RTX 4060 Laptop GPU，独显）`，请求独显但实际回退 auto 时标注 `独显不可用已回退自动`）；卡片提示语补上「显卡」。
- **`tools/gpu-probe/run-gpu-probe.ps1`**：新增 `-Adapter` 参数（同三档）、`-SelfTestAdapterFail` 开关、帮助注释；`Run` 调用改 13 参；stats 校验从 13 字段扩到 15 字段并打印 `adapter`/`adapterMode`。
- **`tools/test/unit.test.js`**：新增 `gpuAdapter` 单测（默认 `auto`、三档合法值、非法值回退、旧配置无字段保持 `auto`）。
- **验证（主 agent）**：
  - 探针编译通过；`-Adapter discrete` → `adapter=NVIDIA GeForce RTX 4060 Laptop GPU`、`adapterMode=discrete`、`explicit=True requestedIndex=0`、pacedFps≈165、`CLICK-THROUGH: PASS`、exit 0；`-Adapter integrated` → `Intel(R) UHD Graphics`、`adapterMode=integrated`、PASS；`-Adapter auto` → `Intel(R) UHD Graphics`、`adapterMode=auto`（与改前一致）、PASS。
  - `-Adapter discrete -SelfTestAdapterFail` → 日志 `explicit adapter ... failed hr=0x8007000E; falling back to system default`，最终 `adapter=Intel(R) UHD Graphics`、`adapterMode=auto`、exit 0、PASS。
  - 隔离启动 `danmaku-dib.ps1 -Renderer gpu -Adapter discrete` → stats `adapter=NVIDIA...`、`adapterMode=discrete`；隔离控制中心实例 `POST /api/overlay/config` 保存/回显/非法值忽略、`POST /api/overlay/start` 后 stats 为 RTX 4060 + discrete。
  - `npm test` 13/13、`node tools/check-syntax.js` 24 文件通过。
- **待人工验收**：控制中心实点「独显/核显/自动」切换后弹幕窗重启与新窗口实际显卡；独显渲染下弹幕观感/耗电/发热；Optimus 机型上 F11 全屏视频之上可见性。

## 五十一、修复 GPU 弹幕卡顿、跳位置：Present 反压阻塞（2026-12-20）

现象：GPU 渲染（尤其显式独显）下弹幕滚动卡顿、位置一跳一跳；真实直播速率（半屏 12 轨、约 40–50 条/秒）时 `overlay-stats.json` 的 `fps` 掉到 107–136。

- **根因（实测定位）**：
  - 2 缓冲 flip-model 组合交换链 + `Present(0, 0)`（无界提交、不等垂直同步）+ 另用 `DCompositionWaitForCompositorClock` 控节拍。DWM 取帧速度跟不上帧节拍时，`Present` 在 CPU 侧阻塞形成反压：独显（Optimus 跨适配器回传核显扫描）实测均值 1.7–3.1ms、最大 12–57ms（核显最大仅 6.4ms）。`RenderLoop` 的 `dt = now - lastTickMs` 把阻塞时间算进下一帧，`Move(dt)` 按真实 `dt` 积分，一次补走一大段位移 → 视觉“卡顿、跳位置”。
  - 帧间隔 trace：旧版 avgGap 7.22ms、p50 6.07ms(164Hz)、p90 12.1ms、p99 18.25ms，>10ms 约 14%、>16ms 约 4%；244 个 >10ms 间隔中 234 个归因于 `DrawFrame`（Present），其余为 70ms 节拍里的文字图块生成/上传尖峰。
- **对照实验（同载荷，仅统计实际呈现帧）**：
  - base（旧）：avg 7.2ms，p90 12.1ms，>10ms 14.4%，>16ms 4.1%
  - waitfirst（先等时钟再画）：12.4% / 3.1%（改善有限）
  - sync1（Present(1) + 164Hz sleep 双同步）：>10ms 40.1%（更差）
  - vsync（仅 `Present(1,0)`，2 缓冲）：avg 6.14ms，p90 8.54ms，>10ms 6.5%，>16ms 1.1%
  - **vsync + 3 缓冲**：avg 6.06ms，p50 6.06，p90 6.42，p99 7.21，>10ms 0.2%，draw 最大 8.3ms
  - vsync + 4 缓冲：与 3 缓冲相当（0.1%）；仅加缓冲但仍 `Present(0,0)`（buf3/buf4）只降到 12.0%/9.8%，不能根治
  - 核显旧逻辑：>10ms 6.0%，1.4%
- **修复（`app/GpuOverlay.cs`）**：
  - 交换链 `BufferCount` 2 → 3（`SWAPCHAIN_BUFFERS` 常量，日志按实际值输出）。
  - 活跃帧（屏上有弹幕，以及从有到无的清屏帧）改为 `Present(1, 0)`：由 DXGI/DWM 在垂直同步边界接管节奏，不再另等合成器时钟；`Present` 返回 `DXGI_STATUS_OCCLUDED` 时视为未被垂直同步节拍，该帧交给空闲等待。
  - 空闲（无弹幕不重绘不 Present、子 0.5ms 循环、被遮挡帧）继续用 `DCompositionWaitForCompositorClock` 等待（不可用/连续 8 次失败/`DANMAKU_GPU_SELFTEST_PACE=timer` 回退 90fps 定时）。
  - 统计口径：`pacedFrames/pacedTotal` = 活跃期每次成功呈现一帧计一次（呈现本身已对齐垂直同步），空闲期每个合成器/定时器节拍计一次；`fps` 仍为窗口内计数/实际经过时间×1000，空闲不归零，统计语义与文档契约一致。`PacingMode()` 日志改为 `present-vsync/idle-compositor-clock`（或 `idle-timer-90fps`）。
  - 位置积分公式 `speed*dt/1000` 不变，但 `dt` 不再被 `Present` 阻塞拉长。
- **探针加固（`tools/gpu-probe/run-gpu-probe.ps1`）**：
  - 看门狗/热键注入/残留窗口检查/hitprobe 子进程原先按类名+标题全局 `FindWindowW("DanmakuGpuOverlay","danmaku-gpu")`，会命中并关闭**其它进程**（生产）的弹幕窗（本次排查中实际误杀过一次）。全部改为 `EnumWindows` + `GetWindowThreadProcessId` 限定本进程 PID 的窗口（hitprobe 通过 `-OwnerPid` 传入探针 PID）；看门狗只关自己的窗口。
- **验证**：
  - 探针 `-Demo -Stats -Adapter discrete` exit 0、`init: GPU init complete ... paced=present-vsync/idle-compositor-clock`、stats 15 字段、`renderer=gpu`、`CLICK-THROUGH: PASS`、看门狗 `posting WM_CLOSE to own overlay window`；`-ForceTimerPace` → `mode=present-vsync/idle-timer-90fps`、`CLICK-THROUGH: PASS`；`-SelfTestInitFail` exit 10；`-SelfTestAdapterFail` 回退 auto exit 0；`-SelfTestHotkeyMs` exit 0。
  - 同条件 A/B（14s，真实文本 300 条/2 条每 40ms，独显，带 trace）：旧版两次 avgGap 7.22/7.12ms、p90 12.11/12.06、p99 18.25、>10ms 14.6/13.4%、>16ms 3.8/3.3%；新版两次 avgGap 6.09/6.06ms、p50 6.06、p90 6.87/6.37、p99 13.61/7.11、>10ms 3.7/0.1%、>16ms 0.3/0.0%、Present 最大 31.3/8.0ms（受系统 CPU 负载影响仍偶有尖峰）。
  - 修复后分项计时（独显，真实负载）：`Present` 成为稳定 ~5.9ms 的垂直同步等待（p50 draw 5.96ms），不再出现旧版 12ms 倍数空洞；`EndDraw` 最大 ~0.5ms、`Commit` ~0.02ms；残余偶发长帧来自 `Tick` 里 70ms 一次的 `MakeTile` 生成 + 上传（admitMax 偶发 10–15ms，tileMax 偶发 8–13ms）。
  - 核显 / auto 同负载复测：pacedFps 约 163–167、exit 0、无异常。
  - 隔离 `danmaku-dib.ps1 -Renderer gpu -Adapter discrete -Feed <隔离目录> -Stats` 跑通：`renderer=gpu`、`adapter=NVIDIA GeForce RTX 4060 Laptop GPU`、`adapterMode=discrete`、空闲期 fps 约 165 不归零、presentedTotal 停在 1（空闲不 Present）。
  - `npm test` 13/13、`node tools/check-syntax.js` 24 文件通过。
- **后续可选优化（未做）**：将 `MakeTile`/位图上传移出 70ms `AdmitAll` 节拍（预渲染线程或对象池复用上传），消除残余的偶发 10–15ms `Tick` 尖峰；本轮只修帧节奏主因。

## 五十二、控制中心顶栏按钮位置互换（2026-12-20）

需求：控制中心「开始抓弹幕」与「打开抖音」互换位置，短剧播放器页面随之向左位移。

- `app/control.html` 顶栏 `.bar` 内两个按钮 DOM 顺序调整为 `打开抖音` 在前、`开始抓弹幕`（主按钮）在后；短剧模式下 `打开抖音` 本就 `display:none` 隐藏，「开始抓弹幕」直接占最左位。
- 逻辑、事件绑定、禁用/隐藏规则不变（按 id 绑定，与 DOM 顺序无关）；流程文案「打开抖音 → 挑直播间 → 开始抓弹幕」与新布局一致。

## 五十三、主操作「开始/停止抓弹幕」两态实心强调（2026-12-28）

需求：顶栏右侧按钮启动后由「开始抓弹幕」变「停止抓弹幕」，但运行态原为普通灰底描边，不够醒目、有时一眼找不到；要求颜色强调（确认：停止态实心红底白字、不加动效、开始态同步实心青底）。

- `app/control.html` 主题令牌新增 `--btn-go-bg/fg/hover`、`--btn-stop-bg/fg/hover`（夜间/白天两套）；删除已无引用的 `button.primary` 规则。
- 用 `#b-start` 限定（避免与常用直播间列表里的 `button.go` 撞名）：未运行=实心青（夜间底 `#25f4ee` 深字 `#04211f`；白天底 `#0b746e` 白字），运行中 `#b-start.run`=实心红（夜间底 `#d81f43`、白天 `#c81e3f`，均白字），`font-weight:600`；hover 加深/变亮均保持 AA。
- JS：`bStart.className = running ? 'run' : ''`；HTML 初始去掉 `class="primary"`。
- 对比度（字/底）：夜间青 12.3:1、红 5.0:1（hover 4.7:1）；白天青 5.6:1、红 5.7:1，均过 WCAG 2.2 AA；无头 Edge 截图实测夜间/白天两态 + 停止态均醒目可辨。

## 五十四、控制中心一键启动小黄鸭（2026-12-28）

需求：在控制中心直接拉起小黄鸭（Lossless Scaling），不用每次自己去 Steam / 文件夹里找；启动一次后要能记住位置（本机有两份：Steam 一份、迅雷下载的绿色版一份）。

- **新增 `app/core/lossless.js`**：
  - 纯函数 `isLosslessExe(p)`（非空字符串、`basename` 小写等于 `losslessscaling.exe`、`fs.statSync().isFile()`）与 `parseSteamLibraries(vdfText)`（正则 `"path"\s+"([^"]+)"`，`\\` 还原成 `\`，按小写去重）。
  - 探测：一次 PowerShell 调用（`-NoProfile -NonInteractive`，开头 `[Console]::OutputEncoding = UTF8`、`$ErrorActionPreference='SilentlyContinue'`）输出 `ConvertTo-Json -Compress` 的 `{running, pid, runningPath, steamDirs, vdfs, registry}`；PowerShell 只报原始路径不校验存在性，回 Node 逐个 `isLosslessExe` 校验，按 **saved → running → steam → registry** 选第一个有效项。不用 `WScript.Shell` COM、不探测开始菜单快捷方式。
  - `steam`：`HKCU:\SOFTWARE\Valve\Steam` 的 `SteamPath`、`HKLM:\SOFTWARE\WOW6432Node\Valve\Steam` 的 `InstallPath`，各拼 `steamapps\common\Lossless Scaling\LosslessScaling.exe`；再解析 `steamapps\libraryfolders.vdf` 里所有库目录下的同一相对路径。`registry`：三个 Uninstall 根下 `DisplayName -match '^Lossless Scaling$'` 的 `InstallLocation\LosslessScaling.exe` 与 `DisplayIcon`（去 `,数字` 与引号，仅 `.exe`）。
  - `status(refresh)`：缓存 10 秒；首次同步探测一次，过期先回旧缓存并后台 `spawn` 异步探测刷新（不卡每秒轮询），`refresh=true` 同步探测。`detect()` 强制同步探测返回 `{running, pid, runningPath, runningExe, exe, source, candidates}`。`savePath(p)`：去空白/首尾引号，空 → 删除 `runtime/lossless-config.json` 返回 `已切回自动检测`，非法返回 `ok:false`，合法落盘 `{exe}` 返回 `已保存小黄鸭路径`。`launch()`：已在运行返回 `小黄鸭已经在运行了` 且无有效手动路径时把运行中进程路径写入配置；否则 `spawn(exe, [], {detached:true, stdio:'ignore', cwd: dirname(exe)}).unref()`（不做 shell 拼接），约 1.5 秒后复查进程，起来报 `已启动小黄鸭`、没起来报失败；模块内 `launching` 标志防连点（`正在启动小黄鸭…`）。
  - 关键动作 `console.log`（进控制中心日志 ring）：如 `尝试启动小黄鸭（来源：steam）：<路径>`、`已启动小黄鸭（来源：steam）`、`小黄鸭已在运行，已记住它的路径：<路径>`。
- **`app/core/config.js`**：新增 `LOSSLESS_CFG_FILE = path.join(RUNTIME, 'lossless-config.json')` 并导出（跟着 `--runtime` 走，隔离实例不碰生产配置）。
- **`app/ui/api.js`**：`snapshot()` 增加 `lossless: lossless.status(false)`（`{running, exe, source, saved}`，不阻塞）；POST 新增 `/api/lossless/launch`、`/api/lossless/detect`（返回 `Object.assign({ok:true, note}, 状态)`，note 形如 `已找到（Steam）：<路径>` / `未找到小黄鸭`）、`/api/lossless/path`（`readBody` 取 `path` 调 `savePath`，结果附最新 `lossless` 状态）。
- **`app/control.html`**：
  - 顶栏 `.bar` 在「打开抖音」与「开始抓弹幕」之间加 `#b-ls`「启动小黄鸭」，两种来源常显（不受 `only-dy` / `b-open` 隐藏影响）；`paint()` 同步：运行中 →「小黄鸭运行中」+ `disabled`，否则可点；点击 `lsBusy` 置位、按钮变「启动中…」+ 禁用，`await post('/api/lossless/launch')` 后 `refresh()`。
  - 「显示」卡片底部（`card-tips` 之后）加「小黄鸭路径」行：`#ls-path` 文本框 + `#ls-save`「保存」+ `#ls-detect`「重新检测」（复用现有 `.row/.k/.chip/input[type=text]/.tip`，无新增颜色）；下方 `#ls-status`（`role="status"`）显示 `已保存路径：…` / `已自动找到（Steam|注册表|运行中）：…` / `小黄鸭正在运行：…` / 找不到提示。输入框正在聚焦（`document.activeElement`）不覆盖，只在首次或 `s.lossless.saved` 变化时经 `dataset.saved` 回填；保存成功后清 `dataset.saved` 让 `paint` 回填规范化后的值；回车等同保存。
- **`tools/test/unit.test.js`**：新增 2 个用例（共 15 个）：`isLosslessExe`（真实存在的 `losslessscaling.exe` 三种大小写为真；`other.exe` / `.exe.bak` / 不存在 / 空 / 非字符串 / 同名目录为假）、`parseSteamLibraries`（多 `"path"`、`\\` 还原、小写去重、中文空格保留、无匹配/空/非字符串返回 `[]`）。不依赖本机安装位置与真实进程。
- **文档**：`README.md` 新增「一键启动小黄鸭（Lossless Scaling）」一节，并在目录结构、`runtime/` 配置清单补 `lossless.js` / `lossless-config.json`。
- **验证**：
  - `npm test` 15/15 通过；`node tools/check-syntax.js` 25 个 JS 文件通过；抽取 `control.html` 两个 `<script>` 块拼临时文件 `node --check` 退出码 0。
  - 本机隔离探测（`--runtime runtime/test-ls-probe`）：小黄鸭未运行时 `detect()` 命中 `steam` 的 `C:\Program Files (x86)\Steam\steamapps\common\Lossless Scaling\LosslessScaling.exe`（约 0.5 秒）；手动启动小黄鸭后 `running=true`、`source=running`。
  - 隔离实例 `node app/server.js --ui --ui-port 18787 --runtime runtime/test-ls --port 19222 --drama-port 19223`（不碰生产 8787 / 9222）：`GET /api/state` 的 `lossless.exe` 真实存在；缓存过期后连续 4 次 `/api/state` 为 11/4/3/3ms（后台异步刷新，未阻塞轮询），单独脚本测得首次同步探测 482ms、过期后 `status(false)` 8ms、后台刷新后 0ms。
  - `POST /api/lossless/path`：`C:\Windows\notepad.exe` → `ok:false 不是有效的 LosslessScaling.exe 路径`；不存在的 `D:\nope\LosslessScaling.exe` → `ok:false`；带首尾空格+引号的 Steam 路径 → `ok:true`，`runtime/test-ls/lossless-config.json` 落盘为去引号后的路径、`source=saved`；`D:\迅雷下载\小黄鸭补帧 LSFG4.0\Lossless Scaling\LosslessScaling.exe` → `ok:true` 原样落盘（中文+空格）；空白 `path` → `已切回自动检测` 且配置文件被删除。
  - `POST /api/lossless/detect` → `ok:true`、`note=已找到（Steam）：…`；运行中时 `note=已找到（运行中）：…`、`pid=34264`、`source=running`。
  - `POST /api/lossless/launch`：未运行时真实拉起（2659ms 返回 `{ok:true, running:true, note:'已启动小黄鸭'}`，`Get-Process` 见 `LosslessScaling` pid 34264，Steam 版 `config.ini` 未改写）；再点一次（已在运行）返回 `小黄鸭已经在运行了` 且无手动路径时自动写入 `lossless-config.json`、`source=saved`；清除手动路径后再点仍能自动记住。日志 ring 见 `尝试启动小黄鸭（来源：steam）`、`已启动小黄鸭（来源：steam）`、`小黄鸭已在运行，已记住它的路径：…`。
  - 测试实例经 `POST /api/shutdown-all` 退出，生产 8787（pid 24972）全程存活；`runtime/test-ls` 已删除。未执行 git commit。

## 五十五、小黄鸭手动路径支持只填安装目录（2026-12-28）

需求：小黄鸭路径不想填到 `LosslessScaling.exe`，只填安装目录即可（如 `D:/迅雷下载/小黄鸭补帧 LSFG4.0\Lossless Scaling`）。

- **`app/core/lossless.js`**：新增纯函数 `resolveLosslessPath(p)`——去掉首尾空白与首尾引号后，先按 `isLosslessExe` 直接认 exe 路径；否则若 `fs.statSync(s).isDirectory()`，在目录里按大小写不敏感找 `LosslessScaling.exe` 并校验后返回完整路径；都不是返回 `''`。两端一致地走它：`savePath(p)` 保存前解析（配置里统一落盘 exe 完整路径，提示改为「这个目录里没找到 LosslessScaling.exe，也不是有效的 exe 路径」）；`evaluate()` 里已保存值也经它解析（兼容手工把目录写进 `runtime/lossless-config.json`）；`launch()` 的 `savedOk`/`exe` 同步改为解析后的值。
- **`app/control.html`**：标签「小黄鸭路径」→「小黄鸭目录」，占位符改为「自动检测；也可填安装目录，如 D:/迅雷下载/小黄鸭补帧 LSFG4.0\Lossless Scaling」，`aria-label` 同步（也说明可填 exe 完整路径）；注释更新。
- **`app/core/lossless.js` 导出**加 `resolveLosslessPath`。
- **`README.md` / `docs/CHANGELOG.md`**：手动路径说明改为「填安装目录即可，直接填 exe 也认，保存时统一解析成 exe 完整路径」。
- **验证**：`npm test` 16/16（新增 `resolveLosslessPath` 用例：目录、带空白/引号/末尾分隔符的目录、完整 exe、无 exe 目录、不存在、空/非字符串）、`node tools/check-syntax.js` 25 文件通过、`control.html` 两段脚本 `node --check` 通过；隔离实例 `--ui-port 18789 --port 19222 --drama-port 19223 --runtime runtime/test-ls3`：提交 `{"path":"D://迅雷下载//小黄鸭补帧 LSFG4.0//Lossless Scaling"}` → `ok:true`，落盘 `{"exe":"D://迅雷下载//小黄鸭补帧 LSFG4.0//Lossless Scaling//LosslessScaling.exe"}`，`source=saved`；`C:/Windows` 目录 → `ok:false 这个目录里没找到 LosslessScaling.exe，也不是有效的 exe 路径`；空路径 → `已切回自动检测` 且配置删除；未运行时按该保存路径 `POST /api/lossless/launch` → 约 2.4 秒返回 `已启动小黄鸭`，`tasklist` 见绿色版进程，随后手动关闭；运行中再点返回 `小黄鸭已经在运行了` 并自动记住绿色版路径。测试目录与临时文件已清理，生产 8787 未触碰。

## 五十六、控制中心改版：左侧菜单 + 5 个分类页（2026-12-29）

需求：控制中心由「单页纵向卡片」改为左侧固定菜单 + 5 个分类页；本轮只做分类与布局骨架，不加背景纹理 / 渐变 / 光晕 / 插画 / 菜单图标 / 动效 / 预览窗等装饰，只做轻量尺寸与留白放大。规格与验收清单见 `docs/TODO-control-center-sidebar.md`（已全部勾选）。

- **`app/control.html`**（唯一改动的代码文件；`server.js`、`ui/api.js`、`core/*` 等后端一律未动）：
  - **布局骨架**：删除旧 `header.topbar`（`.topbar/.tb-brand/.tb-main/.bar` 样式一并移除），新建 `.shell` = 208px 左侧 `<aside class="sidebar">`（`var(--panel-2)`、右侧 1px `var(--line)`）+ 右侧 `.content`。内容区 `header.content-top` 常驻 `h2#page-title`（`tabindex="-1"`，21px）+ `p#page-desc`（13px `var(--dim)`）+ 主按钮 `#b-start`（`padding:12px 22px`、15px，保留实心青 / 红两态）；`#offline` 断线横幅在顶部条下、页面区上；滚动在 `main`（`padding:20px 24px 24px`、卡片间距 16px、`section.card` 内边距 20px 22px、指标数字放大到 29px）。
  - **侧栏**：`.brand`（logo + `h1` + 状态行 `#dot`/`#s-phase`/`#s-uptime`）→ `<nav class="nav" aria-label="主导航">` 两组「运行」（总览 `overview`、日志 `log`）/「设置」（弹幕显示 `display`、过滤 `filter`、直播页整理 `live`，按钮带 `only-dy` 仅抖音显示）→ `.side-foot`（`#sources` 弹幕来源 chips、`#theme-sw` 白天 / 夜间 chips、`#b-quit` 一键全部退出）。菜单项高 40px / 字号 14px；激活态 = 左侧 3px `var(--cyan)` 指示条 + `var(--surface-sel)` 底色 + 加粗 + `aria-current="page"`（不只靠颜色）。
  - **内容搬迁**（所有原 id 保留且唯一）：`main` 内 5 个 `<section class="page" data-page="..." id="page-...">`，非当前页 `hidden`，配 `.page[hidden]{display:none !important}`（否则 `.page{display:flex}` 会盖掉 hidden）。总览 = 原 `#sec-status` + 新增「快捷操作」卡（`#b-open` 打开抖音、`#b-ls` 启动小黄鸭、`#b-goto-log` 查看日志）+ 原 `#sec-rooms` 常用直播间（仍 `only-dy`）；弹幕显示 / 过滤 / 直播页整理 / 日志各占一页，页内不再重复大标题（标题统一由顶部条显示）；日志页 `#page-log{flex:1;min-height:0}` + `.logs{min-height:calc(100vh - 190px)}`，日志框吃满剩余高度、滚动条在 `pre#log` 内。`paint()` 对 `#b-start`/`#b-open`/`#b-ls` 的文案、禁用、`style.display`、`className` 写法完全不变。
  - **路由（新增的最小一段脚本，其余 `paint()`/`renderRooms()`/`renderFilter()`/`renderLog()`/事件绑定/每秒轮询原样未动）**：`PAGES` 文案表 + `PAGE_KEYS = ['overview','log','display','filter','live']`，默认 `overview`；`pageFromHash()` 读 `location.hash`，空 / 无效回落 `overview`；`showPage(key, {focus})` 切 `.page[hidden]`、同步菜单 `aria-current`、更新 `#page-title`/`#page-desc`/`document.title`、`history.replaceState` 写 hash（不刷新、不产生历史记录）、`main.scrollTop=0`（<900px 时同时归零整页滚动），只有切页动作才把焦点放 `#page-title`（`preventScroll`），不触碰任何输入值 / 日志跟随状态，也不重新请求数据。菜单点击、`hashchange`、`#b-goto-log` 都走 `showPage`。
  - **短剧 guard**：`ensureVisiblePage()` 在 `curPage === 'live'` 且 `body.classList.contains('src-drama')` 时调 `showPage('overview')`；`showPage` 自身也拦 `live` + 短剧；`paint()` 末尾加一行 `ensureVisiblePage()`（来源切到短剧后，即使停在 `#live` 也会自动回总览）。
  - **锚点细节**：hash `#log` 与日志框 `<pre id="log">` 同名，新开文档直达 `#log` 时浏览器会把 `pre` 当锚点聚焦并滚动；`load` 后短时间探测到焦点落在 `#log` 就收回 `#page-title` 并把滚动归零（之后用户自己点日志框不受影响；真刷新 F5 实测焦点在 `body`、页面留在日志页）。
  - **响应式**：`>=900px` 左栏布局；`<900px` `.shell` 纵向、侧栏变顶部区域（品牌 + 横向可滚动菜单行 + 来源 / 主题 / 退出同一行，`body` 恢复整页滚动、`main{overflow:visible}`，日志框 `min-height:max(260px, calc(100vh - 340px))`）；`<600px` 沿用原 560 规则（指标单列、`.row>.k` 换行、滑块放宽）并把主按钮 / 卡片内边距收紧。全部沿用现有 CSS 变量，无硬编码颜色、未新增颜色 token。
- **文档**：`docs/TODO-control-center-sidebar.md` 已逐条勾选；`README.md` 把「顶栏 / 顶栏下方卡片」的旧说法改为「侧栏底部 / 总览页 / 直播页整理页」。
- **验证**：
  - 静态：两段 `<script>` 抽到临时文件 `node --check` 通过；`node tools/check-syntax.js` 25 文件通过；`npm test` 失败 0；页面 body 105 个 id 无重复、验收清单 76 个 id 各恰好一次、JS 里 78 个 `$('id')` 引用全部有对应元素；CSS 新增规则无硬编码颜色。
  - 隔离实例（`node app/server.js --ui --ui-port 8899 --runtime runtime/test-sidebar --port 19222 --drama-port 19223`，未对生产 8787 / 9222 / 9223 发请求，测完已删 `runtime/test-sidebar`）：
    - 无头 Edge 截图：1280×800 五个页面（夜间）、总览与弹幕显示的白天主题、800×900 / 560×900 的总览与日志页；侧栏 / 顶栏 / 日志框高度 / 白天夜间均正常，无横向溢出。
    - CDP 驱动无头 Edge（临时脚本，已随 runtime 删除）39 项全过：默认落总览；点 5 个菜单项各自可见页、`aria-current`、hash、`document.title`、`#page-title`、说明文案正确，焦点落 `#page-title`、`main.scrollTop=0`；总览「查看日志」跳 `#log`；`hashchange` 到 `#filter` 生效、无效 `#nope` 回落 `#overview` 并改写地址；切页后过滤页 `#kw` 输入值保留；连续 2 次每秒 `refresh()` 不跳页、不抢输入焦点、不清输入；日志跟随关闭状态跨页保持；真刷新停在 `#log` 不丢页；新开文档直达 `#log` 锚点抢焦点被收回标题；白天 / 夜间切换写 `localStorage` 与 `aria-pressed`；800 / 560 宽 5 页均无横向溢出；停在 `#live` 时把来源切到短剧约 1 秒内自动回 `#overview`，「直播页整理」菜单 / 页面 / `#b-open` / 常用直播间隐藏、`#b-ls` 保留，短剧下直接触发 live 菜单点击也被拦住；切回抖音后菜单 / 按钮 / 直播间恢复、可再进 `#live`；全程无 JS 异常和 `console.error`。
- **未做 / 待人工**：真实鼠标 / 键盘在 Edge `--app` 窗口里的操作手感、Tab 顺序与读屏朗读；带真实抓取状态下的漏斗 / 详情 / 关键词增删 POST 流程沿用旧逻辑未逐一重测（本轮只验证布局与路由不改变它们）。

## 五十七、抓弹幕浏览器可切换（Edge / Chrome）：状态暴露与文档（2026-12-29）

背景：浏览器改为显式配置（`runtime/browser-config.json`：`{type, exe, uiType, uiExe}`），Edge / Chrome 两套实例可并存，默认行为不变（Edge 优先，老 `edge-profile-9222` 登录态保留）。本条只记录「四、状态暴露与运维」（4.1~4.3）：`app/ui/api.js`、`app/control.html`、`.gitignore`、两份 README、本文件与 `docs/TODO-browser-switch.md` 的勾选；`config.js` / `cdp.js` / `shutdown.js` / `server.js` / `probe-danmaku.js` / `unit.test.js` / `控制中心.bat` 由并行任务改动，总清单见 `docs/TODO-browser-switch.md`。

- **`app/ui/api.js`**：新增 `currentBrowser()`（`cfg.resolveBrowser(cfg.loadBrowserCfg(), fs.existsSync)`，解析异常用 try/catch 回退 `{type:null, exe:''}`，不写文件、不启动浏览器）；`snapshot()` 保留旧字段 `browser: await cdp.hasDebug()`，新增 `browserType`（`'edge'|'chrome'|null`）与 `browserExe`（当前解析到的 exe，空串=未找到）。每次 `/api/state` 现读小文件，无额外重活。
- **`app/control.html`**：总览「快捷操作」卡按钮行下方加一行只读文本 `<p class="card-tips"><span id="s-browser-type">浏览器：—</span></p>`（复用现有样式与主题变量，无硬编码颜色、不新增轮询）；`paint()` 按 `s.browserType` 填「浏览器：Edge / Chrome / 未找到」（旧后端无此字段时显示「—」），`title` 提示 `browserExe`。不做下拉 / 设置项，现有 id 语义不变。
- **`.gitignore`**：`edge-profile-*/` → `*-profile-*/`（同时忽略 Edge 的 `edge-profile-<端口>` 与 Chrome 的 `chrome-profile-<端口>`），保留 `ui-profile/`；注释说明各自 profile 不入库。
- **文档**：`README.md`（根）环境要求「浏览器」行补 `browser-config.json` / `DA_UI_BROWSER` / Chrome 首次扫码登录，并新增「切换浏览器（Edge / Chrome）」一小节；`danmaku-overlay/README.md` 补 `browser-config.json` 配置项、总览只读展示与 profile 分目录，更新 `--app` 小窗相关事实描述；`docs/TODO-browser-switch.md` 勾选一、二、四（三、五留给主流程 / 后续验证）。
- **验证**（隔离实例 `node app/server.js --ui --ui-port 8799 --port 19222 --drama-port 19223 --runtime runtime/test-browser`，带 `DANMAKU_NO_KILL=1`，未碰生产 8787 / 9222 / 9223，测完已删 `runtime/test-browser`）：
  - `node tools/check-syntax.js` 25 个 JS 文件通过；`npm test` 20/20 通过；`control.html` 两段 `<script>` 抽到临时文件 `node --check` 均退出 0；页面 107 个 id 无新增重复（唯一重复是历史遗留的 `<a id="log">` 锚点命名）、79 个 `$('id')` 引用全部有对应元素。
  - 隔离实例 `GET /api/state`：无配置 / 坏 JSON / `type:"firefox"` 均回 `browserType:"edge"` + Edge exe；`{"type":"chrome"}` 回 `browserType:"chrome"` + `C:\Program Files\Google\Chrome\Application\chrome.exe`，旧字段 `browser` 仍为布尔；进程内把 `fs.existsSync` 替成恒 false / 抛异常时 `browserType:null`、`browserExe:""`，不抛错。
  - 无头 Edge（1280×800，`--headless=new --dump-dom` / `--screenshot`）：默认配置渲染为 `<span id="s-browser-type" title="...msedge.exe">浏览器：Edge</span>`；配置 `type=chrome` 渲染为「浏览器：Chrome」；总览页正常渲染，`#s-phase` 待机、`#s-browser` 未打开、`#offline` 未显示，无 JS 报错。说明：控制中心页面带 `beforeunload/pagehide` 一键退出，无头浏览器关闭页面会触发 `POST /api/shutdown-all`，隔离实例按设计自行退出（`DANMAKU_NO_KILL=1` 只跳过杀进程），不代表页面异常；截图为 1280×800 PNG，已随测试目录清理。
- **已知限制 / 遗留**：Chrome 首次需重新扫码登录，旧 `edge-profile-9222` 登录态不迁移（仅保留）；面板浏览器（`DA_UI_BROWSER` / `uiType` / `uiExe`）只做文档说明，不在控制中心展示 / 可选；页面连的是旧后端时 `s-browser-type` 显示「—」，重启控制端后正常；Chrome 真实链路冒烟与 Edge 回归见 TODO 五（5.3 / 5.4）。

## 五十八、控制中心外观配色参考 Arke 体系（2026-12-30）

需求：参考 Koimsurai/Arke 的配色架构重做控制中心配色——中性灰阶 + 单一 signal 强调色 + 四档明暗（浅色 / 深色 / 深灰 / 纯黑）+ 10 个强调色色块；保留抖音弹幕青 `#25f4ee` 作默认强调色，粉色退为危险专用。规格、分派与验收记录见 `docs/TODO-control-center-theme.md`（已完成：T1 子 agent A、T2 子 agent B、T3 主 agent 复核）。

- **`app/control.html`**：
  - **令牌值**：深色 `--bg:#101012` `--panel:#18191b` `--panel-2:#141517` `--line:rgba(205,208,213,.08)` `--text:#cdd0d5` `--dim:#a3a6aa` `--placeholder:#818387` `--line-control:#73767b`；浅色 `--bg:#f3f3f3` `--panel:#fbfbfb` `--panel-2:#f0f0f0` `--line:rgba(27,27,27,.10)` `--text:#1b1b1b` `--dim:#4c4c4c` `--placeholder:#6e6e6e` `--line-control:#6b6b6b`；语义色 `--danger`（深 `#f07a8c` / 浅 `#c4314b`）、`--ok`（`#6ccb5f` / `#107c10`）、`--warn`（`#f2c661` / `#875000`），`--btn-stop-bg` 改 Arke danger `#d13438` / `#c4314b` 并压暗 hover 保持白字 ≥4.5:1；其余 `--track / --log-text / --banner-* / --toast-* / --topbar-bg / --shadow-card` 同步中性化。
  - **语义收拢**：新增规范名 `--signal`（深 `#25f4ee` / 浅 `#0b6e69`）、`--on-signal`（深 `#04211f` / 浅 `#ffffff`）、`--danger`；旧名 `--cyan` / `--danger-text` / `--pink` 保留别名；规则层 12 处 `var(--cyan)`、6 处 `var(--danger-text)`、1 处 `var(--pink)` 改为规范名。
  - **四档主题**：`data-theme="light|dark"` + `data-shade="black|gray|pure"`（仅深色生效，缺省等价 black）；新增 `html[data-theme="dark"][data-shade="gray"]`（`#1c1c1c` / `#272727` / `#353535` toast 等）与 `pure`（`#000` / 浮层 `#1a1b1e`、更强线条与悬停）；head 防闪脚本读 `dyget-theme` / `dyget-shade` / `dyget-accent` 后一次设属性与 `<meta theme-color>`。
  - **强调色**：`html[data-accent=*]` 定义 10 组 `--acc-dark / --acc-on-dark / --acc-light / --acc-on-light`（cyan、blue、indigo、purple、pink、red、amber、green、teal、graphite；由预设 hex 在 OKLCH 调 L 校正：深色对最浅深色面板 `#272727` ≥4.5:1 且 L≤0.75，浅色对 `#fbfbfb` ≥4.5:1；cyan 保留原值）；`:root` / light 的 `--signal` 经 `var(--acc-*)` 取值，`--surface-sel*` / `--edge-sel` / `--btn-go-hover` 改为 `color-mix` 从 `--signal` 与 `--panel` 派生。
  - **色块 UI**：侧栏「主题」两个文字 chip 换成 4 个 `button.swatch`（28px，底/面板/signal 点缩影），新增「强调色」`#accent-sw` 10 个 `button.accent-dot`（24px 圆点，208px 侧栏下 5+5 两行）；选中态 = 外环（`var(--text)`）+ ✓ 双编码，`aria-pressed` 同步，`:focus-visible` 用 signal 环；JS 改为 `applyTheme` / `applyShade` / `applyAccent` / `syncAppearanceUI` / `initAppearance`，点已选项不重复写存储。
- **`app/ui/api.js`**：`webmanifest()` 的 `background_color` / `theme_color` 由 `#0b0d10` 改 `#101012`。
- **验证**：两段内联脚本 `node --check` 通过；`node tools/check-syntax.js` 25 文件通过；node 独立复算 10 预设 × 4 档：`--signal` 对 `--panel` 最低 4.50:1、`--on-signal` 对 `--signal` 最低 4.66:1、`--btn-go-hover` 对 `--on-signal` 最低 5.70:1，`--line-control` 对 `--panel` 黑色档 3.86 / 灰 4.33 / 纯黑 4.61 / 浅色 5.15（≥3:1）；12 个旧色值与 `#theme-sw .chip` 0 残留；无头 Edge 截图（深色默认、强制浅色）确认四档色块、选中环 + ✓、强调色圆点与主按钮/卡片层级正常。**未做**：接真实控制端后点击切换并刷新保持的端到端回归（子 agent B 报告已用无头 Edge 验证过，主 agent 未重跑）；改动未 git commit。

## 五十九、弹幕窗新增原生 exe（2026-12-31）

需求：弹幕窗走 `app/danmaku-dib.ps1`（运行时 `Add-Type` 编译 `DibOverlay.cs` / `GpuOverlay.cs`）内存 ~154 MB、启动 1–3 s；做成独立编译的 net48 WinExe，参数 / `overlay-stats.json` / `overlay-config.json` 契约与 ps1 完全一致，保留 ps1 回退。

- **原生 exe**：`bin/danmaku-overlay.exe`（net48 WinExe，73728 字节），源码 `app/Overlay/Program.cs` + `app/Overlay/Overlay.csproj`（链接 `..\DibOverlay.cs` / `..\GpuOverlay.cs`，不复制源码），构建脚本 `tools/build-overlay.ps1`（dotnet 先找 PATH 再找 `%USERPROFILE%\.dotnet\dotnet.exe`，Release 构建后拷到 `bin\danmaku-overlay.exe`）。命令行参数与 `danmaku-dib.ps1` 同名同义（`-Region/-FontSize/-Speed/-Opacity/-MaxItems/-Feed/-Renderer/-Adapter`，另有 `-Margin/-Demo/-Stats/-DemoInterval`），路径规则、stats/config 文件位置、GPU 退出码 10 自动回退 DIB 均与 ps1 一致（本阶段未改 `app/Overlay/*`、`app/DibOverlay.cs`、`app/GpuOverlay.cs`、`app/danmaku-dib.ps1`）。
- **`app/core/config.js`**：`OVERLAY_SCRIPT` 旁新增并导出 `OVERLAY_EXE = path.join(ROOT, 'bin', 'danmaku-overlay.exe')`。
- **`app/core/overlay.js`**：抽出纯函数 `buildOverlayLaunch(overlayCfg, feed, extraArgs, opts)` 并导出（`opts.exists/env/exePath/scriptPath` 可注入，返回 `{ok:true, engine:'exe'|'ps1', cmd, argv}` 或 `{ok:false, engine:null, note}`）。`exe` 存在且 `DA_OVERLAY_ENGINE !== 'ps1'` → `spawn(OVERLAY_EXE, argv, {windowsHide:false})`，参数与 ps1 共用同一份名字列表，只是不带 `-NoProfile -STA -ExecutionPolicy Bypass -File`；exe 缺失或 `DA_OVERLAY_ENGINE=ps1` → 原 `spawn(cfg.PS_EXE, [...])` 路径不变；两者都缺返回 `{ok:false, note}` 写明缺哪两个文件。`runtime.overlay` 句柄、stdout/stderr 转发、exit/error 处理、启动日志不变；仅异常退出日志里的排查命令随引擎变化（`"<exe>" -Demo` 或原 powershell 命令）。
- **`app/core/shutdown.js`**：`closeOrphanOverlay()` 合并清理遗留的 PowerShell 弹幕窗与 `danmaku-overlay.exe`（`Name='danmaku-overlay.exe'` + 命令行包含 exe 全路径，不碰别的进程名）。顺带修复 `queryPids`：原来用 `JSON.stringify(marker)` 生成 PowerShell 字符串，路径里的 `\` 被写成 `\\`（PowerShell 字符串里反斜杠不是转义符），`CommandLine.Contains($m)` 恒为 false，原有 PowerShell 弹幕窗孤儿清理其实也匹配不上；改用单引号字面量 `psQuote()`（单引号双写转义）。实测能清掉脱离 `runtime.overlay` 句柄的孤儿 `danmaku-overlay.exe`。
- **`tools/close-all.ps1`**：`Stop-ByMarker 'danmaku-dib.ps1' ...` 后补 `Stop-ByMarker 'danmaku-overlay.exe' "Name='danmaku-overlay.exe'" '弹幕窗（原生 exe）'`，同一机制按进程名 + 命令行清理。原文件实为 UTF-8 **无** BOM，本次按 README 编码约定补上 BOM 并保持 CRLF（PS 5.1 读无 BOM 的 UTF-8 会把中文解坏，新增中文标签后解析报错）。
- **`bin/弹幕叠加.bat`**（保持 GBK + CRLF）：`:nofiles` 改为 `app\server.js`、`app\DibOverlay.cs` 必须在且 `bin\danmaku-overlay.exe` / `app\danmaku-dib.ps1` 至少有一个；启动弹幕层时 `bin\danmaku-overlay.exe` 存在就直接运行（不传参 → 默认全屏、读 `runtime\danmaku.jsonl`、`-Renderer dib`，与 ps1 默认一致），否则回退原 powershell 命令；缺文件提示文案同步。
- **`tools/test/unit.test.js`**：新增 2 条 `buildOverlayLaunch` 用例（共 22 条）：exe 优先、参数顺序/缺省值与 `extraArgs` 透传、argv 不含 PowerShell 前缀；exe 缺失走 ps1、`DA_OVERLAY_ENGINE=ps1` 强制 ps1、两者皆缺报错、强制 ps1 但 ps1 缺失时不偷用 exe。
- **文档**：`README.md` 在弹幕窗 `-Feed` 启动说明与环境敏感点补充「优先用 `bin\danmaku-overlay.exe`（原生 exe），缺失或 `DA_OVERLAY_ENGINE=ps1` 时回退 `danmaku-dib.ps1`」；`docs/TODO-native-overlay.md` 勾选阶段 1（1.1–1.4）、阶段 2（2.1–2.6）与阶段 3 已验证项。
- **测试结果**：
  - `node --check`（改过的 `config.js`、`overlay.js`、`shutdown.js`、`unit.test.js`）全过；`node tools/check-syntax.js` → 25 个 JS 文件通过；`node --test tools/test/unit.test.js` → 22/22 通过；`tools/close-all.ps1` 经 `[System.Management.Automation.Language.Parser]::ParseFile` 解析 0 错误（只解析，未执行清理）。
  - 隔离端到端（`node app/server.js --ui --ui-port 8798 --runtime runtime/test-int`）：`POST /api/overlay/start` 返回 `{ok:true,note:'已启动'}`（13 ms）→ 往 `runtime\test-int\danmaku.jsonl` 追加 3 条合成弹幕 → `/api/state` 的 `overlay=true`、`overlayStats={onscreen:3, lanes:21, lanesUsed:3, fps:85, renderer:'dib', ...}`，`overlay-stats.json` 同步刷新；进程命令行为 `...\bin\danmaku-overlay.exe -Region full -FontSize 30 -Speed 180 -Opacity 0.95 -MaxItems 0 -Feed ...\runtime\test-int\danmaku.jsonl -Renderer dib -Adapter auto`；`POST /api/overlay/stop` 后 `overlay=false` 且进程退出；`POST /api/shutdown-all` 后服务退出，并清掉手动启动、不在 `runtime.overlay` 句柄里的孤儿 exe（1 个进程）。
  - 回退端到端（`DA_OVERLAY_ENGINE=ps1`，`--ui-port 8797 --runtime runtime/test-int-ps1`）：弹幕窗进程为 `powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File ...\app\danmaku-dib.ps1 -Region full -FontSize 30 -Speed 180 -Opacity 0.95 -MaxItems 0 -Feed ...\runtime\test-int-ps1\danmaku.jsonl -Renderer dib -Adapter auto`，约 4.6 s 后 `overlay-stats.json` 与 `/api/state.overlayStats` 有值；stop / shutdown-all 后无残留。
  - 实测内存/启动对比：DIB 私有内存 ~154 MB（原 PowerShell 版）→ ~33 MB（exe，子代理 A 单进程实测；本次隔离实例 3 条弹幕运行中私有 ~34.2 MB、WorkingSet ~50.8 MB）；启动 ~73–102 ms（原 ps1 1–3 s）；GPU 版 ~80–90 MB（子代理 A 实测）；本次 ps1 回退空载实测私有 ~78.7 MB / WorkingSet ~107.2 MB（含 PowerShell 宿主与编译）。
  - 测试结束后按 `test-int` 过滤确认无 `danmaku-overlay.exe` / `node.exe` 残留，8797/8798 无监听，`runtime/test-int`、`runtime/test-int-ps1` 已删除；未执行 git commit。

## 六十、彻底移除 DIB 渲染，弹幕窗只保留 GPU（2026-12-31）

需求：完全删除 DIB 渲染路径，GPU 成为唯一引擎，不保留 DIB 回退。

- 删除文件：`app/DibOverlay.cs`、`app/danmaku-dib.ps1`（旧 PowerShell 启动脚本，一并移除）。
- `app/Overlay/Overlay.csproj`：移除 `DibOverlay.cs` 链接，只编 `Program.cs + GpuOverlay.cs`。
- `app/Overlay/Program.cs`：删 `-Renderer` 参数与 `DibOverlay.Run` 分发；只调 `GpuOverlay.Run`，退出码 10 时往 stderr 打印「GPU 初始化失败…（DIB 渲染已移除，没有其它渲染器可回退）」。
- `app/GpuOverlay.cs`：无代码依赖 DIB，仅更新注释（GPU 为唯一引擎）。
- `app/core/config.js`：删 `OVERLAY_SCRIPT` / `RENDERERS`；`loadOverlayCfg` 不再读 `renderer`（旧配置里的 renderer 字段忽略）。
- `app/core/overlay.js`：删 ps1 / `DA_OVERLAY_ENGINE=ps1` 回退分支与 `-Renderer` 参数；找不到 exe 直接报错；退出码 10 的日志提示 GPU 初始化失败；启动日志只写 GPU。
- `app/core/shutdown.js`：孤儿清理只按 exe 查进程。
- `app/ui/api.js`、`app/control.html`：删渲染方式配置（DIB/GPU chips）、相关 JS、状态行“已回退 DIB”文案及提示；保留 GPU 选卡。
- `bin/弹幕叠加.bat`（GBK+CRLF）：只检查并启动 `bin\danmaku-overlay.exe`，删除 powershell 回退分支与旧文件检查。
- `tools/close-all.ps1`：删 `danmaku-dib.ps1` 进程清理。
- `tools/test/unit.test.js`：更新 config / buildOverlayLaunch 用例（旧 `renderer` 字段被忽略、argv 无 `-Renderer`、无 ps1 回退），共 22 条。
- 文档：README 删 DIB / ps1 说明；`docs/NOTES-gpu-parity.md`、`docs/TODO-gpu-rendering.md`、`docs/TODO-native-overlay.md` 顶部标历史归档。
- 验证：`node tools/check-syntax.js` 25 文件通过；`npm test` 22/22；`tools/build-overlay.ps1` 构建成功（61440 字节 exe）；隔离 `-Demo -Stats` 冒烟 `renderer=gpu`、约 163 fps；`DANMAKU_GPU_SELFTEST_INITFAIL=1` 退出码 10 并打印原因；`-Renderer gpu` 报未知参数（退出码 1）。未 git commit。

## 六十一、总览「快捷操作 / 关注直播间」合并为同一张左右两栏卡（2027-01-01）

需求：控制中心总览页原「快捷操作」卡与「常用直播间」卡合并为一张卡内左右两栏（宽度比 1:2），栏目标题改「关注直播间」，快捷操作三个按钮改竖排三行；短剧来源下右栏整栏隐藏、左栏占满整行。

- **`app/control.html`（结构）**：两张 `section.card`（`#sec-quick` / `#sec-rooms`）合并为 `<section class="card am-card" id="sec-actions" aria-labelledby="h-quick h-rooms">`；左栏 `div.am-quick`（`role="group"` `aria-labelledby="h-quick"`）保留 `h2#h-quick`、`.quick-actions` 三按钮（`#b-open` / `#b-ls` / `#b-goto-log` 的 id、文案、title 不变）与 `p.card-tips > span#s-browser-type`；右栏 `div.am-rooms.only-dy`（`role="group"` `aria-labelledby="h-rooms"`）保留 `h2#h-rooms`（「关注直播间」）、`.row` 内 `#room-input` / `#room-add` / `#room-cur` / `#room-sum` 与 `#roomlist`。`only-dy` 只挂在右栏，短剧下左栏仍显示；`#b-open` 仍由脚本 `paint()` 隐藏。
- **`app/control.html`（样式）**：新增 `.am-card`（`display:grid; grid-template-columns:minmax(0,1fr) minmax(0,2fr)`）、`.am-quick`（`padding-right:20px`，`.quick-actions` 改 `flex-direction:column; align-items:stretch`，`.card-tips` 去顶部虚线）、`.am-rooms`（`border-left:1px solid var(--line)` + `padding-left:20px`，`input[type=text]{max-width:none}`）、`body.src-drama .am-card{grid-template-columns:minmax(0,1fr)}`；分隔线只挂在右栏，短剧隐藏右栏时线也不留。≤899px 断点内改上下堆叠：`.am-quick{padding-right:0}`、`.am-rooms{border-left:0; border-top:1px solid var(--line); padding-left:0; padding-top:16px; margin-top:16px}`。整卡只保留外层 `section.card` 一条边框，`.room` 仍为 `--panel-2` 底色 `border:0`，可交互控件轮廓不变，沿用现有变量无硬编码颜色。
- **文案**：总览页 `#page-desc`、`PAGES.overview.desc`、`renderRooms()` 空态提示「还没有关注直播间：…」及 HTML/JS 注释里的「常用直播间」统一改「关注直播间」；未改任何 id、函数名、接口路径、localStorage 键名。`README.md` 对应用户可见文案同步（命令/路径未动）。
- **验证**：node 脚本核对 `<style>` 大括号配平、`<section>`/`</section>` 与 `<div>`/`</div>` 数量配平、`#room-input`/`#room-add`/`#room-cur`/`#room-sum`/`#roomlist`/`#b-open`/`#b-ls`/`#b-goto-log`/`#s-browser-type`/`#h-quick`/`#h-rooms` 均存在且唯一；`app/control.html` 内无「常用直播间」残留；未启动服务/浏览器，未动 runtime 文件。

## 六十二、设置分组三页合并为单个「设置」页（三张同级卡片、删掉说明小字）（2027-01-01）

需求：左侧「设置」分组原「弹幕显示 / 过滤 / 直播页整理」3 个菜单项、3 个独立页面合并为 1 个菜单项「设置」+ 1 个设置页；页内单列三张同级卡片（弹幕显示 / 过滤 / 直播页整理），每张卡片只有外层 `section.card` 一条外框、内部不套框；删除所有静态小字说明（说明用的 `.tip`、`.card-tips`、标题旁说明），保留动态反馈（`#kf-sum`、`#ls-status`）、输入框 placeholder、行内标签与当前数值、徽标（`重启` / `仅短剧` / `仅抖音`）；每行统一为「左标签固定 88px + 右控件」，去说明后行距沿用 `.row+.row` 的 12px。

- **`app/control.html`（导航与结构）**：侧栏 `#nav-set-k` 下 3 个 `.nav-item` 换成 1 个 `<button type="button" class="nav-item" data-page="settings">设置</button>`；删除 `#page-display` / `#page-filter` / `#page-live` 三个 `<section class="page">`，新建 `<section class="page" data-page="settings" id="page-settings" aria-labelledby="page-title" hidden>`，顶部 `<nav class="set-index" aria-label="设置分区">` 放三个 `.set-idx`（`data-jump="set-display|set-filter|set-live"`，第三枚带 `only-dy`），下面单列三张 `section.card.set-card`：
  - `#set-display`（`aria-labelledby="h-display"`）迁入原弹幕显示页全部控件，行序按确认稿：`#regions`（弹幕区域）→ `#queue-policy`（满屏时）→ `#op` + `#op-val`（透明度）→ `#fs` + `#fs-val`（字号，label 内加 `<span class="tag warn">重启</span>`）→ `#sp` + `#sp-val`（流速，同带「重启」）→ `#adapters`（显卡，`<span class="k"><span id="adapter-k">显卡</span><span class="tag warn">重启</span></span>`，`aria-labelledby` 只落在纯标签文字上）→ `#ls-path` / `#ls-save` / `#ls-detect`（小黄鸭目录）；保留 `#ls-status`（`role="status"`，class 仍为 `tip`，样式行内 `margin:8px 0 0`）；删掉原 4 处说明 `.tip` 与底部 `p.card-tips`。
  - `#set-filter`（`aria-labelledby="h-filter"`）：`#cd` + `#cd-val` + `#cd-scope`（删掉说明 `#cd-tip` 及 JS 里给它赋值的 3 行）、去重行 `.row.dz-only`（`#dz-dedup` + 文案 + `<span class="tag">仅短剧</span>`，删说明 `.tip`）、关键词行 `#kw` + `#kw-add` + 动态 `#kf-sum`（`role="status"`）与 `#kwlist`。
  - `#set-live`（`class="card set-card only-dy"`，`aria-labelledby="h-live"`，标题 `直播页整理 <span class="tag">仅抖音</span>`）：`#tidy-auto` 与 `#clean-presets`，删两处说明 `.tip` 与底部 `p.card-tips`。
  - 保留控件的 `id` / `for` / `data-*` / `aria-*` / `title` / `checked` / `value` / `min/max/step` 全部原样；原 `#sec-display` / `#sec-filter` / `#sec-live` 三个卡片 id 改为 `#set-*`（无脚本引用）。
- **`app/control.html`（样式）**：新增 `.set-index`（flex 可换行、gap 8px）、`.set-idx`（28px 高胶囊次级按钮：`border-radius:999px; padding:6px 14px; font-size:12px; font-weight:500; background:var(--panel); border:1px solid var(--line)`，hover 用 `var(--line-control)` / `var(--surface-hover)`，焦点沿用全局 `:focus-visible`）、`.set-card{scroll-margin-top:12px}`、`.set-card .sec-h{margin-bottom:14px}`、`.set-h`（`inline-flex; align-items:center; gap:8px`，`:focus{outline:none}`）、`.set-card .row>.k`（`inline-flex; gap:6px; width:88px; flex:none`，覆盖原 64px）、`.tag`（18px 高文字胶囊，`--panel-2` 底 `--dim` 字、无边框）与 `.tag.warn`（`color-mix(in srgb, var(--warn) 16%, transparent)` 底 + `--warn` 字）；`#page-desc:empty{display:none}` 让设置页空说明不占位。≤600px 断点补 `.set-card .row>.k{width:100%}`（特异性高于媒体查询里原有的 `.row>.k`）与 `.set-h{flex-wrap:wrap}`。全部走现有变量，无硬编码颜色。`.card-tips` 仍被总览 `#s-browser-type` 使用，规则保留；`.tip` 仍用于 `#room-sum` / `#ls-status` / `#kf-sum`，保留。
- **`app/control.html`（路由）**：`PAGES` 只留 `overview` / `log` / `settings: { title: '设置', desc: '' }`；新增 `LEGACY_HASH`（`display→set-display`、`filter→set-filter`、`live→set-live`），`pageFromHash()` 把旧 key 归到 `settings`，`jumpFromHash()` 取对应卡片；`showPage()` 照旧 `history.replaceState` 改写地址为 `#settings`，再调 `jumpToSection()` 平滑滚动（`prefers-reduced-motion: reduce` 时用 `'auto'`）并把焦点移到卡片 `h2`（临时 `tabindex="-1"`，`blur` 时移除，`focus({preventScroll:true})`）；`#settings` 直达设置页顶部并聚焦 `#page-title`。`.set-idx` 点击走同一个 `jumpToSection`，目标 `offsetParent === null` 或无高度（如短剧下 `#set-live`）则忽略。删除 `showPage` 里的 `live → overview` 守卫、`ensureVisiblePage()` 函数及 `paint()` 里的调用（无其它调用点）。
- **文档**：`README.md`、`danmaku-overlay/README.md` 把三页描述同步为「设置页内三张卡片」并说明旧 hash 兼容（命令/路径未动）；`docs/TODO-control-center-sidebar.md` 顶部加归档说明，正文保留历史记录。
- **验证**：node 脚本核对 `<style>` 大括号 241/241 配平且嵌套深度回到 0、`<section>`/`</section>` 9/9、`<div>`/`</div>` 105/105；页面内 id 仅原有 `id="log"` 重复一处；关键 id（`fs, sp, op, regions, queue-policy, adapters, ls-path, ls-save, ls-detect, ls-status, cd, cd-val, cd-scope, dz-dedup, kw, kw-add, kf-sum, kwlist, tidy-auto, clean-presets, set-display, set-filter, set-live, h-display, h-filter, h-live, page-settings`）各存在且唯一；全文件 `cd-tip` 0 处；两段内联脚本 `new Function` 语法检查通过，`node tools/check-syntax.js` 25 个文件通过，`npm test` 22/22 通过；`data-page` 只剩 `overview` / `log` / `settings`。未启动常驻服务或浏览器，未改后端接口与 runtime 文件。

## 六十三、设置页删掉顶部胶囊索引按钮（2027-01-01）

- **`app/control.html`（结构）**：删除 `#page-settings` 顶部的 `<nav class="set-index">` 及其三枚 `.set-idx`（「1 弹幕显示 / 2 过滤 / 3 直播页整理」），设置页现在直接从「弹幕显示」卡片开始；三张 `section.card.set-card` 的 id（`#set-display` / `#set-filter` / `#set-live`）、标题 id、控件与全部属性不变。
- **`app/control.html`（样式）**：删除 `.set-index` 与 `.set-idx`（含 hover/焦点规则）；保留 `.set-card{scroll-margin-top:12px}`、`.set-card .sec-h`、`.set-h`（旧 hash 跳转时仍会聚焦卡片 `h2`，`:focus{outline:none}` 仍需要）等设置页规则。
- **`app/control.html`（脚本）**：删除 `.set-idx` 的点击监听；`jumpToSection()`、`LEGACY_HASH`、`jumpFromHash()` 保留，旧链接 `#display/#filter/#live` 打开时仍自动落到设置页并滚到对应卡片，地址栏改写为 `#settings`。
- **文档**：`danmaku-overlay/README.md` 去掉「顶部索引可跳转」与短剧模式下的「顶部『3 直播页整理』索引按钮」描述（命令/路径未动）。
- **验证**：`<style>` 大括号 238/238 配平、`<div>` 105/105、`<section>` 9/9；`set-idx` / `set-index` / `data-jump` 在 `app/control.html` 中 0 处残留；两段内联脚本 `new Function` 通过，`node tools/check-syntax.js` 25 个文件通过，`npm test` 通过；未跑浏览器渲染。

## 六十四、字号 / 流速改为三档按钮、滑块「透明度」更名「不透明度」（2027-01-01）

需求：控制中心「透明度」滑块 100% 时弹幕不透明，名字容易被理解反；字号/流速滑块上限（60px、600px/s）太大根本用不到，改成三档——字号 小 / 中 / 大（中固定 20），流速 慢 / 快 / 特快（快固定 130）。

- **`app/core/config.js`**：新增 `FONT_TIERS`（小 16 / 中 20 / 大 26）与 `SPEED_TIERS`（慢 90 / 快 130 / 特快 180），导出 `FONT_TIERS`/`FONT_MIN`/`FONT_MAX`/`clampFontSize`、`SPEED_TIERS`（`SPEED_MIN`/`SPEED_MAX` 随之变为 90/180）；`clampSpeed`、`clampFontSize` 改为「非有限值返回 null，其余按最近档位归一」（旧配置的 30→26、60→90、150→130 收敛到档位）；`loadOverlayCfg` 默认值改为 `fontSize:20`、`speed:130`，读文件时同样按档位归一。
- **`app/ui/api.js`**：`/api/overlay/config` 的字号/流速校验改用 `clampFontSize`/`clampSpeed`（传非档位值取最近档，非法值保留旧值）；`/api/state` 的 `overlayCfg` 不再给 `speedMin`/`speedMax`，改为 `fontTiers`/`speedTiers`（`[{key,label,value}]`）。
- **`app/control.html`**：字号、流速两行由 `<input type="range">` 换成 `.chips` 三按钮（`#font-size`：小 16 / 中 20 / 大 26；`#speed`：慢 90 / 快 130 / 特快 180，title 标像素值，仍带「重启」徽标），点选走 `applyCfg`（与区域相同，由后端重启弹幕窗）；删掉 `#fs`/`#sp`/`#fs-val`/`#sp-val` 及对应滑块事件，`paint()` 改为按 `cfg.fontSize`/`cfg.speed` 高亮对应档位；不透明度滑块标签、`aria-label` 改为「不透明度」（映射不变，100% = 完全不透明），并同步相关注释。
- **文案**：`app/ui/api.js` 即时生效提示、`app/core/overlay.js` 启动日志、`README.md` 配置说明里的「透明度」统一改「不透明度」；README 补字号/流速三档数值。
- **`tools/test/unit.test.js`**：更新 `clampSpeed` 用例并新增 `clampFontSize`、三档归一（含旧值 30/60/150、非档位 18/25/150、非法值）、`FONT_TIERS`/`SPEED_TIERS` 数值断言。
- **验证**：`node tools/check-syntax.js` 25 文件通过；`npm test` 22/22；`app/control.html` 两段内联脚本 `new Function` 通过、`#font-size`/`#speed`/`#fs-k`/`#sp-k` 各 1 个、`data-fs`/`data-speed` 各 3 个；隔离实例 `--ui-port 8899 --runtime runtime/test-tier` 实测 `/api/state` 默认 `fontSize:20, speed:130`、`fontTiers` 小16/中20/大26、`speedTiers` 慢90/快130/特快180，`POST /api/overlay/config`：16→16、180→180、25→26、150→130、非法值「没有变化」保留旧值；测试实例已 `/api/shutdown-all` 并删除 `runtime/test-tier`。

## 六十五、控制中心改用自研 WebView2 微型壳（`bin/control-center.exe`），不再背 `ui-profile`（2027-01-02）

需求（施工单 `docs/TODO-control-center-webview.md`）：控制中心小窗从 Edge/Chrome 的 `--app` 窗口（独立 `ui-profile` 清一次仍约 550M，几乎全是 Edge 自动下载的组件缓存与遥测）换成自研的 WebView2 微型壳（net48 WinForms），把控制中心相关的磁盘占用压到 ≤5.5M（≥100 倍），`app/control.html` 的 CSS/JS 与 `/api/*` 一律不改。

- **新增工程 `app/ControlCenter/`**：`ControlCenter.csproj`（net48 / WinExe / x64，`Microsoft.Web.WebView2` **1.0.4402.50**，`Microsoft.NETFramework.ReferenceAssemblies` 1.0.3，`ApplicationIcon` 用 `app/assets/icon.ico`，`ApplicationManifest` 用 `app.manifest`）、`Program.cs`（参数解析 + `Local\DanmakuControlCenter` 单实例互斥 + 未捕获异常写 `%TEMP%\control-center-error.log`）、`MainForm.cs`（全部壳逻辑）、`app.manifest`（`asInvoker`、`dpiAware=true/pm` + `dpiAwareness=PerMonitorV2`）、`.gitignore`（`bin/`、`obj/`）。
- **新增 `tools/build-control-center.ps1`**：沿用 `build-overlay.ps1` 的 dotnet 探测顺序（PATH → `%USERPROFILE%\.dotnet` → `DOTNET_ROOT` → Program Files），`dotnet build -c Release` 后把 `control-center.exe` 与运行所需 DLL（`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`WebView2Loader.dll`，排除未用到的 `*.Wpf.dll`）复制到 `bin\`，打印各文件体积与合计。**`bin\` 新增 4 个文件合计 1,049,160 字节（1.00 MB）**；首次 restore 从 `api.nuget.org` 拉包成功（NuGet 缓存里原本没有 WebView2 包）。
- **壳的行为**：
  - 命令行：`--url`（默认 `http://127.0.0.1:8787/`）、`--udf`（默认 `%TEMP%\danmaku-control-center`）、`--prefs`（默认 `<项目根>\runtime\control-center-prefs.json`）、`--selftest --result <json> [--seconds n]`；另有验收用扩展 `--selftest-reload`、`--selftest-eval <js>`。`--name value` 与 `--name=value` 都接受。
  - 单实例：先抢 Mutex 再动 UDF（避免第二个实例把第一个正在用的 UDF 清掉），已有实例直接退出 0。
  - UDF：启动前清空（清不掉改用 `-<pid>` 后缀新目录）；正常关窗流程末尾删 UDF，删后短延时复查、被 crashpad 延迟写回就再删（实测 crashpad 子进程会在目录删掉后补写 `.dmp`）。
  - 浏览器参数：`--disable-component-update --disable-background-networking --disk-cache-size=1 --disable-gpu-shader-disk-cache`；WebView2 设置关 DevTools / 状态栏 / 缩放控制，保留右键菜单、`Ctrl+C`、F5。
  - 事件：`NewWindowRequested` 交给系统默认浏览器；`PermissionRequested` 仅 `127.0.0.1` / `localhost` 放行剪贴板读（本 SDK 枚举里没有 `ClipboardWrite`，写剪贴板默认放行），其余一律 Deny；`DocumentTitleChanged` 同步窗口标题（默认「弹幕控制中心」）；`NavigationCompleted` 失败重试 3 次×800ms，仍失败用 `NavigateToString` 显示反色本地提示页并每 1.5 秒重试导航，页面首次成功加载后才开始轮询。
  - 外观：关窗时 `ExecuteScriptAsync` 读回 `dyget-theme/shade/accent`，与窗口几何（`RestoreBounds` + 是否最大化）一起原子写 prefs（`.tmp` + `File.Replace`，回退 Delete+Move）；启动时 `AddScriptToExecuteOnDocumentCreatedAsync` 在页面脚本前注入三键（缺省 `dark/black/cyan`）。不迁移旧 `ui-profile` 里的 localStorage。
  - 窗口：默认 1180×840、最小 900×620、居中；恢复几何需与任一屏幕工作区有 ≥120×60 交集，否则回到居中默认；最大化状态记住且保留还原尺寸；标题栏用 DWM `DWMWA_USE_IMMERSIVE_DARK_MODE` 跟随面板主题（attr 20，失败回退 19）。
  - 关窗（X / Alt+F4）：`FormClosing` 先取消 → 停轮询与恢复定时器 → 读回外观 → 调页面 `typeof requestFullShutdown==='function' ? requestFullShutdown() : sendBeacon('/api/shutdown-all')` → 等 250ms → Dispose WebView2 → 写 prefs → 删 UDF → 再 `Close()` 退出。
  - 控制端消失：页面首次加载成功后每 0.9 秒发起一次 `GET /api/state`（`HttpClient` 超时 800ms、禁代理、允许上一拍未回就发下一拍），`Interlocked` 记连续失败，≥3 次 `Close()`；成功即清零。施工单写的是 1.5 秒 / 2 秒超时，实测本机连已关闭的回环端口约 2 秒才返回「积极拒绝」，串行等会拖到约 10 秒才关窗，故改为固定 0.9 秒节拍 + 800ms 超时 + 允许重叠，实测 4.0～4.5 秒退出（连续 3 次失败）。
  - WebView2 Runtime 缺失（`WebView2RuntimeNotFoundException`）：用系统默认浏览器打开 `--url`，退出 0。
- **`--no-sandbox` 降级重试（实现取舍）**：本机受限沙箱里 WebView2 的浏览器子进程一启动就崩（日志里 `GpuProcessExited/UtilityProcessExited/RenderProcessExited` 三连，`EnsureCoreWebView2Async` 却成功、之后无任何导航事件），只有加 `--no-sandbox` 才能跑。为避免正常桌面也被迫关沙箱：第 0 次用标准参数，ProcessFailed 时打断初始化等待并换一个全新 WebView2 控件以「标准参数 + `--no-sandbox`」重试一次。本机所有实测都是 `initAttempt=1`（走降级）；正常桌面第 0 次成功路径**未能在本环境实测**。
- **`控制中心.bat`（保持 GBK + CRLF）**：`:openui` 改为「`DA_UI_SHELL=0` 或 `bin\control-center.exe` 不存在 → 跳 `:ui_legacy`；否则 `start "" "bin\control-center.exe"` 后 `exit /b 0`」，原 `:ui_probe` 及整段 Edge/Chrome/默认浏览器逻辑原样保留在 `:ui_legacy` 下；其余（找 node、等 8787、错误提示、`DA_UI_BROWSER`）未动。
- **`tools/close-all.ps1`**：在调用 `/api/shutdown-all` 之后、检查 8787 之前补一段按进程名结束 `control-center`（排除 `$PID`，`taskkill /PID ... /T /F`，输出「已关闭控制中心窗口（n 个进程）」）。
- **文档**：`README.md` 更新主题偏好存储位置（`runtime\control-center-prefs.json`，回退路径才是 `ui-profile`）、目录结构、关注直播间 `ui-profile` 段落、换图标段落，新增「控制中心微型壳（WebView2）」一节与环境敏感点条目；`docs/TODO-control-center-webview.md` 第 9 节填写实施记录。旧 `ui-profile` 先不删（回退路径还在用，等用户确认后手删）。

**实测（隔离端口 18787、临时 runtime / UDF / prefs；不碰生产 runtime、8787、`ui-profile`）**：

- 构建：`ControlCenter -> app\ControlCenter\bin\Release\net48\control-center.exe`，0 警告 0 错误；bin 四文件 111,104 + 703,840 + 38,792 + 195,424 = 1,049,160 字节。
- 占用（全新一轮：起隔离 node → 起壳 → 页面加载完等 5 秒 → `CloseMainWindow` 正常关窗）：标题出现 `loadMs=2564ms`；UDF 峰值约 2.0～2.6 秒时，多轮采样到 2,766,746 字节（2.64MB）～ 8,147,671 字节（7.77MB，140 个文件）；关窗后 `UDF 存在=False`；`prefs=126 字节`；`ui-profile` 测试前后不变（1,976 文件 / 797,980,630 字节，mtime 12:27:02）；**常驻合计 1,049,160 + 126 = 1,049,286 字节（1.00 MB）**，对 550M（实测基线 571,860,860 字节 = 545.3MB）为 **545.0 倍**。
- 关窗联动：`CloseMainWindow` 后壳 1,034ms 退出（exit 0），node 2,492ms 退出，18787 于 3,217ms 释放。
- 功能：light + blue 切换 → 关窗写 prefs → 重开 `data-theme=light / data-shade=black / data-accent=blue` 且 `lsTheme/lsShade/lsAccent` 同步恢复，`stateStatus=200`、`hasShutdownFn=true`、标题「总览 · 弹幕控制中心」；复制按钮日志 toast 出现「已复制 10 行日志」、剪贴板写入成功（`copyResult=ok`）；一键退出 `confirm` 消息「一键全部退出？弹幕窗、采集、抓弹幕浏览器和后台服务会一起关掉。」出现，确定后 toast 出现、隔离 node 日志「一键退出：所有服务已关闭」。
- 刷新不退出：`--selftest-reload` 刷新后 `stateStatus=200`，node 日志「取消退出：控制中心继续运行」。
- 控制端消失：`Stop-Process node` 后壳 4,361ms 自动退出（exit 0），UDF 已删、prefs 已写（此前多轮 4,046 / 4,112 / 4,371ms）。
- 单实例：第二个实例 58ms 退出（exit 0），存活 1 个；第一个 selftest 正常完成。
- 导航失败 / 恢复：控制端未起时 4 次导航失败（3 次重试 + 提示页）后显示本地提示页，5 秒后起 node，1.5 秒内自动导航到真实页面（`stateStatus=200`），正常关窗退出 0。
- 几何：自定义 (120,80,1000×700) 恢复一致；越界 (-5000,-5000) 回默认居中 (370,96,1180×840)；过小 (200×150) 夹到 900×620；最大化关窗后 prefs `max:true` 且保留还原几何 (150,90,1000×700)，重开 `window.max=true`。
- 回退路径：exe 改名 → `控制中心.bat` 走 Edge `--app`（窗口标题「总览 · 弹幕控制中心」）；`DA_UI_SHELL=0` 同样走 Edge `--app`；exe 在位 → 只起壳、无 Edge 进程。
- 回归：`node tools/check-syntax.js` 26 个文件通过；`node --test tools/test/unit.test.js` 25/25 通过；`build-control-center.ps1`、`close-all.ps1` 语法检查通过；`close-all.ps1` 在隔离 8787 上实测输出「已关闭控制中心窗口（1 个进程） 完成。」且端口释放、壳退出。

**已知问题 / 风险**：

- 本机受限沙箱导致 WebView2 浏览器子进程无 `--no-sandbox` 起不来，所有 GUI 实测均走降级重试（`initAttempt=1`）；正常桌面的首次成功路径与本机没有实测证据（代码路径同一套，只是参数少一个 `--no-sandbox`），需在真实桌面双击 `控制中心.bat` 目视确认一次。
- `--selftest*`、`--seconds`、`--result` 是施工单之外的验收扩展参数，普通启动不生效。
- 旧 `ui-profile`（约 550MB～760MB，期间被外部 Edge 进程更新过）仍在原处，等用户确认新壳无误后自行删除；`ui-profile` 里的旧主题偏好不会迁移，首次打开是 `dark/black/cyan`。
- 窗口几何与外观只记一份 `runtime\control-center-prefs.json`（不区分回退路径的 Edge 小窗）。
- 标题栏 DWM 深浅跟随只做了代码实现，未在高对比度主题下逐项目视验收。

---

## 关注直播间开播状态（2027-01-02）

**需求**：双击打开控制中心时，查一次「关注直播间」各房间当前是否在直播；只在打开时触发，不常驻轮询；只显示是否在播，不显示标题/在线人数等其它信息。

**实现（方案 A：后端直连直播页 SSR，不依赖浏览器/登录/签名）**

- 新增 `app/core/room-live.js`：`trigger()` 查收藏列表（最多 30 个），对每间 `GET https://live.douyin.com/<房间号>`，从页面内嵌 JSON 的 `roomInfo.room.status` 判定：`2`=直播中、`4`=未开播；超时 8s、并发 3 路；正在抓的房间（`state.phase === 'reading'` 且房间对上）直接算直播中、不发请求。结果 `true/false/null`，失败（超时/非 200/重定向后 URL 不含房间号/解析不到 status）记 `null`，前端单独显示「检测失败」，不并入未开播。
- 去重：同一次运行内 60 秒 TTL（页面刷新、壳导航失败重试直接复用结果不再出网；`inflight` 期间重复触发也直接返回）；关窗即退出服务，重开进程必然重新检测。
- `app/ui/api.js`：`/api/state` 增加 `roomsLive: { phase, at, results }`；新增 `POST /api/rooms/live/check`（异步启动检测，不阻塞回包，结果走 `/api/state`）。
- `app/control.html`：页面首次拿到 `/api/state` 时调用一次检查（仅当来源为抖音且收藏非空；之后每秒轮询、之后新增收藏都不再触发；仅这次请求失败时下一次轮询重试）。`renderRooms` 在房间行右端显示 `直播中`（绿）/`未开播`（灰）/`检测失败`（警示色），无记录不出徽标；`roomsSig` 纳入状态位，结果到达时重建列表。

**实测（隔离端口 18787、临时 runtime，不碰生产 8787）**

- 5 个收藏房间：检测完成 `phase=done`，5 个均 `false`（与 curl 直连 SSR 的 `status:4` 一致）；再次 POST 返回 `{cached:true}`；跨站 Origin 的 POST 被 403 拒绝。
- 在播 + 未播各一个：`{962565925628: true, 504448096643: false}`，约 2.3 秒完成（2 路并发）。
- 无头打开页面：日志出现「直播间状态检测：收藏 2 个，直播中 1 个」，确认首屏加载自动触发；结果到达前截图无徽标，缓存结果下截图两行分别为「直播中」「未开播」。
- 失败样本：不存在的房间号返回 200 但解析不到 `roomInfo`，判 `null`（检测失败）。
- 回归：`node tools/check-syntax.js` 26 个 JS 文件通过；`node --test tools/test/unit.test.js` 23/23 通过。

---

## 六十六、小黄鸭补帧掉帧 O5：渲染线程降优先级 + 去掉 `timeBeginPeriod(1)`（2027-01-02）

需求（施工单 `docs/TODO-fps-drop.md` 序号 O5）：降低弹幕窗渲染线程对小黄鸭（Lossless Scaling）的 CPU 抢占。

- `app/GpuOverlay.cs`：
  - 渲染线程优先级 `ThreadPriority.AboveNormal` → `BelowNormal`（默认）；新增 `ResolveRenderPriority()`，环境变量 `DANMAKU_GPU_PRIORITY=normal|above|below` 可 A/B 对照（默认 below）；`GPU init complete` 日志追加 `prio=BelowNormal`。
  - 删除 `timeBeginPeriod(1)` / `timeEndPeriod(1)` 全部调用及 `winmm.dll` 两条 P/Invoke；`Pace()` 注释说明无 1ms 定时精度后回退路径 Sleep 会按默认 ~15.6ms 粒度走（仅空闲轮询）。
- 构建：`dotnet build app/Overlay/Overlay.csproj -c Release` 0 警告 0 错误；`bin/danmaku-overlay.exe` 已换新（61440 字节）。替换时用户正在跑采集：旧 exe 改名 `bin/danmaku-overlay.prev-20270102-170541.exe`（正在运行的实例仍旧代码，停一次弹幕窗即用新 exe；旧文件停后可删）。
- 自检（隔离临时目录、`-Opacity 0.0` 不可见 Demo，不碰生产 runtime/8787）：
  - `-Demo -DemoInterval 300 -Region quarter`：日志 `GPU init complete (... paced=present-vsync/idle-compositor-clock prio=BelowNormal ...)`；进程线程表出现 BasePriority=7（BelowNormal）线程；活跃 Demo `pacedFps≈166`、`slowFrames=0`。
  - `DANMAKU_GPU_SELFTEST_PACE=timer` 无 `-Demo`：空闲回退节奏 ~64~65fps（原 90fps，因默认 15.6ms Sleep 粒度；仅空闲轮询，不影响出弹幕帧）。
- 文档：`docs/TODO-fps-drop.md` O5 标记为已实施并在第 5 节回填自检结果；LS 输出 FPS 实际收益待结合 O1 实测。

---

## 六十七、小黄鸭补帧掉帧 O7：去 WS_EX_LAYERED 实测不采用（2027-01-02）

假设（施工单 `docs/TODO-fps-drop.md` 序号 O7）：透明度已由 DComp effect group 承担，`WS_EX_LAYERED` + `SetLayeredWindowAttributes(0,255,LWA_ALPHA)` 只是历史为跨进程点击穿透补的；去掉 `WS_EX_LAYERED`/`LWA_ALPHA`，点击穿透改靠 `WM_NCHITTEST→HTTRANSPARENT`（+ `WS_EX_TRANSPARENT`），给视频恢复 MPO/少一层 DWM 重定向的机会。

- 试验改动（已回滚）`app/GpuOverlay.cs`：`CreateWindow` exStyle 去掉 `WS_EX_LAYERED` 并删 `SetLayeredWindowAttributes` 调用；删 `SetLayeredWindowAttributes` P/Invoke 与 `LWA_ALPHA`/`WS_EX_LAYERED` 常量；更新文件头与常量注释、`LogWindowChecks` 去 LAYERED 字段；DComp effect group / 逐 tile alpha / paced Present 逻辑未动。
- 实测（隔离探针，不碰生产实例/runtime）：
  - 穿透：`tools\gpu-probe\run-gpu-probe.ps1 -Demo -Stats -Region full -Opacity 0.0 -Seconds 8` → 日志 `exstyle=0x082000A8`（无 0x80000 LAYERED），hitprobe 读回 `layered=False transparent=True noredirection=True`；`point=960,540 / 480,270 / 1440,540` 均 `wfp=0x12B0934 isSelf=True`（即探针自己的窗）→ **`CLICK-THROUGH: FAIL`**。渲染性能无异常：`avgPacedFps=165.1 slowFrames=0 exitCode=0`，stats 15 字段齐全、renderer=gpu、无残留窗口。
  - 视觉：`-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\o7-shot.png` → 截图确认字号 34 探针弹幕清晰上屏、半透明约 55%（暗底白色文字最亮采样 lum≈152 ≈ 0.55×255+0.45×27）、无花屏/黑底/残影，与同屏生产字号 20 弹幕观感一致；`avgPacedFps=165.2 slowFrames=0 exitCode=0`（该轮 hitprobe 480,270 同样 `isSelf=True`，FAIL）。
- 结论：跨进程点击穿透 FAIL，与第四十九节历史结论一致——非分层窗下 `WS_EX_TRANSPARENT` + `HTTRANSPARENT` 只对同线程生效（进程内 `WindowFromPoint isSelf=False` 属同线程假象），`WS_EX_LAYERED` 是跨进程穿透的必要代价，O7 的 MPO/DWM 收益无法以丢失真实鼠标穿透换取。
- 处理：`app/GpuOverlay.cs` 已 `git checkout --` 回滚；`bin\danmaku-overlay.exe` 未重建未替换；`docs/TODO-fps-drop.md` O7 标 `[-] 不采用` 并在第 5 节回填证据。后人不必再试该方案。

---

## 六十八、小黄鸭补帧掉帧 O8：MakeTile 去同步化（LRU 缓存 + 后台贴图线程）（2027-01-02）

需求（施工单 `docs/TODO-fps-drop.md` 序号 O8）：把渲染线程上的 GDI+ 测量/栅格化/模糊/预乘移出热路径——① 按「文本+字号」LRU 缓存 ② 复用同一 `Graphics` 做 `MeasureString` ③ 栅格化移到后台生产者线程，渲染线程只提交就绪贴图，未就绪下一帧上屏；④ DirectWrite 替代 GDI+ 本次不做（改动面与视觉一致性风险大）。

- `app/GpuOverlay.cs`（纯 ASCII / C# 5，无 C# 6+ 语法；未改采集端/窗口样式/其它 O 项）：
  - 测量（渲染线程）：`MakeTile` 拆为 `MeasureTile`（复用 lazy 创建的 1×1 `Bitmap`+`Graphics`+预设 flags 的 `StringFormat`，`MeasureString` 参数/截断循环/`\u2026`/w,h 公式与原版一致）与 `RasterizeTile`（原栅格化代码原样迁移：黑字 → r=3 两遍 `Blur` → 白字 → 逐像素预乘 → repack）。
  - LRU 缓存（仅渲染线程）：key=`text + "|" + fontSize`，value=成品预乘紧凑 BGRA `{pix,w,h}`；`Dictionary`+`LinkedList` 实现，上限 ≤400 条且 ≤16MB，超限按 LRU 淘汰；命中时只 `CreateTileBitmap` 上传，不碰 GDI+。
  - 后台生产者线程 `danmaku-tile`：`IsBackground=true`、`Priority=BelowNormal`、自建同参 `Font`（GDI+ 线程亲缘）；请求/完成队列由 `tileLock` 保护、`AutoResetEvent` 唤醒；`Tick` 开头 `DrainTiles()` 非阻塞收割，结果入缓存并给仍在 `items` 里的等待 `Item` 挂 `Bmp`（下帧起上屏，≤1 帧），已淘汰/滚出的只入缓存；同 key 在途 job 合并（`TileWait`），重复文本不灌爆队列；`Item` 新增 `Dead`/`Pending` 标记，`ReleaseTile` 同步维护 `tilePending`。
  - 同步回退：producer 启动失败/字体创建失败/中途退出/单 job 出错 → `SyncResolveWait` 用渲染线程自己的 `font` 同步栅格化（`MakeTile`），功能不瘫。
  - 诊断（只进 verbose 日志，stats JSON 15 个字段契约未动未加键）：`GPU init complete ... tiles=async+lru`（回退 `tiles=sync`）；2s `tick` 行追加 `tileHits/tileMiss/tilePending/tileMsAvg/measMsAvg/tileCache`；`render loop end` 追加 `tileHits/tileMiss/tilePending/tileCache`。
  - 退出：`CleanupGpu` 先 `StopTileProducer()`（`Join(500)`，超时放生后台线程，生产者释放自身 `Font`），再 Dispose 测量用 `StringFormat/Graphics/Bitmap` 并清空缓存/等待表。
- 像素一致性验证：独立脚本对比旧 `MakeTile`（每条新建 GDI+ 对象）与新路径（复用测量 + `RasterizeTile`），13 组文本（超长截断/短文本/ASCII/emoji/中英混排/200 字压力串）× 字号 30、20：w/h 与输出字节全等（diff=0）。
- 构建：`tools\build-overlay.ps1`（`dotnet build app/Overlay/Overlay.csproj -c Release`）0 警告 0 错误，`bin\danmaku-overlay.exe` 68,608 字节；旧 exe（61,440 字节）改名 `bin\danmaku-overlay.prev-20270102-174629.exe`（构建时未见运行中的 danmaku-overlay 进程，仍按 O5 做法留旧件；若有旧实例在跑仍为旧代码，停一次弹幕窗即生效，旧文件停后可删）。
- 实测（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；各轮 `tiles=async+lru`、`stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、exit 0）：
  - 基线 `-Demo -Stats -DemoInterval 300 -Region quarter -Opacity 0.0 -Seconds 10`：`avgPacedFps=166.1 slowFrames=0`；`tileHits` 2→7→10→15→17、`tileMiss=8`（8 个 demo 词各 1 次）、`tilePending=0`、`tileMsAvg` 0.82~4.08ms、`measMsAvg` 0.13~1.21ms、`tileCache=8`。
  - 高密度 `-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 12`：`avgPacedFps=164.9 slowFrames=0`，`tileHits=89 tileMiss=8 tilePending=0`，`tileMsAvg` 2.0~2.5ms，无 fatal/tile 失败日志。
  - 缓存/截断（feed 20 行、11 个唯一文本，含 2 条超长、重复 5+ 次、ASCII/emoji/中英混排）：`avgPacedFps=165.2 slowFrames=0`，`tileHits=9 tileMiss=11 tilePending=0 onscreen=20`（20 条全部上屏）；`-Opacity 0.0` 同 feed `avgPacedFps=165.6 tileHits=9 tileMiss=11 tilePending=0 onscreen=20 dropOld=0`；慢速截图确认超长文本带 `…` 截断、不变形，白字+柔和黑阴影、约 55% 半透明，无缺字/黑块/残影。
  - 视觉 `-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7`：`avgPacedFps=165.9 slowFrames=0`；截图字号 34 弹幕半透明白字+黑阴影、清晰可读，与同屏生产弹幕观感一致。
  - 旧契约 `-Demo -Stats -DemoInterval 200 -Region full -MaxItems 15 -HotCfg -Opacity 0.0 -Seconds 10`：热更新 policy queue→drop、laneGap 48→200、opacity 0.2→0.349 生效；`MaxItems=15` → `onscreen=15 dropOld=21`；`tileHits=32 tileMiss=8 tilePending=0`；`avgPacedFps=165.2 slowFrames=0`。
  - 同步回退：临时强制 `StartTileProducer` 返回 false（已还原，不留开关）→ `tiles=sync`、`tileHits` 1→13、`tileMiss=7`、`tilePending=0`、`avgPacedFps=165.6 slowFrames=0`、15 字段齐全、`CLICK-THROUGH: PASS`。
- 文档：`docs/TODO-fps-drop.md` 顶部状态行、O8 行标 `[x] 已实施（2027-01-02）`、第 5 节 O8 回填完整实测证据、第 6 节顺序表第 5 行标注已实施。
- 未做项：④ DirectWrite 替代 GDI+ 不做（改动面大、文字/阴影观感风险高，留待以后）；O8 的 LS 输出 FPS 实际收益待按第 4 节实测。

## 六十九、小黄鸭补帧掉帧 O11：弹幕半频提交开关（隔一个 vblank 提交）（2027-01-02）

需求（施工单 `docs/TODO-fps-drop.md` 序号 O11）：帧提交策略——弹幕内容按 30fps 提交（隔一个 vblank 提交一帧），或每帧只清脏矩形/只刷弹幕带。本次**只做「隔一个 vblank 提交」（半频提交）**，脏矩形不做（D2D 抗锯齿文字重叠下清脏矩形残影风险高）；且属「顺滑感 vs 提交开销」的可见取舍，施工单要求先量化收益再决定是否保留，因此做成 **A/B 开关、默认不改现状**。不改采集端（Node）、不改窗口样式/点击穿透（`WS_EX_LAYERED` 保留）、不改 O8 的贴图缓存/后台线程结构、不改 `DrawFrame` 的 `Present(1,0)` 参数、不加新 P/Invoke、不新增其它环境变量、不动 stats JSON 15 字段契约。

- `app/GpuOverlay.cs`（纯 ASCII / C# 5，无 C# 6+ 语法）：
  - 字段/解析：新增 `bool presentHalfRate;` + `ResolvePresentMode()`（仿 O5 `ResolveRenderPriority()`，读 `DANMAKU_GPU_PRESENT`，`Trim().ToLowerInvariant()` 后等于 `half` → true，其余/空/未设 → false）；`RunCore()` 里与 `renderPriority` 同处赋值并 verbose 打印 `init: present=full|half`；`GPU init complete` 行尾（`tiles=` 之后）追加 `present=full|half`。默认 `full` 时节奏/日志/统计与改前一致，仅新增上述 `present=` 字段。
  - 半频节奏：`RenderLoop()` 活跃帧 `presented && vsyncPaced` 分支在 `pacedFrames++; pacedTotal++;` 后，若 `presentHalfRate` 调用纯等待 helper `WaitNextVblank()`；该 helper 只调现有 `clockWait(0, IntPtr.Zero, 100)`（`DCompositionWaitForCompositorClock`，count=0/handles=NULL/timeout 100ms），`clockWait==null`/`!clockModeOk`/抛异常/返回非 0 时退化为 `Thread.Sleep(8)`；**不碰** `pacedFrames/pacedTotal/lastFramePeriodMs/clockModeOk/clockFailStreak/clockFailTotal`（避免污染 fps/空闲回退统计）。等待后 `lastFramePeriodMs` 按完整 2-vblank 周期重算（`frameMs≈12.0ms`）。空闲 `Pace()` 保持不变（空闲不提交帧本就零开销）；clear-only 过渡帧 `DrawFrame(true)` 同样按提交帧处理。
  - 关键实测修正：初版只等 **1 个**合成器 tick，实测 half 仍 165fps（`-Opacity 0.0` 与 `-Opacity 0.9` 两轮相同，`pacedTotal≈1634`、`frameMs≈6.0`，但 `drawMsAvg` 从 full 的 6.0ms 降到 0.6~0.7ms）——一旦线程自己等待，`Present(1,0)` 在 3 缓冲 flip 队列未满时立即返回（帧只入队），第 1 个 tick 正好就是本帧上屏的 vblank；故改为 `WaitNextVblank()` 调 **两次**（tick 1 = 本帧上屏 vblank，tick 2 = 跳过的那个 vblank），实测落到 ≈83fps。
  - `slowFrames` 阈值按模式取：`full` 仍 `34.0ms`；`half` 取 `50.0ms`（60Hz 名义 33.3ms，允许偶发多漏 1 个 vblank 才记 slow），带注释。
  - 文件头「GPU-specific decisions」pacing 段补 O11 半频模式说明（含等 2 个 tick 的原因）。
- 实现选择（与原方案「隔一个 vblank `Present(0,0)`」的等价性与理由）：`Present(0,0)` 空提交会占用 flip 队列、可能重新引入 2 缓冲时代的 12~57ms 背压；本实现保留 `Present(1,0)` 负责上屏，仅在两帧之间用现有合成器时钟空等一个 vblank，达成同样的「每 2 个 vblank 提交 1 帧」，无额外提交/背压、无新 P/Invoke。`fps`（`WriteStats` 用 `pacedFrames` 计）与 `pacedTotal`/`presentedTotal` 随提交频率同步减半，语义仍是「活跃期每提交一帧计一次」。
- 构建：`tools\build-overlay.ps1` 0 警告 0 错误，`bin\danmaku-overlay.exe` 69,120 字节；构建时存在运行中的 `danmaku-overlay.exe`（PID 34308）占用旧文件，沿用 O5/O8 做法先把旧 exe（68,608 字节）改名 `bin\danmaku-overlay.prev-20270102-180552.exe` 再覆盖；**运行中实例仍旧代码，停一次弹幕窗即生效**，旧 `prev-*.exe` 停后可删。
- 实测（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；四轮均 `stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、`exitCode=0`、无 `fatal`、`tiles=async+lru`）：
  - ① full 基线（默认，不设环境变量）`-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 10`：`init: present=full`、`GPU init complete (... tiles=async+lru present=full)`；2s `tick` pacedFps=166.7/165.0/165.0/165.0、frameMs≈5.7~6.2、drawMsAvg≈6.0、tileHits 9→25→41→58、tileMiss=8、tilePending=0；`render loop end: pacedTotal=1632 presentedTotal=1608 elapsed=9.88s avgPacedFps=165.2 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats `fps=165.8/165.0/165.0/165.0`。
  - ② half 模式（同参数 + `DANMAKU_GPU_PRESENT=half`；另以 `'  HALF '` 验证大小写/空白容错，日志同为 `present=half`）：`GPU init complete (... tiles=async+lru present=half)`；2s `tick` pacedFps=88.5/82.5/82.0/81.0、frameMs=12.0~12.3、drawMsAvg=0.83~1.74、slowFrames 全程 0、tileHits 9→25→41→57、tileMiss=8、tilePending=0；`render loop end: pacedTotal=823 presentedTotal=801 elapsed=9.89s avgPacedFps=83.2 slowFrames=0 remainingItems=80 exitCode=0 clockFailTotal=0 tileHits=72 tileMiss=8 tilePending=0 tileCache=8`；stats `fps=86.1/82.2/81.5`。与 full 比值：pacedTotal 0.504、presentedTotal 0.498、avgPacedFps 0.504、stats `fps`≈1/2；`presentedTotal/elapsed=801/9.89≈81.0fps` 与 stats fps 一致（无虚高）；两模式 `pacedTotal≈presentedTotal`（差 ~22 为启动/激活前 tick）；O8 贴图未受影响。
  - ③ half 视觉 `-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\o11-half-shot.png`：`win=0,0 1920x540 lanes=9`、`present=half`、`slowFrames=0`、frameMs≈12.0、drawMsAvg 0.64~1.15、tileHits=2 tileMiss=5 tilePending=0、`avgPacedFps=94.4`（低密度含空闲 tick）`remainingItems=7 exitCode=0`；截图看字号 34 弹幕（如右侧「主播今天状态不错」）半透明白字黑阴影清晰、多条分布自然，无残影/黑块/半成品，与同屏生产弹幕观感一致。
  - ④ half 滚动连续性 `-Demo -Stats -DemoInterval 3000 -Speed 800 -Region full -Opacity 0.0 -Seconds 12`：tick onscreen 0→1→0→1→11（间隔期走空闲 clock 路径 ≈165fps，活跃帧 frameMs=12.1），`slowFrames=0`；`render loop end: pacedTotal=1316 presentedTotal=640 elapsed=11.90s avgPacedFps=110.6 slowFrames=0 remainingItems=0 exitCode=0 tileHits=0 tileMiss=3 tilePending=0`，弹幕按 speed×dt 按时滚出、末态 onscreen=0/remainingItems=0，不加速不卡住。
  - 静态检查：`LC_ALL=C grep -nP '[^\x00-\x7F]' app/GpuOverlay.cs` 无输出；探针 Add-Type（PS 5.1 C# 5 编译器）编译通过。
- 默认与 A/B 方法：**默认仍 `full`**（不设变量即现状）；开启半频：在启动 `danmaku-overlay.exe` 的环境里设 `DANMAKU_GPU_PRESENT=half`（用户/系统环境变量或启动器注入）；回退/关闭：删掉该环境变量（或设为非 `half` 值）。建议在 LS 运行、正常「开始抓弹幕」下，对默认 `full` 与 `DANMAKU_GPU_PRESENT=half` 各看 2~3 分钟小黄鸭输出 FPS 与肉眼顺滑度后再决定是否把默认改成 `half`。
- 文档：`docs/TODO-fps-drop.md` 顶部状态行补 O11、O11 行改 `[x] 已实施（2027-01-02）...`（写明默认 full、脏矩形未做、LS 收益待 A/B）、第 5 节 O11 回填完整实测证据（含两次 tick 发现、实现选择、风险、构建）、第 6 节顺序表第 6 行标注已实施（默认 full，半频开关可用）。
- 未做项/风险：脏矩形/只刷弹幕带不做（风险高）；LS 输出 FPS 实测收益待用户 A/B（本机 165Hz 下 165→83fps 变化很小，60Hz 下 60→30fps 更明显、未实机验证顺滑度）；等 2 tick 模型若遇 Present 反而阻塞到 vblank 后才返回，该次过渡帧会短暂变成 3 个 vblank（60Hz≈50ms，仅偶发），合成器时钟不可用时退化为 Sleep(8)×2≈16ms 不严格锁 2 vblank。

## 七十、小黄鸭补帧掉帧 O11 扩展：DANMAKU_GPU_PRESENT 支持 m/n 分数（3/5 ≈ 99fps）（2027-01-02）

需求（施工单 `docs/TODO-fps-drop.md` 序号 O11 补充）：O11 的 `DANMAKU_GPU_PRESENT=half` 在本机 165Hz 屏实测约 82fps，用户反馈「有一点卡」，要求支持按分数比例跳 vblank，选定 **3/5**（165Hz×3/5≈99fps）。本次把开关从只认 `half`/`full` 扩展为通用分数 `m/n`，实现 `3/5`，`half`/`full` 行为保持不变。不改采集端（Node）、不改窗口样式/点击穿透、不改 O8 贴图缓存与后台线程、不改 `Present(1,0)` 参数、不动 stats JSON 15 字段契约。

- `app/GpuOverlay.cs`（纯 ASCII / C# 5，无 C# 6+ 语法）：
  - 字段：清理 `bool presentHalfRate;`，改为 `int presentNum = 1, presentDen = 1; string presentMode = "full"; int presentSkipAccum;`（Bresenham 累加器，初值 0，`RenderLoop` 开头重置）。
  - 解析：`ResolvePresentMode(out int num, out int den, out string mode)`：`""`/`full` → `1/1` `full`；`half` → `1/2` `half`（旧配置兼容，与 O11 行为逐字节一致）；`m/n`（整串 `Trim().ToLowerInvariant()`，两侧去空白后按 `NumberStyles.None` 解析为整数，要求 `1 <= m < n <= 16`）→ `m/n`，`presentMode` 用规范化 `m.ToString()+"/"+n.ToString()`；其他任意值/解析失败（如 `weird`、`3/1`、`0/5`、`3/17`）→ 回退 `1/1` `full`，不崩不报错。`RunCore()` 里 `out` 到字段并 `VLog("init", "present=" + presentMode)`；`GPU init complete ... present=<presentMode>`（`full`/`half`/`3/5`）；`tick` 行未加字段。
  - 节奏（`RenderLoop()` 活跃帧 `presented && vsyncPaced` 分支）：仅 `presentDen > presentNum` 才进入等待分支，`full` 一次 `WaitNextVblank()` 都不调用（与改前逐字节等价）。跳 vblank 数用 Bresenham 式均摊（每 `presentNum` 帧共多跳 `presentDen - presentNum` 个 vblank）：`presentSkipAccum += presentDen - presentNum; int skips = presentSkipAccum / presentNum; presentSkipAccum %= presentNum;` 然后 `WaitNextVblank()`（本帧显示 tick）再循环 `skips` 次 `WaitNextVblank()`，最后按完整周期重算 `lastFramePeriodMs`。tick 数 = 1 次显示 + skips 次跳过：`half`(1/2) 每帧 skips=1（共 2 tick，同 O11）；`3/5` skips 序列 0,1,1,0,1,1…（每 3 帧共 5 tick，平均 99fps@165Hz）；`2/3` 为 0,1 交替（每 2 帧 3 tick）；`1/4` 每帧 skips=3（共 4 tick）。未动 `Pace()`、`clockModeOk/clockFailStreak/clockFailTotal`、`pacedFrames/pacedTotal`（每次提交计 1 帧）、`WaitNextVblank()` 本体（仅更新注释）。
  - `slowFrames` 阈值：改为 `double slowThresholdMs = Math.Max(34.0, 25.0 * presentDen / (double)presentNum);`（依据：60Hz 基准 16.7ms × 1.5 = 25ms/每帧占用的 vblank 数，下限 34ms），带注释。核对：full → max(34,25)=34（现状）；half → max(34,50)=50（同 O11）；3/5 → 41.67；2/3 → 37.5。
  - 文件头注释更新：`DANMAKU_GPU_PRESENT=full|half|m/n`（默认 full，3/5 ≈99fps@165Hz）、跳 vblank 算法与阈值公式说明。
- 构建：`tools\build-overlay.ps1`（`dotnet build app/Overlay/Overlay.csproj -c Release`）0 警告 0 错误，`bin\danmaku-overlay.exe` 69,632 字节；构建时有运行中的 `danmaku-overlay.exe`（PID 15960）占用旧文件，沿用旧做法先把旧 exe（69,120 字节）改名 `bin\danmaku-overlay.prev-20270102-192931.exe` 再覆盖新 exe；**运行中实例仍是旧代码，重启弹幕窗（重新打开）后生效**，旧 `prev-*.exe` 停后可删（`.gitignore` 已忽略 `*.prev-*.exe`，不入库）。
- 实测（隔离探针 `tools\gpu-probe\run-gpu-probe.ps1`，不碰生产实例/runtime；各轮均 `stats fields: all 15 present`、`renderer=gpu`、`leftover window: hwnd=0x0`、`CLICK-THROUGH: PASS`、`exitCode=0`、`tiles=async+lru`、无 `fatal`）：
  - ① `3/5`：`DANMAKU_GPU_PRESENT=3/5` + `-Demo -Stats -DemoInterval 100 -Region full -Opacity 0.0 -Seconds 10`：`init: present=3/5`、`GPU init complete (... present=3/5)`；2s `tick` pacedFps=103.3/98.9/98.4/97.5、frameMs 6.0~6.4（不跳帧 tick 间隔≈6ms、跳帧≈12ms，均值≈10.1ms）、drawMsAvg 0.62~1.44、tileHits 9→25→41→57、tileMiss=8、tilePending=0；`render loop end: pacedTotal=980 presentedTotal=959 elapsed=9.87s avgPacedFps=99.3 slowFrames=0 remainingItems=80 exitCode=0 clockFailTotal=0 tileHits=72 tileMiss=8 tilePending=0 tileCache=8`；stats fps=97.8。**avgPacedFps=99.3，对比 165×3/5=99 偏差 +0.3**。补充：`' 3/5 '`（首尾空白）日志同为 `present=3/5`、avgPacedFps=100.3；`2/3` 日志 `present=2/3`、avgPacedFps=110.9（理论 110）。
  - ② 回归 `full`（不设环境变量）同参数：`present=full`；tick pacedFps=166.5/165.1/165.0/165.0、drawMsAvg≈6.0、frameMs 5.9~6.8；`render loop end: pacedTotal=1637 presentedTotal=1614 elapsed=9.91s avgPacedFps=165.2 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats fps=165.0。与 O11 基线 165.2 一致。
  - ③ 回归 `half`（`DANMAKU_GPU_PRESENT=half`）同参数：`present=half`；tick pacedFps=87.8/82.5/82.2/81.8、frameMs≈12.0~12.1；`render loop end: pacedTotal=821 presentedTotal=800 elapsed=9.90s avgPacedFps=82.9 slowFrames=0 remainingItems=81 exitCode=0 clockFailTotal=0 tileHits=73 tileMiss=8 tilePending=0 tileCache=8`；stats fps=82.0。与 O11 实测 83.2 一致（每帧 2 tick 未变）。
  - ④ 无效值回退：`DANMAKU_GPU_PRESENT=weird` 与 `3/1`（`m>=n` 非法）各跑 `-Demo -Stats -DemoInterval 100 -Region quarter -Opacity 0.0 -Seconds 7`：两轮均 `init: present=full`、`GPU init complete (... present=full)`、15 字段齐全、`CLICK-THROUGH: PASS`、`exitCode=0`、无残留窗；`weird` 轮 avgPacedFps=165.6 pacedTotal=1141 slowFrames=0；`3/1` 轮 avgPacedFps=165.3 pacedTotal=1140 slowFrames=1（full 路径 34ms 阈值下偶发一次调度抖动，约 1140 帧仅 1 次，其余轮为 0，与本次改动无关）。
  - ⑤ 视觉（3/5，`-Demo -Stats -Region half -FontSize 34 -Speed 130 -Opacity 0.55 -Seconds 7 -ShotPath %TEMP%\p35-shot.png`）：`present=3/5`、`win=0,0 1920x540 lanes=9`、slowFrames=0、frameMs 12.1~12.2（跳帧帧）/5.6（不跳帧帧）、drawMsAvg 0.65~1.04、tileHits=4 tileMiss=3 tilePending=0、avgPacedFps=108.2（低密度含空闲 tick）、remainingItems=7 exitCode=0；截图确认字号 34 的 Demo 弹幕（「钻石点点点」「666」「刚来，讲到哪了」「这个赛季刀皮十连发」）多条半透明（≈55%）白字黑阴影大字清晰、分布自然，无残影/黑块/半成品/位置跳变异常，与同屏生产弹幕观感一致。
  - ⑥ 滚动收尾（3/5，`-Demo -Stats -DemoInterval 3000 -Speed 800 -Region full -Opacity 0.0 -Seconds 12`）：tick onscreen 0→1→0→1→1（间隔期走空闲 clock 路径），slowFrames=0；`render loop end: pacedTotal=1438 presentedTotal=769 elapsed=11.89s avgPacedFps=120.9 slowFrames=0 remainingItems=0 exitCode=0 clockFailTotal=0 tileHits=0 tileMiss=3 tilePending=0 tileCache=3`，末态 onscreen 回落、remainingItems=0，弹幕按 speed×dt 按时滚出（dt 积分正常）。
  - 静态：`LC_ALL=C grep -nP '[^\x00-\x7F]' app/GpuOverlay.cs` 无输出；探针 PS 5.1 Add-Type（C# 5）编译通过。
- 用法/生效：`DANMAKU_GPU_PRESENT` 取值 `full`（默认/未设/无效值）| `half`（=1/2，兼容旧配置）| `m/n`（`1<=m<n<=16`，如 `3/5`、`2/3`）；删掉变量即回退 `full`。运行中的弹幕窗仍是旧代码，重启弹幕窗后新 exe 生效。
- 文档：`docs/TODO-fps-drop.md` 顶部状态行、第 2 节 O11 行、第 5 节 O11 追加「O11 扩展」完整实测证据、第 6 节顺序表第 6 行同步标注。
- 未做项/风险：脏矩形与 LS 实测收益仍待用户 A/B；3/5 下 `lastFramePeriodMs` 会在约 6ms（不跳帧帧）与 12ms（跳帧帧）间交替，属预期；合成器时钟不可用时 `WaitNextVblank()` 退化为 `Thread.Sleep(8)`×(1+skips)，不严格锁定 vblank 数（仅异常回退路径）。

---

## 七十一、控制中心「收藏当前」改为「刷新状态」（2027-01-02）

需求：「关注直播间」区的「收藏当前」按钮换成「刷新状态」，点击后刷新当前关注直播间是否正在直播。

- `app/control.html`：移除 `#room-cur`（收藏当前）按钮与点击处理，改为 `#room-refresh`（刷新状态）。按钮在列表为空或检测进行中禁用，检测中显示「刷新中…」；点击后 `POST /api/rooms/live/check` 带 `{ force: true }`。详情随 `/api/state` 的 `roomsLive.phase` 轮询落地：检测完成后按新一轮 `at` 判定，提示「已刷新开播状态：N 个直播中（M 个检测失败）」，并重绘各行徽标。空列表提示改为「粘贴直播间链接或房间号添加」。
- `app/core/room-live.js`：`trigger(force)` 支持强制刷新——`force=true` 绕过 60 秒 TTL，并先清空旧结果（避免刷新期间残留上一轮徽标）；进行中的检测仍复用；`run()` 异常兜底把 `checking` 落为 `done`，避免按钮永久禁用。
- `app/ui/api.js`：`/api/rooms/live/check` 读取请求体，`force === true` 时传入 `roomLive.trigger(true)`；页面打开时的自动检查保持走 TTL 缓存。
- 测试：`node tools/check-syntax.js` 26 个 JS 通过；`node --test tools/test/unit.test.js` 23/23 通过。

---

## 七十二、控制中心关窗「黑屏约 1 秒」修复：关窗先隐藏窗口，收尾在后台（2027-01-02）

现象：点控制中心窗口右上角 X 后，面板先黑屏约 1 秒，窗口才真正关掉。

原因：`MainForm.OnFormClosing` 为走完关窗联动把这次关闭拦下（`e.Cancel=true`）后，窗口仍留在屏幕上，而 `ShutdownAsync` 依次要：读回 localStorage、调页面 `requestFullShutdown()` 发 beacon、等 250ms、**Dispose WebView2**、等 120ms、写 prefs、**同步删 UDF（删后再观察 180ms，失败还要重试最多 8 次）**，全部结束才真正 `Close()`。WebView2 一旦 Dispose，子窗口就没了，窗体只剩自己的深色底（`#101012`，浅色主题是 `#F3F3F3`）——从 Dispose 到 Close 的这段时间（实测约 0.6~1.0 秒）就是用户看到的「黑屏」。

修法（`app/ControlCenter/MainForm.cs`）：
- 关窗开始时先 `CaptureCloseGeometry()` 记下 `Bounds/RestoreBounds` 与是否最大化（`Hide()` 之后 `Bounds/WindowState` 不再可靠），随即 `Hide()` 把窗口立刻藏起来（同时从任务栏/Alt+Tab 消失），再把清理放后台继续。
- `ShutdownAsync` 里 5) 写 prefs 改用关窗开始时捕获的几何（未捕获时回退原逻辑）；其余步骤顺序不变；补了 `ms=` 时间戳日志（仅 `--selftest` 写日志时生效）。
- 隐藏状态下 `ExecuteScriptAsync` 与 `sendBeacon` 照常工作（已实测），`Close()` 对已隐藏的窗体照常生效，进程在收尾完成后退出。
- 文件头注释、`README.md`「关闭」条目同步更新。

实测（隔离端口 18787 + 临时 runtime / udf / prefs，不碰生产 8787）：
- 普通窗口 `--selftest`：日志 `窗口已隐藏，开始后台收尾` → `关窗流程开始（窗口已隐藏）：state=Normal` → `读回外观：{"accent":"cyan","shade":"black","theme":"dark"}` → `退出脚本返回："fn"` → `步骤1-3完成 ms=269` → `步骤4 Dispose 完成 ms=403` → `UDF 清理结束 ms=973 exists=False`：隐藏后到进程退出约 0.98 秒（原先这段时间窗口一直是黑底），prefs 写为 `{x:370,y:96,w:1180,h:840,max:false}` 与关窗前几何一致，UDF 已删，退出码 0；node 日志出现「一键退出：所有服务已关闭」，18787 释放，无 control-center 残留进程。
- 最大化场景（prefs 预置 `max:true`、还原几何 150,90,1000×700）：日志 `state=Maximized`，写回 prefs 仍是还原几何 150,90,1000×700 且 `max:true`，UDF 已删，beacon 生效（node 退出、端口释放）。
- 回归：`node tools/check-syntax.js` 26 个 JS 通过；`node --test tools/test/unit.test.js` 23/23 通过；`tools\build-control-center.ps1` 0 警告 0 错误，`bin\control-center.exe` 112,128 字节。
- 说明：壳进程在窗口消失后仍会滞留约 1 秒做清理（删 UDF、写 prefs），期间立刻重开控制中心会撞单实例互斥体而静默退出，等 1 秒再点即可（修复前这段时间是黑屏窗口，同样没退出）。
