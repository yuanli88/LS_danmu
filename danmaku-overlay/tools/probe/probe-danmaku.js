#!/usr/bin/env node
'use strict';

/*
  probe-danmaku.js - 弹幕读取验证（排查用，不是生产路径）

  采集端已经只走 WebSocket 弹幕流，不再读 DOM。这个脚本留着是为了排查：
  页面被小黄鸭盖住后 visibilityState 有没有变成 hidden（变了就可能被浏览器节流）。

  实现上不问抖音协议、不抓包，只通过已有的浏览器调试通道（CDP）读页面 DOM：
  给弹幕容器里每个新出现的节点打标记，只把没见过的吐出来。

  两种模式：
    node probe-danmaku.js --dump      先扫一遍页面，找出候选的弹幕容器
    node probe-danmaku.js             持续输出新弹幕，并每 10 秒报一次统计
    node probe-danmaku.js --sel "选择器"   指定容器（dump 里复制出来的那个）

  统计里带 visibilityState，这是关键：小黄鸭全屏盖住浏览器后，
  如果它变成 hidden、每秒条数掉到 0，就说明浏览器被节流了，弹幕会停。
*/

const { spawn } = require('child_process');
const fs = require('fs');
const cfg = require('../../app/core/config');

const args = process.argv.slice(2);
const flag = (n) => args.includes('--' + n);
const opt = (n, d) => {
  const i = args.indexOf('--' + n);
  if (i < 0) return d;
  const v = args[i + 1];
  return v && !v.startsWith('--') ? v : d;
};

// 探测端口自己解析；浏览器类型与 profile 目录跟 config 同源（runtime/browser-config.json），
// 但 profile 固定落在 ROOT 下，不受 config 的 --runtime 影响（probe 没有 --runtime 选项，这里只传自己的端口）
const PORT = Number(opt('port', 9222));
const MODE = flag('dump') ? 'dump' : 'watch';
const SEL = opt('sel', '');
const ROOM = opt('room', '');

const C = { ok: '\x1b[32m', warn: '\x1b[33m', dim: '\x1b[90m', cy: '\x1b[36m', red: '\x1b[31m', rs: '\x1b[0m' };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const stamp = () => new Date().toTimeString().slice(0, 8);

class Conn {
  constructor(url) {
    this.url = url;
    this.ws = null;
    this.seq = 0;
    this.pending = new Map();
    this.alive = false;
  }
  open() {
    return new Promise((resolve, reject) => {
      const ws = new WebSocket(this.url);
      this.ws = ws;
      const t = setTimeout(() => reject(new Error('WS 连接超时')), 6000);
      ws.addEventListener('open', () => { clearTimeout(t); this.alive = true; resolve(); });
      ws.addEventListener('error', () => { clearTimeout(t); reject(new Error('WS 连接失败')); });
      ws.addEventListener('message', (ev) => this.handle(ev.data));
      ws.addEventListener('close', () => { this.alive = false; });
    });
  }
  handle(data) {
    let m;
    try { m = JSON.parse(data); } catch { return; }
    if (m.id && this.pending.has(m.id)) {
      const { res, rej } = this.pending.get(m.id);
      this.pending.delete(m.id);
      m.error ? rej(new Error(m.error.message)) : res(m.result);
    }
  }
  send(method, params = {}) {
    const id = ++this.seq;
    return new Promise((res, rej) => {
      if (!this.alive) return rej(new Error('连接已断开'));
      this.pending.set(id, { res, rej });
      try { this.ws.send(JSON.stringify({ id, method, params })); }
      catch (e) { this.pending.delete(id); return rej(e); }
      setTimeout(() => {
        if (this.pending.has(id)) { this.pending.delete(id); rej(new Error(method + ' 超时')); }
      }, 8000);
    });
  }
  close() { try { this.ws.close(); } catch {} this.alive = false; }
}

async function api(p) {
  const r = await fetch(`http://127.0.0.1:${PORT}${p}`);
  return r.json();
}

async function hasDebug() {
  try {
    const ctl = new AbortController();
    const t = setTimeout(() => ctl.abort(), 800);
    const r = await fetch(`http://127.0.0.1:${PORT}/json/version`, { signal: ctl.signal });
    clearTimeout(t);
    return r.ok;
  } catch { return false; }
}

// 与 cdp.launchBrowser 同源：浏览器解析和 Edge 专属开关都走 config，不在脚本里另抄一份候选列表
function launch(url) {
  const bcfg = cfg.loadBrowserCfg();
  const b = cfg.resolveBrowser(bcfg, fs.existsSync);
  if (!b.exe) {
    throw new Error(`没找到可用的 Edge 或 Chrome（配置 type=${bcfg.type}${bcfg.exe ? '，exe=' + bcfg.exe : ''}，都试过了）`);
  }
  const profile = cfg.profileDir(b.type, PORT);
  fs.mkdirSync(profile, { recursive: true });
  const argv = [
    `--remote-debugging-port=${PORT}`,
    '--remote-allow-origins=*',
    `--user-data-dir=${profile}`,
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-backgrounding-occluded-windows',
    '--disable-renderer-backgrounding',
  ];
  if (b.type === 'edge') argv.push(...cfg.EDGE_ONLY_FLAGS);
  if (url) argv.push(url);
  spawn(b.exe, argv, { detached: true, stdio: 'ignore' }).unref();
}

