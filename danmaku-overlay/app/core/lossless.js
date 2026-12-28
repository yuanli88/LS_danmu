'use strict';

// 小黄鸭（Lossless Scaling）路径探测、运行状态缓存与一键启动。
// 顶栏「启动小黄鸭」和「显示」卡片底部的手动路径都走这里。
//
// 检测优先级（从高到低，命中即停）：
//   saved    手动保存的路径（runtime/lossless-config.json）
//   running  正在运行的 LosslessScaling 进程路径（最准：绿色版 / 自定义目录也能认出来）
//   steam    注册表里的 Steam 安装目录 + libraryfolders.vdf 里所有库目录
//   registry 卸载项 InstallLocation / DisplayIcon（只认 DisplayName 恰好是 Lossless Scaling 的）
// 开始菜单快捷方式（.lnk）不探测：WScript.Shell COM 在本机被安全策略拦，这条路不通。
//
// 探测只起一次 PowerShell（-NoProfile -NonInteractive，输出 UTF-8 JSON）：
// PowerShell 只负责把原始路径和运行状态报回来，不判断存在性；校验一律回 Node 用 isLosslessExe 做，
// 这样路径里的空格、中文原样保留，也不受 PowerShell 对文件系统编码的影响。

const fs = require('fs');
const path = require('path');
const { spawn, spawnSync } = require('child_process');
const cfg = require('./config');

const EXE_NAME = 'losslessscaling.exe';
const CACHE_TTL = 10000;     // 缓存 10 秒；过期由后台异步刷新，不卡每秒一次的 /api/state 轮询
const PS_TIMEOUT = 12000;    // PowerShell 探测超时（注册表枚举 + 库目录，慢机器留余量）
const VERIFY_MS = 1500;      // 启动后等多久复查进程有没有起来
const SOURCE_NAMES = { saved: '手动保存', running: '运行中', steam: 'Steam', registry: '注册表' };

// 纯函数：只认文件名恰好是 LosslessScaling.exe（大小写不敏感）且真实存在的文件
function isLosslessExe(p) {
  if (typeof p !== 'string' || !p.trim()) return false;
  const s = p.trim();
  if (path.basename(s).toLowerCase() !== EXE_NAME) return false;
  try {
    return fs.statSync(s).isFile();
  } catch {
    return false;
  }
}

// 手动填写时允许只填「安装目录」：目录下找到 LosslessScaling.exe（大小写不敏感）就解析成 exe 完整路径；
// 直接填 exe 路径也照旧接受。返回 '' 表示既不是有效 exe、也不是含 exe 的目录
function resolveLosslessPath(p) {
  const s = String(p == null ? '' : p).trim().replace(/^"+/, '').replace(/"+$/, '').trim();
  if (!s) return '';
  if (isLosslessExe(s)) return s;
  try {
    if (fs.statSync(s).isDirectory()) {
      const hit = fs.readdirSync(s).find((n) => n.toLowerCase() === EXE_NAME);
      if (hit) {
        const full = path.join(s, hit);
        if (isLosslessExe(full)) return full;
      }
    }
  } catch {}
  return '';
}

// 从 libraryfolders.vdf 文本里抠出所有库目录。VDF 里反斜杠写成 \\，还原成单反斜杠；
// 去重按小写比（Windows 路径不区分大小写），保留第一次出现的写法
function parseSteamLibraries(vdfText) {
  const out = [];
  const seen = new Set();
  const re = /"path"\s+"([^"]+)"/g;
  let m;
  while ((m = re.exec(String(vdfText || ''))) !== null) {
    const p = m[1].replace(/\\\\/g, '\\').trim();
    if (!p) continue;
    const key = p.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    out.push(p);
  }
  return out;
}

