<div align="center">

# 弹幕叠加 · danmaku-overlay

**给直播 / 短剧补帧时弹幕不再糊画面——网页弹幕藏起来，我们自己画。**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4?logo=windows&logoColor=white)](https://www.microsoft.com/windows)
[![Node](https://img.shields.io/badge/Node.js-22%2B-339933?logo=node.js&logoColor=white)](https://nodejs.org)
[![Deps](https://img.shields.io/badge/deps-0-success)](danmaku-overlay/package.json)
[![Stars](https://img.shields.io/github/stars/yuanli88/DY-LS-Dan_mu?style=flat&logo=github)](https://github.com/yuanli88/DY-LS-Dan_mu/stargazers)

[快速开始](#-快速开始) · [工作原理](#-工作原理) · [特性](#-特性) · [已知限制](#-已知限制) · [更多文档](#-更多文档)

</div>

---

## 这是什么

用 [Lossless Scaling](https://store.steampowered.com/app/993090/Lossless_Scaling/)（小黄鸭）补帧时，
画面会越补越糊——它按**整屏变化率**推算运动，而滚动的网页弹幕把变化率顶得很高，
真正的视频画面反而被当成噪声。

这个项目把两件事拆开：

- **画面这半**：网页 / 播放器里的弹幕用 CSS 藏起来（DOM 照常更新但不上屏），小黄鸭只补干净的画面；
- **弹幕这半**：弹幕另走一条通道读出来，由一层**全屏透明、鼠标穿透、常驻置顶**的窗口渲染在画面之上。

补帧算法看到的是干净的视频，弹幕由我们自己画——清晰度和流畅度不再互相拖累。

## ⚙️ 工作原理

```mermaid
flowchart LR
    S["抖音直播间 / 短剧播放器"]
    S -->|"① CSS 藏掉自带弹幕"| V["干净画面 → 小黄鸭补帧"]
    S -->|"② 旁听弹幕流 / 内部接口"| C["采集端（Node.js，零依赖）"]
    C -->|"③ runtime/*.jsonl"| O["弹幕层窗口<br>全屏 · 透明 · 置顶 · 鼠标穿透"]
    O --> V
```

采集端与弹幕窗是两个独立进程，靠 `runtime/` 下的文件通信；同一时刻只跑一个弹幕来源，
控制中心顶栏一键切换。细节见[开发者文档](danmaku-overlay/README.md)。

## ✨ 特性

- 🎬 **补帧不糊弹幕** —— 弹幕和画面彻底分离，小黄鸭（或任意补帧工具）只作用于干净画面
- 🖥️ **独立弹幕层** —— GPU 渲染跟随屏幕刷新率，半屏能挂约 80 条，不设同屏条数上限
- 📡 **双弹幕来源** —— 抖音直播（旁听播放器 WebSocket 弹幕流，protobuf 解码）与短剧播放器（整集预取、按视频时间轴上屏），暂停停走、拖动跟随、切集自动重来
- 🛰️ **不依赖页面 DOM** —— 聊天面板收起、F11 全屏都不影响采集；进房自动关画面弹幕，四档 CSS 清理藏掉送礼条 / 礼物特效 / 顶栏等挡补帧的元素
- 🎛️ **网页控制中心** —— 开始抓弹幕、显示 / 过滤 / 画面清理设置、双来源切换、白天夜间主题，一页搞定
- 📦 **零第三方依赖** —— 只用 Node 内置模块 + 原生 Win32/GPU API，protobuf 解码手写 72 行，不需要 .NET SDK
- 🔒 **纯本地** —— 只监听 `127.0.0.1` 并校验 `Host`/`Origin`，弹幕只落本地文件，不向任何服务器发送数据

## 🚀 快速开始

### 环境要求

| 项       | 说明                                                                 |
| ------- | ------------------------------------------------------------------ |
| 系统      | Windows 10 / 11                                                     |
| Node.js | 22+（用到全局 `fetch` 与 `WebSocket`）                                   |
| 浏览器     | Chrome（抓弹幕走独立 profile 与调试端口 9222，首次需扫码登录）                          |
| 补帧      | 可选，任意工具都行，本工具不依赖它                                                  |

```bash
git clone https://github.com/yuanli88/DY-LS-Dan_mu.git
```

### 抖音直播

1. 双击根目录的 **`控制中心.bat`**（黑窗口把面板打开后自己会关）——只打开控制面板，不会自动拉起浏览器
2. 在面板里点 **打开抖音**，浏览器里挑一个直播间 → 回到面板点 **开始抓弹幕**
   → 弹幕窗出现、弹幕开始滚动，面板运行状态变绿（再点一次，抓弹幕和弹幕窗一起停）
3. 常看的主播把直播间链接或房间号粘到「关注直播间」添加；打开控制中心会自动查一次谁在直播，点 **刷新状态** 可随时重查；之后点条目直接**原地切房**，不新开窗口
4. 区域 / 字号 / 流速 / 透明度在设置页「弹幕显示」卡；关键词与冷却在「过滤」卡；进房整理与画面清理在「直播页整理」卡

### 短剧播放器

1. 双击 `danmaku-overlay/bin/短剧播放器-调试.bat`，带调试端口 9223 启动播放器
2. 打开一集短剧 → 回到面板，顶栏「弹幕来源」切到 **短剧播放器**
3. 点 **开始抓弹幕**：弹幕按视频时间轴上屏，暂停停走、拖动跟随、切集重来，自带弹幕自动隐藏

### 关闭与退出

- 关闭弹幕层按 **`Ctrl + Alt + D`**（它是鼠标穿透的，点不到）
- 不想用了：点面板的 **一键全部退出**，或直接关掉面板窗口——弹幕窗、采集、浏览器和后台服务一起关
- 面板已经关了的话，双击根目录 **`一键关闭.bat`** 兜底

> **主题**：面板侧栏底部「主题」分段控件切白天 / 夜间（默认夜间），选择会记住，下次打开还是那套。

## ⚠️ 已知限制

- **只支持 Windows**：弹幕层是 Win32 + GPU 渲染，没有跨平台版本。
- **只覆盖主屏**：弹幕窗是单窗口覆盖层，多屏时副屏不显示弹幕。
- **只读聊天**：送礼、进场、点赞直接丢弃，画面上只有人说的话；不回放打开弹幕窗之前的旧弹幕。
- **依赖平台内部实现**：抖音依赖 protobuf 字段号（改了就解不出，用 `node app/server.js --wstest 8` 验证）；
  短剧依赖播放器的 Wails 内部接口与 9223 调试端口（用 `node app/server.js --dramatest` 自检）。
- **画面清理只去网页层**：主播烧录进视频流的贴片 / 文字用 CSS 隐藏不掉。
- **直播画面卡顿 / 掉帧**：双显卡笔记本常见原因是浏览器走核显。打开「设置 → 系统 → 屏幕 → 显示卡」，
  找到 Chrome（没有就添加 `chrome.exe`），GPU 首选项改为**高性能**，重启浏览器重新接入。
- **小黄鸭请用窗口捕获**捕获短剧播放器（不要整屏），这样补帧只作用于干净画面。

## 📚 更多文档

| 文档 | 内容 |
|---|---|
| [`danmaku-overlay/README.md`](danmaku-overlay/README.md) | 开发者文档：架构、数据流、配置项、开发命令、编码约束 |
| [`danmaku-overlay/docs/CHANGELOG.md`](danmaku-overlay/docs/CHANGELOG.md) | 设计取舍、踩坑记录、实测数据 |
| [`danmaku-overlay/docs/TODO-drama-danmaku.md`](danmaku-overlay/docs/TODO-drama-danmaku.md) | 短剧弹幕接入的分阶段计划 |
| [`danmaku-overlay/docs/PLAN-control-center.md`](danmaku-overlay/docs/PLAN-control-center.md) | 控制中心改版评审稿与实施记录 |
| [`danmaku-overlay/docs/TODO-review-fixes.md`](danmaku-overlay/docs/TODO-review-fixes.md) | 全项目代码评审问题与修复清单 |

## 声明

个人自用的观看辅助工具：不下载、不录制、不转发直播内容，不改动直播端的任何数据。
采集仅在本地进行。请自行遵守直播平台的服务条款，因使用本工具产生的账号风险由使用者承担。