async function waitDebug(ms) {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    if (await hasDebug()) return true;
    await sleep(250);
  }
  return false;
}

async function ev(c, expr) {
  const r = await c.send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: false });
  if (r && r.exceptionDetails) {
    const txt = (r.exceptionDetails.exception && r.exceptionDetails.exception.description) || r.exceptionDetails.text || '页面执行报错';
    throw new Error(String(txt).split('\n')[0]);
  }
  return r && r.result ? r.result.value : undefined;
}

const SCAN = `(() => {
  const pathOf = (el) => {
    const parts = [];
    let n = el;
    let depth = 0;
    while (n && n.nodeType === 1 && depth < 8) {
      let s = n.tagName.toLowerCase();
      if (n.id) { parts.unshift(s + '#' + n.id); break; }
      const cls = String(n.className || '').trim().split(/\\s+/).filter(Boolean).slice(0, 2);
      if (cls.length) s += '.' + cls.join('.');
      const p = n.parentElement;
      if (p) {
        const same = Array.prototype.filter.call(p.children, (c) => c.tagName === n.tagName);
        if (same.length > 1) {
          s += ':nth-of-type(' + (Array.prototype.indexOf.call(p.children, n) + 1) + ')';
        }
      }
      parts.unshift(s);
      n = n.parentElement;
      depth++;
    }
    return parts.join(' > ');
  };

  const out = [];
  const cands = document.querySelectorAll('div, ul, ol, section, aside, main');
  for (const el of cands) {
    const kids = el.children;
    if (kids.length < 4) continue;
    let short = 0;
    for (const k of kids) {
      const t = (k.textContent || '').trim();
      if (t && t.length <= 100) short++;
    }
    if (short < Math.max(4, Math.floor(kids.length * 0.7))) continue;
    const last = Array.prototype.slice.call(kids, -3).map((k) =>
      (k.textContent || '').trim().replace(/\\s+/g, ' ').slice(0, 46)
    );
    out.push({
      sel: pathOf(el),
      cls: String(el.className || '').slice(0, 50),
      kids: kids.length,
      last: last,
    });
  }
  out.sort((a, b) => b.kids - a.kids);
  return out.slice(0, 10);
})()`;

// 抖音直播弹幕容器的语义类名，混淆类名会变，这个不会
const KNOWN = 'div[class*="webcast-chatroom___list"] > div > div';

const readExpr = (sel) => `(() => {
  const el = document.querySelector(${JSON.stringify(sel)});
  if (!el) return { ok: false, why: '选择器找不到元素' };
  if (!window.__dmSeen) window.__dmSeen = new WeakSet();
  const fresh = [];
  let i = 0;
  for (const k of el.children) {
    i++;
    if (window.__dmSeen.has(k)) continue;
    window.__dmSeen.add(k);
    const t = (k.textContent || '').trim().replace(/\\s+/g, ' ');
    if (t) fresh.push(t.slice(0, 140));
  }
  return { ok: true, n: el.children.length, fresh: fresh };
})()`;

const visExpr = `(() => ({
  vis: document.visibilityState,
  hidden: document.hidden,
  focus: document.hasFocus(),
  title: document.title.slice(0, 40),
  href: location.href.slice(0, 80)
}))()`;

async function pickPage() {
  const list = await api('/json/list');
  if (!Array.isArray(list)) return null;
  const pages = list.filter((t) => t.type === 'page' && t.webSocketDebuggerUrl);
  const dy = pages.filter((t) => /douyin\.com/i.test(t.url));
  const pool = dy.length ? dy : pages;
  if (!pool.length) return null;
  const live = pool.find((t) => /live\.douyin\.com\/\d/.test(t.url));
  return live || pool[0];
}