// 一次 PowerShell 同时拿三样东西：运行状态（布尔 + pid + 进程路径）、Steam 库线索（安装目录 + vdf 原文）、
// 卸载项候选路径。这里只报原始值不校验存在性。用 String.raw 避免 JS 转义吃掉 PS 里的反斜杠
const PS_DETECT = String.raw`[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'SilentlyContinue'
$o = [ordered]@{ running = $false; pid = 0; runningPath = ''; steamDirs = @(); vdfs = @(); registry = @() }
$ls = @(Get-Process -Name LosslessScaling | Select-Object -First 1)
if ($ls.Count -gt 0) {
  $o.running = $true
  $o.pid = [int]$ls[0].Id
  $pp = $null
  try { $pp = $ls[0].Path } catch {}
  if ($pp) { $o.runningPath = [string]$pp }
}
$steamDirs = New-Object System.Collections.ArrayList
$vdfs = New-Object System.Collections.ArrayList
$p = Get-ItemProperty -Path 'HKCU:\SOFTWARE\Valve\Steam'
if ($p -and $p.SteamPath) { [void]$steamDirs.Add([string]$p.SteamPath) }
$p2 = Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'
if ($p2 -and $p2.InstallPath) { [void]$steamDirs.Add([string]$p2.InstallPath) }
foreach ($d in $steamDirs) {
  $vdf = Join-Path $d 'steamapps\libraryfolders.vdf'
  if (Test-Path -LiteralPath $vdf) {
    $txt = [string](Get-Content -LiteralPath $vdf -Raw)
    if ($txt) { [void]$vdfs.Add($txt) }
  }
}
$o.steamDirs = [string[]]$steamDirs
$o.vdfs = [string[]]$vdfs
$reg = New-Object System.Collections.ArrayList
$roots = @(
  'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
  'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
  'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
)
foreach ($r in $roots) {
  foreach ($it in @(Get-ItemProperty -Path $r)) {
    if (-not $it -or -not $it.DisplayName) { continue }
    if ([string]$it.DisplayName -notmatch '^Lossless Scaling$') { continue }
    if ($it.InstallLocation) {
      $loc = ([string]$it.InstallLocation).Trim().Trim('"')
      if ($loc) { [void]$reg.Add((Join-Path $loc 'LosslessScaling.exe')) }
    }
    if ($it.DisplayIcon) {
      $ic = ([string]$it.DisplayIcon).Trim()
      $ic = ($ic -replace ',\s*-?\d+\s*$', '').Trim().Trim('"')
      if ($ic -match '\.exe$') { [void]$reg.Add($ic) }
    }
  }
}
$o.registry = [string[]]$reg
$o | ConvertTo-Json -Compress -Depth 4
`;

// ------------------------------ 手动保存的路径 ------------------------------

function loadSaved() {
  try {
    const o = JSON.parse(fs.readFileSync(cfg.LOSSLESS_CFG_FILE, 'utf8'));
    return o && typeof o.exe === 'string' ? o.exe.trim() : '';
  } catch {
    return '';
  }
}

let savedExe = loadSaved();

function saveSaved(exe) {
  savedExe = exe;
  try {
    if (exe) {
      fs.mkdirSync(cfg.RUNTIME, { recursive: true });
      fs.writeFileSync(cfg.LOSSLESS_CFG_FILE, JSON.stringify({ exe }, null, 2), 'utf8');
    } else {
      try { fs.unlinkSync(cfg.LOSSLESS_CFG_FILE); } catch {}
    }
  } catch {}
}

// ------------------------------ 探测 ------------------------------

function parseProbe(stdout) {
  const s = String(stdout || '').trim();
  if (!s) return null;
  try { return JSON.parse(s); } catch {}
  // 个别机器上 PowerShell 可能在 JSON 前面多打几行；压缩 JSON 只有一行，从后往前找以 { 开头的行
  const lines = s.split(/\r?\n/);
  for (let i = lines.length - 1; i >= 0; i--) {
    const l = lines[i].trim();
    if (!l.startsWith('{')) continue;
    try { return JSON.parse(l); } catch {}
  }
  return null;
}

