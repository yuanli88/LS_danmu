'use strict';

// 一键退出用的进程清理。
// 原则：只杀本项目自己拉起来的进程，按命令行特征精确匹配，不按进程名一刀切。
// 抓弹幕浏览器用的是独立 user-data-dir（edge-profile-<port> / chrome-profile-<port>，随配置切换），
// 面板浏览器用的是 ui-profile，两者命令行不同，所以这里不会误杀用户自己开的 Edge / Chrome。
//
// PowerShell 查询脚本里也带着同样的特征串，必须用 $PID 排除查询进程自己。

const fs = require('fs');
const { spawnSync } = require('child_process');
const path = require('path');
const cfg = require('./config');

// PowerShell 单引号字面量：反斜杠在单引号字符串里没有转义含义。
// 不能用 JSON.stringify——它把路径里的 \ 写成 \\，PowerShell 当字面量收下，Contains 永远匹配不上
function psQuote(s) {
  return "'" + String(s).replace(/'/g, "''") + "'";
}

function queryPids(marker, nameFilter) {
  const ps = `$m=${psQuote(marker)}; Get-CimInstance Win32_Process -Filter ${JSON.stringify(nameFilter)} | `
    + `Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -and $_.CommandLine.Contains($m) } | `
    + `ForEach-Object { $_.ProcessId }`;
  try {
    const r = spawnSync(cfg.PS_EXE, ['-NoProfile', '-NonInteractive', '-Command', ps], {
      encoding: 'utf8', windowsHide: true, timeout: 8000,
    });
    if (r.error || r.status !== 0) return [];
    return String(r.stdout || '')
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter((s) => /^\d+$/.test(s))
      .map(Number);
  } catch {
    return [];
  }
}

function killTree(pids, label) {
  // 自测实例用 DANMAKU_NO_KILL=1 跑，验证流程但不碰真实服务
  if (process.env.DANMAKU_NO_KILL === '1') {
    console.log(`[自测] 跳过关闭${label}（${pids.length} 个进程）`);
    return 0;
  }
  let n = 0;
  for (const pid of pids) {
    if (!pid || pid === process.pid) continue;
    try {
      const r = spawnSync('taskkill', ['/PID', String(pid), '/T', '/F'], {
        stdio: 'ignore', timeout: 5000,
      });
      if (!r.error && (r.status === 0 || r.status === 1)) n++;
    } catch {}
  }
  if (n) console.log(`已关闭${label}（${n} 个进程）`);
  return n;
}

// 兜底强杀：CDP 优雅关闭失败时用。marker 用当前解析出的浏览器 profile 目录名
// （edge-profile-<port> 或 chrome-profile-<port>，不含端口以外的路径差异）。
// 进程名两种都认：解析失败或换过配置时，旧实例可能是另一个浏览器，不能漏杀
function closeBrowser() {
  const b = cfg.resolveBrowser(cfg.loadBrowserCfg(), fs.existsSync);
  // 解析不出类型（比如配置的浏览器已被卸载）时两种 profile 都查一遍，宁可多查也不漏杀
  const types = b.type ? [b.type] : ['edge', 'chrome'];
  const pids = new Set();
  for (const t of types) {
    for (const pid of queryPids(path.basename(cfg.profileDir(t, cfg.PORT)), "Name='msedge.exe' OR Name='chrome.exe'")) {
      pids.add(pid);
    }
  }
  return killTree(Array.from(pids), '抓弹幕浏览器');
}

// 上一轮服务遗留的弹幕窗（本轮 runtime.overlay 里没有句柄，stopOverlay 管不到）。
// 两种引擎都清：老的 PowerShell 弹幕窗（命令行含 danmaku-dib.ps1）和原生 exe
// （overlay.js 用绝对路径 spawn，命令行里含 bin\danmaku-overlay.exe 全路径）；
// exe 按进程名 danmaku-overlay.exe 过滤 + 命令行含全路径，不会误杀同名以外的进程
function closeOrphanOverlay() {
  const pids = new Set();
  for (const pid of queryPids(cfg.OVERLAY_SCRIPT, "Name='powershell.exe'")) pids.add(pid);
  for (const pid of queryPids(cfg.OVERLAY_EXE, "Name='danmaku-overlay.exe'")) pids.add(pid);
  return killTree(Array.from(pids), '遗留弹幕窗');
}

module.exports = { closeBrowser, closeOrphanOverlay };