async function main() {
  console.log(`${C.cy}probe-danmaku - 弹幕读取验证${C.rs}`);
  console.log(`${C.dim}走浏览器调试通道读 DOM，不碰抖音协议${C.rs}`);
  console.log('');

  if (!(await hasDebug())) {
    console.log(`${C.warn}端口 ${PORT} 没在监听，启动浏览器（复用 dyget 的配置目录，登录态还在）${C.rs}`);
    const url = ROOM ? `https://live.douyin.com/${ROOM}` : 'https://live.douyin.com';
    launch(url);
    if (!(await waitDebug(20000))) throw new Error('浏览器调试端口没起来');
    await sleep(2500);
  } else {
    console.log(`${C.dim}端口 ${PORT} 已在监听，直接接入${C.rs}`);
  }

  const page = await pickPage();
  if (!page) throw new Error('没有可接入的页面');
  console.log(`${C.dim}接入页面：${page.url}${C.rs}`);
  console.log('');

  const c = new Conn(page.webSocketDebuggerUrl);
  await c.open();
  try { await c.send('Runtime.enable'); } catch {}

  const info = await ev(c, visExpr).catch(() => null);
  if (info) {
    console.log(`页面标题：${info.title}`);
    console.log(`可见性  ：${info.vis}（hidden=${info.hidden}，focus=${info.focus}）`);
    if (!/live\.douyin\.com\/\d/.test(info.href)) {
      console.log(`${C.warn}当前不在直播间页面，弹幕容器可能找不到。先进直播间再跑。${C.rs}`);
    }
    console.log('');
  }

  console.log(`${C.dim}扫描弹幕容器……${C.rs}`);
  let cands = [];
  for (let i = 0; i < 6; i++) {
    cands = await ev(c, SCAN);
    if (cands && cands.length) break;
    await sleep(1500);
  }

  if (!cands || !cands.length) {
    console.log(`${C.red}没扫到候选容器。${C.rs}可能页面还没加载好，或者弹幕区是 canvas 画的。`);
    console.log(`${C.dim}先确认浏览器里直播间画面和弹幕都在滚，再重试。${C.rs}`);
    c.close();
    process.exit(2);
  }

  console.log(`${C.ok}找到 ${cands.length} 个候选容器${C.rs}`);
  console.log('');
  cands.slice(0, 6).forEach((x, i) => {
    console.log(`  [${i + 1}] 子节点 ${x.kids} 个   class=${x.cls || '(无)'}`);
    console.log(`      ${C.dim}${x.sel}${C.rs}`);
    x.last.forEach((t) => console.log(`      · ${t}`));
    console.log('');
  });

  if (MODE === 'dump') {
    console.log(`${C.dim}这是 dump 模式。挑一个最像弹幕的，用 --sel 传它的选择器：${C.rs}`);
    console.log(`  node probe-danmaku.js --sel "${cands[0].sel}"`);
    c.close();
    return;
  }

  const knownN = await ev(c, `(() => { const e = document.querySelector(${JSON.stringify(KNOWN)}); return e ? e.children.length : 0 })()`).catch(() => 0);

  const autoSel = SEL || (knownN > 0 ? KNOWN : cands[0].sel);
  if (!SEL && knownN > 0) {
    console.log(`${C.ok}命中弹幕容器语义类名 webcast-chatroom___list（${knownN} 个子节点）${C.rs}`);
    console.log('');
  }
  const sel = autoSel;
  console.log(`${C.ok}监听容器${C.rs}：${C.dim}${sel}${C.rs}`);
  console.log(`${C.dim}新弹幕会实时打印；每 10 秒报一次统计，注意看 visibilityState 变没变。${C.rs}`);
  console.log('');

  let lastReport = Date.now();
  let gotInWindow = 0;
  let total = 0;
  let misses = 0;

  for (;;) {
    let r;
    try {
      r = await ev(c, readExpr(sel));
    } catch (e) {
      console.log(`${C.red}读取失败：${e.message}${C.rs}`);
      await sleep(2000);
      continue;
    }

    if (!r || !r.ok) {
      misses++;
      if (misses === 1) console.log(`${C.warn}容器暂时读不到（${(r && r.why) || '未知'}），继续等……${C.rs}`);
      await sleep(1200);
      continue;
    }
    misses = 0;

    for (const t of r.fresh) {
      total++;
      gotInWindow++;
      console.log(`${C.dim}[${stamp()}]${C.rs} ${t}`);
    }

    if (Date.now() - lastReport >= 10000) {
      const v = await ev(c, visExpr).catch(() => null);
      const rate = gotInWindow;
      const flagTxt = rate === 0 ? `${C.warn}这 10 秒一条都没读到${C.rs}` : `${C.ok}${rate} 条 / 10 秒${C.rs}`;
      const visTxt = v ? `visible=${v.vis} hidden=${v.hidden} focus=${v.focus}` : '可见性读取失败';
      console.log('');
      console.log(`--- 统计：累计 ${total} 条，${flagTxt}；${visTxt} ---`);
      console.log('');
      if (rate === 0) {
        console.log(`${C.dim}如果这时小黄鸭正盖住浏览器，说明页面被判定为不可见，弹幕可能被浏览器节流了。`);
        console.log(`这条就是路径 1 的第二个风险点，需要靠启动参数或 CDP 强制 active 来绕。${C.rs}`);
      }
      gotInWindow = 0;
      lastReport = Date.now();
    }

    await sleep(700);
  }
}

main().catch((e) => {
  console.error(`${C.red}出错了：${e.message}${C.rs}`);
  process.exit(1);
});