// 把 PowerShell 的原始输出整理成候选清单并按 saved → running → steam → registry 选第一个有效项。
// 纯计算（只读文件系统判断存在性），不碰进程
function evaluate(raw) {
  const r = raw && typeof raw === 'object' ? raw : {};
  const arr = (v) => {
    const list = Array.isArray(v) ? v : (v ? [v] : []);
    return list.map((x) => String(x == null ? '' : x).trim()).filter(Boolean);
  };
  const running = r.running === true || r.running === 'True' || r.running === 'true';
  const runningPath = typeof r.runningPath === 'string' ? r.runningPath.trim() : '';

  // Steam 库：Steam 安装目录本身 + libraryfolders.vdf 里每个库目录，都拼同一相对路径
  const steam = [];
  const seenDir = new Set();
  const pushSteamDir = (d) => {
    const key = d.toLowerCase();
    if (seenDir.has(key)) return;
    seenDir.add(key);
    steam.push(path.join(d, 'steamapps', 'common', 'Lossless Scaling', 'LosslessScaling.exe'));
  };
  for (const d of arr(r.steamDirs)) pushSteamDir(d);
  for (const v of arr(r.vdfs)) for (const d of parseSteamLibraries(v)) pushSteamDir(d);

  const group = (source, list) => list.map((p) => ({ source, path: p, ok: isLosslessExe(p) }));
  // 配置里的旧值可能被人手工写成目录，同样解析成 exe
  const savedResolved = resolveLosslessPath(savedExe);
  const savedList = savedResolved ? [savedResolved] : (savedExe ? [savedExe] : []);
  const candidates = group('saved', savedList)
    .concat(group('running', runningPath ? [runningPath] : []))
    .concat(group('steam', steam))
    .concat(group('registry', arr(r.registry)));

  const hit = candidates.find((c) => c.ok);
  const exe = hit ? hit.path : '';
  const source = hit ? hit.source : '';

  // 运行中进程自己的路径（读不到时退而用本轮找到的有效 exe，至少能判断「在跑」）
  const runningExe = running ? (isLosslessExe(runningPath) ? runningPath : exe) : '';

  return {
    running,
    pid: Number(r.pid) || 0,
    runningPath,
    runningExe,
    exe,
    source,
    candidates,
  };
}

// 同步探测一次（启动 Node 子进程跑 PowerShell）
function probe() {
  let stdout = '';
  try {
    const r = spawnSync(cfg.PS_EXE, ['-NoProfile', '-NonInteractive', '-Command', PS_DETECT], {
      encoding: 'utf8', windowsHide: true, timeout: PS_TIMEOUT,
    });
    if (r && !r.error) stdout = String(r.stdout || '');
  } catch {}
  return evaluate(parseProbe(stdout));
}

// 异步探测（给 /api/state 轮询用）：不阻塞事件循环，探测完替换缓存
function refreshAsync() {
  return new Promise((resolve) => {
    let settled = false;
    let out = '';
    const finish = (ok) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      if (ok && out) {
        const raw = parseProbe(out);
        if (raw) {
          cache = evaluate(raw);
          cacheAt = Date.now();
        }
      }
      resolve();
    };
    let timer = null;
    try {
      const child = spawn(cfg.PS_EXE, ['-NoProfile', '-NonInteractive', '-Command', PS_DETECT], {
        stdio: ['ignore', 'pipe', 'ignore'], windowsHide: true,
      });
      timer = setTimeout(() => { try { child.kill(); } catch {} finish(false); }, PS_TIMEOUT);
      child.stdout.setEncoding('utf8');
      child.stdout.on('data', (d) => { if (out.length < 2 * 1024 * 1024) out += d; });
      child.on('error', () => finish(false));
      child.on('close', () => finish(true));
    } catch {
      resolve();
    }
  });
}

// ------------------------------ 缓存 ------------------------------

let cache = null;          // 最近一次探测结果（evaluate 的返回值）
let cacheAt = 0;           // 上面那次探测完成的时间
let refreshing = null;     // 后台异步刷新在途
let launching = false;     // launch() 在途，防连点

const EMPTY = { running: false, pid: 0, runningPath: '', runningExe: '', exe: '', source: '', candidates: [] };

function publicStatus() {
  const c = cache || EMPTY;
  return {
    running: !!c.running,
    exe: c.exe || '',
    source: c.source || '',
    saved: savedExe,
  };
}

// 给 /api/state 和各个接口用。默认不阻塞：
//   - 还没探测过：同步探测一次（只在服务刚起来时发生一次）
//   - 缓存过期（> CACHE_TTL）：先回旧缓存，后台异步刷新，下一次轮询就是新值
//   - refresh=true：明确要求新结果（如「重新检测」），同步探测完再回
function status(refresh) {
  if (refresh) {
    cache = probe();
    cacheAt = Date.now();
    return publicStatus();
  }
  if (!cache) {
    cache = probe();
    cacheAt = Date.now();
    return publicStatus();
  }
  if (Date.now() - cacheAt > CACHE_TTL && !refreshing) {
    refreshing = refreshAsync().finally(() => { refreshing = null; });
  }
  return publicStatus();
}

