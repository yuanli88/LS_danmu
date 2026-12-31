'use strict';

// 弹幕窗的起停与状态回报。
// 默认引擎是原生 exe（bin\danmaku-overlay.exe，命令行参数与 app\danmaku-dib.ps1 同名同义）；
// exe 不存在、或环境变量 DA_OVERLAY_ENGINE=ps1 时回退老路径（powershell 跑 danmaku-dib.ps1）。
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

// 构造弹幕窗启动命令（纯函数，不 spawn、不碰 runtime，便于单测）：挑引擎 + 拼参数。
// overlayCfg 与 runtime.overlayCfg 同形（region/fontSize/speed/opacity/renderer/gpuAdapter）；
// feed 是弹幕 feed 文件路径；extraArgs 追加到参数末尾（如 -Demo -Stats）。
// opts 可注入：exists(p) 判文件存在（默认 fs.existsSync）、env（默认 process.env）、
//   exePath / scriptPath（默认 cfg.OVERLAY_EXE / cfg.OVERLAY_SCRIPT）。
// 返回 { ok:true, engine:'exe'|'ps1', cmd, argv } 或 { ok:false, engine:null, note }。
// 两个引擎共用同一份参数；exe 直接接收，ps1 在前面加 -NoProfile -STA -ExecutionPolicy Bypass -File。
// 选择顺序：exe 存在且没被 DA_OVERLAY_ENGINE=ps1 强制 → exe；否则 ps1（ps1 在就不算错误）；
// DA_OVERLAY_ENGINE=ps1 时严格走 ps1，ps1 缺失直接报错，不偷用 exe。
function buildOverlayLaunch(overlayCfg, feed, extraArgs, opts) {
  const o = opts || {};
  const oc = overlayCfg && typeof overlayCfg === 'object' ? overlayCfg : {};
  const exePath = o.exePath || cfg.OVERLAY_EXE;
  const scriptPath = o.scriptPath || cfg.OVERLAY_SCRIPT;
  const env = o.env || process.env;
  const safeExists = (p) => {
    try { return typeof o.exists === 'function' ? !!o.exists(p) : fs.existsSync(p); } catch { return false; }
  };
  const hasExe = safeExists(exePath);
  const hasPs = safeExists(scriptPath);
  const forcePs1 = env.DA_OVERLAY_ENGINE === 'ps1';

  const args = [
    '-Region', String(oc.region),
    '-FontSize', String(oc.fontSize),
    '-Speed', String(oc.speed),
    '-Opacity', String(oc.opacity),
    '-MaxItems', String(cfg.maxItemsFor(oc.region)),
    '-Feed', String(feed),
    '-Renderer', oc.renderer === 'gpu' ? 'gpu' : 'dib',
    '-Adapter', cfg.ADAPTERS.includes(oc.gpuAdapter) ? oc.gpuAdapter : 'auto',
  ].concat(extraArgs || []);

  if (forcePs1 && !hasPs) return { ok: false, engine: null, note: '找不到 app\\danmaku-dib.ps1' };
  if (!forcePs1 && hasExe) return { ok: true, engine: 'exe', cmd: exePath, argv: args };
  if (hasPs) {
    return {
      ok: true,
      engine: 'ps1',
      cmd: cfg.PS_EXE,
      argv: ['-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', scriptPath].concat(args),
    };
  }
  return { ok: false, engine: null, note: '找不到 bin\\danmaku-overlay.exe 和 app\\danmaku-dib.ps1' };
}

function startOverlay(extraArgs) {
  if (runtime.overlay) return { ok: true, note: '已经在跑了' };
  // 来源决定弹幕窗读哪个 feed：抖音直播读 danmaku.jsonl，短剧播放器读 danmaku-drama.jsonl
  const feed = runtime.sourceCfg.source === 'drama' ? cfg.DRAMA_FEED_FILE : cfg.FEED_FILE;
  const launch = buildOverlayLaunch(runtime.overlayCfg, feed, extraArgs);
  if (!launch.ok) return { ok: false, note: launch.note };
  const renderer = runtime.overlayCfg.renderer === 'gpu' ? 'gpu' : 'dib';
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
      // 排查命令跟着实际引擎走：exe 或原来的 powershell 命令
      const cmd = launch.engine === 'exe'
        ? `"${cfg.OVERLAY_EXE}" -Demo`
        : 'powershell -NoProfile -STA -File app\\danmaku-dib.ps1 -Demo';
      console.log(`弹幕窗异常退出（代码 ${code}）。排查：在命令行里跑 ${cmd}，看它报什么`);
    } else {
      console.log('弹幕窗已关闭');
    }
  });
  p.on('error', (e) => {
    runtime.overlay = null;
    console.log(`弹幕窗起不来：${e.message}`);
  });
  const adapterName = { auto: '自动', discrete: '独显', integrated: '核显' }[adapter] || '自动';
  console.log(`弹幕窗已启动（区域 ${runtime.overlayCfg.region}，字号 ${runtime.overlayCfg.fontSize}，流速 ${runtime.overlayCfg.speed}px/s，透明度 ${Math.round(runtime.overlayCfg.opacity * 100)}%，渲染 ${renderer === 'gpu' ? 'GPU（选卡 ' + adapterName + '，失败自动回退 DIB）' : 'DIB'}）`);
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
