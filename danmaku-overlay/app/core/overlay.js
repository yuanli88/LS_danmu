'use strict';

// 弹幕窗的起停与状态回报。
// 弹幕窗是原生 exe（bin\danmaku-overlay.exe，GPU 渲染）；DIB 渲染与 danmaku-dib.ps1 已删除，没有回退引擎。
// 进程句柄存在 runtime.overlay，点「停止」时按 pid 整棵树杀掉。

const fs = require('fs');
const { spawn, spawnSync } = require('child_process');
const cfg = require('./config');
const { now, runtime } = require('./state');

function readOverlayStats() {
  try {
    const o = JSON.parse(fs.readFileSync(cfg.OVERLAY_STATS_FILE, 'utf8'));
    if (!o || typeof o.at !== 'number') return null;
    if (now() / 1000 - o.at > 15) return null; // 超过 15 秒没更新就当它没在跑
    return o;
  } catch {
    return null;
  }
}

// 构造弹幕窗启动命令（纯函数，不 spawn、不碰 runtime，便于单测）：拼参数、确认 exe 存在。
// overlayCfg 与 runtime.overlayCfg 同形（region/fontSize/speed/opacity/gpuAdapter）；
// feed 是弹幕 feed 文件路径；extraArgs 追加到参数末尾（如 -Demo -Stats）。
// opts 可注入：exists(p) 判文件存在（默认 fs.existsSync）、exePath（默认 cfg.OVERLAY_EXE）。
// 返回 { ok:true, engine:'exe', cmd, argv } 或 { ok:false, engine:null, note }。
function buildOverlayLaunch(overlayCfg, feed, extraArgs, opts) {
  const o = opts || {};
  const oc = overlayCfg && typeof overlayCfg === 'object' ? overlayCfg : {};
  const exePath = o.exePath || cfg.OVERLAY_EXE;
  const safeExists = (p) => {
    try { return typeof o.exists === 'function' ? !!o.exists(p) : fs.existsSync(p); } catch { return false; }
  };

  const args = [
    '-Region', String(oc.region),
    '-FontSize', String(oc.fontSize),
    '-Speed', String(oc.speed),
    '-Opacity', String(oc.opacity),
    '-MaxItems', String(cfg.maxItemsFor(oc.region)),
    '-Feed', String(feed),
    '-Adapter', cfg.ADAPTERS.includes(oc.gpuAdapter) ? oc.gpuAdapter : 'auto',
  ].concat(extraArgs || []);

  if (!safeExists(exePath)) return { ok: false, engine: null, note: '找不到 bin\\danmaku-overlay.exe（先用 tools\\build-overlay.ps1 构建）' };
  return { ok: true, engine: 'exe', cmd: exePath, argv: args };
}

function startOverlay(extraArgs) {
  if (runtime.overlay) return { ok: true, note: '已经在跑了' };
  // 来源决定弹幕窗读哪个 feed：抖音直播读 danmaku.jsonl，短剧播放器读 danmaku-drama.jsonl
  const feed = runtime.sourceCfg.source === 'drama' ? cfg.DRAMA_FEED_FILE : cfg.FEED_FILE;
  const launch = buildOverlayLaunch(runtime.overlayCfg, feed, extraArgs);
  if (!launch.ok) return { ok: false, note: launch.note };
  const adapter = cfg.ADAPTERS.includes(runtime.overlayCfg.gpuAdapter) ? runtime.overlayCfg.gpuAdapter : 'auto';
  const p = spawn(launch.cmd, launch.argv, { windowsHide: false });
  runtime.overlay = p;

  // 把弹幕窗的输出接进日志，它要是启动失败，这里能看到原因
  const tail = (buf) => {
    const s = String(buf).trim();
    if (s) s.split(/\r?\n/).forEach((l) => console.log('[弹幕窗] ' + l.slice(0, 200)));
  };
  if (p.stdout) p.stdout.on('data', tail);
  if (p.stderr) p.stderr.on('data', tail);

  p.on('exit', (code) => {
    if (runtime.overlay === p) runtime.overlay = null;
    // 我们自己杀的（点「关闭弹幕窗」）不算异常
    if (p.__stopping) return;
    if (code && code !== 0) {
      const why = code === 10 ? '（GPU 初始化失败，没有回退渲染器）' : '';
      console.log(`弹幕窗异常退出（代码 ${code}）${why}。排查：在命令行里跑 "${cfg.OVERLAY_EXE}" -Demo，看它报什么`);
    } else {
      console.log('弹幕窗已关闭');
    }
  });
  p.on('error', (e) => {
    runtime.overlay = null;
    console.log(`弹幕窗起不来：${e.message}`);
  });
  const adapterName = { auto: '自动', discrete: '独显', integrated: '核显' }[adapter] || '自动';
  console.log(`弹幕窗已启动（区域 ${runtime.overlayCfg.region}，字号 ${runtime.overlayCfg.fontSize}，流速 ${runtime.overlayCfg.speed}px/s，不透明度 ${Math.round(runtime.overlayCfg.opacity * 100)}%，渲染 GPU（选卡 ${adapterName}））`);
  return { ok: true, note: '已启动' };
}

function stopOverlay() {
  if (!runtime.overlay) return { ok: true, note: '本来就没在跑' };
  const pid = runtime.overlay.pid;
  runtime.overlay.__stopping = true;
  runtime.overlay = null;
  try {
    spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], { stdio: 'ignore' });
  } catch {}
  console.log('弹幕窗已停止');
  return { ok: true, note: '已停止' };
}

module.exports = { startOverlay, stopOverlay, readOverlayStats, buildOverlayLaunch };