// 强制重新探测（同步），返回完整结果
function detect() {
  cache = probe();
  cacheAt = Date.now();
  return cache;
}

// 手动路径里可能是粘贴来的（带引号 / 首尾空白），先清干净
function cleanPath(p) {
  return String(p == null ? '' : p).trim().replace(/^"+/, '').replace(/"+$/, '').trim();
}

// 保存 / 清除手动路径。不在这里跑 PowerShell：作废缓存即可，调用方随后 status(false) 会拿到新结果
function savePath(p) {
  const clean = cleanPath(p);
  if (!clean) {
    saveSaved('');
    cache = null;
    console.log('小黄鸭路径：已清除手动路径，切回自动检测');
    return { ok: true, note: '已切回自动检测' };
  }
  // 允许只填到目录（如 D:\…\Lossless Scaling），统一解析成 exe 完整路径再落盘
  const exe = resolveLosslessPath(clean);
  if (!exe) return { ok: false, note: '这个目录里没找到 LosslessScaling.exe，也不是有效的 exe 路径' };
  saveSaved(exe);
  cache = null;
  console.log(`小黄鸭路径已保存：${exe}`);
  return { ok: true, note: '已保存小黄鸭路径' };
}

// 一键启动：
//   - 已经在跑：直接报「已经在运行了」；没有有效的手动路径时顺手把运行中进程路径记下来
//   - 没在跑：用有效 exe 直接 spawn（detached，不经过 shell 拼字符串），约 1.5 秒后复查进程是否在跑
// 同步探测 + 异步等待复查，总是返回 Promise（接口层 await 后再回包）
async function launch() {
  if (launching) return { ok: true, note: '正在启动小黄鸭…' };

  // 点按钮时必须看最新状态，不能拿 10 秒前的缓存
  cache = probe();
  cacheAt = Date.now();
  const st = cache;
  const savedOk = isLosslessExe(savedExe) ? savedExe : resolveLosslessPath(savedExe);
  // 探测刚写入的缓存已经反映这次记住的路径，不用再清一遍
  const remember = (p) => {
    saveSaved(p);
    cache = Object.assign({}, st, { exe: p, source: 'saved', runningExe: p });
    cacheAt = Date.now();
  };

  if (st.running) {
    if (!savedOk && st.runningExe) {
      remember(st.runningExe);
      console.log(`小黄鸭已在运行，已记住它的路径：${st.runningExe}`);
    } else {
      console.log('小黄鸭已在运行');
    }
    return { ok: true, running: true, note: '小黄鸭已经在运行了' };
  }

  // 手动保存的优先；否则用本轮探测结果（st.exe 本身也是 saved 优先）
  const exe = savedOk || st.exe;
  if (!exe) {
    return { ok: false, note: '没找到小黄鸭：先手动打开一次小黄鸭，或在「显示」卡片底部的手动路径里填写' };
  }
  const source = savedOk ? 'saved' : st.source;

  launching = true;
  return new Promise((resolve) => {
    try {
      const child = spawn(exe, [], { detached: true, stdio: 'ignore', cwd: path.dirname(exe) });
      // 启动失败（无权限 / 文件被拦等）不抛异常，只发 error 事件；记一行日志，1.5 秒后的复查也会报失败
      child.on('error', (e) => { console.log('启动小黄鸭出错：' + (e && e.message ? e.message : e)); });
      child.unref();
    } catch (e) {
      launching = false;
      console.log('启动小黄鸭失败：' + (e && e.message ? e.message : e));
      resolve({ ok: false, note: '已尝试启动小黄鸭，但进程没起来，可检查路径是否正确' });
      return;
    }
    console.log(`尝试启动小黄鸭（来源：${source}）：${exe}`);
    setTimeout(() => {
      let up = false;
      try { up = probe().running; } catch {}
      launching = false;
      if (up) {
        console.log(`已启动小黄鸭（来源：${source}）`);
        resolve({ ok: true, running: true, note: '已启动小黄鸭' });
      } else {
        console.log('已尝试启动小黄鸭，但进程没起来');
        resolve({ ok: false, running: false, note: '已尝试启动小黄鸭，但进程没起来，可检查路径是否正确' });
      }
    }, VERIFY_MS);
  });
}

module.exports = {
  SOURCE_NAMES,
  isLosslessExe, resolveLosslessPath, parseSteamLibraries,
  detect, status, savePath, launch,
};
